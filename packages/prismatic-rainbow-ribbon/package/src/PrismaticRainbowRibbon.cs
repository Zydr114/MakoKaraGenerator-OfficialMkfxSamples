using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record PrismaticRainbowRibbonData(
    double Saturation,
    double Brightness,
    double RibbonOpacity,
    double FlowSpeed,
    double WaveAmp,
    double FeatherPx) : PreparedEffect;

public sealed class PrismaticRainbowRibbon
    : IPureKaraokeEffect<PrismaticRainbowRibbonData>,
      IPureVisualEffect<PrismaticRainbowRibbonData>
{
    private const long EnterFadeUs = 240_000L;
    private const long ExitFadeUs = 260_000L;
    private const int MaxLines = 6;
    private const int Cols = 56;
    private const int Rows = 8;

    private static readonly OutputId RainbowOutput = new("rainbow");

    public PrismaticRainbowRibbonData Declare(DeclareContext source)
    {
        double saturation = Math.Clamp(source.Parameters.GetNumber("saturation"), 0.2, 1.0);
        double brightness = Math.Clamp(source.Parameters.GetNumber("brightness"), 0.4, 1.0);
        double ribbonOpacity = Math.Clamp(source.Parameters.GetNumber("ribbonOpacity"), 0.15, 0.90);
        double flowSpeed = Math.Clamp(source.Parameters.GetNumber("flowSpeed"), 0.1, 3.0);
        double waveAmp = Math.Clamp(source.Parameters.GetNumber("waveAmp"), 0.0, 24.0);
        double featherPx = Math.Clamp(source.Parameters.GetNumber("featherPx"), 16.0, 140.0);

        return new PrismaticRainbowRibbonData(
            saturation,
            brightness,
            ribbonOpacity,
            flowSpeed,
            waveAmp,
            featherPx)
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(RainbowOutput, VisualPrimitiveKind.Mesh2D, VisualLayer.BehindText, 16384),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, PrismaticRainbowRibbonData data, TextOutput output)
    {
    }

    public void EvaluateVisuals(in VisualFrame frame, PrismaticRainbowRibbonData data, VisualOutput output)
    {
        var lines = frame.FinalGeometry.Lines;
        var geomTokens = frame.FinalGeometry.Tokens;
        var perfTokens = frame.FinalGeometry.Presentations.TokensInBinding;
        double timeSec = frame.TimeUs / 1_000_000.0;

        int drawnLines = 0;
        for (int i = 0; i < lines.Length && drawnLines < MaxLines; i++)
        {
            var line = lines[i];
            var baseGeo = line.BaseGeometry;
            if (baseGeo.IsClipped)
                continue;

            Rect2 baseInk = baseGeo.InkBounds ?? baseGeo.AdvanceBounds;
            if (baseInk.Width < 2.0 || baseInk.Height < 2.0)
                continue;

            double lineAlpha = ComputeLineVisualAlpha(frame, line.Target.BindingId);
            if (lineAlpha <= 0.004)
                continue;

            // Merge token family ink bounds (including ruby above base text) in layout coordinates.
            double mergedLeft = baseInk.Left;
            double mergedTop = baseInk.Top;
            double mergedRight = baseInk.Right;
            double mergedBottom = baseInk.Bottom;

            for (int t = 0; t < geomTokens.Length; t++)
            {
                var family = geomTokens[t];
                if (family.WithRuby.BindingId != line.Target.BindingId)
                    continue;
                if (family.FamilyGeometry.InkBounds is { } full)
                {
                    if (full.Left < mergedLeft) mergedLeft = full.Left;
                    if (full.Top < mergedTop) mergedTop = full.Top;
                    if (full.Right > mergedRight) mergedRight = full.Right;
                    if (full.Bottom > mergedBottom) mergedBottom = full.Bottom;
                }
            }

            drawnLines++;

            double padXInner = Math.Max(6.0, data.FeatherPx * 0.12);
            double xStart = mergedLeft - padXInner - data.FeatherPx * 0.88;
            double xEnd = mergedRight + padXInner + data.FeatherPx * 0.88;
            double width = Math.Max(4.0, xEnd - xStart);
            double featherRatioX = Math.Clamp((data.FeatherPx * 0.88) / width, 0.06, 0.35);

            double padY = Math.Max(16.0, data.FeatherPx * 0.38);
            double midY = 0.5 * (mergedTop + mergedBottom);
            double halfH = 0.5 * (mergedBottom - mergedTop) + padY;

            double sweepU = ComputeSweepU(in frame, line, geomTokens, perfTokens, xStart, xEnd);

            Mesh2D rainbowMesh = BuildRainbowMesh(
                xStart, width, featherRatioX, midY, halfH, sweepU, timeSec, i, data, lineAlpha);

            output.DrawAttachedMesh2D(
                RainbowOutput,
                line.Target,
                rainbowMesh,
                GlyphAnchor.Layout,
                GeometryFollow.Full,
                inheritOpacity: true);
        }
    }

    private static Mesh2D BuildRainbowMesh(
        double xStart,
        double width,
        double featherRatioX,
        double midY,
        double halfH,
        double sweepU,
        double timeSec,
        int lineIdx,
        PrismaticRainbowRibbonData data,
        double lineAlpha)
    {
        const int vCols = Cols + 1;
        const int vRows = Rows + 1;

        var verts = ImmutableArray.CreateBuilder<Vertex2>(vCols * vRows);
        var indices = ImmutableArray.CreateBuilder<int>(Cols * Rows * 6);

        double hueShift = -timeSec * data.FlowSpeed * 0.22 + lineIdx * 0.17;

        for (int r = 0; r < vRows; r++)
        {
            double v = r / (double)Rows;
            double vSigned = v * 2.0 - 1.0;

            // Smooth 4-way feathering: vertical sine-bell power curve vanishes cleanly to 0 at v=0 and v=1.
            double sinV = Math.Sin(Math.PI * v);
            double featherY = Math.Pow(Math.Max(0.0, sinV), 1.55);

            // Subtle crystal core sheen near the vertical middle.
            double coreSheen = Math.Pow(Math.Max(0.0, sinV), 3.0);

            for (int c = 0; c < vCols; c++)
            {
                double u = c / (double)Cols;
                double x = xStart + width * u;

                double featherX = SmoothStep(0.0, featherRatioX, u)
                                * SmoothStep(0.0, featherRatioX, 1.0 - u);

                double wavePhase = u * Math.PI * 2.6 - timeSec * data.FlowSpeed * 1.9 + lineIdx * 1.15;
                double waveY = data.WaveAmp * Math.Sin(wavePhase)
                             + data.WaveAmp * 0.24 * Math.Cos(wavePhase * 1.6 + 0.5);

                double localHalfH = halfH * (1.0 + 0.06 * Math.Sin(wavePhase * 0.8));
                double y = midY + waveY + vSigned * localHalfH;

                // Continuous smooth HSV -> RGB prismatic spectrum with slight diagonal iridescent tilt.
                double hue = Wrap01(u * 1.08 + (v - 0.5) * 0.12 + hueShift);
                double sat = Math.Clamp(data.Saturation * (1.0 - 0.18 * coreSheen), 0.0, 1.0);
                double val = Math.Clamp(data.Brightness * (0.86 + 0.14 * coreSheen), 0.0, 1.0);

                ColorRgba rgb = HsvToRgb(hue, sat, val);

                // Crystal spotlight bloom around active sweepU.
                double du = (u - sweepU) / 0.090;
                double dv = (v - 0.5) / 0.36;
                double spot = Math.Exp(-(du * du + dv * dv));

                double cr = Math.Clamp(rgb.Red + (1.0 - rgb.Red) * (0.42 * spot), 0.0, 1.0);
                double cg = Math.Clamp(rgb.Green + (1.0 - rgb.Green) * (0.42 * spot), 0.0, 1.0);
                double cb = Math.Clamp(rgb.Blue + (1.0 - rgb.Blue) * (0.42 * spot), 0.0, 1.0);

                double alpha = Math.Clamp(
                    data.RibbonOpacity * lineAlpha * featherX * featherY * (0.92 + 0.38 * spot),
                    0.0, 1.0);

                verts.Add(new Vertex2(
                    new Vector2(x, y),
                    new Vector2(u, v),
                    new ColorRgba(cr, cg, cb, alpha)));
            }
        }

        for (int r = 0; r < Rows; r++)
        {
            for (int c = 0; c < Cols; c++)
            {
                int i0 = r * vCols + c;
                int i1 = i0 + 1;
                int i2 = (r + 1) * vCols + c;
                int i3 = i2 + 1;
                indices.Add(i0);
                indices.Add(i1);
                indices.Add(i3);
                indices.Add(i0);
                indices.Add(i3);
                indices.Add(i2);
            }
        }

        return new Mesh2D(verts.MoveToImmutable(), indices.MoveToImmutable());
    }

    private static double ComputeSweepU(
        in VisualFrame frame,
        LineGeometrySample line,
        ImmutableArray<TokenGeometrySample> geomTokens,
        ImmutableArray<FrameToken> perfTokens,
        double xStart,
        double xEnd)
    {
        double spanX = Math.Max(1.0, xEnd - xStart);
        double lastRight = xStart;
        bool anySung = false;

        for (int t = 0; t < geomTokens.Length; t++)
        {
            var gt = geomTokens[t];
            if (gt.WithRuby.BindingId != line.Target.BindingId)
                continue;

            for (int p = 0; p < perfTokens.Length; p++)
            {
                var pt = perfTokens[p];
                if (pt.WithRuby != gt.WithRuby)
                    continue;

                Rect2 adv = gt.BaseGeometry.AdvanceBounds;
                if (pt.Performance.IsCurrent)
                {
                    double prog = Math.Clamp(pt.Performance.Progress ?? 0.0, 0.0, 1.0);
                    double sx = adv.Left + adv.Width * prog;
                    return Math.Clamp((sx - xStart) / spanX, 0.0, 1.0);
                }
                if (pt.Performance.IsSung)
                {
                    anySung = true;
                    if (adv.Right > lastRight)
                        lastRight = adv.Right;
                }
                break;
            }
        }

        if (anySung)
            return Math.Clamp((lastRight - xStart) / spanX, 0.0, 1.0);

        var contentLine = frame.Content.GetLine(line.Target.LineId);
        if (contentLine.TimeRange is { } span && span.DurationUs > 0)
            return Math.Clamp((frame.TimeUs - span.StartUs) / (double)span.DurationUs, 0.0, 1.0);

        return 0.0;
    }

    private static double ComputeLineVisualAlpha(in VisualFrame frame, BindingId bindingId)
    {
        SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(bindingId);
        if (pres is null)
            return 1.0;

        double enterAlpha = 1.0;
        long enterElapsed = frame.TimeUs - pres.RevealTimeUs;
        if (enterElapsed < EnterFadeUs)
            enterAlpha = Math.Clamp(enterElapsed / (double)EnterFadeUs, 0.0, 1.0);

        double exitAlpha = 1.0;
        if (pres.HideTimeUs is { } hideUs && frame.TimeUs >= hideUs)
        {
            double u = Math.Clamp((frame.TimeUs - hideUs) / (double)ExitFadeUs, 0.0, 1.0);
            exitAlpha = 1.0 - u * u;
        }

        return Math.Clamp(enterAlpha * exitAlpha, 0.0, 1.0);
    }

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        double t = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }

    private static double Wrap01(double v)
    {
        double f = v - Math.Floor(v);
        return f < 0.0 ? f + 1.0 : f;
    }

    private static ColorRgba HsvToRgb(double h, double s, double v)
    {
        double hh = Wrap01(h) * 6.0;
        int sector = (int)Math.Floor(hh);
        double f = hh - sector;
        double p = v * (1.0 - s);
        double q = v * (1.0 - f * s);
        double t = v * (1.0 - (1.0 - f) * s);

        return (sector % 6) switch
        {
            0 => new ColorRgba(v, t, p, 1.0),
            1 => new ColorRgba(q, v, p, 1.0),
            2 => new ColorRgba(p, v, t, 1.0),
            3 => new ColorRgba(p, q, v, 1.0),
            4 => new ColorRgba(t, p, v, 1.0),
            _ => new ColorRgba(v, p, q, 1.0),
        };
    }
}
