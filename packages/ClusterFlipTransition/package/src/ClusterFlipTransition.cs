using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct ClusterLineMetrics(int BaseCount, double MinBaseX, double MaxBaseX);

public readonly record struct ClusterFlipSchedule(long CharUs, long StaggerUs);

public sealed record ClusterFlipTransitionData(
    long EnterCharUs,
    long EnterStaggerUs,
    bool EnterRtl,
    CurveValue EnterCurve,
    CurveValue EnterOpacityCurve,
    long ExitCharUs,
    long ExitStaggerUs,
    bool ExitRtl,
    CurveValue ExitCurve,
    CurveValue ExitOpacityCurve,
    bool ExitMirrorAngles,
    double RotateXDeg,
    double RotateYDeg,
    double RotateZDeg,
    double EdgeScale,
    string AnchorMode,
    ImmutableDictionary<LineId, long> LineStarts) : PreparedEffect;

/// <summary>
/// 逐字簇翻转出入场：以真实字簇（TextClusterTarget）为最小单位执行三轴正交投影 3D 翻折入场与出场。
/// 多字词元中的每个独立字符都会依次翻折，上方注音字簇按自身水平坐标自然融入整行翻折波浪。
/// </summary>
public sealed class ClusterFlipTransition : IPureKaraokeEffect<ClusterFlipTransitionData>
{
    public ClusterFlipTransitionData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        var lineStarts = ImmutableDictionary.CreateBuilder<LineId, long>();
        var lines = source.Content.Lines;
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].TimeRange is { IsValid: true } range)
                lineStarts[lines[i].Id] = range.StartUs;
        }

        return new ClusterFlipTransitionData(
            p.GetDuration("enterCharUs"),
            p.GetDuration("enterStaggerUs"),
            string.Equals(p.GetEnum("enterOrder"), "rtl", StringComparison.Ordinal),
            p.GetCurve("enterCurve"),
            p.GetCurve("enterOpacityCurve"),
            p.GetDuration("exitCharUs"),
            p.GetDuration("exitStaggerUs"),
            string.Equals(p.GetEnum("exitOrder"), "rtl", StringComparison.Ordinal),
            p.GetCurve("exitCurve"),
            p.GetCurve("exitOpacityCurve"),
            p.GetBoolean("exitMirrorAngles"),
            p.GetNumber("rotateXDeg"),
            p.GetNumber("rotateYDeg"),
            p.GetNumber("rotateZDeg"),
            p.GetNumber("edgeScale"),
            p.GetEnum("anchor"),
            lineStarts.ToImmutable());
    }

    public void Evaluate(in TextFrame frame, ClusterFlipTransitionData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        if (tokens.Length == 0)
            return;

        var geometries = frame.Geometry;
        var loads = frame.LineLoads;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            var geometry = FindGeometry(geometries, token.WithRuby);
            if (geometry is null)
                continue;

            var clusters = geometry.Clusters;
            if (clusters.Length == 0)
                continue;

            var load = FindLineLoad(loads, token.BindingId);
            var presLoad = frame.Indexes.Presentations.Get(token.BindingId);
            ClusterLineMetrics metrics = ComputeLineMetrics(tokens, geometries, token.BindingId);
            int baseCount = metrics.BaseCount > 0 ? metrics.BaseCount : 1;

            // 1. 出场阶段（ExitReplica）：逐字簇反向翻转并淡出
            if (load is { Phase: TextLinePhase.ExitReplica })
            {
                long hideUs = load.HideTimeUs ?? presLoad?.HideTimeUs ?? frame.TimeUs;
                long exitElapsedUs = Math.Max(0L, frame.TimeUs - hideUs);
                long windowUs = load.ExitDurationUs;

                ClusterFlipSchedule exitSchedule = ResolveSchedule(
                    baseCount,
                    data.ExitCharUs,
                    data.ExitStaggerUs,
                    windowUs);

                long charUs = exitSchedule.CharUs;
                long staggerUs = exitSchedule.StaggerUs;
                double angleSign = data.ExitMirrorAngles ? -1.0 : 1.0;

                double tokenMaxOpacity = 0.0;
                bool anyVisibleCluster = false;

                for (int c = 0; c < clusters.Length; c++)
                {
                    var cluster = clusters[c];
                    if (cluster.Geometry.InkBounds is null || !cluster.Geometry.CanTransformIndependently)
                        continue;

                    anyVisibleCluster = true;
                    long startUs = ResolveClusterStartUs(
                        tokens,
                        geometries,
                        token.BindingId,
                        i,
                        c,
                        cluster,
                        metrics,
                        staggerUs,
                        data.ExitRtl);

                    if (exitElapsedUs < startUs)
                    {
                        tokenMaxOpacity = 1.0;
                        continue;
                    }

                    if (exitElapsedUs >= startUs + charUs)
                    {
                        // 若同词元内仍有未退场字簇在渲染，则将已退场字簇维持在侧立收束态
                        Point2 donePivot = ResolvePivot(cluster.Geometry, data.AnchorMode);
                        output.AppendTransform(
                            cluster.Target,
                            BuildFlipTransform(
                                donePivot,
                                angleSign * data.RotateXDeg,
                                angleSign * data.RotateYDeg,
                                angleSign * data.RotateZDeg,
                                Math.Min(data.EdgeScale, 0.14),
                                1.0));
                        continue;
                    }

                    double rawT = Math.Clamp((exitElapsedUs - startUs) / (double)charUs, 0.0, 1.0);
                    double motion = data.ExitCurve.Evaluate(rawT);
                    double fade = Math.Clamp(data.ExitOpacityCurve.Evaluate(rawT), 0.0, 1.0);
                    double alpha = Math.Clamp(1.0 - fade, 0.0, 1.0);
                    if (alpha > tokenMaxOpacity)
                        tokenMaxOpacity = alpha;

                    Point2 pivot = ResolvePivot(cluster.Geometry, data.AnchorMode);
                    if (Math.Abs(motion) > 0.0005 || Math.Abs(data.EdgeScale - 1.0) > 0.0005)
                    {
                        output.AppendTransform(
                            cluster.Target,
                            BuildFlipTransform(
                                pivot,
                                angleSign * data.RotateXDeg,
                                angleSign * data.RotateYDeg,
                                angleSign * data.RotateZDeg,
                                data.EdgeScale,
                                motion));
                    }
                }

                if (!anyVisibleCluster || tokenMaxOpacity <= 0.002)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                }
                else if (tokenMaxOpacity < 0.998)
                {
                    output.MultiplyOpacity(token.WithRuby, tokenMaxOpacity);
                }
                continue;
            }

            // 2. 入场阶段：行显现起逐字簇 3D 翻平归位并淡入
            long revealUs = presLoad is not null
                ? presLoad.RevealTimeUs
                : (data.LineStarts.ContainsKey(token.LineId) ? data.LineStarts[token.LineId] : 0L);

            long activeSpan = presLoad?.HideTimeUs is { } lineHideUs && lineHideUs > revealUs
                ? lineHideUs - revealUs
                : 0L;

            ClusterFlipSchedule enterSchedule = ResolveSchedule(
                baseCount,
                data.EnterCharUs,
                data.EnterStaggerUs,
                activeSpan);

            long enterCharUs = enterSchedule.CharUs;
            long enterStaggerUs = enterSchedule.StaggerUs;
            long enterElapsedUs = frame.TimeUs - revealUs;

            double enterTokenMaxOpacity = 0.0;
            bool anyEnterVisible = false;

            for (int c = 0; c < clusters.Length; c++)
            {
                var cluster = clusters[c];
                if (cluster.Geometry.InkBounds is null || !cluster.Geometry.CanTransformIndependently)
                    continue;

                anyEnterVisible = true;
                long startUs = ResolveClusterStartUs(
                    tokens,
                    geometries,
                    token.BindingId,
                    i,
                    c,
                    cluster,
                    metrics,
                    enterStaggerUs,
                    data.EnterRtl);

                if (enterElapsedUs < startUs)
                {
                    // 等待入场的字簇保持侧立收束态（多字词元内部分字簇先翻入时不露馅）
                    Point2 waitPivot = ResolvePivot(cluster.Geometry, data.AnchorMode);
                    output.AppendTransform(
                        cluster.Target,
                        BuildFlipTransform(
                            waitPivot,
                            data.RotateXDeg,
                            data.RotateYDeg,
                            data.RotateZDeg,
                            Math.Min(data.EdgeScale, 0.14),
                            1.0));
                    continue;
                }

                if (enterElapsedUs >= startUs + enterCharUs)
                {
                    enterTokenMaxOpacity = 1.0;
                    continue;
                }

                double rawT = Math.Clamp((enterElapsedUs - startUs) / (double)enterCharUs, 0.0, 1.0);
                double progress = data.EnterCurve.Evaluate(rawT);
                double remain = 1.0 - progress;
                double alpha = Math.Clamp(data.EnterOpacityCurve.Evaluate(rawT), 0.0, 1.0);
                if (alpha > enterTokenMaxOpacity)
                    enterTokenMaxOpacity = alpha;

                Point2 pivot = ResolvePivot(cluster.Geometry, data.AnchorMode);
                if (Math.Abs(remain) > 0.0005 || Math.Abs(data.EdgeScale - 1.0) > 0.0005)
                {
                    output.AppendTransform(
                        cluster.Target,
                        BuildFlipTransform(
                            pivot,
                            data.RotateXDeg,
                            data.RotateYDeg,
                            data.RotateZDeg,
                            data.EdgeScale,
                            remain));
                }
            }

            if (anyEnterVisible)
            {
                if (enterTokenMaxOpacity <= 0.002)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                }
                else if (enterTokenMaxOpacity < 0.998)
                {
                    output.MultiplyOpacity(token.WithRuby, enterTokenMaxOpacity);
                }
            }
        }
    }

    private static ClusterLineMetrics ComputeLineMetrics(
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        BindingId bindingId)
    {
        int count = 0;
        double minX = 0.0;
        double maxX = 0.0;

        for (int t = 0; t < tokens.Length; t++)
        {
            if (tokens[t].BindingId != bindingId)
                continue;

            var geom = FindGeometry(geometries, tokens[t].WithRuby);
            if (geom is null)
                continue;

            var clusters = geom.Clusters;
            for (int c = 0; c < clusters.Length; c++)
            {
                var cl = clusters[c];
                if (cl.Target.RubyId is not null || cl.Geometry.InkBounds is null || !cl.Geometry.CanTransformIndependently)
                    continue;

                double wx = cl.Geometry.BaseWorldMatrix.Map(cl.Geometry.AdvanceBounds.Center).X;
                if (count == 0)
                {
                    minX = wx;
                    maxX = wx;
                }
                else
                {
                    if (wx < minX) minX = wx;
                    if (wx > maxX) maxX = wx;
                }
                count++;
            }
        }

        return new ClusterLineMetrics(count, minX, maxX);
    }

    private static long ResolveClusterStartUs(
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        BindingId bindingId,
        int tokenIndex,
        int clusterIndex,
        TextClusterGeometrySample cluster,
        ClusterLineMetrics metrics,
        long staggerUs,
        bool rtl)
    {
        if (staggerUs <= 0L || metrics.BaseCount <= 1)
            return 0L;

        double targetX = cluster.Geometry.BaseWorldMatrix.Map(cluster.Geometry.AdvanceBounds.Center).X;

        // 注音字簇按自身世界水平坐标连续映射到整行翻折波浪中，自然连贯且不拖长整行时序
        if (cluster.Target.RubyId is not null)
        {
            double spanX = metrics.MaxBaseX - metrics.MinBaseX;
            double normX = spanX > 1.0
                ? Math.Clamp((targetX - metrics.MinBaseX) / spanX, 0.0, 1.0)
                : 0.0;
            double wavePos = (rtl ? (1.0 - normX) : normX) * (metrics.BaseCount - 1);
            return (long)Math.Round(wavePos * staggerUs);
        }

        // 基础字簇按行内水平坐标严格排序，坐标接近时以帧内序号破平
        int rank = 0;
        for (int t = 0; t < tokens.Length; t++)
        {
            if (tokens[t].BindingId != bindingId)
                continue;

            var geom = FindGeometry(geometries, tokens[t].WithRuby);
            if (geom is null)
                continue;

            var clusters = geom.Clusters;
            for (int c = 0; c < clusters.Length; c++)
            {
                var other = clusters[c];
                if (other.Target.RubyId is not null || other.Geometry.InkBounds is null || !other.Geometry.CanTransformIndependently)
                    continue;
                if (t == tokenIndex && c == clusterIndex)
                    continue;

                double ox = other.Geometry.BaseWorldMatrix.Map(other.Geometry.AdvanceBounds.Center).X;
                if (ox < targetX - 0.5 || (Math.Abs(ox - targetX) <= 0.5 && (t < tokenIndex || (t == tokenIndex && c < clusterIndex))))
                {
                    rank++;
                }
            }
        }

        int orderIndex = rtl ? (metrics.BaseCount - 1 - rank) : rank;
        return Math.Max(0, orderIndex) * staggerUs;
    }

    private static ClusterFlipSchedule ResolveSchedule(int count, long charUs, long staggerUs, long maxWindowUs)
    {
        long safeCharUs = Math.Max(1L, charUs);
        long safeStaggerUs = Math.Max(0L, staggerUs);
        if (maxWindowUs <= 0L)
            return new ClusterFlipSchedule(safeCharUs, safeStaggerUs);

        long totalUs = safeCharUs + Math.Max(0, count - 1) * safeStaggerUs;
        if (totalUs <= maxWindowUs)
            return new ClusterFlipSchedule(safeCharUs, safeStaggerUs);

        double ratio = maxWindowUs / (double)totalUs;
        long scaledCharUs = Math.Max(1L, (long)Math.Floor(safeCharUs * ratio));
        long scaledStaggerUs = Math.Max(0L, (long)Math.Floor(safeStaggerUs * ratio));
        return new ClusterFlipSchedule(scaledCharUs, scaledStaggerUs);
    }

    private static Affine2 BuildFlipTransform(
        Point2 pivot,
        double rotateXDeg,
        double rotateYDeg,
        double rotateZDeg,
        double edgeScale,
        double factor)
    {
        const double degToRad = Math.PI / 180.0;
        double rx = rotateXDeg * factor * degToRad;
        double ry = rotateYDeg * factor * degToRad;
        double rz = rotateZDeg * factor * degToRad;

        double cosX = ClampCos(Math.Cos(rx), 0.05);
        double sinX = Math.Sin(rx);
        double cosY = ClampCos(Math.Cos(ry), 0.05);
        double sinY = Math.Sin(ry);
        double cosZ = Math.Cos(rz);
        double sinZ = Math.Sin(rz);

        double s = Math.Max(0.10, 1.0 + (edgeScale - 1.0) * factor);
        double a = s * (cosY * cosZ);
        double c = s * (-cosY * sinZ);
        double b = s * (sinZ * cosX + cosZ * sinY * sinX);
        double d = s * (cosZ * cosX - sinZ * sinY * sinX);

        double tx = pivot.X - (a * pivot.X + c * pivot.Y);
        double ty = pivot.Y - (b * pivot.X + d * pivot.Y);
        return new Affine2(a, b, c, d, tx, ty);
    }

    private static double ClampCos(double value, double minAbs)
    {
        if (Math.Abs(value) >= minAbs)
            return value;
        return value < 0.0 ? -minAbs : minAbs;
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

    private static TextLineLoad? FindLineLoad(ImmutableArray<TextLineLoad> loads, BindingId bindingId)
    {
        for (int i = 0; i < loads.Length; i++)
        {
            if (loads[i].Line.BindingId == bindingId)
                return loads[i];
        }
        return null;
    }
}
