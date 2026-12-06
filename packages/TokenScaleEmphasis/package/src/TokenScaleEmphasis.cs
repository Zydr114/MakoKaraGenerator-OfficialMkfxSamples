using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct TokenRubySegmentSpan(int Utf16Start, int Utf16End, TimeRange? TimeRange);

public readonly record struct RubyWorldGroupBounds(
    bool Valid,
    int Count,
    double MinX,
    double MaxX,
    double MinY,
    double MaxY,
    double AvgBaselineY);

public sealed record TokenScaleEmphasisData(
    double BasePeakScale,
    double RubyPeakScale,
    long GrowUs,
    long ShrinkUs,
    CurveValue GrowCurve,
    CurveValue ShrinkCurve,
    string BaseAnchor,
    string RubyAnchor,
    bool SliceRubyClusters,
    ImmutableDictionary<RubyId, ImmutableArray<TokenRubySegmentSpan>> RubySegments) : PreparedEffect;

/// <summary>
/// 逐词缩放强调（词元级）：主字以 Token（BaseTokenTarget）为基本单位缩放，不连带上方注音整体变形；
/// 注音优先按分段定时绕各自支点独立缩放，未分段注音默认作为整块绕注音自身中心独立缩放，也可开启按字簇切片逐个缩放。
/// </summary>
public sealed class TokenScaleEmphasis : IPureKaraokeEffect<TokenScaleEmphasisData>
{
    public TokenScaleEmphasisData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        var rubyMap = ImmutableDictionary.CreateBuilder<RubyId, ImmutableArray<TokenRubySegmentSpan>>();

        foreach (var ruby in source.Content.Ruby)
        {
            var spans = ImmutableArray.CreateBuilder<TokenRubySegmentSpan>(ruby.Segments.Length);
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
                spans.Add(new TokenRubySegmentSpan(offset, offset + len, usable));
                offset += len;
            }
            rubyMap[ruby.Id] = spans.ToImmutable();
        }

        return new TokenScaleEmphasisData(
            p.GetNumber("basePeakScale"),
            p.GetNumber("rubyPeakScale"),
            p.GetDuration("growUs"),
            p.GetDuration("shrinkUs"),
            p.GetCurve("growCurve"),
            p.GetCurve("shrinkCurve"),
            p.GetEnum("baseAnchor"),
            p.GetEnum("rubyAnchor"),
            p.GetBoolean("sliceRubyClusters"),
            rubyMap.ToImmutable());
    }

    public void Evaluate(in TextFrame frame, TokenScaleEmphasisData data, TextOutput output)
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

            // 1. 主字：以词元（BaseTokenTarget）为基本单位缩放，不连带注音
            if (scaleBase
                && tokenRange is { } baseRange
                && geometry.BaseGeometry.CanTransformIndependently
                && geometry.BaseGeometry.InkBounds is not null)
            {
                double baseScale = ComputeScale(
                    frame.TimeUs,
                    baseRange,
                    data.BasePeakScale,
                    data.GrowUs,
                    data.ShrinkUs,
                    data.GrowCurve,
                    data.ShrinkCurve);

                if (Math.Abs(baseScale - 1.0) > 0.0005)
                {
                    output.AppendTransform(
                        token.BaseOnly,
                        Affine2.ScaleAt(baseScale, ResolvePivot(geometry.BaseGeometry, data.BaseAnchor)));
                }
            }

            // 2. 注音（Ruby）：完全独立于主字缩放
            if (!scaleRuby)
                continue;

            var rubies = geometry.Ruby;
            var clusters = geometry.Clusters;
            for (int r = 0; r < rubies.Length; r++)
            {
                RubyId rubyId = rubies[r].RubyId;
                ImmutableArray<TokenRubySegmentSpan> segments = data.RubySegments.ContainsKey(rubyId)
                    ? data.RubySegments[rubyId]
                    : ImmutableArray<TokenRubySegmentSpan>.Empty;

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

                RubyWorldGroupBounds fallbackBounds = !data.SliceRubyClusters && fallbackCount > 1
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
                            // 词元/分段整体：同分段全部字簇绕分段联合支点等比缩放
                            activeRange = segRange;
                            RubyWorldGroupBounds segBounds = ComputeWorldGroupBounds(clusters, rubyId, segments, segIdx);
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
                                // 未分段注音默认作为整块绕注音自身联合支点独立缩放
                                activeRange = fallbackRange;
                                if (fallbackBounds.Valid && fallbackBounds.Count > 1)
                                {
                                    Point2 worldPivot = ResolveWorldGroupPivot(fallbackBounds, data.RubyAnchor);
                                    localPivot = MapInverseOrFallback(cluster.Geometry.BaseWorldMatrix, worldPivot, localPivot);
                                }
                            }
                            else
                            {
                                // 开启按字簇切片后，未分段注音按宽度占比逐字簇依次缩放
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

                    double rubyScale = ComputeScale(
                        frame.TimeUs,
                        range,
                        data.RubyPeakScale,
                        data.GrowUs,
                        data.ShrinkUs,
                        data.GrowCurve,
                        data.ShrinkCurve);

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

    private static RubyWorldGroupBounds ComputeWorldGroupBounds(
        ImmutableArray<TextClusterGeometrySample> clusters,
        RubyId rubyId,
        ImmutableArray<TokenRubySegmentSpan> segments,
        int targetSegIdx)
    {
        bool any = false;
        int count = 0;
        double minX = 0.0;
        double maxX = 0.0;
        double minY = 0.0;
        double maxY = 0.0;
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

            var b = cluster.Geometry.AdvanceBounds;
            var m = cluster.Geometry.BaseWorldMatrix;
            Point2 p0 = m.Map(new Point2(b.Left, b.Top));
            Point2 p1 = m.Map(new Point2(b.Right, b.Top));
            Point2 p2 = m.Map(new Point2(b.Left, b.Bottom));
            Point2 p3 = m.Map(new Point2(b.Right, b.Bottom));
            Point2 bl = m.Map(cluster.Geometry.Baseline);

            double cMinX = Math.Min(Math.Min(p0.X, p1.X), Math.Min(p2.X, p3.X));
            double cMaxX = Math.Max(Math.Max(p0.X, p1.X), Math.Max(p2.X, p3.X));
            double cMinY = Math.Min(Math.Min(p0.Y, p1.Y), Math.Min(p2.Y, p3.Y));
            double cMaxY = Math.Max(Math.Max(p0.Y, p1.Y), Math.Max(p2.Y, p3.Y));

            if (!any)
            {
                minX = cMinX;
                maxX = cMaxX;
                minY = cMinY;
                maxY = cMaxY;
                any = true;
            }
            else
            {
                if (cMinX < minX) minX = cMinX;
                if (cMaxX > maxX) maxX = cMaxX;
                if (cMinY < minY) minY = cMinY;
                if (cMaxY > maxY) maxY = cMaxY;
            }

            baselineSumY += bl.Y;
            count++;
        }

        return any
            ? new RubyWorldGroupBounds(true, count, minX, maxX, minY, maxY, baselineSumY / count)
            : default;
    }

    private static Point2 ResolveWorldGroupPivot(RubyWorldGroupBounds bounds, string anchorMode)
    {
        double centerX = (bounds.MinX + bounds.MaxX) * 0.5;
        return anchorMode switch
        {
            "baseline" => new Point2(centerX, bounds.AvgBaselineY),
            "bottom" => new Point2(centerX, bounds.MaxY),
            _ => new Point2(centerX, (bounds.MinY + bounds.MaxY) * 0.5),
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

    private static int FindSegmentIndex(ImmutableArray<TokenRubySegmentSpan> segments, int utf16Start)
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
