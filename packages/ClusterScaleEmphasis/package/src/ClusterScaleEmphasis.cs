using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct ClusterRubySegmentSpan(int Utf16Start, int Utf16End, TimeRange? TimeRange);

public sealed record ClusterScaleEmphasisData(
    double BasePeakScale,
    double RubyPeakScale,
    long GrowUs,
    long ShrinkUs,
    CurveValue GrowCurve,
    CurveValue ShrinkCurve,
    string BaseAnchor,
    string RubyAnchor,
    ImmutableDictionary<RubyId, ImmutableArray<ClusterRubySegmentSpan>> RubySegments) : PreparedEffect;

/// <summary>
/// 逐字缩放强调（字簇级）：以真实字簇（TextClusterTarget）为最小单位独立缩放主字与注音。
/// 多字词元按字簇排版宽度自动切分演唱时间，注音优先遵循分段定时并按字簇细粒度切片，彻底与主字缩放解耦。
/// </summary>
public sealed class ClusterScaleEmphasis : IPureKaraokeEffect<ClusterScaleEmphasisData>
{
    public ClusterScaleEmphasisData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        var rubyMap = ImmutableDictionary.CreateBuilder<RubyId, ImmutableArray<ClusterRubySegmentSpan>>();

        foreach (var ruby in source.Content.Ruby)
        {
            var spans = ImmutableArray.CreateBuilder<ClusterRubySegmentSpan>(ruby.Segments.Length);
            int offset = 0;
            for (int i = 0; i < ruby.Segments.Length; i++)
            {
                var segment = ruby.Segments[i];
                int len = segment.Text.Length;
                TimeRange? usable = segment.TimingStatus is SourceTimingStatus.Imported
                    or SourceTimingStatus.Estimated
                    or SourceTimingStatus.Edited
                    or SourceTimingStatus.Confirmed
                    && segment.TimeRange is { IsValid: true } range
                        ? range
                        : null;
                spans.Add(new ClusterRubySegmentSpan(offset, offset + len, usable));
                offset += len;
            }
            rubyMap[ruby.Id] = spans.ToImmutable();
        }

        return new ClusterScaleEmphasisData(
            p.GetNumber("basePeakScale"),
            p.GetNumber("rubyPeakScale"),
            p.GetDuration("growUs"),
            p.GetDuration("shrinkUs"),
            p.GetCurve("growCurve"),
            p.GetCurve("shrinkCurve"),
            p.GetEnum("baseAnchor"),
            p.GetEnum("rubyAnchor"),
            rubyMap.ToImmutable());
    }

    public void Evaluate(in TextFrame frame, ClusterScaleEmphasisData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;
        bool scaleBase = Math.Abs(data.BasePeakScale - 1.0) > 1e-6;
        bool scaleRuby = Math.Abs(data.RubyPeakScale - 1.0) > 1e-6;

        if (!scaleBase && !scaleRuby)
            return;

        for (int t = 0; t < tokens.Length; t++)
        {
            var token = tokens[t];
            var perf = token.Performance;
            TimeRange? tokenRange = perf.ProgressSource is ProgressSource.Token or ProgressSource.RubySegment
                && perf.TimeRange is { IsValid: true } tr
                    ? tr
                    : null;

            TokenGeometrySample? geometry = FindGeometry(geometries, token.WithRuby);
            if (geometry is null)
                continue;

            var clusters = geometry.Clusters;

            // 1. 主字：逐字簇（TextClusterTarget）独立缩放，多字词元按字簇宽度占比切分演唱区间
            if (scaleBase && tokenRange is { } baseRange)
            {
                int baseCount = 0;
                double totalBaseWidth = 0.0;
                for (int c = 0; c < clusters.Length; c++)
                {
                    var cluster = clusters[c];
                    if (cluster.Target.RubyId is null)
                    {
                        baseCount++;
                        totalBaseWidth += Math.Max(0.0, cluster.Geometry.AdvanceBounds.Width);
                    }
                }

                if (baseCount > 0)
                {
                    int baseOrd = 0;
                    double baseWidthBefore = 0.0;
                    for (int c = 0; c < clusters.Length; c++)
                    {
                        var cluster = clusters[c];
                        if (cluster.Target.RubyId is not null)
                            continue;

                        double clusterWidth = Math.Max(0.0, cluster.Geometry.AdvanceBounds.Width);
                        TimeRange clusterRange = SliceRange(
                            baseRange,
                            baseOrd,
                            baseCount,
                            baseWidthBefore,
                            clusterWidth,
                            totalBaseWidth);

                        baseOrd++;
                        baseWidthBefore += clusterWidth;

                        if (!cluster.Geometry.CanTransformIndependently || cluster.Geometry.InkBounds is null)
                            continue;

                        double scale = ComputeScale(
                            frame.TimeUs,
                            clusterRange,
                            data.BasePeakScale,
                            data.GrowUs,
                            data.ShrinkUs,
                            data.GrowCurve,
                            data.ShrinkCurve);

                        if (Math.Abs(scale - 1.0) > 0.0005)
                        {
                            output.AppendTransform(
                                cluster.Target,
                                Affine2.ScaleAt(scale, ResolvePivot(cluster.Geometry, data.BaseAnchor)));
                        }
                    }
                }
            }

            // 2. 注音（Ruby）：完全独立于主字，逐注音字簇独立缩放
            if (!scaleRuby)
                continue;

            var rubies = geometry.Ruby;
            for (int r = 0; r < rubies.Length; r++)
            {
                RubyId rubyId = rubies[r].RubyId;
                ImmutableArray<ClusterRubySegmentSpan> segments = data.RubySegments.ContainsKey(rubyId)
                    ? data.RubySegments[rubyId]
                    : ImmutableArray<ClusterRubySegmentSpan>.Empty;

                int rubyClusterCount = 0;
                double totalRubyWidth = 0.0;
                for (int c = 0; c < clusters.Length; c++)
                {
                    var cluster = clusters[c];
                    if (cluster.Target.RubyId == rubyId)
                    {
                        rubyClusterCount++;
                        totalRubyWidth += Math.Max(0.0, cluster.Geometry.AdvanceBounds.Width);
                    }
                }

                if (rubyClusterCount == 0)
                    continue;

                int rubyOrd = 0;
                double rubyWidthBefore = 0.0;
                for (int c = 0; c < clusters.Length; c++)
                {
                    var cluster = clusters[c];
                    if (cluster.Target.RubyId != rubyId)
                        continue;

                    double clusterWidth = Math.Max(0.0, cluster.Geometry.AdvanceBounds.Width);
                    int segIdx = FindSegmentIndex(segments, cluster.Utf16Start);

                    TimeRange? clusterRange = null;
                    if (segIdx >= 0 && segments[segIdx].TimeRange is { } segRange)
                    {
                        int segCount = 0;
                        int segOrd = 0;
                        double segWidthBefore = 0.0;
                        double segTotalWidth = 0.0;

                        for (int k = 0; k < clusters.Length; k++)
                        {
                            var peer = clusters[k];
                            if (peer.Target.RubyId != rubyId)
                                continue;
                            if (FindSegmentIndex(segments, peer.Utf16Start) != segIdx)
                                continue;

                            double w = Math.Max(0.0, peer.Geometry.AdvanceBounds.Width);
                            if (k == c)
                            {
                                segOrd = segCount;
                                segWidthBefore = segTotalWidth;
                            }
                            segCount++;
                            segTotalWidth += w;
                        }

                        clusterRange = segCount <= 1
                            ? segRange
                            : SliceRange(segRange, segOrd, segCount, segWidthBefore, clusterWidth, segTotalWidth);
                    }
                    else if (tokenRange is { } fallbackRange)
                    {
                        clusterRange = SliceRange(
                            fallbackRange,
                            rubyOrd,
                            rubyClusterCount,
                            rubyWidthBefore,
                            clusterWidth,
                            totalRubyWidth);
                    }

                    rubyOrd++;
                    rubyWidthBefore += clusterWidth;

                    if (clusterRange is not { } activeRange
                        || !cluster.Geometry.CanTransformIndependently
                        || cluster.Geometry.InkBounds is null)
                    {
                        continue;
                    }

                    double scale = ComputeScale(
                        frame.TimeUs,
                        activeRange,
                        data.RubyPeakScale,
                        data.GrowUs,
                        data.ShrinkUs,
                        data.GrowCurve,
                        data.ShrinkCurve);

                    if (Math.Abs(scale - 1.0) > 0.0005)
                    {
                        output.AppendTransform(
                            cluster.Target,
                            Affine2.ScaleAt(scale, ResolvePivot(cluster.Geometry, data.RubyAnchor)));
                    }
                }
            }
        }
    }

    private static double ComputeScale(
        long timeUs,
        TimeRange range,
        double peakScale,
        long growUs,
        long shrinkUs,
        CurveValue growCurve,
        CurveValue shrinkCurve)
    {
        if (timeUs < range.StartUs)
            return 1.0;

        double delta = peakScale - 1.0;
        if (Math.Abs(delta) <= 1e-6)
            return 1.0;

        if (timeUs < range.EndUs)
        {
            if (growUs <= 0L)
                return Math.Max(0.05, peakScale);

            double growU = Math.Clamp((timeUs - range.StartUs) / (double)growUs, 0.0, 1.0);
            double scale = 1.0 + delta * growCurve.Evaluate(growU);
            return Math.Max(0.05, scale);
        }

        if (shrinkUs <= 0L)
            return 1.0;

        long afterEndUs = timeUs - range.EndUs;
        if (afterEndUs >= shrinkUs)
            return 1.0;

        double scaleAtEnd;
        if (growUs <= 0L)
        {
            scaleAtEnd = peakScale;
        }
        else
        {
            double endGrowU = Math.Clamp(range.DurationUs / (double)growUs, 0.0, 1.0);
            scaleAtEnd = 1.0 + delta * growCurve.Evaluate(endGrowU);
        }

        double shrinkU = Math.Clamp(afterEndUs / (double)shrinkUs, 0.0, 1.0);
        double currentScale = scaleAtEnd + (1.0 - scaleAtEnd) * shrinkCurve.Evaluate(shrinkU);
        return Math.Max(0.05, currentScale);
    }

    private static int FindSegmentIndex(ImmutableArray<ClusterRubySegmentSpan> segments, int utf16Start)
    {
        if (segments.IsDefaultOrEmpty)
            return -1;

        for (int i = 0; i < segments.Length; i++)
        {
            var seg = segments[i];
            if (utf16Start >= seg.Utf16Start && utf16Start < seg.Utf16End)
                return i;
        }

        return segments.Length - 1;
    }

    private static TimeRange SliceRange(
        TimeRange parent,
        int index,
        int count,
        double widthBefore,
        double clusterWidth,
        double totalWidth)
    {
        if (count <= 1)
            return parent;

        double f0;
        double f1;
        if (totalWidth > 0.001 && clusterWidth > 0.0)
        {
            f0 = Math.Clamp(widthBefore / totalWidth, 0.0, 1.0);
            f1 = Math.Clamp((widthBefore + clusterWidth) / totalWidth, f0, 1.0);
        }
        else
        {
            f0 = index / (double)count;
            f1 = (index + 1) / (double)count;
        }

        long duration = parent.DurationUs;
        long start = parent.StartUs + (long)Math.Round(duration * f0);
        long end = parent.StartUs + (long)Math.Round(duration * f1);
        if (end <= start)
        {
            end = Math.Min(parent.EndUs, start + 1L);
            if (end <= start)
                start = Math.Max(parent.StartUs, end - 1L);
        }

        return new TimeRange(start, end);
    }

    private static TokenGeometrySample? FindGeometry(
        ImmutableArray<TokenGeometrySample> geometries,
        TokenFamilyTarget target)
    {
        for (int i = 0; i < geometries.Length; i++)
        {
            if (geometries[i].WithRuby == target)
                return geometries[i];
        }
        return null;
    }

    private static Point2 ResolvePivot(GeometrySample geometry, string anchorMode)
    {
        var bounds = geometry.AdvanceBounds;
        return anchorMode switch
        {
            "baseline" => new Point2(bounds.Center.X, geometry.Baseline.Y),
            "bottom" => new Point2(bounds.Center.X, bounds.Bottom),
            _ => bounds.Center,
        };
    }
}
