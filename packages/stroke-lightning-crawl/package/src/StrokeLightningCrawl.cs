using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record StrokeLightningCrawlData(
    double ArcReachPx,
    double JitterAmplitudePx,
    double TickHz,
    double GlowIntensity,
    ColorRgba CoronaColor,
    ColorRgba CoreColor) : PreparedEffect;

public sealed class StrokeLightningCrawl
    : IPureKaraokeEffect<StrokeLightningCrawlData>,
      IPureVisualEffect<StrokeLightningCrawlData>
{
    private static readonly OutputId ArcAuraOut = new("arcAura");
    private static readonly OutputId ArcCoronaOut = new("arcCorona");
    private static readonly OutputId ArcCoreOut = new("arcCore");
    private static readonly OutputId PlasmaNodesOut = new("plasmaNodes");
    private static readonly EmitterId OutlineNodeEmitter = new("outlineNodes");
    private static readonly EmitterId SweepNodeEmitter = new("sweepNodes");

    public StrokeLightningCrawlData Declare(DeclareContext source)
    {
        double arcReachPx = Math.Clamp(source.Parameters.GetNumber("arcReachPx"), 20.0, 160.0);
        double jitterAmplitudePx = Math.Clamp(source.Parameters.GetNumber("jitterAmplitudePx"), 2.0, 24.0);
        double tickHz = Math.Clamp(source.Parameters.GetNumber("tickHz"), 10.0, 30.0);
        double glowBlurPx = Math.Clamp(source.Parameters.GetNumber("glowBlurPx"), 0.0, 40.0);
        ColorRgba coronaColor = source.Parameters.GetColor("coronaColor");
        ColorRgba coreColor = source.Parameters.GetColor("coreColor");

        double glowIntensity = Math.Clamp(glowBlurPx / 14.0, 0.0, 2.2);

        TimeRange fullRange = new(0, ResolveEndUs(source));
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

        return new StrokeLightningCrawlData(arcReachPx, jitterAmplitudePx, tickHz, glowIntensity, coronaColor, coreColor)
        {
            Particles = new ParticleSchedule([outlinePlan, sweepPlan], []),
            VisualOutputs =
            [
                new VisualOutputDeclaration(ArcAuraOut, VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
                new VisualOutputDeclaration(ArcCoronaOut, VisualPrimitiveKind.Segments, OverlayLayer.AboveText),
                new VisualOutputDeclaration(ArcCoreOut, VisualPrimitiveKind.Segments, OverlayLayer.AboveText),
                new VisualOutputDeclaration(PlasmaNodesOut, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, StrokeLightningCrawlData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, StrokeLightningCrawlData data, VisualOutput output)
    {
        var auraSegs = ImmutableArray.CreateBuilder<Segment>();
        var coronaSegs = ImmutableArray.CreateBuilder<Segment>();
        var coreSegs = ImmutableArray.CreateBuilder<Segment>();
        var nodes = ImmutableArray.CreateBuilder<Dot>();

        long now = frame.TimeUs;
        long tickUs = Math.Max(16_667L, (long)(1_000_000.0 / Math.Max(10.0, data.TickHz)));
        long tick = now / tickUs;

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
            double sAge = sp.DeathUs > sp.BirthUs ? Math.Clamp((now - sp.BirthUs) / (double)(sp.DeathUs - sp.BirthUs), 0.0, 1.0) : 0.0;
            double sFade = Math.Sin(sAge * Math.PI) * ComputeExitFade(frame, sp.Source.BindingId, now);
            if (sFade <= 0.05)
                continue;

            // Plasma contact node at sweep intersection
            nodes.Add(new Dot(sp.Position, 4.4 * (0.65 + 0.35 * sFade), data.CoronaColor.WithAlpha(Math.Clamp(0.68 * sFade, 0.0, 1.0))));
            nodes.Add(new Dot(sp.Position, 1.8 * (0.7 + 0.3 * sFade), data.CoreColor.WithAlpha(Math.Clamp(0.98 * sFade, 0.0, 1.0))));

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
                EmitJaggedBolt(frame.Random, sp.Position, outlinePts[best1].Position, tick, (ulong)(s * 97 + best1), data, sFade, auraSegs, coronaSegs, coreSegs, nodes, allowFork: true);
            if (best2 >= 0)
                EmitJaggedBolt(frame.Random, sp.Position, outlinePts[best2].Position, tick, (ulong)(s * 193 + best2), data, sFade * 0.85, auraSegs, coronaSegs, coreSegs, nodes, allowFork: false);
        }

        // 2. Contour-crawling arcs linking nearby GlyphOutline nodes
        int step = outlinePts.Count > 90 ? 2 : 1;
        for (int i = 0; i < outlinePts.Count; i += step)
        {
            var op = outlinePts[i];
            double oAge = op.DeathUs > op.BirthUs ? Math.Clamp((now - op.BirthUs) / (double)(op.DeathUs - op.BirthUs), 0.0, 1.0) : 0.0;
            double oFade = Math.Sin(oAge * Math.PI) * ComputeExitFade(frame, op.Source.BindingId, now);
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
                EmitJaggedBolt(frame.Random, op.Position, outlinePts[neighbor].Position, tick, (ulong)(i * 313 + neighbor + 7), data, oFade * 0.9, auraSegs, coronaSegs, coreSegs, nodes, allowFork: (i % 3 == 0));
            }
        }

        output.DrawSegments(ArcAuraOut, auraSegs.Count == 0 ? ImmutableArray<Segment>.Empty : auraSegs.ToImmutable(), OverlayLayer.BehindText);
        output.DrawSegments(ArcCoronaOut, coronaSegs.Count == 0 ? ImmutableArray<Segment>.Empty : coronaSegs.ToImmutable(), OverlayLayer.AboveText);
        output.DrawSegments(ArcCoreOut, coreSegs.Count == 0 ? ImmutableArray<Segment>.Empty : coreSegs.ToImmutable(), OverlayLayer.AboveText);
        output.DrawDots(PlasmaNodesOut, nodes.Count == 0 ? ImmutableArray<Dot>.Empty : nodes.ToImmutable(), OverlayLayer.AboveText);
    }

    private static double ComputeExitFade(in VisualFrame frame, BindingId bindingId, long now)
    {
        if (bindingId == default)
            return 1.0;
        SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(bindingId);
        if (pres?.HideTimeUs is { } hideUs && now >= hideUs)
            return 0.0;
        return 1.0;
    }

    private static void EmitJaggedBolt(
        DeterministicRandom random,
        Point2 a,
        Point2 b,
        long tick,
        ulong boltSeed,
        StrokeLightningCrawlData data,
        double alphaScale,
        ImmutableArray<Segment>.Builder auraSegs,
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
        ColorRgba auraCol = data.CoronaColor.WithAlpha(Math.Clamp(0.22 * data.GlowIntensity * alphaScale, 0.0, 1.0));
        ColorRgba coronaCol = data.CoronaColor.WithAlpha(Math.Clamp(0.58 * alphaScale, 0.0, 1.0));
        ColorRgba coreCol = data.CoreColor.WithAlpha(Math.Clamp(0.96 * alphaScale, 0.0, 1.0));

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
            if (data.GlowIntensity > 0.05)
                auraSegs.Add(new Segment(prev, next, (7.5 + 3.0 * data.GlowIntensity) * (0.65 + 0.35 * alphaScale), auraCol));
            coronaSegs.Add(new Segment(prev, next, 3.6 * (0.65 + 0.35 * alphaScale), coronaCol));
            coreSegs.Add(new Segment(prev, next, 1.30 * (0.75 + 0.25 * alphaScale), coreCol));

            if (k == 2)
                midForkOrigin = next;
            prev = next;
        }

        if (allowFork && len > 16.0)
        {
            double ang = Math.Atan2(dy, dx) + (random.GetUnitDouble("forkSide", ((ulong)tick << 16) ^ boltSeed) > 0.5 ? 0.65 : -0.65);
            double forkLen = len * (0.28 + 0.24 * random.GetUnitDouble("forkLen", boltSeed ^ (ulong)tick));
            Point2 fMid = new(
                midForkOrigin.X + Math.Cos(ang) * forkLen * 0.5 + nx * jitterAmp * 0.35,
                midForkOrigin.Y + Math.Sin(ang) * forkLen * 0.5 + ny * jitterAmp * 0.35);
            Point2 fEnd = new(
                midForkOrigin.X + Math.Cos(ang + 0.2) * forkLen,
                midForkOrigin.Y + Math.Sin(ang + 0.2) * forkLen);

            ColorRgba fCorona = data.CoronaColor.WithAlpha(Math.Clamp(0.42 * alphaScale, 0.0, 1.0));
            ColorRgba fCore = data.CoreColor.WithAlpha(Math.Clamp(0.78 * alphaScale, 0.0, 1.0));
            coronaSegs.Add(new Segment(midForkOrigin, fMid, 2.3, fCorona));
            coronaSegs.Add(new Segment(fMid, fEnd, 1.5, fCorona));
            coreSegs.Add(new Segment(midForkOrigin, fMid, 0.9, fCore));
            coreSegs.Add(new Segment(fMid, fEnd, 0.65, fCore));
            nodes.Add(new Dot(fEnd, 1.6, fCore));
        }
    }

    private static long ResolveEndUs(DeclareContext source)
    {
        long endUs = Math.Max(1L, source.ProjectDurationUs ?? 1L);
        var lines = source.Content.Lines;
        for (int i = 0; i < lines.Length; i++)
            if (lines[i].TimeRange is { IsValid: true } r) endUs = Math.Max(endUs, r.EndUs);
        var tokens = source.Content.Tokens;
        for (int i = 0; i < tokens.Length; i++)
            if (tokens[i].TimeRange is { IsValid: true } r) endUs = Math.Max(endUs, r.EndUs);
        return endUs;
    }
}
