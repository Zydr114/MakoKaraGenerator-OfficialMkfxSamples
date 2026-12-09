using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record HorizontalStretchBlurData(
    double StretchScaleX,
    double SquashScaleY,
    double GlidePx,
    double MaxBlurPx,
    double EnterCharDurationUs,
    double EnterStaggerUs,
    double ExitCharDurationUs,
    double ExitStaggerUs,
    bool ReverseEnterOrder,
    bool ReverseExitOrder,
    double ExitDirectionSign,
    CurveValue MotionCurve,
    CurveValue FadeCurve,
    ImmutableArray<GraphBindingValue> BlurTable) : PreparedEffect;

public sealed class HorizontalStretchBlur : IPureKaraokeEffect<HorizontalStretchBlurData>
{
    private const int BlurSteps = 48;

    public HorizontalStretchBlurData Declare(DeclareContext source)
    {
        double stretchScaleX = Math.Clamp(source.Parameters.GetNumber("stretchScaleX"), 1.0, 6.0);
        double squashScaleY = Math.Clamp(source.Parameters.GetNumber("squashScaleY"), 0.1, 1.0);
        double glidePx = Math.Clamp(source.Parameters.GetNumber("glidePx"), 0.0, 120.0);
        double maxBlurPx = Math.Clamp(source.Parameters.GetNumber("maxBlurPx"), 0.0, 48.0);
        double enterCharUs = Math.Max(1.0, source.Parameters.GetDuration("enterCharDuration"));
        double enterStaggerUs = Math.Max(0.0, source.Parameters.GetDuration("enterStagger"));
        double exitCharUs = Math.Max(1.0, source.Parameters.GetDuration("exitCharDuration"));
        double exitStaggerUs = Math.Max(0.0, source.Parameters.GetDuration("exitStagger"));

        bool reverseEnterOrder = string.Equals(
            source.Parameters.GetEnum("enterOrder"),
            "reverse",
            StringComparison.Ordinal);

        bool reverseExitOrder = string.Equals(
            source.Parameters.GetEnum("exitOrder"),
            "reverse",
            StringComparison.Ordinal);

        double exitDirectionSign = string.Equals(
            source.Parameters.GetEnum("exitDirection"),
            "rightward",
            StringComparison.Ordinal)
            ? 1.0
            : -1.0;

        CurveValue motionCurve = source.Parameters.GetCurve("motionCurve");
        CurveValue fadeCurve = source.Parameters.GetCurve("fadeCurve");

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
                var p = new ParameterValues([new("blurRadiusPx", new ParameterValue.Number(radius))]);
                builder.Add(new GraphBindingValue(graph, p, GraphUniformValues.Empty, fitTransform));
            }
            blurTable = builder.MoveToImmutable();
        }

        return new HorizontalStretchBlurData(
            stretchScaleX,
            squashScaleY,
            glidePx,
            maxBlurPx,
            enterCharUs,
            enterStaggerUs,
            exitCharUs,
            exitStaggerUs,
            reverseEnterOrder,
            reverseExitOrder,
            exitDirectionSign,
            motionCurve,
            fadeCurve,
            blurTable);
    }

    public void Evaluate(in TextFrame frame, HorizontalStretchBlurData data, TextOutput output)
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

            double myX = geometry.BaseGeometry.AdvanceBounds.Center.X;
            int rank = 0;
            int count = 0;
            for (int j = 0; j < tokens.Length; j++)
            {
                var other = tokens[j];
                if (other.BindingId != token.BindingId)
                    continue;

                double otherX = 0.0;
                bool otherIndependent = false;
                for (int g2 = 0; g2 < geometries.Length; g2++)
                {
                    if (geometries[g2].WithRuby == other.WithRuby)
                    {
                        if (geometries[g2].BaseGeometry.CanTransformIndependently)
                        {
                            otherX = geometries[g2].BaseGeometry.AdvanceBounds.Center.X;
                            otherIndependent = true;
                        }
                        break;
                    }
                }

                if (!otherIndependent)
                    continue;

                count++;
                if (otherX < myX - 1e-3 || (Math.Abs(otherX - myX) <= 1e-3 && j < i))
                    rank++;
            }

            if (count <= 0)
                continue;

            Point2 pivot = geometry.BaseGeometry.AdvanceBounds.Center;
            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);

            if (load is { Phase: TextLinePhase.ExitReplica })
            {
                EvaluateExit(data, output, token, load, pivot, rank, count);
            }
            else
            {
                EvaluateEnter(frame, data, output, token, load, pres, pivot, rank, count);
            }
        }
    }

    private static void EvaluateEnter(
        in TextFrame frame,
        HorizontalStretchBlurData data,
        TextOutput output,
        FrameToken token,
        TextLineLoad? load,
        SourcePresentationLoad? pres,
        Point2 pivot,
        int rank,
        int count)
    {
        long revealUs = pres?.RevealTimeUs ?? 0L;
        long? hideUs = pres?.HideTimeUs ?? load?.HideTimeUs;
        long elapsedUs = frame.TimeUs - revealUs;

        if (elapsedUs <= 0L)
        {
            output.MultiplyOpacity(token.WithRuby, 0.0);
            return;
        }

        double charUs = data.EnterCharDurationUs;
        double staggerUs = data.EnterStaggerUs;
        double totalUs = Math.Max(1.0, (count - 1) * staggerUs + charUs);

        if (hideUs is { } hUs && hUs > revealUs)
        {
            double budgetUs = Math.Max(1.0, (hUs - revealUs) * 0.85);
            if (totalUs > budgetUs)
            {
                double scale = budgetUs / totalUs;
                charUs *= scale;
                staggerUs *= scale;
            }
        }

        int orderRank = data.ReverseEnterOrder ? (count - 1) - rank : rank;
        double charStartUs = orderRank * staggerUs;
        double u = Math.Clamp((elapsedUs - charStartUs) / charUs, 0.0, 1.0);

        if (u <= 0.0)
        {
            output.MultiplyOpacity(token.WithRuby, 0.0);
            return;
        }

        if (u >= 1.0)
            return;

        double fadeEase = Math.Clamp(data.FadeCurve.Evaluate(u), 0.0, 1.0);
        if (fadeEase <= 0.0)
        {
            output.MultiplyOpacity(token.WithRuby, 0.0);
            return;
        }
        if (fadeEase < 1.0)
            output.MultiplyOpacity(token.WithRuby, fadeEase);

        double motionEase = data.MotionCurve.Evaluate(u);
        double factor = Math.Clamp(1.0 - motionEase, 0.0, 1.4);

        double sx = Math.Max(0.1, 1.0 + (data.StretchScaleX - 1.0) * factor);
        double sy = Math.Max(0.1, 1.0 - (1.0 - data.SquashScaleY) * factor);
        double dx = data.GlidePx * (1.0 - motionEase);

        if (Math.Abs(sx - 1.0) > 1e-4 || Math.Abs(sy - 1.0) > 1e-4 || Math.Abs(dx) > 1e-4)
        {
            output.AppendTransform(
                token.WithRuby,
                new Affine2(
                    sx,
                    0.0,
                    0.0,
                    sy,
                    pivot.X * (1.0 - sx) + dx,
                    pivot.Y * (1.0 - sy)));
        }

        if (!data.BlurTable.IsEmpty)
        {
            double blurWeight = Math.Clamp(1.0 - motionEase, 0.0, 1.0);
            int bucket = Math.Clamp((int)Math.Round(blurWeight * BlurSteps), 0, BlurSteps);
            if (bucket > 0)
                output.BindGraph(token.WithRuby, data.BlurTable[bucket]);
        }
    }

    private static void EvaluateExit(
        HorizontalStretchBlurData data,
        TextOutput output,
        FrameToken token,
        TextLineLoad load,
        Point2 pivot,
        int rank,
        int count)
    {
        double exitProgress = Math.Clamp(load.ExitProgress, 0.0, 1.0);
        double exitDurationUs = Math.Max(1.0, (double)load.ExitDurationUs);
        double elapsedUs = exitProgress * exitDurationUs;

        double charUs = data.ExitCharDurationUs;
        double staggerUs = data.ExitStaggerUs;
        double totalUs = Math.Max(1.0, (count - 1) * staggerUs + charUs);

        if (totalUs > exitDurationUs)
        {
            double scale = exitDurationUs / totalUs;
            charUs *= scale;
            staggerUs *= scale;
        }

        int orderRank = data.ReverseExitOrder ? (count - 1) - rank : rank;
        double charStartUs = orderRank * staggerUs;
        double u = Math.Clamp((elapsedUs - charStartUs) / charUs, 0.0, 1.0);

        if (u <= 0.0)
            return;

        if (exitProgress >= 1.0 || u >= 1.0)
        {
            output.MultiplyOpacity(token.WithRuby, 0.0);
            return;
        }

        double fadeOutEase = 1.0 - Math.Clamp(data.FadeCurve.Evaluate(1.0 - u), 0.0, 1.0);
        double opacity = Math.Clamp(1.0 - fadeOutEase, 0.0, 1.0);

        if (opacity <= 0.0)
        {
            output.MultiplyOpacity(token.WithRuby, 0.0);
            return;
        }
        if (opacity < 1.0)
            output.MultiplyOpacity(token.WithRuby, opacity);

        double motionOutEase = 1.0 - data.MotionCurve.Evaluate(1.0 - u);
        double factor = Math.Clamp(motionOutEase, 0.0, 1.4);

        double sx = Math.Max(0.1, 1.0 + (data.StretchScaleX - 1.0) * factor);
        double sy = Math.Max(0.1, 1.0 - (1.0 - data.SquashScaleY) * factor);
        double dx = data.ExitDirectionSign * data.GlidePx * motionOutEase;

        if (Math.Abs(sx - 1.0) > 1e-4 || Math.Abs(sy - 1.0) > 1e-4 || Math.Abs(dx) > 1e-4)
        {
            output.AppendTransform(
                token.WithRuby,
                new Affine2(
                    sx,
                    0.0,
                    0.0,
                    sy,
                    pivot.X * (1.0 - sx) + dx,
                    pivot.Y * (1.0 - sy)));
        }

        if (!data.BlurTable.IsEmpty)
        {
            double blurWeight = Math.Clamp(motionOutEase, 0.0, 1.0);
            int bucket = Math.Clamp((int)Math.Round(blurWeight * BlurSteps), 0, BlurSteps);
            if (bucket > 0)
                output.BindGraph(token.WithRuby, data.BlurTable[bucket]);
        }
    }
}
