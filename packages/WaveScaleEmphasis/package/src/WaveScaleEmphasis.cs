using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct WaveRubySegmentSpan(int Utf16Start, int Utf16End, TimeRange? TimeRange);

public readonly record struct WaveRubyWorldGroupBounds(
    bool Valid,
    int Count,
    double MinX,
    double MaxX,
    double MinY,
    double MaxY,
    double AvgBaselineY);

public readonly record struct LineSpatialWaveCursor(
    bool Valid,
    Point2 WorldPos,
    double DirX,
    double DirY,
    double RefCharSize,
    double Envelope);

public sealed record WaveScaleEmphasisData(
    string WaveMode,
    string Granularity,
    double BasePeakScale,
    double RubyPeakScale,
    double PeakPosition,
    long MaxRiseUs,
    long ReleaseUs,
    long PreGrowUs,
    double WaveRadiusChars,
    CurveValue WaveCurve,
    string BaseAnchor,
    string RubyAnchor,
    bool SliceRubyClusters,
    ImmutableDictionary<RubyId, ImmutableArray<WaveRubySegmentSpan>> RubySegments) : PreparedEffect;

/// <summary>
/// 逐字波浪缩放：经典日音卡拉 OK 起伏波浪缩放模型。
/// 提供两种波浪模式：
/// 1) syllableWave（逐字钟形波浪）：未唱字保持静止，起唱平滑渐大至唱完达峰，随后平滑回落并与后字抬升自然重叠成波；
/// 2) spatialGaussian（播放头空间高斯波浪）：以当前扫字播放头为中心，沿整行方向按字宽比例生成连绵平滑的高斯波峰。
/// 支持字簇级 / 词元级切换，主字与注音（Ruby）完全解耦。
/// </summary>
public sealed class WaveScaleEmphasis : IPureKaraokeEffect<WaveScaleEmphasisData>
{
    public WaveScaleEmphasisData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        var rubyMap = ImmutableDictionary.CreateBuilder<RubyId, ImmutableArray<WaveRubySegmentSpan>>();

        foreach (var ruby in source.Content.Ruby)
        {
            var spans = ImmutableArray.CreateBuilder<WaveRubySegmentSpan>(ruby.Segments.Length);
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
                spans.Add(new WaveRubySegmentSpan(offset, offset + len, usable));
                offset += len;
            }
            rubyMap[ruby.Id] = spans.ToImmutable();
        }

        return new WaveScaleEmphasisData(
            p.GetEnum("waveMode"),
            p.GetEnum("granularity"),
            p.GetNumber("basePeakScale"),
            p.GetNumber("rubyPeakScale"),
            p.GetNumber("peakPosition"),
            p.GetDuration("maxRiseUs"),
            p.GetDuration("releaseUs"),
            p.GetDuration("preGrowUs"),
            p.GetNumber("waveRadiusChars"),
            p.GetCurve("waveCurve"),
            p.GetEnum("baseAnchor"),
            p.GetEnum("rubyAnchor"),
            p.GetBoolean("sliceRubyClusters"),
            rubyMap.ToImmutable());
    }

    public void Evaluate(in TextFrame frame, WaveScaleEmphasisData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;
        bool scaleBase = Math.Abs(data.BasePeakScale - 1.0) > 1e-6;
        bool scaleRuby = Math.Abs(data.RubyPeakScale - 1.0) > 1e-6;

        if (!scaleBase && !scaleRuby)
            return;

        bool isSpatial = string.Equals(data.WaveMode, "spatialGaussian", StringComparison.Ordinal);
        bool isTokenScope = string.Equals(data.Granularity, "token", StringComparison.Ordinal);

        // 缓存上一个已求值行的空间播放头，绝大多数情况下同行 token 连续排列，可做到 O(1) 复用且零分配
        bool hasCachedLine = false;
        BindingId cachedBindingId = default;
        LineSpatialWaveCursor cachedCursor = default;

        for (int t = 0; t < tokens.Length; t++)
        {
            var token = tokens[t];
            TokenGeometrySample? geometry = FindGeometry(geometries, token.WithRuby);
            if (geometry is null)
                continue;

            LineSpatialWaveCursor spatialCursor = default;
            if (isSpatial)
            {
                if (!hasCachedLine || cachedBindingId != token.BindingId)
                {
                    cachedBindingId = token.BindingId;
                    cachedCursor = ResolveLineSpatialWave(tokens, geometries, token.BindingId, frame.TimeUs, data);
                    hasCachedLine = true;
                }
                spatialCursor = cachedCursor;
                if (!spatialCursor.Valid)
                    continue;
            }

            var perf = token.Performance;
            TimeRange? tokenRange = perf.ProgressSource is ProgressSource.Token or ProgressSource.RubySegment
                && perf.TimeRange is { IsValid: true } tr
                    ? tr
                    : null;

            var clusters = geometry.Clusters;

            // 1. 主字：按所选波浪模式与作用粒度缩放
            if (scaleBase)
            {
                if (isTokenScope)
                {
                    if (geometry.BaseGeometry.CanTransformIndependently
                        && geometry.BaseGeometry.InkBounds is not null)
                    {
                        double baseScale = 1.0;
                        if (isSpatial)
                        {
                            Point2 worldCenter = geometry.BaseGeometry.BaseWorldMatrix.Map(geometry.BaseGeometry.AdvanceBounds.Center);
                            baseScale = ComputeSpatialGaussianScale(worldCenter, spatialCursor, data.BasePeakScale, data.WaveRadiusChars);
                        }
                        else if (tokenRange is { } baseRange)
                        {
                            baseScale = ComputeSyllableWaveScale(frame.TimeUs, baseRange, data.BasePeakScale, data);
                        }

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
                            TimeRange? clusterRange = tokenRange is { } baseRange
                                ? SliceRange(baseRange, baseOrd, baseCount, baseWidthBefore, clusterWidth, totalBaseWidth)
                                : null;

                            baseOrd++;
                            baseWidthBefore += clusterWidth;

                            if (!cluster.Geometry.CanTransformIndependently || cluster.Geometry.InkBounds is null)
                                continue;

                            double scale = 1.0;
                            if (isSpatial)
                            {
                                Point2 worldCenter = cluster.Geometry.BaseWorldMatrix.Map(cluster.Geometry.AdvanceBounds.Center);
                                scale = ComputeSpatialGaussianScale(worldCenter, spatialCursor, data.BasePeakScale, data.WaveRadiusChars);
                            }
                            else if (clusterRange is { } activeRange)
                            {
                                scale = ComputeSyllableWaveScale(frame.TimeUs, activeRange, data.BasePeakScale, data);
                            }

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

            // 2. 注音（Ruby）：完全独立于主字缩放，默认底部支点向上轻柔避让主字
            if (!scaleRuby)
                continue;

            var rubies = geometry.Ruby;
            for (int r = 0; r < rubies.Length; r++)
            {
                RubyId rubyId = rubies[r].RubyId;
                ImmutableArray<WaveRubySegmentSpan> segments = data.RubySegments.ContainsKey(rubyId)
                    ? data.RubySegments[rubyId]
                    : ImmutableArray<WaveRubySegmentSpan>.Empty;

                if (isSpatial)
                {
                    EvaluateSpatialRuby(clusters, rubyId, segments, spatialCursor, data, output);
                    continue;
                }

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

                WaveRubyWorldGroupBounds fallbackBounds = !data.SliceRubyClusters && fallbackCount > 1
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
                            WaveRubyWorldGroupBounds segBounds = ComputeWorldGroupBounds(clusters, rubyId, segments, segIdx);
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

                    double rubyScale = ComputeSyllableWaveScale(frame.TimeUs, range, data.RubyPeakScale, data);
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

    private static void EvaluateSpatialRuby(
        ImmutableArray<TextClusterGeometrySample> clusters,
        RubyId rubyId,
        ImmutableArray<WaveRubySegmentSpan> segments,
        LineSpatialWaveCursor spatialCursor,
        WaveScaleEmphasisData data,
        TextOutput output)
    {
        WaveRubyWorldGroupBounds wholeBounds = !data.SliceRubyClusters
            ? ComputeWholeRubyWorldBounds(clusters, rubyId)
            : default;

        for (int c = 0; c < clusters.Length; c++)
        {
            var cluster = clusters[c];
            if (cluster.Target.RubyId != rubyId)
                continue;
            if (!cluster.Geometry.CanTransformIndependently || cluster.Geometry.InkBounds is null)
                continue;

            Point2 localPivot = ResolvePivot(cluster.Geometry, data.RubyAnchor);
            Point2 sampleWorldCenter;

            if (!data.SliceRubyClusters && wholeBounds.Valid && wholeBounds.Count > 1)
            {
                Point2 worldPivot = ResolveWorldGroupPivot(wholeBounds, data.RubyAnchor);
                localPivot = MapInverseOrFallback(cluster.Geometry.BaseWorldMatrix, worldPivot, localPivot);
                sampleWorldCenter = new Point2(
                    (wholeBounds.MinX + wholeBounds.MaxX) * 0.5,
                    (wholeBounds.MinY + wholeBounds.MaxY) * 0.5);
            }
            else
            {
                sampleWorldCenter = cluster.Geometry.BaseWorldMatrix.Map(cluster.Geometry.AdvanceBounds.Center);
            }

            double rubyScale = ComputeSpatialGaussianScale(sampleWorldCenter, spatialCursor, data.RubyPeakScale, data.WaveRadiusChars);
            if (Math.Abs(rubyScale - 1.0) > 0.0005)
            {
                output.AppendTransform(
                    cluster.Target,
                    Affine2.ScaleAt(rubyScale, localPivot));
            }
        }
    }

    private static double ComputeSyllableWaveScale(
        long timeUs,
        TimeRange range,
        double peakScale,
        WaveScaleEmphasisData data)
    {
        double delta = peakScale - 1.0;
        if (Math.Abs(delta) <= 1e-6)
            return 1.0;

        double peakRatio = Math.Clamp(data.PeakPosition, 0.3, 1.0);
        long rawRiseUs = (long)Math.Round(range.DurationUs * peakRatio);
        long maxRiseUs = Math.Max(1L, data.MaxRiseUs);
        long riseAfterStartUs = Math.Clamp(rawRiseUs, 1L, maxRiseUs);

        long riseStartUs = range.StartUs - Math.Max(0L, data.PreGrowUs);
        long peakUs = range.StartUs + riseAfterStartUs;

        if (timeUs < riseStartUs)
            return 1.0;

        // 1. 渐大阶段（起唱前预热 -> 峰值时刻）
        if (timeUs <= peakUs)
        {
            long totalRiseUs = Math.Max(1L, peakUs - riseStartUs);
            double u = Math.Clamp((timeUs - riseStartUs) / (double)totalRiseUs, 0.0, 1.0);
            double weight = Math.Clamp(data.WaveCurve.Evaluate(u), 0.0, 1.5);
            return Math.Max(0.05, 1.0 + delta * weight);
        }

        // 2. 渐小阶段（达峰后沿平滑曲线回落，与后续字的抬升重叠成波浪）
        long releaseUs = Math.Max(0L, data.ReleaseUs);
        if (releaseUs <= 0L)
            return 1.0;

        long afterPeakUs = timeUs - peakUs;
        if (afterPeakUs >= releaseUs)
            return 1.0;

        double releaseU = Math.Clamp(afterPeakUs / (double)releaseUs, 0.0, 1.0);
        double remain = 1.0 - data.WaveCurve.Evaluate(releaseU);
        double scale = 1.0 + delta * remain;
        return Math.Max(0.05, scale);
    }

    private static LineSpatialWaveCursor ResolveLineSpatialWave(
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        BindingId bindingId,
        long timeUs,
        WaveScaleEmphasisData data)
    {
        bool hasAny = false;
        long lineStartUs = long.MaxValue;
        long lineEndUs = long.MinValue;
        long firstTokenDurUs = 250_000L;

        Point2 firstCenter = default;
        Point2 lastCenter = default;
        Point2 firstStartPt = default;
        Point2 lastEndPt = default;
        double refHeightSum = 0.0;
        int refCount = 0;

        bool foundCurrent = false;
        Point2 currentPos = default;

        bool hasPrev = false;
        long prevEndUs = long.MinValue;
        Point2 prevEndPos = default;

        bool hasNext = false;
        long nextStartUs = long.MaxValue;
        Point2 nextStartPos = default;

        for (int i = 0; i < tokens.Length; i++)
        {
            var tk = tokens[i];
            if (tk.BindingId != bindingId)
                continue;

            var perf = tk.Performance;
            if (perf.ProgressSource is not (ProgressSource.Token or ProgressSource.RubySegment)
                || perf.TimeRange is not { IsValid: true } tr)
            {
                continue;
            }

            TokenGeometrySample? g = FindGeometry(geometries, tk.WithRuby);
            if (g is null)
                continue;

            var baseGeom = g.BaseGeometry;
            Rect2 adv = baseGeom.AdvanceBounds;
            Affine2 worldMat = baseGeom.BaseWorldMatrix;

            Point2 startLocal = g.ProgressPath is { } pathS
                ? pathS.At(0.0, CursorAnchorMode.AdvanceCenter)
                : new Point2(adv.Left, adv.Center.Y);
            Point2 endLocal = g.ProgressPath is { } pathE
                ? pathE.At(1.0, CursorAnchorMode.AdvanceCenter)
                : new Point2(adv.Right, adv.Center.Y);

            Point2 startWorld = worldMat.Map(startLocal);
            Point2 endWorld = worldMat.Map(endLocal);
            Point2 centerWorld = worldMat.Map(adv.Center);

            if (!hasAny || tr.StartUs < lineStartUs)
            {
                lineStartUs = tr.StartUs;
                firstTokenDurUs = Math.Max(1L, tr.DurationUs);
                firstCenter = centerWorld;
                firstStartPt = startWorld;
            }
            if (!hasAny || tr.EndUs > lineEndUs)
            {
                lineEndUs = tr.EndUs;
                lastCenter = centerWorld;
                lastEndPt = endWorld;
            }
            hasAny = true;

            if (adv.Height > 1.0)
            {
                // 换算到世界空间的参考字高，避免画布/组缩放造成偏差
                Point2 topW = worldMat.Map(new Point2(adv.Center.X, adv.Top));
                Point2 botW = worldMat.Map(new Point2(adv.Center.X, adv.Bottom));
                double dhx = botW.X - topW.X;
                double dhy = botW.Y - topW.Y;
                double worldH = Math.Sqrt(dhx * dhx + dhy * dhy);
                if (worldH > 1.0)
                {
                    refHeightSum += worldH;
                    refCount++;
                }
            }

            if (perf.IsCurrent && perf.Progress is { } progress)
            {
                double clampedP = Math.Clamp(progress, 0.0, 1.0);
                Point2 curLocal = g.ProgressPath is { } pathC
                    ? pathC.At(clampedP, CursorAnchorMode.AdvanceCenter)
                    : new Point2(adv.Left + adv.Width * clampedP, adv.Center.Y);
                currentPos = worldMat.Map(curLocal);
                foundCurrent = true;
            }
            else if (tr.EndUs <= timeUs)
            {
                if (!hasPrev || tr.EndUs > prevEndUs)
                {
                    hasPrev = true;
                    prevEndUs = tr.EndUs;
                    prevEndPos = endWorld;
                }
            }
            else if (tr.StartUs > timeUs)
            {
                if (!hasNext || tr.StartUs < nextStartUs)
                {
                    hasNext = true;
                    nextStartUs = tr.StartUs;
                    nextStartPos = startWorld;
                }
            }
        }

        if (!hasAny)
            return default;

        // 行主轴单位方向向量（保证旋转行与 Ruby 沿行投影距离精准一致）
        double axisDx = lastCenter.X - firstCenter.X;
        double axisDy = lastCenter.Y - firstCenter.Y;
        double axisLen = Math.Sqrt(axisDx * axisDx + axisDy * axisDy);
        double dirX = axisLen > 1.0 ? axisDx / axisLen : 1.0;
        double dirY = axisLen > 1.0 ? axisDy / axisLen : 0.0;

        double refCharSize = refCount > 0 ? (refHeightSum / refCount) * 0.95 : 80.0;
        long preGrowUs = Math.Max(0L, data.PreGrowUs);
        long releaseUs = Math.Max(1L, data.ReleaseUs);

        // 1. 本行尚未开唱
        if (timeUs < lineStartUs)
        {
            long beforeStart = lineStartUs - timeUs;
            if (preGrowUs <= 0L || beforeStart >= preGrowUs)
                return default;

            double preU = 1.0 - Math.Clamp(beforeStart / (double)preGrowUs, 0.0, 1.0);
            double env = SmoothStep(preU);
            return new LineSpatialWaveCursor(true, firstStartPt, dirX, dirY, refCharSize, env);
        }

        // 2. 本行已唱完，进入行尾收尾平滑回落
        if (timeUs >= lineEndUs)
        {
            long afterEnd = timeUs - lineEndUs;
            if (afterEnd >= releaseUs)
                return default;

            double outU = Math.Clamp(afterEnd / (double)releaseUs, 0.0, 1.0);
            double env = Math.Clamp(1.0 - data.WaveCurve.Evaluate(outU), 0.0, 1.0);
            if (env <= 0.0005)
                return default;

            return new LineSpatialWaveCursor(true, lastEndPt, dirX, dirY, refCharSize, env);
        }

        // 3. 演唱进行中（含行头柔和起势）
        long edgeInUs = preGrowUs > 0L
            ? 0L
            : Math.Min(160_000L, Math.Max(40_000L, (long)Math.Round(firstTokenDurUs * 0.55)));
        double lineInEnv = edgeInUs > 0L && (timeUs - lineStartUs) < edgeInUs
            ? SmoothStep(Math.Clamp((timeUs - lineStartUs) / (double)edgeInUs, 0.0, 1.0))
            : 1.0;

        if (foundCurrent)
        {
            return new LineSpatialWaveCursor(true, currentPos, dirX, dirY, refCharSize, lineInEnv);
        }

        // 4. 同行相邻两字之间的气口间隙：平滑插值位置，长停顿自动柔和收放
        if (hasPrev && hasNext)
        {
            long gap = Math.Max(1L, nextStartUs - prevEndUs);
            double u = Math.Clamp((timeUs - prevEndUs) / (double)gap, 0.0, 1.0);
            Point2 interpPos = new Point2(
                prevEndPos.X + (nextStartPos.X - prevEndPos.X) * u,
                prevEndPos.Y + (nextStartPos.Y - prevEndPos.Y) * u);

            double gapEnv = 1.0;
            if (gap > releaseUs)
            {
                long sincePrev = timeUs - prevEndUs;
                long untilNext = nextStartUs - timeUs;
                double decayPart = sincePrev < releaseUs
                    ? Math.Clamp(1.0 - data.WaveCurve.Evaluate(sincePrev / (double)releaseUs), 0.0, 1.0)
                    : 0.0;
                long wakeUs = preGrowUs > 0L ? preGrowUs : Math.Min(160_000L, releaseUs);
                double wakePart = untilNext < wakeUs
                    ? SmoothStep(1.0 - Math.Clamp(untilNext / (double)wakeUs, 0.0, 1.0))
                    : 0.0;
                gapEnv = Math.Max(decayPart, wakePart);
                if (gapEnv <= 0.0005)
                    return default;
            }

            return new LineSpatialWaveCursor(true, interpPos, dirX, dirY, refCharSize, lineInEnv * gapEnv);
        }

        if (hasPrev)
        {
            return new LineSpatialWaveCursor(true, prevEndPos, dirX, dirY, refCharSize, lineInEnv);
        }

        return new LineSpatialWaveCursor(true, firstStartPt, dirX, dirY, refCharSize, lineInEnv);
    }

    private static double ComputeSpatialGaussianScale(
        Point2 worldCenter,
        LineSpatialWaveCursor cursor,
        double peakScale,
        double waveRadiusChars)
    {
        double delta = peakScale - 1.0;
        if (Math.Abs(delta) <= 1e-6 || !cursor.Valid || cursor.Envelope <= 0.0005)
            return 1.0;

        double dx = worldCenter.X - cursor.WorldPos.X;
        double dy = worldCenter.Y - cursor.WorldPos.Y;
        double alongDist = Math.Abs(dx * cursor.DirX + dy * cursor.DirY);

        double sigma = Math.Max(1.0, cursor.RefCharSize * Math.Clamp(waveRadiusChars, 0.4, 4.0) * 0.65);
        double norm = alongDist / sigma;
        if (norm > 4.5)
            return 1.0;

        double weight = Math.Exp(-0.5 * norm * norm) * cursor.Envelope;
        return Math.Max(0.05, 1.0 + delta * weight);
    }

    private static double SmoothStep(double u)
    {
        double c = Math.Clamp(u, 0.0, 1.0);
        return c * c * (3.0 - 2.0 * c);
    }

    private static Point2 ResolvePivot(GeometrySample geometry, string anchorMode)
    {
        Rect2 bounds = geometry.AdvanceBounds;
        return anchorMode switch
        {
            "baseline" => new Point2(bounds.Center.X, geometry.Baseline.Y),
            "bottom" => new Point2(bounds.Center.X, bounds.Bottom),
            _ => bounds.Center,
        };
    }

    private static WaveRubyWorldGroupBounds ComputeWholeRubyWorldBounds(
        ImmutableArray<TextClusterGeometrySample> clusters,
        RubyId rubyId)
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

            Rect2 b = cluster.Geometry.AdvanceBounds;
            Affine2 m = cluster.Geometry.BaseWorldMatrix;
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
            ? new WaveRubyWorldGroupBounds(true, count, minX, maxX, minY, maxY, baselineSumY / count)
            : default;
    }

    private static WaveRubyWorldGroupBounds ComputeWorldGroupBounds(
        ImmutableArray<TextClusterGeometrySample> clusters,
        RubyId rubyId,
        ImmutableArray<WaveRubySegmentSpan> segments,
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

            Rect2 b = cluster.Geometry.AdvanceBounds;
            Affine2 m = cluster.Geometry.BaseWorldMatrix;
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
            ? new WaveRubyWorldGroupBounds(true, count, minX, maxX, minY, maxY, baselineSumY / count)
            : default;
    }

    private static Point2 ResolveWorldGroupPivot(WaveRubyWorldGroupBounds bounds, string anchorMode)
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

    private static int FindSegmentIndex(ImmutableArray<WaveRubySegmentSpan> segments, int utf16Start)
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
