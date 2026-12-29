using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record GildedInkData(
    Mesh2D GoldFoilMesh,
    double GoldRatio,
    double SizePx,
    double ScatterSpeed,
    ColorRgba InkColor,
    ColorRgba GoldColor,
    int LayerMode) : PreparedEffect;

public sealed class GildedInkSplatter : IPureKaraokeEffect<GildedInkData>, IPureVisualEffect<GildedInkData>
{
    private const int LayerAbove = 0;
    private const int LayerBehind = 1;
    private const int LayerMixed = 2;
    private const int MaxBatchVertices = 8192;
    private const double RefBoxHeightPx = 56.0;

    private static readonly EmitterId Emitter = new("sweep-ink-splatter");
    private static readonly OutputId GoldBehindId = new("gold-behind");
    private static readonly OutputId GoldAboveId = new("gold-above");
    private static readonly OutputId InkBehindId = new("ink-behind");
    private static readonly OutputId InkAboveId = new("ink-above");
    private static readonly OutputId StreaksBehindId = new("streaks-behind");
    private static readonly OutputId StreaksAboveId = new("streaks-above");

    public GildedInkData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        long endUs = ResolveEndUs(source);

        double rate = Math.Clamp(p.GetNumber("rate"), 6.0, 120.0);
        double goldRatio = Math.Clamp(p.GetNumber("goldRatio"), 0.0, 1.0);
        double sizePx = Math.Clamp(p.GetNumber("sizePx"), 1.5, 14.0);
        double scatterSpeed = Math.Clamp(p.GetNumber("scatterSpeed"), 20.0, 260.0);
        ColorRgba inkColor = p.GetColor("inkColor");
        ColorRgba goldColor = p.GetColor("goldColor");

        string layerEnum = p.GetEnum("layer");
        int layerMode = string.Equals(layerEnum, "behind", StringComparison.Ordinal)
            ? LayerBehind
            : string.Equals(layerEnum, "above", StringComparison.Ordinal)
                ? LayerAbove
                : LayerMixed;

        var fullRange = new TimeRange(0, endUs);
        var spec = new ParticleSpec
        {
            LifetimeUs = 780_000L,
            SizePx = sizePx * 2.0,
            Color = goldColor,
            SpreadPx = 0.0,
            TrailDurationUs = 0,
            Velocity = Vector2.Zero,
            Rendering = ParticleRenderMode.Custom,
            Layer = layerMode == LayerBehind ? OverlayLayer.BehindText : OverlayLayer.AboveText,
            SeedStreamKey = "gilded-ink-splatter",
            Motion = ParticleMotion.ConstantVelocity,
        };

        var plan = new CursorEmissionPlan(
            Emitter,
            new RateTrack([new RateSegment(fullRange, rate, rate)], [fullRange]),
            spec,
            CursorAnchorMode.AdvanceCenter,
            BridgePolicy.Jump)
        {
            Source = EmitterSource.SweepInk(),
            Attachment = Attachment.DetachAtBirth,
        };

        return new GildedInkData(
            BuildGoldFoilMesh(goldColor),
            goldRatio,
            sizePx,
            scatterSpeed,
            inkColor,
            goldColor,
            layerMode)
        {
            Particles = new ParticleSchedule([plan], []),
            VisualOutputs =
            [
                new VisualOutputDeclaration(GoldBehindId, VisualPrimitiveKind.Instances, VisualLayer.BehindText, MaxBatchVertices),
                new VisualOutputDeclaration(GoldAboveId, VisualPrimitiveKind.Instances, VisualLayer.AboveText, MaxBatchVertices),
                new VisualOutputDeclaration(InkBehindId, VisualPrimitiveKind.Dots, OverlayLayer.BehindText),
                new VisualOutputDeclaration(InkAboveId, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
                new VisualOutputDeclaration(StreaksBehindId, VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
                new VisualOutputDeclaration(StreaksAboveId, VisualPrimitiveKind.Segments, OverlayLayer.AboveText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, GildedInkData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, GildedInkData d, VisualOutput output)
    {
        var alive = frame.Particles.Alive;
        var lines = frame.FinalGeometry.Lines;
        if (alive.Length == 0)
        {
            EmitEmpty(output, d);
            return;
        }

        var goldBehind = ImmutableArray.CreateBuilder<Affine2>();
        var goldAbove = ImmutableArray.CreateBuilder<Affine2>();
        var inkBehind = ImmutableArray.CreateBuilder<Dot>();
        var inkAbove = ImmutableArray.CreateBuilder<Dot>();
        var streaksBehind = ImmutableArray.CreateBuilder<Segment>();
        var streaksAbove = ImmutableArray.CreateBuilder<Segment>();
        long now = frame.TimeUs;

        for (int i = 0; i < alive.Length; i++)
        {
            var particle = alive[i];
            if (particle.Id.EmitterId != Emitter) continue;

            long ageUs = now - particle.BirthUs;
            if (ageUs < 0L) continue;

            long life = Math.Max(1L, particle.DeathUs - particle.BirthUs);
            double age01 = Math.Clamp(ageUs / (double)life, 0.0, 1.0);
            if (age01 <= 0.0 || age01 >= 0.99) continue;

            double scale = 1.0;
            LineGeometrySample? lineGeom = FindLineGeometry(lines, particle.Source.BindingId);
            if (lineGeom is not null)
            {
                Rect2 box = lineGeom.BaseGeometry.InkBounds is { Width: > 1.0, Height: > 1.0 } ink ? ink : lineGeom.BaseGeometry.AdvanceBounds;
                Vector2 downVec = lineGeom.BaseGeometry.MapVectorAt(box.Center, new Vector2(0.0, Math.Max(8.0, box.Height)));
                double worldBoxH = Math.Max(8.0, Math.Sqrt(downVec.X * downVec.X + downVec.Y * downVec.Y));
                scale = Math.Clamp(worldBoxH / RefBoxHeightPx, 0.4, 6.0);
            }

            double ageSec = ageUs / 1_000_000.0;
            ulong seed = ComputeParticleSeed(particle);
            double r1 = frame.Random.GetUnitDouble("r1", seed);
            double r2 = frame.Random.GetUnitDouble("r2", seed);
            double r3 = frame.Random.GetUnitDouble("r3", seed);
            double r4 = frame.Random.GetUnitDouble("r4", seed);
            double rLayer = frame.Random.GetUnitDouble("layer", seed);

            bool isGold = r1 < d.GoldRatio;
            double angle = (r2 - 0.5) * Math.PI * 1.45 + (r3 < 0.5 ? Math.PI : 0.0);
            double speed = d.ScatterSpeed * (0.45 + 0.85 * r3) * scale;
            const double drag = 3.6;
            double dragFactor = (1.0 - Math.Exp(-drag * ageSec)) / drag;
            double gravity = (isGold ? 28.0 : 54.0) * scale;

            double dx = Math.Cos(angle) * speed * dragFactor;
            double dy = Math.Sin(angle) * speed * dragFactor + 0.5 * gravity * ageSec * ageSec;
            Point2 pos = new(particle.Birth.BirthPosition.X + dx, particle.Birth.BirthPosition.Y + dy);

            double fadeIn = Curves.EaseOut(Math.Clamp(age01 / 0.08, 0.0, 1.0));
            double fadeOut = age01 <= 0.46 ? 1.0 : 1.0 - Ease.InQuad(Math.Clamp((age01 - 0.46) / 0.54, 0.0, 1.0));
            double alphaMul = fadeIn * fadeOut;
            if (alphaMul <= 0.02) continue;

            bool drawAbove = d.LayerMode == LayerAbove || (d.LayerMode == LayerMixed && rLayer >= 0.42);

            if (isGold)
            {
                double s = d.SizePx * (1.2 + 1.4 * r4) * scale * (0.55 + 0.45 * fadeIn) * (age01 <= 0.55 ? 1.0 : Math.Max(0.05, fadeOut));
                if (s <= 1.2) continue;
                double rot = r4 * Math.PI * 2.0 + ageSec * (r2 < 0.5 ? -3.0 : 3.0);
                double tilt = Math.Max(0.28, Math.Abs(Math.Cos(r3 * Math.PI + ageSec * 4.5)));
                double c = Math.Cos(rot);
                double sn = Math.Sin(rot);
                Affine2 mat = new(c * s, sn * s, -sn * s * tilt, c * s * tilt, pos.X, pos.Y);
                if (drawAbove) goldAbove.Add(mat); else goldBehind.Add(mat);

                if (r4 > 0.65)
                {
                    Dot dust = new(pos, Math.Max(0.7, d.SizePx * 0.25 * scale), new ColorRgba(d.GoldColor.Red, d.GoldColor.Green, d.GoldColor.Blue, Math.Clamp(d.GoldColor.Alpha * alphaMul * 0.85, 0.0, 1.0)));
                    if (drawAbove) inkAbove.Add(dust); else inkBehind.Add(dust);
                }
            }
            else
            {
                double radius = Math.Max(0.8, d.SizePx * (0.35 + 0.65 * r4) * scale * (1.0 - 0.25 * age01));
                double inkAlpha = Math.Clamp(d.InkColor.Alpha * alphaMul, 0.0, 1.0);
                Dot inkDot = new(pos, radius, new ColorRgba(d.InkColor.Red, d.InkColor.Green, d.InkColor.Blue, inkAlpha));
                if (drawAbove) inkAbove.Add(inkDot); else inkBehind.Add(inkDot);

                if (age01 < 0.45 && r4 > 0.48)
                {
                    double streakLen = (6.0 + 10.0 * r3) * scale * (1.0 - age01 / 0.45);
                    Point2 tail = new(pos.X - Math.Cos(angle) * streakLen, pos.Y - Math.Sin(angle) * streakLen);
                    Segment streak = new(pos, tail, Math.Max(0.65, radius * 0.72), new ColorRgba(d.InkColor.Red, d.InkColor.Green, d.InkColor.Blue, inkAlpha * 0.72));
                    if (drawAbove) streaksAbove.Add(streak); else streaksBehind.Add(streak);
                }
            }
        }

        output.DrawInstances(GoldBehindId, d.GoldFoilMesh, goldBehind.Count == 0 ? ImmutableArray<Affine2>.Empty : goldBehind.ToImmutable());
        output.DrawInstances(GoldAboveId, d.GoldFoilMesh, goldAbove.Count == 0 ? ImmutableArray<Affine2>.Empty : goldAbove.ToImmutable());
        output.DrawDots(InkBehindId, inkBehind.Count == 0 ? ImmutableArray<Dot>.Empty : inkBehind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawDots(InkAboveId, inkAbove.Count == 0 ? ImmutableArray<Dot>.Empty : inkAbove.ToImmutable(), OverlayLayer.AboveText);
        output.DrawSegments(StreaksBehindId, streaksBehind.Count == 0 ? ImmutableArray<Segment>.Empty : streaksBehind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawSegments(StreaksAboveId, streaksAbove.Count == 0 ? ImmutableArray<Segment>.Empty : streaksAbove.ToImmutable(), OverlayLayer.AboveText);
    }

    private static void EmitEmpty(VisualOutput output, GildedInkData d)
    {
        output.DrawInstances(GoldBehindId, d.GoldFoilMesh, ImmutableArray<Affine2>.Empty);
        output.DrawInstances(GoldAboveId, d.GoldFoilMesh, ImmutableArray<Affine2>.Empty);
        output.DrawDots(InkBehindId, ImmutableArray<Dot>.Empty, OverlayLayer.BehindText);
        output.DrawDots(InkAboveId, ImmutableArray<Dot>.Empty, OverlayLayer.AboveText);
        output.DrawSegments(StreaksBehindId, ImmutableArray<Segment>.Empty, OverlayLayer.BehindText);
        output.DrawSegments(StreaksAboveId, ImmutableArray<Segment>.Empty, OverlayLayer.AboveText);
    }

    private static Mesh2D BuildGoldFoilMesh(ColorRgba gold)
    {
        ColorRgba highlight = new(
            Math.Min(1.0, gold.Red * 1.12 + 0.08),
            Math.Min(1.0, gold.Green * 1.10 + 0.08),
            Math.Min(1.0, gold.Blue * 1.05 + 0.06),
            gold.Alpha);
        var verts = ImmutableArray.Create(
            new Vertex2(new Vector2(-0.52, -0.28), new Vector2(0.0, 0.0), highlight),
            new Vertex2(new Vector2(0.42, -0.46), new Vector2(1.0, 0.0), gold),
            new Vertex2(new Vector2(0.56, 0.24), new Vector2(1.0, 1.0), highlight),
            new Vertex2(new Vector2(-0.14, 0.52), new Vector2(0.3, 1.0), gold),
            new Vertex2(new Vector2(-0.48, 0.16), new Vector2(0.0, 0.6), gold));
        var idx = ImmutableArray.Create(0, 1, 2, 0, 2, 3, 0, 3, 4);
        return new Mesh2D(verts, idx);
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
