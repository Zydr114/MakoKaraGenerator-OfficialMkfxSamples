using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record NoteCursorDriftData(
    VectorHandle SingleNote,
    VectorHandle BeamedNote,
    long LifeUs,
    double SizePx,
    double BeamedRatio,
    ColorRgba ColorA,
    ColorRgba ColorB,
    double ColorRatio,
    int LayerMode,
    double EmitAngleRad,
    double SpreadAngleRad,
    double SpeedPx,
    double GravityPx,
    double Drag,
    double SpawnOffsetYPx,
    double SpawnSpreadPx,
    double SwayPx,
    double MaxTiltRad) : PreparedEffect;

/// <summary>
/// 音符飘出（扫字线粒子）：沿卡拉 OK 扫字线持续飘出单音符（♪）与连音符（♫）双造型、双色矢量粒子，
/// 支持文字后方 / 文字前方 / 前后穿插三档层级与完整的轨迹动力学调节。
/// </summary>
public sealed class NoteCursorDrift : IPureKaraokeEffect<NoteCursorDriftData>, IPureVisualEffect<NoteCursorDriftData>
{
    private const int LayerBehind = 0;
    private const int LayerAbove = 1;
    private const int LayerMixed = 2;

    private static readonly EmitterId NotesEmitterId = new("cursor-notes");
    private static readonly OutputId NotesBehindId = new("notes-behind");
    private static readonly OutputId NotesAboveId = new("notes-above");

    public NoteCursorDriftData Declare(DeclareContext source)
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
        long lifeUs = Math.Clamp(p.GetDuration("lifeUs"), 200_000L, 3_000_000L);
        double sizePx = p.GetNumber("sizePx");
        double beamedRatio = Math.Clamp(p.GetNumber("beamedRatio"), 0.0, 1.0);
        ColorRgba colorA = p.GetColor("colorA");
        ColorRgba colorB = p.GetColor("colorB");
        double colorRatio = Math.Clamp(p.GetNumber("colorRatio"), 0.0, 1.0);

        string layerEnum = p.GetEnum("layer");
        int layerMode = string.Equals(layerEnum, "above", StringComparison.Ordinal)
            ? LayerAbove
            : string.Equals(layerEnum, "mixed", StringComparison.Ordinal)
                ? LayerMixed
                : LayerBehind;

        double emitAngleRad = p.GetNumber("emitAngleDeg") * (Math.PI / 180.0);
        double spreadAngleRad = p.GetNumber("spreadAngleDeg") * (Math.PI / 180.0);
        double speedPx = p.GetNumber("speedPx");
        double gravityPx = p.GetNumber("gravityPx");
        double drag = p.GetNumber("drag");
        double spawnOffsetYPx = p.GetNumber("spawnOffsetYPx");
        double spawnSpreadPx = p.GetNumber("spawnSpreadPx");
        double swayPx = p.GetNumber("swayPx");
        double maxTiltRad = p.GetNumber("maxTiltDeg") * (Math.PI / 180.0);

        var fullRange = new TimeRange(0, endUs);

        var noteSpec = new ParticleSpec
        {
            LifetimeUs = lifeUs,
            SizePx = Math.Max(4.0, sizePx),
            Color = colorA,
            SpreadPx = 0.0,
            TrailDurationUs = 0,
            Velocity = Vector2.Zero,
            Rendering = ParticleRenderMode.Custom,
            Layer = layerMode == LayerAbove ? OverlayLayer.AboveText : OverlayLayer.BehindText,
            SeedStreamKey = "note-cursor-drift",
            Motion = ParticleMotion.ConstantVelocity,
        };

        var emissionPlan = new CursorEmissionPlan(
            NotesEmitterId,
            new RateTrack([new RateSegment(fullRange, rate, rate)], [fullRange]),
            noteSpec,
            CursorAnchorMode.AdvanceCenter,
            BridgePolicy.Jump);

        return new NoteCursorDriftData(
            source.Resources.GetVector("note-single"),
            source.Resources.GetVector("note-beamed"),
            lifeUs,
            sizePx,
            beamedRatio,
            colorA,
            colorB,
            colorRatio,
            layerMode,
            emitAngleRad,
            spreadAngleRad,
            speedPx,
            gravityPx,
            drag,
            spawnOffsetYPx,
            spawnSpreadPx,
            swayPx,
            maxTiltRad)
        {
            Particles = new ParticleSchedule([emissionPlan], []),
            VisualOutputs =
            [
                new VisualOutputDeclaration(NotesBehindId, VisualPrimitiveKind.Paths, OverlayLayer.BehindText, VisualResourceKind.SvgVector),
                new VisualOutputDeclaration(NotesAboveId, VisualPrimitiveKind.Paths, OverlayLayer.AboveText, VisualResourceKind.SvgVector),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, NoteCursorDriftData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, NoteCursorDriftData d, VisualOutput output)
    {
        var alive = frame.Particles.Alive;
        if (alive.Length == 0)
        {
            output.DrawPaths(NotesBehindId, ImmutableArray<VectorVisual>.Empty, OverlayLayer.BehindText);
            output.DrawPaths(NotesAboveId, ImmutableArray<VectorVisual>.Empty, OverlayLayer.AboveText);
            return;
        }

        var behindNotes = ImmutableArray.CreateBuilder<VectorVisual>(d.LayerMode == LayerAbove ? 0 : alive.Length);
        var aboveNotes = ImmutableArray.CreateBuilder<VectorVisual>(d.LayerMode == LayerBehind ? 0 : alive.Length);
        long now = frame.TimeUs;

        for (int i = 0; i < alive.Length; i++)
        {
            var particle = alive[i];
            if (particle.Id.EmitterId != NotesEmitterId)
                continue;

            long ageUs = now - particle.BirthUs;
            if (ageUs < 0L)
                continue;

            long life = Math.Max(1L, particle.DeathUs - particle.BirthUs);
            double age01 = Math.Clamp(ageUs / (double)life, 0.0, 1.0);
            double ageSec = ageUs / 1_000_000.0;

            ulong seed = ComputeParticleSeed(particle);

            double rShape = frame.Random.GetUnitDouble("note-shape", seed);
            double rColor = frame.Random.GetUnitDouble("note-color", seed);
            double rLayer = frame.Random.GetUnitDouble("note-layer", seed);
            double rAngle = frame.Random.GetUnitDouble("note-angle", seed);
            double rSpeed = frame.Random.GetUnitDouble("note-speed", seed);
            double rSize = frame.Random.GetUnitDouble("note-size", seed);
            double rSpawnX = frame.Random.GetUnitDouble("note-spawn-x", seed);
            double rSpawnY = frame.Random.GetUnitDouble("note-spawn-y", seed);
            double rSwayPhase = frame.Random.GetUnitDouble("note-sway-phase", seed);
            double rSwayFreq = frame.Random.GetUnitDouble("note-sway-freq", seed);
            double rTilt = frame.Random.GetUnitDouble("note-tilt", seed);

            // 出生偏移：默认略偏字形中线上方，小范围自然散布
            double spawnX = particle.Birth.BirthPosition.X + (rSpawnX - 0.5) * 2.0 * d.SpawnSpreadPx;
            double spawnY = particle.Birth.BirthPosition.Y + d.SpawnOffsetYPx + (rSpawnY - 0.5) * 2.0 * d.SpawnSpreadPx;

            // 速度与指数阻尼积分位移 + 重力/浮力加速度
            double dirRad = d.EmitAngleRad + (rAngle - 0.5) * 2.0 * d.SpreadAngleRad;
            double speed = d.SpeedPx * (0.72 + 0.56 * rSpeed);
            double vx = Math.Cos(dirRad) * speed;
            double vy = Math.Sin(dirRad) * speed;

            double dragIntegral = d.Drag > 1e-4
                ? (1.0 - Math.Exp(-d.Drag * ageSec)) / d.Drag
                : ageSec;

            // 柔和正弦左右摆动（出生初期平滑渐入，避免突跳）
            double swayRamp = Curves.EaseOut(Math.Clamp(ageSec / 0.24, 0.0, 1.0));
            double swayFreqHz = 1.15 + 0.85 * rSwayFreq;
            double swayWave = Math.Sin(ageSec * (Math.PI * 2.0) * swayFreqHz + rSwayPhase * (Math.PI * 2.0));
            double swayOffsetX = d.SwayPx * swayRamp * swayWave;

            double x = spawnX + vx * dragIntegral + swayOffsetX;
            double y = spawnY + vy * dragIntegral + 0.5 * d.GravityPx * ageSec * ageSec;

            // 弹跳入场 + 尾段轻盈淡出
            double popIn = Curves.EaseOut(Math.Clamp(ageUs / 110_000.0, 0.0, 1.0));
            double popOvershoot = popIn < 1.0
                ? 0.35 + 0.75 * popIn + 0.12 * Math.Sin(popIn * Math.PI)
                : 1.0;

            double fadeOut = age01 <= 0.58
                ? 1.0
                : 1.0 - Curves.EaseOut(Math.Clamp((age01 - 0.58) / 0.42, 0.0, 1.0));

            double visibility = popIn * fadeOut;
            if (visibility <= 0.01)
                continue;

            bool isBeamed = rShape < d.BeamedRatio;
            double shapeScale = isBeamed ? 1.10 : 0.96;
            double sizeJitter = 0.78 + 0.44 * rSize;
            double tailShrink = 0.74 + 0.26 * fadeOut;
            double size = d.SizePx * shapeScale * sizeJitter * popOvershoot * tailShrink;
            if (size <= 1.0)
                continue;

            // 随摆动同步轻柔摇摆倾角
            double baseTilt = (rTilt - 0.5) * 1.2 * d.MaxTiltRad;
            double rockTilt = 0.45 * d.MaxTiltRad * swayWave * swayRamp;
            double angleRad = baseTilt + rockTilt;

            ColorRgba pickedColor = rColor < d.ColorRatio ? d.ColorA : d.ColorB;
            double alpha = Math.Clamp(pickedColor.Alpha * visibility, 0.0, 1.0);
            if (alpha <= 0.01)
                continue;

            ColorRgba tint = new ColorRgba(pickedColor.Red, pickedColor.Green, pickedColor.Blue, alpha);
            VectorHandle vector = isBeamed ? d.BeamedNote : d.SingleNote;
            VectorVisual visual = new VectorVisual(vector, BuildCenteredTransform(new Point2(x, y), size, angleRad), tint);

            bool drawAbove = d.LayerMode == LayerAbove || (d.LayerMode == LayerMixed && rLayer >= 0.5);
            if (drawAbove)
                aboveNotes.Add(visual);
            else
                behindNotes.Add(visual);
        }

        output.DrawPaths(
            NotesBehindId,
            behindNotes.Count == 0 ? ImmutableArray<VectorVisual>.Empty : behindNotes.ToImmutable(),
            OverlayLayer.BehindText);
        output.DrawPaths(
            NotesAboveId,
            aboveNotes.Count == 0 ? ImmutableArray<VectorVisual>.Empty : aboveNotes.ToImmutable(),
            OverlayLayer.AboveText);
    }

    private static Affine2 BuildCenteredTransform(Point2 center, double sizePx, double angleRad)
    {
        double s = Math.Max(1.0, sizePx);
        double ca = Math.Cos(angleRad) * s;
        double sa = Math.Sin(angleRad) * s;
        double tx = center.X - 0.5 * ca + 0.5 * sa;
        double ty = center.Y - 0.5 * sa - 0.5 * ca;
        return new Affine2(ca, sa, -sa, ca, tx, ty);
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
