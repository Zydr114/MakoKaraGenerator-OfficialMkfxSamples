using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record SpacingGatherData(
    double GlidePx,
    long StaggerUs,
    long EnterDurationUs,
    long ExitDurationUs,
    bool SymmetricalExit) : PreparedEffect;

public sealed class SpacingGather : IPureKaraokeEffect<SpacingGatherData>
{
    public SpacingGatherData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        double glidePx = Math.Clamp(p.GetNumber("glidePx"), 8.0, 260.0);
        long staggerUs = (long)Math.Round(Math.Clamp(p.GetNumber("staggerMs"), 0.0, 120.0) * 1000.0);
        long enterDurationUs = (long)Math.Round(Math.Clamp(p.GetNumber("enterDurationMs"), 100.0, 1500.0) * 1000.0);
        long exitDurationUs = (long)Math.Round(Math.Clamp(p.GetNumber("exitDurationMs"), 120.0, 1500.0) * 1000.0);
        bool symmetricalExit = string.Equals(p.GetEnum("exitMode"), "symmetrical", StringComparison.Ordinal);

        return new SpacingGatherData(
            glidePx,
            staggerUs,
            enterDurationUs,
            exitDurationUs,
            symmetricalExit);
    }

    public void Evaluate(in TextFrame frame, SpacingGatherData data, TextOutput output)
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
            double lineMinX = double.MaxValue;
            double lineMaxX = double.MinValue;

            for (int i = 0; i < tokens.Length; i++)
            {
                if (tokens[i].BindingId != load.Line.BindingId)
                    continue;
                lineCount++;
                int gIdx = FindGeometry(geometries, tokens[i].WithRuby);
                if (gIdx >= 0)
                {
                    double cx = geometries[gIdx].BaseGeometry.AdvanceBounds.Center.X;
                    if (cx < lineMinX) lineMinX = cx;
                    if (cx > lineMaxX) lineMaxX = cx;
                }
            }

            if (lineCount == 0)
                continue;

            double lineMidX = lineMinX <= lineMaxX ? 0.5 * (lineMinX + lineMaxX) : 0.0;

            if (load.Phase == TextLinePhase.ExitReplica)
            {
                EvaluateLineExit(in frame, load, tokens, geometries, lineCount, lineMidX, data, output);
            }
            else
            {
                EvaluateLineEnter(in frame, load, tokens, geometries, lineCount, data, output);
            }
        }
    }

    private static void EvaluateLineEnter(
        in TextFrame frame,
        TextLineLoad load,
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        int lineCount,
        SpacingGatherData data,
        TextOutput output)
    {
        long revealUs = load.RevealTimeUs;
        long staggerUs = data.StaggerUs;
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

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (token.BindingId != load.Line.BindingId)
                continue;

            int gIdx = FindGeometry(geometries, token.WithRuby);
            bool canTransform = gIdx >= 0 && geometries[gIdx].BaseGeometry.CanTransformIndependently;
            int rank = ComputeVisualRank(tokens, geometries, i, load.Line.BindingId);
            long startUs = revealUs + rank * staggerUs;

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
            double fade = Ease.OutCubic(t);

            output.MultiplyOpacity(token.WithRuby, Math.Clamp(fade, 0.0, 1.0));
            if (canTransform)
            {
                double dx = data.GlidePx * (1.0 - ease);
                if (Math.Abs(dx) > 0.01)
                    output.AppendTransform(token.WithRuby, Affine2.Translation(dx, 0.0));
            }
        }
    }

    private static void EvaluateLineExit(
        in TextFrame frame,
        TextLineLoad load,
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        int lineCount,
        double lineMidX,
        SpacingGatherData data,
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

        long staggerUs = Math.Min(data.StaggerUs, totalWindowUs / Math.Max(1, lineCount + 1));
        long totalStaggerUs = (lineCount - 1) * staggerUs;
        long charUs = Math.Max(50_000L, totalWindowUs - totalStaggerUs);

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
            int rank = ComputeVisualRank(tokens, geometries, i, load.Line.BindingId);
            int orderRank = data.SymmetricalExit
                ? Math.Abs(rank - lineCount / 2)
                : rank;
            long delayUs = data.SymmetricalExit
                ? (long)Math.Round(orderRank * (staggerUs * 0.8))
                : rank * staggerUs;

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
                double dirSign = -1.0;
                if (data.SymmetricalExit)
                {
                    double cx = gIdx >= 0 ? geometries[gIdx].BaseGeometry.AdvanceBounds.Center.X : lineMidX;
                    dirSign = cx >= lineMidX ? 1.0 : -1.0;
                }

                double dx = dirSign * data.GlidePx * motion;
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

    private static int ComputeVisualRank(
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        int index,
        BindingId bindingId)
    {
        int gIdx = FindGeometry(geometries, tokens[index].WithRuby);
        double myX = gIdx >= 0 ? geometries[gIdx].BaseGeometry.AdvanceBounds.Center.X : index * 50.0;

        int rank = 0;
        for (int j = 0; j < tokens.Length; j++)
        {
            if (j == index || tokens[j].BindingId != bindingId)
                continue;
            int og = FindGeometry(geometries, tokens[j].WithRuby);
            double ox = og >= 0 ? geometries[og].BaseGeometry.AdvanceBounds.Center.X : j * 50.0;
            if (ox < myX - 1e-3 || (Math.Abs(ox - myX) <= 1e-3 && j < index))
                rank++;
        }
        return rank;
    }
}
