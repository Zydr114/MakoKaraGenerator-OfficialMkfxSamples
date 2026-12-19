using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct LineFlightCue(LineId LineId, long StartUs, long DurationUs, ulong Seed);

public sealed record LiberationWingsOverlayData(
    ColorRgba FeatherColor,
    ColorRgba ButterflyColor,
    ColorRgba EmberColor,
    double Density,
    double OverlayOpacity,
    bool EnableAudioPulse,
    SpriteHandle FeatherASmall,
    SpriteHandle FeatherALarge,
    SpriteHandle FeatherBSmall,
    SpriteHandle FeatherBLarge,
    SpriteHandle ButterflySmall,
    SpriteHandle ButterflyLarge,
    ImmutableDictionary<EventId, ulong> EventSeedTable,
    ImmutableDictionary<LineId, LineFlightCue> LineCues) : PreparedEffect;

public sealed class LiberationWingsOverlay : IPureKaraokeEffect<LiberationWingsOverlayData>, IPureVisualEffect<LiberationWingsOverlayData>
{
    private const double FallbackBpm = 124.0;

    private static readonly EmitterId WingBurstEmitterId = new("wing_burst");
    private static readonly EmitterId CursorDustEmitterId = new("cursor_dust");

    private static readonly OutputId WingsBehindOut = new("wings_behind");
    private static readonly OutputId WingsAboveOut = new("wings_above");
    private static readonly OutputId EmbersOut = new("embers");
    private static readonly OutputId GlowRibbonsOut = new("glow_ribbons");

    public LiberationWingsOverlayData Declare(DeclareContext source)
    {
        ColorRgba featherColor = source.Parameters.GetColor("featherColor");
        ColorRgba butterflyColor = source.Parameters.GetColor("butterflyColor");
        ColorRgba emberColor = source.Parameters.GetColor("emberColor");
        double density = Math.Clamp(source.Parameters.GetNumber("density"), 0.3, 1.8);
        double overlayOpacity = Math.Clamp(source.Parameters.GetNumber("overlayOpacity"), 0.1, 1.0);
        bool enableAudioPulse = source.Parameters.GetBoolean("enableAudioPulse");

        SpriteHandle featherASmall = source.Resources.GetSprite("feather-a", "small");
        SpriteHandle featherALarge = source.Resources.GetSprite("feather-a", "large");
        SpriteHandle featherBSmall = source.Resources.GetSprite("feather-b", "small");
        SpriteHandle featherBLarge = source.Resources.GetSprite("feather-b", "large");
        SpriteHandle butterflySmall = source.Resources.GetSprite("butterfly", "small");
        SpriteHandle butterflyLarge = source.Resources.GetSprite("butterfly", "large");

        // 1. 逐字起唱释放“解放之羽”粒子计划（Custom 渲染，精确避开字心）
        int feathersPerToken = Math.Clamp((int)Math.Round(3.0 * density), 1, 6);
        var featherSpec = new ParticleSpec
        {
            LifetimeUs = 2_400_000L,
            SizePx = 22.0,
            Color = featherColor,
            SeedStreamKey = "liberation_feathers",
            SpreadPx = 22.0,
            Velocity = new Vector2(18.0, -34.0),
            Layer = OverlayLayer.BehindText,
            Rendering = ParticleRenderMode.Custom,
            Motion = new ParticleMotion
            {
                Acceleration = new Vector2(6.0, -10.0),
                Opacity = new ParticleAgeCurve(1.0, 0.0, new CurveValue.ControlPoints([new(0.0, 0.0), new(0.62, 0.18), new(1.0, 1.0)])),
                Size = new ParticleAgeCurve(0.82, 1.12, Curves.EaseOutCurve),
            },
        };

        var burstRows = ImmutableArray.CreateBuilder<BurstEventRow>();
        var eventSeedBuilder = ImmutableDictionary.CreateBuilder<EventId, ulong>();
        var lineCueBuilder = ImmutableDictionary.CreateBuilder<LineId, LineFlightCue>();

        var events = source.Timeline.Events;
        ulong tokenOrdinal = 0;
        ulong lineOrdinal = 0;

        for (int i = 0; i < events.Length; i++)
        {
            if (events[i] is TokenStarted started)
            {
                burstRows.Add(new BurstEventRow(
                    started.EventId,
                    feathersPerToken,
                    new BurstAnchor.SourceToken(started.TokenId),
                    featherSpec));
                if (!eventSeedBuilder.ContainsKey(started.EventId))
                {
                    eventSeedBuilder.Add(started.EventId, tokenOrdinal + 1UL);
                }
                tokenOrdinal++;
            }
            else if (events[i] is LinePerformanceStarted lineStarted)
            {
                if (!lineCueBuilder.ContainsKey(lineStarted.LineId))
                {
                    long dur = Math.Max(1_200_000L, lineStarted.PerformanceRange.EndUs - lineStarted.PerformanceRange.StartUs);
                    lineCueBuilder.Add(
                        lineStarted.LineId,
                        new LineFlightCue(lineStarted.LineId, lineStarted.TimeUs, dur, lineOrdinal + 1UL));
                    lineOrdinal++;
                }
            }
        }

        var burstPlan = new EventBurstPlan(
            WingBurstEmitterId,
            new TimelineSelector(TimelineEventKind.TokenStarted),
            burstRows.ToImmutable());

        // 2. 播放头沿线洒落轻柔月银光尘（Custom 渲染于 BehindText，不刺眼）
        long projDurUs = Math.Max(1_000_000L, source.ProjectDurationUs ?? 60_000_000L);
        var fullRange = new TimeRange(0L, projDurUs);
        double cursorRate = Math.Clamp(16.0 * density, 5.0, 32.0);
        var dustSpec = new ParticleSpec
        {
            LifetimeUs = 950_000L,
            SizePx = 4.6,
            Color = featherColor,
            SeedStreamKey = "cursor_moon_dust",
            SpreadPx = 10.0,
            Velocity = new Vector2(10.0, -24.0),
            Layer = OverlayLayer.BehindText,
            Rendering = ParticleRenderMode.Custom,
            Motion = new ParticleMotion
            {
                Acceleration = new Vector2(4.0, -12.0),
                Opacity = new ParticleAgeCurve(1.0, 0.0, Curves.EaseOutCurve),
                Size = new ParticleAgeCurve(1.0, 0.25, Curves.LinearCurve),
            },
        };

        var cursorPlan = new CursorEmissionPlan(
            CursorDustEmitterId,
            new RateTrack([new RateSegment(fullRange, cursorRate, cursorRate)], [fullRange]),
            dustSpec,
            CursorAnchorMode.Baseline,
            new BridgePolicy(TransitionMode.Bridge, 240_000L, 1_100_000L, Curves.EaseOutCurve));

        return new LiberationWingsOverlayData(
            featherColor,
            butterflyColor,
            emberColor,
            density,
            overlayOpacity,
            enableAudioPulse,
            featherASmall,
            featherALarge,
            featherBSmall,
            featherBLarge,
            butterflySmall,
            butterflyLarge,
            eventSeedBuilder.ToImmutable(),
            lineCueBuilder.ToImmutable())
        {
            Particles = new ParticleSchedule([cursorPlan], [burstPlan]),
            VisualOutputs =
            [
                new VisualOutputDeclaration(WingsBehindOut, VisualPrimitiveKind.Sprites, OverlayLayer.BehindText, VisualResourceKind.SvgAtlas),
                new VisualOutputDeclaration(WingsAboveOut, VisualPrimitiveKind.Sprites, OverlayLayer.AboveText, VisualResourceKind.SvgAtlas),
                new VisualOutputDeclaration(EmbersOut, VisualPrimitiveKind.Dots, OverlayLayer.BehindText),
                new VisualOutputDeclaration(GlowRibbonsOut, VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, LiberationWingsOverlayData data, TextOutput output)
    {
        // 100% 零侵入文字通道的正交视觉叠加包：不修改任何文字仿射、透明度或样式。
    }

    public void EvaluateVisuals(in VisualFrame frame, LiberationWingsOverlayData data, VisualOutput output)
    {
        var spritesBehind = ImmutableArray.CreateBuilder<AtlasSprite>();
        var spritesAbove = ImmutableArray.CreateBuilder<AtlasSprite>();
        var embers = ImmutableArray.CreateBuilder<Dot>();
        var ribbons = ImmutableArray.CreateBuilder<Segment>();

        double timeSec = frame.TimeUs / 1_000_000.0;
        double audioPulse = SampleAudioPulse(frame, data.EnableAudioPulse, timeSec);

        // 1. 粒子系统：羽毛爆发 + 播放头月银微尘
        RenderParticles(frame, data, audioPulse, spritesBehind, spritesAbove, embers);

        // 2. 活跃行：月影幻蝶振翅掠影 + 夜空浮升暖金微烛
        RenderLineButterfliesAndEmbers(frame, data, timeSec, audioPulse, spritesBehind, embers, ribbons);

        // 3. 播放头柔和月华基线光痕（BehindText，极克制导引阅读）
        RenderCursorGlowRibbon(frame, data, audioPulse, embers, ribbons);

        output.DrawAtlasSprites(
            WingsBehindOut,
            spritesBehind.Count == 0 ? ImmutableArray<AtlasSprite>.Empty : spritesBehind.ToImmutable(),
            OverlayLayer.BehindText);
        output.DrawAtlasSprites(
            WingsAboveOut,
            spritesAbove.Count == 0 ? ImmutableArray<AtlasSprite>.Empty : spritesAbove.ToImmutable(),
            OverlayLayer.AboveText);
        output.DrawDots(
            EmbersOut,
            embers.Count == 0 ? ImmutableArray<Dot>.Empty : embers.ToImmutable(),
            OverlayLayer.BehindText);
        output.DrawSegments(
            GlowRibbonsOut,
            ribbons.Count == 0 ? ImmutableArray<Segment>.Empty : ribbons.ToImmutable(),
            OverlayLayer.BehindText);
    }

    private static double SampleAudioPulse(in VisualFrame frame, bool enableAudioPulse, double timeSec)
    {
        if (!enableAudioPulse)
            return 0.0;

        var sample = frame.Audio.GetAt(frame.TimeUs);
        if (sample.Availability == AudioAvailability.Available && sample.Values is { } v)
        {
            return Math.Clamp(v.Pulse * 0.65 + v.BassLevel * 0.35, 0.0, 1.0);
        }

        // 无音频时按《自由の翅》约 124 BPM 平滑节拍降级
        double beatPhase = (timeSec * (FallbackBpm / 60.0)) % 1.0;
        return Math.Pow(Math.Max(0.0, 1.0 - beatPhase * 1.9), 2.0) * 0.45;
    }

    private static void RenderParticles(
        in VisualFrame frame,
        LiberationWingsOverlayData data,
        double audioPulse,
        ImmutableArray<AtlasSprite>.Builder spritesBehind,
        ImmutableArray<AtlasSprite>.Builder spritesAbove,
        ImmutableArray<Dot>.Builder embers)
    {
        var alive = frame.Particles.Alive;
        for (int i = 0; i < alive.Length; i++)
        {
            ParticleView p = alive[i];
            long lifeUs = Math.Max(1L, p.DeathUs - p.BirthUs);
            double age = Math.Clamp((frame.TimeUs - p.BirthUs) / (double)lifeUs, 0.0, 1.0);
            double ageSec = Math.Max(0.0, (frame.TimeUs - p.BirthUs) / 1_000_000.0);

            if (p.Id.EmitterId == CursorDustEmitterId)
            {
                ulong dustSeed = (ulong)(uint)(p.BirthUs ^ (i * 2654435761L));
                double rShift = frame.Random.GetUnitDouble("dust_shift", dustSeed);
                double rCol = frame.Random.GetUnitDouble("dust_col", dustSeed);

                double fadeIn = Math.Clamp(age / 0.12, 0.0, 1.0);
                double alpha = Math.Clamp(p.Color.Alpha * fadeIn * data.OverlayOpacity * 0.58, 0.0, 0.62);
                if (alpha <= 0.01)
                    continue;

                double swayX = Math.Sin(ageSec * 4.5 + rShift * Math.PI * 2.0) * 6.0;
                Point2 pos = new(p.Position.X + swayX, p.Position.Y + 6.0);
                double radius = Math.Max(1.0, p.SizePx * (0.36 + 0.24 * rShift));
                ColorRgba col = LerpColor(data.FeatherColor, data.EmberColor, rCol * 0.55, alpha);

                // 柔和外晕 + 清晰内核，不刺眼
                embers.Add(new Dot(pos, radius * 2.1, WithAlpha(col, alpha * 0.26)));
                embers.Add(new Dot(pos, radius, col));
                continue;
            }

            if (p.Id.EmitterId == WingBurstEmitterId)
            {
                ulong seedIdx = (ulong)(i + 1);
                if (p.Id.Origin is ParticleOrigin.Burst burst)
                {
                    ulong evSeed = data.EventSeedTable.ContainsKey(burst.EventId)
                        ? data.EventSeedTable[burst.EventId]
                        : 1UL;
                    seedIdx = evSeed * 37UL + (ulong)(uint)burst.ParticleOrdinal;
                }

                double rSize = frame.Random.GetUnitDouble("f_size", seedIdx);
                double rAngle = frame.Random.GetUnitDouble("f_ang", seedIdx);
                double rSpin = frame.Random.GetUnitDouble("f_spin", seedIdx);
                double rSway = frame.Random.GetUnitDouble("f_sway", seedIdx);
                double rSide = frame.Random.GetUnitDouble("f_side", seedIdx);
                double rTint = frame.Random.GetUnitDouble("f_tint", seedIdx);
                double rVar = frame.Random.GetUnitDouble("f_var", seedIdx);
                double rLayer = frame.Random.GetUnitDouble("f_layer", seedIdx);

                // 刻意偏离字心，从字框上沿或下缘外侧优雅升起
                double edgeBiasY = rSide < 0.72 ? (-28.0 - 18.0 * rSide) : (26.0 + 16.0 * (rSide - 0.72));
                double radialX = (rSide - 0.5) * 44.0 * Curves.EaseOut(Math.Min(1.0, age * 1.4));
                double phase = rSway * Math.PI * 2.0;
                double swayX = (14.0 + 14.0 * rSway) * Math.Sin(ageSec * (1.2 + 0.65 * rSway) * Math.PI * 2.0 + phase);
                double swayY = -8.0 * Math.Cos(ageSec * 1.4 + phase);

                double wx = p.Position.X + radialX + swayX;
                double wy = p.Position.Y + edgeBiasY + swayY;

                double sizePx = (22.0 + 20.0 * rSize) * (0.86 + 0.24 * Math.Min(1.0, age * 2.5)) * (1.0 + 0.06 * audioPulse);
                double spinSign = (seedIdx & 1UL) == 0UL ? 1.0 : -1.0;
                double angle = (rAngle - 0.5) * 1.4 + spinSign * (0.45 + 0.55 * rSpin) * ageSec;
                double flip = 0.48 + 0.52 * Math.Abs(Math.Cos(ageSec * (1.3 + 0.9 * rSpin) + phase));

                double fadeIn = Math.Clamp(age / 0.12, 0.0, 1.0);
                bool putAbove = rLayer > 0.76 && age > 0.24;
                double layerCap = putAbove ? 0.42 : 0.76;
                double alpha = Math.Clamp(p.Color.Alpha * fadeIn * data.OverlayOpacity * layerCap, 0.0, layerCap);
                if (alpha <= 0.01)
                    continue;

                ColorRgba tint = LerpColor(data.FeatherColor, data.ButterflyColor, rTint * 0.48, alpha);
                bool useB = rVar >= 0.48;
                bool useLarge = sizePx >= 26.0;
                SpriteHandle handle = useB
                    ? (useLarge ? data.FeatherBLarge : data.FeatherBSmall)
                    : (useLarge ? data.FeatherALarge : data.FeatherASmall);

                Affine2 xf = BuildSpriteAffine(wx, wy, sizePx, Math.Max(4.0, sizePx * flip), angle);
                if (putAbove)
                {
                    spritesAbove.Add(new AtlasSprite(handle, xf, tint));
                }
                else
                {
                    spritesBehind.Add(new AtlasSprite(handle, xf, tint));
                }
            }
        }
    }

    private static void RenderLineButterfliesAndEmbers(
        in VisualFrame frame,
        LiberationWingsOverlayData data,
        double timeSec,
        double audioPulse,
        ImmutableArray<AtlasSprite>.Builder spritesBehind,
        ImmutableArray<Dot>.Builder embers,
        ImmutableArray<Segment>.Builder ribbons)
    {
        var lines = frame.FinalGeometry.Lines;
        for (int i = 0; i < lines.Length; i++)
        {
            var lineGeom = lines[i];
            LineId lineId = lineGeom.Target.LineId;
            if (!data.LineCues.ContainsKey(lineId))
                continue;

            LineFlightCue cue = data.LineCues[lineId];
            double elapsedUs = frame.TimeUs - cue.StartUs;
            if (elapsedUs < -120_000.0)
                continue;

            Rect2 localBounds = lineGeom.BaseGeometry.AdvanceBounds;
            Point2 lineLeft = lineGeom.BaseGeometry.MapPoint(new Point2(localBounds.Left, localBounds.Center.Y));
            Point2 lineRight = lineGeom.BaseGeometry.MapPoint(new Point2(localBounds.Right, localBounds.Center.Y));
            Point2 lineCenter = lineGeom.BaseGeometry.MapPoint(localBounds.Center);
            double lineWidth = Math.Max(140.0, Math.Abs(lineRight.X - lineLeft.X));
            double lineHeight = Math.Max(48.0, localBounds.Height);

            // A. 月影幻蝶（BehindText 沿行外侧柔弧滑翔振翅，绝不遮字）
            int butterflyCount = data.Density >= 0.85 ? 2 : 1;
            for (int b = 0; b < butterflyCount; b++)
            {
                double startOffsetUs = b == 0 ? 0.0 : Math.Min(1_250_000.0, cue.DurationUs * 0.42);
                double flightDurUs = Math.Clamp(cue.DurationUs * 0.92, 1_800_000.0, 3_600_000.0);
                double localUs = elapsedUs - startOffsetUs;
                if (localUs < 0.0 || localUs > flightDurUs)
                    continue;

                double u = Math.Clamp(localUs / flightDurUs, 0.0, 1.0);
                ulong bSeed = cue.Seed * 19UL + (ulong)(b * 7 + 1);
                double dir = ((cue.Seed + (ulong)b) & 1UL) == 0UL ? 1.0 : -1.0;

                double startX = dir > 0 ? lineLeft.X - 36.0 : lineRight.X + 36.0;
                double travelX = dir * (lineWidth * (0.62 + 0.25 * b) + 90.0);
                double baseY = lineCenter.Y - lineHeight * (0.68 + 0.22 * b);

                Point2 pos = EvaluateButterflyPath(startX, baseY, travelX, dir, u, bSeed);
                Point2 prevPos = EvaluateButterflyPath(startX, baseY, travelX, dir, Math.Max(0.0, u - 0.03), bSeed);

                double fadeIn = Math.Clamp(u / 0.14, 0.0, 1.0);
                double fadeOut = Math.Clamp((1.0 - u) / 0.22, 0.0, 1.0);
                double alpha = Math.Clamp(fadeIn * fadeOut * data.OverlayOpacity * 0.76, 0.0, 0.78);
                if (alpha <= 0.01)
                    continue;

                // 振翅动画（音频重音轻推翼展与翼频，克制柔和）
                double flapHz = 4.6 + 0.9 * (bSeed % 3UL) + audioPulse * 1.4;
                double wingOpen = 0.30 + 0.70 * Math.Abs(Math.Sin(timeSec * flapHz * Math.PI + bSeed));
                double sizePx = (54.0 + 14.0 * (1 - b)) * (1.0 + 0.08 * audioPulse);

                double heading = Math.Atan2(pos.Y - prevPos.Y, pos.X - prevPos.X) + Math.PI * 0.5;
                ColorRgba tint = LerpColor(data.ButterflyColor, data.FeatherColor, 0.22 + 0.28 * wingOpen, alpha);

                Affine2 xf = BuildSpriteAffine(pos.X, pos.Y, Math.Max(6.0, sizePx * wingOpen), sizePx, heading);
                spritesBehind.Add(new AtlasSprite(data.ButterflyLarge, xf, tint));

                // 幻蝶身后极淡的 4 段月影光丝弧迹
                const int trailSegs = 4;
                for (int s = 0; s < trailSegs; s++)
                {
                    double t0 = Math.Max(0.0, u - s * 0.022);
                    double t1 = Math.Max(0.0, u - (s + 1) * 0.022);
                    if (t0 <= t1 + 1e-4)
                        break;
                    Point2 p0 = EvaluateButterflyPath(startX, baseY, travelX, dir, t0, bSeed);
                    Point2 p1 = EvaluateButterflyPath(startX, baseY, travelX, dir, t1, bSeed);
                    double segAlpha = alpha * (1.0 - s / (double)trailSegs) * 0.36;
                    if (segAlpha > 0.008)
                    {
                        ribbons.Add(new Segment(p0, p1, 1.4 - 0.22 * s, WithAlpha(data.ButterflyColor, segAlpha)));
                    }
                }
            }

            // B. OP 夜空浮升暖金微烛火花（环绕活跃行外侧，绝不遮挡笔画）
            if (elapsedUs >= -100_000.0 && elapsedUs <= cue.DurationUs + 400_000.0)
            {
                int emberCount = Math.Clamp((int)Math.Round(10.0 * data.Density), 4, 18);
                double lineAlpha = 1.0;
                if (elapsedUs < 180_000.0)
                    lineAlpha = Math.Clamp((elapsedUs + 100_000.0) / 280_000.0, 0.0, 1.0);
                else if (elapsedUs > cue.DurationUs)
                    lineAlpha = Math.Clamp(1.0 - (elapsedUs - cue.DurationUs) / 400_000.0, 0.0, 1.0);

                for (int e = 0; e < emberCount; e++)
                {
                    ulong eSeed = cue.Seed * 97UL + (ulong)(e + 1);
                    double rx = frame.Random.GetUnitDouble("emb_x", eSeed);
                    double rPhase = frame.Random.GetUnitDouble("emb_p", eSeed);
                    double rSpeed = 0.26 + 0.24 * frame.Random.GetUnitDouble("emb_s", eSeed);
                    double rRad = frame.Random.GetUnitDouble("emb_r", eSeed);

                    double cycle = (timeSec * rSpeed + rPhase) % 1.0;
                    double ex = lineLeft.X - 60.0 + (lineWidth + 120.0) * rx + Math.Sin(timeSec * 1.7 + eSeed) * 14.0;
                    // 从行下缘缓慢升到行上方夜空；经过文字中心带时主动柔和减淡保护可读性
                    double ey = (lineCenter.Y + lineHeight * 0.85) - cycle * (lineHeight * 2.55);

                    double distFromCenterY = Math.Abs(ey - lineCenter.Y);
                    double centerAvoid = Math.Clamp((distFromCenterY - lineHeight * 0.28) / (lineHeight * 0.36), 0.22, 1.0);
                    double lifeFade = Math.Sin(cycle * Math.PI);
                    double twinkle = 0.72 + 0.28 * Math.Sin(timeSec * 4.2 + eSeed * 1.7);
                    double eAlpha = Math.Clamp(lifeFade * twinkle * lineAlpha * centerAvoid * data.OverlayOpacity * 0.62, 0.0, 0.68);
                    if (eAlpha <= 0.01)
                        continue;

                    double radius = 1.5 + 1.8 * rRad + 0.45 * audioPulse;
                    Point2 ePos = new(ex, ey);
                    embers.Add(new Dot(ePos, radius * 2.5, WithAlpha(data.EmberColor, eAlpha * 0.24)));
                    embers.Add(new Dot(ePos, radius, WithAlpha(data.EmberColor, eAlpha)));
                }
            }
        }
    }

    private static void RenderCursorGlowRibbon(
        in VisualFrame frame,
        LiberationWingsOverlayData data,
        double audioPulse,
        ImmutableArray<Dot>.Builder embers,
        ImmutableArray<Segment>.Builder ribbons)
    {
        if (!frame.FinalGeometry.Playback.IsAvailable)
            return;

        var cursors = frame.FinalGeometry.Playback.GetCursors(CursorAnchorMode.Baseline);
        for (int i = 0; i < cursors.Length; i++)
        {
            PlaybackCursor cursor = cursors[i];
            Point2 basePos = new(cursor.Position.X, cursor.Position.Y + 10.0);
            double tailLen = 58.0 + 18.0 * audioPulse;
            double alpha = Math.Clamp(data.OverlayOpacity * 0.52, 0.0, 0.56);

            const int segs = 4;
            for (int s = 0; s < segs; s++)
            {
                double f0 = s / (double)segs;
                double f1 = (s + 1) / (double)segs;
                Point2 p0 = new(basePos.X - tailLen * f0, basePos.Y);
                Point2 p1 = new(basePos.X - tailLen * f1, basePos.Y);
                double segAlpha = alpha * (1.0 - f0) * 0.75;
                if (segAlpha > 0.008)
                {
                    ribbons.Add(new Segment(p0, p1, 1.8 * (1.0 - 0.55 * f0), WithAlpha(data.FeatherColor, segAlpha)));
                }
            }

            // 播放头柔光微星点（位于基线下方 10px，清晰引导且不挡字）
            embers.Add(new Dot(basePos, 5.5 + 1.8 * audioPulse, WithAlpha(data.ButterflyColor, alpha * 0.30)));
            embers.Add(new Dot(basePos, 2.3 + 0.6 * audioPulse, WithAlpha(data.FeatherColor, Math.Clamp(alpha * 1.15, 0.0, 0.80))));
        }
    }

    private static Point2 EvaluateButterflyPath(double startX, double baseY, double travelX, double dir, double u, ulong seed)
    {
        double easeX = u * 0.85 + Curves.EaseOut(u) * 0.15;
        double x = startX + travelX * easeX;
        double arcLift = -72.0 * Math.Pow(u, 0.88);
        double wave = Math.Sin(u * Math.PI * 2.5 + seed * 1.3) * 16.0 * (1.0 - 0.35 * u);
        double y = baseY + arcLift + wave - (dir > 0 ? 0.0 : 8.0);
        return new Point2(x, y);
    }

    private static Affine2 BuildSpriteAffine(double cx, double cy, double widthPx, double heightPx, double angleRad)
    {
        double w = Math.Max(1.0, widthPx);
        double h = Math.Max(1.0, heightPx);
        double cos = Math.Cos(angleRad);
        double sin = Math.Sin(angleRad);
        double a = cos * w;
        double b = sin * w;
        double c = -sin * h;
        double d = cos * h;
        double tx = cx - 0.5 * (a + c);
        double ty = cy - 0.5 * (b + d);
        return new Affine2(a, b, c, d, tx, ty);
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
