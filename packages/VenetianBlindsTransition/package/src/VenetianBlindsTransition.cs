using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record VenetianBlindsData(
    bool EnterEnabled,
    long EnterDurationUs,
    long ExitDurationUs,
    CurveValue MotionCurve,
    ImmutableArray<GraphBindingValue> EnterTable,
    ImmutableArray<GraphBindingValue> ExitTable) : PreparedEffect;

public sealed class VenetianBlindsTransition : IPureKaraokeEffect<VenetianBlindsData>
{
    private const int Steps = 80;

    public VenetianBlindsData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        bool enterEnabled = p.GetBoolean("enterEnabled");
        long enterDurationUs = Math.Clamp(p.GetDuration("enterDuration"), 150_000L, 1_600_000L);
        long exitDurationUs = Math.Clamp(p.GetDuration("exitDuration"), 150_000L, 1_400_000L);
        double slatHeightPx = Math.Clamp(p.GetNumber("slatHeightPx"), 10.0, 48.0);
        double tiltDeg = Math.Clamp(p.GetNumber("tiltDeg"), -35.0, 35.0);
        double staggerRatio = Math.Clamp(p.GetNumber("staggerRatio"), 0.0, 0.72);
        double sheenStrength = Math.Clamp(p.GetNumber("sheenStrength"), 0.0, 1.2);
        ColorRgba highlightColor = p.GetColor("highlightColor");
        CurveValue motionCurve = p.GetCurve("motionCurve");

        double canvasW = Math.Max(1.0, source.CanvasSize.X);
        double canvasH = Math.Max(1.0, source.CanvasSize.Y);
        double canvasScale = Math.Max(0.45, Math.Min(canvasW, canvasH) / 720.0);
        double scaledSlat = Math.Clamp(slatHeightPx * canvasScale, 8.0, 56.0);
        double tiltRad = tiltDeg * (Math.PI / 180.0);

        GraphHandle graph = source.Resources.GetGraph("venetian-blinds");
        var fitTransform = new GraphTransformValues([
            new("fit", new GraphTransformValue(
                Affine2.Identity,
                new Rect2(0.0, 0.0, canvasW, canvasH)))
        ]);

        var enterBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(Steps + 1);
        var exitBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(Steps + 1);
        for (int s = 0; s <= Steps; s++)
        {
            double prog = s / (double)Steps;
            var enterUniforms = new GraphUniformValues([
                new(("blinds", "mode"), UniformValue.Float(-1.0)),
                new(("blinds", "progress"), UniformValue.Float(prog)),
                new(("blinds", "slatHeightPx"), UniformValue.Float(scaledSlat)),
                new(("blinds", "tiltRad"), UniformValue.Float(tiltRad)),
                new(("blinds", "staggerRatio"), UniformValue.Float(staggerRatio)),
                new(("blinds", "sheenStrength"), UniformValue.Float(sheenStrength)),
                new(("blinds", "highlightColor"), UniformValue.Color(highlightColor)),
            ]);
            enterBuilder.Add(new GraphBindingValue(graph, ParameterValues.Empty, enterUniforms, fitTransform));

            var exitUniforms = new GraphUniformValues([
                new(("blinds", "mode"), UniformValue.Float(1.0)),
                new(("blinds", "progress"), UniformValue.Float(prog)),
                new(("blinds", "slatHeightPx"), UniformValue.Float(scaledSlat)),
                new(("blinds", "tiltRad"), UniformValue.Float(tiltRad)),
                new(("blinds", "staggerRatio"), UniformValue.Float(staggerRatio)),
                new(("blinds", "sheenStrength"), UniformValue.Float(sheenStrength)),
                new(("blinds", "highlightColor"), UniformValue.Color(highlightColor)),
            ]);
            exitBuilder.Add(new GraphBindingValue(graph, ParameterValues.Empty, exitUniforms, fitTransform));
        }

        return new VenetianBlindsData(
            enterEnabled,
            enterDurationUs,
            exitDurationUs,
            motionCurve,
            enterBuilder.MoveToImmutable(),
            exitBuilder.MoveToImmutable());
    }

    public void Evaluate(in TextFrame frame, VenetianBlindsData data, TextOutput output)
    {
        var loads = frame.LineLoads;
        var tokens = frame.Presentations.TokensInBinding;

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
                    int step = Math.Clamp((int)Math.Round(u * Steps), 0, Steps);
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

            int enterStep = Math.Clamp((int)Math.Round(enterU * Steps), 0, Steps);
            output.BindGraph(load.Target, data.EnterTable[enterStep]);
        }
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
