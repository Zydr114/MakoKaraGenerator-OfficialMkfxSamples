using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record CursorHeartGlintData(
    SpriteHandle HeartSmall,
    SpriteHandle HeartLarge,
    double SizePx,
    double RiseSpeed,
    double GlintRatio,
    ColorRgba ColorA,
    ColorRgba ColorB,
    int LayerMode) : PreparedEffect;

public sealed class CursorHeartGlint : IPureKaraokeEffect<CursorHeartGlintData>, IPureVisualEffect<CursorHeartGlintData>
{
    private const int LayerAbove = 0;
    private const int LayerBehind = 1;
    private const int LayerMixed = 2;
    private const double RefBoxHeightPx = 56.0;

    private static readonly EmitterId Emitter = new("scanline");
    private static readonly OutputId HeartsBehindId = new("hearts-behind");
    private static readonly OutputId HeartsAboveId = new("hearts-above");
    private static readonly OutputId GlintsBehindId = new("glints-behind");
    private static readonly OutputId GlintsAboveId = new("glints-above");

    public CursorHeartGlintData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        long endUs = ResolveEndUs(source);

        double rate = Math.Clamp(p.GetNumber("rate"), 2.0, 60.0);
        double sizePx = Math.Clamp(p.GetNumber("sizePx"), 8.0, 56.0);
        double riseSpeed = Math.Clamp(p.GetNumber("riseSpeed"), 6.0, 160.0);
        double glintRatio = Math.Clamp(p.GetNumber("glintRatio"), 0.0, 1.0);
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
            LifetimeUs = 880_000L,
            SizePx = sizePx,
            Color = colorA,
            SpreadPx = 0.0,
            TrailDurationUs = 0,
            Velocity = Vector2.Zero,
            Rendering = ParticleRenderMode.Custom,
            Layer = layerMode == LayerBehind ? OverlayLayer.BehindText : OverlayLayer.AboveText,
            SeedStreamKey = "cursor-heart-glint",
            Motion = ParticleMotion.ConstantVelocity,
        };

        var plan = new CursorEmissionPlan(
            Emitter,
            new RateTrack([new RateSegment(fullRange, rate, rate)], [fullRange]),
            spec,
            CursorAnchorMode.AdvanceCenter,
            BridgePolicy.Jump);

        return new CursorHeartGlintData(
            source.Resources.GetSprite("heart", "small"),
            source.Resources.GetSprite("heart", "large"),
            sizePx,
            riseSpeed,
            glintRatio,
            colorA,
            colorB,
            layerMode)
        {
            Particles = new ParticleSchedule([plan], []),
            VisualOutputs =
            [
                new VisualOutputDeclaration(HeartsBehindId, VisualPrimitiveKind.Sprites, OverlayLayer.BehindText, VisualResourceKind.SvgAtlas),
                new VisualOutputDeclaration(HeartsAboveId, VisualPrimitiveKind.Sprites, OverlayLayer.AboveText, VisualResourceKind.SvgAtlas),
                new VisualOutputDeclaration(GlintsBehindId, VisualPrimitiveKind.Dots, OverlayLayer.BehindText),
                new VisualOutputDeclaration(GlintsAboveId, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, CursorHeartGlintData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, CursorHeartGlintData d, VisualOutput output)
    {
        var alive = frame.Particles.Alive;
        var lines = frame.FinalGeometry.Lines;
        if (alive.Length == 0 || lines.Length == 0)
        {
            EmitEmpty(output);
            return;
        }

        var heartsBehind = ImmutableArray.CreateBuilder<AtlasSprite>(d.LayerMode == LayerAbove ? 0 : alive.Length);
        var heartsAbove = ImmutableArray.CreateBuilder<AtlasSprite>(d.LayerMode == LayerBehind ? 0 : alive.Length);
        var glintsBehind = ImmutableArray.CreateBuilder<Dot>(d.LayerMode == LayerAbove ? 0 : alive.Length);
        var glintsAbove = ImmutableArray.CreateBuilder<Dot>(d.LayerMode == LayerBehind ? 0 : alive.Length);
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
            double u4 = frame.Random.GetUnitDouble("u4", seed);
            double rCol = frame.Random.GetUnitDouble("col", seed);
            double rLayer = frame.Random.GetUnitDouble("layer", seed);

            Rect2 box = lineGeom.BaseGeometry.InkBounds is { Width: > 1.0, Height: > 1.0 } ink ? ink : lineGeom.BaseGeometry.AdvanceBounds;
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
            double depth = (seed % 4UL) switch { 0 => 0.60, 1 => 0.84, 2 => 1.10, _ => 1.35 };
            double sway = Math.Sin((u3 * 2.0 + ageSec * 1.8) * Math.PI) * 12.0 * sizeScale;
            double localDx = (-16.0 - 22.0 * u2) * sizeScale * ageSec + sway;
            double localDy = (u1 - 0.5) * worldBoxH * 0.84 - d.RiseSpeed * ageSec * (0.72 + 0.50 * u4) * sizeScale;

            Point2 pos = new(
                particle.Birth.BirthPosition.X + axX * localDx + ayX * localDy,
                particle.Birth.BirthPosition.Y + axY * localDx + ayY * localDy);

            double pop = 0.45 + 0.65 * Curves.EaseOut(Math.Clamp(age01 / 0.22, 0.0, 1.0));
            double fadeIn = Curves.EaseOut(Math.Clamp(age01 / 0.12, 0.0, 1.0));
            double fadeOut = age01 <= 0.50 ? 1.0 : 1.0 - Ease.InQuad(Math.Clamp((age01 - 0.50) / 0.50, 0.0, 1.0));

            ColorRgba picked = rCol < 0.72 ? d.ColorA : d.ColorB;
            double alpha = Math.Clamp(picked.Alpha * fadeIn * fadeOut, 0.0, 1.0);
            if (alpha <= 0.015) continue;

            bool drawAbove = d.LayerMode == LayerAbove || (d.LayerMode == LayerMixed && rLayer >= 0.44);
            bool isGlintDot = u4 < d.GlintRatio * 0.55;

            if (isGlintDot)
            {
                double twinkle = 0.45 + 0.55 * Math.Sin((ageSec * 6.0 + u2 * 5.0) * Math.PI);
                Dot glint = new(pos, Math.Max(1.0, 3.2 * sizeScale * depth), new ColorRgba(d.ColorB.Red, d.ColorB.Green, d.ColorB.Blue, Math.Clamp(alpha * twinkle, 0.0, 1.0)));
                if (drawAbove) glintsAbove.Add(glint);
                else glintsBehind.Add(glint);
            }
            else
            {
                double size = d.SizePx * sizeScale * depth * pop;
                SpriteHandle sprite = size > 32.0 ? d.HeartLarge : d.HeartSmall;
                double tilt = Math.Sin(ageSec * 2.5 + u3 * 4.0) * 0.22 + lineAngleRad;
                var heartVis = new AtlasSprite(sprite, BuildCenteredTransform(pos, size, tilt), new ColorRgba(picked.Red, picked.Green, picked.Blue, alpha));
                if (drawAbove) heartsAbove.Add(heartVis);
                else heartsBehind.Add(heartVis);
            }
        }

        output.DrawAtlasSprites(HeartsBehindId, heartsBehind.Count == 0 ? ImmutableArray<AtlasSprite>.Empty : heartsBehind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawAtlasSprites(HeartsAboveId, heartsAbove.Count == 0 ? ImmutableArray<AtlasSprite>.Empty : heartsAbove.ToImmutable(), OverlayLayer.AboveText);
        output.DrawDots(GlintsBehindId, glintsBehind.Count == 0 ? ImmutableArray<Dot>.Empty : glintsBehind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawDots(GlintsAboveId, glintsAbove.Count == 0 ? ImmutableArray<Dot>.Empty : glintsAbove.ToImmutable(), OverlayLayer.AboveText);
    }

    private static void EmitEmpty(VisualOutput output)
    {
        output.DrawAtlasSprites(HeartsBehindId, ImmutableArray<AtlasSprite>.Empty, OverlayLayer.BehindText);
        output.DrawAtlasSprites(HeartsAboveId, ImmutableArray<AtlasSprite>.Empty, OverlayLayer.AboveText);
        output.DrawDots(GlintsBehindId, ImmutableArray<Dot>.Empty, OverlayLayer.BehindText);
        output.DrawDots(GlintsAboveId, ImmutableArray<Dot>.Empty, OverlayLayer.AboveText);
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
