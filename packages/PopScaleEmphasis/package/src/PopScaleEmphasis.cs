using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct PopRubySegmentSpan(int Utf16Start, int Utf16End, TimeRange? TimeRange);

public readonly record struct PopRubyWorldGroupBounds(
    bool Valid,
    int Count,
    double InkMinX,
    double AdvMinX,
    double AdvMaxX,
    double AdvMinY,
    double AdvMaxY,
    double AvgBaselineY);

public sealed record PopScaleEmphasisData(
    string Envelope,
    string Granularity,
    double BasePeakScale,
    double RubyPeakScale,
    double GrowFraction,
    long GrowMaxUs,
    int CurveLevel,
    long ShrinkUs,
    string BaseAnchor,
    string RubyAnchor,
    bool SliceRubyClusters,
    ImmutableDictionary<RubyId, ImmutableArray<PopRubySegmentSpan>> RubySegments) : PreparedEffect;

/// <summary>
/// 起唱瞬弹缩放（Utopia 左锚点）：默认采用经典 Utopia（类 Nicokara）瞬弹三角包络——
/// 开唱阶段用 min(字长 × growFraction, growMaxUs)（默认 25%、上限 100ms）线性弹至峰值，
/// 随后在字窗剩余时间内线性缩回 1.0×；可选 zoomPulse（唱期缓出放大 → 唱完缓入缩回）。
/// 默认以字迹左缘 + 基线为支点，支持字簇/词元粒度切换与主字/注音（Ruby）分段独立定时。
/// </summary>
public sealed class PopScaleEmphasis : IPureKaraokeEffect<PopScaleEmphasisData>
{
    public PopScaleEmphasisData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        var rubyMap = ImmutableDictionary.CreateBuilder<RubyId, ImmutableArray<PopRubySegmentSpan>>();

        foreach (var ruby in source.Content.Ruby)
        {
            var spans = ImmutableArray.CreateBuilder<PopRubySegmentSpan>(ruby.Segments.Length);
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
                spans.Add(new PopRubySegmentSpan(offset, offset + len, usable));
                offset += len;
            }
            rubyMap[ruby.Id] = spans.ToImmutable();
        }

        string envelope = p.GetEnum("envelope");
        string granularity = p.GetEnum("granularity");
        double basePeak = Math.Max(0.05, p.GetNumber("basePeakScale"));
        double rubyPeak = Math.Max(0.05, p.GetNumber("rubyPeakScale"));
        double growFraction = Math.Clamp(p.GetNumber("growFraction"), 0.0, 1.0);
        long growMaxUs = Math.Max(0L, p.GetDuration("growMaxUs"));
        int curveLevel = Math.Clamp((int)Math.Round(p.GetNumber("curveLevel")), 0, 5);
        long shrinkUs = Math.Max(0L, p.GetDuration("shrinkUs"));
        string baseAnchor = p.GetEnum("baseAnchor");
        string rubyAnchor = p.GetEnum("rubyAnchor");
        bool sliceRubyClusters = p.GetBoolean("sliceRubyClusters");

        return new PopScaleEmphasisData(
            envelope,
            granularity,
            basePeak,
            rubyPeak,
            growFraction,
            growMaxUs,
            curveLevel,
            shrinkUs,
            baseAnchor,
            rubyAnchor,
            sliceRubyClusters,
            rubyMap.ToImmutable());
    }

    public void Evaluate(in TextFrame frame, PopScaleEmphasisData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;
        bool scaleBase = Math.Abs(data.BasePeakScale - 1.0) > 1e-6;
        bool scaleRuby = Math.Abs(data.RubyPeakScale - 1.0) > 1e-6;

        if (!scaleBase && !scaleRuby)
            return;

        bool isTokenScope = string.Equals(data.Granularity, "token", StringComparison.Ordinal);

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

            // 1. 主字：按所选粒度（字簇级或词元级）执行 Utopia / zoomPulse 缩放
            if (scaleBase && tokenRange is { } baseRange)
            {
                if (isTokenScope)
                {
                    if (geometry.BaseGeometry.CanTransformIndependently
                        && geometry.BaseGeometry.InkBounds is not null)
                    {
                        double baseScale = ComputeScale(frame.TimeUs, baseRange, data.BasePeakScale, data);
                        if (Math.Abs(baseScale - 1.0) > 0.0005)
                        {
                            output.AppendTransform(
                                token.BaseOnly,
                                Affine2.ScaleAt(baseScale, ResolvePivot(geometry.BaseGeometry, data.BaseAnchor)));
                        }
                    }
                }
                else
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

                            double scale = ComputeScale(frame.TimeUs, clusterRange, data.BasePeakScale, data);
                            if (Math.Abs(scale - 1.0) > 0.0005)
                            {
                                output.AppendTransform(
                                    cluster.Target,
                                    Affine2.ScaleAt(scale, ResolvePivot(cluster.Geometry, data.BaseAnchor)));
                            }
                        }
                    }
                }
            }

            // 2. 注音（Ruby）：完全独立于主字，优先按分段定时，支持逐字簇切片或整块缩放
            if (!scaleRuby)
                continue;

            var rubies = geometry.Ruby;
            for (int r = 0; r < rubies.Length; r++)
            {
                RubyId rubyId = rubies[r].RubyId;
                ImmutableArray<PopRubySegmentSpan> segments = data.RubySegments.ContainsKey(rubyId)
                    ? data.RubySegments[rubyId]
                    : ImmutableArray<PopRubySegmentSpan>.Empty;

                int fallbackCount = 0;
                double totalFallbackWidth = 0.0;
                for (int c = 0; c < clusters.Length; c++)
                {
                    var cluster = clusters[c];
                    if (cluster.Target.RubyId != rubyId)
                        continue;

                    int sIdx = FindSegmentIndex(segments, cluster.Utf16Start);
                    if (sIdx < 0 || segments[sIdx].TimeRange is null)
                    {
                        fallbackCount++;
                        totalFallbackWidth += Math.Max(0.0, cluster.Geometry.AdvanceBounds.Width);
                    }
                }

                PopRubyWorldGroupBounds fallbackBounds = !data.SliceRubyClusters && fallbackCount > 1
                    ? ComputeWorldGroupBounds(clusters, rubyId, segments, -1)
                    : default;

                int fallbackOrd = 0;
                double fallbackWidthBefore = 0.0;

                for (int c = 0; c < clusters.Length; c++)
                {
                    var cluster = clusters[c];
                    if (cluster.Target.RubyId != rubyId)
                        continue;

                    double clusterWidth = Math.Max(0.0, cluster.Geometry.AdvanceBounds.Width);
                    int segIdx = FindSegmentIndex(segments, cluster.Utf16Start);
                    bool hasTimedSegment = segIdx >= 0 && segments[segIdx].TimeRange is not null;

                    TimeRange? activeRange = null;
                    Point2 localPivot = ResolvePivot(cluster.Geometry, data.RubyAnchor);

                    if (hasTimedSegment)
                    {
                        TimeRange segRange = segments[segIdx].TimeRange!.Value;
                        if (!data.SliceRubyClusters)
                        {
                            activeRange = segRange;
                            PopRubyWorldGroupBounds segBounds = ComputeWorldGroupBounds(clusters, rubyId, segments, segIdx);
                            if (segBounds.Valid && segBounds.Count > 1)
                            {
                                Point2 worldPivot = ResolveWorldGroupPivot(segBounds, data.RubyAnchor);
                                localPivot = MapInverseOrFallback(cluster.Geometry.BaseWorldMatrix, worldPivot, localPivot);
                            }
                        }
                        else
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

                            activeRange = segCount <= 1
                                ? segRange
                                : SliceRange(segRange, segOrd, segCount, segWidthBefore, clusterWidth, segTotalWidth);
                        }
                    }
                    else
                    {
                        if (tokenRange is { } fallbackRange)
                        {
                            if (!data.SliceRubyClusters)
                            {
                                activeRange = fallbackRange;
                                if (fallbackBounds.Valid && fallbackBounds.Count > 1)
                                {
                                    Point2 worldPivot = ResolveWorldGroupPivot(fallbackBounds, data.RubyAnchor);
                                    localPivot = MapInverseOrFallback(cluster.Geometry.BaseWorldMatrix, worldPivot, localPivot);
                                }
                            }
                            else
                            {
                                activeRange = SliceRange(
                                    fallbackRange,
                                    fallbackOrd,
                                    fallbackCount,
                                    fallbackWidthBefore,
                                    clusterWidth,
                                    totalFallbackWidth);
                            }
                        }

                        fallbackOrd++;
                        fallbackWidthBefore += clusterWidth;
                    }

                    if (activeRange is not { } range
                        || !cluster.Geometry.CanTransformIndependently
                        || cluster.Geometry.InkBounds is null)
                    {
                        continue;
                    }

                    double rubyScale = ComputeScale(frame.TimeUs, range, data.RubyPeakScale, data);
                    if (Math.Abs(rubyScale - 1.0) > 0.0005)
                    {
                        output.AppendTransform(
                            cluster.Target,
                            Affine2.ScaleAt(rubyScale, localPivot));
                    }
                }
            }
        }
    }

    private static double ComputeScale(long timeUs, TimeRange range, double peakScale, PopScaleEmphasisData data)
    {
        if (range.EndUs <= range.StartUs)
            return 1.0;

        if (string.Equals(data.Envelope, "zoomPulse", StringComparison.Ordinal))
            return ComputeZoomPulseScale(timeUs, range, peakScale, data.CurveLevel, data.ShrinkUs);

        return ComputeUtopiaPulseScale(timeUs, range, peakScale, data.GrowFraction, data.GrowMaxUs);
    }

    /// <summary>
    /// Utopia（类 Nicokara）瞬弹三角包络：
    /// 上升段为 min(字长 × growFraction, growMaxUs)（默认 25%，上限 100ms）线性弹至峰值，
    /// 随后在字窗剩余时间内线性缩回 1.0×。当 growFraction == 0 时起唱瞬间达峰并全程线性回落。
    /// </summary>
    private static double ComputeUtopiaPulseScale(
        long timeUs,
        TimeRange range,
        double peakScale,
        double growFraction,
        long growMaxUs)
    {
        if (timeUs < range.StartUs || timeUs >= range.EndUs)
            return 1.0;

        long durationUs = range.DurationUs;
        if (durationUs <= 0L)
            return 1.0;

        long rampUs = (long)Math.Floor(durationUs * growFraction);
        if (growMaxUs > 0L && rampUs > growMaxUs)
            rampUs = growMaxUs;
        if (rampUs > durationUs)
            rampUs = durationUs;

        double progress;
        if (rampUs <= 0L)
        {
            // 瞬时达峰，整个字窗线性缩回 1.0×
            progress = (range.EndUs - timeUs) / (double)durationUs;
        }
        else
        {
            if (timeUs == range.StartUs)
                return 1.0;

            long peakUs = range.StartUs + rampUs;
            if (timeUs <= peakUs)
                progress = (timeUs - range.StartUs) / (double)rampUs;
            else
                progress = (range.EndUs - timeUs) / (double)Math.Max(range.EndUs - peakUs, 1L);
        }

        progress = Math.Clamp(progress, 0.0, 1.0);
        return Math.Max(0.05, 1.0 + (peakScale - 1.0) * progress);
    }

    /// <summary>
    /// 可选整字放大包络（zoomPulse）：唱字期内按 curveLevel 缓出放大到峰值，
    /// 唱完后在 shrinkUs 内缓入缩回 1.0×。
    /// </summary>
    private static double ComputeZoomPulseScale(
        long timeUs,
        TimeRange range,
        double peakScale,
        int curveLevel,
        long shrinkUs)
    {
        if (timeUs <= range.StartUs)
            return 1.0;
        if (shrinkUs <= 0L)
        {
            if (timeUs >= range.EndUs)
                return 1.0;
        }
        else if (timeUs >= range.EndUs + shrinkUs)
        {
            return 1.0;
        }

        double delta = peakScale - 1.0;
        if (timeUs < range.EndUs)
        {
            double p = Math.Clamp((timeUs - range.StartUs) / (double)range.DurationUs, 0.0, 1.0);
            double eased = EaseOutTowardPeak(p, curveLevel);
            return Math.Max(0.05, 1.0 + delta * eased);
        }

        if (shrinkUs <= 0L)
            return 1.0;

        double q = Math.Clamp((timeUs - range.EndUs) / (double)shrinkUs, 0.0, 1.0);
        double remain = EaseInFromPeak(q, curveLevel);
        return Math.Max(0.05, 1.0 + delta * remain);
    }

    private static double EaseOutTowardPeak(double progress, int level)
    {
        if (level <= 1)
            return progress;
        double remain = 1.0 - progress;
        double powered = remain;
        for (int i = 1; i < level; i++)
            powered *= remain;
        return 1.0 - powered;
    }

    private static double EaseInFromPeak(double shrinkProgress, int level)
    {
        if (level <= 1)
            return 1.0 - shrinkProgress;
        double powered = shrinkProgress;
        for (int i = 1; i < level; i++)
            powered *= shrinkProgress;
        return 1.0 - powered;
    }

    private static Point2 ResolvePivot(GeometrySample geometry, string anchorMode)
    {
        Rect2 adv = geometry.AdvanceBounds;
        double inkLeft = geometry.InkBounds is { } ink ? ink.Left : adv.Left;
        return anchorMode switch
        {
            "leftBaseline" => new Point2(inkLeft, geometry.Baseline.Y),
            "leftCenter" => new Point2(inkLeft, adv.Center.Y),
            "leftBottom" => new Point2(inkLeft, adv.Bottom),
            "baseline" => new Point2(adv.Center.X, geometry.Baseline.Y),
            "bottom" => new Point2(adv.Center.X, adv.Bottom),
            _ => adv.Center,
        };
    }

    private static PopRubyWorldGroupBounds ComputeWorldGroupBounds(
        ImmutableArray<TextClusterGeometrySample> clusters,
        RubyId rubyId,
        ImmutableArray<PopRubySegmentSpan> segments,
        int targetSegIdx)
    {
        bool any = false;
        int count = 0;
        double inkMinX = 0.0;
        double advMinX = 0.0;
        double advMaxX = 0.0;
        double advMinY = 0.0;
        double advMaxY = 0.0;
        double baselineSumY = 0.0;

        for (int i = 0; i < clusters.Length; i++)
        {
            var cluster = clusters[i];
            if (cluster.Target.RubyId != rubyId)
                continue;

            int sIdx = FindSegmentIndex(segments, cluster.Utf16Start);
            bool matches = targetSegIdx >= 0
                ? sIdx == targetSegIdx
                : (sIdx < 0 || segments[sIdx].TimeRange is null);
            if (!matches)
                continue;

            Rect2 adv = cluster.Geometry.AdvanceBounds;
            Rect2 ink = cluster.Geometry.InkBounds ?? adv;
            Affine2 m = cluster.Geometry.BaseWorldMatrix;

            Point2 a0 = m.Map(new Point2(adv.Left, adv.Top));
            Point2 a1 = m.Map(new Point2(adv.Right, adv.Top));
            Point2 a2 = m.Map(new Point2(adv.Left, adv.Bottom));
            Point2 a3 = m.Map(new Point2(adv.Right, adv.Bottom));

            Point2 i0 = m.Map(new Point2(ink.Left, ink.Top));
            Point2 i1 = m.Map(new Point2(ink.Left, ink.Bottom));
            Point2 bl = m.Map(cluster.Geometry.Baseline);

            double cInkMinX = Math.Min(i0.X, i1.X);
            double cAdvMinX = Math.Min(Math.Min(a0.X, a1.X), Math.Min(a2.X, a3.X));
            double cAdvMaxX = Math.Max(Math.Max(a0.X, a1.X), Math.Max(a2.X, a3.X));
            double cAdvMinY = Math.Min(Math.Min(a0.Y, a1.Y), Math.Min(a2.Y, a3.Y));
            double cAdvMaxY = Math.Max(Math.Max(a0.Y, a1.Y), Math.Max(a2.Y, a3.Y));

            if (!any)
            {
                inkMinX = cInkMinX;
                advMinX = cAdvMinX;
                advMaxX = cAdvMaxX;
                advMinY = cAdvMinY;
                advMaxY = cAdvMaxY;
                any = true;
            }
            else
            {
                if (cInkMinX < inkMinX) inkMinX = cInkMinX;
                if (cAdvMinX < advMinX) advMinX = cAdvMinX;
                if (cAdvMaxX > advMaxX) advMaxX = cAdvMaxX;
                if (cAdvMinY < advMinY) advMinY = cAdvMinY;
                if (cAdvMaxY > advMaxY) advMaxY = cAdvMaxY;
            }

            baselineSumY += bl.Y;
            count++;
        }

        return any
            ? new PopRubyWorldGroupBounds(true, count, inkMinX, advMinX, advMaxX, advMinY, advMaxY, baselineSumY / count)
            : default;
    }

    private static Point2 ResolveWorldGroupPivot(PopRubyWorldGroupBounds bounds, string anchorMode)
    {
        double centerX = (bounds.AdvMinX + bounds.AdvMaxX) * 0.5;
        double centerY = (bounds.AdvMinY + bounds.AdvMaxY) * 0.5;
        return anchorMode switch
        {
            "leftBaseline" => new Point2(bounds.InkMinX, bounds.AvgBaselineY),
            "leftCenter" => new Point2(bounds.InkMinX, centerY),
            "leftBottom" => new Point2(bounds.InkMinX, bounds.AdvMaxY),
            "baseline" => new Point2(centerX, bounds.AvgBaselineY),
            "bottom" => new Point2(centerX, bounds.AdvMaxY),
            _ => new Point2(centerX, centerY),
        };
    }

    private static Point2 MapInverseOrFallback(Affine2 matrix, Point2 worldPoint, Point2 fallback)
    {
        double det = matrix.A * matrix.D - matrix.B * matrix.C;
        if (Math.Abs(det) <= 1e-9 || !double.IsFinite(det))
            return fallback;

        double dx = worldPoint.X - matrix.Tx;
        double dy = worldPoint.Y - matrix.Ty;
        double lx = (matrix.D * dx - matrix.C * dy) / det;
        double ly = (-matrix.B * dx + matrix.A * dy) / det;
        return double.IsFinite(lx) && double.IsFinite(ly)
            ? new Point2(lx, ly)
            : fallback;
    }

    private static int FindSegmentIndex(ImmutableArray<PopRubySegmentSpan> segments, int utf16Start)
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
}
