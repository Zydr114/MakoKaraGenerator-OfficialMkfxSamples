using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record ScanlineStarData(
    SpriteHandle StarSmall,
    SpriteHandle StarLarge,
    double SizePx,
    double TwinkleStrength,
    double TravelScale,
    ColorRgba ColorA,
    ColorRgba ColorB,
    int LayerMode) : PreparedEffect;

public sealed class ScanlineStar : IPureKaraokeEffect<ScanlineStarData>, IPureVisualEffect<ScanlineStarData>
{
    private const int LayerAbove = 0;
    private const int LayerBehind = 1;
    private const int LayerMixed = 2;
    private const double RefBoxHeightPx = 56.0;

    private static readonly EmitterId Emitter = new("scanline");
    private static readonly OutputId BehindId = new("particles-behind");
    private static readonly OutputId AboveId = new("particles-above");

    public ScanlineStarData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        long endUs = ResolveEndUs(source);

        double rate = Math.Clamp(p.GetNumber("rate"), 2.0, 80.0);
        long lifeUs = Math.Clamp(p.GetDuration("lifeUs"), 180_000L, 2_500_000L);
        double sizePx = Math.Clamp(p.GetNumber("sizePx"), 6.0, 72.0);
        double twinkle = Math.Clamp(p.GetNumber("twinkleStrength"), 0.0, 0.95);
        double travelScale = Math.Clamp(p.GetNumber("travelScale"), 0.4, 5.0);
        ColorRgba colorA = p.GetColor("colorA");
        ColorRgba colorB = p.GetColor("colorB");

        string layerEnum = p.GetEnum("layer");
        int layerMode = string.Equals(layerEnum, "behind", StringComparison.Ordinal)
            ? LayerBehind
            : string.Equals(layerEnum, "above", StringComparison.Ordinal)
                ? LayerAbove
                : LayerMixed;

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
            SeedStreamKey = "scanline-star",
            Motion = ParticleMotion.ConstantVelocity,
        };

        var plan = new CursorEmissionPlan(
            Emitter,
            new RateTrack([new RateSegment(fullRange, rate, rate)], [fullRange]),
            spec,
            CursorAnchorMode.AdvanceCenter,
            BridgePolicy.Jump);

        return new ScanlineStarData(
            source.Resources.GetSprite("star4", "small"),
            source.Resources.GetSprite("star4", "large"),
            sizePx,
            twinkle,
            travelScale,
            colorA,
            colorB,
            layerMode)
        {
            Particles = new ParticleSchedule([plan], []),
            VisualOutputs =
            [
                new VisualOutputDeclaration(BehindId, VisualPrimitiveKind.Sprites, OverlayLayer.BehindText, VisualResourceKind.SvgAtlas),
                new VisualOutputDeclaration(AboveId, VisualPrimitiveKind.Sprites, OverlayLayer.AboveText, VisualResourceKind.SvgAtlas),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, ScanlineStarData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, ScanlineStarData d, VisualOutput output)
    {
        var alive = frame.Particles.Alive;
        var lines = frame.FinalGeometry.Lines;
        if (alive.Length == 0 || lines.Length == 0)
        {
            output.DrawAtlasSprites(BehindId, ImmutableArray<AtlasSprite>.Empty, OverlayLayer.BehindText);
            output.DrawAtlasSprites(AboveId, ImmutableArray<AtlasSprite>.Empty, OverlayLayer.AboveText);
            return;
        }

        var behind = ImmutableArray.CreateBuilder<AtlasSprite>(d.LayerMode == LayerAbove ? 0 : alive.Length);
        var above = ImmutableArray.CreateBuilder<AtlasSprite>(d.LayerMode == LayerBehind ? 0 : alive.Length);
        long now = frame.TimeUs;

        for (int i = 0; i < alive.Length; i++)
        {
            var particle = alive[i];
            if (particle.Id.EmitterId != Emitter) continue;

            long ageUs = now - particle.BirthUs;
            if (ageUs < 0L) continue;

            LineGeometrySample? lineGeom = FindLineGeometry(lines, particle.Source.BindingId);
            if (lineGeom is null) continue;

            long life = Math.Max(1L, particle.DeathUs - particle.BirthUs);
            double age01 = Math.Clamp(ageUs / (double)life, 0.0, 1.0);
            if (age01 <= 0.0 || age01 >= 1.0) continue;

            ulong seed = ComputeParticleSeed(particle);
            double u1 = frame.Random.GetUnitDouble("u1", seed);
            double u2 = frame.Random.GetUnitDouble("u2", seed);
            double u3 = frame.Random.GetUnitDouble("u3", seed);
            double u4 = frame.Random.GetUnitDouble("u4", seed);
            double rCol = frame.Random.GetUnitDouble("col", seed);
            double rLayer = frame.Random.GetUnitDouble("layer", seed);

            Rect2 box = lineGeom.BaseGeometry.InkBounds is { Width: > 1.0, Height: > 1.0 } ink
                ? ink
                : lineGeom.BaseGeometry.AdvanceBounds;
            Point2 boxCenter = box.Center;
            Vector2 rightVec = lineGeom.BaseGeometry.MapVectorAt(boxCenter, new Vector2(1.0, 0.0));
            Vector2 downVec = lineGeom.BaseGeometry.MapVectorAt(boxCenter, new Vector2(0.0, Math.Max(8.0, box.Height)));
            double worldBoxH = Math.Max(8.0, Math.Sqrt(downVec.X * downVec.X + downVec.Y * downVec.Y));
            double rightLen = Math.Sqrt(rightVec.X * rightVec.X + rightVec.Y * rightVec.Y);
            double axX = rightLen > 1e-6 ? rightVec.X / rightLen : 1.0;
            double axY = rightLen > 1e-6 ? rightVec.Y / rightLen : 0.0;
            double ayX = downVec.X / worldBoxH;
            double ayY = downVec.Y / worldBoxH;
            double lineAngleRad = Math.Atan2(axY, axX);

            double sizeScale = Math.Clamp(worldBoxH / RefBoxHeightPx, 0.4, 6.0);
            double effSizePx = d.SizePx * sizeScale;
            double depth = (seed % 4UL) switch { 0 => 0.58, 1 => 0.84, 2 => 1.15, _ => 1.48 };

            double eased = 1.0 - (1.0 - age01) * (1.0 - age01);
            double travel = effSizePx * d.TravelScale;
            double localDx = -travel * (0.42 + 0.38 * u3) * eased + Math.Sin((u3 + age01 * 0.9) * Math.PI * 2.0) * effSizePx * 0.22;
            double localDy = (u1 - 0.5) * worldBoxH * 0.92 - worldBoxH * (0.18 + 0.36 * u2) * eased;

            double x = particle.Birth.BirthPosition.X + axX * localDx + ayX * localDy;
            double y = particle.Birth.BirthPosition.Y + axY * localDx + ayY * localDy;

            double pulse = Math.Sin(Math.PI * Math.Min(age01 / 0.78, 1.0));
            double twinkleWave = 0.5 + 0.5 * Math.Sin((age01 * (2.6 + 1.8 * u4) + u2) * Math.PI * 2.0);
            double twinkleMul = (1.0 - d.TwinkleStrength) + d.TwinkleStrength * twinkleWave;
            double fadeIn = Math.Min(age01 / 0.10, 1.0);
            double fadeOut = Math.Pow(1.0 - age01, 0.9);
            double size = effSizePx * depth * (0.88 + 0.24 * u2) * (0.45 + 0.65 * pulse);

            ColorRgba picked = rCol < 0.56 ? d.ColorA : d.ColorB;
            double alpha = Math.Clamp(picked.Alpha * fadeIn * fadeOut * twinkleMul, 0.0, 1.0);
            if (size <= 1.0 || alpha <= 0.015) continue;

            SpriteHandle sprite = size > 36.0 ? d.StarLarge : d.StarSmall;
            double angleRad = (u3 * 0.5 + age01 * 0.45) * Math.PI + lineAngleRad;
            var atlasSprite = new AtlasSprite(
                sprite,
                BuildCenteredTransform(new Point2(x, y), size, angleRad),
                new ColorRgba(picked.Red, picked.Green, picked.Blue, alpha));

            bool drawAbove = d.LayerMode == LayerAbove || (d.LayerMode == LayerMixed && rLayer >= 0.42);
            if (drawAbove) above.Add(atlasSprite);
            else behind.Add(atlasSprite);
        }

        output.DrawAtlasSprites(BehindId, behind.Count == 0 ? ImmutableArray<AtlasSprite>.Empty : behind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawAtlasSprites(AboveId, above.Count == 0 ? ImmutableArray<AtlasSprite>.Empty : above.ToImmutable(), OverlayLayer.AboveText);
    }

    private static long ResolveEndUs(DeclareContext source)
    {
        long endUs = Math.Max(1L, source.ProjectDurationUs ?? 1L);
        var lines = source.Content.Lines;
        for (int i = 0; i < lines.Length; i++)
            if (lines[i].TimeRange is { IsValid: true } r) endUs = Math.Max(endUs, r.EndUs);
        var tokens = source.Content.Tokens;
        for (int i = 0; i < tokens.Length; i++)
            if (tokens[i].TimeRange is { IsValid: true } r) endUs = Math.Max(endUs, r.EndUs);
        return endUs;
    }

    private static LineGeometrySample? FindLineGeometry(ImmutableArray<LineGeometrySample> lines, BindingId bindingId)
    {
        for (int i = 0; i < lines.Length; i++)
            if (lines[i].Target.BindingId == bindingId) return lines[i];
        return null;
    }

    private static Affine2 BuildCenteredTransform(Point2 center, double sizePx, double angleRad)
    {
        double s = Math.Max(0.8, sizePx);
        double ca = Math.Cos(angleRad) * s;
        double sa = Math.Sin(angleRad) * s;
        return new Affine2(ca, sa, -sa, ca, center.X - 0.5 * ca + 0.5 * sa, center.Y - 0.5 * sa - 0.5 * ca);
    }

    private static ulong ComputeParticleSeed(ParticleView particle)
    {
        ulong h = unchecked((ulong)particle.BirthUs) ^ 0x9E3779B97F4A7C15UL;
        if (particle.Id.Origin is ParticleOrigin.Continuous cont)
        {
            h ^= cont.SequenceStartingAt1 * 0xBF58476D1CE4E5B9UL;
            h ^= unchecked((ulong)cont.EpisodeStartUs) * 0x94D049BB133111EBUL;
        }
        h ^= h >> 30; h *= 0xBF58476D1CE4E5B9UL;
        h ^= h >> 27; h *= 0x94D049BB133111EBUL;
        h ^= h >> 31;
        return h;
    }
}
