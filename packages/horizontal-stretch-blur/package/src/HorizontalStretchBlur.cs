using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record HorizontalStretchBlurData(
    double StretchScaleX,
    double SquashScaleY,
    double GlidePx,
    double MaxBlurPx,
    long StaggerUs,
    long EnterDurationUs,
    long ExitDurationUs,
    double ExitDirectionSign,
    ImmutableArray<GraphBindingValue> BlurTable) : PreparedEffect;

public sealed class HorizontalStretchBlur : IPureKaraokeEffect<HorizontalStretchBlurData>
{
    private const int BlurSteps = 48;

    public HorizontalStretchBlurData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        double stretchScaleX = Math.Clamp(p.GetNumber("stretchScaleX"), 1.0, 5.5);
        double squashScaleY = Math.Clamp(p.GetNumber("squashScaleY"), 0.15, 1.0);
        double glidePx = Math.Clamp(p.GetNumber("glidePx"), 0.0, 160.0);
        double maxBlurPx = Math.Clamp(p.GetNumber("maxBlurPx"), 0.0, 48.0);
        long staggerUs = (long)Math.Round(Math.Clamp(p.GetNumber("staggerMs"), 0.0, 100.0) * 1000.0);
        long enterDurationUs = (long)Math.Round(Math.Clamp(p.GetNumber("enterDurationMs"), 100.0, 1200.0) * 1000.0);
        long exitDurationUs = (long)Math.Round(Math.Clamp(p.GetNumber("exitDurationMs"), 100.0, 1200.0) * 1000.0);
        double exitDirectionSign = string.Equals(p.GetEnum("exitDirection"), "rightward", StringComparison.Ordinal) ? 1.0 : -1.0;

        ImmutableArray<GraphBindingValue> blurTable = ImmutableArray<GraphBindingValue>.Empty;
        if (maxBlurPx > 0.0)
        {
            GraphHandle graph = source.Resources.GetGraph("horizontal-blur");
            Rect2 canvasBounds = new(0.0, 0.0, source.CanvasSize.X, source.CanvasSize.Y);
            var fitTransform = new GraphTransformValues(
                [new("fit", new GraphTransformValue(Affine2.Identity, canvasBounds))]);

            var builder = ImmutableArray.CreateBuilder<GraphBindingValue>(BlurSteps + 1);
            for (int i = 0; i <= BlurSteps; i++)
            {
                double radius = maxBlurPx * (i / (double)BlurSteps);
                var gp = new ParameterValues([new("blurRadiusPx", new ParameterValue.Number(radius))]);
                builder.Add(new GraphBindingValue(graph, gp, GraphUniformValues.Empty, fitTransform));
            }
            blurTable = builder.MoveToImmutable();
        }

        return new HorizontalStretchBlurData(
            stretchScaleX,
            squashScaleY,
            glidePx,
            maxBlurPx,
            staggerUs,
            enterDurationUs,
            exitDurationUs,
            exitDirectionSign,
            blurTable);
    }

    public void Evaluate(in TextFrame frame, HorizontalStretchBlurData data, TextOutput output)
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
            for (int i = 0; i < tokens.Length; i++)
                if (tokens[i].BindingId == load.Line.BindingId)
                    lineCount++;

            if (lineCount == 0)
                continue;

            if (load.Phase == TextLinePhase.ExitReplica)
                EvaluateExit(in frame, load, tokens, geometries, lineCount, data, output);
            else
                EvaluateEnter(in frame, load, tokens, geometries, lineCount, data, output);
        }
    }

    private static void EvaluateEnter(
        in TextFrame frame,
        TextLineLoad load,
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        int lineCount,
        HorizontalStretchBlurData data,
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
            int rank = ComputeVisualRank(tokens, geometries, i, load.Line.BindingId);
            long startUs = revealUs + rank * staggerUs;

            if (frame.TimeUs <= startUs)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            long elapsed = frame.TimeUs - startUs;
            if (elapsed >= charUs)
                continue;

            double t = Math.Clamp(elapsed / (double)charUs, 0.0, 1.0);
            double ease = Ease.OutCubic(t);
            double remain = 1.0 - ease;

            output.MultiplyOpacity(token.WithRuby, Math.Clamp(ease, 0.0, 1.0));
            if (gIdx >= 0 && geometries[gIdx].BaseGeometry.CanTransformIndependently)
            {
                Point2 pivot = geometries[gIdx].BaseGeometry.AdvanceBounds.Center;
                double sx = Math.Max(0.05, 1.0 + (data.StretchScaleX - 1.0) * remain);
                double sy = Math.Max(0.05, 1.0 + (data.SquashScaleY - 1.0) * remain);
                double dx = -data.ExitDirectionSign * data.GlidePx * remain;
                output.AppendTransform(token.WithRuby, ComposeScaleOffset(pivot, sx, sy, dx));
            }

            if (!data.BlurTable.IsEmpty && remain > 0.02)
            {
                int bucket = Math.Clamp((int)Math.Round(remain * BlurSteps), 0, BlurSteps);
                if (bucket > 0)
                    output.BindGraph(token.WithRuby, data.BlurTable[bucket]);
            }
        }
    }

    private static void EvaluateExit(
        in TextFrame frame,
        TextLineLoad load,
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        int lineCount,
        HorizontalStretchBlurData data,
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
        long lineElapsed = Math.Max(0L, frame.TimeUs - hideUs);

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (token.BindingId != load.Line.BindingId)
                continue;

            int gIdx = FindGeometry(geometries, token.WithRuby);
            int rank = ComputeVisualRank(tokens, geometries, i, load.Line.BindingId);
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
            double opacity = Math.Clamp(1.0 - Ease.OutCubic(t), 0.0, 1.0);
            if (opacity <= 0.002)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            output.MultiplyOpacity(token.WithRuby, opacity);
            if (gIdx >= 0 && geometries[gIdx].BaseGeometry.CanTransformIndependently)
            {
                Point2 pivot = geometries[gIdx].BaseGeometry.AdvanceBounds.Center;
                double sx = Math.Max(0.05, 1.0 + (data.StretchScaleX - 1.0) * motion);
                double sy = Math.Max(0.05, 1.0 + (data.SquashScaleY - 1.0) * motion);
                double dx = data.ExitDirectionSign * data.GlidePx * motion;
                output.AppendTransform(token.WithRuby, ComposeScaleOffset(pivot, sx, sy, dx));
            }

            if (!data.BlurTable.IsEmpty && motion > 0.02)
            {
                int bucket = Math.Clamp((int)Math.Round(motion * BlurSteps), 0, BlurSteps);
                if (bucket > 0)
                    output.BindGraph(token.WithRuby, data.BlurTable[bucket]);
            }
        }
    }

    private static Affine2 ComposeScaleOffset(Point2 pivot, double sx, double sy, double dx)
    {
        double tx = pivot.X + dx - sx * pivot.X;
        double ty = pivot.Y - sy * pivot.Y;
        return new Affine2(sx, 0.0, 0.0, sy, tx, ty);
    }

    private static int FindGeometry(ImmutableArray<TokenGeometrySample> geometries, TokenFamilyTarget target)
    {
        for (int g = 0; g < geometries.Length; g++)
        {
            if (geometries[g].WithRuby == target)
                return g;
        }
        return -1;
    }

    private static int ComputeVisualRank(
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        int index,
        BindingId bindingId)
    {
        int foundGeomIdx = FindGeometry(geometries, tokens[index].WithRuby);
        double myX = foundGeomIdx >= 0 ? geometries[foundGeomIdx].BaseGeometry.AdvanceBounds.Center.X : index * 50.0;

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
