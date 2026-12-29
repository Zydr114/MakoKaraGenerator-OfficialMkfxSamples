using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record PageTurnFlipData(
    string HingeMode,
    double MaxAngleRad,
    long StaggerUs,
    long EnterDurationUs,
    long ExitDurationUs) : PreparedEffect;

public sealed class PageTurnFlip : IPureKaraokeEffect<PageTurnFlipData>
{
    public PageTurnFlipData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        return new PageTurnFlipData(
            p.GetEnum("hingeMode"),
            Math.Clamp(p.GetNumber("maxAngleDeg"), 15.0, 82.0) * (Math.PI / 180.0),
            (long)Math.Round(Math.Clamp(p.GetNumber("staggerMs"), 0.0, 100.0) * 1000.0),
            (long)Math.Round(Math.Clamp(p.GetNumber("enterDurationMs"), 120.0, 1500.0) * 1000.0),
            (long)Math.Round(Math.Clamp(p.GetNumber("exitDurationMs"), 120.0, 1500.0) * 1000.0));
    }

    public void Evaluate(in TextFrame frame, PageTurnFlipData data, TextOutput output)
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
            double minLeft = double.MaxValue;
            double minTop = double.MaxValue;
            double maxRight = double.MinValue;
            double maxBottom = double.MinValue;

            for (int i = 0; i < tokens.Length; i++)
            {
                if (tokens[i].BindingId != load.Line.BindingId)
                    continue;
                lineCount++;
                int gIdx = FindGeometry(geometries, tokens[i].WithRuby);
                if (gIdx >= 0)
                {
                    Rect2 b = geometries[gIdx].BaseGeometry.AdvanceBounds;
                    if (b.Left < minLeft) minLeft = b.Left;
                    if (b.Top < minTop) minTop = b.Top;
                    if (b.Right > maxRight) maxRight = b.Right;
                    if (b.Bottom > maxBottom) maxBottom = b.Bottom;
                }
            }

            if (lineCount == 0)
                continue;

            Point2 linePivot = string.Equals(data.HingeMode, "leftEdge", StringComparison.Ordinal)
                ? new Point2(minLeft, 0.5 * (minTop + maxBottom))
                : new Point2(0.5 * (minLeft + maxRight), minTop);

            if (load.Phase == TextLinePhase.ExitReplica)
            {
                EvaluateExit(in frame, load, tokens, geometries, lineCount, linePivot, data, output);
            }
            else
            {
                EvaluateEnter(in frame, load, tokens, geometries, lineCount, linePivot, data, output);
            }
        }
    }

    private static void EvaluateEnter(
        in TextFrame frame,
        TextLineLoad load,
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        int lineCount,
        Point2 linePivot,
        PageTurnFlipData data,
        TextOutput output)
    {
        bool perToken = string.Equals(data.HingeMode, "perTokenTop", StringComparison.Ordinal);
        bool leftHinge = string.Equals(data.HingeMode, "leftEdge", StringComparison.Ordinal);

        long revealUs = load.RevealTimeUs;
        long staggerUs = perToken ? data.StaggerUs : 0L;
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

            int rank = perToken ? ComputeVisualRank(tokens, geometries, i, load.Line.BindingId) : 0;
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
            double remain = 1.0 - ease;
            double angle = data.MaxAngleRad * remain;

            double opacity = Math.Clamp(Ease.OutCubic(Math.Clamp(t / 0.70, 0.0, 1.0)), 0.0, 1.0);
            output.MultiplyOpacity(token.WithRuby, opacity);

            int gIdx = FindGeometry(geometries, token.WithRuby);
            if (gIdx >= 0 && geometries[gIdx].BaseGeometry.CanTransformIndependently)
            {
                Rect2 b = geometries[gIdx].BaseGeometry.AdvanceBounds;
                Point2 pivot = perToken ? new Point2(b.Center.X, b.Top) : linePivot;
                Transform3D rot = leftHinge ? Transform3D.RotateY(angle) : Transform3D.RotateX(-angle);
                output.AppendTransform3D(token.WithRuby, Transform3D.Around(pivot, rot));
            }
        }
    }

    private static void EvaluateExit(
        in TextFrame frame,
        TextLineLoad load,
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        int lineCount,
        Point2 linePivot,
        PageTurnFlipData data,
        TextOutput output)
    {
        bool perToken = string.Equals(data.HingeMode, "perTokenTop", StringComparison.Ordinal);
        bool leftHinge = string.Equals(data.HingeMode, "leftEdge", StringComparison.Ordinal);

        long maxWindowUs = load.ExitDurationUs > 0L ? load.ExitDurationUs : data.ExitDurationUs;
        long totalWindowUs = Math.Min(data.ExitDurationUs, maxWindowUs);
        if (totalWindowUs <= 0L)
        {
            for (int i = 0; i < tokens.Length; i++)
                if (tokens[i].BindingId == load.Line.BindingId)
                    output.MultiplyOpacity(tokens[i].WithRuby, 0.0);
            return;
        }

        long staggerUs = perToken ? Math.Min(data.StaggerUs, totalWindowUs / Math.Max(1, lineCount + 1)) : 0L;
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

            int rank = perToken ? ComputeVisualRank(tokens, geometries, i, load.Line.BindingId) : 0;
            long delayUs = rank * staggerUs;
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
            int gIdx = FindGeometry(geometries, token.WithRuby);
            if (gIdx >= 0 && geometries[gIdx].BaseGeometry.CanTransformIndependently)
            {
                Rect2 b = geometries[gIdx].BaseGeometry.AdvanceBounds;
                Point2 pivot = perToken ? new Point2(b.Center.X, b.Top) : linePivot;
                double angle = data.MaxAngleRad * motion;
                Transform3D rot = leftHinge ? Transform3D.RotateY(-angle) : Transform3D.RotateX(angle);
                output.AppendTransform3D(token.WithRuby, Transform3D.Around(pivot, rot));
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
