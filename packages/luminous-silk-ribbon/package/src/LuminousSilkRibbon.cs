using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record LuminousSilkRibbonData(
    ColorRgba RibbonColor,
    ColorRgba HighlightColor,
    double RibbonOpacity,
    double WaveAmp,
    double RibbonPadY,
    double FlowSpeed) : PreparedEffect;

public sealed class LuminousSilkRibbon
    : IPureKaraokeEffect<LuminousSilkRibbonData>,
      IPureVisualEffect<LuminousSilkRibbonData>
{
    private const long EnterFadeUs = 240_000L;
    private const long ExitFadeUs = 260_000L;
    private const int MaxLines = 6;
    private const int Cols = 52;
    private const int Rows = 8;

    private static readonly OutputId SilkOutput = new("silk");

    public LuminousSilkRibbonData Declare(DeclareContext source)
    {
        ColorRgba ribbonColor = source.Parameters.GetColor("ribbonColor");
        ColorRgba highlightColor = source.Parameters.GetColor("highlightColor");
        double ribbonOpacity = Math.Clamp(source.Parameters.GetNumber("ribbonOpacity"), 0.10, 0.96);
        double waveAmp = Math.Clamp(source.Parameters.GetNumber("waveAmp"), 2.0, 36.0);
        double ribbonPadY = Math.Clamp(source.Parameters.GetNumber("ribbonPadY"), 6.0, 52.0);
        double flowSpeed = Math.Clamp(source.Parameters.GetNumber("flowSpeed"), 0.2, 3.0);

        return new LuminousSilkRibbonData(
            ribbonColor,
            highlightColor,
            ribbonOpacity,
            waveAmp,
            ribbonPadY,
            flowSpeed)
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(SilkOutput, VisualPrimitiveKind.Mesh2D, VisualLayer.BehindText, 16384),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, LuminousSilkRibbonData data, TextOutput output)
    {
    }

    public void EvaluateVisuals(in VisualFrame frame, LuminousSilkRibbonData data, VisualOutput output)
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

            double featherX = Math.Clamp(Math.Max(56.0, baseInk.Height * 0.85), 48.0, 120.0);
            double xStart = mergedLeft - featherX;
            double xEnd = mergedRight + featherX;
            double width = Math.Max(4.0, xEnd - xStart);

            double midY = 0.5 * (mergedTop + mergedBottom);
            double halfH = 0.5 * (mergedBottom - mergedTop) + data.RibbonPadY;

            double sweepU = ComputeSweepU(in frame, line, geomTokens, perfTokens, xStart, xEnd);

            Mesh2D silkMesh = BuildDualSilkMesh(
                xStart, width, midY, halfH, sweepU, timeSec, i, data, lineAlpha);

            output.DrawAttachedMesh2D(
                SilkOutput,
                line.Target,
                silkMesh,
                GlyphAnchor.Layout,
                GeometryFollow.Full,
                inheritOpacity: true);
        }
    }

    private static Mesh2D BuildDualSilkMesh(
        double xStart,
        double width,
        double midY,
        double halfH,
        double sweepU,
        double timeSec,
        int lineIdx,
        LuminousSilkRibbonData data,
        double lineAlpha)
    {
        const int vCols = Cols + 1;
        const int vRows = Rows + 1;
        int perLayerVerts = vCols * vRows;
        int perLayerIndices = Cols * Rows * 6;

        var verts = ImmutableArray.CreateBuilder<Vertex2>(perLayerVerts * 2);
        var indices = ImmutableArray.CreateBuilder<int>(perLayerIndices * 2);

        double phaseBase = lineIdx * 1.37;
        double speed = data.FlowSpeed;

        // Layer 0: Broad metallic satin ribbon
        AppendSilkLayer(
            verts, indices, 0,
            xStart, width, midY, halfH * 0.92,
            sweepU, timeSec, phaseBase, speed,
            data.RibbonColor, data.HighlightColor,
            data.RibbonOpacity * lineAlpha,
            data.WaveAmp,
            freqCycles: 2.2,
            phaseShift: 0.0,
            direction: -1.0,
            widthRatio: 1.0,
            sheenBias: 0.48);

        // Layer 1: Interwoven counter-wave luminous silk stream
        AppendSilkLayer(
            verts, indices, perLayerVerts,
            xStart, width, midY, halfH * 0.92,
            sweepU, timeSec, phaseBase, speed,
            LerpColor(data.RibbonColor, data.HighlightColor, 0.48),
            new ColorRgba(
                Math.Min(1.0, data.HighlightColor.Red * 0.85 + 0.15),
                Math.Min(1.0, data.HighlightColor.Green * 0.85 + 0.15),
                Math.Min(1.0, data.HighlightColor.Blue * 0.85 + 0.15),
                data.HighlightColor.Alpha),
            data.RibbonOpacity * lineAlpha * 0.86,
            data.WaveAmp * 1.48,
            freqCycles: 2.8,
            phaseShift: 1.9,
            direction: 1.0,
            widthRatio: 0.38,
            sheenBias: 0.78);

        return new Mesh2D(verts.MoveToImmutable(), indices.MoveToImmutable());
    }

    private static void AppendSilkLayer(
        ImmutableArray<Vertex2>.Builder verts,
        ImmutableArray<int>.Builder indices,
        int baseVertexOffset,
        double xStart,
        double width,
        double midY,
        double halfH,
        double sweepU,
        double timeSec,
        double phaseBase,
        double speed,
        ColorRgba baseColor,
        ColorRgba highlightColor,
        double layerAlpha,
        double waveAmp,
        double freqCycles,
        double phaseShift,
        double direction,
        double widthRatio,
        double sheenBias)
    {
        const int vCols = Cols + 1;
        const int vRows = Rows + 1;

        for (int r = 0; r < vRows; r++)
        {
            double v = r / (double)Rows;
            double vSigned = v * 2.0 - 1.0;

            // Smooth vertical feathering to 0 at edges, crisp silky body inside.
            double sinV = Math.Sin(Math.PI * v);
            double edgeFeatherY = Math.Pow(Math.Max(0.0, sinV), 1.15);

            for (int c = 0; c < vCols; c++)
            {
                double u = c / (double)Cols;
                double x = xStart + width * u;

                // Horizontal end feathering (smoothstep over first & last 15%).
                double leftFade = SmoothStep(0.0, 0.15, u);
                double rightFade = SmoothStep(0.0, 0.15, 1.0 - u);
                double edgeFeatherX = leftFade * rightFade;

                // Sweep-front luminous wave crest around sweepU.
                double distSweep = (u - sweepU) / 0.10;
                double crest = Math.Exp(-distSweep * distSweep);

                // S-curve silk undulation + gentle traveling crest lift.
                double wavePhase = u * Math.PI * freqCycles + direction * timeSec * speed * 1.9 + phaseBase + phaseShift;
                double centerOffset = waveAmp * Math.Sin(wavePhase)
                                    + waveAmp * 0.28 * Math.Cos(wavePhase * 1.7 + 0.8)
                                    - waveAmp * 0.42 * crest * Math.Sin((u - sweepU) * 14.0);

                // Thickness gently breathes along the silk folds and expands slightly at the sweep crest.
                double foldWidth = 1.0 + 0.16 * Math.Sin(wavePhase * 0.9 + 0.6) + 0.22 * crest;
                double localHalfH = halfH * widthRatio * foldWidth;

                double y = midY + centerOffset + vSigned * localHalfH;

                // Crisp moving satin specular ridge + subtle metallic fold contrast.
                double ridgeCenter = 0.48 + 0.18 * Math.Sin(wavePhase * 0.9);
                double ridgeDist = (v - ridgeCenter) / 0.14;
                double satinRidge = Math.Exp(-ridgeDist * ridgeDist);

                // Specular highlight mix combines base satin fold + bright sweep crest.
                double sheenMix = Math.Clamp(satinRidge * sheenBias + crest * (0.48 + 0.42 * satinRidge), 0.0, 1.0);
                ColorRgba col = LerpColor(baseColor, highlightColor, sheenMix);

                double alpha = Math.Clamp(col.Alpha * layerAlpha * edgeFeatherX * edgeFeatherY * (0.88 + 0.30 * crest), 0.0, 1.0);
                verts.Add(new Vertex2(
                    new Vector2(x, y),
                    new Vector2(u, v),
                    new ColorRgba(col.Red, col.Green, col.Blue, alpha)));
            }
        }

        for (int r = 0; r < Rows; r++)
        {
            for (int c = 0; c < Cols; c++)
            {
                int i0 = baseVertexOffset + r * vCols + c;
                int i1 = i0 + 1;
                int i2 = baseVertexOffset + (r + 1) * vCols + c;
                int i3 = i2 + 1;
                indices.Add(i0);
                indices.Add(i1);
                indices.Add(i3);
                indices.Add(i0);
                indices.Add(i3);
                indices.Add(i2);
            }
        }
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

    private static ColorRgba LerpColor(ColorRgba a, ColorRgba b, double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        return new ColorRgba(
            a.Red + (b.Red - a.Red) * t,
            a.Green + (b.Green - a.Green) * t,
            a.Blue + (b.Blue - a.Blue) * t,
            Math.Clamp(a.Alpha + (b.Alpha - a.Alpha) * t, 0.0, 1.0));
    }
}
