using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record PaintDripTransitionData(
    bool EnterEnabled,
    long EnterDurationUs,
    long ExitDurationUs,
    CurveValue MotionCurve,
    ImmutableArray<GraphBindingValue> EnterGraphTable,
    ImmutableArray<GraphBindingValue> ExitGraphTable,
    ImmutableDictionary<LineId, int> LineSeedLanes) : PreparedEffect;

public sealed class PaintDripTransition : IPureKaraokeEffect<PaintDripTransitionData>
{
    private const int GraphSteps = 64;
    private const int SeedLanes = 4;

    public PaintDripTransitionData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        bool enterEnabled = p.GetBoolean("enterEnabled");
        long enterDurationUs = Math.Clamp(p.GetDuration("enterDuration"), 150_000L, 1_600_000L);
        long exitDurationUs = Math.Clamp(p.GetDuration("exitDuration"), 200_000L, 1_400_000L);
        double dripLengthPx = Math.Clamp(p.GetNumber("dripLengthPx"), 16.0, 52.0);
        double columnWidthPx = Math.Clamp(p.GetNumber("columnWidthPx"), 12.0, 48.0);
        double viscosity = Math.Clamp(p.GetNumber("viscosity"), 0.1, 1.0);
        ColorRgba paintColor = p.GetColor("paintColor");
        ColorRgba sheenColor = p.GetColor("sheenColor");
        CurveValue motionCurve = p.GetCurve("motionCurve");

        double canvasScale = Math.Max(0.45, Math.Min(source.CanvasSize.X, source.CanvasSize.Y) / 720.0);
        double scaledDripLen = Math.Min(52.0, dripLengthPx * canvasScale);
        double scaledColW = Math.Clamp(columnWidthPx * canvasScale, 10.0, 64.0);

        GraphHandle graph = source.Resources.GetGraph("paint-drip");
        var fitTransform = new GraphTransformValues([
            new("fit", new GraphTransformValue(
                Affine2.Identity,
                new Rect2(0.0, 0.0, Math.Max(1.0, source.CanvasSize.X), Math.Max(1.0, source.CanvasSize.Y))))
        ]);

        var enterBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(SeedLanes * (GraphSteps + 1));
        var exitBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(SeedLanes * (GraphSteps + 1));

        for (int lane = 0; lane < SeedLanes; lane++)
        {
            double seedOffset = lane * 1.47 + 0.23;
            for (int s = 0; s <= GraphSteps; s++)
            {
                double prog = s / (double)GraphSteps;

                var enterUniforms = new GraphUniformValues([
                    new(("drip", "mode"), UniformValue.Float(-1.0)),
                    new(("drip", "progress"), UniformValue.Float(prog)),
                    new(("drip", "dripLengthPx"), UniformValue.Float(scaledDripLen)),
                    new(("drip", "columnWidthPx"), UniformValue.Float(scaledColW)),
                    new(("drip", "viscosity"), UniformValue.Float(viscosity)),
                    new(("drip", "seedOffset"), UniformValue.Float(seedOffset)),
                    new(("drip", "paintColor"), UniformValue.Color(paintColor)),
                    new(("drip", "sheenColor"), UniformValue.Color(sheenColor)),
                ]);
                enterBuilder.Add(new GraphBindingValue(graph, ParameterValues.Empty, enterUniforms, fitTransform));

                var exitUniforms = new GraphUniformValues([
                    new(("drip", "mode"), UniformValue.Float(1.0)),
                    new(("drip", "progress"), UniformValue.Float(prog)),
                    new(("drip", "dripLengthPx"), UniformValue.Float(scaledDripLen)),
                    new(("drip", "columnWidthPx"), UniformValue.Float(scaledColW)),
                    new(("drip", "viscosity"), UniformValue.Float(viscosity)),
                    new(("drip", "seedOffset"), UniformValue.Float(seedOffset)),
                    new(("drip", "paintColor"), UniformValue.Color(paintColor)),
                    new(("drip", "sheenColor"), UniformValue.Color(sheenColor)),
                ]);
                exitBuilder.Add(new GraphBindingValue(graph, ParameterValues.Empty, exitUniforms, fitTransform));
            }
        }

        var lineLanes = ImmutableDictionary.CreateBuilder<LineId, int>();
        var lines = source.Content.Lines;
        for (int i = 0; i < lines.Length; i++)
        {
            lineLanes[lines[i].Id] = i % SeedLanes;
        }

        return new PaintDripTransitionData(
            enterEnabled,
            enterDurationUs,
            exitDurationUs,
            motionCurve,
            enterBuilder.MoveToImmutable(),
            exitBuilder.MoveToImmutable(),
            lineLanes.ToImmutable());
    }

    public void Evaluate(in TextFrame frame, PaintDripTransitionData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;
        var loads = frame.LineLoads;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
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

            TextLineLoad? load = null;
            for (int l = 0; l < loads.Length; l++)
            {
                if (loads[l].Line.BindingId == token.BindingId)
                {
                    load = loads[l];
                    break;
                }
            }

            int lane = 0;
            if (load is not null && data.LineSeedLanes.ContainsKey(load.Line.LineId))
            {
                lane = data.LineSeedLanes[load.Line.LineId];
            }

            if (load is { Phase: TextLinePhase.ExitReplica })
            {
                long hideUs = load.HideTimeUs ?? frame.Indexes.Presentations.Get(token.BindingId)?.HideTimeUs ?? frame.TimeUs;
                double rawU = Math.Clamp((frame.TimeUs - hideUs) / (double)data.ExitDurationUs, 0.0, 1.0);
                double u = Math.Clamp(data.MotionCurve.Evaluate(rawU), 0.0, 1.0);

                if (u >= 1.0 - 1e-4)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                if (u > 1e-4)
                {
                    int step = Math.Clamp((int)Math.Round(u * GraphSteps), 0, GraphSteps);
                    output.BindGraph(token.WithRuby, data.ExitGraphTable[lane * (GraphSteps + 1) + step]);
                }
                continue;
            }

            if (!data.EnterEnabled)
                continue;

            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);
            long revealUs = pres?.RevealTimeUs ?? 0L;
            if (frame.TimeUs < revealUs)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            double enterRawU = Math.Clamp((frame.TimeUs - revealUs) / (double)data.EnterDurationUs, 0.0, 1.0);
            if (enterRawU >= 1.0 - 1e-4)
                continue;

            double enterU = Math.Clamp(data.MotionCurve.Evaluate(enterRawU), 0.0, 1.0);
            if (enterU <= 1e-4)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            int enterStep = Math.Clamp((int)Math.Round(enterU * GraphSteps), 0, GraphSteps);
            output.BindGraph(token.WithRuby, data.EnterGraphTable[lane * (GraphSteps + 1) + enterStep]);
        }
    }
}
