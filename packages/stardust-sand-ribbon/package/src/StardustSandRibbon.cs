using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record StardustSandData(
    double SizePx,
    double WindSpeed,
    ColorRgba ColorA,
    ColorRgba ColorB,
    int LayerMode) : PreparedEffect;

public sealed class StardustSandRibbon : IPureKaraokeEffect<StardustSandData>, IPureVisualEffect<StardustSandData>
{
    private const int LayerAbove = 0;
    private const int LayerBehind = 1;
    private const int LayerMixed = 2;
    private const double RefBoxHeightPx = 56.0;

    private static readonly EmitterId Emitter = new("sand-stream");
    private static readonly OutputId FlecksBehindId = new("flecks-behind");
    private static readonly OutputId FlecksAboveId = new("flecks-above");
    private static readonly OutputId SandBehindId = new("sand-behind");
    private static readonly OutputId SandAboveId = new("sand-above");

    public StardustSandData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        long endUs = ResolveEndUs(source);

        double rate = Math.Clamp(p.GetNumber("rate"), 12.0, 180.0);
        long lifeUs = Math.Clamp(p.GetDuration("lifeUs"), 200_000L, 2_200_000L);
        double sizePx = Math.Clamp(p.GetNumber("sizePx"), 0.8, 8.0);
        double windSpeed = Math.Clamp(p.GetNumber("windSpeed"), 10.0, 240.0);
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
            SeedStreamKey = "stardust-sand-ribbon",
            Motion = ParticleMotion.ConstantVelocity,
        };

        var bridge = new BridgePolicy(TransitionMode.Bridge, 320_000L, 900_000L, Curves.EaseInOutCurve);
        var plan = new CursorEmissionPlan(
            Emitter,
            new RateTrack([new RateSegment(fullRange, rate, rate)], [fullRange]),
            spec,
            CursorAnchorMode.AdvanceCenter,
            bridge);

        return new StardustSandData(sizePx, windSpeed, colorA, colorB, layerMode)
        {
            Particles = new ParticleSchedule([plan], []),
            VisualOutputs =
            [
                new VisualOutputDeclaration(FlecksBehindId, VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
                new VisualOutputDeclaration(FlecksAboveId, VisualPrimitiveKind.Segments, OverlayLayer.AboveText),
                new VisualOutputDeclaration(SandBehindId, VisualPrimitiveKind.Dots, OverlayLayer.BehindText),
                new VisualOutputDeclaration(SandAboveId, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, StardustSandData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, StardustSandData d, VisualOutput output)
    {
        var alive = frame.Particles.Alive;
        var lines = frame.FinalGeometry.Lines;
        if (alive.Length == 0 || lines.Length == 0)
        {
            EmitEmpty(output);
            return;
        }

        int capBehind = d.LayerMode == LayerAbove ? 0 : alive.Length;
        int capAbove = d.LayerMode == LayerBehind ? 0 : alive.Length;

        var flecksBehind = ImmutableArray.CreateBuilder<Segment>(capBehind);
        var flecksAbove = ImmutableArray.CreateBuilder<Segment>(capAbove);
        var sandBehind = ImmutableArray.CreateBuilder<Dot>(capBehind);
        var sandAbove = ImmutableArray.CreateBuilder<Dot>(capAbove);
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

            double sizeScale = Math.Clamp(worldBoxH / RefBoxHeightPx, 0.4, 6.0);
            double speedMul = 0.65 + 0.70 * u2;
            double wave = Math.Sin((u3 * 2.0 + ageSec * 2.2) * Math.PI);

            double localDx = -d.WindSpeed * ageSec * speedMul * sizeScale;
            double localDy = (u1 - 0.5) * worldBoxH * 0.88 + wave * 9.0 * sizeScale - (12.0 + 18.0 * u4) * ageSec * sizeScale;

            Point2 pos = new(
                particle.Birth.BirthPosition.X + axX * localDx + ayX * localDy,
                particle.Birth.BirthPosition.Y + axY * localDx + ayY * localDy);

            double fadeIn = Curves.EaseOut(Math.Clamp(age01 / 0.10, 0.0, 1.0));
            double fadeOut = age01 <= 0.42 ? 1.0 : 1.0 - Ease.InQuad(Math.Clamp((age01 - 0.42) / 0.58, 0.0, 1.0));
            double shimmer = 0.62 + 0.38 * Math.Sin((ageSec * (4.5 + 4.0 * u4) + u2 * 6.0) * Math.PI);
            double alphaMul = fadeIn * fadeOut * shimmer;

            ColorRgba picked = rCol < 0.62 ? d.ColorA : d.ColorB;
            double alpha = Math.Clamp(picked.Alpha * alphaMul, 0.0, 1.0);
            if (alpha <= 0.015) continue;

            double radius = Math.Max(0.6, d.SizePx * sizeScale * (0.55 + 0.75 * u3) * (1.0 - 0.35 * age01));
            ColorRgba dotCol = new(picked.Red, picked.Green, picked.Blue, alpha);
            bool drawAbove = d.LayerMode == LayerAbove || (d.LayerMode == LayerMixed && rLayer >= 0.44);

            if (drawAbove) sandAbove.Add(new Dot(pos, radius, dotCol));
            else sandBehind.Add(new Dot(pos, radius, dotCol));

            if (u4 > 0.68)
            {
                double tailLen = (6.0 + 9.0 * u2) * sizeScale * (1.0 - age01 * 0.5);
                Point2 tailPos = new(pos.X + axX * tailLen, pos.Y + ayX * tailLen);
                Segment fleck = new(pos, tailPos, Math.Max(0.55, radius * 0.9), new ColorRgba(picked.Red, picked.Green, picked.Blue, alpha * 0.55));
                if (drawAbove) flecksAbove.Add(fleck);
                else flecksBehind.Add(fleck);
            }
        }

        output.DrawSegments(FlecksBehindId, flecksBehind.Count == 0 ? ImmutableArray<Segment>.Empty : flecksBehind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawSegments(FlecksAboveId, flecksAbove.Count == 0 ? ImmutableArray<Segment>.Empty : flecksAbove.ToImmutable(), OverlayLayer.AboveText);
        output.DrawDots(SandBehindId, sandBehind.Count == 0 ? ImmutableArray<Dot>.Empty : sandBehind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawDots(SandAboveId, sandAbove.Count == 0 ? ImmutableArray<Dot>.Empty : sandAbove.ToImmutable(), OverlayLayer.AboveText);
    }

    private static void EmitEmpty(VisualOutput output)
    {
        output.DrawSegments(FlecksBehindId, ImmutableArray<Segment>.Empty, OverlayLayer.BehindText);
        output.DrawSegments(FlecksAboveId, ImmutableArray<Segment>.Empty, OverlayLayer.AboveText);
        output.DrawDots(SandBehindId, ImmutableArray<Dot>.Empty, OverlayLayer.BehindText);
        output.DrawDots(SandAboveId, ImmutableArray<Dot>.Empty, OverlayLayer.AboveText);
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
