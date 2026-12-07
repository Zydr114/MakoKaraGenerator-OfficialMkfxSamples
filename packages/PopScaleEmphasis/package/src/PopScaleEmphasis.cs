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
    string Granularity,
    double BasePeakScale,
    double RubyPeakScale,
    long AttackUs,
    long DecayUs,
    CurveValue DecayCurve,
    string BaseAnchor,
    string RubyAnchor,
    bool SliceRubyClusters,
    ImmutableDictionary<RubyId, ImmutableArray<PopRubySegmentSpan>> RubySegments) : PreparedEffect;

/// <summary>
/// 起唱瞬弹缩放（左锚点）：经典日音卡拉 OK 瞬弹强调模型。
/// 起唱瞬间极速弹至峰值并立刻平滑回落（不等待长音唱完），默认以字迹左侧为支点向右上下张开，绝不向左侵占前一字。
/// 支持字簇级 / 词元级粒度切换，主字与注音彻底解耦。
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

        return new PopScaleEmphasisData(
            p.GetEnum("granularity"),
            p.GetNumber("basePeakScale"),
            p.GetNumber("rubyPeakScale"),
            p.GetDuration("attackUs"),
            p.GetDuration("decayUs"),
            p.GetCurve("decayCurve"),
            p.GetEnum("baseAnchor"),
            p.GetEnum("rubyAnchor"),
            p.GetBoolean("sliceRubyClusters"),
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

            // 1. 主字：按所选粒度（字簇级或词元级）执行起唱瞬弹缩放
            if (scaleBase && tokenRange is { } baseRange)
            {
                if (isTokenScope)
                {
                    if (geometry.BaseGeometry.CanTransformIndependently
                        && geometry.BaseGeometry.InkBounds is not null)
                    {
                        double baseScale = ComputePopScale(
                            frame.TimeUs,
                            baseRange.StartUs,
                            data.BasePeakScale,
                            data.AttackUs,
                            data.DecayUs,
                            data.DecayCurve);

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

                            double scale = ComputePopScale(
                                frame.TimeUs,
                                clusterRange.StartUs,
                                data.BasePeakScale,
                                data.AttackUs,
                                data.DecayUs,
                                data.DecayCurve);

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

                    double rubyScale = ComputePopScale(
                        frame.TimeUs,
                        range.StartUs,
                        data.RubyPeakScale,
                        data.AttackUs,
                        data.DecayUs,
                        data.DecayCurve);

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

    private static double ComputePopScale(
        long timeUs,
        long startUs,
        double peakScale,
        long attackUs,
        long decayUs,
        CurveValue decayCurve)
    {
        long dt = timeUs - startUs;
        if (dt < 0L)
            return 1.0;

        double delta = peakScale - 1.0;
        if (Math.Abs(delta) <= 1e-6)
            return 1.0;

        // 1. 起唱瞬弹阶段（attackUs == 0 时首帧立刻达峰）
        if (attackUs > 0L && dt < attackUs)
        {
            double u = Math.Clamp(dt / (double)attackUs, 0.0, 1.0);
            double eased = Curves.EaseOut(u);
            return Math.Max(0.05, 1.0 + delta * eased);
        }

        // 2. 达峰后立刻回落，不等待长音唱完
        long decayElapsed = dt - Math.Max(0L, attackUs);
        if (decayUs <= 0L || decayElapsed >= decayUs)
            return 1.0;

        double decayU = Math.Clamp(decayElapsed / (double)decayUs, 0.0, 1.0);
        double progress = decayCurve.Evaluate(decayU);
        double scale = peakScale + (1.0 - peakScale) * progress;
        return Math.Max(0.05, scale);
    }

    private static Point2 ResolvePivot(GeometrySample geometry, string anchorMode)
    {
        Rect2 adv = geometry.AdvanceBounds;
        double inkLeft = geometry.InkBounds is { } ink ? ink.Left : adv.Left;
        return anchorMode switch
        {
            "leftBaseline" => new Point2(inkLeft, geometry.Baseline.Y),
            "leftBottom" => new Point2(inkLeft, adv.Bottom),
            "center" => adv.Center,
            _ => new Point2(inkLeft, adv.Center.Y),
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
            "leftBottom" => new Point2(bounds.InkMinX, bounds.AdvMaxY),
            "center" => new Point2(centerX, centerY),
            _ => new Point2(bounds.InkMinX, centerY),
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
