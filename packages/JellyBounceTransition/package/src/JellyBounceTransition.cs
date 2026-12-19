using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct JellyOrder(int Rank, int Count);

public readonly record struct JellyWindow(long CharUs, long StaggerUs);

public sealed record JellyBounceData(
    bool EnterEnabled,
    long EnterDurationUs,
    long EnterStaggerUs,
    long ExitDurationUs,
    long ExitStaggerUs,
    double SquashStrength,
    double DropHeightPx,
    double WobbleCycles,
    double TopLag,
    ImmutableArray<GridWarp> WarpTable) : PreparedEffect;

public sealed class JellyBounceTransition : IPureKaraokeEffect<JellyBounceData>
{
    private const int GridCols = 10;
    private const int GridRows = 10;
    private const int SquashSteps = 24;   // -12 .. +12 => index 0 .. 24
    private const int HalfSquash = 12;
    private const int LagSteps = 4;       // -2 .. +2 => index 0 .. 4
    private const int HalfLag = 2;

    public JellyBounceData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        bool enterEnabled = p.GetBoolean("enterEnabled");
        long enterDurationUs = Math.Clamp(p.GetDuration("enterDuration"), 200_000L, 1_400_000L);
        long enterStaggerUs = Math.Clamp(p.GetDuration("enterStagger"), 0L, 200_000L);
        long exitDurationUs = Math.Clamp(p.GetDuration("exitDuration"), 150_000L, 1_200_000L);
        long exitStaggerUs = Math.Clamp(p.GetDuration("exitStagger"), 0L, 180_000L);
        double squashStrength = Math.Clamp(p.GetNumber("squashStrength"), 0.1, 0.72);
        double dropHeightPx = Math.Clamp(p.GetNumber("dropHeightPx"), 30.0, 280.0);
        double wobbleCycles = Math.Clamp(p.GetNumber("wobbleCycles"), 1.0, 4.0);
        double topLag = Math.Clamp(p.GetNumber("topLag"), 0.0, 1.0);

        double canvasScale = Math.Max(0.45, Math.Min(source.CanvasSize.X, source.CanvasSize.Y) / 720.0);
        double scaledDrop = dropHeightPx * canvasScale;

        // 覆盖字框、注音、描边、阴影与辉光的充裕局部域
        double left = -240.0 * canvasScale;
        double top = -300.0 * canvasScale;
        double right = 360.0 * canvasScale;
        double bottom = 180.0 * canvasScale;
        var domain = new Rect2(left, top, right, bottom);

        // 典型单字局部参考中心（用于让挤压鼓胀集中发生在字形本身，同时保持外围网格光滑正向）
        double xMid = 52.0 * canvasScale;
        double yMid = -40.0 * canvasScale;
        double yBase = 12.0 * canvasScale;
        double halfW = 72.0 * canvasScale;
        double halfH = 74.0 * canvasScale;

        int total = (SquashSteps + 1) * (LagSteps + 1);
        var builder = ImmutableArray.CreateBuilder<GridWarp>(total);

        for (int li = 0; li <= LagSteps; li++)
        {
            double lagNorm = (li - HalfLag) / (double)HalfLag; // -1 .. +1
            for (int si = 0; si <= SquashSteps; si++)
            {
                double squashNorm = (si - HalfSquash) / (double)HalfSquash; // -1 (拉长) .. +1 (压扁)
                double squash = squashNorm * squashStrength;
                double lag = lagNorm * topLag;

                var verts = ImmutableArray.CreateBuilder<Point2>((GridCols + 1) * (GridRows + 1));
                for (int r = 0; r <= GridRows; r++)
                {
                    double rv = r / (double)GridRows;
                    double y = top + (bottom - top) * rv;
                    // 上下相对基线的平滑响应权重：底部锚定，顶部形变显著
                    double topWeight = Math.Clamp((yBase - y) / (halfH * 1.85), -0.45, 1.35);
                    double smoothBand = Math.Exp(-Math.Pow((y - yMid) / (halfH * 1.75), 2.0));
                    double ny = Math.Tanh((y - yMid) / (halfH * 0.92));

                    // 垂直压缩 / 拉伸（squash > 0 压扁，squash < 0 拉长），夹取上限保持行顺序严格递增
                    double vyOffset = topWeight * squash * (halfH * 0.72) * (0.45 + 0.55 * smoothBand);
                    // 底部滞后梯形水平偏斜（让顶部微微拖后腿，产生 Q 弹果冻惯性）
                    double leanX = lag * topWeight * (halfW * 0.36) * smoothBand;

                    // 腹腰鼓胀因子：压扁时下腹外鼓、拉长时腰部收细
                    double bellyFactor = 1.0 + squash * 0.52 * (0.45 + 0.55 * (1.0 - ny * ny));
                    // 轻微上下梯形差，增加软糯形变质感
                    double taper = 1.0 - squash * 0.16 * (-ny);
                    double xScale = Math.Clamp(bellyFactor * taper, 0.58, 1.48);

                    for (int c = 0; c <= GridCols; c++)
                    {
                        double cu = c / (double)GridCols;
                        double x = left + (right - left) * cu;
                        double dxFromCenter = x - xMid;
                        double nx = Math.Tanh(dxFromCenter / (halfW * 1.25));

                        // 只在字形附近做非线性弹性鼓胀，远离字形处保持单调平稳过渡
                        double warpedDx = dxFromCenter + (xScale - 1.0) * (nx * halfW * 1.25);
                        double px = xMid + warpedDx + leanX;
                        double py = y + vyOffset;

                        // 保持靠近外边界处的网格严格不反转
                        if (r == 0) py = Math.Min(py, top + (bottom - top) * 0.04 + Math.Max(0.0, vyOffset * 0.45));
                        if (r == GridRows) py = Math.Max(py, bottom - (bottom - top) * 0.04);
                        verts.Add(new Point2(px, py));
                    }
                }

                // 强制修正极微小的行/列单调性保障正向非退化
                var raw = verts.MoveToImmutable();
                var safe = EnforceMonotonic(raw, GridCols, GridRows, canvasScale);
                builder.Add(new GridWarp(domain, GridCols, GridRows, safe));
            }
        }

        return new JellyBounceData(
            enterEnabled,
            enterDurationUs,
            enterStaggerUs,
            exitDurationUs,
            exitStaggerUs,
            squashStrength,
            scaledDrop,
            wobbleCycles,
            topLag,
            builder.MoveToImmutable());
    }

    public void Evaluate(in TextFrame frame, JellyBounceData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;
        var loads = frame.LineLoads;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            TokenGeometrySample? geometry = FindGeometry(geometries, token.WithRuby);
            if (geometry is null || !geometry.BaseGeometry.CanTransformIndependently)
                continue;

            TextLineLoad? load = FindLoad(loads, token.BindingId);
            JellyOrder order = ComputeOrder(tokens, geometries, token.BindingId, i);
            Rect2 adv = geometry.BaseGeometry.AdvanceBounds;
            Rect2 ext = geometry.FamilyGeometry.InkBounds ?? adv;
            double midX = adv.Center.X;
            double baseY = geometry.BaseGeometry.Baseline.Y;

            if (load is { Phase: TextLinePhase.ExitReplica })
            {
                long hideUs = load.HideTimeUs ?? frame.Indexes.Presentations.Get(token.BindingId)?.HideTimeUs ?? frame.TimeUs;
                long exitDur = load.ExitDurationUs > 0 ? load.ExitDurationUs : 1_400_000L;
                JellyWindow win = FitWindow(data.ExitDurationUs, data.ExitStaggerUs, order.Count, exitDur);
                long startUs = hideUs + order.Rank * win.StaggerUs;
                double rawU = Math.Clamp((frame.TimeUs - startUs) / (double)win.CharUs, 0.0, 1.0);

                if (rawU >= 1.0 - 1e-4)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                if (rawU <= 1e-4)
                    continue;

                double squashNorm;
                double lagNorm;
                double offsetY;
                double opacity = 1.0;

                if (rawU < 0.28)
                {
                    // 先蓄力下压变扁
                    double a = rawU / 0.28;
                    double press = Math.Sin(a * Math.PI * 0.5);
                    squashNorm = 0.92 * press;
                    lagNorm = (order.Rank % 2 == 0 ? 1.0 : -1.0) * 0.55 * press;
                    offsetY = 12.0 * press;
                }
                else
                {
                    // 拉长弹射飞起并渐隐
                    double b = (rawU - 0.28) / 0.72;
                    double launch = b * b;
                    squashNorm = 0.92 - 1.92 * Curves.EaseOut(Math.Min(1.0, b * 1.45));
                    lagNorm = (order.Rank % 2 == 0 ? -1.0 : 1.0) * 0.65 * Math.Sin(b * Math.PI);
                    offsetY = 12.0 * (1.0 - b) - data.DropHeightPx * 1.25 * launch;
                    opacity = Math.Clamp(1.0 - Math.Pow(Math.Clamp((b - 0.22) / 0.78, 0.0, 1.0), 1.6), 0.0, 1.0);
                }

                ApplyJellyDeform(output, token.WithRuby, data, adv, ext, midX, baseY, squashNorm, lagNorm, offsetY, opacity);
                continue;
            }

            if (!data.EnterEnabled)
                continue;

            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);
            long revealUs = pres?.RevealTimeUs ?? 0L;
            long visibleUs = pres?.HideTimeUs is { } h && h > revealUs ? h - revealUs : 1_800_000L;
            JellyWindow enterWin = FitWindow(data.EnterDurationUs, data.EnterStaggerUs, order.Count, Math.Max(300_000L, visibleUs));
            long enterStartUs = revealUs + order.Rank * enterWin.StaggerUs;

            if (frame.TimeUs < enterStartUs)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            double enterU = Math.Clamp((frame.TimeUs - enterStartUs) / (double)enterWin.CharUs, 0.0, 1.0);
            if (enterU >= 1.0 - 1e-4)
                continue;

            double enterSquash;
            double enterLag;
            double enterOffsetY;
            double enterOpacity;

            if (enterU < 0.26)
            {
                // 高空加速坠落 + 竖向拉长
                double a = enterU / 0.26;
                double fall = a * a;
                enterOffsetY = -data.DropHeightPx * (1.0 - fall);
                enterSquash = -0.82 * Math.Sin(a * Math.PI * 0.78);
                enterLag = (order.Rank % 2 == 0 ? 1.0 : -1.0) * 0.4 * (1.0 - a);
                enterOpacity = Math.Clamp(a * 2.2, 0.0, 1.0);
            }
            else
            {
                // 触底果冻回弹振荡（顶部相位滞后底部，弹性逐级收敛）
                double t = (enterU - 0.26) / 0.74;
                double damp = Math.Exp(-4.6 * t);
                double osc = Math.Cos(2.0 * Math.PI * data.WobbleCycles * t);
                double lagOsc = Math.Sin(2.0 * Math.PI * data.WobbleCycles * t - 0.4);
                enterSquash = damp * osc * 0.98;
                enterLag = damp * lagOsc * (order.Rank % 2 == 0 ? 0.95 : -0.95);
                // 第一次弹起的小跳弧
                double hop = Math.Abs(Math.Sin(Math.PI * Math.Min(1.0, t * 2.1))) * Math.Exp(-5.2 * t);
                enterOffsetY = -data.DropHeightPx * 0.16 * hop;
                enterOpacity = 1.0;
            }

            ApplyJellyDeform(output, token.WithRuby, data, adv, ext, midX, baseY, enterSquash, enterLag, enterOffsetY, enterOpacity);
        }
    }

    private static void ApplyJellyDeform(
        TextOutput output,
        TokenFamilyTarget target,
        JellyBounceData data,
        Rect2 adv,
        Rect2 ext,
        double midX,
        double baseY,
        double squashNorm,
        double lagNorm,
        double offsetY,
        double opacity)
    {
        double clampedSquash = Math.Clamp(squashNorm, -1.0, 1.0);
        double clampedLag = Math.Clamp(lagNorm, -1.0, 1.0);

        int si = Math.Clamp((int)Math.Round((clampedSquash + 1.0) * HalfSquash), 0, SquashSteps);
        int li = Math.Clamp((int)Math.Round((clampedLag + 1.0) * HalfLag), 0, LagSteps);
        GridWarp warp = data.WarpTable[li * (SquashSteps + 1) + si];
        Rect2 dom = warp.Domain;

        double pad = 20.0;
        bool insideDomain =
            Math.Min(ext.Left, adv.Left) > dom.Left + pad &&
            Math.Max(ext.Right, adv.Right) < dom.Right - pad &&
            Math.Min(ext.Top, adv.Top) > dom.Top + pad &&
            Math.Max(ext.Bottom, adv.Bottom) < dom.Bottom - pad;

        if (insideDomain && !warp.IsIdentity)
        {
            output.SetWarp(target, warp);
            if (Math.Abs(offsetY) > 0.05)
            {
                output.AppendTransform(target, Affine2.Translation(0.0, offsetY));
            }
        }
        else
        {
            // 若遇到极大字号超出预设域，平滑降级为底锚仿射挤压拉伸，避免 WarpOutsideDomain
            double sx = Math.Clamp(1.0 + clampedSquash * data.SquashStrength * 0.55, 0.55, 1.5);
            double sy = Math.Clamp(1.0 - clampedSquash * data.SquashStrength * 0.55, 0.55, 1.5);
            double tx = midX * (1.0 - sx);
            double ty = baseY * (1.0 - sy) + offsetY;
            output.AppendTransform(target, new Affine2(sx, 0.0, 0.0, sy, tx, ty));
        }

        if (opacity < 0.999)
        {
            output.MultiplyOpacity(target, Math.Clamp(opacity, 0.0, 1.0));
        }
    }

    private static ImmutableArray<Point2> EnforceMonotonic(ImmutableArray<Point2> src, int cols, int rows, double scale)
    {
        double minStep = Math.Max(1.0, 2.0 * scale);
        int count = src.Length;
        var buf = ImmutableArray.CreateBuilder<Point2>(count);
        for (int i = 0; i < count; i++)
        {
            buf.Add(src[i]);
        }

        int stride = cols + 1;
        for (int r = 0; r <= rows; r++)
        {
            for (int c = 1; c <= cols; c++)
            {
                int idx = r * stride + c;
                int prev = idx - 1;
                if (buf[idx].X <= buf[prev].X + minStep)
                {
                    buf[idx] = new Point2(buf[prev].X + minStep, buf[idx].Y);
                }
            }
        }

        for (int c = 0; c <= cols; c++)
        {
            for (int r = 1; r <= rows; r++)
            {
                int idx = r * stride + c;
                int prev = idx - stride;
                if (buf[idx].Y <= buf[prev].Y + minStep)
                {
                    buf[idx] = new Point2(buf[idx].X, buf[prev].Y + minStep);
                }
            }
        }

        return buf.MoveToImmutable();
    }

    private static JellyWindow FitWindow(long charUs, long staggerUs, int count, long budgetUs)
    {
        if (count <= 1)
            return new JellyWindow(Math.Max(80_000L, Math.Min(charUs, budgetUs)), 0L);

        long total = charUs + (count - 1) * staggerUs;
        if (total <= budgetUs)
            return new JellyWindow(charUs, staggerUs);

        double ratio = budgetUs / (double)Math.Max(1L, total);
        return new JellyWindow(
            Math.Max(60_000L, (long)Math.Floor(charUs * ratio)),
            Math.Max(0L, (long)Math.Floor(staggerUs * ratio)));
    }

    private static JellyOrder ComputeOrder(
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
        return new JellyOrder(rank, Math.Max(1, count));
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
