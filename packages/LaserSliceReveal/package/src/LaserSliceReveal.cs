using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct LaserLineBounds(bool Valid, double MinX, double MaxX);

public sealed record LaserSliceData(
    bool EnterEnabled,
    long EnterDurationUs,
    long ExitDurationUs,
    double CanvasWidth,
    double GlowWidthPx,
    CurveValue MotionCurve,
    ImmutableArray<GraphBindingValue> EnterTable,
    ImmutableArray<GraphBindingValue> ExitTable) : PreparedEffect;

public sealed class LaserSliceReveal : IPureKaraokeEffect<LaserSliceData>
{
    private const int EnterSteps = 140;
    private const int ExitSteps = 80;

    public LaserSliceData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        bool enterEnabled = p.GetBoolean("enterEnabled");
        long enterDurationUs = Math.Clamp(p.GetDuration("enterDuration"), 140_000L, 1_500_000L);
        long exitDurationUs = Math.Clamp(p.GetDuration("exitDuration"), 160_000L, 1_400_000L);
        double bladeSlope = Math.Clamp(p.GetNumber("bladeSlope"), 0.1, 1.0);
        double shearPx = Math.Clamp(p.GetNumber("shearPx"), 6.0, 52.0);
        double glowWidthPx = Math.Clamp(p.GetNumber("glowWidthPx"), 12.0, 72.0);
        ColorRgba laserColor = p.GetColor("laserColor");
        ColorRgba prismColor = p.GetColor("prismColor");
        CurveValue motionCurve = p.GetCurve("motionCurve");

        double canvasW = Math.Max(1.0, source.CanvasSize.X);
        double canvasH = Math.Max(1.0, source.CanvasSize.Y);
        double canvasScale = Math.Max(0.45, Math.Min(canvasW, canvasH) / 720.0);
        double scaledShear = Math.Clamp(shearPx * canvasScale, 6.0, 52.0);
        double scaledGlow = Math.Clamp(glowWidthPx * canvasScale, 10.0, 72.0);

        GraphHandle graph = source.Resources.GetGraph("laser-slice");
        var fitTransform = new GraphTransformValues([
            new("fit", new GraphTransformValue(
                Affine2.Identity,
                new Rect2(0.0, 0.0, canvasW, canvasH)))
        ]);

        var enterBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(EnterSteps + 1);
        double minCut = -scaledGlow * 2.4;
        double maxCut = canvasW + scaledGlow * 2.4;
        for (int s = 0; s <= EnterSteps; s++)
        {
            double cutX = minCut + (maxCut - minCut) * (s / (double)EnterSteps);
            var uniforms = new GraphUniformValues([
                new(("laser", "mode"), UniformValue.Float(-1.0)),
                new(("laser", "cutX"), UniformValue.Float(cutX)),
                new(("laser", "splitAmount"), UniformValue.Float(0.0)),
                new(("laser", "bladeSlope"), UniformValue.Float(bladeSlope)),
                new(("laser", "shearPx"), UniformValue.Float(scaledShear)),
                new(("laser", "glowWidthPx"), UniformValue.Float(scaledGlow)),
                new(("laser", "laserColor"), UniformValue.Color(laserColor)),
                new(("laser", "prismColor"), UniformValue.Color(prismColor)),
            ]);
            enterBuilder.Add(new GraphBindingValue(graph, ParameterValues.Empty, uniforms, fitTransform));
        }

        var exitBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(ExitSteps + 1);
        for (int s = 0; s <= ExitSteps; s++)
        {
            double split = s / (double)ExitSteps;
            var uniforms = new GraphUniformValues([
                new(("laser", "mode"), UniformValue.Float(1.0)),
                new(("laser", "cutX"), UniformValue.Float(0.0)),
                new(("laser", "splitAmount"), UniformValue.Float(split)),
                new(("laser", "bladeSlope"), UniformValue.Float(bladeSlope)),
                new(("laser", "shearPx"), UniformValue.Float(scaledShear)),
                new(("laser", "glowWidthPx"), UniformValue.Float(scaledGlow)),
                new(("laser", "laserColor"), UniformValue.Color(laserColor)),
                new(("laser", "prismColor"), UniformValue.Color(prismColor)),
            ]);
            exitBuilder.Add(new GraphBindingValue(graph, ParameterValues.Empty, uniforms, fitTransform));
        }

        return new LaserSliceData(
            enterEnabled,
            enterDurationUs,
            exitDurationUs,
            canvasW,
            scaledGlow,
            motionCurve,
            enterBuilder.MoveToImmutable(),
            exitBuilder.MoveToImmutable());
    }

    public void Evaluate(in TextFrame frame, LaserSliceData data, TextOutput output)
    {
        var loads = frame.LineLoads;
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;

        double minCut = -data.GlowWidthPx * 2.4;
        double maxCut = data.CanvasWidth + data.GlowWidthPx * 2.4;
        double cutRange = Math.Max(1.0, maxCut - minCut);

        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            BindingId bindingId = load.Line.BindingId;

            if (load.Phase == TextLinePhase.ExitReplica)
            {
                long hideUs = load.HideTimeUs ?? frame.Indexes.Presentations.Get(bindingId)?.HideTimeUs ?? frame.TimeUs;
                double rawU = Math.Clamp((frame.TimeUs - hideUs) / (double)data.ExitDurationUs, 0.0, 1.0);
                double u = Math.Clamp(data.MotionCurve.Evaluate(rawU), 0.0, 1.0);

                if (rawU >= 1.0 - 1e-4 || u >= 1.0 - 1e-4)
                {
                    HideLineTokens(tokens, bindingId, output);
                    continue;
                }

                if (u > 1e-4)
                {
                    int step = Math.Clamp((int)Math.Round(u * ExitSteps), 0, ExitSteps);
                    output.BindGraph(load.Target, data.ExitTable[step]);
                }
                continue;
            }

            if (!data.EnterEnabled)
                continue;

            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(bindingId);
            long revealUs = pres?.RevealTimeUs ?? 0L;
            if (frame.TimeUs < revealUs)
            {
                HideLineTokens(tokens, bindingId, output);
                continue;
            }

            double enterRawU = Math.Clamp((frame.TimeUs - revealUs) / (double)data.EnterDurationUs, 0.0, 1.0);
            if (enterRawU >= 1.0 - 1e-4)
                continue;

            double enterU = Math.Clamp(data.MotionCurve.Evaluate(enterRawU), 0.0, 1.0);
            if (enterU <= 1e-4)
            {
                HideLineTokens(tokens, bindingId, output);
                continue;
            }

            LaserLineBounds bounds = ComputeLineBounds(tokens, geometries, bindingId);
            if (!bounds.Valid)
                continue;

            double pad = data.GlowWidthPx * 1.9;
            double startX = bounds.MinX - pad;
            double endX = bounds.MaxX + pad;
            double cutX = startX + (endX - startX) * enterU;
            int enterStep = Math.Clamp((int)Math.Round((cutX - minCut) / cutRange * EnterSteps), 0, EnterSteps);
            output.BindGraph(load.Target, data.EnterTable[enterStep]);
        }
    }

    private static LaserLineBounds ComputeLineBounds(
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        BindingId bindingId)
    {
        bool found = false;
        double minX = double.PositiveInfinity;
        double maxX = double.NegativeInfinity;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (token.BindingId != bindingId)
                continue;

            for (int g = 0; g < geometries.Length; g++)
            {
                var geo = geometries[g];
                if (geo.WithRuby != token.WithRuby)
                    continue;

                Rect2 box = geo.FamilyGeometry.InkBounds ?? geo.BaseGeometry.AdvanceBounds;
                Point2 p0 = geo.BaseGeometry.MapPoint(new Point2(box.Left, box.Top));
                Point2 p1 = geo.BaseGeometry.MapPoint(new Point2(box.Right, box.Top));
                Point2 p2 = geo.BaseGeometry.MapPoint(new Point2(box.Left, box.Bottom));
                Point2 p3 = geo.BaseGeometry.MapPoint(new Point2(box.Right, box.Bottom));

                double lo = Math.Min(Math.Min(p0.X, p1.X), Math.Min(p2.X, p3.X));
                double hi = Math.Max(Math.Max(p0.X, p1.X), Math.Max(p2.X, p3.X));
                if (lo < minX) minX = lo;
                if (hi > maxX) maxX = hi;
                found = true;
                break;
            }
        }

        return found ? new LaserLineBounds(true, minX, maxX) : new LaserLineBounds(false, 0.0, 0.0);
    }

    private static void HideLineTokens(ImmutableArray<FrameToken> tokens, BindingId bindingId, TextOutput output)
    {
        for (int i = 0; i < tokens.Length; i++)
        {
            if (tokens[i].BindingId == bindingId)
            {
                output.MultiplyOpacity(tokens[i].WithRuby, 0.0);
            }
        }
    }
}
