using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record SplitWingEchoData(
    double LiftPx,
    long TailDurationUs,
    ImmutableArray<GraphBindingValue> GraphTable) : PreparedEffect;

public sealed class SplitWingEcho : IPureKaraokeEffect<SplitWingEchoData>
{
    private const int GraphSteps = 64;

    public SplitWingEchoData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        double splitXPx = Math.Clamp(p.GetNumber("splitXPx"), 18.0, 86.0);
        double splitYPx = Math.Clamp(p.GetNumber("splitYPx"), 8.0, 64.0);
        double echoOpacity = Math.Clamp(p.GetNumber("echoOpacity"), 0.15, 1.0);
        double featherStrength = Math.Clamp(p.GetNumber("featherStrength"), 0.0, 0.75);
        double liftPx = Math.Clamp(p.GetNumber("liftPx"), 0.0, 20.0);
        long tailDurationUs = Math.Clamp(p.GetDuration("wingTailDuration"), 80_000L, 700_000L);
        ColorRgba leftColor = p.GetColor("leftColor");
        ColorRgba rightColor = p.GetColor("rightColor");

        double canvasScale = Math.Max(0.45, Math.Min(source.CanvasSize.X, source.CanvasSize.Y) / 720.0);
        double scaledX = splitXPx * canvasScale;
        double scaledY = splitYPx * canvasScale;
        double len = Math.Sqrt(scaledX * scaledX + scaledY * scaledY);
        const double maxMainLen = 93.0; // * 1.24 feather <= 115.3px <= 120px maxSampleOffsetPx
        if (len > maxMainLen && len > 0.001)
        {
            double k = maxMainLen / len;
            scaledX *= k;
            scaledY *= k;
        }
        double scaledLift = liftPx * canvasScale;

        GraphHandle graph = source.Resources.GetGraph("split-wing");
        var fitTransform = new GraphTransformValues([
            new("fit", new GraphTransformValue(
                Affine2.Identity,
                new Rect2(0.0, 0.0, Math.Max(1.0, source.CanvasSize.X), Math.Max(1.0, source.CanvasSize.Y))))
        ]);

        var builder = ImmutableArray.CreateBuilder<GraphBindingValue>(GraphSteps + 1);
        for (int s = 0; s <= GraphSteps; s++)
        {
            double prog = s / (double)GraphSteps;
            var uniforms = new GraphUniformValues([
                new(("wings", "progress"), UniformValue.Float(prog)),
                new(("wings", "splitXPx"), UniformValue.Float(scaledX)),
                new(("wings", "splitYPx"), UniformValue.Float(scaledY)),
                new(("wings", "echoOpacity"), UniformValue.Float(echoOpacity)),
                new(("wings", "featherStrength"), UniformValue.Float(featherStrength)),
                new(("wings", "leftColor"), UniformValue.Color(leftColor)),
                new(("wings", "rightColor"), UniformValue.Color(rightColor)),
            ]);
            builder.Add(new GraphBindingValue(graph, ParameterValues.Empty, uniforms, fitTransform));
        }

        return new SplitWingEchoData(scaledLift, tailDurationUs, builder.MoveToImmutable());
    }

    public void Evaluate(in TextFrame frame, SplitWingEchoData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (token.Performance.TimeRange is not { } tr)
                continue;

            long totalWindowUs = Math.Max(1L, (tr.EndUs - tr.StartUs) + data.TailDurationUs);
            long elapsedUs = frame.TimeUs - tr.StartUs;
            if (elapsedUs < 0L || elapsedUs >= totalWindowUs)
                continue;

            double t = Math.Clamp(elapsedUs / (double)totalWindowUs, 0.0, 1.0);
            if (t <= 0.004 || t >= 0.996)
                continue;

            TokenGeometrySample? geometry = null;
            for (int g = 0; g < geometries.Length; g++)
            {
                if (geometries[g].WithRuby == token.WithRuby)
                {
                    geometry = geometries[g];
                    break;
                }
            }

            if (geometry is null || !geometry.BaseGeometry.CanTransformIndependently)
                continue;

            // 起唱轻盈上浮并缓慢落回基线
            if (data.LiftPx > 0.05)
            {
                double rise = Curves.EaseOut(Math.Clamp(t / 0.25, 0.0, 1.0));
                double settle = 1.0 - Curves.EaseOut(Math.Clamp((t - 0.28) / 0.72, 0.0, 1.0));
                double liftEnv = rise * settle;
                if (liftEnv > 0.005)
                {
                    output.AppendTransform(token.WithRuby, Affine2.Translation(0.0, -data.LiftPx * liftEnv));
                }
            }

            int step = Math.Clamp((int)Math.Round(t * GraphSteps), 0, GraphSteps);
            output.BindGraph(token.WithRuby, data.GraphTable[step]);
        }
    }
}
