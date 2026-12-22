using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct PwTokenOrder(int LtrIndex, int StepRank, int MaxStep, int Count);

public readonly record struct PwSchedule(long CharUs, long StaggerUs);

public sealed record PossibleWorldData(
    ImmutableArray<GraphBindingValue> EnterGraphTable,
    ImmutableArray<GraphBindingValue> ExitGraphTable,
    ImmutableArray<GlowValue> EnterGlowTable,
    ImmutableArray<GlowValue> ExitGlowTable,
    VectorHandle StarVector,
    SpriteHandle ShardSmall,
    SpriteHandle ShardMedium,
    SpriteHandle ShardLarge,
    long EnterCharUs,
    long EnterStaggerUs,
    int EnterOrder,
    double EnterLiftPx,
    long ExitCharUs,
    long ExitStaggerUs,
    int ExitOrder,
    double ExitDriftPx,
    double PrismSpreadPx,
    double RibbonOpacity,
    double FlareIntensity,
    int ShardsPerToken,
    double ShardSizePx,
    double CanvasScale,
    ColorRgba ColorA,
    ColorRgba ColorB,
    ColorRgba AccentColor,
    ImmutableDictionary<TokenId, ulong> TokenSeeds) : PreparedEffect;

/// <summary>
/// 世界线折光记忆出入场（混合零分配严格版）：
/// 入场时字句从色散柔焦中错峰凝聚显影，双色世界线折光弧掠过整行并绽放星棱高光与晶莹记忆碎片；
/// 演唱期间保持文字原位清晰零干扰；退场时字句错峰化作色散残像斜漂渐隐，
/// 伴随世界线光丝与晶莹菱形记忆残片缓缓升腾消散。
/// </summary>
public sealed class PossibleWorldTransition : IPureKaraokeEffect<PossibleWorldData>, IPureVisualEffect<PossibleWorldData>
{
    private const int OrderLtr = 0;
    private const int OrderCenter = 1;
    private const int OrderRtl = 2;

    private const int GraphSteps = 64;
    private const int GlowSteps = 32;

    private static readonly OutputId RibbonsOutId = new("world-ribbons");
    private static readonly OutputId FlaresOutId = new("prism-flares");
    private static readonly OutputId ShardsOutId = new("memory-shards");
    private static readonly OutputId MotesOutId = new("memory-motes");

    public PossibleWorldData Declare(DeclareContext source)
    {
        var p = source.Parameters;

        long enterCharUs = Math.Clamp(p.GetDuration("enterCharUs"), 120_000L, 1_800_000L);
        long enterStaggerUs = Math.Clamp(p.GetDuration("enterStaggerUs"), 0L, 350_000L);
        int enterOrder = ParseOrder(p.GetEnum("enterOrder"));
        double enterLiftPx = p.GetNumber("enterLiftPx");

        long exitCharUs = Math.Clamp(p.GetDuration("exitCharUs"), 150_000L, 1_750_000L);
        long exitStaggerUs = Math.Clamp(p.GetDuration("exitStaggerUs"), 0L, 300_000L);
        int exitOrder = ParseOrder(p.GetEnum("exitOrder"));
        double exitDriftPx = p.GetNumber("exitDriftPx");

        double prismSpreadPx = Math.Clamp(p.GetNumber("prismSpreadPx"), 0.0, 24.0);
        double ribbonOpacity = Math.Clamp(p.GetNumber("ribbonOpacity"), 0.0, 1.3);
        double flareIntensity = Math.Clamp(p.GetNumber("flareIntensity"), 0.0, 1.5);
        int shardsPerToken = (int)Math.Clamp(p.GetInteger("shardsPerToken"), 0, 24);
        double shardSizePx = p.GetNumber("shardSizePx");
        ColorRgba colorA = p.GetColor("colorA");
        ColorRgba colorB = p.GetColor("colorB");
        ColorRgba accentColor = p.GetColor("accentColor");

        double canvasScale = Math.Max(0.45, Math.Min(source.CanvasSize.X, source.CanvasSize.Y) / 720.0);

        var tokenSeeds = ImmutableDictionary.CreateBuilder<TokenId, ulong>();
        var srcTokens = source.Content.Tokens;
        for (int i = 0; i < srcTokens.Length; i++)
        {
            tokenSeeds[srcTokens[i].Id] = Hash64((ulong)(i + 1) * 0x9E3779B97F4A7C15UL);
        }

        // 预建全画布 fit 变换与 65 档入/退场折光散焦图绑定，防止局部绑图裁切同行其余字符且实现零每帧分配
        GraphHandle refractGraph = source.Resources.GetGraph("memory-refract");
        var fitTransform = new GraphTransformValues([
            new("fit", new GraphTransformValue(
                Affine2.Identity,
                new Rect2(0, 0, Math.Max(1.0, source.CanvasSize.X), Math.Max(1.0, source.CanvasSize.Y))))
        ]);

        var enterGraphBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(GraphSteps + 1);
        var exitGraphBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(GraphSteps + 1);
        double cleanSpread = CleanFloat(prismSpreadPx * canvasScale);

        for (int s = 0; s <= GraphSteps; s++)
        {
            double prog = s / (double)GraphSteps;

            var enterUniforms = new GraphUniformValues([
                new(("refract", "mode"), UniformValue.Float(-1.0)),
                new(("refract", "progress"), UniformValue.Float(prog)),
                new(("refract", "spreadPx"), UniformValue.Float(cleanSpread)),
                new(("refract", "colorA"), UniformValue.Color(colorA)),
                new(("refract", "colorB"), UniformValue.Color(colorB)),
                new(("refract", "accentColor"), UniformValue.Color(accentColor)),
            ]);
            enterGraphBuilder.Add(new GraphBindingValue(refractGraph, ParameterValues.Empty, enterUniforms, fitTransform));

            var exitUniforms = new GraphUniformValues([
                new(("refract", "mode"), UniformValue.Float(1.0)),
                new(("refract", "progress"), UniformValue.Float(prog)),
                new(("refract", "spreadPx"), UniformValue.Float(cleanSpread)),
                new(("refract", "colorA"), UniformValue.Color(colorA)),
                new(("refract", "colorB"), UniformValue.Color(colorB)),
                new(("refract", "accentColor"), UniformValue.Color(accentColor)),
            ]);
            exitGraphBuilder.Add(new GraphBindingValue(refractGraph, ParameterValues.Empty, exitUniforms, fitTransform));
        }

        // 预建 33 档入/退场柔和折光辉光表（峰值不透明度固定在表中，由 AddGlow 连续权重驱动平滑淡入淡出）
        var enterGlowBuilder = ImmutableArray.CreateBuilder<GlowValue>(GlowSteps + 1);
        var exitGlowBuilder = ImmutableArray.CreateBuilder<GlowValue>(GlowSteps + 1);
        for (int g = 0; g <= GlowSteps; g++)
        {
            double u = g / (double)GlowSteps;
            double env = Math.Sin(u * Math.PI);
            ColorRgba enterCol = LerpColor(colorA, accentColor, 0.35 + 0.35 * u);
            enterGlowBuilder.Add(new GlowValue(
                enterCol,
                Math.Clamp(0.72 * enterCol.Alpha, 0.0, 1.0),
                3.0 + 4.4 * (1.0 - Curves.EaseOut(u)),
                0.7 * env));

            ColorRgba exitCol = LerpColor(colorB, colorA, 0.40 * u);
            exitGlowBuilder.Add(new GlowValue(
                exitCol,
                Math.Clamp(0.75 * exitCol.Alpha, 0.0, 1.0),
                3.2 + 4.2 * Curves.EaseOut(u),
                0.8 * env));
        }

        return new PossibleWorldData(
            enterGraphBuilder.ToImmutable(),
            exitGraphBuilder.ToImmutable(),
            enterGlowBuilder.ToImmutable(),
            exitGlowBuilder.ToImmutable(),
            source.Resources.GetVector("prism-star"),
            source.Resources.GetSprite("memory-shard", "small"),
            source.Resources.GetSprite("memory-shard", "medium"),
            source.Resources.GetSprite("memory-shard", "large"),
            enterCharUs,
            enterStaggerUs,
            enterOrder,
            enterLiftPx,
            exitCharUs,
            exitStaggerUs,
            exitOrder,
            exitDriftPx,
            prismSpreadPx,
            ribbonOpacity,
            flareIntensity,
            shardsPerToken,
            shardSizePx,
            canvasScale,
            colorA,
            colorB,
            accentColor,
            tokenSeeds.ToImmutable())
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(RibbonsOutId, VisualPrimitiveKind.Segments, OverlayLayer.AboveText),
                new VisualOutputDeclaration(FlaresOutId, VisualPrimitiveKind.Paths, OverlayLayer.AboveText, VisualResourceKind.SvgVector),
                new VisualOutputDeclaration(ShardsOutId, VisualPrimitiveKind.Sprites, OverlayLayer.AboveText, VisualResourceKind.SvgAtlas),
                new VisualOutputDeclaration(MotesOutId, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, PossibleWorldData d, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var loads = frame.LineLoads;
        var geometries = frame.Geometry;
        long now = frame.TimeUs;
        double scale = d.CanvasScale;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            TextLineLoad? load = FindLineLoad(loads, token.BindingId);
            TokenGeometrySample? geom = FindTokenGeometry(geometries, token.WithRuby);
            if (geom is null)
                continue;

            bool canTransform = geom.BaseGeometry.CanTransformIndependently;
            Point2 pivot = geom.BaseGeometry.AdvanceBounds.Center;
            ulong seed = d.TokenSeeds.ContainsKey(token.TokenId)
                ? d.TokenSeeds[token.TokenId]
                : Hash64((ulong)(i + 1) * 0xBF58476D1CE4E5B9UL);

            double rDir = frame.Random.GetUnitDouble("pw-dir", seed);
            double rTilt = frame.Random.GetUnitDouble("pw-tilt", seed);

            if (load is { Phase: TextLinePhase.ExitReplica })
            {
                PwTokenOrder order = ComputeTokenOrder(tokens, geometries, token.BindingId, i, d.ExitOrder);
                long exitDurUs = Math.Max(150_000L, load.ExitDurationUs > 0L ? load.ExitDurationUs : 1_600_000L);
                PwSchedule sched = CompressSchedule(d.ExitCharUs, d.ExitStaggerUs, order.MaxStep, exitDurUs);

                SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);
                long hideUs = load.HideTimeUs ?? pres?.HideTimeUs ?? now;
                long elapsedUs = now - hideUs;
                long startUs = order.StepRank * sched.StaggerUs;
                double rawU = sched.CharUs > 0L
                    ? (elapsedUs - startUs) / (double)sched.CharUs
                    : load.ExitProgress;

                if (rawU <= 0.0)
                    continue;

                if (rawU >= 1.0)
                {
                    // 已退场完成必须持续写 0 透明度，避免重新闪现
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                double u = Math.Clamp(rawU, 0.0, 1.0);
                double motionEase = u * u * (3.0 - 2.0 * u);
                double fadeAlpha = Math.Clamp(Math.Pow(1.0 - u, 1.35), 0.0, 1.0);

                output.MultiplyOpacity(token.WithRuby, fadeAlpha);

                if (canTransform)
                {
                    double driftDist = d.ExitDriftPx * scale * motionEase;
                    double dx = driftDist * (0.42 + 0.36 * rDir);
                    double dy = -driftDist * (0.78 + 0.32 * (1.0 - rDir));
                    double s = Math.Max(0.2, 1.0 + 0.09 * motionEase);
                    double angle = (rTilt - 0.5) * 0.22 * motionEase;
                    output.AppendTransform(token.WithRuby, BuildPivotTransform(pivot, dx, dy, s, angle));
                }

                if (d.PrismSpreadPx > 0.1)
                {
                    double graphWeight = SmoothStep(0.0, 0.15, u);
                    if ((float)graphWeight > 0f)
                    {
                        int gIdx = Math.Clamp((int)Math.Round(Math.Pow(u, 0.85) * GraphSteps), 1, GraphSteps);
                        output.AppendGraph(token.WithRuby, d.ExitGraphTable[gIdx], graphWeight);
                    }
                }

                double exitGlowWeight = Math.Clamp(Math.Sin(u * Math.PI), 0.0, 1.0);
                if ((float)exitGlowWeight > 0f)
                {
                    int glowIdx = Math.Clamp((int)Math.Round(u * GlowSteps), 0, GlowSteps);
                    output.AddGlow(token.WithRuby, TextState.Both, d.ExitGlowTable[glowIdx], exitGlowWeight);
                }
                continue;
            }

            // 正常行：计算入场窗口（演唱中完全零干扰）
            SourcePresentationLoad? activePres = frame.Indexes.Presentations.Get(token.BindingId);
            long revealUs = activePres?.RevealTimeUs ?? 0L;
            long availableUs = activePres?.HideTimeUs is { } hUs && hUs > revealUs
                ? Math.Max(200_000L, hUs - revealUs)
                : 3_000_000L;

            PwTokenOrder enterOrd = ComputeTokenOrder(tokens, geometries, token.BindingId, i, d.EnterOrder);
            PwSchedule enterSched = CompressSchedule(d.EnterCharUs, d.EnterStaggerUs, enterOrd.MaxStep, (long)(availableUs * 0.78));

            long enterElapsed = now - revealUs;
            long tokenStart = enterOrd.StepRank * enterSched.StaggerUs;

            if (enterElapsed < tokenStart)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            if (enterElapsed >= tokenStart + enterSched.CharUs)
            {
                // 已完全就位：不施加任何变换、模糊或辉光，保持演唱阶段绝对清晰
                continue;
            }

            double enterU = Math.Clamp((enterElapsed - tokenStart) / (double)Math.Max(1L, enterSched.CharUs), 0.0, 1.0);
            double ease = Curves.EaseOut(enterU);
            double remain = 1.0 - ease;

            double opacity = Math.Clamp(Curves.EaseOut(Math.Clamp(enterU / 0.72, 0.0, 1.0)), 0.0, 1.0);
            output.MultiplyOpacity(token.WithRuby, opacity);

            if (canTransform)
            {
                double lift = d.EnterLiftPx * scale * remain;
                double sideShift = (enterOrd.LtrIndex - (enterOrd.Count - 1) * 0.5) * 3.8 * scale * remain;
                double s = Math.Max(0.25, 0.84 + 0.16 * ease);
                double angle = (rTilt - 0.5) * 0.16 * remain;
                output.AppendTransform(token.WithRuby, BuildPivotTransform(pivot, sideShift, lift, s, angle));
            }

            if (d.PrismSpreadPx > 0.1)
            {
                double graphWeight = SmoothStep(0.0, 0.15, remain);
                if ((float)graphWeight > 0f)
                {
                    int gIdx = Math.Clamp((int)Math.Round(Math.Pow(remain, 0.90) * GraphSteps), 1, GraphSteps);
                    output.AppendGraph(token.WithRuby, d.EnterGraphTable[gIdx], graphWeight);
                }
            }

            double enterGlowWeight = Math.Clamp(Math.Sin(enterU * Math.PI), 0.0, 1.0);
            if ((float)enterGlowWeight > 0f)
            {
                int glowIdx = Math.Clamp((int)Math.Round(enterU * GlowSteps), 0, GlowSteps);
                output.AddGlow(token.WithRuby, TextState.Both, d.EnterGlowTable[glowIdx], enterGlowWeight);
            }
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, PossibleWorldData d, VisualOutput output)
    {
        var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
        var tokenGeoms = frame.FinalGeometry.Tokens;
        var lineGeoms = frame.FinalGeometry.Lines;

        if (tokens.Length == 0 && lineGeoms.Length == 0)
        {
            EmitEmpty(output);
            return;
        }

        var ribbons = ImmutableArray.CreateBuilder<Segment>(256);
        var flares = ImmutableArray.CreateBuilder<VectorVisual>(48);
        var shards = ImmutableArray.CreateBuilder<AtlasSprite>(256);
        var motes = ImmutableArray.CreateBuilder<Dot>(192);

        long now = frame.TimeUs;
        double scale = d.CanvasScale;

        // 1. 整行级入场双色世界线折光弧（在行入场阶段掠过整句歌词，绚丽而不挡字）
        if (d.RibbonOpacity > 0.01)
        {
            for (int l = 0; l < lineGeoms.Length; l++)
            {
                var lg = lineGeoms[l];
                SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(lg.Target.BindingId);
                if (pres?.HideTimeUs is { } lineHideUs && now >= lineHideUs)
                    continue;

                long revealUs = pres?.RevealTimeUs ?? 0L;
                long lineTokenCount = CountTokensInBinding(tokens, lg.Target.BindingId);
                int maxSteps = d.EnterOrder == OrderCenter
                    ? (int)Math.Max(0, (lineTokenCount - 1) / 2)
                    : (int)Math.Max(0, lineTokenCount - 1);
                long totalEnterUs = Math.Max(360_000L, d.EnterCharUs + maxSteps * d.EnterStaggerUs + 140_000L);

                long elapsedUs = now - revealUs;
                if (elapsedUs < 0L || elapsedUs > totalEnterUs)
                    continue;

                double lineP = Math.Clamp(elapsedUs / (double)totalEnterUs, 0.0, 1.0);
                double env = Math.Sin(lineP * Math.PI);
                if (env <= 0.015)
                    continue;

                Rect2 adv = lg.BaseGeometry.AdvanceBounds;
                Point2 leftWorld = lg.BaseGeometry.MapPoint(new Point2(adv.Left - 38.0, adv.Center.Y));
                Point2 rightWorld = lg.BaseGeometry.MapPoint(new Point2(adv.Right + 38.0, adv.Center.Y));
                double spanX = rightWorld.X - leftWorld.X;
                double spanY = rightWorld.Y - leftWorld.Y;
                double lineLen = Math.Max(80.0, Math.Sqrt(spanX * spanX + spanY * spanY));
                double perpX = -spanY / lineLen;
                double perpY = spanX / lineLen;

                // 两条交织的世界线光弧：主弧暮霞暖金，辅弧晴空天青
                const int arcSteps = 28;
                double headT = Math.Clamp(lineP * 1.28, 0.0, 1.15);
                double tailT = Math.Clamp(headT - 0.62, -0.10, 1.0);

                for (int r = 0; r < 2; r++)
                {
                    ColorRgba ribCol = r == 0 ? d.ColorA : d.ColorB;
                    double phaseOff = r == 0 ? 0.0 : Math.PI;
                    double amp = (r == 0 ? 22.0 : 18.0) * scale;
                    double freq = r == 0 ? 1.85 : 2.25;

                    Point2 prevPt = new Point2(0.0, 0.0);
                    bool hasPrev = false;

                    for (int s = 0; s <= arcSteps; s++)
                    {
                        double frac = s / (double)arcSteps;
                        double u = tailT + (headT - tailT) * frac;
                        if (u < 0.0 || u > 1.0)
                        {
                            hasPrev = false;
                            continue;
                        }

                        double wave = Math.Sin(u * Math.PI * freq + phaseOff - lineP * 3.8) * amp * Math.Sin(u * Math.PI);
                        Point2 pt = new Point2(
                            leftWorld.X + spanX * u + perpX * wave,
                            leftWorld.Y + spanY * u + perpY * wave);

                        if (hasPrev)
                        {
                            double taper = Math.Sin(frac * Math.PI);
                            double alpha = Math.Clamp(env * taper * d.RibbonOpacity * ribCol.Alpha, 0.0, 1.0);
                            if (alpha > 0.012)
                            {
                                double coreW = Math.Max(0.7, (2.4 * taper + 0.5) * scale);
                                double glowW = coreW * 2.9;
                                ribbons.Add(new Segment(
                                    prevPt,
                                    pt,
                                    glowW,
                                    new ColorRgba(ribCol.Red, ribCol.Green, ribCol.Blue, Math.Clamp(alpha * 0.28, 0.0, 1.0))));
                                ColorRgba coreCol = LerpColor(ribCol, d.AccentColor, 0.55 * taper);
                                ribbons.Add(new Segment(
                                    prevPt,
                                    pt,
                                    coreW,
                                    new ColorRgba(coreCol.Red, coreCol.Green, coreCol.Blue, Math.Clamp(alpha * 0.92, 0.0, 1.0))));
                            }
                        }

                        prevPt = pt;
                        hasPrev = true;
                    }
                }
            }
        }

        // 2. 逐字级入场星棱凝光、碎片汇聚 & 退场世界线散裂残片
        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            TokenGeometrySample? geom = FindTokenGeometry(tokenGeoms, token.WithRuby);
            if (geom is null)
                continue;

            Point2 centerWorld = geom.BaseGeometry.MapPoint(geom.BaseGeometry.AdvanceBounds.Center);
            Rect2 advBounds = geom.BaseGeometry.AdvanceBounds;
            double glyphSpan = Math.Max(36.0, Math.Max(advBounds.Width, advBounds.Height)) * 0.52;
            ulong seed = d.TokenSeeds.ContainsKey(token.TokenId)
                ? d.TokenSeeds[token.TokenId]
                : Hash64((ulong)(i + 1) * 0xBF58476D1CE4E5B9UL);

            SourcePresentationLoad? tokenPres = frame.Indexes.Presentations.Get(token.BindingId);
            if (tokenPres?.HideTimeUs is { } hideUs && now >= hideUs)
            {
                PwTokenOrder exitOrd = ComputeTokenOrder(tokens, tokenGeoms, token.BindingId, i, d.ExitOrder);
                long exitDurUs = 1_800_000L;
                PwSchedule sched = CompressSchedule(d.ExitCharUs, d.ExitStaggerUs, exitOrd.MaxStep, exitDurUs);

                long elapsedUs = now - hideUs;
                long startUs = exitOrd.StepRank * sched.StaggerUs;
                long localUs = elapsedUs - startUs;
                if (localUs <= 0L)
                    continue;

                // 碎片与微尘比文字多延续一段余韵，缓缓飘逝在远方
                long tailLifeUs = Math.Max(sched.CharUs + 320_000L, (long)(sched.CharUs * 1.45));
                if (localUs >= tailLifeUs)
                    continue;

                double textU = Math.Clamp(localUs / (double)Math.Max(1L, sched.CharUs), 0.0, 1.0);
                double shardU = Math.Clamp(localUs / (double)tailLifeUs, 0.0, 1.0);

                // 退场瞬间星棱余晖微闪
                if (d.FlareIntensity > 0.01 && textU < 0.75)
                {
                    double flP = Math.Clamp(textU / 0.75, 0.0, 1.0);
                    double flEnv = Math.Sin(flP * Math.PI) * (1.0 - flP * 0.35);
                    double flSize = (24.0 + 20.0 * flEnv) * scale * Math.Min(1.3, d.FlareIntensity);
                    double flAlpha = Math.Clamp(flEnv * 0.65 * d.FlareIntensity, 0.0, 1.0);
                    if (flAlpha > 0.015)
                    {
                        ColorRgba flCol = (exitOrd.LtrIndex & 1) == 0 ? d.ColorA : d.ColorB;
                        flares.Add(new VectorVisual(
                            d.StarVector,
                            BuildCenteredTransform(centerWorld, flSize, 0.4 * flP),
                            new ColorRgba(flCol.Red, flCol.Green, flCol.Blue, flAlpha)));
                    }
                }

                // 退场剥离的世界线光丝弧（每个字 2 条轻盈弯弧）
                if (d.RibbonOpacity > 0.01 && shardU < 0.88)
                {
                    double ribP = Math.Clamp(shardU / 0.88, 0.0, 1.0);
                    double ribEnv = Math.Sin(ribP * Math.PI);
                    for (int tIdx = 0; tIdx < 2; tIdx++)
                    {
                        ulong tSeed = Hash64(seed ^ ((ulong)(tIdx + 17) * 0x94D049BB133111EBUL));
                        double rAng = frame.Random.GetUnitDouble("pw-ex-ang", tSeed);
                        double rCurv = frame.Random.GetUnitDouble("pw-ex-curv", tSeed);
                        double baseAng = -0.82 + (rAng - 0.5) * 0.75; // 斜向右上方飘逝
                        double maxLen = (72.0 + 68.0 * rCurv) * scale;
                        ColorRgba ribCol = tIdx == 0 ? d.ColorA : d.ColorB;

                        Point2 pPrev = new Point2(0.0, 0.0);
                        for (int s = 0; s <= 5; s++)
                        {
                            double f = s / 5.0;
                            double head = Math.Clamp(ribP * 1.15, 0.0, 1.0);
                            double tail = Math.Max(0.0, head - 0.55);
                            double dFrac = tail + (head - tail) * f;
                            double dist = maxLen * Curves.EaseOut(dFrac);
                            double curl = Math.Sin(dFrac * Math.PI * 1.4) * (16.0 * (rCurv - 0.5)) * scale;
                            double px = centerWorld.X + Math.Cos(baseAng) * dist - Math.Sin(baseAng) * curl;
                            double py = centerWorld.Y + Math.Sin(baseAng) * dist + Math.Cos(baseAng) * curl;
                            Point2 pCur = new Point2(px, py);
                            if (s > 0)
                            {
                                double tap = Math.Sin(f * Math.PI);
                                double a = Math.Clamp(ribEnv * tap * 0.74 * d.RibbonOpacity * ribCol.Alpha, 0.0, 1.0);
                                if (a > 0.012)
                                {
                                    ribbons.Add(new Segment(
                                        pPrev,
                                        pCur,
                                        Math.Max(0.55, 1.65 * tap * scale),
                                        new ColorRgba(ribCol.Red, ribCol.Green, ribCol.Blue, a)));
                                }
                            }
                            pPrev = pCur;
                        }
                    }
                }

                // 晶莹菱形记忆碎片与光尘斜升消散
                int count = d.ShardsPerToken;
                for (int k = 0; k < count; k++)
                {
                    ulong kSeed = Hash64(seed ^ ((ulong)(k + 1) * 0x9E3779B97F4A7C15UL));
                    double rX = frame.Random.GetUnitDouble("pw-sx", kSeed);
                    double rY = frame.Random.GetUnitDouble("pw-sy", kSeed);
                    double rSpd = frame.Random.GetUnitDouble("pw-ss", kSeed);
                    double rSz = frame.Random.GetUnitDouble("pw-sz", kSeed);
                    double rSpin = frame.Random.GetUnitDouble("pw-sp", kSeed);
                    double rCol = frame.Random.GetUnitDouble("pw-sc", kSeed);
                    double rDel = frame.Random.GetUnitDouble("pw-sd", kSeed);

                    double delay = rDel * 0.24;
                    if (shardU <= delay)
                        continue;

                    double pu = Math.Clamp((shardU - delay) / Math.Max(0.2, 1.0 - delay), 0.0, 1.0);
                    double pop = Curves.EaseOut(Math.Clamp(pu / 0.16, 0.0, 1.0));
                    double fade = Math.Pow(1.0 - pu, 1.38);
                    double tw = 0.68 + 0.32 * Math.Sin(pu * Math.PI * (3.5 + 3.0 * rSpin) + rX * 6.28);
                    double alpha = Math.Clamp(pop * fade * tw, 0.0, 1.0);
                    if (alpha <= 0.015)
                        continue;

                    double spawnX = centerWorld.X + (rX - 0.5) * glyphSpan * 1.5;
                    double spawnY = centerWorld.Y + (rY - 0.5) * glyphSpan * 1.4;
                    double travel = (58.0 + 115.0 * rSpd) * scale * Curves.EaseOut(pu);
                    double driftAngle = -0.88 + (rX - 0.5) * 0.92;
                    double sway = Math.Sin(pu * Math.PI * 2.1 + rSpin * 6.28) * 14.0 * scale * pu;

                    Point2 pos = new Point2(
                        spawnX + Math.Cos(driftAngle) * travel + sway,
                        spawnY + Math.Sin(driftAngle) * travel - 18.0 * scale * pu * pu);

                    ColorRgba col = rCol < 0.44
                        ? d.ColorA
                        : rCol < 0.84
                            ? d.ColorB
                            : d.AccentColor;

                    // 前 65% 为晶莹切面菱形记忆碎片，其余为纤细璀璨星尘微粒
                    if (k < (count * 2 + 2) / 3)
                    {
                        double sz = d.ShardSizePx * scale * (0.48 + 0.72 * rSz) * (0.55 + 0.45 * pop) * (0.50 + 0.50 * (1.0 - pu));
                        double rot = rSpin * Math.PI * 2.0 + (rCol < 0.5 ? 1.0 : -1.0) * pu * 2.4;
                        // 轻微 3D 翻转扁缩（保留正下限 0.25 保证矩阵可逆）
                        double flipX = Math.Max(0.25, Math.Abs(Math.Cos(pu * Math.PI * (1.5 + rSpd) + rX * 3.14)));
                        SpriteHandle handle = sz <= 11.0 ? d.ShardSmall : sz <= 22.0 ? d.ShardMedium : d.ShardLarge;
                        shards.Add(new AtlasSprite(
                            handle,
                            BuildAnisoTransform(pos, sz * flipX, sz, rot),
                            new ColorRgba(col.Red, col.Green, col.Blue, Math.Clamp(alpha * 0.92 * col.Alpha, 0.0, 1.0))));
                    }
                    else
                    {
                        double rad = Math.Max(0.8, (1.6 + 2.2 * rSz) * scale * (0.4 + 0.6 * fade));
                        motes.Add(new Dot(
                            pos,
                            rad * 1.9,
                            new ColorRgba(col.Red, col.Green, col.Blue, Math.Clamp(alpha * 0.28 * col.Alpha, 0.0, 1.0))));
                        motes.Add(new Dot(
                            pos,
                            rad,
                            new ColorRgba(d.AccentColor.Red, d.AccentColor.Green, d.AccentColor.Blue, Math.Clamp(alpha * 0.95, 0.0, 1.0))));
                    }
                }

                continue;
            }

            // 正常行入场特效（星棱凝光 + 环形折光微晕 + 记忆光片汇聚）
            SourcePresentationLoad? activePres = frame.Indexes.Presentations.Get(token.BindingId);
            long actRevealUs = activePres?.RevealTimeUs ?? 0L;
            long availUs = activePres?.HideTimeUs is { } actHide && actHide > actRevealUs
                ? Math.Max(200_000L, actHide - actRevealUs)
                : 3_000_000L;

            PwTokenOrder enterOrd = ComputeTokenOrder(tokens, tokenGeoms, token.BindingId, i, d.EnterOrder);
            PwSchedule enterSched = CompressSchedule(d.EnterCharUs, d.EnterStaggerUs, enterOrd.MaxStep, (long)(availUs * 0.78));

            long enterLocalUs = now - actRevealUs - enterOrd.StepRank * enterSched.StaggerUs;
            long visualDurUs = (long)(enterSched.CharUs * 1.18);
            if (enterLocalUs <= 0L || enterLocalUs >= visualDurUs)
                continue;

            double eu = Math.Clamp(enterLocalUs / (double)Math.Max(1L, enterSched.CharUs), 0.0, 1.0);
            double vu = Math.Clamp(enterLocalUs / (double)Math.Max(1L, visualDurUs), 0.0, 1.0);

            // A. 字心星棱凝光与微缩折光光环（在字形清晰成形瞬间绽放精致四角光芒与细环）
            if (d.FlareIntensity > 0.01)
            {
                double flareWindow = Math.Clamp((vu - 0.10) / 0.78, 0.0, 1.0);
                double flareEnv = Math.Pow(Math.Sin(flareWindow * Math.PI), 1.25);
                if (flareEnv > 0.018)
                {
                    ColorRgba flCol = (enterOrd.LtrIndex & 1) == 0 ? d.ColorA : d.ColorB;
                    ColorRgba brightCol = LerpColor(flCol, d.AccentColor, 0.58);
                    double flSize = (36.0 + 44.0 * flareEnv) * scale * Math.Min(1.45, d.FlareIntensity);
                    double flAngle = (enterOrd.LtrIndex * 0.28) + flareWindow * 0.72;
                    flares.Add(new VectorVisual(
                        d.StarVector,
                        BuildCenteredTransform(centerWorld, flSize, flAngle),
                        new ColorRgba(brightCol.Red, brightCol.Green, brightCol.Blue, Math.Clamp(flareEnv * 0.96 * d.FlareIntensity, 0.0, 1.0))));

                    // 字心柔光核心圆点
                    motes.Add(new Dot(
                        centerWorld,
                        Math.Max(1.4, 7.5 * flareEnv * scale),
                        new ColorRgba(flCol.Red, flCol.Green, flCol.Blue, Math.Clamp(flareEnv * 0.36 * d.FlareIntensity, 0.0, 1.0))));

                    // 纤细菱形折光扩散环（12 段零分配细环）
                    double ringR = (16.0 + 36.0 * Curves.EaseOut(flareWindow)) * scale;
                    double ringAlpha = Math.Clamp(flareEnv * (1.0 - flareWindow * 0.35) * 0.55 * d.RibbonOpacity, 0.0, 1.0);
                    if (ringAlpha > 0.015)
                    {
                        const int ringSegs = 12;
                        double ringStep = (Math.PI * 2.0) / ringSegs;
                        double rRot = flareWindow * 0.45;
                        Point2 rPrev = new Point2(centerWorld.X + Math.Cos(rRot) * ringR, centerWorld.Y + Math.Sin(rRot) * ringR * 0.76);
                        for (int rs = 1; rs <= ringSegs; rs++)
                        {
                            double a = rRot + rs * ringStep;
                            Point2 rNext = new Point2(centerWorld.X + Math.Cos(a) * ringR, centerWorld.Y + Math.Sin(a) * ringR * 0.76);
                            ribbons.Add(new Segment(
                                rPrev,
                                rNext,
                                Math.Max(0.55, 1.25 * flareEnv * scale),
                                new ColorRgba(flCol.Red, flCol.Green, flCol.Blue, ringAlpha)));
                            rPrev = rNext;
                        }
                    }
                }
            }

            // B. 入场轻盈汇聚/上浮的晶莹记忆光片（每个字约一半碎片数，优雅点缀不杂乱）
            int enterShards = Math.Max(0, (d.ShardsPerToken + 1) / 2);
            for (int k = 0; k < enterShards; k++)
            {
                ulong kSeed = Hash64(seed ^ ((ulong)(k + 101) * 0xBF58476D1CE4E5B9UL));
                double rAng = frame.Random.GetUnitDouble("pw-ea", kSeed);
                double rRad = frame.Random.GetUnitDouble("pw-er", kSeed);
                double rSz = frame.Random.GetUnitDouble("pw-es", kSeed);
                double rCol = frame.Random.GetUnitDouble("pw-ec", kSeed);

                double env = Math.Sin(vu * Math.PI);
                if (env <= 0.02)
                    continue;

                double angle = rAng * Math.PI * 2.0;
                double startDist = (32.0 + 54.0 * rRad) * scale;
                double dist = startDist * (1.0 - Curves.EaseOut(eu)) + 16.0 * scale * vu;
                Point2 pos = new Point2(
                    centerWorld.X + Math.Cos(angle + vu * 0.65) * dist,
                    centerWorld.Y + Math.Sin(angle + vu * 0.65) * dist * 0.72 - 14.0 * scale * vu);

                ColorRgba col = rCol < 0.46 ? d.ColorA : rCol < 0.86 ? d.ColorB : d.AccentColor;
                double sz = d.ShardSizePx * scale * (0.45 + 0.55 * rSz) * (0.55 + 0.45 * env);
                SpriteHandle handle = sz <= 11.0 ? d.ShardSmall : sz <= 22.0 ? d.ShardMedium : d.ShardLarge;

                shards.Add(new AtlasSprite(
                    handle,
                    BuildAnisoTransform(pos, sz * 0.75, sz, angle + vu * 1.8),
                    new ColorRgba(col.Red, col.Green, col.Blue, Math.Clamp(env * 0.82 * col.Alpha, 0.0, 1.0))));

                motes.Add(new Dot(
                    new Point2(pos.X + (rRad - 0.5) * 14.0 * scale, pos.Y - 6.0 * scale * vu),
                    Math.Max(0.75, (1.4 + 1.4 * rSz) * scale * env),
                    new ColorRgba(d.AccentColor.Red, d.AccentColor.Green, d.AccentColor.Blue, Math.Clamp(env * 0.86, 0.0, 1.0))));
            }
        }

        output.DrawSegments(RibbonsOutId, ribbons.Count == 0 ? ImmutableArray<Segment>.Empty : ribbons.ToImmutable(), OverlayLayer.AboveText);
        output.DrawPaths(FlaresOutId, flares.Count == 0 ? ImmutableArray<VectorVisual>.Empty : flares.ToImmutable(), OverlayLayer.AboveText);
        output.DrawAtlasSprites(ShardsOutId, shards.Count == 0 ? ImmutableArray<AtlasSprite>.Empty : shards.ToImmutable(), OverlayLayer.AboveText);
        output.DrawDots(MotesOutId, motes.Count == 0 ? ImmutableArray<Dot>.Empty : motes.ToImmutable(), OverlayLayer.AboveText);
    }

    private static void EmitEmpty(VisualOutput output)
    {
        output.DrawSegments(RibbonsOutId, ImmutableArray<Segment>.Empty, OverlayLayer.AboveText);
        output.DrawPaths(FlaresOutId, ImmutableArray<VectorVisual>.Empty, OverlayLayer.AboveText);
        output.DrawAtlasSprites(ShardsOutId, ImmutableArray<AtlasSprite>.Empty, OverlayLayer.AboveText);
        output.DrawDots(MotesOutId, ImmutableArray<Dot>.Empty, OverlayLayer.AboveText);
    }

    private static int ParseOrder(string value)
    {
        if (string.Equals(value, "center", StringComparison.Ordinal))
            return OrderCenter;
        if (string.Equals(value, "rtl", StringComparison.Ordinal))
            return OrderRtl;
        return OrderLtr;
    }

    private static PwSchedule CompressSchedule(long charUs, long staggerUs, int maxStep, long budgetUs)
    {
        long totalNeeded = charUs + (long)Math.Max(0, maxStep) * staggerUs;
        if (totalNeeded <= budgetUs || totalNeeded <= 0L)
            return new PwSchedule(charUs, staggerUs);

        double ratio = Math.Clamp(budgetUs / (double)totalNeeded, 0.25, 1.0);
        return new PwSchedule(
            Math.Max(80_000L, (long)(charUs * ratio)),
            Math.Max(0L, (long)(staggerUs * ratio)));
    }

    private static long CountTokensInBinding(ImmutableArray<FrameToken> tokens, BindingId bindingId)
    {
        long count = 0;
        for (int i = 0; i < tokens.Length; i++)
        {
            if (tokens[i].BindingId == bindingId)
                count++;
        }
        return count;
    }

    private static PwTokenOrder ComputeTokenOrder(
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        BindingId bindingId,
        int targetIndex,
        int orderMode)
    {
        var targetToken = tokens[targetIndex];
        TokenGeometrySample? targetGeom = FindTokenGeometry(geometries, targetToken.WithRuby);
        double targetX = targetGeom is not null ? targetGeom.BaseGeometry.AdvanceBounds.Center.X : targetIndex * 100.0;

        int ltrRank = 0;
        int count = 0;
        for (int j = 0; j < tokens.Length; j++)
        {
            if (tokens[j].BindingId != bindingId)
                continue;
            count++;
            if (j == targetIndex)
                continue;

            TokenGeometrySample? otherGeom = FindTokenGeometry(geometries, tokens[j].WithRuby);
            double otherX = otherGeom is not null ? otherGeom.BaseGeometry.AdvanceBounds.Center.X : j * 100.0;
            if (otherX < targetX - 0.5 || (Math.Abs(otherX - targetX) <= 0.5 && j < targetIndex))
                ltrRank++;
        }

        if (count <= 1)
            return new PwTokenOrder(0, 0, 0, Math.Max(1, count));

        if (orderMode == OrderRtl)
            return new PwTokenOrder(ltrRank, (count - 1) - ltrRank, count - 1, count);

        if (orderMode == OrderCenter)
        {
            double mid = (count - 1) * 0.5;
            int step = (int)Math.Floor(Math.Abs(ltrRank - mid));
            int maxStep = (int)Math.Floor(mid);
            return new PwTokenOrder(ltrRank, step, maxStep, count);
        }

        return new PwTokenOrder(ltrRank, ltrRank, count - 1, count);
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

    private static TokenGeometrySample? FindTokenGeometry(ImmutableArray<TokenGeometrySample> geometries, TokenFamilyTarget target)
    {
        for (int i = 0; i < geometries.Length; i++)
        {
            if (geometries[i].WithRuby == target)
                return geometries[i];
        }
        return null;
    }

    private static Affine2 BuildPivotTransform(Point2 pivot, double dx, double dy, double scale, double angleRad)
    {
        double s = Math.Max(0.05, scale);
        double c = Math.Cos(angleRad) * s;
        double sn = Math.Sin(angleRad) * s;
        double tx = pivot.X + dx - (c * pivot.X - sn * pivot.Y);
        double ty = pivot.Y + dy - (sn * pivot.X + c * pivot.Y);
        return new Affine2(c, sn, -sn, c, tx, ty);
    }

    private static Affine2 BuildCenteredTransform(Point2 center, double sizePx, double angleRad)
    {
        double s = Math.Max(0.8, sizePx);
        double ca = Math.Cos(angleRad) * s;
        double sa = Math.Sin(angleRad) * s;
        double tx = center.X - 0.5 * ca + 0.5 * sa;
        double ty = center.Y - 0.5 * sa - 0.5 * ca;
        return new Affine2(ca, sa, -sa, ca, tx, ty);
    }

    private static Affine2 BuildAnisoTransform(Point2 center, double widthPx, double heightPx, double angleRad)
    {
        double sx = Math.Max(0.8, widthPx);
        double sy = Math.Max(0.8, heightPx);
        double c = Math.Cos(angleRad);
        double s = Math.Sin(angleRad);
        double a = c * sx;
        double b = s * sx;
        double cc = -s * sy;
        double d = c * sy;
        double tx = center.X - 0.5 * (a + cc);
        double ty = center.Y - 0.5 * (b + d);
        return new Affine2(a, b, cc, d, tx, ty);
    }

    private static ColorRgba LerpColor(ColorRgba a, ColorRgba b, double t)
    {
        double u = Math.Clamp(t, 0.0, 1.0);
        return new ColorRgba(
            a.Red + (b.Red - a.Red) * u,
            a.Green + (b.Green - a.Green) * u,
            a.Blue + (b.Blue - a.Blue) * u,
            a.Alpha + (b.Alpha - a.Alpha) * u);
    }

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        if (edge1 <= edge0)
            return x >= edge1 ? 1.0 : 0.0;
        double t = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }

    private static double CleanFloat(double v)
        => double.IsFinite(v) ? v : 0.0;

    private static ulong Hash64(ulong x)
    {
        x ^= x >> 30;
        x *= 0xBF58476D1CE4E5B9UL;
        x ^= x >> 27;
        x *= 0x94D049BB133111EBUL;
        x ^= x >> 31;
        return x;
    }
}
