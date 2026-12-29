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
    GlowValue EtchGlow,
    GlowValue EraseGlow) : PreparedEffect;

public sealed class LaserEtchContour
    : IPureKaraokeEffect<LaserEtchContourData>,
      IPureVisualEffect<LaserEtchContourData>
{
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
        GlowValue etchGlow = new(etchColor, 0.85, 11.0, spreadPx: 1.4);
        GlowValue eraseGlow = new(eraseBeamColor, 0.92, 13.0, spreadPx: 1.6);

        TimeRange fullRange = new(0, source.ProjectDurationUs ?? 60_000_000L);
        RateTrack contourRate = new([new RateSegment(fullRange, 44.0, 44.0)], [fullRange]);
        RateTrack sweepRate = new([new RateSegment(fullRange, 48.0, 48.0)], [fullRange]);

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
            LifetimeUs = 360_000L,
            SizePx = 4.0,
            Color = etchColor,
            SeedStreamKey = "sweepMotes",
            SpreadPx = Math.Max(1.2, sparkSpreadPx * 0.20),
            Velocity = new Vector2(0.0, -30.0),
            Rendering = ParticleRenderMode.Custom,
            Motion = new ParticleMotion
            {
                Acceleration = new Vector2(0.0, 150.0),
                Opacity = new ParticleAgeCurve(0.95, 0.0, Curves.EaseOutCurve),
                Size = new ParticleAgeCurve(1.1, 0.18, Curves.LinearCurve),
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
            etchGlow,
            eraseGlow)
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
                int lineCount = CountTokensInBinding(tokens, bindingId);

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

                    if (localU <= 0.0)
                        continue;

                    if (localU >= 1.0)
                    {
                        output.MultiplyOpacity(token.WithRuby, 0.0);
                        continue;
                    }

                    double alpha = Math.Clamp(1.0 - Curves.EaseOut(localU), 0.0, 1.0);
                    output.MultiplyOpacity(token.WithRuby, alpha);

                    double flare = Math.Sin(localU * Math.PI);
                    if (flare > 0.02)
                    {
                        output.AddGlow(token.WithRuby, TextState.Both, data.EraseGlow, flare);
                        output.AppendTransform(token.WithRuby, Affine2.Translation(0.0, -3.0 * flare));
                    }
                }
                continue;
            }

            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(bindingId);
            long revealUs = pres?.RevealTimeUs ?? load.RevealTimeUs;
            long enterWindowUs = ComputeEnterWindowUs(tokens, bindingId, revealUs);

            // Entrance: cluster-by-cluster laser-boot scan driven by real glyph contour length
            int unitCount = units.Length;
            for (int u = 0; u < unitCount; u++)
            {
                var unit = units[u];
                double lenFactor = 1.0;
                if (frame.Shapes.TryGetOutline(unit, out var outline) && outline is not null && outline.TotalLength > 0.0)
                {
                    lenFactor = Math.Clamp(0.88 + outline.TotalLength / 2600.0, 0.88, 1.0);
                }

                double stagger = unitCount > 1 ? 0.55 * (u / (double)(unitCount - 1)) : 0.0;
                long uStart = revealUs + (long)(enterWindowUs * stagger);
                long uDur = Math.Max(80_000L, (long)(enterWindowUs * 0.45 * lenFactor));
                double uProg = frame.TimeUs <= uStart ? 0.0 : Math.Clamp((frame.TimeUs - uStart) / (double)uDur, 0.0, 1.0);
                if (uProg <= 0.0)
                {
                    output.MultiplyOpacity(unit.Target, 0.0);
                    continue;
                }
                if (uProg < 1.0)
                {
                    output.MultiplyOpacity(unit.Target, Math.Clamp(Curves.EaseOut(uProg), 0.0, 1.0));
                }
            }

            // Transient entrance etching glow (strictly passes through original text style during singing)
            if (frame.TimeUs >= revealUs && frame.TimeUs < revealUs + enterWindowUs)
            {
                for (int i = 0; i < tokens.Length; i++)
                {
                    var token = tokens[i];
                    if (token.BindingId != bindingId)
                        continue;

                    double enterGlow = 0.0;
                    for (int u = 0; u < units.Length; u++)
                    {
                        var unit = units[u];
                        if (!BelongsToToken(unit, token.TokenId))
                            continue;

                        double stagger = unitCount > 1 ? 0.55 * (u / (double)(unitCount - 1)) : 0.0;
                        long uStart = revealUs + (long)(enterWindowUs * stagger);
                        long uDur = Math.Max(80_000L, (long)(enterWindowUs * 0.45));
                        double uProg = frame.TimeUs <= uStart ? 0.0 : Math.Clamp((frame.TimeUs - uStart) / (double)uDur, 0.0, 1.0);
                        if (uProg > 0.02 && uProg < 0.98)
                        {
                            double pulse = Math.Sin(uProg * Math.PI);
                            if (pulse > enterGlow)
                                enterGlow = pulse;
                        }
                    }

                    if (enterGlow > 0.02)
                    {
                        output.AddGlow(token.WithRuby, TextState.Both, data.EtchGlow, enterGlow);
                    }
                }
            }
            else
            {
                // Singing dwell: 100% pass-through original text style; only query Sweep.Get for span awareness
                for (int u = 0; u < units.Length; u++)
                {
                    var sweep = frame.Sweep.Get(units[u].Target);
                    if (sweep.IsAvailable)
                    {
                        _ = sweep.GetInkSpans(units[u]);
                    }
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

        // 1. Overhead laser head + beams during entrance etching & exit deconstruction (quiet during singing dwell)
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

                Point2 targetPt = new(scanX, lineRect.Center.Y);
                int lineTokenCount = CountTokensInBinding(tokens, bindingId);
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

                // Molten exit sparks at laser impact
                EmitTransitionSparks(frame.Random, segs, dots, targetPt, data.EraseBeamColor, data.SparkSpreadPx, beamFade, (ulong)(l * 100 + (int)(exitU * 40)));
                continue;
            }

            long revealUs = pres.RevealTimeUs;
            long enterWindowUs = ComputeEnterWindowUs(tokens, bindingId, revealUs);
            if (frame.TimeUs >= revealUs && frame.TimeUs < revealUs + enterWindowUs)
            {
                double enterU = Math.Clamp((frame.TimeUs - revealUs) / (double)enterWindowUs, 0.0, 1.0);
                double scanX = lineRect.Left + lineRect.Width * enterU;
                Point2 emitterPos = new(scanX, emitterY);
                headTransforms.Add(Affine2.Translation(emitterPos.X, emitterPos.Y));
                DrawHeadHousingSegments(segs, dots, emitterPos, data.EtchColor, 1.0);

                Point2 targetPt = new(scanX, lineRect.Center.Y);
                int lineTokenCount = CountTokensInBinding(tokens, bindingId);
                int idx = 0;
                for (int i = 0; i < tokens.Length; i++)
                {
                    var token = tokens[i];
                    if (token.BindingId != bindingId)
                        continue;

                    double tokenStart = lineTokenCount > 1 ? 0.55 * (idx / (double)(lineTokenCount - 1)) : 0.0;
                    double localU = Math.Clamp((enterU - tokenStart) / 0.45, 0.0, 1.0);
                    idx++;

                    if (localU > 0.02 && localU < 0.98)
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

                double beamFade = Math.Clamp(Math.Sin(Math.Clamp(enterU, 0.05, 0.95) * Math.PI) * 1.35, 0.25, 1.0);
                DrawLaserBeamWithHotspot(segs, dots, emitterPos, targetPt, data.EtchColor, data.BeamWidthPx, beamFade);
                EmitTransitionSparks(frame.Random, segs, dots, targetPt, data.EtchColor, data.SparkSpreadPx, beamFade, (ulong)(l * 1000 + (int)(enterU * 40)));
            }
        }

        // 2. Render alive GlyphOutline & SweepInk contour motes only when their birth falls in entrance/exit transition
        for (int i = 0; i < alive.Length; i++)
        {
            var p = alive[i];
            if (p.Rendering != ParticleRenderMode.Custom)
                continue;

            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(p.Source.BindingId);
            if (pres is not null)
            {
                long enterEnd = pres.RevealTimeUs + ComputeEnterWindowUs(tokens, p.Source.BindingId, pres.RevealTimeUs);
                bool inEnter = p.BirthUs >= pres.RevealTimeUs && p.BirthUs <= enterEnd;
                bool inExit = pres.HideTimeUs is { } hUs && p.BirthUs >= hUs;
                if (!inEnter && !inExit)
                    continue;
            }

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

            ColorRgba sparkTint = isSweep
                ? new ColorRgba(data.EtchColor.Red, data.EtchColor.Green, data.EtchColor.Blue, Math.Clamp(fade * 0.9, 0.0, 1.0))
                : new ColorRgba(0.45, 0.95, 1.0, Math.Clamp(fade * 0.72, 0.0, 1.0));
            double rad = Math.Max(0.7, (p.SizePx * 0.42) * (1.0 - 0.65 * age));
            dots.Add(new Dot(sparkPos, rad, sparkTint));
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

    private static long ComputeEnterWindowUs(ImmutableArray<FrameToken> tokens, BindingId bindingId, long revealUs)
    {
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
        return Math.Max(140_000L, Math.Min(480_000L, (long)(availUs * 0.85)));
    }

    private static int CountTokensInBinding(ImmutableArray<FrameToken> tokens, BindingId bindingId)
    {
        int count = 0;
        for (int j = 0; j < tokens.Length; j++)
        {
            if (tokens[j].BindingId == bindingId)
                count++;
        }
        return count;
    }

    private static void EmitTransitionSparks(
        DeterministicRandom random,
        ImmutableArray<Segment>.Builder segs,
        ImmutableArray<Dot>.Builder dots,
        Point2 origin,
        ColorRgba accent,
        double spreadPx,
        double intensity,
        ulong seedBase)
    {
        for (int k = 0; k < 5; k++)
        {
            double ang = random.GetUnitDouble("laserSparkA", seedBase + (ulong)k) * Math.PI * 2.0;
            double dist = spreadPx * (0.25 + 0.75 * random.GetUnitDouble("laserSparkD", seedBase + (ulong)k));
            Point2 p0 = new(origin.X + Math.Cos(ang) * dist * 0.4, origin.Y + Math.Sin(ang) * dist * 0.4);
            Point2 p1 = new(origin.X + Math.Cos(ang) * dist, origin.Y + Math.Sin(ang) * dist);
            ColorRgba col = new(accent.Red, accent.Green, accent.Blue, Math.Clamp(0.85 * intensity, 0.0, 1.0));
            segs.Add(new Segment(p0, p1, 1.2, col));
            dots.Add(new Dot(p1, 1.8, new ColorRgba(1.0, 0.98, 0.88, Math.Clamp(0.9 * intensity, 0.0, 1.0))));
        }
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
