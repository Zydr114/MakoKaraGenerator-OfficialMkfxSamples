using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record SumiBrushRibbonData(
    double RibbonWidthPx,
    int BristleCount,
    double SplatterIntensity,
    double PeakScale,
    ColorRgba InkColor,
    ColorRgba SheenColor,
    ColorRgba BristleColor,
    ImmutableArray<GlowValue> GlowTable) : PreparedEffect;

public sealed class SumiBrushRibbon : IPureKaraokeEffect<SumiBrushRibbonData>, IPureVisualEffect<SumiBrushRibbonData>
{
    private const int GlowSteps = 32;
    private const long EnterDurationUs = 360_000L;
    private const long VisualExitFadeUs = 750_000L;

    private static readonly OutputId BrushRibbonOutput = new("brushRibbon");
    private static readonly OutputId SheenRibbonOutput = new("sheenRibbon");
    private static readonly OutputId FlyWhiteOutput = new("flyWhite");
    private static readonly OutputId InkDropsOutput = new("inkDrops");

    public SumiBrushRibbonData Declare(DeclareContext source)
    {
        double ribbonWidthPx = source.Parameters.GetNumber("ribbonWidthPx");
        int bristleCount = Math.Clamp((int)Math.Round(source.Parameters.GetNumber("bristleCount")), 1, 8);
        double splatterIntensity = source.Parameters.GetNumber("splatterIntensity");
        double peakScale = source.Parameters.GetNumber("peakScale");
        double glowBlurPx = source.Parameters.GetNumber("glowBlurPx");
        ColorRgba inkColor = source.Parameters.GetColor("inkColor");
        ColorRgba sheenColor = source.Parameters.GetColor("sheenColor");
        ColorRgba bristleColor = source.Parameters.GetColor("bristleColor");

        ImmutableArray<GlowValue> glowTable = ImmutableArray<GlowValue>.Empty;
        if (glowBlurPx > 0.0 && sheenColor.Alpha > 0.0)
        {
            var builder = ImmutableArray.CreateBuilder<GlowValue>(GlowSteps + 1);
            for (int i = 0; i <= GlowSteps; i++)
            {
                double t = i / (double)GlowSteps;
                builder.Add(new GlowValue(sheenColor, Math.Clamp(0.65 * sheenColor.Alpha * t, 0.0, 1.0), glowBlurPx, spreadPx: 1.2 * t));
            }
            glowTable = builder.MoveToImmutable();
        }

        return new SumiBrushRibbonData(
            ribbonWidthPx,
            bristleCount,
            splatterIntensity,
            peakScale,
            inkColor,
            sheenColor,
            bristleColor,
            glowTable)
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(BrushRibbonOutput, VisualPrimitiveKind.Ribbon, VisualLayer.BehindLine, 8192),
                new VisualOutputDeclaration(SheenRibbonOutput, VisualPrimitiveKind.Ribbon, VisualLayer.BetweenStrokeAndFill, 8192),
                new VisualOutputDeclaration(FlyWhiteOutput, VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
                new VisualOutputDeclaration(InkDropsOutput, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, SumiBrushRibbonData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var loads = frame.LineLoads;
        var geometries = frame.Geometry;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            TextLineLoad? load = null;
            for (int l = 0; l < loads.Length; l++)
            {
                if (loads[l].Line.BindingId == token.BindingId)
                {
                    load = loads[l];
                    break;
                }
            }

            if (load is { Phase: TextLinePhase.ExitReplica })
            {
                double u = Math.Clamp(load.ExitProgress, 0.0, 1.0);
                double alpha = u >= 1.0 ? 0.0 : Math.Clamp(1.0 - u * u, 0.0, 1.0);
                output.MultiplyOpacity(token.WithRuby, alpha);
                if (alpha > 0.0)
                {
                    output.AppendTransform(token.WithRuby, Affine2.Translation(22.0 * u, -10.0 * u * u + 14.0 * u));
                }
                continue;
            }

            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);
            long revealUs = pres?.RevealTimeUs ?? 0L;
            long enterElapsed = frame.TimeUs - revealUs;
            if (enterElapsed < EnterDurationUs)
            {
                double u = Math.Clamp(enterElapsed / (double)EnterDurationUs, 0.0, 1.0);
                double ease = Ease.OutCubic(u);
                output.MultiplyOpacity(token.WithRuby, Math.Clamp(ease, 0.0, 1.0));
                output.AppendTransform(token.WithRuby, Affine2.Translation(-12.0 * (1.0 - ease), 10.0 * (1.0 - ease)));
            }

            if (!token.Performance.IsCurrent || token.Performance.Progress is not { } progress)
                continue;

            double clampedP = Math.Clamp(progress, 0.0, 1.0);
            double envelope = Math.Sin(clampedP * Math.PI);
            if (envelope <= 1e-4)
                continue;

            for (int g = 0; g < geometries.Length; g++)
            {
                var geometry = geometries[g];
                if (geometry.WithRuby != token.WithRuby || !geometry.BaseGeometry.CanTransformIndependently)
                    continue;

                if (data.PeakScale > 1.001)
                {
                    double scale = Math.Max(0.05, 1.0 + (data.PeakScale - 1.0) * envelope);
                    double motionScale = Math.Clamp((data.PeakScale - 1.0) / 0.08, 0.0, 1.5);
                    double tilt = 0.03 * motionScale * Math.Sin(clampedP * Math.PI * 2.0);
                    Point2 pivot = geometry.BaseGeometry.AdvanceBounds.Center;
                    Affine2 scaleMat = Affine2.ScaleAt(scale, pivot);
                    Affine2 liftMat = Affine2.Translation(0.0, -4.0 * motionScale * envelope);
                    Affine2 shearMat = new(1.0, 0.0, tilt, 1.0, -tilt * pivot.Y, 0.0);
                    output.AppendTransform(token.WithRuby, liftMat.Compose(shearMat.Compose(scaleMat)));
                }

                if (!data.GlowTable.IsEmpty)
                {
                    int bucket = Math.Clamp((int)Math.Round(envelope * GlowSteps), 1, GlowSteps);
                    output.SetGlow(token.WithRuby, TextState.Sung, data.GlowTable[bucket]);
                }
                break;
            }
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, SumiBrushRibbonData data, VisualOutput output)
    {
        var lines = frame.FinalGeometry.Lines;
        var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
        var geoms = frame.FinalGeometry.Tokens;

        var flyWhite = ImmutableArray.CreateBuilder<Segment>();
        var inkDrops = ImmutableArray.CreateBuilder<Dot>();
        var brushPoints = ImmutableArray.CreateBuilder<Point2>();
        var sheenPoints = ImmutableArray.CreateBuilder<Point2>();

        double timeSec = frame.TimeUs * 1e-6;

        // 1. Identify primary active line for BehindLine and BetweenStrokeAndFill targets
        LineTarget? primaryTarget = null;
        double primaryLineAlpha = 0.0;
        int bestScore = -1;

        for (int l = 0; l < lines.Length; l++)
        {
            var line = lines[l];
            double lineAlpha = ComputeLineVisualAlpha(in frame, line.Target.BindingId);
            if (lineAlpha <= 0.01)
                continue;

            bool hasCurrent = false;
            bool hasSung = false;
            for (int i = 0; i < tokens.Length; i++)
            {
                if (tokens[i].BindingId != line.Target.BindingId)
                    continue;
                if (tokens[i].Performance.IsCurrent)
                {
                    hasCurrent = true;
                    break;
                }
                if (tokens[i].Performance.IsSung)
                    hasSung = true;
            }

            int score = hasCurrent ? 3 : (hasSung ? 2 : 1);
            if (score > bestScore)
            {
                bestScore = score;
                primaryTarget = line.Target;
                primaryLineAlpha = lineAlpha;
            }
        }

        // 2. Build multi-line flying-white strands & ink droplets across ALL visible lines
        for (int l = 0; l < lines.Length; l++)
        {
            BindingId bindingId = lines[l].Target.BindingId;
            double lineAlpha = ComputeLineVisualAlpha(in frame, bindingId);
            if (lineAlpha <= 0.01)
                continue;

            var lineAnchors = ImmutableArray.CreateBuilder<Point2>();
            Point2? activeHead = null;

            for (int i = 0; i < tokens.Length; i++)
            {
                var token = tokens[i];
                if (token.BindingId != bindingId)
                    continue;

                if (!token.Performance.IsSung && !token.Performance.IsCurrent)
                    continue;

                int geomIdx = FindGeometryIndex(geoms, token.WithRuby);
                if (geomIdx < 0)
                    continue;

                var geom = geoms[geomIdx].BaseGeometry;
                Rect2 adv = geom.AdvanceBounds;
                double waveY = Math.Sin(i * 0.9 + timeSec * 1.6) * 4.5;

                if (token.Performance.IsCurrent && token.Performance.Progress is { } prog)
                {
                    double p = Math.Clamp(prog, 0.0, 1.0);
                    double easeP = Ease.OutCubic(p);
                    Point2 startPt = geom.MapPoint(new Point2(adv.Left, adv.Center.Y + waveY));
                    double headX = MathEx.Lerp(adv.Left, adv.Right, easeP);
                    Point2 headPt = geom.MapPoint(new Point2(headX, adv.Center.Y + waveY - 2.5 * Math.Sin(p * Math.PI)));
                    AppendDistinctPoint(lineAnchors, startPt, 2.0);
                    AppendDistinctPoint(lineAnchors, headPt, 2.0);
                    activeHead = headPt;

                    // Ink splatter droplets around active accented glyph
                    if (data.SplatterIntensity > 0.01)
                    {
                        EmitInkDroplets(in frame, inkDrops, headPt, adv.Height, i, p, lineAlpha, data);
                    }
                }
                else if (token.Performance.IsSung)
                {
                    Point2 midPt = geom.MapPoint(new Point2(adv.Center.X, adv.Center.Y + waveY));
                    AppendDistinctPoint(lineAnchors, midPt, 2.0);
                    Point2 rightPt = geom.MapPoint(new Point2(adv.Right, adv.Center.Y + waveY * 0.7));
                    AppendDistinctPoint(lineAnchors, rightPt, 2.0);
                    activeHead = rightPt;
                }
            }

            if (lineAnchors.Count >= 2)
            {
                EmitFlyingWhiteStrands(in frame, flyWhite, lineAnchors, l, lineAlpha, timeSec, data);
            }

            // If this is the primary active line, populate the smooth calligraphic ribbons
            if (primaryTarget is not null && bindingId == primaryTarget.BindingId && lineAnchors.Count >= 2)
            {
                BuildSmoothCalligraphicRibbon(lineAnchors, brushPoints, timeSec, 5.5);

                // Build sheen ribbon tracing the energetic frontier (last few anchors)
                int sheenStart = Math.Max(0, lineAnchors.Count - 8);
                if (lineAnchors.Count - sheenStart >= 2)
                {
                    var tailSlice = ImmutableArray.CreateBuilder<Point2>();
                    for (int k = sheenStart; k < lineAnchors.Count; k++)
                    {
                        tailSlice.Add(lineAnchors[k]);
                    }
                    BuildSmoothCalligraphicRibbon(tailSlice, sheenPoints, timeSec * 1.4, 2.8);
                }
            }
        }

        // 3. Submit each visual output batch ONCE per frame
        if (primaryTarget is not null && brushPoints.Count >= 2)
        {
            ColorRgba brushCol = data.InkColor.WithAlpha(Math.Clamp(data.InkColor.Alpha * primaryLineAlpha, 0.0, 1.0));
            output.DrawRibbon(BrushRibbonOutput, brushPoints.ToImmutable(), data.RibbonWidthPx, brushCol, primaryTarget);
        }

        if (primaryTarget is not null && sheenPoints.Count >= 2)
        {
            ColorRgba sheenCol = data.SheenColor.WithAlpha(Math.Clamp(data.SheenColor.Alpha * primaryLineAlpha, 0.0, 1.0));
            output.DrawRibbon(SheenRibbonOutput, sheenPoints.ToImmutable(), Math.Max(2.5, data.RibbonWidthPx * 0.28), sheenCol, primaryTarget);
        }

        output.DrawSegments(FlyWhiteOutput, flyWhite.Count == 0 ? ImmutableArray<Segment>.Empty : flyWhite.ToImmutable(), OverlayLayer.BehindText);
        output.DrawDots(InkDropsOutput, inkDrops.Count == 0 ? ImmutableArray<Dot>.Empty : inkDrops.ToImmutable(), OverlayLayer.AboveText);
    }

    private static double ComputeLineVisualAlpha(in VisualFrame frame, BindingId bindingId)
    {
        SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(bindingId);
        if (pres is null)
            return 1.0;

        double enterAlpha = 1.0;
        long enterElapsed = frame.TimeUs - pres.RevealTimeUs;
        if (enterElapsed < EnterDurationUs)
        {
            enterAlpha = Math.Clamp(enterElapsed / (double)EnterDurationUs, 0.0, 1.0);
        }

        double exitAlpha = 1.0;
        if (pres.HideTimeUs is { } hideUs && frame.TimeUs >= hideUs)
        {
            double u = Math.Clamp((frame.TimeUs - hideUs) / (double)VisualExitFadeUs, 0.0, 1.0);
            exitAlpha = 1.0 - u * u;
        }

        return Math.Clamp(enterAlpha * exitAlpha, 0.0, 1.0);
    }

    private static int FindGeometryIndex(ImmutableArray<TokenGeometrySample> geoms, TokenFamilyTarget target)
    {
        for (int g = 0; g < geoms.Length; g++)
        {
            if (geoms[g].WithRuby == target)
                return g;
        }
        return -1;
    }

    private static void AppendDistinctPoint(ImmutableArray<Point2>.Builder builder, Point2 pt, double minDist)
    {
        if (builder.Count > 0)
        {
            Point2 prev = builder[builder.Count - 1];
            double dx = pt.X - prev.X;
            double dy = pt.Y - prev.Y;
            if (dx * dx + dy * dy < minDist * minDist)
                return;
        }
        builder.Add(pt);
    }

    private static void BuildSmoothCalligraphicRibbon(
        ImmutableArray<Point2>.Builder anchors,
        ImmutableArray<Point2>.Builder outputPoints,
        double timeSec,
        double waveAmp)
    {
        int n = anchors.Count;
        if (n < 2)
            return;

        for (int i = 0; i < n - 1; i++)
        {
            Point2 p0 = anchors[Math.Max(0, i - 1)];
            Point2 p1 = anchors[i];
            Point2 p2 = anchors[i + 1];
            Point2 p3 = anchors[Math.Min(n - 1, i + 2)];

            const int subSteps = 4;
            for (int s = 0; s < subSteps; s++)
            {
                double t = s / (double)subSteps;
                double t2 = t * t;
                double t3 = t2 * t;

                double x = 0.5 * ((2.0 * p1.X) + (-p0.X + p2.X) * t + (2.0 * p0.X - 5.0 * p1.X + 4.0 * p2.X - p3.X) * t2 + (-p0.X + 3.0 * p1.X - 3.0 * p2.X + p3.X) * t3);
                double y = 0.5 * ((2.0 * p1.Y) + (-p0.Y + p2.Y) * t + (2.0 * p0.Y - 5.0 * p1.Y + 4.0 * p2.Y - p3.Y) * t2 + (-p0.Y + 3.0 * p1.Y - 3.0 * p2.Y + p3.Y) * t3);

                double globalRatio = (i + t) / Math.Max(1.0, n - 1.0);
                double calligWave = Math.Sin(globalRatio * 9.0 + timeSec * 1.4) * waveAmp * Math.Sin(globalRatio * Math.PI);
                AppendDistinctPoint(outputPoints, new Point2(x, y + calligWave), 2.5);
            }
        }

        AppendDistinctPoint(outputPoints, anchors[n - 1], 2.5);
    }

    private static void EmitFlyingWhiteStrands(
        in VisualFrame frame,
        ImmutableArray<Segment>.Builder segments,
        ImmutableArray<Point2>.Builder anchors,
        int lineIdx,
        double lineAlpha,
        double timeSec,
        SumiBrushRibbonData data)
    {
        int count = anchors.Count;
        double baseAlpha = data.BristleColor.Alpha * lineAlpha;
        if (baseAlpha <= 0.01)
            return;

        for (int b = 0; b < data.BristleCount; b++)
        {
            double side = (b % 2 == 0) ? -1.0 : 1.0;
            double tier = 0.42 + (b / 2) * 0.19;
            double offsetY = side * data.RibbonWidthPx * tier;
            double strandWidth = 1.1 + 0.9 * frame.Random.GetUnitDouble("bristle_w", (ulong)(lineIdx * 31 + b));

            for (int i = 0; i < count - 1; i++)
            {
                double gapRoll = frame.Random.GetUnitDouble("bristle_gap", (ulong)(lineIdx * 512 + b * 64 + i));
                if (gapRoll < 0.24)
                    continue;

                Point2 a = anchors[i];
                Point2 c = anchors[i + 1];
                double dx = c.X - a.X;
                double dy = c.Y - a.Y;
                if (dx * dx + dy * dy < 4.0)
                    continue;

                double jitterA = (frame.Random.GetUnitDouble("bristle_ja", (ulong)(i * 17 + b)) - 0.5) * 4.5;
                double jitterB = (frame.Random.GetUnitDouble("bristle_jb", (ulong)((i + 1) * 17 + b)) - 0.5) * 4.5;
                double flutter = Math.Sin(timeSec * 2.2 + i * 0.7 + b) * 1.4;

                double fade = 0.45 + 0.55 * (i / (double)Math.Max(1, count - 1));
                ColorRgba col = data.BristleColor.WithAlpha(Math.Clamp(baseAlpha * fade, 0.0, 1.0));

                segments.Add(new Segment(
                    new Point2(a.X, a.Y + offsetY + jitterA + flutter),
                    new Point2(c.X, c.Y + offsetY + jitterB + flutter),
                    strandWidth,
                    col));
            }
        }
    }

    private static void EmitInkDroplets(
        in VisualFrame frame,
        ImmutableArray<Dot>.Builder dots,
        Point2 headPt,
        double glyphHeight,
        int tokenIdx,
        double progress,
        double lineAlpha,
        SumiBrushRibbonData data)
    {
        int dropCount = Math.Clamp((int)Math.Round(5.0 * data.SplatterIntensity), 0, 10);
        if (dropCount == 0)
            return;

        double fade = Math.Clamp(Math.Sin(progress * Math.PI) * 1.15, 0.0, 1.0) * lineAlpha;
        if (fade <= 0.02)
            return;

        for (int k = 0; k < dropCount; k++)
        {
            ulong seed = (ulong)(tokenIdx * 37 + k);
            double angle = (frame.Random.GetUnitDouble("drop_ang", seed) - 0.5) * Math.PI * 1.65;
            double speed = (0.35 + 0.85 * frame.Random.GetUnitDouble("drop_spd", seed)) * Math.Max(22.0, glyphHeight * 0.72);
            double radius = (1.3 + 2.6 * frame.Random.GetUnitDouble("drop_rad", seed)) * (1.0 - 0.45 * progress);
            if (radius <= 0.25)
                continue;

            double dist = speed * Ease.OutCubic(progress);
            Point2 pos = new(
                headPt.X + Math.Cos(angle) * dist + 6.0 * progress,
                headPt.Y + Math.Sin(angle) * dist - 8.0 * progress);

            bool isSheenDrop = (k % 3 == 0);
            ColorRgba baseCol = isSheenDrop ? data.SheenColor : data.InkColor;
            ColorRgba dropCol = baseCol.WithAlpha(Math.Clamp(baseCol.Alpha * fade * 0.9, 0.0, 1.0));
            dots.Add(new Dot(pos, radius, dropCol));
        }
    }
}
