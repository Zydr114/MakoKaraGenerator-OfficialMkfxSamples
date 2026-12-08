using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record ScanlineSnowSolidData(
    VectorHandle Sprite,
    double SizePx,
    double TravelScale,
    ColorRgba ColorA,
    ColorRgba ColorB,
    double ColorRatio,
    int LayerMode) : PreparedEffect;

/// <summary>
/// 扫字实心雪（扫字线粒子）：随播放头连续飘散柔光实心雪球，向扫字线后上方柔和摆动渐隐，
/// 支持四档景深、字高自适应缩放与文字前/后/穿插三层级绘制。
/// </summary>
public sealed class ScanlineSnowSolid : IPureKaraokeEffect<ScanlineSnowSolidData>, IPureVisualEffect<ScanlineSnowSolidData>
{
    private const int LayerAbove = 0;
    private const int LayerBehind = 1;
    private const int LayerMixed = 2;

    private static readonly EmitterId Emitter = new("scanline");
    private static readonly OutputId BehindId = new("particles-behind");
    private static readonly OutputId AboveId = new("particles-above");

    private const double Depth0 = 0.60;
    private const double Depth1 = 0.85;
    private const double Depth2 = 1.15;
    private const double Depth3 = 1.45;

    private const double LeanDegConst = -30.0;
    private const double FadeStartConst = 0.80;
    private const double RefBoxHeightPx = 56.0;

    public ScanlineSnowSolidData Declare(DeclareContext source)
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

        double rate = Math.Clamp(p.GetNumber("rate"), 1.0, 80.0);
        long lifeUs = Math.Clamp(p.GetDuration("lifeUs"), 150_000L, 3_000_000L);
        double sizePx = Math.Max(4.0, p.GetNumber("sizePx"));
        double travelScale = Math.Clamp(p.GetNumber("travelScale"), 0.5, 6.0);
        ColorRgba colorA = p.GetColor("colorA");
        ColorRgba colorB = p.GetColor("colorB");
        double colorRatio = Math.Clamp(p.GetNumber("colorRatio"), 0.0, 1.0);

        string layerEnum = p.GetEnum("layer");
        int layerMode = string.Equals(layerEnum, "behind", StringComparison.Ordinal)
            ? LayerBehind
            : string.Equals(layerEnum, "mixed", StringComparison.Ordinal)
                ? LayerMixed
                : LayerAbove;

        var fullRange = new TimeRange(0, endUs);
        var spec = new ParticleSpec
        {
            LifetimeUs = lifeUs,
            SizePx = sizePx,
            Color = colorA,
            SpreadPx = 0.0,
            TrailDurationUs = 0,
            Velocity = Vector2.Zero,
            Rendering = ParticleRenderMode.Custom,
            Layer = layerMode == LayerBehind ? OverlayLayer.BehindText : OverlayLayer.AboveText,
            SeedStreamKey = "scanline-snow-solid",
            Motion = ParticleMotion.ConstantVelocity,
        };

        var emissionPlan = new CursorEmissionPlan(
            Emitter,
            new RateTrack([new RateSegment(fullRange, rate, rate)], [fullRange]),
            spec,
            CursorAnchorMode.AdvanceCenter,
            BridgePolicy.Jump);

        return new ScanlineSnowSolidData(
            source.Resources.GetVector("snow-solid"),
            sizePx,
            travelScale,
            colorA,
            colorB,
            colorRatio,
            layerMode)
        {
            Particles = new ParticleSchedule([emissionPlan], []),
            VisualOutputs =
            [
                new VisualOutputDeclaration(BehindId, VisualPrimitiveKind.Paths, OverlayLayer.BehindText, VisualResourceKind.SvgVector),
                new VisualOutputDeclaration(AboveId, VisualPrimitiveKind.Paths, OverlayLayer.AboveText, VisualResourceKind.SvgVector),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, ScanlineSnowSolidData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, ScanlineSnowSolidData d, VisualOutput output)
    {
        var alive = frame.Particles.Alive;
        var lines = frame.FinalGeometry.Lines;
        if (alive.Length == 0 || lines.Length == 0)
        {
            output.DrawPaths(BehindId, ImmutableArray<VectorVisual>.Empty, OverlayLayer.BehindText);
            output.DrawPaths(AboveId, ImmutableArray<VectorVisual>.Empty, OverlayLayer.AboveText);
            return;
        }

        var behind = ImmutableArray.CreateBuilder<VectorVisual>(d.LayerMode == LayerAbove ? 0 : alive.Length);
        var above = ImmutableArray.CreateBuilder<VectorVisual>(d.LayerMode == LayerBehind ? 0 : alive.Length);
        long now = frame.TimeUs;
        const double pi = Math.PI;

        for (int i = 0; i < alive.Length; i++)
        {
            var particle = alive[i];
            if (particle.Id.EmitterId != Emitter)
                continue;
            if (particle.Source is not ParticleSource.Cursor cursorSrc)
                continue;

            long ageUs = now - particle.BirthUs;
            if (ageUs < 0L)
                continue;

            LineGeometrySample? lineGeom = FindLineGeometry(lines, cursorSrc.BindingId);
            if (lineGeom is null)
                continue;

            long life = Math.Max(1L, particle.DeathUs - particle.BirthUs);
            double age01 = Math.Clamp(ageUs / (double)life, 0.0, 1.0);
            if (age01 <= 0.0 || age01 >= 1.0)
                continue;

            ulong seed = ComputeParticleSeed(particle);
            double u1 = frame.Random.GetUnitDouble("u1", seed);
            double u2 = frame.Random.GetUnitDouble("u2", seed);
            double u3 = frame.Random.GetUnitDouble("u3", seed);
            double u4 = frame.Random.GetUnitDouble("u4", seed);
            double u5 = frame.Random.GetUnitDouble("u5", seed);
            double rColor = frame.Random.GetUnitDouble("color", seed);
            double rLayer = frame.Random.GetUnitDouble("layer", seed);

            Rect2 box = lineGeom.BaseGeometry.InkBounds is { Width: > 1.0, Height: > 1.0 } ink
                ? ink
                : lineGeom.BaseGeometry.AdvanceBounds;
            Point2 boxCenter = box.Center;
            Vector2 worldRightVec = lineGeom.BaseGeometry.MapVectorAt(boxCenter, new Vector2(1.0, 0.0));
            Vector2 worldDownVec = lineGeom.BaseGeometry.MapVectorAt(boxCenter, new Vector2(0.0, Math.Max(8.0, box.Height)));
            double worldBoxH = Math.Max(8.0, Math.Sqrt(worldDownVec.X * worldDownVec.X + worldDownVec.Y * worldDownVec.Y));
            double rightLen = Math.Sqrt(worldRightVec.X * worldRightVec.X + worldRightVec.Y * worldRightVec.Y);
            double axX = rightLen > 1e-6 ? worldRightVec.X / rightLen : 1.0;
            double axY = rightLen > 1e-6 ? worldRightVec.Y / rightLen : 0.0;
            double ayX = worldDownVec.X / worldBoxH;
            double ayY = worldDownVec.Y / worldBoxH;
            double lineAngleRad = Math.Atan2(axY, axX);

            double sizeScale = Math.Clamp(worldBoxH / RefBoxHeightPx, 0.4, 6.0);
            double effSizePx = d.SizePx * sizeScale;

            double p = age01;
            double eased = 1.0 - (1.0 - p) * (1.0 - p);
            double travel = effSizePx * d.TravelScale;

            int depthIndex = (int)((seed >> 5) % 4UL);
            double depth = depthIndex == 0 ? Depth0 : depthIndex == 1 ? Depth1 : depthIndex == 2 ? Depth2 : Depth3;
            double baseSize = effSizePx * depth * (0.90 + 0.20 * u2);
            double fadeIn = Math.Min(age01 / 0.10, 1.0);

            double drift = -travel * (0.50 + 0.30 * u3) * eased;
            double rise = worldBoxH * (0.20 + 0.42 * u2) * eased;
            double sway = Math.Sin((u3 + p * (0.50 + 0.22 * u5)) * 2.0 * pi) * effSizePx * (0.24 + 0.10 * u1);
            double localDx = drift + sway;
            double localDy = (u1 - 0.5) * worldBoxH * 0.92 - rise - Math.Abs(sway) * 0.30;
            double x = particle.Birth.BirthPosition.X + axX * localDx + ayX * localDy;
            double y = particle.Birth.BirthPosition.Y + axY * localDx + ayY * localDy;

            double angleDeg = u3 * 360.0 + p * (100.0 + 180.0 * u5) * (u4 >= 0.5 ? 1.0 : -1.0) + LeanDegConst;
            double size = baseSize * (0.90 + 0.10 * Math.Sin(pi * p));
            double alphaMul = fadeIn * FadeOutSmooth(age01, FadeStartConst);

            if (size <= 0.8 || alphaMul <= 0.01)
                continue;

            ColorRgba picked = rColor < d.ColorRatio ? d.ColorA : d.ColorB;
            double alpha = Math.Clamp(picked.Alpha * alphaMul, 0.0, 1.0);
            if (alpha <= 0.01)
                continue;

            ColorRgba tint = new ColorRgba(picked.Red, picked.Green, picked.Blue, alpha);
            VectorVisual visual = new VectorVisual(
                d.Sprite,
                BuildCenteredTransform(new Point2(x, y), size, angleDeg * (pi / 180.0) + lineAngleRad),
                tint);

            bool drawAbove = d.LayerMode == LayerAbove || (d.LayerMode == LayerMixed && rLayer >= 0.5);
            if (drawAbove)
                above.Add(visual);
            else
                behind.Add(visual);
        }

        output.DrawPaths(
            BehindId,
            behind.Count == 0 ? ImmutableArray<VectorVisual>.Empty : behind.ToImmutable(),
            OverlayLayer.BehindText);
        output.DrawPaths(
            AboveId,
            above.Count == 0 ? ImmutableArray<VectorVisual>.Empty : above.ToImmutable(),
            OverlayLayer.AboveText);
    }

    private static double FadeOutSmooth(double age, double start)
    {
        double t = Math.Clamp((age - start) / Math.Max(1.0 - start, 1e-6), 0.0, 1.0);
        double s = t * t * (3.0 - 2.0 * t);
        return 1.0 - s;
    }

    private static LineGeometrySample? FindLineGeometry(ImmutableArray<LineGeometrySample> lines, BindingId bindingId)
    {
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Target.BindingId == bindingId)
                return lines[i];
        }
        return null;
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
