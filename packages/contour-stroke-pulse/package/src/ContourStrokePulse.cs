using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record ContourStrokePulseData(
    double ArcWidthPx,
    double ArcLengthRatio,
    ColorRgba ArcColor,
    long DwellUs,
    double LiftPx,
    ImmutableArray<GlowValue> GlowTable) : PreparedEffect;

public sealed class ContourStrokePulse
    : IPureKaraokeEffect<ContourStrokePulseData>,
      IPureVisualEffect<ContourStrokePulseData>
{
    private const int GlowSteps = 24;
    private const int MaxLineSlots = 4;
    private const int MaxVertsPerSlot = 16384;

    private static readonly EmitterId StrokeTipEmitterId = new("stroke-tip-ink");
    private static readonly ImmutableArray<OutputId> ArcOutputs =
    [
        new OutputId("arc-0"),
        new OutputId("arc-1"),
        new OutputId("arc-2"),
        new OutputId("arc-3"),
    ];

    public ContourStrokePulseData Declare(DeclareContext source)
    {
        double arcWidthPx = Math.Clamp(source.Parameters.GetNumber("arcWidthPx"), 1.0, 10.0);
        double arcLengthRatio = Math.Clamp(source.Parameters.GetNumber("arcLengthRatio"), 0.10, 0.80);
        ColorRgba arcColor = source.Parameters.GetColor("arcColor");
        double dwellMs = Math.Clamp(source.Parameters.GetNumber("dwellMs"), 60.0, 600.0);
        long dwellUs = (long)Math.Round(dwellMs * 1000.0);
        double liftPx = Math.Clamp(source.Parameters.GetNumber("liftPx"), 0.0, 16.0);

        var glowBuilder = ImmutableArray.CreateBuilder<GlowValue>(GlowSteps + 1);
        for (int i = 0; i <= GlowSteps; i++)
        {
            double t = i / (double)GlowSteps;
            glowBuilder.Add(new GlowValue(
                arcColor,
                Math.Clamp(0.58 * t * arcColor.Alpha, 0.0, 1.0),
                4.0 + 6.0 * t,
                spreadPx: 0.8 * t));
        }

        long endUs = ResolveEndUs(source);
        TimeRange fullRange = new(0L, endUs);
        RateTrack tipRate = new([new RateSegment(fullRange, 96.0, 96.0)], [fullRange]);

        ParticleSpec tipSpec = new()
        {
            LifetimeUs = dwellUs,
            SizePx = arcWidthPx,
            Color = arcColor,
            SpreadPx = 0.0,
            TrailDurationUs = 0L,
            Velocity = Vector2.Zero,
            Rendering = ParticleRenderMode.Custom,
            Layer = OverlayLayer.AboveText,
            SeedStreamKey = "contour-stroke-tip",
            Motion = ParticleMotion.ConstantVelocity,
        };

        CursorEmissionPlan tipPlan = new(
            StrokeTipEmitterId,
            tipRate,
            tipSpec,
            CursorAnchorMode.AdvanceCenter,
            BridgePolicy.Jump)
        {
            Source = EmitterSource.SweepInk(),
            Attachment = Attachment.FollowTarget,
            HoldLastAnchor = false,
        };

        return new ContourStrokePulseData(
            arcWidthPx,
            arcLengthRatio,
            arcColor,
            dwellUs,
            liftPx,
            glowBuilder.MoveToImmutable())
        {
            Particles = new ParticleSchedule([tipPlan], []),
            VisualOutputs =
            [
                new VisualOutputDeclaration(ArcOutputs[0], VisualPrimitiveKind.Mesh2D, VisualLayer.BetweenStrokeAndFill, MaxVertsPerSlot),
                new VisualOutputDeclaration(ArcOutputs[1], VisualPrimitiveKind.Mesh2D, VisualLayer.BetweenStrokeAndFill, MaxVertsPerSlot),
                new VisualOutputDeclaration(ArcOutputs[2], VisualPrimitiveKind.Mesh2D, VisualLayer.BetweenStrokeAndFill, MaxVertsPerSlot),
                new VisualOutputDeclaration(ArcOutputs[3], VisualPrimitiveKind.Mesh2D, VisualLayer.BetweenStrokeAndFill, MaxVertsPerSlot),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, ContourStrokePulseData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;
        var loads = frame.LineLoads;
        long activeWindowUs = Math.Max(60_000L, (long)(data.DwellUs * (0.55 + data.ArcLengthRatio)));

        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            if (load.Phase == TextLinePhase.ExitReplica)
                continue;
            if (frame.TimeUs < load.RevealTimeUs)
                continue;

            BindingId bindingId = load.Line.BindingId;
            var units = frame.Text.Select().InLoad(bindingId).BaseOnly().WithInk().IndependentOnly().InVisualOrder();

            for (int i = 0; i < tokens.Length; i++)
            {
                var token = tokens[i];
                if (token.BindingId != bindingId)
                    continue;

                var geom = FindTokenGeometry(geometries, token.WithRuby);
                if (geom is null || !geom.BaseGeometry.CanTransformIndependently)
                    continue;

                // Real SDK 2.3 outline + TryAge probe along glyph contours
                double tipEnergy = 0.0;
                for (int u = 0; u < units.Length; u++)
                {
                    var unit = units[u];
                    if (!BelongsToToken(unit, token.TokenId))
                        continue;

                    if (!frame.Shapes.TryGetOutline(unit, out var outline) || outline is null || outline.TotalLength <= 0.0)
                        continue;

                    var sweep = frame.Sweep.Get(unit.Target);
                    if (!sweep.IsAvailable)
                        continue;

                    var contours = outline.Contours;
                    int tipHits = 0;
                    int totalSamples = 0;
                    double bestFreshness = 0.0;

                    for (int c = 0; c < contours.Length; c++)
                    {
                        var contour = contours[c];
                        if (contour.Length <= 0.0)
                            continue;

                        const int samples = 14;
                        for (int s = 0; s < samples; s++)
                        {
                            Point2 pt = contour.Sample(s / (double)samples).Position;
                            totalSamples++;
                            if (sweep.TryAge(pt, out long ageUs) && ageUs >= -25_000L && ageUs <= activeWindowUs)
                            {
                                tipHits++;
                                double freshness = ageUs < 0
                                    ? 1.0 - (-ageUs / 25_000.0)
                                    : 1.0 - (ageUs / (double)activeWindowUs);
                                if (freshness > bestFreshness)
                                    bestFreshness = freshness;
                            }
                        }
                    }

                    if (tipHits > 0)
                    {
                        double hitDensity = Math.Clamp(tipHits / Math.Max(4.0, totalSamples * 0.25), 0.25, 1.0);
                        double unitEnergy = Math.Clamp(bestFreshness * (0.55 + 0.45 * hitDensity), 0.0, 1.0);
                        if (unitEnergy > tipEnergy)
                            tipEnergy = unitEnergy;
                    }
                }

                if (tipEnergy <= 0.02 && token.Performance.IsCurrent && token.Performance.Progress is { } prog)
                {
                    double p = Math.Clamp(prog, 0.0, 1.0);
                    tipEnergy = 0.35 * Math.Sin(p * Math.PI);
                }

                if (tipEnergy <= 0.015)
                    continue;

                double smoothEnv = Ease.OutCubic(Math.Clamp(tipEnergy, 0.0, 1.0));
                if (data.LiftPx > 0.01)
                {
                    Rect2 adv = geom.BaseGeometry.AdvanceBounds;
                    Point2 pivot = new(adv.Center.X, adv.Bottom);
                    double scale = Math.Max(0.05, 1.0 + 0.032 * smoothEnv);
                    double dy = -data.LiftPx * smoothEnv;
                    output.AppendTransform(
                        token.WithRuby,
                        Affine2.Translation(0.0, dy).Compose(Affine2.ScaleAt(scale, pivot)));
                }

                if (!data.GlowTable.IsEmpty)
                {
                    int bucket = Math.Clamp((int)Math.Round(smoothEnv * GlowSteps), 1, GlowSteps);
                    output.AddGlow(token.WithRuby, TextState.Both, data.GlowTable[bucket], weight: 1.0);
                }
            }
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, ContourStrokePulseData data, VisualOutput output)
    {
        var lines = frame.FinalGeometry.Lines;
        var alive = frame.Particles.Alive;
        if (lines.IsEmpty || alive.IsEmpty)
            return;

        double maxLinkDist = Math.Clamp(22.0 + 36.0 * data.ArcLengthRatio, 14.0, 52.0);
        double maxLinkDistSq = maxLinkDist * maxLinkDist;
        ColorRgba coreColor = new(
            Math.Clamp(data.ArcColor.Red * 0.35 + 0.65, 0.0, 1.0),
            Math.Clamp(data.ArcColor.Green * 0.35 + 0.65, 0.0, 1.0),
            Math.Clamp(data.ArcColor.Blue * 0.35 + 0.65, 0.0, 1.0),
            data.ArcColor.Alpha);

        int slot = 0;
        for (int l = 0; l < lines.Length && slot < MaxLineSlots; l++)
        {
            var line = lines[l];
            BindingId bindingId = line.Target.BindingId;

            if (IsLineExiting(in frame, bindingId))
                continue;

            var linePts = ImmutableArray.CreateBuilder<ParticleView>();
            for (int i = 0; i < alive.Length; i++)
            {
                var p = alive[i];
                if (p.Id.EmitterId == StrokeTipEmitterId && p.Source.BindingId == bindingId)
                    linePts.Add(p);
            }

            if (linePts.Count == 0)
                continue;

            var verts = ImmutableArray.CreateBuilder<Vertex2>();
            var indices = ImmutableArray.CreateBuilder<int>();

            int count = Math.Min(linePts.Count, 260);
            while (count > 0 && verts.Count + 24 <= MaxVertsPerSlot)
            {
                ParticleView curP = linePts[0];
                linePts[0] = linePts[count - 1];
                count--;

                double curEnv = ComputeParticleEnvelope(frame.TimeUs, curP);
                if (curEnv <= 0.02)
                    continue;

                // Chain neighboring SweepInk points on the same stroke segment
                int chained = 0;
                const int maxChainSegments = 10;

                while (chained < maxChainSegments && count > 0 && verts.Count + 24 <= MaxVertsPerSlot)
                {
                    int bestNext = -1;
                    double bestDistSq = maxLinkDistSq;
                    for (int k = 0; k < count; k++)
                    {
                        ParticleView cand = linePts[k];
                        long dt = Math.Abs(cand.BirthUs - curP.BirthUs);
                        if (dt > data.DwellUs)
                            continue;
                        double dx = cand.Position.X - curP.Position.X;
                        double dy = cand.Position.Y - curP.Position.Y;
                        double dSq = dx * dx + dy * dy;
                        if (dSq > 0.36 && dSq < bestDistSq)
                        {
                            bestDistSq = dSq;
                            bestNext = k;
                        }
                    }

                    if (bestNext < 0)
                        break;

                    ParticleView nextP = linePts[bestNext];
                    linePts[bestNext] = linePts[count - 1];
                    count--;

                    double nextEnv = ComputeParticleEnvelope(frame.TimeUs, nextP);
                    double segEnv = Math.Max(curEnv, nextEnv);

                    if (segEnv > 0.02)
                    {
                        EmitArcRibbonSegment(
                            verts,
                            indices,
                            curP.Position,
                            nextP.Position,
                            data.ArcWidthPx * (0.65 + 0.55 * curEnv),
                            data.ArcWidthPx * (0.65 + 0.55 * nextEnv),
                            data.ArcColor,
                            coreColor,
                            curEnv,
                            nextEnv);
                    }

                    curP = nextP;
                    curEnv = nextEnv;
                    chained++;
                }

                // Isolated stroke-tip contact: draw a crisp local bevel-diamond glint on the stroke
                if (chained == 0)
                {
                    EmitTipDiamond(verts, indices, curP.Position, data.ArcWidthPx * (0.85 + 0.65 * curEnv), data.ArcColor, coreColor, curEnv);
                }
            }

            if (verts.Count > 0 && indices.Count > 0)
            {
                output.DrawMesh2D(ArcOutputs[slot], new Mesh2D(verts.ToImmutable(), indices.ToImmutable()), line.Target);
                slot++;
            }
        }
    }

    private static double ComputeParticleEnvelope(long timeUs, ParticleView p)
    {
        if (timeUs < p.BirthUs || p.DeathUs <= p.BirthUs)
            return 0.0;
        double u = Math.Clamp((timeUs - p.BirthUs) / (double)(p.DeathUs - p.BirthUs), 0.0, 1.0);
        double attack = Ease.OutCubic(Math.Clamp(u / 0.14, 0.0, 1.0));
        double decay = 1.0 - Ease.InQuad(Math.Clamp((u - 0.14) / 0.86, 0.0, 1.0));
        return Math.Clamp(attack * decay, 0.0, 1.0);
    }

    private static void EmitArcRibbonSegment(
        ImmutableArray<Vertex2>.Builder verts,
        ImmutableArray<int>.Builder indices,
        Point2 a,
        Point2 b,
        double widthA,
        double widthB,
        ColorRgba outerCol,
        ColorRgba coreCol,
        double envA,
        double envB)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 0.35)
            return;

        double nx = -dy / len;
        double ny = dx / len;

        // Outer soft arc halo strip
        double hwA = Math.Max(0.4, widthA * 0.95);
        double hwB = Math.Max(0.4, widthB * 0.95);
        ColorRgba haloA = new(outerCol.Red, outerCol.Green, outerCol.Blue, Math.Clamp(outerCol.Alpha * envA * 0.58, 0.0, 1.0));
        ColorRgba haloB = new(outerCol.Red, outerCol.Green, outerCol.Blue, Math.Clamp(outerCol.Alpha * envB * 0.58, 0.0, 1.0));
        AddQuadStrip(verts, indices, a, b, nx, ny, hwA, hwB, haloA, haloB);

        // Inner sharp bright arc core strip
        double cwA = Math.Max(0.28, widthA * 0.38);
        double cwB = Math.Max(0.28, widthB * 0.38);
        ColorRgba coreA = new(coreCol.Red, coreCol.Green, coreCol.Blue, Math.Clamp(coreCol.Alpha * envA * 0.96, 0.0, 1.0));
        ColorRgba coreB = new(coreCol.Red, coreCol.Green, coreCol.Blue, Math.Clamp(coreCol.Alpha * envB * 0.96, 0.0, 1.0));
        AddQuadStrip(verts, indices, a, b, nx, ny, cwA, cwB, coreA, coreB);
    }

    private static void EmitTipDiamond(
        ImmutableArray<Vertex2>.Builder verts,
        ImmutableArray<int>.Builder indices,
        Point2 p,
        double radius,
        ColorRgba outerCol,
        ColorRgba coreCol,
        double env)
    {
        double r = Math.Max(0.8, radius * 1.15);
        ColorRgba halo = new(outerCol.Red, outerCol.Green, outerCol.Blue, Math.Clamp(outerCol.Alpha * env * 0.65, 0.0, 1.0));
        ColorRgba core = new(coreCol.Red, coreCol.Green, coreCol.Blue, Math.Clamp(coreCol.Alpha * env * 0.98, 0.0, 1.0));

        AddDiamond(verts, indices, p, r, halo);
        AddDiamond(verts, indices, p, Math.Max(0.45, r * 0.45), core);
    }

    private static void AddQuadStrip(
        ImmutableArray<Vertex2>.Builder verts,
        ImmutableArray<int>.Builder indices,
        Point2 a,
        Point2 b,
        double nx,
        double ny,
        double halfWA,
        double halfWB,
        ColorRgba colA,
        ColorRgba colB)
    {
        int baseIdx = verts.Count;
        verts.Add(new Vertex2(new Vector2(a.X + nx * halfWA, a.Y + ny * halfWA), new Vector2(0.0, 0.0), colA));
        verts.Add(new Vertex2(new Vector2(b.X + nx * halfWB, b.Y + ny * halfWB), new Vector2(1.0, 0.0), colB));
        verts.Add(new Vertex2(new Vector2(b.X - nx * halfWB, b.Y - ny * halfWB), new Vector2(1.0, 1.0), colB));
        verts.Add(new Vertex2(new Vector2(a.X - nx * halfWA, a.Y - ny * halfWA), new Vector2(0.0, 1.0), colA));

        indices.Add(baseIdx);
        indices.Add(baseIdx + 1);
        indices.Add(baseIdx + 2);
        indices.Add(baseIdx);
        indices.Add(baseIdx + 2);
        indices.Add(baseIdx + 3);
    }

    private static void AddDiamond(
        ImmutableArray<Vertex2>.Builder verts,
        ImmutableArray<int>.Builder indices,
        Point2 c,
        double r,
        ColorRgba col)
    {
        int baseIdx = verts.Count;
        verts.Add(new Vertex2(new Vector2(c.X, c.Y - r), new Vector2(0.5, 0.0), col));
        verts.Add(new Vertex2(new Vector2(c.X + r, c.Y), new Vector2(1.0, 0.5), col));
        verts.Add(new Vertex2(new Vector2(c.X, c.Y + r), new Vector2(0.5, 1.0), col));
        verts.Add(new Vertex2(new Vector2(c.X - r, c.Y), new Vector2(0.0, 0.5), col));

        indices.Add(baseIdx);
        indices.Add(baseIdx + 1);
        indices.Add(baseIdx + 2);
        indices.Add(baseIdx);
        indices.Add(baseIdx + 2);
        indices.Add(baseIdx + 3);
    }

    private static bool IsLineExiting(in VisualFrame frame, BindingId bindingId)
    {
        SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(bindingId);
        return pres?.HideTimeUs is { } hideUs && frame.TimeUs >= hideUs;
    }

    private static long ResolveEndUs(DeclareContext source)
    {
        long endUs = Math.Max(1L, source.ProjectDurationUs ?? 1L);
        var lines = source.Content.Lines;
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].TimeRange is { IsValid: true } r)
                endUs = Math.Max(endUs, r.EndUs);
        }
        var tokens = source.Content.Tokens;
        for (int i = 0; i < tokens.Length; i++)
        {
            if (tokens[i].TimeRange is { IsValid: true } r)
                endUs = Math.Max(endUs, r.EndUs);
        }
        return endUs;
    }

    private static TokenGeometrySample? FindTokenGeometry(ImmutableArray<TokenGeometrySample> geometries, TokenFamilyTarget target)
    {
        for (int i = 0; i < geometries.Length; i++)
        {
            if (geometries[i].WithRuby == target)
                return geometries[i];
        }
        return null;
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
