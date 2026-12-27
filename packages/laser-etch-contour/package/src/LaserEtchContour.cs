using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record LaserEtchContourData(
    double EmitterHeightPx,
    double BeamWidthPx,
    double SparkSpreadPx,
    ColorRgba EtchColor,
    ColorRgba EraseBeamColor,
    Mesh2D EmitterMesh,
    ImmutableArray<GlowValue> EtchGlowTable,
    ImmutableArray<GlowValue> EraseGlowTable) : PreparedEffect;

public sealed class LaserEtchContour
    : IPureKaraokeEffect<LaserEtchContourData>,
      IPureVisualEffect<LaserEtchContourData>
{
    private const int GlowSteps = 24;
    private const long ExitDurationUs = 1_100_000L;

    private static readonly OutputId LaserHeadsOut = new("laserHeads");
    private static readonly OutputId LaserBeamsOut = new("laserBeams");
    private static readonly OutputId LaserSparksOut = new("laserSparks");

    private static readonly EmitterId ContourEmitter = new("contourMotes");
    private static readonly EmitterId SweepEmitter = new("sweepMotes");

    public LaserEtchContourData Declare(DeclareContext source)
    {
        double emitterHeightPx = source.Parameters.GetNumber("emitterHeightPx");
        double beamWidthPx = source.Parameters.GetNumber("beamWidthPx");
        double sparkSpreadPx = source.Parameters.GetNumber("sparkSpreadPx");
        ColorRgba etchColor = source.Parameters.GetColor("etchColor");
        ColorRgba eraseBeamColor = source.Parameters.GetColor("eraseBeamColor");

        Mesh2D emitterMesh = BuildEmitterHeadMesh(etchColor);

        var etchBuilder = ImmutableArray.CreateBuilder<GlowValue>(GlowSteps + 1);
        var eraseBuilder = ImmutableArray.CreateBuilder<GlowValue>(GlowSteps + 1);
        for (int i = 0; i <= GlowSteps; i++)
        {
            double t = i / (double)GlowSteps;
            etchBuilder.Add(new GlowValue(etchColor, Math.Clamp(0.22 + 0.72 * t, 0.0, 1.0), 6.0 + 10.0 * t, spreadPx: 0.8 + 1.4 * t));
            eraseBuilder.Add(new GlowValue(eraseBeamColor, Math.Clamp(0.95 * t, 0.0, 1.0), 10.0 + 8.0 * t, spreadPx: 1.5 * t));
        }

        TimeRange fullRange = new(0, source.ProjectDurationUs ?? 60_000_000L);
        RateTrack contourRate = new([new RateSegment(fullRange, 44.0, 44.0)], [fullRange]);
        RateTrack sweepRate = new([new RateSegment(fullRange, 64.0, 64.0)], [fullRange]);

        ParticleSpec contourSpec = new()
        {
            LifetimeUs = 360_000L,
            SizePx = 3.6,
            Color = etchColor,
            SeedStreamKey = "contourMotes",
            SpreadPx = Math.Max(1.0, sparkSpreadPx * 0.14),
            Velocity = new Vector2(0.0, -24.0),
            Rendering = ParticleRenderMode.Custom,
            Motion = new ParticleMotion
            {
                Acceleration = new Vector2(0.0, 95.0),
                Opacity = new ParticleAgeCurve(0.95, 0.0, Curves.EaseOutCurve),
                Size = new ParticleAgeCurve(1.0, 0.2, Curves.LinearCurve),
            },
        };

        ParticleSpec sweepSpec = new()
        {
            LifetimeUs = 400_000L,
            SizePx = 4.4,
            Color = etchColor,
            SeedStreamKey = "sweepMotes",
            SpreadPx = Math.Max(1.2, sparkSpreadPx * 0.22),
            Velocity = new Vector2(0.0, -34.0),
            Rendering = ParticleRenderMode.Custom,
            Motion = new ParticleMotion
            {
                Acceleration = new Vector2(0.0, 165.0),
                Opacity = new ParticleAgeCurve(1.0, 0.0, Curves.EaseOutCurve),
                Size = new ParticleAgeCurve(1.15, 0.18, Curves.LinearCurve),
            },
        };

        CursorEmissionPlan contourPlan = new(
            ContourEmitter,
            contourRate,
            contourSpec,
            CursorAnchorMode.AdvanceCenter,
            BridgePolicy.Jump)
        {
            Source = EmitterSource.GlyphOutline(),
            Attachment = Attachment.FollowTarget,
            HoldLastAnchor = true,
        };

        CursorEmissionPlan sweepPlan = new(
            SweepEmitter,
            sweepRate,
            sweepSpec,
            CursorAnchorMode.AdvanceCenter,
            BridgePolicy.Jump)
        {
            Source = EmitterSource.SweepInk(),
            Attachment = Attachment.DetachAtBirth,
        };

        ParticleSchedule particles = new([contourPlan, sweepPlan], []);

        return new LaserEtchContourData(
            emitterHeightPx,
            beamWidthPx,
            sparkSpreadPx,
            etchColor,
            eraseBeamColor,
            emitterMesh,
            etchBuilder.MoveToImmutable(),
            eraseBuilder.MoveToImmutable())
        {
            Particles = particles,
            VisualOutputs =
            [
                new VisualOutputDeclaration(LaserHeadsOut, VisualPrimitiveKind.Instances, VisualLayer.Foreground, 128),
                new VisualOutputDeclaration(LaserBeamsOut, VisualPrimitiveKind.Segments, OverlayLayer.AboveText),
                new VisualOutputDeclaration(LaserSparksOut, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, LaserEtchContourData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var loads = frame.LineLoads;

        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            BindingId bindingId = load.Line.BindingId;
            var units = frame.Text.Select().InLoad(bindingId).IndependentOnly().InVisualOrder();

            if (load.Phase == TextLinePhase.ExitReplica)
            {
                double exitU = Math.Clamp(load.ExitProgress, 0.0, 1.0);
                int lineCount = 0;
                for (int j = 0; j < tokens.Length; j++)
                {
                    if (tokens[j].BindingId == bindingId)
                        lineCount++;
                }

                int idx = 0;
                for (int i = 0; i < tokens.Length; i++)
                {
                    var token = tokens[i];
                    if (token.BindingId != bindingId)
                        continue;

                    double tokenStart = lineCount > 1 ? 0.68 * (idx / (double)(lineCount - 1)) : 0.0;
                    double tokenDur = 0.32;
                    double localU = Math.Clamp((exitU - tokenStart) / tokenDur, 0.0, 1.0);
                    idx++;

                    double alpha = localU >= 1.0 ? 0.0 : Math.Clamp(1.0 - Curves.EaseOut(localU), 0.0, 1.0);
                    output.MultiplyOpacity(token.WithRuby, alpha);

                    if (localU > 0.0 && localU < 0.95)
                    {
                        double flare = Math.Sin(localU * Math.PI);
                        int bucket = Math.Clamp((int)Math.Round(flare * GlowSteps), 1, GlowSteps);
                        output.SetGlow(token.WithRuby, TextState.Both, data.EraseGlowTable[bucket]);
                        double jitterY = -3.0 * flare;
                        output.AppendTransform(token.WithRuby, Affine2.Translation(0.0, jitterY));
                    }
                    else
                    {
                        output.MultiplyOpacity(token.WithRuby, 0.0);
                    }
                }
                continue;
            }

            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(bindingId);
            long revealUs = pres?.RevealTimeUs ?? load.RevealTimeUs;
            long? firstSingUs = null;
            for (int j = 0; j < tokens.Length; j++)
            {
                if (tokens[j].BindingId != bindingId)
                    continue;
                if (tokens[j].Performance.TimeRange is { } tr)
                {
                    if (firstSingUs is null || tr.StartUs < firstSingUs.Value)
                        firstSingUs = tr.StartUs;
                }
            }

            long availUs = firstSingUs is { } fs && fs > revealUs ? fs - revealUs : 450_000L;
            long enterWindowUs = Math.Max(140_000L, Math.Min(480_000L, (long)(availUs * 0.85)));

            // Precision cluster-by-cluster laser-boot scan entrance
            int unitCount = units.Length;
            for (int u = 0; u < unitCount; u++)
            {
                var unit = units[u];
                double stagger = unitCount > 1 ? 0.55 * (u / (double)(unitCount - 1)) : 0.0;
                long uStart = revealUs + (long)(enterWindowUs * stagger);
                long uDur = Math.Max(80_000L, (long)(enterWindowUs * 0.45));
                double uProg = frame.TimeUs <= uStart ? 0.0 : Math.Clamp((frame.TimeUs - uStart) / (double)uDur, 0.0, 1.0);
                double uAlpha = uProg >= 1.0 ? 1.0 : Math.Clamp(Curves.EaseOut(uProg), 0.0, 1.0);
                output.MultiplyOpacity(unit.Target, uAlpha);
            }

            // Active contour cooling etched neon-cyan rim glow driven by real Shapes + Sweep ink spans
            for (int i = 0; i < tokens.Length; i++)
            {
                var token = tokens[i];
                if (token.BindingId != bindingId)
                    continue;

                double etchGlow = 0.0;
                for (int u = 0; u < units.Length; u++)
                {
                    var unit = units[u];
                    if (!BelongsToToken(unit, token.TokenId))
                        continue;

                    if (frame.Shapes.TryGetOutline(unit, out var outline) && outline is not null && outline.TotalLength > 0.0)
                    {
                        var sweep = frame.Sweep.Get(unit.Target);
                        if (sweep.IsAvailable)
                        {
                            var spans = sweep.GetInkSpans(unit);
                            if (spans.Length > 0)
                            {
                                double spanHeat = Math.Min(1.0, 0.50 + 0.25 * spans.Length);
                                if (spanHeat > etchGlow)
                                    etchGlow = spanHeat;
                            }
                        }
                    }
                }

                if (token.Performance.IsCurrent && token.Performance.Progress is { } prog)
                {
                    double pulse = 0.55 + 0.45 * Math.Sin(Math.Clamp(prog, 0.0, 1.0) * Math.PI);
                    etchGlow = Math.Max(etchGlow, pulse);
                }
                else if (token.Performance.IsSung)
                {
                    // Cooling etched neon-cyan residual glow
                    etchGlow = Math.Max(etchGlow, 0.26);
                }

                if (etchGlow > 0.02)
                {
                    int bucket = Math.Clamp((int)Math.Round(etchGlow * GlowSteps), 0, GlowSteps);
                    output.SetGlow(token.WithRuby, TextState.Sung, data.EtchGlowTable[bucket]);
                }
            }
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, LaserEtchContourData data, VisualOutput output)
    {
        var headTransforms = ImmutableArray.CreateBuilder<Affine2>();
        var segs = ImmutableArray.CreateBuilder<Segment>();
        var dots = ImmutableArray.CreateBuilder<Dot>();

        var lines = frame.FinalGeometry.Lines;
        var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
        var geoms = frame.FinalGeometry.Tokens;
        var alive = frame.Particles.Alive;

        // 1. Render ballistic molten sparks from all alive GlyphOutline & SweepInk Custom particles
        for (int i = 0; i < alive.Length; i++)
        {
            var p = alive[i];
            if (p.Rendering != ParticleRenderMode.Custom)
                continue;

            double lifeSpan = p.DeathUs > p.BirthUs ? (p.DeathUs - p.BirthUs) : 1.0;
            double age = Math.Clamp((frame.TimeUs - p.BirthUs) / lifeSpan, 0.0, 1.0);
            double fade = Math.Clamp((1.0 - age) * Math.Min(1.0, age * 8.0 + 0.35), 0.0, 1.0);
            if (fade <= 0.02)
                continue;

            bool isSweep = p.Id.EmitterId == SweepEmitter;
            ulong seq = p.Id.Origin is ParticleOrigin.Continuous c ? (ulong)c.SequenceStartingAt1 : (ulong)i;
            double ang = frame.Random.GetUnitDouble("sparkAng", seq ^ (ulong)p.BirthUs) * Math.PI * 2.0;
            double radialDist = data.SparkSpreadPx * age * (0.45 + 0.65 * frame.Random.GetUnitDouble("sparkSpeed", seq));
            Point2 sparkPos = new(
                p.Position.X + Math.Cos(ang) * radialDist,
                p.Position.Y + Math.Sin(ang) * radialDist * 0.85);

            ColorRgba hotCore = new(1.0, 0.98, 0.88, Math.Clamp(fade * 0.95, 0.0, 1.0));
            ColorRgba sparkTint = isSweep
                ? new ColorRgba(data.EtchColor.Red, data.EtchColor.Green, data.EtchColor.Blue, Math.Clamp(fade * 0.9, 0.0, 1.0))
                : new ColorRgba(0.45, 0.95, 1.0, Math.Clamp(fade * 0.72, 0.0, 1.0));

            double rad = Math.Max(0.7, (p.SizePx * 0.42) * (1.0 - 0.65 * age));
            dots.Add(new Dot(sparkPos, rad, age < 0.30 ? hotCore : sparkTint));

            if (isSweep && age < 0.75)
            {
                double streakLen = (4.0 + data.SparkSpreadPx * 0.35) * (1.0 - age);
                Vector2 dir = new(Math.Cos(ang), Math.Sin(ang));
                segs.Add(new Segment(
                    new Point2(sparkPos.X - dir.X * streakLen * 0.7, sparkPos.Y - dir.Y * streakLen * 0.7),
                    new Point2(sparkPos.X + dir.X * streakLen * 0.3, sparkPos.Y + dir.Y * streakLen * 0.3),
                    Math.Max(0.7, 1.6 * (1.0 - age)),
                    sparkTint));
            }
        }

        // 2. Per-line overhead optical laser head + converging beams onto active glyph contour points
        for (int l = 0; l < lines.Length; l++)
        {
            var lineGeom = lines[l];
            BindingId bindingId = lineGeom.Target.BindingId;
            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(bindingId);
            if (pres is null)
                continue;

            Rect2 lineRect = lineGeom.BaseGeometry.ProjectBounds(lineGeom.BaseGeometry.InkBounds ?? lineGeom.BaseGeometry.AdvanceBounds);
            if (lineRect.Width <= 1.0 || lineRect.Height <= 1.0)
                continue;

            bool isExiting = pres.HideTimeUs is { } hideUs && frame.TimeUs >= hideUs;
            double emitterY = Math.Max(22.0, lineRect.Top - data.EmitterHeightPx);

            if (isExiting)
            {
                double exitU = Math.Clamp((frame.TimeUs - pres.HideTimeUs!.Value) / (double)ExitDurationUs, 0.0, 1.0);
                if (exitU >= 0.98)
                    continue;

                double scanX = lineRect.Left + lineRect.Width * exitU;
                Point2 emitterPos = new(scanX, emitterY);
                headTransforms.Add(Affine2.Translation(emitterPos.X, emitterPos.Y));
                DrawHeadHousingSegments(segs, dots, emitterPos, data.EraseBeamColor, 1.0 - exitU * 0.3);

                // Find eroding token under the deconstruction laser sweep
                Point2 targetPt = new(scanX, lineRect.Center.Y);
                int lineTokenCount = 0;
                for (int j = 0; j < tokens.Length; j++)
                {
                    if (tokens[j].BindingId == bindingId)
                        lineTokenCount++;
                }

                int idx = 0;
                for (int i = 0; i < tokens.Length; i++)
                {
                    var token = tokens[i];
                    if (token.BindingId != bindingId)
                        continue;

                    double tokenStart = lineTokenCount > 1 ? 0.68 * (idx / (double)(lineTokenCount - 1)) : 0.0;
                    double localU = Math.Clamp((exitU - tokenStart) / 0.32, 0.0, 1.0);
                    idx++;

                    if (localU > 0.02 && localU < 0.96)
                    {
                        for (int g = 0; g < geoms.Length; g++)
                        {
                            if (geoms[g].WithRuby != token.WithRuby)
                                continue;
                            if (geoms[g].BaseGeometry.InkBounds is { } ink && ink.Width > 0.0)
                            {
                                Point2 localPt = new(
                                    ink.Left + ink.Width * localU,
                                    ink.Top + ink.Height * (0.25 + 0.5 * Math.Abs(Math.Sin(localU * Math.PI * 2.0))));
                                targetPt = geoms[g].BaseGeometry.MapPoint(localPt);
                            }
                            break;
                        }
                        break;
                    }
                }

                double beamFade = Math.Clamp(Math.Sin(Math.Clamp(exitU, 0.05, 0.95) * Math.PI) * 1.35, 0.2, 1.0);
                DrawLaserBeamWithHotspot(segs, dots, emitterPos, targetPt, data.EraseBeamColor, data.BeamWidthPx * 1.15, beamFade);
                continue;
            }

            // Active singing contour engraving
            bool hasCurrentToken = false;
            Point2 fallbackTarget = lineRect.Center;
            for (int i = 0; i < tokens.Length; i++)
            {
                var token = tokens[i];
                if (token.BindingId != bindingId)
                    continue;
                if (token.Performance.IsCurrent && token.Performance.Progress is { } prog)
                {
                    hasCurrentToken = true;
                    for (int g = 0; g < geoms.Length; g++)
                    {
                        if (geoms[g].WithRuby != token.WithRuby)
                            continue;
                        if (geoms[g].BaseGeometry.InkBounds is { } ink && ink.Width > 0.0)
                        {
                            Point2 localPt = new(
                                ink.Left + ink.Width * Math.Clamp(prog, 0.05, 0.95),
                                ink.Top + ink.Height * (0.30 + 0.40 * Math.Sin(prog * Math.PI)));
                            fallbackTarget = geoms[g].BaseGeometry.MapPoint(localPt);
                        }
                        break;
                    }
                    break;
                }
            }

            if (!hasCurrentToken)
                continue;

            // Collect up to 3 freshest contour points on this line from SweepInk / GlyphOutline particles
            Point2 hit0 = fallbackTarget;
            Point2 hit1 = fallbackTarget;
            Point2 hit2 = fallbackTarget;
            long birth0 = -1;
            long birth1 = -1;
            long birth2 = -1;
            int hitCount = 0;

            for (int i = 0; i < alive.Length; i++)
            {
                var p = alive[i];
                if (p.Rendering != ParticleRenderMode.Custom)
                    continue;
                if (p.Source.BindingId != bindingId)
                    continue;
                if (frame.TimeUs - p.BirthUs > 150_000L)
                    continue;

                if (p.BirthUs >= birth0)
                {
                    birth2 = birth1; hit2 = hit1;
                    birth1 = birth0; hit1 = hit0;
                    birth0 = p.BirthUs; hit0 = p.Position;
                    if (hitCount < 3) hitCount++;
                }
                else if (p.BirthUs >= birth1)
                {
                    birth2 = birth1; hit2 = hit1;
                    birth1 = p.BirthUs; hit1 = p.Position;
                    if (hitCount < 3) hitCount++;
                }
                else if (p.BirthUs >= birth2)
                {
                    birth2 = p.BirthUs; hit2 = p.Position;
                    if (hitCount < 3) hitCount++;
                }
            }

            if (hitCount == 0)
            {
                hit0 = fallbackTarget;
                hitCount = 1;
            }

            double avgX = hit0.X;
            if (hitCount == 2) avgX = (hit0.X + hit1.X) * 0.5;
            else if (hitCount >= 3) avgX = (hit0.X + hit1.X + hit2.X) / 3.0;

            Point2 activeEmitterPos = new(avgX, emitterY);
            headTransforms.Add(Affine2.Translation(activeEmitterPos.X, activeEmitterPos.Y));
            DrawHeadHousingSegments(segs, dots, activeEmitterPos, data.EtchColor, 1.0);

            DrawLaserBeamWithHotspot(segs, dots, activeEmitterPos, hit0, data.EtchColor, data.BeamWidthPx, 1.0);
            if (hitCount >= 2)
                DrawLaserBeamWithHotspot(segs, dots, activeEmitterPos, hit1, data.EtchColor, data.BeamWidthPx * 0.72, 0.72);
            if (hitCount >= 3)
                DrawLaserBeamWithHotspot(segs, dots, activeEmitterPos, hit2, data.EtchColor, data.BeamWidthPx * 0.55, 0.52);
        }

        output.DrawInstances(
            LaserHeadsOut,
            data.EmitterMesh,
            headTransforms.Count == 0 ? ImmutableArray<Affine2>.Empty : headTransforms.ToImmutable());
        output.DrawSegments(
            LaserBeamsOut,
            segs.Count == 0 ? ImmutableArray<Segment>.Empty : segs.ToImmutable(),
            OverlayLayer.AboveText);
        output.DrawDots(
            LaserSparksOut,
            dots.Count == 0 ? ImmutableArray<Dot>.Empty : dots.ToImmutable(),
            OverlayLayer.AboveText);
    }

    private static void DrawHeadHousingSegments(
        ImmutableArray<Segment>.Builder segs,
        ImmutableArray<Dot>.Builder dots,
        Point2 pos,
        ColorRgba accent,
        double intensity)
    {
        double a = Math.Clamp(intensity, 0.0, 1.0);
        ColorRgba bracketCol = new(accent.Red, accent.Green, accent.Blue, 0.85 * a);
        ColorRgba coreCol = new(0.95, 0.99, 1.0, a);

        segs.Add(new Segment(new Point2(pos.X - 16.0, pos.Y - 4.0), new Point2(pos.X + 16.0, pos.Y - 4.0), 1.6, bracketCol));
        segs.Add(new Segment(new Point2(pos.X - 12.0, pos.Y + 4.0), new Point2(pos.X, pos.Y + 10.0), 1.4, bracketCol));
        segs.Add(new Segment(new Point2(pos.X + 12.0, pos.Y + 4.0), new Point2(pos.X, pos.Y + 10.0), 1.4, bracketCol));
        dots.Add(new Dot(new Point2(pos.X, pos.Y + 8.0), 3.4, coreCol));
    }

    private static void DrawLaserBeamWithHotspot(
        ImmutableArray<Segment>.Builder segs,
        ImmutableArray<Dot>.Builder dots,
        Point2 emitterPos,
        Point2 hitPos,
        ColorRgba beamColor,
        double beamWidthPx,
        double intensity)
    {
        Point2 nozzle = new(emitterPos.X, emitterPos.Y + 8.0);
        double a = Math.Clamp(intensity, 0.0, 1.0);

        ColorRgba outerCol = new(beamColor.Red, beamColor.Green, beamColor.Blue, 0.34 * a);
        ColorRgba midCol = new(beamColor.Red, beamColor.Green, beamColor.Blue, 0.78 * a);
        ColorRgba whiteHot = new(
            Math.Min(1.0, beamColor.Red * 0.35 + 0.65),
            Math.Min(1.0, beamColor.Green * 0.35 + 0.65),
            Math.Min(1.0, beamColor.Blue * 0.35 + 0.65),
            0.98 * a);

        segs.Add(new Segment(nozzle, hitPos, Math.Max(1.6, beamWidthPx * 2.8), outerCol));
        segs.Add(new Segment(nozzle, hitPos, Math.Max(1.0, beamWidthPx * 1.4), midCol));
        segs.Add(new Segment(nozzle, hitPos, Math.Max(0.7, beamWidthPx * 0.62), whiteHot));

        // Blinding focal hotspot + optical diffraction cross at the exact glyph contour hit
        dots.Add(new Dot(hitPos, Math.Max(3.5, beamWidthPx * 3.6), outerCol));
        dots.Add(new Dot(hitPos, Math.Max(2.0, beamWidthPx * 1.9), midCol));
        dots.Add(new Dot(hitPos, Math.Max(1.1, beamWidthPx * 0.95), whiteHot));

        double arm = (6.0 + beamWidthPx * 3.2) * a;
        segs.Add(new Segment(new Point2(hitPos.X - arm, hitPos.Y), new Point2(hitPos.X + arm, hitPos.Y), 1.2, whiteHot));
        segs.Add(new Segment(new Point2(hitPos.X, hitPos.Y - arm), new Point2(hitPos.X, hitPos.Y + arm), 1.2, whiteHot));
    }

    private static Mesh2D BuildEmitterHeadMesh(ColorRgba accent)
    {
        ColorRgba darkBody = new(0.10, 0.16, 0.22, 0.92);
        ColorRgba rim = new(accent.Red, accent.Green, accent.Blue, 0.88);
        ColorRgba lens = new(0.95, 0.99, 1.0, 0.98);

        ImmutableArray<Vertex2> vertices =
        [
            new Vertex2(new Vector2(-18f, -6f), new Vector2(0f, 0f), darkBody),
            new Vertex2(new Vector2(18f, -6f), new Vector2(1f, 0f), darkBody),
            new Vertex2(new Vector2(10f, 4f), new Vector2(0.8f, 0.6f), rim),
            new Vertex2(new Vector2(-10f, 4f), new Vector2(0.2f, 0.6f), rim),
            new Vertex2(new Vector2(0f, 11f), new Vector2(0.5f, 1f), lens),
        ];

        ImmutableArray<int> indices =
        [
            0, 1, 2,
            0, 2, 3,
            3, 2, 4,
        ];

        return new Mesh2D(vertices, indices);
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
