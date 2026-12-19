using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct ScrollLineBounds(bool Valid, double MinX, double MaxX);

public sealed record ScrollUnrollData(
    bool EnterEnabled,
    long EnterDurationUs,
    long ExitDurationUs,
    double RollRadiusPx,
    double CanvasWidth,
    CurveValue MotionCurve,
    ImmutableArray<GraphBindingValue> FrontTable) : PreparedEffect;

public sealed class ScrollUnrollTransition : IPureKaraokeEffect<ScrollUnrollData>
{
    private const int FrontSteps = 160;

    public ScrollUnrollData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        bool enterEnabled = p.GetBoolean("enterEnabled");
        long enterDurationUs = Math.Clamp(p.GetDuration("enterDuration"), 150_000L, 1_800_000L);
        long exitDurationUs = Math.Clamp(p.GetDuration("exitDuration"), 150_000L, 1_400_000L);
        double rollRadiusPx = Math.Clamp(p.GetNumber("rollRadiusPx"), 16.0, 80.0);
        double curlBrightness = Math.Clamp(p.GetNumber("curlBrightness"), 0.0, 1.4);
        double creaseShadow = Math.Clamp(p.GetNumber("creaseShadow"), 0.0, 1.0);
        ColorRgba paperColor = p.GetColor("paperColor");
        ColorRgba rimColor = p.GetColor("rimColor");
        CurveValue motionCurve = p.GetCurve("motionCurve");

        double canvasW = Math.Max(1.0, source.CanvasSize.X);
        double canvasH = Math.Max(1.0, source.CanvasSize.Y);
        double canvasScale = Math.Max(0.45, Math.Min(canvasW, canvasH) / 720.0);
        double scaledRadius = Math.Clamp(rollRadiusPx * canvasScale, 16.0, 80.0);

        GraphHandle graph = source.Resources.GetGraph("scroll-unroll");
        var fitTransform = new GraphTransformValues([
            new("fit", new GraphTransformValue(
                Affine2.Identity,
                new Rect2(0.0, 0.0, canvasW, canvasH)))
        ]);

        var table = ImmutableArray.CreateBuilder<GraphBindingValue>(FrontSteps + 1);
        double minFront = -scaledRadius * 1.4;
        double maxFront = canvasW + scaledRadius * 1.4;
        for (int s = 0; s <= FrontSteps; s++)
        {
            double frontX = minFront + (maxFront - minFront) * (s / (double)FrontSteps);
            var uniforms = new GraphUniformValues([
                new(("scroll", "frontX"), UniformValue.Float(frontX)),
                new(("scroll", "rollRadiusPx"), UniformValue.Float(scaledRadius)),
                new(("scroll", "curlBrightness"), UniformValue.Float(curlBrightness)),
                new(("scroll", "creaseShadow"), UniformValue.Float(creaseShadow)),
                new(("scroll", "paperColor"), UniformValue.Color(paperColor)),
                new(("scroll", "rimColor"), UniformValue.Color(rimColor)),
            ]);
            table.Add(new GraphBindingValue(graph, ParameterValues.Empty, uniforms, fitTransform));
        }

        return new ScrollUnrollData(
            enterEnabled,
            enterDurationUs,
            exitDurationUs,
            scaledRadius,
            canvasW,
            motionCurve,
            table.MoveToImmutable());
    }

    public void Evaluate(in TextFrame frame, ScrollUnrollData data, TextOutput output)
    {
        var loads = frame.LineLoads;
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;

        double minFront = -data.RollRadiusPx * 1.4;
        double maxFront = data.CanvasWidth + data.RollRadiusPx * 1.4;
        double frontRange = Math.Max(1.0, maxFront - minFront);

        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            BindingId bindingId = load.Line.BindingId;
            ScrollLineBounds bounds = ComputeLineBounds(tokens, geometries, bindingId);
            if (!bounds.Valid)
                continue;

            double pad = data.RollRadiusPx * 1.15;
            double startX = bounds.MinX - pad;
            double endX = bounds.MaxX + pad * 0.45;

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
                    // 退场自右向左重新卷回轴内
                    double frontX = endX - (endX - startX) * u;
                    int step = Math.Clamp((int)Math.Round((frontX - minFront) / frontRange * FrontSteps), 0, FrontSteps);
                    output.BindGraph(load.Target, data.FrontTable[step]);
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

            // 入场自左向右展开画卷
            double enterFrontX = startX + (endX - startX) * enterU;
            int enterStep = Math.Clamp((int)Math.Round((enterFrontX - minFront) / frontRange * FrontSteps), 0, FrontSteps);
            output.BindGraph(load.Target, data.FrontTable[enterStep]);
        }
    }

    private static ScrollLineBounds ComputeLineBounds(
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

        return found ? new ScrollLineBounds(true, minX, maxX) : new ScrollLineBounds(false, 0.0, 0.0);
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
