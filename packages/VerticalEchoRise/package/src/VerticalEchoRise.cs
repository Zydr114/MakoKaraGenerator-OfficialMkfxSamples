using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record VerticalEchoRiseData(
    long TailDurationUs,
    CurveValue MotionCurve,
    ImmutableArray<GraphBindingValue> GraphTable,
    ImmutableDictionary<TokenId, int> TokenSwayLanes) : PreparedEffect;

public sealed class VerticalEchoRise : IPureKaraokeEffect<VerticalEchoRiseData>
{
    private const int GraphSteps = 56;
    private const int SwayLanes = 2;

    public VerticalEchoRiseData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        double echoCount = Math.Clamp((double)p.GetInteger("echoCount"), 2.0, 5.0);
        double riseHeightPx = Math.Clamp(p.GetNumber("riseHeightPx"), 20.0, 86.0);
        double swayPx = Math.Clamp(p.GetNumber("swayPx"), 0.0, 22.0);
        double widenPx = Math.Clamp(p.GetNumber("widenPx"), 0.0, 10.0);
        double echoOpacity = Math.Clamp(p.GetNumber("echoOpacity"), 0.15, 0.9);
        ColorRgba echoTintColor = p.GetColor("echoTintColor");
        long tailDurationUs = Math.Clamp(p.GetDuration("tailDuration"), 0L, 600_000L);
        CurveValue motionCurve = p.GetCurve("motionCurve");

        double canvasW = Math.Max(1.0, source.CanvasSize.X);
        double canvasH = Math.Max(1.0, source.CanvasSize.Y);
        double canvasScale = Math.Max(0.45, Math.Min(1.35, Math.Min(canvasW, canvasH) / 720.0));

        // 严格约束最大采样偏移，保证在 720p 与 1080p 下均安全小于 120px
        double scaledRisePx = Math.Clamp(riseHeightPx * canvasScale, 12.0, 96.0);
        double scaledSwayPx = Math.Clamp(swayPx * canvasScale, 0.0, 24.0);
        double scaledWidenPx = Math.Clamp(widenPx * canvasScale, 0.0, 12.0);

        GraphHandle graph = source.Resources.GetGraph("vertical-echo-graph");
        var fitTransform = new GraphTransformValues([
            new("fit", new GraphTransformValue(
                Affine2.Identity,
                new Rect2(0.0, 0.0, canvasW, canvasH)))
        ]);

        var tableBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(SwayLanes * (GraphSteps + 1));
        for (int lane = 0; lane < SwayLanes; lane++)
        {
            double swaySign = lane == 0 ? 1.0 : -1.0;
            for (int s = 0; s <= GraphSteps; s++)
            {
                double prog = s / (double)GraphSteps;
                var uniforms = new GraphUniformValues([
                    new(("rise", "progress"), UniformValue.Float(prog)),
                    new(("rise", "echoCount"), UniformValue.Float(echoCount)),
                    new(("rise", "riseHeightPx"), UniformValue.Float(scaledRisePx)),
                    new(("rise", "swayPx"), UniformValue.Float(scaledSwayPx)),
                    new(("rise", "widenPx"), UniformValue.Float(scaledWidenPx)),
                    new(("rise", "echoOpacity"), UniformValue.Float(echoOpacity)),
                    new(("rise", "swaySign"), UniformValue.Float(swaySign)),
                    new(("rise", "echoTintColor"), UniformValue.Color(echoTintColor)),
                ]);
                tableBuilder.Add(new GraphBindingValue(graph, ParameterValues.Empty, uniforms, fitTransform));
            }
        }

        var tokenLanes = ImmutableDictionary.CreateBuilder<TokenId, int>();
        var tokens = source.Content.Tokens;
        for (int i = 0; i < tokens.Length; i++)
        {
            tokenLanes[tokens[i].Id] = i % SwayLanes;
        }

        return new VerticalEchoRiseData(
            tailDurationUs,
            motionCurve,
            tableBuilder.MoveToImmutable(),
            tokenLanes.ToImmutable());
    }

    public void Evaluate(in TextFrame frame, VerticalEchoRiseData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;
        var loads = frame.LineLoads;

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

            double rawU = 0.0;
            bool active = false;
            var perf = token.Performance;

            if (perf.TimeRange.HasValue && perf.TimeRange.Value.IsValid)
            {
                TimeRange tr = perf.TimeRange.Value;
                long totalUs = Math.Max(1L, tr.DurationUs + data.TailDurationUs);
                long elapsedUs = frame.TimeUs - tr.StartUs;
                if (elapsedUs > 0L && elapsedUs < totalUs)
                {
                    rawU = elapsedUs / (double)totalUs;
                    active = true;
                }
            }
            else if (perf.IsCurrent && perf.Progress.HasValue)
            {
                rawU = Math.Clamp(perf.Progress.Value, 0.0, 1.0);
                active = rawU > 0.002 && rawU < 0.998;
            }

            if (!active)
                continue;

            double u = Math.Clamp(data.MotionCurve.Evaluate(rawU), 0.0, 1.0);
            if (u <= 0.002 || u >= 0.998)
                continue;

            int lane = data.TokenSwayLanes.ContainsKey(token.TokenId)
                ? data.TokenSwayLanes[token.TokenId]
                : (i % SwayLanes);
            int step = Math.Clamp((int)Math.Round(u * GraphSteps), 0, GraphSteps);
            output.BindGraph(token.WithRuby, data.GraphTable[lane * (GraphSteps + 1) + step]);
        }
    }
}
