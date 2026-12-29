using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record BaselineMaskRiseData(
    double ClipOffsetPx,
    double SlidePx,
    bool CharWave,
    long EnterDurationUs,
    long ExitDurationUs,
    GraphResource ClipGraph,
    FloatSlot ClipCanvasYSlot) : PreparedEffect;

public sealed class BaselineMaskRise : IPureKaraokeEffect<BaselineMaskRiseData>
{
    private const long WaveStaggerUs = 32_000;

    public BaselineMaskRiseData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        double clipOffsetPx = Math.Clamp(p.GetNumber("clipOffsetPx"), -20.0, 36.0);
        double slidePx = Math.Clamp(p.GetNumber("slidePx"), 24.0, 240.0);
        bool charWave = string.Equals(p.GetEnum("staggerMode"), "charWave", StringComparison.Ordinal);
        double featherPx = Math.Clamp(p.GetNumber("featherPx"), 0.5, 24.0);
        long enterDurationUs = (long)Math.Round(Math.Clamp(p.GetNumber("enterDurationMs"), 140.0, 1400.0) * 1000.0);
        long exitDurationUs = (long)Math.Round(Math.Clamp(p.GetNumber("exitDurationMs"), 140.0, 1400.0) * 1000.0);

        ParameterValues graphParams = new([
            new("featherPx", new ParameterValue.Number(featherPx)),
        ]);
        GraphResource clipGraph = source.Resources.Graph("baseline-clip", graphParams);
        FloatSlot clipYSlot = clipGraph.Float("clip", "clipCanvasY");

        return new BaselineMaskRiseData(
            clipOffsetPx,
            slidePx,
            charWave,
            enterDurationUs,
            exitDurationUs,
            clipGraph,
            clipYSlot);
    }

    public void Evaluate(in TextFrame frame, BaselineMaskRiseData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        if (tokens.Length == 0)
            return;

        var loads = frame.LineLoads;
        var geometries = frame.Geometry;

        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            int lineCount = 0;
            double maxBaselineCanvasY = double.MinValue;

            for (int i = 0; i < tokens.Length; i++)
            {
                if (tokens[i].BindingId != load.Line.BindingId)
                    continue;
                lineCount++;
                int gIdx = FindGeometry(geometries, tokens[i].WithRuby);
                if (gIdx >= 0)
                {
                    var g = geometries[gIdx].BaseGeometry;
                    Point2 worldBase = g.BaseWorldMatrix.Map(new Point2(g.AdvanceBounds.Center.X, g.Baseline.Y));
                    if (worldBase.Y > maxBaselineCanvasY)
                        maxBaselineCanvasY = worldBase.Y;
                }
            }

            if (lineCount == 0)
                continue;

            double clipCanvasY = maxBaselineCanvasY > double.MinValue
                ? maxBaselineCanvasY + data.ClipOffsetPx
                : 10000.0;

            if (load.Phase == TextLinePhase.ExitReplica)
                EvaluateExit(in frame, load, tokens, geometries, lineCount, clipCanvasY, data, output);
            else
                EvaluateEnter(in frame, load, tokens, geometries, lineCount, clipCanvasY, data, output);
        }
    }

    private static void EvaluateEnter(
        in TextFrame frame,
        TextLineLoad load,
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        int lineCount,
        double clipCanvasY,
        BaselineMaskRiseData data,
        TextOutput output)
    {
        long revealUs = load.RevealTimeUs;
        long staggerUs = data.CharWave ? WaveStaggerUs : 0L;
        long charUs = data.EnterDurationUs;

        var pres = frame.Indexes.Presentations.Get(load.Line.BindingId);
        long? hideUs = load.HideTimeUs ?? pres?.HideTimeUs;
        if (hideUs is { } hUs && hUs > revealUs)
        {
            long availUs = Math.Max(80_000L, (long)((hUs - revealUs) * 0.72));
            long totalUs = (lineCount - 1) * staggerUs + charUs;
            if (totalUs > availUs && totalUs > 0)
            {
                double ratio = availUs / (double)totalUs;
                staggerUs = (long)Math.Round(staggerUs * ratio);
                charUs = Math.Max(40_000L, (long)Math.Round(charUs * ratio));
            }
        }

        bool anyActive = false;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (token.BindingId != load.Line.BindingId)
                continue;

            int rank = data.CharWave ? ComputeVisualRank(tokens, geometries, i, load.Line.BindingId) : 0;
            long startUs = revealUs + rank * staggerUs;

            if (frame.TimeUs <= startUs)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            long elapsed = frame.TimeUs - startUs;
            if (elapsed >= charUs)
                continue;

            anyActive = true;
            double t = Math.Clamp(elapsed / (double)charUs, 0.0, 1.0);
            double ease = Ease.OutCubic(t);
            double fadeIn = Math.Clamp(t / 0.14, 0.0, 1.0);
            double dy = data.SlidePx * (1.0 - ease);

            output.MultiplyOpacity(token.WithRuby, fadeIn);
            if (CanTransform(geometries, token.WithRuby))
                output.AppendTransform(token.WithRuby, Affine2.Translation(0.0, dy));
        }

        if (anyActive && maxClipValid(clipCanvasY))
        {
            var handle = output.AppendGraph(load.Target, data.ClipGraph, 1.0);
            handle.Set(data.ClipCanvasYSlot, clipCanvasY);
        }
    }

    private static void EvaluateExit(
        in TextFrame frame,
        TextLineLoad load,
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        int lineCount,
        double clipCanvasY,
        BaselineMaskRiseData data,
        TextOutput output)
    {
        long maxWindowUs = load.ExitDurationUs > 0L ? load.ExitDurationUs : data.ExitDurationUs;
        long totalWindowUs = Math.Min(data.ExitDurationUs, maxWindowUs);
        if (totalWindowUs <= 0L)
        {
            for (int i = 0; i < tokens.Length; i++)
                if (tokens[i].BindingId == load.Line.BindingId)
                    output.MultiplyOpacity(tokens[i].WithRuby, 0.0);
            return;
        }

        long staggerUs = data.CharWave ? Math.Min(WaveStaggerUs, totalWindowUs / Math.Max(1, lineCount + 1)) : 0L;
        long totalStaggerUs = (lineCount - 1) * staggerUs;
        long charUs = Math.Max(50_000L, totalWindowUs - totalStaggerUs);

        var pres = frame.Indexes.Presentations.Get(load.Line.BindingId);
        long hideUs = load.HideTimeUs ?? pres?.HideTimeUs ?? frame.TimeUs;
        long lineElapsed = Math.Max(0L, frame.TimeUs - hideUs);

        bool anyActive = false;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (token.BindingId != load.Line.BindingId)
                continue;

            int rank = data.CharWave ? ComputeVisualRank(tokens, geometries, i, load.Line.BindingId) : 0;
            long delayUs = rank * staggerUs;
            if (lineElapsed <= delayUs)
                continue;

            long uElapsed = lineElapsed - delayUs;
            if (uElapsed >= charUs)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            double t = Math.Clamp(uElapsed / (double)charUs, 0.0, 1.0);
            double motion = Ease.InQuad(t);
            double fadeOut = Math.Clamp((1.0 - t) / 0.25, 0.0, 1.0);
            if (fadeOut <= 0.002)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            anyActive = true;
            double dy = data.SlidePx * motion;
            output.MultiplyOpacity(token.WithRuby, fadeOut);
            if (CanTransform(geometries, token.WithRuby))
                output.AppendTransform(token.WithRuby, Affine2.Translation(0.0, dy));
        }

        if (anyActive && maxClipValid(clipCanvasY))
        {
            var handle = output.AppendGraph(load.Target, data.ClipGraph, 1.0);
            handle.Set(data.ClipCanvasYSlot, clipCanvasY);
        }
    }

    private static bool maxClipValid(double y) => y < 9000.0;

    private static int FindGeometry(ImmutableArray<TokenGeometrySample> geometries, TokenFamilyTarget target)
    {
        for (int i = 0; i < geometries.Length; i++)
        {
            if (geometries[i].WithRuby == target)
                return i;
        }
        return -1;
    }

    private static bool CanTransform(ImmutableArray<TokenGeometrySample> geometries, TokenFamilyTarget target)
    {
        int idx = FindGeometry(geometries, target);
        return idx >= 0 && geometries[idx].BaseGeometry.CanTransformIndependently;
    }

    private static int ComputeVisualRank(
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        int index,
        BindingId bindingId)
    {
        double myX = index * 50.0;
        for (int g = 0; g < geometries.Length; g++)
        {
            if (geometries[g].WithRuby == tokens[index].WithRuby)
            {
                myX = geometries[g].BaseGeometry.AdvanceBounds.Center.X;
                break;
            }
        }

        int rank = 0;
        for (int j = 0; j < tokens.Length; j++)
        {
            if (j == index || tokens[j].BindingId != bindingId)
                continue;
            double ox = j * 50.0;
            for (int g = 0; g < geometries.Length; g++)
            {
                if (geometries[g].WithRuby == tokens[j].WithRuby)
                {
                    ox = geometries[g].BaseGeometry.AdvanceBounds.Center.X;
                    break;
                }
            }
            if (ox < myX - 1e-3 || (Math.Abs(ox - myX) <= 1e-3 && j < index))
                rank++;
        }
        return rank;
    }
}
