using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct SnapOrder(int Rank, int Count);

public readonly record struct SnapWindow(long CharUs, long StaggerUs);

public sealed record MagneticSnapData(
    bool EnterEnabled,
    long EnterDurationUs,
    long EnterStaggerUs,
    long ExitDurationUs,
    long ExitStaggerUs,
    double ScatterRadiusPx,
    double MaxTiltRad,
    double RubyLagRatio,
    double SnapOvershoot) : PreparedEffect;

public sealed class MagneticSnapTransition : IPureKaraokeEffect<MagneticSnapData>
{
    public MagneticSnapData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        double canvasScale = Math.Max(0.45, Math.Min(source.CanvasSize.X, source.CanvasSize.Y) / 720.0);

        return new MagneticSnapData(
            p.GetBoolean("enterEnabled"),
            Math.Clamp(p.GetDuration("enterDuration"), 180_000L, 1_400_000L),
            Math.Clamp(p.GetDuration("enterStagger"), 0L, 180_000L),
            Math.Clamp(p.GetDuration("exitDuration"), 150_000L, 1_200_000L),
            Math.Clamp(p.GetDuration("exitStagger"), 0L, 160_000L),
            Math.Clamp(p.GetNumber("scatterRadiusPx"), 30.0, 260.0) * canvasScale,
            Math.Clamp(p.GetNumber("maxTiltDeg"), 0.0, 75.0) * (Math.PI / 180.0),
            Math.Clamp(p.GetNumber("rubyLagRatio"), 0.0, 0.35),
            Math.Clamp(p.GetNumber("snapOvershoot"), 0.0, 2.4));
    }

    public void Evaluate(in TextFrame frame, MagneticSnapData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;
        var loads = frame.LineLoads;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            TokenGeometrySample? geometry = FindGeometry(geometries, token.WithRuby);
            if (geometry is null)
                continue;

            var clusters = geometry.Clusters;
            if (clusters.Length == 0)
                continue;

            TextLineLoad? load = FindLoad(loads, token.BindingId);
            SnapOrder order = ComputeOrder(tokens, geometries, token.BindingId, i);

            if (load is { Phase: TextLinePhase.ExitReplica })
            {
                long hideUs = load.HideTimeUs ?? frame.Indexes.Presentations.Get(token.BindingId)?.HideTimeUs ?? frame.TimeUs;
                long exitDur = load.ExitDurationUs > 0 ? load.ExitDurationUs : 1_400_000L;
                SnapWindow win = FitWindow(data.ExitDurationUs, data.ExitStaggerUs, order.Count, exitDur);
                long startUs = hideUs + order.Rank * win.StaggerUs;
                double rawU = Math.Clamp((frame.TimeUs - startUs) / (double)win.CharUs, 0.0, 1.0);

                if (rawU >= 1.0 - 1e-4)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                if (rawU <= 1e-4)
                    continue;

                double tokenFade = Math.Clamp(1.0 - Math.Pow(Math.Clamp((rawU - 0.18) / 0.82, 0.0, 1.0), 1.5), 0.0, 1.0);
                if (tokenFade < 0.999)
                {
                    output.MultiplyOpacity(token.WithRuby, tokenFade);
                }

                for (int c = 0; c < clusters.Length; c++)
                {
                    var cluster = clusters[c];
                    if (!cluster.Geometry.CanTransformIndependently)
                        continue;

                    bool isRuby = cluster.Target.RubyId.HasValue;
                    double cu = isRuby ? Math.Clamp(rawU * 1.15, 0.0, 1.0) : rawU;
                    // 先微弱向内蓄力拉紧，再被反向磁力弹散漂离
                    double pull = EaseInBack(cu, data.SnapOvershoot * 0.55);
                    ulong seed = (ulong)((order.Rank + 1) * 131 + (c + 1) * 17 + (isRuby ? 73 : 0));
                    ApplyClusterScatter(output, frame.Random, cluster, seed, isRuby, data, pull, 1.0 - 0.24 * cu);
                }
                continue;
            }

            if (!data.EnterEnabled)
                continue;

            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);
            long revealUs = pres?.RevealTimeUs ?? 0L;
            long visibleUs = pres?.HideTimeUs is { } h && h > revealUs ? h - revealUs : 1_800_000L;
            SnapWindow enterWin = FitWindow(data.EnterDurationUs, data.EnterStaggerUs, order.Count, Math.Max(300_000L, visibleUs));
            long enterStartUs = revealUs + order.Rank * enterWin.StaggerUs;

            if (frame.TimeUs < enterStartUs)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            double enterRawU = Math.Clamp((frame.TimeUs - enterStartUs) / (double)enterWin.CharUs, 0.0, 1.0);
            if (enterRawU >= 1.0 - 1e-4)
                continue;

            double enterFade = Math.Clamp(Curves.EaseOut(Math.Min(1.0, enterRawU * 2.6)), 0.0, 1.0);
            if (enterFade < 0.999)
            {
                output.MultiplyOpacity(token.WithRuby, enterFade);
            }

            for (int c = 0; c < clusters.Length; c++)
            {
                var cluster = clusters[c];
                if (!cluster.Geometry.CanTransformIndependently)
                    continue;

                bool isRuby = cluster.Target.RubyId.HasValue;
                double delay = isRuby ? data.RubyLagRatio : 0.0;
                double cu = Math.Clamp((enterRawU - delay) / Math.Max(0.15, 1.0 - delay), 0.0, 1.0);

                // 弹性磁吸归位：1（离散漂浮）-> 0（锐利精准对齐，带轻快过冲回稳）
                double snap = 1.0 - EaseOutElasticSnap(cu, data.SnapOvershoot);
                double scale = Math.Clamp(0.76 + 0.24 * Curves.EaseOut(cu), 0.2, 1.5);
                ulong seed = (ulong)((order.Rank + 1) * 97 + (c + 1) * 31 + (isRuby ? 53 : 0));
                ApplyClusterScatter(output, frame.Random, cluster, seed, isRuby, data, snap, scale);
            }
        }
    }

    private static void ApplyClusterScatter(
        TextOutput output,
        DeterministicRandom random,
        TextClusterGeometrySample cluster,
        ulong seed,
        bool isRuby,
        MagneticSnapData data,
        double amount,
        double scale)
    {
        if (Math.Abs(amount) < 0.0005 && Math.Abs(scale - 1.0) < 0.0005)
            return;

        double angle = random.GetUnitDouble("angle", seed) * Math.PI * 2.0;
        double distFactor = 0.48 + 0.52 * random.GetUnitDouble("dist", seed);
        double tiltSign = random.GetUnitDouble("tilt", seed) * 2.0 - 1.0;

        // 注音簇在上方有额外浮离距离，形成可爱的磁吸归巢节奏
        double radius = data.ScatterRadiusPx * distFactor * (isRuby ? 1.15 : 1.0);
        double dx = Math.Cos(angle) * radius * amount;
        double dy = (Math.Sin(angle) * radius * 0.72 + (isRuby ? -data.ScatterRadiusPx * 0.42 : 0.0)) * amount;
        double rot = tiltSign * data.MaxTiltRad * (isRuby ? 1.25 : 1.0) * amount;

        double safeScale = Math.Max(0.15, scale);
        double cosR = Math.Cos(rot) * safeScale;
        double sinR = Math.Sin(rot) * safeScale;
        Point2 mid = cluster.Geometry.AdvanceBounds.Center;

        double tx = mid.X - cosR * mid.X + sinR * mid.Y + dx;
        double ty = mid.Y - sinR * mid.X - cosR * mid.Y + dy;

        output.AppendTransform(cluster.Target, new Affine2(cosR, sinR, -sinR, cosR, tx, ty));
    }

    private static double EaseOutElasticSnap(double t, double overshoot)
    {
        if (t <= 0.0) return 0.0;
        if (t >= 1.0) return 1.0;
        double c1 = overshoot;
        double c3 = c1 + 1.0;
        double inv = t - 1.0;
        return 1.0 + c3 * inv * inv * inv + c1 * inv * inv;
    }

    private static double EaseInBack(double t, double overshoot)
    {
        if (t <= 0.0) return 0.0;
        if (t >= 1.0) return 1.0;
        double c1 = overshoot;
        double c3 = c1 + 1.0;
        return c3 * t * t * t - c1 * t * t;
    }

    private static SnapWindow FitWindow(long charUs, long staggerUs, int count, long budgetUs)
    {
        if (count <= 1)
            return new SnapWindow(Math.Max(80_000L, Math.Min(charUs, budgetUs)), 0L);

        long total = charUs + (count - 1) * staggerUs;
        if (total <= budgetUs)
            return new SnapWindow(charUs, staggerUs);

        double ratio = budgetUs / (double)Math.Max(1L, total);
        return new SnapWindow(
            Math.Max(60_000L, (long)Math.Floor(charUs * ratio)),
            Math.Max(0L, (long)Math.Floor(staggerUs * ratio)));
    }

    private static SnapOrder ComputeOrder(
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        BindingId bindingId,
        int selfIndex)
    {
        double selfX = GetTokenCenterX(geometries, tokens[selfIndex].WithRuby);
        int count = 0;
        int rank = 0;
        for (int j = 0; j < tokens.Length; j++)
        {
            if (tokens[j].BindingId != bindingId)
                continue;
            count++;
            if (j == selfIndex)
                continue;
            double otherX = GetTokenCenterX(geometries, tokens[j].WithRuby);
            if (otherX < selfX - 0.5 || (Math.Abs(otherX - selfX) <= 0.5 && j < selfIndex))
            {
                rank++;
            }
        }
        return new SnapOrder(rank, Math.Max(1, count));
    }

    private static double GetTokenCenterX(ImmutableArray<TokenGeometrySample> geometries, TokenFamilyTarget target)
    {
        for (int g = 0; g < geometries.Length; g++)
        {
            if (geometries[g].WithRuby == target)
                return geometries[g].BaseGeometry.AdvanceBounds.Center.X;
        }
        return 0.0;
    }

    private static TokenGeometrySample? FindGeometry(ImmutableArray<TokenGeometrySample> geometries, TokenFamilyTarget target)
    {
        for (int g = 0; g < geometries.Length; g++)
        {
            if (geometries[g].WithRuby == target)
                return geometries[g];
        }
        return null;
    }

    private static TextLineLoad? FindLoad(ImmutableArray<TextLineLoad> loads, BindingId bindingId)
    {
        for (int l = 0; l < loads.Length; l++)
        {
            if (loads[l].Line.BindingId == bindingId)
                return loads[l];
        }
        return null;
    }
}
