using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record CenterSplitRevealData(
    double SpreadPx,
    bool CenterOutEnter,
    long StaggerUs,
    long EnterDurationUs,
    long ExitDurationUs) : PreparedEffect;

public sealed class CenterSplitReveal : IPureKaraokeEffect<CenterSplitRevealData>
{
    public CenterSplitRevealData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        return new CenterSplitRevealData(
            Math.Clamp(p.GetNumber("spreadPx"), 8.0, 240.0),
            string.Equals(p.GetEnum("enterDirection"), "centerOut", StringComparison.Ordinal),
            (long)Math.Round(Math.Clamp(p.GetNumber("staggerMs"), 0.0, 100.0) * 1000.0),
            (long)Math.Round(Math.Clamp(p.GetNumber("enterDurationMs"), 100.0, 1400.0) * 1000.0),
            (long)Math.Round(Math.Clamp(p.GetNumber("exitDurationMs"), 100.0, 1400.0) * 1000.0));
    }

    public void Evaluate(in TextFrame frame, CenterSplitRevealData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        if (tokens.Length == 0)
            return;

        var loads = frame.LineLoads;
        var geometries = frame.Geometry;

        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            double minX = double.MaxValue;
            double maxX = double.MinValue;
            int lineCount = 0;

            for (int i = 0; i < tokens.Length; i++)
            {
                if (tokens[i].BindingId != load.Line.BindingId)
                    continue;
                lineCount++;
                int gIdx = FindGeometry(geometries, tokens[i].WithRuby);
                if (gIdx >= 0)
                {
                    double cx = geometries[gIdx].BaseGeometry.AdvanceBounds.Center.X;
                    if (cx < minX) minX = cx;
                    if (cx > maxX) maxX = cx;
                }
            }

            if (lineCount == 0)
                continue;

            double midX = minX <= maxX ? 0.5 * (minX + maxX) : 0.0;
            double halfSpan = Math.Max(1.0, 0.5 * (maxX - minX));

            if (load.Phase == TextLinePhase.ExitReplica)
                EvaluateExit(in frame, load, tokens, geometries, lineCount, midX, halfSpan, data, output);
            else
                EvaluateEnter(in frame, load, tokens, geometries, lineCount, midX, halfSpan, data, output);
        }
    }

    private static void EvaluateEnter(
        in TextFrame frame,
        TextLineLoad load,
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        int lineCount,
        double midX,
        double halfSpan,
        CenterSplitRevealData data,
        TextOutput output)
    {
        int halfSteps = Math.Max(1, lineCount / 2);
        long staggerUs = data.StaggerUs;
        long charUs = data.EnterDurationUs;

        var pres = frame.Indexes.Presentations.Get(load.Line.BindingId);
        long? hideUs = load.HideTimeUs ?? pres?.HideTimeUs;
        if (hideUs is { } hUs && hUs > load.RevealTimeUs)
        {
            long availUs = Math.Max(80_000L, (long)((hUs - load.RevealTimeUs) * 0.72));
            long totalUs = halfSteps * staggerUs + charUs;
            if (totalUs > availUs && totalUs > 0)
            {
                double ratio = availUs / (double)totalUs;
                staggerUs = (long)Math.Round(staggerUs * ratio);
                charUs = Math.Max(40_000L, (long)Math.Round(charUs * ratio));
            }
        }

        long maxDelayUs = halfSteps * staggerUs;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (token.BindingId != load.Line.BindingId)
                continue;

            int gIdx = FindGeometry(geometries, token.WithRuby);
            bool canTransform = gIdx >= 0 && geometries[gIdx].BaseGeometry.CanTransformIndependently;
            double cx = gIdx >= 0 ? geometries[gIdx].BaseGeometry.AdvanceBounds.Center.X : midX;
            double distNorm = Math.Clamp(Math.Abs(cx - midX) / halfSpan, 0.0, 1.0);
            double orderNorm = data.CenterOutEnter ? distNorm : (1.0 - distNorm);
            long startUs = load.RevealTimeUs + (long)Math.Round(orderNorm * maxDelayUs);

            if (frame.TimeUs <= startUs)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            long elapsedUs = frame.TimeUs - startUs;
            if (elapsedUs >= charUs)
                continue;

            double t = Math.Clamp(elapsedUs / (double)charUs, 0.0, 1.0);
            double ease = Ease.OutCubic(t);
            double sideSign = cx >= midX ? 1.0 : -1.0;
            double offsetSign = data.CenterOutEnter ? -sideSign : sideSign;

            output.MultiplyOpacity(token.WithRuby, Math.Clamp(ease, 0.0, 1.0));
            if (canTransform)
            {
                double dx = offsetSign * data.SpreadPx * (0.4 + 0.6 * distNorm) * (1.0 - ease);
                if (Math.Abs(dx) > 0.01)
                    output.AppendTransform(token.WithRuby, Affine2.Translation(dx, 0.0));
            }
        }
    }

    private static void EvaluateExit(
        in TextFrame frame,
        TextLineLoad load,
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        int lineCount,
        double midX,
        double halfSpan,
        CenterSplitRevealData data,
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

        int halfSteps = Math.Max(1, lineCount / 2);
        long staggerUs = Math.Min(data.StaggerUs, totalWindowUs / Math.Max(1, halfSteps + 2));
        long maxDelayUs = halfSteps * staggerUs;
        long charUs = Math.Max(50_000L, totalWindowUs - maxDelayUs);

        var pres = frame.Indexes.Presentations.Get(load.Line.BindingId);
        long hideUs = load.HideTimeUs ?? pres?.HideTimeUs ?? frame.TimeUs;
        long lineElapsedUs = Math.Max(0L, frame.TimeUs - hideUs);

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (token.BindingId != load.Line.BindingId)
                continue;

            int gIdx = FindGeometry(geometries, token.WithRuby);
            bool canTransform = gIdx >= 0 && geometries[gIdx].BaseGeometry.CanTransformIndependently;
            double cx = gIdx >= 0 ? geometries[gIdx].BaseGeometry.AdvanceBounds.Center.X : midX;
            double distNorm = Math.Clamp(Math.Abs(cx - midX) / halfSpan, 0.0, 1.0);
            long delayUs = (long)Math.Round((1.0 - distNorm) * maxDelayUs);

            if (lineElapsedUs <= delayUs)
                continue;

            long uElapsed = lineElapsedUs - delayUs;
            if (uElapsed >= charUs)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            double t = Math.Clamp(uElapsed / (double)charUs, 0.0, 1.0);
            double motion = Ease.InQuad(t);
            double opacity = Math.Clamp(1.0 - Ease.OutCubic(t), 0.0, 1.0);
            if (opacity <= 0.002)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            output.MultiplyOpacity(token.WithRuby, opacity);
            if (canTransform)
            {
                double sideSign = cx >= midX ? 1.0 : -1.0;
                double dx = -sideSign * data.SpreadPx * (0.35 + 0.65 * distNorm) * motion;
                if (Math.Abs(dx) > 0.01)
                    output.AppendTransform(token.WithRuby, Affine2.Translation(dx, 0.0));
            }
        }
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
