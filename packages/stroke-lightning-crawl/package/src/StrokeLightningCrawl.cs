using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record StrokeLightningCrawlData(
    double ArcReachPx,
    double JitterAmplitudePx,
    double TickHz,
    ColorRgba CoronaColor,
    ColorRgba CoreColor,
    ImmutableArray<GlowValue> GlowTable) : PreparedEffect;

public sealed class StrokeLightningCrawl
    : IPureKaraokeEffect<StrokeLightningCrawlData>,
      IPureVisualEffect<StrokeLightningCrawlData>
{
    private const int GlowSteps = 32;
    private static readonly OutputId ArcCoronaOut = new("arcCorona");
    private static readonly OutputId ArcCoreOut = new("arcCore");
    private static readonly OutputId PlasmaNodesOut = new("plasmaNodes");
    private static readonly EmitterId OutlineNodeEmitter = new("outlineNodes");
    private static readonly EmitterId SweepNodeEmitter = new("sweepNodes");

    public StrokeLightningCrawlData Declare(DeclareContext source)
    {
        double arcReachPx = source.Parameters.GetNumber("arcReachPx");
        double jitterAmplitudePx = source.Parameters.GetNumber("jitterAmplitudePx");
        double tickHz = source.Parameters.GetNumber("tickHz");
        double glowBlurPx = source.Parameters.GetNumber("glowBlurPx");
        ColorRgba coronaColor = source.Parameters.GetColor("coronaColor");
        ColorRgba coreColor = source.Parameters.GetColor("coreColor");

        ImmutableArray<GlowValue> glowTable = ImmutableArray<GlowValue>.Empty;
        if (glowBlurPx > 0.0)
        {
            double clampedBlur = Math.Min(glowBlurPx, 9.0);
            var builder = ImmutableArray.CreateBuilder<GlowValue>(GlowSteps + 1);
            for (int i = 0; i <= GlowSteps; i++)
            {
                double t = i / (double)GlowSteps;
                builder.Add(new GlowValue(coronaColor, Math.Clamp(0.55 * t, 0.0, 1.0), clampedBlur, spreadPx: 0.0));
            }
            glowTable = builder.MoveToImmutable();
        }

        TimeRange fullRange = new(0, source.ProjectDurationUs ?? 60_000_000L);
        RateTrack outlineRate = new([new RateSegment(fullRange, 165.0, 165.0)], [fullRange]);
        RateTrack sweepRate = new([new RateSegment(fullRange, 125.0, 125.0)], [fullRange]);

        ParticleSpec outlineSpec = new()
        {
            LifetimeUs = 240_000L,
            SizePx = 3.2,
            Color = coronaColor,
            SeedStreamKey = "outlineNodes",
            SpreadPx = 1.0,
            Velocity = Vector2.Zero,
            Rendering = ParticleRenderMode.Custom,
            Motion = ParticleMotion.ConstantVelocity,
        };

        ParticleSpec sweepSpec = new()
        {
            LifetimeUs = 210_000L,
            SizePx = 4.6,
            Color = coreColor,
            SeedStreamKey = "sweepNodes",
            SpreadPx = 0.5,
            Velocity = Vector2.Zero,
            Rendering = ParticleRenderMode.Custom,
            Motion = ParticleMotion.ConstantVelocity,
        };

        CursorEmissionPlan outlinePlan = new(OutlineNodeEmitter, outlineRate, outlineSpec, CursorAnchorMode.AdvanceCenter, BridgePolicy.Jump)
        {
            Source = EmitterSource.GlyphOutline(),
            Attachment = Attachment.FollowTarget,
            HoldLastAnchor = true,
        };

        CursorEmissionPlan sweepPlan = new(SweepNodeEmitter, sweepRate, sweepSpec, CursorAnchorMode.AdvanceCenter, BridgePolicy.Jump)
        {
            Source = EmitterSource.SweepInk(),
            Attachment = Attachment.FollowTarget,
            HoldLastAnchor = true,
        };

        return new StrokeLightningCrawlData(arcReachPx, jitterAmplitudePx, tickHz, coronaColor, coreColor, glowTable)
        {
            Particles = new ParticleSchedule([outlinePlan, sweepPlan], []),
            VisualOutputs =
            [
                new VisualOutputDeclaration(ArcCoronaOut, VisualPrimitiveKind.Segments, OverlayLayer.AboveText),
                new VisualOutputDeclaration(ArcCoreOut, VisualPrimitiveKind.Segments, OverlayLayer.AboveText),
                new VisualOutputDeclaration(PlasmaNodesOut, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, StrokeLightningCrawlData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var loads = frame.LineLoads;
        long tickUs = Math.Max(16_667L, (long)(1_000_000.0 / Math.Max(10.0, data.TickHz)));
        long tick = frame.TimeUs / tickUs;

        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            BindingId bindingId = load.Line.BindingId;

            if (load.Phase == TextLinePhase.ExitReplica)
            {
                double exitU = Math.Clamp(load.ExitProgress, 0.0, 1.0);
                double fade = Math.Clamp(1.0 - Curves.EaseOut(exitU), 0.0, 1.0);
                for (int i = 0; i < tokens.Length; i++)
                {
                    if (tokens[i].BindingId != bindingId)
                        continue;
                    output.MultiplyOpacity(tokens[i].WithRuby, fade);
                }
                continue;
            }

            var units = frame.Text.Select().InLoad(bindingId).BaseOnly().WithInk().IndependentOnly().InVisualOrder();

            for (int i = 0; i < tokens.Length; i++)
            {
                var token = tokens[i];
                if (token.BindingId != bindingId)
                    continue;

                int maxSpanCount = 0;
                int activeFrontierNodes = 0;

                for (int uIdx = 0; uIdx < units.Length; uIdx++)
                {
                    var unit = units[uIdx];
                    if (!BelongsToToken(unit, token.TokenId))
                        continue;

                    if (!frame.Shapes.TryGetOutline(unit, out var outline) || outline is null || outline.TotalLength <= 0.0)
                        continue;

                    var sweep = frame.Sweep.Get(unit.Target);
                    if (!sweep.IsAvailable)
                        continue;

                    var spans = sweep.GetInkSpans(unit);
                    if (spans.Length > maxSpanCount)
                        maxSpanCount = spans.Length;

                    var contours = outline.Contours;
                    for (int c = 0; c < contours.Length; c++)
                    {
                        var contour = contours[c];
                        if (contour.Length <= 0.0)
                            continue;
                        const int samples = 6;
                        for (int s = 0; s < samples; s++)
                        {
                            Point2 pt = contour.Sample(s / (double)samples).Position;
                            if (sweep.TryAge(pt, out long ageUs) && Math.Abs(ageUs) <= 130_000L)
                                activeFrontierNodes++;
                        }
                    }
                }

                if (!token.Performance.IsCurrent && maxSpanCount == 0 && activeFrontierNodes == 0)
                    continue;

                double baseSurge = Math.Clamp(0.30 + 0.22 * maxSpanCount + 0.08 * activeFrontierNodes, 0.0, 1.0);
                double flicker = 0.55 + 0.45 * frame.Random.GetUnitDouble("electricSurge", (ulong)tick ^ (ulong)(i * 131 + 17));
                double intensity = Math.Clamp(baseSurge * flicker, 0.0, 1.0);

                if (!data.GlowTable.IsEmpty && intensity > 0.05)
                {
                    int bucket = Math.Clamp((int)Math.Round(intensity * GlowSteps), 1, GlowSteps);
                    output.SetGlow(token.WithRuby, TextState.Both, data.GlowTable[bucket]);
                }

                if (maxSpanCount >= 2)
                {
                    double jx = (frame.Random.GetUnitDouble("shockX", (ulong)tick ^ (ulong)(i * 37 + 1)) - 0.5) * 2.4;
                    double jy = (frame.Random.GetUnitDouble("shockY", (ulong)tick ^ (ulong)(i * 53 + 3)) - 0.5) * 2.0;
                    output.AppendTransform(token.WithRuby, Affine2.Translation(jx, jy));
                }
            }
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, StrokeLightningCrawlData data, VisualOutput output)
    {
        var coronaSegs = ImmutableArray.CreateBuilder<Segment>();
        var coreSegs = ImmutableArray.CreateBuilder<Segment>();
        var nodes = ImmutableArray.CreateBuilder<Dot>();

        long tickUs = Math.Max(16_667L, (long)(1_000_000.0 / Math.Max(10.0, data.TickHz)));
        long tick = frame.TimeUs / tickUs;

        var alive = frame.Particles.Alive;
        var sweepPts = ImmutableArray.CreateBuilder<ParticleView>();
        var outlinePts = ImmutableArray.CreateBuilder<ParticleView>();

        for (int i = 0; i < alive.Length; i++)
        {
            var p = alive[i];
            if (p.Rendering != ParticleRenderMode.Custom)
                continue;
            if (p.Id.EmitterId == SweepNodeEmitter)
                sweepPts.Add(p);
            else if (p.Id.EmitterId == OutlineNodeEmitter)
                outlinePts.Add(p);
        }

        double maxReachSq = data.ArcReachPx * data.ArcReachPx;

        // 1. Crackling arcs jumping from SweepInk contact nodes to nearby GlyphOutline nodes
        for (int s = 0; s < sweepPts.Count; s++)
        {
            var sp = sweepPts[s];
            double sAge = sp.DeathUs > sp.BirthUs ? Math.Clamp((frame.TimeUs - sp.BirthUs) / (double)(sp.DeathUs - sp.BirthUs), 0.0, 1.0) : 0.0;
            double sFade = Math.Sin(sAge * Math.PI);
            if (sFade <= 0.05)
                continue;

            // Plasma contact node at sweep intersection
            nodes.Add(new Dot(sp.Position, 4.2 * (0.65 + 0.35 * sFade), new ColorRgba(data.CoronaColor.Red, data.CoronaColor.Green, data.CoronaColor.Blue, Math.Clamp(0.65 * sFade, 0.0, 1.0))));
            nodes.Add(new Dot(sp.Position, 1.7 * (0.7 + 0.3 * sFade), new ColorRgba(data.CoreColor.Red, data.CoreColor.Green, data.CoreColor.Blue, Math.Clamp(0.98 * sFade, 0.0, 1.0))));

            // Connect to up to 2 nearest outline points within arcReachPx
            int best1 = -1;
            int best2 = -1;
            double d1 = maxReachSq;
            double d2 = maxReachSq;

            for (int o = 0; o < outlinePts.Count; o++)
            {
                if (outlinePts[o].Source.BindingId != sp.Source.BindingId)
                    continue;
                double dx = outlinePts[o].Position.X - sp.Position.X;
                double dy = outlinePts[o].Position.Y - sp.Position.Y;
                double distSq = dx * dx + dy * dy;
                if (distSq < 16.0 || distSq > maxReachSq)
                    continue;
                if (distSq < d1)
                {
                    d2 = d1; best2 = best1;
                    d1 = distSq; best1 = o;
                }
                else if (distSq < d2)
                {
                    d2 = distSq; best2 = o;
                }
            }

            if (best1 >= 0)
                EmitJaggedBolt(frame.Random, sp.Position, outlinePts[best1].Position, tick, (ulong)(s * 97 + best1), data, sFade, coronaSegs, coreSegs, nodes, allowFork: true);
            if (best2 >= 0)
                EmitJaggedBolt(frame.Random, sp.Position, outlinePts[best2].Position, tick, (ulong)(s * 193 + best2), data, sFade * 0.85, coronaSegs, coreSegs, nodes, allowFork: false);
        }

        // 2. Contour-crawling arcs linking nearby GlyphOutline nodes
        int step = outlinePts.Count > 90 ? 2 : 1;
        for (int i = 0; i < outlinePts.Count; i += step)
        {
            var op = outlinePts[i];
            double oAge = op.DeathUs > op.BirthUs ? Math.Clamp((frame.TimeUs - op.BirthUs) / (double)(op.DeathUs - op.BirthUs), 0.0, 1.0) : 0.0;
            double oFade = Math.Sin(oAge * Math.PI);
            if (oFade <= 0.06)
                continue;

            int neighbor = -1;
            double bestD = maxReachSq * 0.72;
            for (int j = i + 1; j < outlinePts.Count; j++)
            {
                if (outlinePts[j].Source.BindingId != op.Source.BindingId)
                    continue;
                double dx = outlinePts[j].Position.X - op.Position.X;
                double dy = outlinePts[j].Position.Y - op.Position.Y;
                double dSq = dx * dx + dy * dy;
                if (dSq >= 25.0 && dSq < bestD)
                {
                    bestD = dSq;
                    neighbor = j;
                }
            }

            if (neighbor >= 0)
            {
                EmitJaggedBolt(frame.Random, op.Position, outlinePts[neighbor].Position, tick, (ulong)(i * 313 + neighbor + 7), data, oFade * 0.9, coronaSegs, coreSegs, nodes, allowFork: (i % 3 == 0));
            }
        }

        output.DrawSegments(ArcCoronaOut, coronaSegs.Count == 0 ? ImmutableArray<Segment>.Empty : coronaSegs.ToImmutable(), OverlayLayer.AboveText);
        output.DrawSegments(ArcCoreOut, coreSegs.Count == 0 ? ImmutableArray<Segment>.Empty : coreSegs.ToImmutable(), OverlayLayer.AboveText);
        output.DrawDots(PlasmaNodesOut, nodes.Count == 0 ? ImmutableArray<Dot>.Empty : nodes.ToImmutable(), OverlayLayer.AboveText);
    }

    private static void EmitJaggedBolt(
        DeterministicRandom random,
        Point2 a,
        Point2 b,
        long tick,
        ulong boltSeed,
        StrokeLightningCrawlData data,
        double alphaScale,
        ImmutableArray<Segment>.Builder coronaSegs,
        ImmutableArray<Segment>.Builder coreSegs,
        ImmutableArray<Dot>.Builder nodes,
        bool allowFork)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 3.0)
            return;

        double nx = -dy / len;
        double ny = dx / len;

        const int subSegs = 4;
        double jitterAmp = Math.Min(data.JitterAmplitudePx, len * 0.24);
        ColorRgba coronaCol = new(data.CoronaColor.Red, data.CoronaColor.Green, data.CoronaColor.Blue, Math.Clamp(0.55 * alphaScale, 0.0, 1.0));
        ColorRgba coreCol = new(data.CoreColor.Red, data.CoreColor.Green, data.CoreColor.Blue, Math.Clamp(0.95 * alphaScale, 0.0, 1.0));

        Point2 prev = a;
        Point2 midForkOrigin = a;
        for (int k = 1; k <= subSegs; k++)
        {
            double t = k / (double)subSegs;
            double offset = 0.0;
            if (k < subSegs)
            {
                double env = Math.Sin(t * Math.PI);
                double r = random.GetUnitDouble("boltJit", ((ulong)tick << 20) ^ (boltSeed * 31UL + (ulong)k)) - 0.5;
                offset = r * 2.0 * jitterAmp * env;
            }
            Point2 next = new(a.X + dx * t + nx * offset, a.Y + dy * t + ny * offset);
            coronaSegs.Add(new Segment(prev, next, 3.6 * (0.65 + 0.35 * alphaScale), coronaCol));
            coreSegs.Add(new Segment(prev, next, 1.25 * (0.75 + 0.25 * alphaScale), coreCol));

            if (k == 2)
                midForkOrigin = next;
            prev = next;
        }

        if (allowFork && len > 16.0)
        {
            double ang = Math.Atan2(dy, dx) + (random.GetUnitDouble("forkSide", ((ulong)tick << 16) ^ boltSeed) > 0.5 ? 0.65 : -0.65);
            double forkLen = len * (0.28 + 0.22 * random.GetUnitDouble("forkLen", boltSeed ^ (ulong)tick));
            Point2 fMid = new(
                midForkOrigin.X + Math.Cos(ang) * forkLen * 0.5 + nx * jitterAmp * 0.35,
                midForkOrigin.Y + Math.Sin(ang) * forkLen * 0.5 + ny * jitterAmp * 0.35);
            Point2 fEnd = new(
                midForkOrigin.X + Math.Cos(ang + 0.2) * forkLen,
                midForkOrigin.Y + Math.Sin(ang + 0.2) * forkLen);

            ColorRgba fCorona = new(data.CoronaColor.Red, data.CoronaColor.Green, data.CoronaColor.Blue, Math.Clamp(0.38 * alphaScale, 0.0, 1.0));
            ColorRgba fCore = new(data.CoreColor.Red, data.CoreColor.Green, data.CoreColor.Blue, Math.Clamp(0.75 * alphaScale, 0.0, 1.0));
            coronaSegs.Add(new Segment(midForkOrigin, fMid, 2.2, fCorona));
            coronaSegs.Add(new Segment(fMid, fEnd, 1.5, fCorona));
            coreSegs.Add(new Segment(midForkOrigin, fMid, 0.85, fCore));
            coreSegs.Add(new Segment(fMid, fEnd, 0.6, fCore));
            nodes.Add(new Dot(fEnd, 1.4, fCore));
        }
    }

    private static bool BelongsToToken(TextClusterGeometrySample unit, TokenId tokenId)
    {
        var owners = unit.OwnerTokens;
        for (int i = 0; i < owners.Length; i++)
        {
            if (owners[i] == tokenId)
                return true;
        }
        return false;
    }
}
