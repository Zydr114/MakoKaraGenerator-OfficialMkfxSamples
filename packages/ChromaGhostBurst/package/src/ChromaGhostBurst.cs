using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record ChromaGhostBurstData(
    CurveValue MotionCurve,
    ImmutableArray<GraphBindingValue> GraphTable,
    ImmutableDictionary<TokenId, int> TokenAngleLanes) : PreparedEffect;

public sealed class ChromaGhostBurst : IPureKaraokeEffect<ChromaGhostBurstData>
{
    private const int GraphSteps = 60;
    private const int AngleLanes = 4;

    public ChromaGhostBurstData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        double burstDistancePx = Math.Clamp(p.GetNumber("burstDistancePx"), 8.0, 68.0);
        double ghostOpacity = Math.Clamp(p.GetNumber("ghostOpacity"), 0.2, 1.0);
        double snapBackPower = Math.Clamp(p.GetNumber("snapBackPower"), 0.8, 3.2);
        bool microShake = p.GetBoolean("microShake");
        ColorRgba cyanColor = p.GetColor("cyanColor");
        ColorRgba magentaColor = p.GetColor("magentaColor");
        ColorRgba goldColor = p.GetColor("goldColor");
        CurveValue motionCurve = p.GetCurve("motionCurve");

        double canvasW = Math.Max(1.0, source.CanvasSize.X);
        double canvasH = Math.Max(1.0, source.CanvasSize.Y);
        double canvasScale = Math.Max(0.45, Math.Min(canvasW, canvasH) / 720.0);
        double scaledBurstPx = Math.Clamp(burstDistancePx * canvasScale, 4.0, 74.0);
        double shakeAmt = microShake ? 1.0 : 0.0;

        GraphHandle graph = source.Resources.GetGraph("chroma-ghost-graph");
        var fitTransform = new GraphTransformValues([
            new("fit", new GraphTransformValue(
                Affine2.Identity,
                new Rect2(0.0, 0.0, canvasW, canvasH)))
        ]);

        var tableBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(AngleLanes * (GraphSteps + 1));
        for (int lane = 0; lane < AngleLanes; lane++)
        {
            double baseAngle = -2.55 + lane * 0.58;
            for (int s = 0; s <= GraphSteps; s++)
            {
                double prog = s / (double)GraphSteps;
                var uniforms = new GraphUniformValues([
                    new(("burst", "progress"), UniformValue.Float(prog)),
                    new(("burst", "burstDistPx"), UniformValue.Float(scaledBurstPx)),
                    new(("burst", "ghostOpacity"), UniformValue.Float(ghostOpacity)),
                    new(("burst", "baseAngle"), UniformValue.Float(baseAngle)),
                    new(("burst", "snapPower"), UniformValue.Float(snapBackPower)),
                    new(("burst", "shakeAmt"), UniformValue.Float(shakeAmt)),
                    new(("burst", "cyanColor"), UniformValue.Color(cyanColor)),
                    new(("burst", "magentaColor"), UniformValue.Color(magentaColor)),
                    new(("burst", "goldColor"), UniformValue.Color(goldColor)),
                ]);
                tableBuilder.Add(new GraphBindingValue(graph, ParameterValues.Empty, uniforms, fitTransform));
            }
        }

        var tokenLanes = ImmutableDictionary.CreateBuilder<TokenId, int>();
        var tokens = source.Content.Tokens;
        for (int i = 0; i < tokens.Length; i++)
        {
            tokenLanes[tokens[i].Id] = i % AngleLanes;
        }

        return new ChromaGhostBurstData(
            motionCurve,
            tableBuilder.MoveToImmutable(),
            tokenLanes.ToImmutable());
    }

    public void Evaluate(in TextFrame frame, ChromaGhostBurstData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;
        var loads = frame.LineLoads;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            var perf = token.Performance;
            if (!perf.IsCurrent || !perf.Progress.HasValue)
                continue;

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

            double rawU = Math.Clamp(perf.Progress.Value, 0.0, 1.0);
            double u = Math.Clamp(data.MotionCurve.Evaluate(rawU), 0.0, 1.0);
            if (u <= 0.002 || u >= 0.998)
                continue;

            int lane = data.TokenAngleLanes.ContainsKey(token.TokenId)
                ? data.TokenAngleLanes[token.TokenId]
                : (i % AngleLanes);
            int step = Math.Clamp((int)Math.Round(u * GraphSteps), 0, GraphSteps);
            output.BindGraph(token.WithRuby, data.GraphTable[lane * (GraphSteps + 1) + step]);
        }
    }
}
