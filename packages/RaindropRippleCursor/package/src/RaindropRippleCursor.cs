using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record RaindropRippleData(
    VectorHandle DropVector,
    long FallDurationUs,
    long RippleDurationUs,
    double SpawnHeightPx,
    double SurfaceOffsetPx,
    double RainAngleRad,
    double DropSizePx,
    double RippleRadiusPx,
    double RippleAspect,
    double SplashStrength,
    double CanvasScale,
    ColorRgba DropColor,
    ColorRgba RippleColor,
    ColorRgba AccentColor,
    int LayerMode) : PreparedEffect;

/// <summary>
/// 细雨涟漪轨迹（扫字线粒子）：随扫字线在字句间轻盈洒下斜落雨丝与晶莹水滴，
/// 雨滴触及字底水面基线后化作柔和扩散的双层透视椭圆涟漪与微溅水花，带夕暮晴空微金反光。
/// </summary>
public sealed class RaindropRippleCursor : IPureKaraokeEffect<RaindropRippleData>, IPureVisualEffect<RaindropRippleData>
{
    private const int LayerAbove = 0;
    private const int LayerBehind = 1;
    private const int LayerMixed = 2;
    private const int RippleSegments = 24;

    private static readonly EmitterId CursorRainId = new("cursor-rain");
    private static readonly EmitterId TokenRainId = new("token-rain");

    private static readonly OutputId StreaksBehindId = new("streaks-behind");
    private static readonly OutputId StreaksAboveId = new("streaks-above");
    private static readonly OutputId DropsBehindId = new("drops-behind");
    private static readonly OutputId DropsAboveId = new("drops-above");
    private static readonly OutputId SplashBehindId = new("splash-behind");
    private static readonly OutputId SplashAboveId = new("splash-above");

    public RaindropRippleData Declare(DeclareContext source)
    {
        var p = source.Parameters;

        long endUs = Math.Max(1L, source.ProjectDurationUs ?? 1L);
        var sourceLines = source.Content.Lines;
        for (int i = 0; i < sourceLines.Length; i++)
        {
            if (sourceLines[i].TimeRange is { IsValid: true } range)
                endUs = Math.Max(endUs, range.EndUs);
        }
        var sourceTokens = source.Content.Tokens;
        for (int i = 0; i < sourceTokens.Length; i++)
        {
            if (sourceTokens[i].TimeRange is { IsValid: true } range)
                endUs = Math.Max(endUs, range.EndUs);
        }

        double rate = p.GetNumber("rate");
        int tokenDropCount = (int)p.GetInteger("tokenDropCount");
        long fallDurationUs = Math.Clamp(p.GetDuration("fallDurationUs"), 120_000L, 950_000L);
        long rippleDurationUs = Math.Clamp(p.GetDuration("rippleDurationUs"), 250_000L, 2_400_000L);
        long totalLifeUs = Math.Clamp(fallDurationUs + rippleDurationUs + 120_000L, 400_000L, 3_600_000L);

        double spawnHeightPx = p.GetNumber("spawnHeightPx");
        double surfaceOffsetPx = p.GetNumber("surfaceOffsetPx");
        double rainAngleRad = p.GetNumber("rainAngleDeg") * (Math.PI / 180.0);
        double dropSizePx = p.GetNumber("dropSizePx");
        double rippleRadiusPx = p.GetNumber("rippleRadiusPx");
        double rippleAspect = Math.Clamp(p.GetNumber("rippleAspect"), 0.14, 0.70);
        double splashStrength = Math.Clamp(p.GetNumber("splashStrength"), 0.0, 1.5);
        ColorRgba dropColor = p.GetColor("dropColor");
        ColorRgba rippleColor = p.GetColor("rippleColor");
        ColorRgba accentColor = p.GetColor("accentColor");

        string layerEnum = p.GetEnum("layer");
        int layerMode = string.Equals(layerEnum, "behind", StringComparison.Ordinal)
            ? LayerBehind
            : string.Equals(layerEnum, "above", StringComparison.Ordinal)
                ? LayerAbove
                : LayerMixed;

        double canvasScale = Math.Max(0.45, Math.Min(source.CanvasSize.X, source.CanvasSize.Y) / 720.0);
        var fullRange = new TimeRange(0, endUs);

        var rainSpec = new ParticleSpec
        {
            LifetimeUs = totalLifeUs,
            SizePx = Math.Max(4.0, dropSizePx),
            Color = dropColor,
            SpreadPx = 0.0,
            TrailDurationUs = 0,
            Velocity = Vector2.Zero,
            Rendering = ParticleRenderMode.Custom,
            Layer = layerMode == LayerBehind ? OverlayLayer.BehindText : OverlayLayer.AboveText,
            SeedStreamKey = "raindrop-ripple-cursor",
            Motion = ParticleMotion.ConstantVelocity,
        };

        var cursorPlan = new CursorEmissionPlan(
            CursorRainId,
            new RateTrack([new RateSegment(fullRange, rate, rate)], [fullRange]),
            rainSpec,
            CursorAnchorMode.AdvanceCenter,
            BridgePolicy.Jump);

        var loadRange = new TimeRange(0, endUs + 1_500_000L);
        var presentationLoads = source.Indexes.Presentations.GetRange(loadRange, new SourceFilter.Project());
        var selector = new TimelineSelector(TimelineEventKind.TokenStarted, new TimelineScope.Project());
        var burstRows = ImmutableArray.CreateBuilder<BurstEventRow>();

        if (tokenDropCount > 0)
        {
            var tokenSpec = new ParticleSpec
            {
                LifetimeUs = totalLifeUs,
                SizePx = Math.Max(4.5, dropSizePx * 1.1),
                Color = rippleColor,
                SpreadPx = 0.0,
                TrailDurationUs = 0,
                Velocity = Vector2.Zero,
                Rendering = ParticleRenderMode.Custom,
                Layer = layerMode == LayerBehind ? OverlayLayer.BehindText : OverlayLayer.AboveText,
                SeedStreamKey = "raindrop-token-shower",
                Motion = ParticleMotion.ConstantVelocity,
            };

            int evCount = source.Timeline.Count(selector);
            for (int i = 0; i < evCount; i++)
            {
                if (source.Timeline.Nth(selector, i) is TokenStarted ev &&
                    HasActivePresentationLoad(presentationLoads, ev.LineId, ev.TimeUs))
                {
                    burstRows.Add(new BurstEventRow(
                        ev.EventId,
                        tokenDropCount,
                        new BurstAnchor.SourceToken(ev.TokenId),
                        tokenSpec));
                }
            }
        }

        var burstPlan = new EventBurstPlan(TokenRainId, selector, burstRows.ToImmutable());

        return new RaindropRippleData(
            source.Resources.GetVector("raindrop"),
            fallDurationUs,
            rippleDurationUs,
            spawnHeightPx,
            surfaceOffsetPx,
            rainAngleRad,
            dropSizePx,
            rippleRadiusPx,
            rippleAspect,
            splashStrength,
            canvasScale,
            dropColor,
            rippleColor,
            accentColor,
            layerMode)
        {
            Particles = new ParticleSchedule([cursorPlan], [burstPlan]),
            VisualOutputs =
            [
                new VisualOutputDeclaration(StreaksBehindId, VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
                new VisualOutputDeclaration(StreaksAboveId, VisualPrimitiveKind.Segments, OverlayLayer.AboveText),
                new VisualOutputDeclaration(DropsBehindId, VisualPrimitiveKind.Paths, OverlayLayer.BehindText, VisualResourceKind.SvgVector),
                new VisualOutputDeclaration(DropsAboveId, VisualPrimitiveKind.Paths, OverlayLayer.AboveText, VisualResourceKind.SvgVector),
                new VisualOutputDeclaration(SplashBehindId, VisualPrimitiveKind.Dots, OverlayLayer.BehindText),
                new VisualOutputDeclaration(SplashAboveId, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, RaindropRippleData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, RaindropRippleData d, VisualOutput output)
    {
        var alive = frame.Particles.Alive;
        if (alive.Length == 0)
        {
            EmitEmpty(output);
            return;
        }

        var streaksBehind = ImmutableArray.CreateBuilder<Segment>(alive.Length * 18);
        var streaksAbove = ImmutableArray.CreateBuilder<Segment>(alive.Length * 18);
        var dropsBehind = ImmutableArray.CreateBuilder<VectorVisual>(alive.Length);
        var dropsAbove = ImmutableArray.CreateBuilder<VectorVisual>(alive.Length);
        var splashBehind = ImmutableArray.CreateBuilder<Dot>(alive.Length * 5);
        var splashAbove = ImmutableArray.CreateBuilder<Dot>(alive.Length * 5);

        long now = frame.TimeUs;
        double scale = d.CanvasScale;
        double sinAng = Math.Sin(d.RainAngleRad);
        double cosAng = Math.Cos(d.RainAngleRad);

        for (int i = 0; i < alive.Length; i++)
        {
            var particle = alive[i];
            bool isTokenDrop = particle.Id.EmitterId == TokenRainId;
            if (!isTokenDrop && particle.Id.EmitterId != CursorRainId)
                continue;

            long ageUs = now - particle.BirthUs;
            if (ageUs < 0L)
                continue;

            ulong seed = ComputeParticleSeed(particle);
            double rX = frame.Random.GetUnitDouble("rain-x", seed);
            double rH = frame.Random.GetUnitDouble("rain-h", seed);
            double rSurf = frame.Random.GetUnitDouble("rain-surf", seed);
            double rSize = frame.Random.GetUnitDouble("rain-size", seed);
            double rSpeed = frame.Random.GetUnitDouble("rain-speed", seed);
            double rTone = frame.Random.GetUnitDouble("rain-tone", seed);
            double rLayer = frame.Random.GetUnitDouble("rain-layer", seed);

            // 每滴雨独立下落时长与水面落点（沿扫字线基线自然错落出近远透视感）
            long dropFallUs = (long)Math.Max(80_000.0, d.FallDurationUs * (0.72 + 0.56 * rSpeed));
            long rippleUs = (long)Math.Max(200_000.0, d.RippleDurationUs * (0.78 + 0.44 * rSize));

            double jitterX = (rX - 0.5) * (isTokenDrop ? 56.0 : 34.0) * scale;
            double depthJitterY = (rSurf - 0.35) * 28.0 * scale;
            Point2 impactPos = new Point2(
                particle.Birth.BirthPosition.X + jitterX,
                particle.Birth.BirthPosition.Y + d.SurfaceOffsetPx * scale + depthJitterY);

            double fallDist = (d.SpawnHeightPx * (0.65 + 0.72 * rH) + d.SurfaceOffsetPx) * scale;
            // 沿倾角反推起始落点：sinAng > 0 向右下落，sinAng < 0 向左斜落
            Point2 startPos = new Point2(
                impactPos.X - sinAng * fallDist,
                impactPos.Y - cosAng * fallDist);

            // 层级策略：mixed 模式下水滴多在前方/穿插，水面涟漪优雅贴于字底后方或前后交织
            bool dropAbove = d.LayerMode == LayerAbove || (d.LayerMode == LayerMixed && rLayer >= 0.32);
            bool rippleAbove = d.LayerMode == LayerAbove || (d.LayerMode == LayerMixed && rSurf >= 0.65);

            ColorRgba primaryDropCol = LerpColor(d.DropColor, d.RippleColor, 0.35 * rTone);
            ColorRgba rimAccentCol = LerpColor(d.RippleColor, d.AccentColor, 0.55 * rTone);

            if (ageUs < dropFallUs)
            {
                // 阶段 1：细雨斜落（柔和加速下落 + 纤细雨丝拖尾 + 晶莹 SVG 水滴）
                double u = Math.Clamp(ageUs / (double)dropFallUs, 0.0, 1.0);
                double posT = u * (0.58 + 0.42 * u); // 柔和重力加速
                double tailT = Math.Max(0.0, posT - (0.24 + 0.14 * rSpeed));

                Point2 headPos = LerpPoint(startPos, impactPos, posT);
                Point2 tailPos = LerpPoint(startPos, impactPos, tailT);
                Point2 midPos = LerpPoint(headPos, tailPos, 0.48);

                double appear = Curves.EaseOut(Math.Clamp(u / 0.18, 0.0, 1.0));
                double dropAlpha = Math.Clamp(appear * primaryDropCol.Alpha, 0.0, 1.0);
                double sizePx = d.DropSizePx * scale * (0.68 + 0.58 * rSize) * (isTokenDrop ? 1.12 : 1.0);

                // 纤细双段渐隐雨丝
                double streakW1 = Math.Max(0.75, sizePx * 0.14);
                double streakW2 = Math.Max(0.45, sizePx * 0.08);
                Segment seg1 = new Segment(
                    headPos,
                    midPos,
                    streakW1,
                    new ColorRgba(primaryDropCol.Red, primaryDropCol.Green, primaryDropCol.Blue, Math.Clamp(dropAlpha * 0.72, 0.0, 1.0)));
                Segment seg2 = new Segment(
                    midPos,
                    tailPos,
                    streakW2,
                    new ColorRgba(d.RippleColor.Red, d.RippleColor.Green, d.RippleColor.Blue, Math.Clamp(dropAlpha * 0.32, 0.0, 1.0)));

                if (dropAbove)
                {
                    streaksAbove.Add(seg1);
                    streaksAbove.Add(seg2);
                }
                else
                {
                    streaksBehind.Add(seg1);
                    streaksBehind.Add(seg2);
                }

                // 晶莹 SVG 泪滴（按斜雨角度对齐，沿运动方向轻微拉长）
                if (sizePx >= 2.0 && dropAlpha > 0.015)
                {
                    VectorVisual dropVis = new VectorVisual(
                        d.DropVector,
                        BuildStretchedDropTransform(headPos, sizePx * 0.72, sizePx * 1.18, -d.RainAngleRad),
                        new ColorRgba(primaryDropCol.Red, primaryDropCol.Green, primaryDropCol.Blue, Math.Clamp(dropAlpha * 0.94, 0.0, 1.0)));
                    if (dropAbove)
                        dropsAbove.Add(dropVis);
                    else
                        dropsBehind.Add(dropVis);
                }

                // 水滴微亮底端高光点
                Dot glintDot = new Dot(
                    headPos,
                    Math.Max(0.7, sizePx * 0.15),
                    new ColorRgba(d.RippleColor.Red, d.RippleColor.Green, d.RippleColor.Blue, Math.Clamp(dropAlpha * 0.85, 0.0, 1.0)));
                if (dropAbove)
                    splashAbove.Add(glintDot);
                else
                    splashBehind.Add(glintDot);
            }
            else
            {
                // 阶段 2：触水涟漪扩散 + 微溅水花
                long ripAgeUs = ageUs - dropFallUs;
                if (ripAgeUs >= rippleUs)
                    continue;

                double p = Math.Clamp(ripAgeUs / (double)rippleUs, 0.0, 1.0);
                double maxR = d.RippleRadiusPx * scale * (0.65 + 0.65 * rSize) * (isTokenDrop ? 1.18 : 1.0);
                double aspect = d.RippleAspect;

                // 主涟漪环（柔缓扩张，前缘带微金晴光反色）
                double ease1 = Curves.EaseOut(p);
                double r1 = Math.Max(2.0, maxR * (0.12 + 0.88 * ease1));
                double fade1 = Math.Pow(1.0 - p, 1.45) * Curves.EaseOut(Math.Clamp(p / 0.08, 0.0, 1.0));
                double width1 = Math.Max(0.7, (2.25 - 1.25 * ease1) * scale);

                if (fade1 > 0.012)
                {
                    double rx1 = r1;
                    double ry1 = r1 * aspect;
                    double step = (Math.PI * 2.0) / RippleSegments;
                    Point2 prev1 = new Point2(impactPos.X + rx1, impactPos.Y);
                    for (int s = 1; s <= RippleSegments; s++)
                    {
                        double ang = s * step;
                        Point2 next1 = new Point2(impactPos.X + Math.Cos(ang) * rx1, impactPos.Y + Math.Sin(ang) * ry1);
                        double frontBias = 0.5 + 0.5 * Math.Sin(ang - step * 0.5);
                        ColorRgba segCol = LerpColor(d.RippleColor, rimAccentCol, frontBias * 0.72);
                        double segAlpha = Math.Clamp(fade1 * 0.90 * (0.55 + 0.45 * frontBias) * segCol.Alpha, 0.0, 1.0);
                        if (segAlpha > 0.01)
                        {
                            Segment ringSeg = new Segment(
                                prev1,
                                next1,
                                width1 * (0.78 + 0.28 * frontBias),
                                new ColorRgba(segCol.Red, segCol.Green, segCol.Blue, segAlpha));
                            if (rippleAbove)
                                streaksAbove.Add(ringSeg);
                            else
                                streaksBehind.Add(ringSeg);
                        }
                        prev1 = next1;
                    }
                }

                // 延迟内层回响涟漪环
                if (p > 0.16 && p < 0.95)
                {
                    double p2 = Math.Clamp((p - 0.16) / 0.79, 0.0, 1.0);
                    double ease2 = Curves.EaseOut(p2);
                    double r2 = Math.Max(1.5, maxR * 0.70 * (0.10 + 0.90 * ease2));
                    double fade2 = Math.Pow(1.0 - p2, 1.55) * Curves.EaseOut(Math.Clamp(p2 / 0.10, 0.0, 1.0));
                    double width2 = Math.Max(0.55, (1.55 - 0.85 * ease2) * scale);
                    if (fade2 > 0.012)
                    {
                        double rx2 = r2;
                        double ry2 = r2 * aspect;
                        double step = (Math.PI * 2.0) / RippleSegments;
                        Point2 prev2 = new Point2(impactPos.X + rx2, impactPos.Y);
                        for (int s = 1; s <= RippleSegments; s++)
                        {
                            double ang = s * step;
                            Point2 next2 = new Point2(impactPos.X + Math.Cos(ang) * rx2, impactPos.Y + Math.Sin(ang) * ry2);
                            double frontBias = 0.5 + 0.5 * Math.Sin(ang - step * 0.5);
                            ColorRgba segCol = LerpColor(d.DropColor, d.RippleColor, frontBias * 0.52);
                            double segAlpha = Math.Clamp(fade2 * 0.58 * (0.58 + 0.42 * frontBias) * segCol.Alpha, 0.0, 1.0);
                            if (segAlpha > 0.01)
                            {
                                Segment ringSeg = new Segment(
                                    prev2,
                                    next2,
                                    width2 * (0.78 + 0.28 * frontBias),
                                    new ColorRgba(segCol.Red, segCol.Green, segCol.Blue, segAlpha));
                                if (rippleAbove)
                                    streaksAbove.Add(ringSeg);
                                else
                                    streaksBehind.Add(ringSeg);
                            }
                            prev2 = next2;
                        }
                    }
                }

                // 触水瞬间中央亮闪 + 3 颗抛物线溅起水花微粒
                if (d.SplashStrength > 0.01 && p < 0.48)
                {
                    double spU = Math.Clamp(p / 0.48, 0.0, 1.0);
                    double spFade = Math.Pow(1.0 - spU, 1.35) * d.SplashStrength;
                    double flashAlpha = Math.Clamp((1.0 - Math.Clamp(p / 0.16, 0.0, 1.0)) * 0.85 * d.SplashStrength, 0.0, 1.0);
                    if (flashAlpha > 0.015)
                    {
                        Dot flashDot = new Dot(
                            impactPos,
                            Math.Max(1.0, (2.2 + 3.2 * (p / 0.16)) * scale),
                            new ColorRgba(d.RippleColor.Red, d.RippleColor.Green, d.RippleColor.Blue, flashAlpha));
                        if (rippleAbove)
                            splashAbove.Add(flashDot);
                        else
                            splashBehind.Add(flashDot);
                    }

                    for (int k = 0; k < 3; k++)
                    {
                        double rk = frame.Random.GetUnitDouble("rain-splash", seed ^ ((ulong)(k + 1) * 0x9E3779B9UL));
                        double side = (k - 1) * 0.82 + (rk - 0.5) * 0.55;
                        double hopDx = side * (16.0 + 18.0 * rSize) * scale * spU;
                        double hopPeak = (12.0 + 18.0 * rk) * scale * d.SplashStrength;
                        double hopDy = -4.0 * hopPeak * spU * (1.0 - spU);
                        double beadRadius = Math.Max(0.75, (2.2 - 1.1 * spU) * scale * (0.7 + 0.5 * rk));
                        double beadAlpha = Math.Clamp(spFade * 0.82 * d.RippleColor.Alpha, 0.0, 1.0);

                        if (beadAlpha > 0.015)
                        {
                            ColorRgba beadCol = k == 1 ? rimAccentCol : primaryDropCol;
                            Dot bead = new Dot(
                                new Point2(impactPos.X + hopDx, impactPos.Y + hopDy),
                                beadRadius,
                                new ColorRgba(beadCol.Red, beadCol.Green, beadCol.Blue, beadAlpha));
                            if (dropAbove)
                                splashAbove.Add(bead);
                            else
                                splashBehind.Add(bead);
                        }
                    }
                }
            }
        }

        output.DrawSegments(StreaksBehindId, streaksBehind.Count == 0 ? ImmutableArray<Segment>.Empty : streaksBehind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawSegments(StreaksAboveId, streaksAbove.Count == 0 ? ImmutableArray<Segment>.Empty : streaksAbove.ToImmutable(), OverlayLayer.AboveText);
        output.DrawPaths(DropsBehindId, dropsBehind.Count == 0 ? ImmutableArray<VectorVisual>.Empty : dropsBehind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawPaths(DropsAboveId, dropsAbove.Count == 0 ? ImmutableArray<VectorVisual>.Empty : dropsAbove.ToImmutable(), OverlayLayer.AboveText);
        output.DrawDots(SplashBehindId, splashBehind.Count == 0 ? ImmutableArray<Dot>.Empty : splashBehind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawDots(SplashAboveId, splashAbove.Count == 0 ? ImmutableArray<Dot>.Empty : splashAbove.ToImmutable(), OverlayLayer.AboveText);
    }

    private static void EmitEmpty(VisualOutput output)
    {
        output.DrawSegments(StreaksBehindId, ImmutableArray<Segment>.Empty, OverlayLayer.BehindText);
        output.DrawSegments(StreaksAboveId, ImmutableArray<Segment>.Empty, OverlayLayer.AboveText);
        output.DrawPaths(DropsBehindId, ImmutableArray<VectorVisual>.Empty, OverlayLayer.BehindText);
        output.DrawPaths(DropsAboveId, ImmutableArray<VectorVisual>.Empty, OverlayLayer.AboveText);
        output.DrawDots(SplashBehindId, ImmutableArray<Dot>.Empty, OverlayLayer.BehindText);
        output.DrawDots(SplashAboveId, ImmutableArray<Dot>.Empty, OverlayLayer.AboveText);
    }

    private static Point2 LerpPoint(Point2 a, Point2 b, double t)
        => new Point2(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

    private static ColorRgba LerpColor(ColorRgba a, ColorRgba b, double t)
    {
        double u = Math.Clamp(t, 0.0, 1.0);
        return new ColorRgba(
            a.Red + (b.Red - a.Red) * u,
            a.Green + (b.Green - a.Green) * u,
            a.Blue + (b.Blue - a.Blue) * u,
            a.Alpha + (b.Alpha - a.Alpha) * u);
    }

    private static Affine2 BuildStretchedDropTransform(Point2 center, double widthPx, double heightPx, double angleRad)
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

    private static bool HasActivePresentationLoad(
        ImmutableArray<SourcePresentationLoad> loads,
        LineId lineId,
        long timeUs)
    {
        for (int i = 0; i < loads.Length; i++)
        {
            var load = loads[i];
            if (load.Binding.LineId == lineId && load.Contains(timeUs))
                return true;
        }
        return false;
    }

    private static ulong ComputeParticleSeed(ParticleView particle)
    {
        ulong h = unchecked((ulong)particle.BirthUs) ^ 0x9E3779B97F4A7C15UL;
        if (particle.Id.Origin is ParticleOrigin.Continuous cont)
        {
            h ^= cont.SequenceStartingAt1 * 0xBF58476D1CE4E5B9UL;
            h ^= unchecked((ulong)cont.EpisodeStartUs) * 0x94D049BB133111EBUL;
        }
        else if (particle.Id.Origin is ParticleOrigin.Burst burst)
        {
            h ^= unchecked((ulong)burst.ParticleOrdinal) * 0xBF58476D1CE4E5B9UL;
            h ^= unchecked((ulong)burst.PlanOrdinal) * 0x94D049BB133111EBUL;
        }
        h ^= h >> 30;
        h *= 0xBF58476D1CE4E5B9UL;
        h ^= h >> 27;
        h *= 0x94D049BB133111EBUL;
        h ^= h >> 31;
        return h;
    }
}
