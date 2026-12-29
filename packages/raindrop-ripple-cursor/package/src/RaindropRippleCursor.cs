using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record RaindropRippleData(
    SpriteHandle DropSmall,
    SpriteHandle DropLarge,
    double RainAngleRad,
    double RippleRadiusPx,
    double SplashStrength,
    ColorRgba DropColor,
    ColorRgba RippleColor,
    int LayerMode) : PreparedEffect;

public sealed class RaindropRippleCursor : IPureKaraokeEffect<RaindropRippleData>, IPureVisualEffect<RaindropRippleData>
{
    private const int LayerAbove = 0;
    private const int LayerBehind = 1;
    private const int LayerMixed = 2;
    private const int RippleSegments = 24;
    private const double RefBoxHeightPx = 56.0;

    private static readonly EmitterId CursorRainId = new("cursor-rain");
    private static readonly EmitterId TokenRainId = new("token-rain");

    private static readonly OutputId StreaksBehindId = new("streaks-behind");
    private static readonly OutputId StreaksAboveId = new("streaks-above");
    private static readonly OutputId DropsBehindId = new("drops-behind");
    private static readonly OutputId DropsAboveId = new("drops-above");
    private static readonly OutputId SplashBehindId = new("splash-behind");
    private static readonly OutputId SplashAboveId = new("splash-above");

    public RaindropRippleData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        long endUs = ResolveEndUs(source);

        double rate = Math.Clamp(p.GetNumber("rate"), 2.0, 48.0);
        double rainAngleRad = Math.Clamp(p.GetNumber("rainAngleDeg"), -35.0, 35.0) * (Math.PI / 180.0);
        double rippleRadiusPx = Math.Clamp(p.GetNumber("rippleRadiusPx"), 12.0, 80.0);
        double splashStrength = Math.Clamp(p.GetNumber("splashStrength"), 0.0, 1.5);
        ColorRgba dropColor = p.GetColor("dropColor");
        ColorRgba rippleColor = p.GetColor("rippleColor");

        string layerEnum = p.GetEnum("layer");
        int layerMode = string.Equals(layerEnum, "behind", StringComparison.Ordinal)
            ? LayerBehind
            : string.Equals(layerEnum, "above", StringComparison.Ordinal)
                ? LayerAbove
                : LayerMixed;

        var fullRange = new TimeRange(0, endUs);
        const long totalLifeUs = 1_550_000L;

        var rainSpec = new ParticleSpec
        {
            LifetimeUs = totalLifeUs,
            SizePx = 12.0,
            Color = dropColor,
            SpreadPx = 0.0,
            TrailDurationUs = 0,
            Velocity = Vector2.Zero,
            Rendering = ParticleRenderMode.Custom,
            Layer = layerMode == LayerBehind ? OverlayLayer.BehindText : OverlayLayer.AboveText,
            SeedStreamKey = "raindrop-ripple-cursor",
            Motion = ParticleMotion.ConstantVelocity,
        };

        var cursorPlan = new CursorEmissionPlan(
            CursorRainId,
            new RateTrack([new RateSegment(fullRange, rate, rate)], [fullRange]),
            rainSpec,
            CursorAnchorMode.Baseline,
            BridgePolicy.Jump);

        var loadRange = new TimeRange(0, endUs + 1_500_000L);
        var loads = source.Indexes.Presentations.GetRange(loadRange, new SourceFilter.Project());
        var selector = new TimelineSelector(TimelineEventKind.TokenStarted, new TimelineScope.Project());
        var burstRows = ImmutableArray.CreateBuilder<BurstEventRow>();

        var tokenSpec = rainSpec with { SeedStreamKey = "raindrop-token-burst", Color = rippleColor };
        int evCount = source.Timeline.Count(selector);
        for (int i = 0; i < evCount; i++)
        {
            if (source.Timeline.Nth(selector, i) is TokenStarted ev && HasActivePresentationLoad(loads, ev.LineId, ev.TimeUs))
            {
                burstRows.Add(new BurstEventRow(ev.EventId, 1, new BurstAnchor.SourceToken(ev.TokenId), tokenSpec));
            }
        }

        var burstPlan = new EventBurstPlan(TokenRainId, selector, burstRows.ToImmutable());

        return new RaindropRippleData(
            source.Resources.GetSprite("raindrop", "small"),
            source.Resources.GetSprite("raindrop", "large"),
            rainAngleRad,
            rippleRadiusPx,
            splashStrength,
            dropColor,
            rippleColor,
            layerMode)
        {
            Particles = new ParticleSchedule([cursorPlan], [burstPlan]),
            VisualOutputs =
            [
                new VisualOutputDeclaration(StreaksBehindId, VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
                new VisualOutputDeclaration(StreaksAboveId, VisualPrimitiveKind.Segments, OverlayLayer.AboveText),
                new VisualOutputDeclaration(DropsBehindId, VisualPrimitiveKind.Sprites, OverlayLayer.BehindText, VisualResourceKind.SvgAtlas),
                new VisualOutputDeclaration(DropsAboveId, VisualPrimitiveKind.Sprites, OverlayLayer.AboveText, VisualResourceKind.SvgAtlas),
                new VisualOutputDeclaration(SplashBehindId, VisualPrimitiveKind.Dots, OverlayLayer.BehindText),
                new VisualOutputDeclaration(SplashAboveId, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, RaindropRippleData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, RaindropRippleData d, VisualOutput output)
    {
        var alive = frame.Particles.Alive;
        var lines = frame.FinalGeometry.Lines;
        if (alive.Length == 0 || lines.Length == 0)
        {
            EmitEmpty(output);
            return;
        }

        var streaksBehind = ImmutableArray.CreateBuilder<Segment>(alive.Length * 18);
        var streaksAbove = ImmutableArray.CreateBuilder<Segment>(alive.Length * 18);
        var dropsBehind = ImmutableArray.CreateBuilder<AtlasSprite>(alive.Length);
        var dropsAbove = ImmutableArray.CreateBuilder<AtlasSprite>(alive.Length);
        var splashBehind = ImmutableArray.CreateBuilder<Dot>(alive.Length * 4);
        var splashAbove = ImmutableArray.CreateBuilder<Dot>(alive.Length * 4);

        long now = frame.TimeUs;
        double sinAng = Math.Sin(d.RainAngleRad);
        double cosAng = Math.Cos(d.RainAngleRad);

        for (int i = 0; i < alive.Length; i++)
        {
            var particle = alive[i];
            bool isTokenDrop = particle.Id.EmitterId == TokenRainId;
            if (!isTokenDrop && particle.Id.EmitterId != CursorRainId) continue;

            long ageUs = now - particle.BirthUs;
            if (ageUs < 0L) continue;

            LineGeometrySample? lineGeom = FindLineGeometry(lines, particle.Source.BindingId);
            double scale = 1.0;
            double baselineShiftY = 0.0;
            if (lineGeom is not null)
            {
                Rect2 box = lineGeom.BaseGeometry.InkBounds is { Width: > 1.0, Height: > 1.0 } ink ? ink : lineGeom.BaseGeometry.AdvanceBounds;
                Vector2 downVec = lineGeom.BaseGeometry.MapVectorAt(box.Center, new Vector2(0.0, Math.Max(8.0, box.Height)));
                double worldBoxH = Math.Max(8.0, Math.Sqrt(downVec.X * downVec.X + downVec.Y * downVec.Y));
                scale = Math.Clamp(worldBoxH / RefBoxHeightPx, 0.4, 6.0);
                if (isTokenDrop) baselineShiftY = worldBoxH * 0.45;
            }

            ulong seed = ComputeParticleSeed(particle);
            double rX = frame.Random.GetUnitDouble("rx", seed);
            double rH = frame.Random.GetUnitDouble("rh", seed);
            double rSurf = frame.Random.GetUnitDouble("rsurf", seed);
            double rSize = frame.Random.GetUnitDouble("rsize", seed);
            double rSpeed = frame.Random.GetUnitDouble("rspeed", seed);
            double rLayer = frame.Random.GetUnitDouble("rlayer", seed);

            long dropFallUs = (long)(320_000.0 * (0.72 + 0.52 * rSpeed));
            long rippleUs = (long)(980_000.0 * (0.80 + 0.40 * rSize));

            Point2 impactPos = new(
                particle.Birth.BirthPosition.X + (rX - 0.5) * (isTokenDrop ? 42.0 : 28.0) * scale,
                particle.Birth.BirthPosition.Y + baselineShiftY + (rSurf - 0.25) * 18.0 * scale);

            double fallDist = (105.0 + 75.0 * rH) * scale;
            Point2 startPos = new(impactPos.X - sinAng * fallDist, impactPos.Y - cosAng * fallDist);

            bool dropAbove = d.LayerMode == LayerAbove || (d.LayerMode == LayerMixed && rLayer >= 0.30);
            bool rippleAbove = d.LayerMode == LayerAbove || (d.LayerMode == LayerMixed && rSurf >= 0.70);

            if (ageUs < dropFallUs)
            {
                double u = Math.Clamp(ageUs / (double)dropFallUs, 0.0, 1.0);
                double posT = u * (0.58 + 0.42 * u);
                double tailT = Math.Max(0.0, posT - (0.24 + 0.14 * rSpeed));

                Point2 headPos = LerpPoint(startPos, impactPos, posT);
                Point2 tailPos = LerpPoint(startPos, impactPos, tailT);
                Point2 midPos = LerpPoint(headPos, tailPos, 0.48);

                double dropAlpha = Math.Clamp(Curves.EaseOut(Math.Clamp(u / 0.18, 0.0, 1.0)) * d.DropColor.Alpha, 0.0, 1.0);
                double sizePx = 11.5 * scale * (0.72 + 0.50 * rSize);

                Segment s1 = new(headPos, midPos, Math.Max(0.8, sizePx * 0.14), new ColorRgba(d.DropColor.Red, d.DropColor.Green, d.DropColor.Blue, dropAlpha * 0.72));
                Segment s2 = new(midPos, tailPos, Math.Max(0.5, sizePx * 0.08), new ColorRgba(d.RippleColor.Red, d.RippleColor.Green, d.RippleColor.Blue, dropAlpha * 0.32));
                if (dropAbove) { streaksAbove.Add(s1); streaksAbove.Add(s2); }
                else { streaksBehind.Add(s1); streaksBehind.Add(s2); }

                SpriteHandle dropSprite = sizePx > 20.0 ? d.DropLarge : d.DropSmall;
                var spriteVis = new AtlasSprite(
                    dropSprite,
                    BuildStretchedDropTransform(headPos, sizePx * 0.74, sizePx * 1.22, -d.RainAngleRad),
                    new ColorRgba(d.DropColor.Red, d.DropColor.Green, d.DropColor.Blue, dropAlpha * 0.94));
                if (dropAbove) dropsAbove.Add(spriteVis);
                else dropsBehind.Add(spriteVis);
            }
            else
            {
                long ripAgeUs = ageUs - dropFallUs;
                if (ripAgeUs >= rippleUs) continue;

                double p = Math.Clamp(ripAgeUs / (double)rippleUs, 0.0, 1.0);
                double maxR = d.RippleRadiusPx * scale * (0.68 + 0.60 * rSize) * (isTokenDrop ? 1.15 : 1.0);
                const double aspect = 0.30;

                double ease1 = Curves.EaseOut(p);
                double r1 = Math.Max(2.0, maxR * (0.12 + 0.88 * ease1));
                double fade1 = Math.Pow(1.0 - p, 1.45) * Curves.EaseOut(Math.Clamp(p / 0.08, 0.0, 1.0));
                double w1 = Math.Max(0.7, (2.2 - 1.2 * ease1) * scale);

                if (fade1 > 0.015)
                {
                    if (rippleAbove) AddEllipseRipple(streaksAbove, impactPos, r1, r1 * aspect, w1, d.RippleColor, fade1 * 0.90);
                    else AddEllipseRipple(streaksBehind, impactPos, r1, r1 * aspect, w1, d.RippleColor, fade1 * 0.90);
                }

                if (p > 0.16 && p < 0.95)
                {
                    double p2 = Math.Clamp((p - 0.16) / 0.79, 0.0, 1.0);
                    double ease2 = Curves.EaseOut(p2);
                    double r2 = Math.Max(1.5, maxR * 0.68 * (0.10 + 0.90 * ease2));
                    double fade2 = Math.Pow(1.0 - p2, 1.55) * Curves.EaseOut(Math.Clamp(p2 / 0.10, 0.0, 1.0));
                    double w2 = Math.Max(0.55, (1.5 - 0.8 * ease2) * scale);
                    if (fade2 > 0.015)
                    {
                        if (rippleAbove) AddEllipseRipple(streaksAbove, impactPos, r2, r2 * aspect, w2, d.DropColor, fade2 * 0.58);
                        else AddEllipseRipple(streaksBehind, impactPos, r2, r2 * aspect, w2, d.DropColor, fade2 * 0.58);
                    }
                }

                if (d.SplashStrength > 0.02 && p < 0.46)
                {
                    double spU = Math.Clamp(p / 0.46, 0.0, 1.0);
                    double spFade = Math.Pow(1.0 - spU, 1.35) * d.SplashStrength;
                    for (int k = 0; k < 3; k++)
                    {
                        double rk = frame.Random.GetUnitDouble("splash", seed ^ ((ulong)(k + 1) * 0x9E3779B9UL));
                        double side = (k - 1) * 0.85 + (rk - 0.5) * 0.5;
                        double hopDx = side * (14.0 + 16.0 * rSize) * scale * spU;
                        double hopPeak = (11.0 + 16.0 * rk) * scale * d.SplashStrength;
                        double hopDy = -4.0 * hopPeak * spU * (1.0 - spU);
                        double beadAlpha = Math.Clamp(spFade * 0.82 * d.RippleColor.Alpha, 0.0, 1.0);
                        if (beadAlpha > 0.015)
                        {
                            var bead = new Dot(
                                new Point2(impactPos.X + hopDx, impactPos.Y + hopDy),
                                Math.Max(0.75, (2.1 - 1.0 * spU) * scale),
                                new ColorRgba(d.RippleColor.Red, d.RippleColor.Green, d.RippleColor.Blue, beadAlpha));
                            if (dropAbove) splashAbove.Add(bead);
                            else splashBehind.Add(bead);
                        }
                    }
                }
            }
        }

        output.DrawSegments(StreaksBehindId, streaksBehind.Count == 0 ? ImmutableArray<Segment>.Empty : streaksBehind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawSegments(StreaksAboveId, streaksAbove.Count == 0 ? ImmutableArray<Segment>.Empty : streaksAbove.ToImmutable(), OverlayLayer.AboveText);
        output.DrawAtlasSprites(DropsBehindId, dropsBehind.Count == 0 ? ImmutableArray<AtlasSprite>.Empty : dropsBehind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawAtlasSprites(DropsAboveId, dropsAbove.Count == 0 ? ImmutableArray<AtlasSprite>.Empty : dropsAbove.ToImmutable(), OverlayLayer.AboveText);
        output.DrawDots(SplashBehindId, splashBehind.Count == 0 ? ImmutableArray<Dot>.Empty : splashBehind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawDots(SplashAboveId, splashAbove.Count == 0 ? ImmutableArray<Dot>.Empty : splashAbove.ToImmutable(), OverlayLayer.AboveText);
    }

    private static void AddEllipseRipple(
        ImmutableArray<Segment>.Builder target,
        Point2 center,
        double rx,
        double ry,
        double width,
        ColorRgba col,
        double alphaScale)
    {
        double step = (Math.PI * 2.0) / RippleSegments;
        Point2 prev = new(center.X + rx, center.Y);
        for (int s = 1; s <= RippleSegments; s++)
        {
            double ang = s * step;
            Point2 next = new(center.X + Math.Cos(ang) * rx, center.Y + Math.Sin(ang) * ry);
            double frontBias = 0.5 + 0.5 * Math.Sin(ang - step * 0.5);
            double a = Math.Clamp(alphaScale * (0.55 + 0.45 * frontBias) * col.Alpha, 0.0, 1.0);
            if (a > 0.01)
                target.Add(new Segment(prev, next, width * (0.78 + 0.28 * frontBias), new ColorRgba(col.Red, col.Green, col.Blue, a)));
            prev = next;
        }
    }

    private static void EmitEmpty(VisualOutput output)
    {
        output.DrawSegments(StreaksBehindId, ImmutableArray<Segment>.Empty, OverlayLayer.BehindText);
        output.DrawSegments(StreaksAboveId, ImmutableArray<Segment>.Empty, OverlayLayer.AboveText);
        output.DrawAtlasSprites(DropsBehindId, ImmutableArray<AtlasSprite>.Empty, OverlayLayer.BehindText);
        output.DrawAtlasSprites(DropsAboveId, ImmutableArray<AtlasSprite>.Empty, OverlayLayer.AboveText);
        output.DrawDots(SplashBehindId, ImmutableArray<Dot>.Empty, OverlayLayer.BehindText);
        output.DrawDots(SplashAboveId, ImmutableArray<Dot>.Empty, OverlayLayer.AboveText);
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

    private static Point2 LerpPoint(Point2 a, Point2 b, double t)
        => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

    private static Affine2 BuildStretchedDropTransform(Point2 center, double widthPx, double heightPx, double angleRad)
    {
        double sx = Math.Max(0.8, widthPx);
        double sy = Math.Max(0.8, heightPx);
        double c = Math.Cos(angleRad);
        double s = Math.Sin(angleRad);
        double a = c * sx;
        double b = s * sx;
        double cc = -s * sy;
        double d = c * sy;
        return new Affine2(a, b, cc, d, center.X - 0.5 * (a + cc), center.Y - 0.5 * (b + d));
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
