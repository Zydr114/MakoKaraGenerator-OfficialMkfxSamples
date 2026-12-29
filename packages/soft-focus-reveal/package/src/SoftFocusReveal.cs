using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record SoftFocusRevealData(
    double MaxBlurSigmaPx,
    double ScaleDelta,
    long EnterDurationUs,
    long ExitDurationUs,
    ImmutableArray<GraphBindingValue> BlurTable) : PreparedEffect;

public sealed class SoftFocusReveal : IPureKaraokeEffect<SoftFocusRevealData>
{
    private const int TableSteps = 32;

    public SoftFocusRevealData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        double maxSigma = Math.Clamp(p.GetNumber("maxBlurSigmaPx"), 1.0, 24.0);
        double scaleDelta = Math.Clamp(p.GetNumber("scaleDelta"), 0.0, 0.35);
        long enterDurationUs = (long)Math.Round(Math.Clamp(p.GetNumber("enterDurationMs"), 150.0, 1500.0) * 1000.0);
        long exitDurationUs = (long)Math.Round(Math.Clamp(p.GetNumber("exitDurationMs"), 150.0, 1500.0) * 1000.0);

        GraphHandle graph = source.Resources.GetGraph("token-blur");
        Rect2 canvasBounds = new(0.0, 0.0, source.CanvasSize.X, source.CanvasSize.Y);
        var fitTransform = new GraphTransformValues(
            [new("fit", new GraphTransformValue(Affine2.Identity, canvasBounds))]);

        var tableBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(TableSteps + 1);
        for (int i = 0; i <= TableSteps; i++)
        {
            double sigma = maxSigma * (i / (double)TableSteps);
            var gp = new ParameterValues([new("blurSigmaPx", new ParameterValue.Number(sigma))]);
            tableBuilder.Add(new GraphBindingValue(graph, gp, GraphUniformValues.Empty, fitTransform));
        }

        return new SoftFocusRevealData(
            maxSigma,
            scaleDelta,
            enterDurationUs,
            exitDurationUs,
            tableBuilder.MoveToImmutable());
    }

    public void Evaluate(in TextFrame frame, SoftFocusRevealData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        if (tokens.Length == 0)
            return;

        var loads = frame.LineLoads;
        var geometries = frame.Geometry;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            var load = FindLineLoad(loads, token.BindingId);
            if (load is null)
                continue;

            int gIdx = FindGeometry(geometries, token.WithRuby);
            bool canTransform = gIdx >= 0 && geometries[gIdx].BaseGeometry.CanTransformIndependently;
            var pres = frame.Indexes.Presentations.Get(token.BindingId);

            if (load.Phase == TextLinePhase.ExitReplica)
            {
                long maxWindowUs = load.ExitDurationUs > 0L ? load.ExitDurationUs : data.ExitDurationUs;
                long effExitUs = Math.Min(data.ExitDurationUs, maxWindowUs);
                if (effExitUs <= 0L)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                long hideUs = load.HideTimeUs ?? pres?.HideTimeUs ?? frame.TimeUs;
                long elapsedUs = Math.Max(0L, frame.TimeUs - hideUs);
                if (elapsedUs >= effExitUs)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                double t = Math.Clamp(elapsedUs / (double)effExitUs, 0.0, 1.0);
                double blurRatio = Ease.InQuad(t);
                double opacity = Math.Clamp(1.0 - Ease.OutCubic(t), 0.0, 1.0);
                if (opacity <= 0.002)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                output.MultiplyOpacity(token.WithRuby, opacity);
                if (canTransform && data.ScaleDelta > 1e-4)
                {
                    double scale = Math.Max(0.05, 1.0 + data.ScaleDelta * blurRatio);
                    output.AppendTransform(token.WithRuby, Affine2.ScaleAt(scale, geometries[gIdx].BaseGeometry.AdvanceBounds.Center));
                }

                int bucket = Math.Clamp((int)Math.Round(blurRatio * TableSteps), 0, TableSteps);
                if (bucket > 0)
                    output.BindGraph(token.WithRuby, data.BlurTable[bucket]);
                continue;
            }

            long revealUs = load.RevealTimeUs;
            long effEnterUs = data.EnterDurationUs;
            long? lineHideUs = load.HideTimeUs ?? pres?.HideTimeUs;
            if (lineHideUs is { } hUs && hUs > revealUs)
                effEnterUs = Math.Min(effEnterUs, hUs - revealUs);

            if (effEnterUs <= 0L)
                continue;

            long enterElapsed = frame.TimeUs - revealUs;
            if (enterElapsed <= 0L)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            // 演唱驻留期严格跳过 BindGraph，保持零模糊与零冲突
            if (enterElapsed >= effEnterUs)
                continue;

            double enterT = Math.Clamp(enterElapsed / (double)effEnterUs, 0.0, 1.0);
            double ease = Ease.OutCubic(enterT);
            double remain = 1.0 - ease;
            double enterOpacity = Math.Clamp(ease, 0.0, 1.0);

            output.MultiplyOpacity(token.WithRuby, enterOpacity);
            if (canTransform && data.ScaleDelta > 1e-4)
            {
                double scale = Math.Max(0.05, 1.0 + data.ScaleDelta * remain);
                output.AppendTransform(token.WithRuby, Affine2.ScaleAt(scale, geometries[gIdx].BaseGeometry.AdvanceBounds.Center));
            }

            int enterBucket = Math.Clamp((int)Math.Round(remain * TableSteps), 0, TableSteps);
            if (enterBucket > 0)
                output.BindGraph(token.WithRuby, data.BlurTable[enterBucket]);
        }
    }

    private static TextLineLoad? FindLineLoad(ImmutableArray<TextLineLoad> loads, BindingId bindingId)
    {
        for (int i = 0; i < loads.Length; i++)
        {
            if (loads[i].Line.BindingId == bindingId)
                return loads[i];
        }
        return null;
    }

    private static int FindGeometry(ImmutableArray<TokenGeometrySample> geometries, TokenFamilyTarget target)
    {
        for (int i = 0; i < geometries.Length; i++)
        {
            if (geometries[i].WithRuby == target)
                return i;
        }
        return -1;
    }
}
