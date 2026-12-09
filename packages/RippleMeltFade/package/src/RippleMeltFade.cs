using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record RippleMeltFadeData(
    bool EnterEnabled,
    long EnterDurationUs,
    long ExitDurationUs,
    CurveValue MotionCurve,
    ImmutableArray<GraphBindingValue> EnterGraphTable,
    ImmutableArray<GraphBindingValue> ExitGraphTable,
    ImmutableDictionary<LineId, int> LineSeedLanes) : PreparedEffect;

public sealed class RippleMeltFade : IPureKaraokeEffect<RippleMeltFadeData>
{
    private const int GraphSteps = 64;
    private const int SeedLanes = 4;

    public RippleMeltFadeData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        bool enterEnabled = p.GetBoolean("enterEnabled");
        long enterDurationUs = Math.Clamp(p.GetDuration("enterDuration"), 100_000L, 1_800_000L);
        long exitDurationUs = Math.Clamp(p.GetDuration("exitDuration"), 100_000L, 1_500_000L);
        double rippleSpacingPx = Math.Clamp(p.GetNumber("rippleSpacingPx"), 40.0, 200.0);
        double refractPx = Math.Clamp(p.GetNumber("refractPx"), 0.0, 20.0);
        double ringSoftness = Math.Clamp(p.GetNumber("ringSoftness"), 0.06, 0.55);
        ColorRgba highlightColor = p.GetColor("highlightColor");
        CurveValue motionCurve = p.GetCurve("motionCurve");

        double canvasScale = Math.Max(0.45, Math.Min(source.CanvasSize.X, source.CanvasSize.Y) / 720.0);
        double scaledSpacingPx = rippleSpacingPx * canvasScale;
        double scaledRefractPx = Math.Min(20.0, refractPx * canvasScale);

        GraphHandle graph = source.Resources.GetGraph("ripple-melt");
        var fitTransform = new GraphTransformValues([
            new("fit", new GraphTransformValue(
                Affine2.Identity,
                new Rect2(0.0, 0.0, Math.Max(1.0, source.CanvasSize.X), Math.Max(1.0, source.CanvasSize.Y))))
        ]);

        var enterBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(SeedLanes * (GraphSteps + 1));
        var exitBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(SeedLanes * (GraphSteps + 1));

        for (int lane = 0; lane < SeedLanes; lane++)
        {
            double seedOffset = lane * 1.29 + 0.11;
            for (int s = 0; s <= GraphSteps; s++)
            {
                double prog = s / (double)GraphSteps;

                var enterUniforms = new GraphUniformValues([
                    new(("ripple", "mode"), UniformValue.Float(-1.0)),
                    new(("ripple", "progress"), UniformValue.Float(prog)),
                    new(("ripple", "spacingPx"), UniformValue.Float(scaledSpacingPx)),
                    new(("ripple", "refractPx"), UniformValue.Float(scaledRefractPx)),
                    new(("ripple", "ringSoftness"), UniformValue.Float(ringSoftness)),
                    new(("ripple", "seedOffset"), UniformValue.Float(seedOffset)),
                    new(("ripple", "highlightColor"), UniformValue.Color(highlightColor)),
                ]);
                enterBuilder.Add(new GraphBindingValue(graph, ParameterValues.Empty, enterUniforms, fitTransform));

                var exitUniforms = new GraphUniformValues([
                    new(("ripple", "mode"), UniformValue.Float(1.0)),
                    new(("ripple", "progress"), UniformValue.Float(prog)),
                    new(("ripple", "spacingPx"), UniformValue.Float(scaledSpacingPx)),
                    new(("ripple", "refractPx"), UniformValue.Float(scaledRefractPx)),
                    new(("ripple", "ringSoftness"), UniformValue.Float(ringSoftness)),
                    new(("ripple", "seedOffset"), UniformValue.Float(seedOffset)),
                    new(("ripple", "highlightColor"), UniformValue.Color(highlightColor)),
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

        return new RippleMeltFadeData(
            enterEnabled,
            enterDurationUs,
            exitDurationUs,
            motionCurve,
            enterBuilder.MoveToImmutable(),
            exitBuilder.MoveToImmutable(),
            lineLanes.ToImmutable());
    }

    public void Evaluate(in TextFrame frame, RippleMeltFadeData data, TextOutput output)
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
