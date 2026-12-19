using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record KineticTrailEchoData(
    double KickPx,
    double Direction,
    long TailDurationUs,
    ImmutableArray<GraphBindingValue> GraphTable) : PreparedEffect;

public sealed class KineticTrailEcho : IPureKaraokeEffect<KineticTrailEchoData>
{
    private const int GraphSteps = 64;

    public KineticTrailEchoData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        double trailSpreadPx = Math.Clamp(p.GetNumber("trailSpreadPx"), 6.0, 28.0);
        double echoOpacity = Math.Clamp(p.GetNumber("echoOpacity"), 0.15, 1.0);
        double kickPx = Math.Clamp(p.GetNumber("kickPx"), 0.0, 32.0);
        long tailDurationUs = Math.Clamp(p.GetDuration("trailTailDuration"), 60_000L, 600_000L);
        double blurPx = Math.Clamp(p.GetNumber("blurPx"), 0.0, 8.0);
        ColorRgba warmColor = p.GetColor("warmColor");
        ColorRgba coolColor = p.GetColor("coolColor");
        bool trailRight = p.GetBoolean("trailRight");
        double direction = trailRight ? 1.0 : -1.0;

        double canvasScale = Math.Max(0.45, Math.Min(source.CanvasSize.X, source.CanvasSize.Y) / 720.0);
        double scaledBlur = Math.Min(8.0, blurPx * canvasScale);
        double maxSpread = (118.0 - scaledBlur) / 3.90;
        double scaledSpread = Math.Min(maxSpread, trailSpreadPx * canvasScale);
        double scaledKick = kickPx * canvasScale;

        GraphHandle graph = source.Resources.GetGraph("kinetic-trail");
        var fitTransform = new GraphTransformValues([
            new("fit", new GraphTransformValue(
                Affine2.Identity,
                new Rect2(0.0, 0.0, Math.Max(1.0, source.CanvasSize.X), Math.Max(1.0, source.CanvasSize.Y))))
        ]);

        var builder = ImmutableArray.CreateBuilder<GraphBindingValue>(GraphSteps + 1);
        for (int s = 0; s <= GraphSteps; s++)
        {
            double env = s / (double)GraphSteps;
            var uniforms = new GraphUniformValues([
                new(("trail", "progress"), UniformValue.Float(env)),
                new(("trail", "spreadPx"), UniformValue.Float(scaledSpread)),
                new(("trail", "echoOpacity"), UniformValue.Float(echoOpacity)),
                new(("trail", "blurPx"), UniformValue.Float(scaledBlur)),
                new(("trail", "direction"), UniformValue.Float(direction)),
                new(("trail", "warmColor"), UniformValue.Color(warmColor)),
                new(("trail", "coolColor"), UniformValue.Color(coolColor)),
            ]);
            builder.Add(new GraphBindingValue(graph, ParameterValues.Empty, uniforms, fitTransform));
        }

        return new KineticTrailEchoData(scaledKick, direction, tailDurationUs, builder.MoveToImmutable());
    }

    public void Evaluate(in TextFrame frame, KineticTrailEchoData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;
        double forwardSign = -data.Direction;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (token.Performance.TimeRange is not { } tr)
                continue;

            double env = 0.0;
            double kickEnv = 0.0;

            if (token.Performance.IsCurrent && token.Performance.Progress is { } prog)
            {
                double u = Math.Clamp(prog, 0.0, 1.0);
                // 起唱迅速弹出拖影，中后段保持推进感并开始平滑回落
                double attack = Curves.EaseOut(Math.Clamp(u / 0.22, 0.0, 1.0));
                double decay = 1.0 - 0.18 * (u * u);
                env = Math.Clamp(attack * decay, 0.0, 1.0);

                // 前冲冲击后弹性归位
                double kickOut = Curves.EaseOut(Math.Clamp(u / 0.18, 0.0, 1.0));
                double settle = 1.0 - Curves.EaseOut(Math.Clamp((u - 0.14) / 0.86, 0.0, 1.0));
                kickEnv = kickOut * settle;
            }
            else if (token.Performance.IsSung && frame.TimeUs > tr.EndUs)
            {
                long sinceEnd = frame.TimeUs - tr.EndUs;
                if (sinceEnd >= data.TailDurationUs)
                    continue;

                double tailU = Math.Clamp(sinceEnd / (double)data.TailDurationUs, 0.0, 1.0);
                double remain = 1.0 - Curves.EaseOut(tailU);
                env = 0.82 * remain;
                kickEnv = 0.0;
            }
            else
            {
                continue;
            }

            if (env <= 0.01 && kickEnv <= 0.01)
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

            if (kickEnv > 0.005)
            {
                Point2 pivot = geometry.BaseGeometry.AdvanceBounds.Center;
                double scale = 1.0 + 0.075 * kickEnv;
                double dx = forwardSign * data.KickPx * kickEnv;
                double dy = -3.0 * kickEnv;
                Affine2 scaleAtPivot = Affine2.ScaleAt(scale, pivot);
                Affine2 shift = Affine2.Translation(dx, dy);
                output.AppendTransform(token.WithRuby, shift.Compose(scaleAtPivot));
            }

            if (env > 0.01)
            {
                int step = Math.Clamp((int)Math.Round(env * GraphSteps), 0, GraphSteps);
                output.BindGraph(token.WithRuby, data.GraphTable[step]);
            }
        }
    }
}
