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
    SpriteHandle FlareSmall,
    SpriteHandle FlareLarge,
    double SparkSizePx,
    double GravityPx,
    ColorRgba ColorA,
    ColorRgba ColorB,
    int LayerMode) : PreparedEffect;

public sealed class HanabiEmberCursor : IPureKaraokeEffect<HanabiEmberData>, IPureVisualEffect<HanabiEmberData>
{
    private const int LayerAbove = 0;
    private const int LayerBehind = 1;
    private const int LayerMixed = 2;
    private const int TrailSubSteps = 5;
    private const double RefBoxHeightPx = 56.0;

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
        long endUs = ResolveEndUs(source);

        double rate = Math.Clamp(p.GetNumber("rate"), 4.0, 90.0);
        int burstCount = Math.Clamp((int)p.GetInteger("burstCount"), 0, 24);
        long lifeUs = Math.Clamp(p.GetDuration("lifeUs"), 300_000L, 2_800_000L);
        double sparkSizePx = Math.Clamp(p.GetNumber("sparkSizePx"), 4.0, 28.0);
        double gravityPx = Math.Clamp(p.GetNumber("gravityPx"), 20.0, 320.0);
        ColorRgba colorA = p.GetColor("colorA");
        ColorRgba colorB = p.GetColor("colorB");

        string layerEnum = p.GetEnum("layer");
        int layerMode = string.Equals(layerEnum, "behind", StringComparison.Ordinal)
            ? LayerBehind
            : string.Equals(layerEnum, "above", StringComparison.Ordinal)
                ? LayerAbove
                : LayerMixed;

        var fullRange = new TimeRange(0, endUs);

        var cursorSpec = new ParticleSpec
        {
            LifetimeUs = lifeUs,
            SizePx = sparkSizePx,
            Color = colorA,
            SpreadPx = 0.0,
            TrailDurationUs = 0,
            Velocity = Vector2.Zero,
            Rendering = ParticleRenderMode.Custom,
            Layer = layerMode == LayerBehind ? OverlayLayer.BehindText : OverlayLayer.AboveText,
            SeedStreamKey = "hanabi-sweep-ink",
            Motion = ParticleMotion.ConstantVelocity,
        };

        var cursorPlan = new CursorEmissionPlan(
            CursorEmbersId,
            new RateTrack([new RateSegment(fullRange, rate, rate)], [fullRange]),
            cursorSpec,
            CursorAnchorMode.AdvanceCenter,
            BridgePolicy.Jump)
        {
            Source = EmitterSource.SweepInk(),
            Attachment = Attachment.DetachAtBirth,
        };

        var loadRange = new TimeRange(0, endUs + 1_500_000L);
        var loads = source.Indexes.Presentations.GetRange(loadRange, new SourceFilter.Project());
        var selector = new TimelineSelector(TimelineEventKind.TokenStarted, new TimelineScope.Project());
        var burstRows = ImmutableArray.CreateBuilder<BurstEventRow>();

        if (burstCount > 0)
        {
            long burstLifeUs = Math.Clamp((long)(lifeUs * 1.12), 350_000L, 3_200_000L);
            var burstSpec = cursorSpec with
            {
                LifetimeUs = burstLifeUs,
                SizePx = sparkSizePx * 1.15,
                SeedStreamKey = "hanabi-token-burst",
            };

            int evCount = source.Timeline.Count(selector);
            for (int i = 0; i < evCount; i++)
            {
                if (source.Timeline.Nth(selector, i) is TokenStarted ev &&
                    HasActivePresentationLoad(loads, ev.LineId, ev.TimeUs))
                {
                    burstRows.Add(new BurstEventRow(ev.EventId, burstCount, new BurstAnchor.SourceToken(ev.TokenId), burstSpec));
                }
            }
        }

        var burstPlan = new EventBurstPlan(TokenHanabiId, selector, burstRows.ToImmutable());

        return new HanabiEmberData(
            source.Resources.GetSprite("hanabi-spark", "small"),
            source.Resources.GetSprite("hanabi-spark", "large"),
            sparkSizePx,
            gravityPx,
            colorA,
            colorB,
            layerMode)
        {
            Particles = new ParticleSchedule([cursorPlan], [burstPlan]),
            VisualOutputs =
            [
                new VisualOutputDeclaration(TrailsBehindId, VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
                new VisualOutputDeclaration(TrailsAboveId, VisualPrimitiveKind.Segments, OverlayLayer.AboveText),
                new VisualOutputDeclaration(SparksBehindId, VisualPrimitiveKind.Dots, OverlayLayer.BehindText),
                new VisualOutputDeclaration(SparksAboveId, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
                new VisualOutputDeclaration(FlaresBehindId, VisualPrimitiveKind.Sprites, OverlayLayer.BehindText, VisualResourceKind.SvgAtlas),
                new VisualOutputDeclaration(FlaresAboveId, VisualPrimitiveKind.Sprites, OverlayLayer.AboveText, VisualResourceKind.SvgAtlas),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, HanabiEmberData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, HanabiEmberData d, VisualOutput output)
    {
        var alive = frame.Particles.Alive;
        var lines = frame.FinalGeometry.Lines;
        if (alive.Length == 0)
        {
            EmitEmpty(output);
            return;
        }

        int capBehind = d.LayerMode == LayerAbove ? 0 : alive.Length;
        int capAbove = d.LayerMode == LayerBehind ? 0 : alive.Length;

        var trailsBehind = ImmutableArray.CreateBuilder<Segment>(capBehind * TrailSubSteps * 2);
        var trailsAbove = ImmutableArray.CreateBuilder<Segment>(capAbove * TrailSubSteps * 2);
        var sparksBehind = ImmutableArray.CreateBuilder<Dot>(capBehind * 2);
        var sparksAbove = ImmutableArray.CreateBuilder<Dot>(capAbove * 2);
        var flaresBehind = ImmutableArray.CreateBuilder<AtlasSprite>(capBehind);
        var flaresAbove = ImmutableArray.CreateBuilder<AtlasSprite>(capAbove);

        long now = frame.TimeUs;
        ColorRgba coreColor = new(1.0, 0.96, 0.85, 0.98);

        for (int i = 0; i < alive.Length; i++)
        {
            var particle = alive[i];
            bool isBurst = particle.Id.EmitterId == TokenHanabiId;
            if (!isBurst && particle.Id.EmitterId != CursorEmbersId) continue;

            long ageUs = now - particle.BirthUs;
            if (ageUs < 0L) continue;

            long life = Math.Max(1L, particle.DeathUs - particle.BirthUs);
            double age01 = Math.Clamp(ageUs / (double)life, 0.0, 1.0);
            if (age01 >= 0.999) continue;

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

            double rA = frame.Random.GetUnitDouble("ha", seed);
            double rB = frame.Random.GetUnitDouble("hb", seed);
            double rC = frame.Random.GetUnitDouble("hc", seed);
            double rD = frame.Random.GetUnitDouble("hd", seed);
            double rE = frame.Random.GetUnitDouble("he", seed);
            double rF = frame.Random.GetUnitDouble("hf", seed);
            double rLayer = frame.Random.GetUnitDouble("hlayer", seed);

            EmberMotionParams mp;
            if (isBurst)
            {
                int ordinal = particle.Id.Origin is ParticleOrigin.Burst bOrigin ? bOrigin.ParticleOrdinal : i;
                double baseAngle = (ordinal * 2.399963229728653) + (rA - 0.5) * 0.45;
                double speed = (95.0 + 95.0 * rB) * scale;
                double jitter = (3.0 + 7.0 * rC) * scale;
                mp = new EmberMotionParams(
                    new Point2(particle.Birth.BirthPosition.X + Math.Cos(baseAngle) * jitter, particle.Birth.BirthPosition.Y + Math.Sin(baseAngle) * jitter - 4.0 * scale),
                    Math.Cos(baseAngle) * speed,
                    Math.Sin(baseAngle) * speed - 26.0 * scale,
                    1.65 + 0.65 * rD,
                    d.GravityPx * scale * (0.85 + 0.30 * rE),
                    (rF - 0.5) * 16.0 * scale);
            }
            else
            {
                // 从真实扫字笔画交点位置发射，自带轻微切向扬散
                mp = new EmberMotionParams(
                    particle.Birth.BirthPosition,
                    (-32.0 - 54.0 * rC + (rD - 0.5) * 32.0) * scale,
                    (-48.0 - 44.0 * rE) * scale,
                    1.45 + 0.70 * rF,
                    d.GravityPx * scale * (0.82 + 0.36 * rD),
                    (-10.0 + (rC - 0.5) * 20.0) * scale);
            }

            double fadeIn = Curves.EaseOut(Math.Clamp(ageUs / 55_000.0, 0.0, 1.0));
            double fadeOut = age01 <= 0.42 ? 1.0 : 1.0 - Curves.EaseOut(Math.Clamp((age01 - 0.42) / 0.58, 0.0, 1.0));
            double cracklePhase = ageSec * (Math.PI * 2.0) * (6.0 + 7.0 * rE) + rF * (Math.PI * 2.0);
            double twinkle = 1.0 - 0.48 * (0.35 + 0.65 * age01) * (0.5 - 0.5 * Math.Sin(cracklePhase));
            double alphaBase = Math.Clamp(fadeIn * fadeOut * twinkle, 0.0, 1.0);
            if (alphaBase <= 0.012) continue;

            ColorRgba emberTone = rD < 0.58 ? d.ColorA : d.ColorB;
            double coolT = Curves.EaseOut(Math.Clamp(age01 / 0.38, 0.0, 1.0));
            ColorRgba headColor = LerpColor(coreColor, emberTone, coolT * 0.78);
            ColorRgba tailColor = LerpColor(emberTone, d.ColorB, 0.35 * age01);

            bool drawAbove = d.LayerMode == LayerAbove || (d.LayerMode == LayerMixed && rLayer >= 0.45);
            double baseSize = d.SparkSizePx * scale * ((isBurst ? 0.85 : 0.68) + 0.52 * rC) * (0.45 + 0.55 * fadeIn) * (0.42 + 0.58 * fadeOut);
            Point2 headPos = EvalEmberPos(mp, ageSec);

            double effTrailSec = Math.Min(ageSec, isBurst ? 0.24 : 0.19);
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
                    double glowWidth = Math.Max(1.4, coreWidth * 2.4);
                    double segAlpha = Math.Clamp(alphaBase * (0.90 * (1.0 - frac * 0.78)) * tailColor.Alpha, 0.0, 1.0);
                    if (segAlpha > 0.01)
                    {
                        ColorRgba segCol = LerpColor(headColor, tailColor, frac);
                        Segment glowSeg = new(prevPos, nextPos, glowWidth, new ColorRgba(tailColor.Red, tailColor.Green, tailColor.Blue, Math.Clamp(segAlpha * 0.30, 0.0, 1.0)));
                        Segment coreSeg = new(prevPos, nextPos, coreWidth, new ColorRgba(segCol.Red, segCol.Green, segCol.Blue, segAlpha));
                        if (drawAbove) { trailsAbove.Add(glowSeg); trailsAbove.Add(coreSeg); }
                        else { trailsBehind.Add(glowSeg); trailsBehind.Add(coreSeg); }
                    }
                    prevPos = nextPos;
                }
            }

            Dot haloDot = new(headPos, Math.Max(0.8, baseSize * 0.34), new ColorRgba(emberTone.Red, emberTone.Green, emberTone.Blue, Math.Clamp(alphaBase * 0.34 * emberTone.Alpha, 0.0, 1.0)));
            Dot coreDot = new(headPos, Math.Max(0.55, baseSize * 0.16), new ColorRgba(headColor.Red, headColor.Green, headColor.Blue, Math.Clamp(alphaBase * 0.96 * headColor.Alpha, 0.0, 1.0)));
            if (drawAbove) { sparksAbove.Add(haloDot); sparksAbove.Add(coreDot); }
            else { sparksBehind.Add(haloDot); sparksBehind.Add(coreDot); }

            if ((isBurst || rB > 0.44) && baseSize >= 3.2)
            {
                double flareSize = baseSize * (isBurst ? 1.55 : 1.20) * (0.72 + 0.28 * twinkle);
                double flareAngle = rA * Math.PI + ageSec * (rF < 0.5 ? -1.4 : 1.4);
                double flareAlpha = Math.Clamp(alphaBase * (isBurst ? 0.88 : 0.62) * headColor.Alpha, 0.0, 1.0);
                if (flareAlpha > 0.015)
                {
                    SpriteHandle flareSprite = flareSize > 26.0 ? d.FlareLarge : d.FlareSmall;
                    var flareVis = new AtlasSprite(flareSprite, BuildCenteredTransform(headPos, flareSize, flareAngle), new ColorRgba(headColor.Red, headColor.Green, headColor.Blue, flareAlpha));
                    if (drawAbove) flaresAbove.Add(flareVis);
                    else flaresBehind.Add(flareVis);
                }
            }
        }

        output.DrawSegments(TrailsBehindId, trailsBehind.Count == 0 ? ImmutableArray<Segment>.Empty : trailsBehind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawSegments(TrailsAboveId, trailsAbove.Count == 0 ? ImmutableArray<Segment>.Empty : trailsAbove.ToImmutable(), OverlayLayer.AboveText);
        output.DrawDots(SparksBehindId, sparksBehind.Count == 0 ? ImmutableArray<Dot>.Empty : sparksBehind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawDots(SparksAboveId, sparksAbove.Count == 0 ? ImmutableArray<Dot>.Empty : sparksAbove.ToImmutable(), OverlayLayer.AboveText);
        output.DrawAtlasSprites(FlaresBehindId, flaresBehind.Count == 0 ? ImmutableArray<AtlasSprite>.Empty : flaresBehind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawAtlasSprites(FlaresAboveId, flaresAbove.Count == 0 ? ImmutableArray<AtlasSprite>.Empty : flaresAbove.ToImmutable(), OverlayLayer.AboveText);
    }

    private static void EmitEmpty(VisualOutput output)
    {
        output.DrawSegments(TrailsBehindId, ImmutableArray<Segment>.Empty, OverlayLayer.BehindText);
        output.DrawSegments(TrailsAboveId, ImmutableArray<Segment>.Empty, OverlayLayer.AboveText);
        output.DrawDots(SparksBehindId, ImmutableArray<Dot>.Empty, OverlayLayer.BehindText);
        output.DrawDots(SparksAboveId, ImmutableArray<Dot>.Empty, OverlayLayer.AboveText);
        output.DrawAtlasSprites(FlaresBehindId, ImmutableArray<AtlasSprite>.Empty, OverlayLayer.BehindText);
        output.DrawAtlasSprites(FlaresAboveId, ImmutableArray<AtlasSprite>.Empty, OverlayLayer.AboveText);
    }

    private static Point2 EvalEmberPos(EmberMotionParams m, double tSec)
    {
        double k = Math.Max(0.05, m.Drag);
        double dragFactor = (1.0 - Math.Exp(-k * tSec)) / k;
        return new Point2(m.SpawnPos.X + m.Vx * dragFactor + m.BreezeX * tSec, m.SpawnPos.Y + m.Vy * dragFactor + 0.5 * m.Gravity * tSec * tSec);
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

    private static ColorRgba LerpColor(ColorRgba a, ColorRgba b, double t)
    {
        double u = Math.Clamp(t, 0.0, 1.0);
        return new ColorRgba(a.Red + (b.Red - a.Red) * u, a.Green + (b.Green - a.Green) * u, a.Blue + (b.Blue - a.Blue) * u, a.Alpha + (b.Alpha - a.Alpha) * u);
    }

    private static Affine2 BuildCenteredTransform(Point2 center, double sizePx, double angleRad)
    {
        double s = Math.Max(0.8, sizePx);
        double ca = Math.Cos(angleRad) * s;
        double sa = Math.Sin(angleRad) * s;
        return new Affine2(ca, sa, -sa, ca, center.X - 0.5 * ca + 0.5 * sa, center.Y - 0.5 * sa - 0.5 * ca);
    }

    private static bool HasActivePresentationLoad(ImmutableArray<SourcePresentationLoad> loads, LineId lineId, long timeUs)
    {
        for (int i = 0; i < loads.Length; i++)
            if (loads[i].Binding.LineId == lineId && loads[i].Contains(timeUs)) return true;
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
        h ^= h >> 30; h *= 0xBF58476D1CE4E5B9UL;
        h ^= h >> 27; h *= 0x94D049BB133111EBUL;
        h ^= h >> 31;
        return h;
    }
}
