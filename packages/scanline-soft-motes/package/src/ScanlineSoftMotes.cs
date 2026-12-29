using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record ScanlineSoftMotesData(
    double SizePx,
    double Softness,
    double DriftY,
    ColorRgba ColorA,
    ColorRgba ColorB,
    int LayerMode) : PreparedEffect;

public sealed class ScanlineSoftMotes : IPureKaraokeEffect<ScanlineSoftMotesData>, IPureVisualEffect<ScanlineSoftMotesData>
{
    private const int LayerAbove = 0;
    private const int LayerBehind = 1;
    private const int LayerMixed = 2;
    private const double RefBoxHeightPx = 56.0;

    private static readonly EmitterId Emitter = new("scanline");
    private static readonly OutputId BehindId = new("motes-behind");
    private static readonly OutputId AboveId = new("motes-above");

    public ScanlineSoftMotesData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        long endUs = ResolveEndUs(source);

        double rate = Math.Clamp(p.GetNumber("rate"), 4.0, 100.0);
        long lifeUs = Math.Clamp(p.GetDuration("lifeUs"), 200_000L, 3_000_000L);
        double sizePx = Math.Clamp(p.GetNumber("sizePx"), 1.5, 28.0);
        double softness = Math.Clamp(p.GetNumber("softness"), 0.0, 1.0);
        double driftY = Math.Clamp(p.GetNumber("driftY"), -120.0, 120.0);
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
            SizePx = sizePx * 2.0,
            Color = colorA,
            SpreadPx = 0.0,
            TrailDurationUs = 0,
            Velocity = Vector2.Zero,
            Rendering = ParticleRenderMode.Custom,
            Layer = layerMode == LayerBehind ? OverlayLayer.BehindText : OverlayLayer.AboveText,
            SeedStreamKey = "scanline-soft-motes",
            Motion = ParticleMotion.ConstantVelocity,
        };

        var plan = new CursorEmissionPlan(
            Emitter,
            new RateTrack([new RateSegment(fullRange, rate, rate)], [fullRange]),
            spec,
            CursorAnchorMode.AdvanceCenter,
            BridgePolicy.Jump);

        return new ScanlineSoftMotesData(sizePx, softness, driftY, colorA, colorB, layerMode)
        {
            Particles = new ParticleSchedule([plan], []),
            VisualOutputs =
            [
                new VisualOutputDeclaration(BehindId, VisualPrimitiveKind.Dots, OverlayLayer.BehindText),
                new VisualOutputDeclaration(AboveId, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, ScanlineSoftMotesData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, ScanlineSoftMotesData d, VisualOutput output)
    {
        var alive = frame.Particles.Alive;
        var lines = frame.FinalGeometry.Lines;
        if (alive.Length == 0 || lines.Length == 0)
        {
            output.DrawDots(BehindId, ImmutableArray<Dot>.Empty, OverlayLayer.BehindText);
            output.DrawDots(AboveId, ImmutableArray<Dot>.Empty, OverlayLayer.AboveText);
            return;
        }

        var behind = ImmutableArray.CreateBuilder<Dot>(d.LayerMode == LayerAbove ? 0 : alive.Length * 2);
        var above = ImmutableArray.CreateBuilder<Dot>(d.LayerMode == LayerBehind ? 0 : alive.Length * 2);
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

            double sizeScale = Math.Clamp(worldBoxH / RefBoxHeightPx, 0.4, 6.0);
            double depth = (seed % 4UL) switch { 0 => 0.55, 1 => 0.85, 2 => 1.18, _ => 1.50 };
            double eased = 1.0 - (1.0 - age01) * (1.0 - age01);

            double swayX = Math.Sin((u3 * 2.0 + ageSec * 1.9) * Math.PI) * 10.0 * sizeScale;
            double localDx = -(18.0 + 28.0 * u2) * sizeScale * eased + swayX;
            double localDy = (u1 - 0.5) * worldBoxH * 0.92 + d.DriftY * ageSec * (0.7 + 0.6 * u3) * sizeScale;

            Point2 pos = new(
                particle.Birth.BirthPosition.X + axX * localDx + ayX * localDy,
                particle.Birth.BirthPosition.Y + axY * localDx + ayY * localDy);

            double fadeIn = Curves.EaseOut(Math.Clamp(age01 / 0.14, 0.0, 1.0));
            double fadeOut = age01 <= 0.48 ? 1.0 : 1.0 - Ease.InQuad(Math.Clamp((age01 - 0.48) / 0.52, 0.0, 1.0));
            double alphaMul = fadeIn * fadeOut;

            ColorRgba picked = rCol < 0.58 ? d.ColorA : d.ColorB;
            double baseR = Math.Max(0.8, d.SizePx * sizeScale * depth * (0.72 + 0.36 * u2) * (0.65 + 0.35 * (1.0 - age01 * 0.4)));
            double coreAlpha = Math.Clamp(picked.Alpha * alphaMul * 0.72, 0.0, 1.0);
            if (coreAlpha <= 0.015) continue;

            bool drawAbove = d.LayerMode == LayerAbove || (d.LayerMode == LayerMixed && rLayer >= 0.42);
            if (d.Softness > 0.02)
            {
                double haloR = baseR * (1.35 + 0.75 * d.Softness);
                double haloAlpha = Math.Clamp(picked.Alpha * alphaMul * (0.12 + 0.16 * d.Softness), 0.0, 1.0);
                var halo = new Dot(pos, haloR, new ColorRgba(picked.Red, picked.Green, picked.Blue, haloAlpha));
                if (drawAbove) above.Add(halo);
                else behind.Add(halo);
            }

            var core = new Dot(pos, baseR * (1.0 - 0.30 * d.Softness), new ColorRgba(picked.Red, picked.Green, picked.Blue, coreAlpha));
            if (drawAbove) above.Add(core);
            else behind.Add(core);
        }

        output.DrawDots(BehindId, behind.Count == 0 ? ImmutableArray<Dot>.Empty : behind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawDots(AboveId, above.Count == 0 ? ImmutableArray<Dot>.Empty : above.ToImmutable(), OverlayLayer.AboveText);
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
