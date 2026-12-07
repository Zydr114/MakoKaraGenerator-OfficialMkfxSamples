using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct EmberMotionParams(
    Point2 SpawnPos,
    double Vx,
    double Vy,
    double Drag,
    double Gravity,
    double BreezeX);

public sealed record HanabiEmberData(
    VectorHandle SparkVector,
    long LifeUs,
    double TrailSec,
    double SparkSizePx,
    double HeightScale,
    double BurstSpeedPx,
    double GravityPx,
    double Drag,
    double TwinkleStrength,
    double CanvasScale,
    ColorRgba ColorA,
    ColorRgba ColorB,
    ColorRgba CoreColor,
    int LayerMode) : PreparedEffect;

/// <summary>
/// 花火余烬轨迹（扫字线粒子）：随扫字线洒出带弯曲垂柳光丝的暖金/绯霞星火余烬，
/// 并在每个词起唱瞬间绽放一簇轻盈的微型烟火，模拟夏夜花火一瞬照亮后缓降消散的余温。
/// </summary>
public sealed class HanabiEmberCursor : IPureKaraokeEffect<HanabiEmberData>, IPureVisualEffect<HanabiEmberData>
{
    private const int LayerAbove = 0;
    private const int LayerBehind = 1;
    private const int LayerMixed = 2;
    private const int TrailSubSteps = 6;

    private static readonly EmitterId CursorEmbersId = new("cursor-embers");
    private static readonly EmitterId TokenHanabiId = new("token-hanabi");

    private static readonly OutputId TrailsBehindId = new("trails-behind");
    private static readonly OutputId TrailsAboveId = new("trails-above");
    private static readonly OutputId SparksBehindId = new("sparks-behind");
    private static readonly OutputId SparksAboveId = new("sparks-above");
    private static readonly OutputId FlaresBehindId = new("flares-behind");
    private static readonly OutputId FlaresAboveId = new("flares-above");

    public HanabiEmberData Declare(DeclareContext source)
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
        int burstCount = (int)p.GetInteger("burstCount");
        long lifeUs = Math.Clamp(p.GetDuration("lifeUs"), 300_000L, 3_200_000L);
        double trailSec = Math.Clamp(p.GetNumber("trailMs") / 1000.0, 0.04, 0.65);
        double sparkSizePx = p.GetNumber("sparkSizePx");
        double heightScale = p.GetNumber("heightScale");
        double burstSpeedPx = p.GetNumber("burstSpeedPx");
        double gravityPx = p.GetNumber("gravityPx");
        double drag = Math.Clamp(p.GetNumber("drag"), 0.2, 6.0);
        double twinkleStrength = Math.Clamp(p.GetNumber("twinkleStrength"), 0.0, 0.9);
        ColorRgba colorA = p.GetColor("colorA");
        ColorRgba colorB = p.GetColor("colorB");
        ColorRgba coreColor = p.GetColor("coreColor");

        string layerEnum = p.GetEnum("layer");
        int layerMode = string.Equals(layerEnum, "behind", StringComparison.Ordinal)
            ? LayerBehind
            : string.Equals(layerEnum, "mixed", StringComparison.Ordinal)
                ? LayerMixed
                : LayerAbove;

        double canvasScale = Math.Max(0.45, Math.Min(source.CanvasSize.X, source.CanvasSize.Y) / 720.0);
        var fullRange = new TimeRange(0, endUs);

        var cursorSpec = new ParticleSpec
        {
            LifetimeUs = lifeUs,
            SizePx = Math.Max(3.0, sparkSizePx),
            Color = colorA,
            SpreadPx = 0.0,
            TrailDurationUs = 0,
            Velocity = Vector2.Zero,
            Rendering = ParticleRenderMode.Custom,
            Layer = layerMode == LayerBehind ? OverlayLayer.BehindText : OverlayLayer.AboveText,
            SeedStreamKey = "hanabi-cursor-embers",
            Motion = ParticleMotion.ConstantVelocity,
        };

        var cursorPlan = new CursorEmissionPlan(
            CursorEmbersId,
            new RateTrack([new RateSegment(fullRange, rate, rate)], [fullRange]),
            cursorSpec,
            CursorAnchorMode.AdvanceCenter,
            BridgePolicy.Jump);

        // 在每个词起唱时刻触发微型花火绽放
        var loadRange = new TimeRange(0, endUs + 1_500_000L);
        var presentationLoads = source.Indexes.Presentations.GetRange(loadRange, new SourceFilter.Project());
        var selector = new TimelineSelector(TimelineEventKind.TokenStarted, new TimelineScope.Project());
        var burstRows = ImmutableArray.CreateBuilder<BurstEventRow>();

        if (burstCount > 0)
        {
            long burstLifeUs = Math.Clamp((long)(lifeUs * 1.15), 350_000L, 3_400_000L);
            var burstSpec = new ParticleSpec
            {
                LifetimeUs = burstLifeUs,
                SizePx = Math.Max(3.5, sparkSizePx * 1.15),
                Color = coreColor,
                SpreadPx = 0.0,
                TrailDurationUs = 0,
                Velocity = Vector2.Zero,
                Rendering = ParticleRenderMode.Custom,
                Layer = layerMode == LayerBehind ? OverlayLayer.BehindText : OverlayLayer.AboveText,
                SeedStreamKey = "hanabi-token-burst",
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
                        burstCount,
                        new BurstAnchor.SourceToken(ev.TokenId),
                        burstSpec));
                }
            }
        }

        var burstPlan = new EventBurstPlan(TokenHanabiId, selector, burstRows.ToImmutable());

        return new HanabiEmberData(
            source.Resources.GetVector("hanabi-spark"),
            lifeUs,
            trailSec,
            sparkSizePx,
            heightScale,
            burstSpeedPx,
            gravityPx,
            drag,
            twinkleStrength,
            canvasScale,
            colorA,
            colorB,
            coreColor,
            layerMode)
        {
            Particles = new ParticleSchedule([cursorPlan], [burstPlan]),
            VisualOutputs =
            [
                new VisualOutputDeclaration(TrailsBehindId, VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
                new VisualOutputDeclaration(TrailsAboveId, VisualPrimitiveKind.Segments, OverlayLayer.AboveText),
                new VisualOutputDeclaration(SparksBehindId, VisualPrimitiveKind.Dots, OverlayLayer.BehindText),
                new VisualOutputDeclaration(SparksAboveId, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
                new VisualOutputDeclaration(FlaresBehindId, VisualPrimitiveKind.Paths, OverlayLayer.BehindText, VisualResourceKind.SvgVector),
                new VisualOutputDeclaration(FlaresAboveId, VisualPrimitiveKind.Paths, OverlayLayer.AboveText, VisualResourceKind.SvgVector),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, HanabiEmberData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, HanabiEmberData d, VisualOutput output)
    {
        var alive = frame.Particles.Alive;
        if (alive.Length == 0)
        {
            EmitEmpty(output);
            return;
        }

        int capBehind = d.LayerMode == LayerAbove ? 0 : alive.Length;
        int capAbove = d.LayerMode == LayerBehind ? 0 : alive.Length;

        var trailsBehind = ImmutableArray.CreateBuilder<Segment>(capBehind * TrailSubSteps);
        var trailsAbove = ImmutableArray.CreateBuilder<Segment>(capAbove * TrailSubSteps);
        var sparksBehind = ImmutableArray.CreateBuilder<Dot>(capBehind * 2);
        var sparksAbove = ImmutableArray.CreateBuilder<Dot>(capAbove * 2);
        var flaresBehind = ImmutableArray.CreateBuilder<VectorVisual>(capBehind);
        var flaresAbove = ImmutableArray.CreateBuilder<VectorVisual>(capAbove);

        long now = frame.TimeUs;
        double scale = d.CanvasScale;

        for (int i = 0; i < alive.Length; i++)
        {
            var particle = alive[i];
            bool isBurst = particle.Id.EmitterId == TokenHanabiId;
            if (!isBurst && particle.Id.EmitterId != CursorEmbersId)
                continue;

            long ageUs = now - particle.BirthUs;
            if (ageUs < 0L)
                continue;

            long life = Math.Max(1L, particle.DeathUs - particle.BirthUs);
            double age01 = Math.Clamp(ageUs / (double)life, 0.0, 1.0);
            if (age01 >= 0.999)
                continue;

            double ageSec = ageUs / 1_000_000.0;
            ulong seed = ComputeParticleSeed(particle);

            double rA = frame.Random.GetUnitDouble("hanabi-a", seed);
            double rB = frame.Random.GetUnitDouble("hanabi-b", seed);
            double rC = frame.Random.GetUnitDouble("hanabi-c", seed);
            double rD = frame.Random.GetUnitDouble("hanabi-d", seed);
            double rE = frame.Random.GetUnitDouble("hanabi-e", seed);
            double rF = frame.Random.GetUnitDouble("hanabi-f", seed);
            double rLayer = frame.Random.GetUnitDouble("hanabi-layer", seed);

            EmberMotionParams mp;
            if (isBurst)
            {
                // 微型烟火放射花冠：均匀分布带自然扰动，略偏上方绽开后垂柳般弯落
                int ordinal = particle.Id.Origin is ParticleOrigin.Burst bOrigin ? bOrigin.ParticleOrdinal : i;
                double baseAngle = (ordinal * 2.399963229728653) + (rA - 0.5) * 0.45;
                double speed = d.BurstSpeedPx * scale * (0.62 + 0.68 * rB);
                double vx = Math.Cos(baseAngle) * speed;
                double vy = Math.Sin(baseAngle) * speed - 28.0 * scale;
                double spawnJitter = (3.0 + 7.0 * rC) * scale;
                Point2 spawn = new Point2(
                    particle.Birth.BirthPosition.X + Math.Cos(baseAngle) * spawnJitter,
                    particle.Birth.BirthPosition.Y + Math.Sin(baseAngle) * spawnJitter - 4.0 * scale);
                mp = new EmberMotionParams(
                    spawn,
                    vx,
                    vy,
                    d.Drag * (0.85 + 0.35 * rD),
                    d.GravityPx * scale * (0.85 + 0.30 * rE),
                    (rF - 0.5) * 18.0 * scale);
            }
            else
            {
                // 扫字线连续垂柳余烬：在字高范围内轻盈撒落，带微弱向后扬起的抛物弧线
                double offsetX = (rA - 0.5) * 18.0 * scale;
                double offsetY = (rB - 0.5) * 82.0 * d.HeightScale * scale;
                Point2 spawn = new Point2(
                    particle.Birth.BirthPosition.X + offsetX,
                    particle.Birth.BirthPosition.Y + offsetY);

                double vx = (-24.0 - 52.0 * rC + (rD - 0.5) * 34.0) * scale;
                double vy = (-42.0 - 44.0 * rE) * scale;
                mp = new EmberMotionParams(
                    spawn,
                    vx,
                    vy,
                    d.Drag * (0.78 + 0.45 * rF),
                    d.GravityPx * scale * (0.82 + 0.36 * rD),
                    (-8.0 + (rC - 0.5) * 20.0) * scale);
            }

            // 出生迅速闪亮，中段稳定灼烧，尾段余烬明灭渐隐
            double fadeIn = Curves.EaseOut(Math.Clamp(ageUs / 55_000.0, 0.0, 1.0));
            double fadeOut = age01 <= 0.42
                ? 1.0
                : 1.0 - Curves.EaseOut(Math.Clamp((age01 - 0.42) / 0.58, 0.0, 1.0));
            double cracklePhase = ageSec * (Math.PI * 2.0) * (6.0 + 7.0 * rE) + rF * (Math.PI * 2.0);
            double crackleBoost = 0.35 + 0.65 * age01;
            double twinkle = 1.0 - d.TwinkleStrength * crackleBoost * (0.5 - 0.5 * Math.Sin(cracklePhase));
            double alphaBase = Math.Clamp(fadeIn * fadeOut * twinkle, 0.0, 1.0);
            if (alphaBase <= 0.012)
                continue;

            // 颜色冷却曲线：刚绽放偏炽亮月白芯 -> 迅速过渡到暖金/绯霞花火色
            ColorRgba emberTone = rD < 0.58 ? d.ColorA : d.ColorB;
            double coolT = Curves.EaseOut(Math.Clamp(age01 / 0.38, 0.0, 1.0));
            ColorRgba headColor = LerpColor(d.CoreColor, emberTone, coolT * 0.78);
            ColorRgba tailColor = LerpColor(emberTone, d.ColorB, 0.32 * age01);

            bool drawAbove = d.LayerMode == LayerAbove || (d.LayerMode == LayerMixed && rLayer >= 0.45);

            double sizeFactor = (isBurst ? 0.85 : 0.65) + 0.55 * rC;
            double baseSize = d.SparkSizePx * scale * sizeFactor * (0.45 + 0.55 * fadeIn) * (0.42 + 0.58 * fadeOut);
            Point2 headPos = EvalEmberPos(mp, ageSec);

            // 1. 弯曲垂柳光丝拖尾（双层：柔光外晕 + 锐利亮芯，零分配连续收尖线段）
            double effTrailSec = Math.Min(ageSec, d.TrailSec * (isBurst ? 1.22 : 1.0));
            if (effTrailSec > 0.006)
            {
                double dt = effTrailSec / TrailSubSteps;
                Point2 prevPos = headPos;
                for (int s = 1; s <= TrailSubSteps; s++)
                {
                    double sampleT = Math.Max(0.0, ageSec - dt * s);
                    Point2 nextPos = EvalEmberPos(mp, sampleT);
                    double frac = s / (double)TrailSubSteps;
                    double taper = (1.0 - frac) * (1.0 - frac * 0.35);
                    double coreWidth = Math.Max(0.65, baseSize * (isBurst ? 0.24 : 0.20) * taper);
                    double glowWidth = Math.Max(1.4, coreWidth * 2.45);
                    double segAlpha = Math.Clamp(alphaBase * (0.90 * (1.0 - frac * 0.78)) * tailColor.Alpha, 0.0, 1.0);

                    if (segAlpha > 0.01)
                    {
                        ColorRgba segCol = LerpColor(headColor, tailColor, frac);
                        Segment glowSeg = new Segment(
                            prevPos,
                            nextPos,
                            glowWidth,
                            new ColorRgba(tailColor.Red, tailColor.Green, tailColor.Blue, Math.Clamp(segAlpha * 0.30, 0.0, 1.0)));
                        Segment coreSeg = new Segment(
                            prevPos,
                            nextPos,
                            coreWidth,
                            new ColorRgba(segCol.Red, segCol.Green, segCol.Blue, segAlpha));
                        if (drawAbove)
                        {
                            trailsAbove.Add(glowSeg);
                            trailsAbove.Add(coreSeg);
                        }
                        else
                        {
                            trailsBehind.Add(glowSeg);
                            trailsBehind.Add(coreSeg);
                        }
                    }
                    prevPos = nextPos;
                }
            }

            // 2. 柔光外晕 + 灼亮火花核心圆点
            double haloRadius = Math.Max(0.8, baseSize * 0.34);
            double coreRadius = Math.Max(0.55, baseSize * 0.16);
            Dot haloDot = new Dot(
                headPos,
                haloRadius,
                new ColorRgba(emberTone.Red, emberTone.Green, emberTone.Blue, Math.Clamp(alphaBase * 0.34 * emberTone.Alpha, 0.0, 1.0)));
            Dot coreDot = new Dot(
                headPos,
                coreRadius,
                new ColorRgba(headColor.Red, headColor.Green, headColor.Blue, Math.Clamp(alphaBase * 0.96 * headColor.Alpha, 0.0, 1.0)));
            if (drawAbove)
            {
                sparksAbove.Add(haloDot);
                sparksAbove.Add(coreDot);
            }
            else
            {
                sparksBehind.Add(haloDot);
                sparksBehind.Add(coreDot);
            }

            // 3. 较大星火与起唱花火头部叠加精致四角光芒
            if ((isBurst || rB > 0.42) && baseSize >= 3.2)
            {
                double flareSize = baseSize * (isBurst ? 1.55 : 1.15) * (0.72 + 0.28 * twinkle);
                double flareAngle = rA * Math.PI + ageSec * (rF < 0.5 ? -1.4 : 1.4);
                double flareAlpha = Math.Clamp(alphaBase * (isBurst ? 0.88 : 0.62) * headColor.Alpha, 0.0, 1.0);
                if (flareAlpha > 0.015)
                {
                    VectorVisual flareVis = new VectorVisual(
                        d.SparkVector,
                        BuildCenteredTransform(headPos, flareSize, flareAngle),
                        new ColorRgba(headColor.Red, headColor.Green, headColor.Blue, flareAlpha));
                    if (drawAbove)
                        flaresAbove.Add(flareVis);
                    else
                        flaresBehind.Add(flareVis);
                }
            }
        }

        output.DrawSegments(TrailsBehindId, trailsBehind.Count == 0 ? ImmutableArray<Segment>.Empty : trailsBehind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawSegments(TrailsAboveId, trailsAbove.Count == 0 ? ImmutableArray<Segment>.Empty : trailsAbove.ToImmutable(), OverlayLayer.AboveText);
        output.DrawDots(SparksBehindId, sparksBehind.Count == 0 ? ImmutableArray<Dot>.Empty : sparksBehind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawDots(SparksAboveId, sparksAbove.Count == 0 ? ImmutableArray<Dot>.Empty : sparksAbove.ToImmutable(), OverlayLayer.AboveText);
        output.DrawPaths(FlaresBehindId, flaresBehind.Count == 0 ? ImmutableArray<VectorVisual>.Empty : flaresBehind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawPaths(FlaresAboveId, flaresAbove.Count == 0 ? ImmutableArray<VectorVisual>.Empty : flaresAbove.ToImmutable(), OverlayLayer.AboveText);
    }

    private static void EmitEmpty(VisualOutput output)
    {
        output.DrawSegments(TrailsBehindId, ImmutableArray<Segment>.Empty, OverlayLayer.BehindText);
        output.DrawSegments(TrailsAboveId, ImmutableArray<Segment>.Empty, OverlayLayer.AboveText);
        output.DrawDots(SparksBehindId, ImmutableArray<Dot>.Empty, OverlayLayer.BehindText);
        output.DrawDots(SparksAboveId, ImmutableArray<Dot>.Empty, OverlayLayer.AboveText);
        output.DrawPaths(FlaresBehindId, ImmutableArray<VectorVisual>.Empty, OverlayLayer.BehindText);
        output.DrawPaths(FlaresAboveId, ImmutableArray<VectorVisual>.Empty, OverlayLayer.AboveText);
    }

    private static Point2 EvalEmberPos(EmberMotionParams m, double tSec)
    {
        double k = Math.Max(0.05, m.Drag);
        double dragFactor = (1.0 - Math.Exp(-k * tSec)) / k;
        double x = m.SpawnPos.X + m.Vx * dragFactor + m.BreezeX * tSec;
        double y = m.SpawnPos.Y + m.Vy * dragFactor + 0.5 * m.Gravity * tSec * tSec;
        return new Point2(x, y);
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

    private static Affine2 BuildCenteredTransform(Point2 center, double sizePx, double angleRad)
    {
        double s = Math.Max(0.8, sizePx);
        double ca = Math.Cos(angleRad) * s;
        double sa = Math.Sin(angleRad) * s;
        double tx = center.X - 0.5 * ca + 0.5 * sa;
        double ty = center.Y - 0.5 * sa - 0.5 * ca;
        return new Affine2(ca, sa, -sa, ca, tx, ty);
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
