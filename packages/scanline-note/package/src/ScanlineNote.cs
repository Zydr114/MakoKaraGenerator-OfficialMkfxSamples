using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record ScanlineNoteData(
    SpriteHandle SingleSmall,
    SpriteHandle SingleLarge,
    SpriteHandle BeamedSmall,
    SpriteHandle BeamedLarge,
    double SizePx,
    double RiseSpeed,
    double SwayAmp,
    ColorRgba ColorA,
    ColorRgba ColorB,
    int LayerMode) : PreparedEffect;

public sealed class ScanlineNote : IPureKaraokeEffect<ScanlineNoteData>, IPureVisualEffect<ScanlineNoteData>
{
    private const int LayerAbove = 0;
    private const int LayerBehind = 1;
    private const int LayerMixed = 2;
    private const double RefBoxHeightPx = 56.0;

    private static readonly EmitterId Emitter = new("scanline");
    private static readonly OutputId BehindId = new("particles-behind");
    private static readonly OutputId AboveId = new("particles-above");

    public ScanlineNoteData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        long endUs = ResolveEndUs(source);

        double rate = Math.Clamp(p.GetNumber("rate"), 2.0, 70.0);
        long lifeUs = Math.Clamp(p.GetDuration("lifeUs"), 250_000L, 3_000_000L);
        double sizePx = Math.Clamp(p.GetNumber("sizePx"), 8.0, 68.0);
        double riseSpeed = Math.Clamp(p.GetNumber("riseSpeed"), 5.0, 200.0);
        double swayAmp = Math.Clamp(p.GetNumber("swayAmp"), 0.0, 48.0);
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
            SeedStreamKey = "scanline-note",
            Motion = ParticleMotion.ConstantVelocity,
        };

        var plan = new CursorEmissionPlan(
            Emitter,
            new RateTrack([new RateSegment(fullRange, rate, rate)], [fullRange]),
            spec,
            CursorAnchorMode.AdvanceCenter,
            BridgePolicy.Jump);

        return new ScanlineNoteData(
            source.Resources.GetSprite("note-single", "small"),
            source.Resources.GetSprite("note-single", "large"),
            source.Resources.GetSprite("note-beamed", "small"),
            source.Resources.GetSprite("note-beamed", "large"),
            sizePx,
            riseSpeed,
            swayAmp,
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

    public void Evaluate(in TextFrame frame, ScanlineNoteData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, ScanlineNoteData d, VisualOutput output)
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

            double ageSec = ageUs / 1_000_000.0;
            ulong seed = ComputeParticleSeed(particle);
            double u1 = frame.Random.GetUnitDouble("u1", seed);
            double u2 = frame.Random.GetUnitDouble("u2", seed);
            double u3 = frame.Random.GetUnitDouble("u3", seed);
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
            double depth = (seed % 4UL) switch { 0 => 0.62, 1 => 0.86, 2 => 1.12, _ => 1.38 };

            double swayWave = Math.Sin((u3 * 2.0 + ageSec * 2.1) * Math.PI);
            double localDx = (-22.0 - 24.0 * u2) * ageSec * sizeScale + swayWave * d.SwayAmp * sizeScale;
            double localDy = (u1 - 0.5) * worldBoxH * 0.84 - d.RiseSpeed * ageSec * (0.76 + 0.48 * u2) * sizeScale;

            double x = particle.Birth.BirthPosition.X + axX * localDx + ayX * localDy;
            double y = particle.Birth.BirthPosition.Y + axY * localDx + ayY * localDy;

            double fadeIn = Curves.EaseOut(Math.Clamp(age01 / 0.12, 0.0, 1.0));
            double fadeOut = age01 <= 0.55 ? 1.0 : 1.0 - Ease.InQuad(Math.Clamp((age01 - 0.55) / 0.45, 0.0, 1.0));
            double bouncePop = 0.72 + 0.34 * Curves.EaseOut(Math.Clamp(age01 / 0.18, 0.0, 1.0));

            ColorRgba picked = rCol < 0.52 ? d.ColorA : d.ColorB;
            double alpha = Math.Clamp(picked.Alpha * fadeIn * fadeOut, 0.0, 1.0);
            double size = d.SizePx * sizeScale * depth * bouncePop;
            if (size <= 1.0 || alpha <= 0.015) continue;

            bool useBeamed = SpriteSheet.FrameBySeed(unchecked((uint)seed), 2) == 1;
            SpriteHandle sprite = useBeamed
                ? (size > 36.0 ? d.BeamedLarge : d.BeamedSmall)
                : (size > 36.0 ? d.SingleLarge : d.SingleSmall);

            double tiltRad = swayWave * 0.24 + (u2 - 0.5) * 0.22 + lineAngleRad;
            var atlasSprite = new AtlasSprite(
                sprite,
                BuildCenteredTransform(new Point2(x, y), size, tiltRad),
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
