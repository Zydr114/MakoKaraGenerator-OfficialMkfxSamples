using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct RubySegmentSpan(int Utf16Start, int Utf16End, TimeRange? TimeRange);

public sealed record SpiderThreadUnbindData(
    ColorRgba ThreadColor,
    ColorRgba AccentColor,
    double ThreadOpacity,
    double DropDistancePx,
    double LiftScale,
    double ExitBlurPx,
    bool EnableGlow,
    bool EnableWipe,
    WipeValue SoftWipe,
    ImmutableDictionary<TokenId, ulong> TokenSeeds,
    ImmutableDictionary<RubyId, ImmutableArray<RubySegmentSpan>> RubySegments,
    ImmutableArray<GlowValue> GlowTable,
    ImmutableArray<GraphBindingValue> BlurTable) : PreparedEffect;

public sealed class SpiderThreadUnbind : IPureKaraokeEffect<SpiderThreadUnbindData>, IPureVisualEffect<SpiderThreadUnbindData>
{
    private const int TableSteps = 32;
    private const double EnterCharUs = 340_000.0;
    private const double EnterStaggerUs = 52_000.0;
    private const double SnapDurationUs = 560_000.0;

    private static readonly OutputId ThreadsOut = new("threads");
    private static readonly OutputId KnotsOut = new("knots");

    private readonly record struct LineOrder(int Rank, int Count);

    private readonly record struct SliceTiming(bool HasTiming, long StartUs, long EndUs);

    public SpiderThreadUnbindData Declare(DeclareContext source)
    {
        ColorRgba threadColor = source.Parameters.GetColor("threadColor");
        ColorRgba accentColor = source.Parameters.GetColor("accentColor");
        double threadOpacity = Math.Clamp(source.Parameters.GetNumber("threadOpacity"), 0.0, 1.0);
        double dropDistancePx = Math.Clamp(source.Parameters.GetNumber("dropDistancePx"), 0.0, 60.0);
        double liftScale = Math.Clamp(source.Parameters.GetNumber("liftScale"), 1.0, 1.15);
        double exitBlurPx = Math.Clamp(source.Parameters.GetNumber("exitBlurPx"), 0.0, 14.0);
        bool enableGlow = source.Parameters.GetBoolean("enableGlow");
        bool enableWipe = source.Parameters.GetBoolean("enableWipe");

        // 1. 预建确定性随机种子表
        var seedBuilder = ImmutableDictionary.CreateBuilder<TokenId, ulong>();
        var srcTokens = source.Content.Tokens;
        for (int i = 0; i < srcTokens.Length; i++)
        {
            var tokenId = srcTokens[i].Id;
            if (!seedBuilder.ContainsKey(tokenId))
            {
                seedBuilder.Add(tokenId, (ulong)(i + 1));
            }
        }

        // 2. 预建 Ruby 分段表（支持分段与未分段注音精细同步）
        var rubyBuilder = ImmutableDictionary.CreateBuilder<RubyId, ImmutableArray<RubySegmentSpan>>();
        var srcRubies = source.Content.Ruby;
        for (int i = 0; i < srcRubies.Length; i++)
        {
            var ruby = srcRubies[i];
            if (rubyBuilder.ContainsKey(ruby.Id))
                continue;

            var segs = ruby.Segments;
            var spanBuilder = ImmutableArray.CreateBuilder<RubySegmentSpan>(segs.Length);
            int utf16Pos = 0;
            for (int s = 0; s < segs.Length; s++)
            {
                int len = segs[s].Text.Length;
                spanBuilder.Add(new RubySegmentSpan(utf16Pos, utf16Pos + len, segs[s].TimeRange));
                utf16Pos += len;
            }
            rubyBuilder.Add(ruby.Id, spanBuilder.ToImmutable());
        }

        // 3. 预建零分配柔和辉光查找表（克制不瞎眼）
        var glowBuilder = ImmutableArray.CreateBuilder<GlowValue>(TableSteps + 1);
        for (int i = 0; i <= TableSteps; i++)
        {
            double norm = i / (double)TableSteps;
            double op = Math.Clamp(0.46 * accentColor.Alpha * norm, 0.0, 0.55);
            double blur = 4.5 + 5.5 * norm;
            double spread = 0.6 * norm;
            glowBuilder.Add(new GlowValue(accentColor, op, blur, spread));
        }

        // 4. 柔和羽化扫字值
        var wipeHighlight = new WipeHighlightValue(
            accentColor,
            widthRatio: 0.22,
            opacity: 0.36,
            blend: WipeHighlightBlend.Screen);
        var softWipe = new WipeValue(featherRatio: 0.24, highlight: wipeHighlight);

        // 5. 预建零分配局部高斯模糊图查找表（含全画布 fit 节点防止裁切同行其余字）
        GraphHandle blurGraph = source.Resources.GetGraph("token-blur");
        Rect2 canvasBounds = new(0.0, 0.0, source.CanvasSize.X, source.CanvasSize.Y);
        var fitTransform = new GraphTransformValues(
            [new("fit", new GraphTransformValue(Affine2.Identity, canvasBounds))]);

        var blurBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(TableSteps + 1);
        for (int i = 0; i <= TableSteps; i++)
        {
            double sigma = exitBlurPx * (i / (double)TableSteps);
            var p = new ParameterValues([new("blurSigmaPx", new ParameterValue.Number(sigma))]);
            blurBuilder.Add(new GraphBindingValue(blurGraph, p, GraphUniformValues.Empty, fitTransform));
        }

        return new SpiderThreadUnbindData(
            threadColor,
            accentColor,
            threadOpacity,
            dropDistancePx,
            liftScale,
            exitBlurPx,
            enableGlow,
            enableWipe,
            softWipe,
            seedBuilder.ToImmutable(),
            rubyBuilder.ToImmutable(),
            glowBuilder.MoveToImmutable(),
            blurBuilder.MoveToImmutable())
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(ThreadsOut, VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
                new VisualOutputDeclaration(KnotsOut, VisualPrimitiveKind.Dots, OverlayLayer.BehindText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, SpiderThreadUnbindData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var loads = frame.LineLoads;
        var geometries = frame.Geometry;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            int geomIdx = FindGeometry(geometries, token.WithRuby);
            if (geomIdx < 0)
                continue;

            var geom = geometries[geomIdx];
            bool canTransform = geom.BaseGeometry.CanTransformIndependently;
            TextLineLoad? load = FindLoad(loads, token.BindingId);
            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);
            bool isExitReplica = load is { Phase: TextLinePhase.ExitReplica };
            long revealUs = pres?.RevealTimeUs ?? 0L;

            if (!isExitReplica && pres is not null && frame.TimeUs < revealUs)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            if (data.EnableWipe)
            {
                output.SetWipe(token.WithRuby, data.SoftWipe);
            }

            LineOrder order = ComputeLineOrder(tokens, geometries, i, token.BindingId, geomIdx);
            ulong seed = data.TokenSeeds.ContainsKey(token.TokenId) ? data.TokenSeeds[token.TokenId] : (ulong)(i + 1);
            double rSign = frame.Random.GetUnitDouble("unbind_sign", seed) >= 0.5 ? 1.0 : -1.0;
            double rAmp = 0.78 + 0.44 * frame.Random.GetUnitDouble("unbind_amp", seed);

            // A. 退场阶段：解丝向夜空轻盈升起 + 快速让出主阅读区防止与新句叠字
            if (isExitReplica && load is not null)
            {
                double exitDurUs = Math.Max(1.0, load.ExitDurationUs > 0 ? load.ExitDurationUs : 950_000.0);
                long hideUs = load.HideTimeUs ?? pres?.HideTimeUs ?? frame.TimeUs;
                double elapsedExitUs = Math.Max(0.0, frame.TimeUs - hideUs);

                double staggerUs = 32_000.0;
                double charExitUs = Math.Max(180_000.0, exitDurUs * 0.56);
                double totalExitUs = Math.Max(1.0, (order.Count - 1) * staggerUs + charExitUs);
                if (totalExitUs > exitDurUs)
                {
                    double ratio = exitDurUs / totalExitUs;
                    staggerUs *= ratio;
                    charExitUs = Math.Max(1.0, charExitUs * ratio);
                }

                double localExitU = (elapsedExitUs - order.Rank * staggerUs) / charExitUs;
                if (localExitU <= 0.0)
                    continue;

                if (localExitU >= 1.0)
                {
                    // 已完全退场的字必须持续写 0 透明，防止闪现
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                double u = Math.Clamp(localExitU, 0.0, 1.0);
                double riseEase = Curves.EaseOut(u);
                double alpha = Math.Clamp(Math.Pow(1.0 - u, 1.85), 0.0, 1.0);
                output.MultiplyOpacity(token.WithRuby, alpha);

                if (canTransform)
                {
                    Point2 pivot = geom.BaseGeometry.AdvanceBounds.Center;
                    double dy = -(56.0 + 18.0 * rAmp) * riseEase;
                    double dx = rSign * (8.0 + 8.0 * rAmp) * (u * u);
                    double rot = rSign * (0.042 * rAmp) * riseEase;
                    double scale = Math.Max(0.2, 1.0 - 0.12 * riseEase);
                    output.AppendTransform(token.WithRuby, BuildPivotTransform(pivot, dx, dy, scale, rot));
                }

                if (data.ExitBlurPx > 0.05)
                {
                    int blurIdx = (int)Math.Round(Math.Clamp(Math.Pow(u, 1.15), 0.0, 1.0) * TableSteps);
                    if (blurIdx > 0)
                    {
                        output.BindGraph(token.WithRuby, data.BlurTable[Math.Clamp(blurIdx, 0, TableSteps)]);
                    }
                }
                continue;
            }

            // B. 入场阶段：提线自上方轻缓垂落至基线 + 轻微阻尼悬摆
            double dxTotal = 0.0;
            double dyTotal = 0.0;
            double scaleTotal = 1.0;
            double rotTotal = 0.0;

            if (pres is not null)
            {
                double effStaggerUs = EnterStaggerUs;
                double effCharUs = EnterCharUs;
                if (pres.HideTimeUs is { } hideUs && hideUs > revealUs)
                {
                    double availUs = Math.Max(1.0, (hideUs - revealUs) * 0.68);
                    double totalEnterUs = Math.Max(1.0, (order.Count - 1) * effStaggerUs + effCharUs);
                    if (totalEnterUs > availUs)
                    {
                        double ratio = availUs / totalEnterUs;
                        effStaggerUs *= ratio;
                        effCharUs = Math.Max(1.0, effCharUs * ratio);
                    }
                }

                double enterRaw = (frame.TimeUs - revealUs - order.Rank * effStaggerUs) / effCharUs;
                if (enterRaw <= 0.0)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                if (enterRaw < 1.0)
                {
                    double u = Math.Clamp(enterRaw, 0.0, 1.0);
                    double ease = Curves.EaseOut(u);
                    double alpha = Math.Clamp(Math.Pow(u, 0.72), 0.0, 1.0);
                    output.MultiplyOpacity(token.WithRuby, alpha);

                    // 垂落阻尼：由上方轻落，末尾带极克制余摆
                    double settleSwing = Math.Sin(u * Math.PI * 1.5) * (1.0 - u) * (1.0 - u);
                    dyTotal += -data.DropDistancePx * (1.0 - ease) + 2.2 * settleSwing;
                    rotTotal += rSign * 0.022 * settleSwing;
                }
            }

            // C. 演唱解缚阶段：极微幅绷紧 -> 断丝轻盈上抬 + 克制柔光
            double glowNorm = 0.0;
            if (token.Performance.IsCurrent && token.Performance.Progress is { } progRaw)
            {
                double p = Math.Clamp(progRaw, 0.0, 1.0);
                // 前 12% 极轻拉紧，随后迅速解缚舒展并轻盈呼吸
                double taut = p < 0.14 ? Math.Sin((p / 0.14) * Math.PI) : 0.0;
                double unbindEnv = Math.Sin(Math.Pow(p, 0.72) * Math.PI);
                dyTotal += 1.4 * taut - 4.2 * unbindEnv;
                scaleTotal *= 1.0 + (data.LiftScale - 1.0) * unbindEnv;
                rotTotal += -rSign * 0.012 * unbindEnv;
                glowNorm = unbindEnv;
            }
            else if (token.Performance.IsSung && token.Performance.TimeRange is { } sungRange)
            {
                // 唱完后 280ms 平滑落回静谧基线
                double afterUs = frame.TimeUs - sungRange.EndUs;
                if (afterUs >= 0.0 && afterUs < 280_000.0)
                {
                    double decay = 1.0 - Curves.EaseOut(afterUs / 280_000.0);
                    dyTotal += -1.5 * decay;
                    glowNorm = 0.25 * decay;
                }
            }

            if (canTransform && (Math.Abs(dxTotal) > 0.01 || Math.Abs(dyTotal) > 0.01 || Math.Abs(scaleTotal - 1.0) > 0.0005 || Math.Abs(rotTotal) > 0.0005))
            {
                Point2 pivot = geom.BaseGeometry.AdvanceBounds.Center;
                output.AppendTransform(token.WithRuby, BuildPivotTransform(pivot, dxTotal, dyTotal, scaleTotal, rotTotal));
            }

            if (data.EnableGlow && glowNorm > 0.02)
            {
                int glowIdx = (int)Math.Round(Math.Clamp(glowNorm, 0.0, 1.0) * TableSteps);
                if (glowIdx > 0)
                {
                    output.SetGlow(token.WithRuby, TextState.Sung, data.GlowTable[Math.Clamp(glowIdx, 0, TableSteps)]);
                }
            }

            // D. Ruby 分段 / 未分段注音字簇精细跟随
            EvaluateRubyClusters(frame.TimeUs, token, geom, data, output);
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, SpiderThreadUnbindData data, VisualOutput output)
    {
        if (data.ThreadOpacity <= 0.005)
        {
            output.DrawSegments(ThreadsOut, ImmutableArray<Segment>.Empty, OverlayLayer.BehindText);
            output.DrawDots(KnotsOut, ImmutableArray<Dot>.Empty, OverlayLayer.BehindText);
            return;
        }

        var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
        var geoms = frame.FinalGeometry.Tokens;

        var segs = ImmutableArray.CreateBuilder<Segment>();
        var dots = ImmutableArray.CreateBuilder<Dot>();

        // 遍历每个字绘制 BehindText 蛛丝提线与断丝解缚丝缕
        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            int geomIdx = FindGeometry(geoms, token.WithRuby);
            if (geomIdx < 0)
                continue;

            var geom = geoms[geomIdx];
            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);
            long revealUs = pres?.RevealTimeUs ?? 0L;
            bool isExitReplica = pres?.HideTimeUs is { } presHideUs && frame.TimeUs >= presHideUs;

            if (!isExitReplica && pres is not null && frame.TimeUs < revealUs)
                continue;

            ulong seed = data.TokenSeeds.ContainsKey(token.TokenId) ? data.TokenSeeds[token.TokenId] : (ulong)(i + 1);
            double rLean = (frame.Random.GetUnitDouble("thread_lean", seed) - 0.5) * 26.0;
            double rLen = 115.0 + 75.0 * frame.Random.GetUnitDouble("thread_len", seed);
            double rSnapDir = frame.Random.GetUnitDouble("thread_dir", seed) >= 0.5 ? 1.0 : -1.0;

            Point2 anchor = ComputeTopAnchor(geom);

            // 退场阶段：仅在前 40% 保留一丝向夜空淡散的极细银丝
            if (isExitReplica && pres?.HideTimeUs is { } hideTimeUs)
            {
                double exitP = Math.Clamp((frame.TimeUs - hideTimeUs) / 950_000.0, 0.0, 1.0);
                if (exitP < 0.42)
                {
                    double fade = (1.0 - exitP / 0.42) * data.ThreadOpacity * 0.55;
                    Point2 p0 = new(anchor.X, anchor.Y - 4.0);
                    Point2 p1 = new(anchor.X + rSnapDir * (14.0 + 24.0 * exitP), anchor.Y - (34.0 + 46.0 * exitP));
                    segs.Add(new Segment(p0, p1, 1.15, WithAlpha(data.AccentColor, fade)));
                }
                continue;
            }

            // 计算入场淡入因子
            double enterFade = 1.0;
            if (pres is not null)
            {
                LineOrder order = ComputeLineOrder(tokens, geoms, i, token.BindingId, geomIdx);
                double effStaggerUs = EnterStaggerUs;
                double effCharUs = EnterCharUs;
                if (pres.HideTimeUs is { } hideUs && hideUs > revealUs)
                {
                    double availUs = Math.Max(1.0, (hideUs - revealUs) * 0.68);
                    double totalEnterUs = Math.Max(1.0, (order.Count - 1) * effStaggerUs + effCharUs);
                    if (totalEnterUs > availUs)
                    {
                        double ratio = availUs / totalEnterUs;
                        effStaggerUs *= ratio;
                        effCharUs = Math.Max(1.0, effCharUs * ratio);
                    }
                }
                double enterRaw = (frame.TimeUs - revealUs - order.Rank * effStaggerUs) / effCharUs;
                if (enterRaw <= 0.0)
                    continue;
                enterFade = Math.Clamp(enterRaw, 0.0, 1.0);
            }

            // 判定是否尚未起唱 / 正在断丝 / 已彻底解放
            bool hasStarted = token.Performance.IsCurrent || token.Performance.IsSung;
            long startUs = token.Performance.TimeRange?.StartUs ?? 0L;
            bool hasValidStart = token.Performance.TimeRange is not null;

            if (!hasStarted)
            {
                // 束缚态：从上方暗影渐隐垂落至字顶缘外侧的极细提线
                double sway = Math.Sin((frame.TimeUs / 1_000_000.0) * 1.45 + seed * 1.13) * 3.5;
                Point2 topEnd = new(anchor.X + rLean + sway, anchor.Y - rLen);
                double baseAlpha = data.ThreadOpacity * enterFade;

                AddGradientThread(segs, anchor, topEnd, 1.6, data.ThreadColor, baseAlpha);

                // 字顶外缘极小丝结微光点
                dots.Add(new Dot(anchor, 2.6, WithAlpha(data.ThreadColor, Math.Clamp(baseAlpha * 0.95, 0.0, 1.0))));
                dots.Add(new Dot(anchor, 1.3, WithAlpha(data.AccentColor, Math.Clamp(baseAlpha * 0.72, 0.0, 1.0))));

                // 与同行右侧下一个同样未唱的字在上方高处连一条轻盈横向蛛网悬丝（绝不遮挡字身）
                int nextIdx = FindNextUnsungNeighbor(tokens, geoms, i, token.BindingId, anchor.X);
                if (nextIdx >= 0)
                {
                    Point2 nextAnchor = ComputeTopAnchor(geoms[nextIdx]);
                    double spanX = nextAnchor.X - anchor.X;
                    if (spanX > 16.0 && spanX < 180.0)
                    {
                        double archH = 44.0 + 14.0 * ((seed % 3UL) / 2.0);
                        Point2 w0 = new(anchor.X + rLean * 0.32, anchor.Y - archH);
                        Point2 w2 = new(nextAnchor.X, nextAnchor.Y - archH * 0.92);
                        Point2 w1 = new(0.5 * (w0.X + w2.X), 0.5 * (w0.Y + w2.Y) + 10.0);
                        ColorRgba webCol = WithAlpha(data.ThreadColor, Math.Clamp(baseAlpha * 0.48, 0.0, 1.0));
                        segs.Add(new Segment(w0, w1, 1.15, webCol));
                        segs.Add(new Segment(w1, w2, 1.15, webCol));
                    }
                }
            }
            else if (hasValidStart)
            {
                // 起唱瞬间：断丝回弹 + 2 缕弯曲柔光丝屑向斜上方飘散
                double sinceSnapUs = frame.TimeUs - startUs;
                if (sinceSnapUs >= 0.0 && sinceSnapUs < SnapDurationUs)
                {
                    double u = Math.Clamp(sinceSnapUs / SnapDurationUs, 0.0, 1.0);
                    double ease = Curves.EaseOut(u);
                    double fade = Math.Clamp(1.0 - Math.Pow(u, 1.25), 0.0, 1.0);

                    // 1) 上半截断丝迅速向斜上方弹缩淡出
                    double gapUp = 10.0 + 54.0 * ease;
                    Point2 snapBottom = new(anchor.X + rSnapDir * 10.0 * ease, anchor.Y - gapUp);
                    Point2 snapTop = new(anchor.X + rLean + rSnapDir * 18.0 * ease, anchor.Y - rLen - 22.0 * ease);
                    ColorRgba snapCol = LerpColor(data.AccentColor, data.ThreadColor, Math.Min(1.0, u * 1.4), Math.Clamp(data.ThreadOpacity * fade * 1.05, 0.0, 1.0));
                    AddGradientThread(segs, snapBottom, snapTop, 1.45, snapCol, snapCol.Alpha);

                    // 2) 断口微光一闪即逝（柔和克制）
                    if (u < 0.48)
                    {
                        double sparkAlpha = Math.Clamp((1.0 - u / 0.48) * data.ThreadOpacity * 1.25, 0.0, 0.85);
                        Point2 sparkPos = new(anchor.X, anchor.Y - 6.0 - 12.0 * ease);
                        dots.Add(new Dot(sparkPos, 3.4 * (1.0 - 0.45 * u), WithAlpha(data.AccentColor, sparkAlpha)));
                    }

                    // 3) 2 缕弯曲轻盈丝屑随解缚气流斜升消散
                    for (int w = 0; w < 2; w++)
                    {
                        double side = w == 0 ? rSnapDir : -rSnapDir;
                        double driftX = side * (12.0 + 30.0 * ease + 8.0 * w);
                        double driftY = -(12.0 + (38.0 + 18.0 * w) * ease);
                        Point2 p0 = new(anchor.X + driftX * 0.35, anchor.Y - 4.0 + driftY * 0.35);
                        Point2 p1 = new(anchor.X + driftX * 0.72 + side * 6.0 * Math.Sin(u * Math.PI * 2.0), anchor.Y - 8.0 + driftY * 0.68);
                        Point2 p2 = new(anchor.X + driftX, anchor.Y - 12.0 + driftY);
                        ColorRgba wispCol = WithAlpha(data.AccentColor, Math.Clamp(data.ThreadOpacity * fade * 0.92, 0.0, 1.0));
                        segs.Add(new Segment(p0, p1, 1.35, wispCol));
                        segs.Add(new Segment(p1, p2, 1.0, WithAlpha(data.AccentColor, Math.Clamp(data.ThreadOpacity * fade * 0.50, 0.0, 1.0))));
                    }
                }
            }
        }

        output.DrawSegments(ThreadsOut, segs.Count == 0 ? ImmutableArray<Segment>.Empty : segs.ToImmutable(), OverlayLayer.BehindText);
        output.DrawDots(KnotsOut, dots.Count == 0 ? ImmutableArray<Dot>.Empty : dots.ToImmutable(), OverlayLayer.BehindText);
    }

    private static void EvaluateRubyClusters(
        long timeUs,
        FrameToken token,
        TokenGeometrySample geom,
        SpiderThreadUnbindData data,
        TextOutput output)
    {
        var clusters = geom.Clusters;
        if (clusters.Length == 0)
            return;

        TimeRange? baseRange = token.Performance.TimeRange;

        for (int c = 0; c < clusters.Length; c++)
        {
            var cluster = clusters[c];
            if (cluster.Target.RubyId is not { } rubyId)
                continue;
            if (!cluster.Geometry.CanTransformIndependently)
                continue;

            SliceTiming timing = ResolveRubyClusterTiming(clusters, c, rubyId, baseRange, data.RubySegments);
            if (!timing.HasTiming)
                continue;

            long durUs = Math.Max(1L, timing.EndUs - timing.StartUs);
            if (timeUs < timing.StartUs || timeUs > timing.EndUs)
                continue;

            double p = Math.Clamp((timeUs - timing.StartUs) / (double)durUs, 0.0, 1.0);
            double env = Math.Sin(p * Math.PI);
            if (env <= 0.01)
                continue;

            Point2 pivot = cluster.Geometry.AdvanceBounds.Center;
            double dy = -2.8 * env;
            double scale = 1.0 + 0.05 * env;
            output.AppendTransform(cluster.Target, BuildPivotTransform(pivot, 0.0, dy, scale, 0.0));
        }
    }

    private static SliceTiming ResolveRubyClusterTiming(
        ImmutableArray<TextClusterGeometrySample> clusters,
        int clusterIdx,
        RubyId rubyId,
        TimeRange? baseRange,
        ImmutableDictionary<RubyId, ImmutableArray<RubySegmentSpan>> rubySegments)
    {
        var cluster = clusters[clusterIdx];
        int segStartUtf16 = 0;
        int segEndUtf16 = int.MaxValue;
        TimeRange? segRange = baseRange;

        if (rubySegments.ContainsKey(rubyId))
        {
            var spans = rubySegments[rubyId];
            for (int s = 0; s < spans.Length; s++)
            {
                if (cluster.Utf16Start >= spans[s].Utf16Start && cluster.Utf16Start < spans[s].Utf16End)
                {
                    segStartUtf16 = spans[s].Utf16Start;
                    segEndUtf16 = spans[s].Utf16End;
                    if (spans[s].TimeRange is { } tr)
                    {
                        segRange = tr;
                    }
                    break;
                }
            }
        }

        if (segRange is not { } range)
            return new SliceTiming(false, 0L, 0L);

        // 对同一分段内的多个字簇按宽度占比做连续无重叠切片（兼容未分段注音）
        double totalWidth = 0.0;
        double beforeWidth = 0.0;
        double selfWidth = Math.Max(0.0, cluster.Geometry.AdvanceBounds.Width);
        int groupCount = 0;
        int selfOrdinal = 0;

        for (int i = 0; i < clusters.Length; i++)
        {
            var other = clusters[i];
            if (other.Target.RubyId != rubyId)
                continue;
            if (other.Utf16Start < segStartUtf16 || other.Utf16Start >= segEndUtf16)
                continue;

            double w = Math.Max(0.0, other.Geometry.AdvanceBounds.Width);
            if (i < clusterIdx)
            {
                beforeWidth += w;
                selfOrdinal++;
            }
            totalWidth += w;
            groupCount++;
        }

        if (groupCount <= 1)
            return new SliceTiming(true, range.StartUs, range.EndUs);

        double startRatio;
        double endRatio;
        if (totalWidth > 1e-3)
        {
            startRatio = beforeWidth / totalWidth;
            endRatio = (beforeWidth + selfWidth) / totalWidth;
        }
        else
        {
            startRatio = selfOrdinal / (double)groupCount;
            endRatio = (selfOrdinal + 1) / (double)groupCount;
        }

        long spanUs = Math.Max(1L, range.EndUs - range.StartUs);
        long sliceStart = range.StartUs + (long)Math.Round(spanUs * startRatio);
        long sliceEnd = Math.Max(sliceStart + 1L, range.StartUs + (long)Math.Round(spanUs * endRatio));
        return new SliceTiming(true, sliceStart, sliceEnd);
    }

    private static Point2 ComputeTopAnchor(TokenGeometrySample geom)
    {
        Rect2 baseRect = geom.BaseGeometry.InkBounds ?? geom.BaseGeometry.AdvanceBounds;
        Point2 baseTop = geom.BaseGeometry.MapPoint(new Point2(baseRect.Center.X, baseRect.Top));
        double minY = baseTop.Y;

        // 若存在 Ruby 注音，则将提线锚点抬高到注音顶缘之外，绝不遮挡注音
        var rubies = geom.Ruby;
        for (int r = 0; r < rubies.Length; r++)
        {
            Rect2 rRect = rubies[r].Geometry.InkBounds ?? rubies[r].Geometry.AdvanceBounds;
            Point2 rTop = rubies[r].Geometry.MapPoint(new Point2(rRect.Center.X, rRect.Top));
            if (rTop.Y < minY)
            {
                minY = rTop.Y;
            }
        }

        return new Point2(baseTop.X, minY - 6.0);
    }

    private static void AddGradientThread(
        ImmutableArray<Segment>.Builder segs,
        Point2 bottom,
        Point2 top,
        double width,
        ColorRgba color,
        double bottomAlpha)
    {
        if (bottomAlpha <= 0.005)
            return;

        const int pieces = 5;
        for (int k = 0; k < pieces; k++)
        {
            double t0 = k / (double)pieces;
            double t1 = (k + 1) / (double)pieces;
            Point2 p0 = new(bottom.X + (top.X - bottom.X) * t0, bottom.Y + (top.Y - bottom.Y) * t0);
            Point2 p1 = new(bottom.X + (top.X - bottom.X) * t1, bottom.Y + (top.Y - bottom.Y) * t1);
            double midFade = 1.0 - 0.5 * (t0 + t1);
            double alpha = Math.Clamp(bottomAlpha * Math.Pow(midFade, 1.25), 0.0, 1.0);
            if (alpha <= 0.005)
                continue;
            segs.Add(new Segment(p0, p1, Math.Max(0.85, width * (1.0 - 0.30 * t0)), WithAlpha(color, alpha)));
        }
    }

    private static int FindNextUnsungNeighbor(
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geoms,
        int currentIndex,
        BindingId bindingId,
        double currentX)
    {
        int bestGeomIdx = -1;
        double bestX = double.MaxValue;

        for (int j = 0; j < tokens.Length; j++)
        {
            if (j == currentIndex)
                continue;
            var other = tokens[j];
            if (other.BindingId != bindingId)
                continue;
            if (other.Performance.IsCurrent || other.Performance.IsSung)
                continue;

            int gIdx = FindGeometry(geoms, other.WithRuby);
            if (gIdx < 0)
                continue;

            Point2 otherAnchor = ComputeTopAnchor(geoms[gIdx]);
            if (otherAnchor.X > currentX + 1.0 && otherAnchor.X < bestX)
            {
                bestX = otherAnchor.X;
                bestGeomIdx = gIdx;
            }
        }

        return bestGeomIdx;
    }

    private static TextLineLoad? FindLoad(ImmutableArray<TextLineLoad> loads, BindingId bindingId)
    {
        for (int i = 0; i < loads.Length; i++)
        {
            if (loads[i].Line.BindingId == bindingId)
                return loads[i];
        }
        return null;
    }

    private static int FindGeometry(ImmutableArray<TokenGeometrySample> geometries, TokenFamilyTarget target)
    {
        for (int i = 0; i < geometries.Length; i++)
        {
            if (geometries[i].WithRuby == target)
                return i;
        }
        return -1;
    }

    private static LineOrder ComputeLineOrder(
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        int selfIndex,
        BindingId bindingId,
        int selfGeomIdx)
    {
        double selfX = geometries[selfGeomIdx].BaseGeometry.AdvanceBounds.Center.X;
        int rank = 0;
        int count = 0;

        for (int j = 0; j < tokens.Length; j++)
        {
            if (tokens[j].BindingId != bindingId)
                continue;

            int gIdx = FindGeometry(geometries, tokens[j].WithRuby);
            if (gIdx < 0)
                continue;

            count++;
            if (j == selfIndex)
                continue;

            double otherX = geometries[gIdx].BaseGeometry.AdvanceBounds.Center.X;
            if (otherX < selfX - 0.5 || (Math.Abs(otherX - selfX) <= 0.5 && j < selfIndex))
            {
                rank++;
            }
        }

        return new LineOrder(rank, Math.Max(1, count));
    }

    private static Affine2 BuildPivotTransform(Point2 pivot, double dx, double dy, double scale, double radians)
    {
        double s = Math.Max(0.05, scale);
        double cos = Math.Cos(radians) * s;
        double sin = Math.Sin(radians) * s;
        double tx = pivot.X + dx - (cos * pivot.X - sin * pivot.Y);
        double ty = pivot.Y + dy - (sin * pivot.X + cos * pivot.Y);
        return new Affine2(cos, sin, -sin, cos, tx, ty);
    }

    private static ColorRgba WithAlpha(ColorRgba color, double alpha)
    {
        return new ColorRgba(color.Red, color.Green, color.Blue, Math.Clamp(alpha, 0.0, 1.0));
    }

    private static ColorRgba LerpColor(ColorRgba a, ColorRgba b, double t, double alpha)
    {
        double u = Math.Clamp(t, 0.0, 1.0);
        return new ColorRgba(
            Math.Clamp(a.Red + (b.Red - a.Red) * u, 0.0, 1.0),
            Math.Clamp(a.Green + (b.Green - a.Green) * u, 0.0, 1.0),
            Math.Clamp(a.Blue + (b.Blue - a.Blue) * u, 0.0, 1.0),
            Math.Clamp(alpha, 0.0, 1.0));
    }
}
