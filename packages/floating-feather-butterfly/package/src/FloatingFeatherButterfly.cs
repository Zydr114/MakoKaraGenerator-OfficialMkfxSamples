using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record FloatingFeatherButterflyData(
    int ButterflyCount,
    double FeatherDensity,
    double FlapHz,
    double EmberRatio,
    ColorRgba ButterflyColor,
    ColorRgba FeatherColor,
    ColorRgba EmberColor,
    int LayerMode,
    SpriteHandle FeatherASmall,
    SpriteHandle FeatherALarge,
    SpriteHandle FeatherBSmall,
    SpriteHandle FeatherBLarge,
    SpriteHandle ButterflySmall,
    SpriteHandle ButterflyLarge) : PreparedEffect;

public sealed class FloatingFeatherButterfly
    : IPureKaraokeEffect<FloatingFeatherButterflyData>,
      IPureVisualEffect<FloatingFeatherButterflyData>
{
    private const int LayerAbove = 0;
    private const int LayerBehind = 1;
    private const int LayerMixed = 2;
    private const double RefBoxHeightPx = 56.0;
    private const long EnterLifeUs = 5_000_000L;
    private const long TokenLifeUs = 3_600_000L;
    private const long ExitFadeUs = 900_000L;

    private static readonly EmitterId ButterflyEmitter = new("line-butterflies");
    private static readonly EmitterId SingButterflyEmitter = new("sing-butterflies");
    private static readonly EmitterId FeatherEmitter = new("token-feathers");
    private static readonly EmitterId EmberEmitter = new("line-embers");
    private static readonly EmitterId SingEmberEmitter = new("sing-embers");
    private static readonly OutputId WingsBehindOut = new("wings-behind");
    private static readonly OutputId WingsAboveOut = new("wings-above");
    private static readonly OutputId EmbersBehindOut = new("embers-behind");
    private static readonly OutputId EmbersAboveOut = new("embers-above");

    public FloatingFeatherButterflyData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        int butterflyCount = (int)Math.Clamp(p.GetInteger("butterflyCount"), 1L, 5L);
        double featherDensity = Math.Clamp(p.GetNumber("featherDensity"), 0.3, 2.0);
        double flapHz = Math.Clamp(p.GetNumber("flapHz"), 1.5, 9.0);
        double emberRatio = Math.Clamp(p.GetNumber("emberRatio"), 0.0, 2.0);
        ColorRgba butterflyColor = p.GetColor("butterflyColor");
        ColorRgba featherColor = p.GetColor("featherColor");
        ColorRgba emberColor = p.GetColor("emberColor");

        string layerEnum = p.GetEnum("layer");
        int layerMode = string.Equals(layerEnum, "behind", StringComparison.Ordinal)
            ? LayerBehind
            : string.Equals(layerEnum, "above", StringComparison.Ordinal)
                ? LayerAbove
                : LayerMixed;

        long endUs = ResolveEndUs(source);
        var loadRange = new TimeRange(0L, endUs + 1_500_000L);
        var loads = source.Indexes.Presentations.GetRange(loadRange, new SourceFilter.Project());

        var butterflySpec = new ParticleSpec
        {
            LifetimeUs = EnterLifeUs,
            SizePx = 48.0,
            Color = butterflyColor,
            SpreadPx = 0.0,
            TrailDurationUs = 0L,
            Velocity = Vector2.Zero,
            Rendering = ParticleRenderMode.Custom,
            Layer = layerMode == LayerAbove ? OverlayLayer.AboveText : OverlayLayer.BehindText,
            SeedStreamKey = "fb-butterfly",
            Motion = ParticleMotion.ConstantVelocity,
        };

        var emberSpec = butterflySpec with
        {
            SizePx = 5.0,
            Color = emberColor,
            SeedStreamKey = "fb-ember",
        };

        var featherSpec = butterflySpec with
        {
            LifetimeUs = TokenLifeUs,
            SizePx = 24.0,
            Color = featherColor,
            SeedStreamKey = "fb-feather",
        };

        var enterSelector = new TimelineSelector(TimelineEventKind.BindingEntered, new TimelineScope.Project());
        var butterflyRows = ImmutableArray.CreateBuilder<BurstEventRow>();
        var emberRows = ImmutableArray.CreateBuilder<BurstEventRow>();
        int enterCount = source.Timeline.Count(enterSelector);
        int emberCount = emberRatio <= 0.01 ? 0 : Math.Clamp((int)Math.Round(14.0 * emberRatio), 4, 28);
        int enterButterflies = Math.Max(1, butterflyCount / 2);

        for (int i = 0; i < enterCount; i++)
        {
            if (source.Timeline.Nth(enterSelector, i) is BindingEntered ev)
            {
                butterflyRows.Add(new BurstEventRow(ev.EventId, enterButterflies, new BurstAnchor.SourceLine(ev.Binding.LineId), butterflySpec));
                if (emberCount > 0)
                {
                    emberRows.Add(new BurstEventRow(ev.EventId, emberCount, new BurstAnchor.SourceLine(ev.Binding.LineId), emberSpec));
                }
            }
        }

        var singSelector = new TimelineSelector(TimelineEventKind.LinePerformanceStarted, new TimelineScope.Project());
        var singButterflyRows = ImmutableArray.CreateBuilder<BurstEventRow>();
        var singEmberRows = ImmutableArray.CreateBuilder<BurstEventRow>();
        int singCount = source.Timeline.Count(singSelector);
        for (int i = 0; i < singCount; i++)
        {
            if (source.Timeline.Nth(singSelector, i) is LinePerformanceStarted ev && HasActivePresentationLoad(loads, ev.LineId, ev.TimeUs))
            {
                singButterflyRows.Add(new BurstEventRow(ev.EventId, butterflyCount, new BurstAnchor.SourceLine(ev.LineId), butterflySpec));
                if (emberCount > 0)
                {
                    singEmberRows.Add(new BurstEventRow(ev.EventId, emberCount, new BurstAnchor.SourceLine(ev.LineId), emberSpec));
                }
            }
        }

        int feathersPerToken = Math.Clamp((int)Math.Round(2.6 * featherDensity), 1, 6);
        var tokenSelector = new TimelineSelector(TimelineEventKind.TokenStarted, new TimelineScope.Project());
        var featherRows = ImmutableArray.CreateBuilder<BurstEventRow>();
        int tokenCount = source.Timeline.Count(tokenSelector);
        for (int i = 0; i < tokenCount; i++)
        {
            if (source.Timeline.Nth(tokenSelector, i) is TokenStarted ev && HasActivePresentationLoad(loads, ev.LineId, ev.TimeUs))
            {
                featherRows.Add(new BurstEventRow(ev.EventId, feathersPerToken, new BurstAnchor.SourceToken(ev.TokenId), featherSpec));
            }
        }

        return new FloatingFeatherButterflyData(
            butterflyCount,
            featherDensity,
            flapHz,
            emberRatio,
            butterflyColor,
            featherColor,
            emberColor,
            layerMode,
            source.Resources.GetSprite("feather-a", "small"),
            source.Resources.GetSprite("feather-a", "large"),
            source.Resources.GetSprite("feather-b", "small"),
            source.Resources.GetSprite("feather-b", "large"),
            source.Resources.GetSprite("butterfly", "small"),
            source.Resources.GetSprite("butterfly", "large"))
        {
            Particles = new ParticleSchedule(
                [],
                [
                    new EventBurstPlan(ButterflyEmitter, enterSelector, butterflyRows.ToImmutable()),
                    new EventBurstPlan(SingButterflyEmitter, singSelector, singButterflyRows.ToImmutable()),
                    new EventBurstPlan(FeatherEmitter, tokenSelector, featherRows.ToImmutable()),
                    new EventBurstPlan(EmberEmitter, enterSelector, emberRows.ToImmutable()),
                    new EventBurstPlan(SingEmberEmitter, singSelector, singEmberRows.ToImmutable()),
                ]),
            VisualOutputs =
            [
                new VisualOutputDeclaration(WingsBehindOut, VisualPrimitiveKind.Sprites, OverlayLayer.BehindText, VisualResourceKind.SvgAtlas),
                new VisualOutputDeclaration(WingsAboveOut, VisualPrimitiveKind.Sprites, OverlayLayer.AboveText, VisualResourceKind.SvgAtlas),
                new VisualOutputDeclaration(EmbersBehindOut, VisualPrimitiveKind.Dots, OverlayLayer.BehindText),
                new VisualOutputDeclaration(EmbersAboveOut, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, FloatingFeatherButterflyData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, FloatingFeatherButterflyData d, VisualOutput output)
    {
        var alive = frame.Particles.Alive;
        if (alive.Length == 0)
        {
            output.DrawAtlasSprites(WingsBehindOut, ImmutableArray<AtlasSprite>.Empty, OverlayLayer.BehindText);
            output.DrawAtlasSprites(WingsAboveOut, ImmutableArray<AtlasSprite>.Empty, OverlayLayer.AboveText);
            output.DrawDots(EmbersBehindOut, ImmutableArray<Dot>.Empty, OverlayLayer.BehindText);
            output.DrawDots(EmbersAboveOut, ImmutableArray<Dot>.Empty, OverlayLayer.AboveText);
            return;
        }

        var lines = frame.FinalGeometry.Lines;
        var wingsBehind = ImmutableArray.CreateBuilder<AtlasSprite>(d.LayerMode == LayerAbove ? 0 : alive.Length);
        var wingsAbove = ImmutableArray.CreateBuilder<AtlasSprite>(d.LayerMode == LayerBehind ? 0 : alive.Length);
        var embersBehind = ImmutableArray.CreateBuilder<Dot>(d.LayerMode == LayerAbove ? 0 : alive.Length * 2);
        var embersAbove = ImmutableArray.CreateBuilder<Dot>(d.LayerMode == LayerBehind ? 0 : alive.Length * 2);

        double fallbackScale = Math.Clamp(frame.CanvasSize.Y / 390.0, 0.5, 4.0);
        long now = frame.TimeUs;
        double timeSec = now / 1_000_000.0;

        for (int i = 0; i < alive.Length; i++)
        {
            var particle = alive[i];
            bool isButterfly = particle.Id.EmitterId == ButterflyEmitter || particle.Id.EmitterId == SingButterflyEmitter;
            bool isFeather = particle.Id.EmitterId == FeatherEmitter;
            bool isEmber = particle.Id.EmitterId == EmberEmitter || particle.Id.EmitterId == SingEmberEmitter;
            if (!isButterfly && !isFeather && !isEmber)
                continue;

            long ageUs = now - particle.BirthUs;
            if (ageUs < 0L)
                continue;

            long lifeUs = Math.Max(1L, particle.DeathUs - particle.BirthUs);
            double age01 = Math.Clamp(ageUs / (double)lifeUs, 0.0, 1.0);
            if (age01 >= 0.99)
                continue;

            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(particle.Source.BindingId);
            double lineExitFade = 1.0;
            if (pres?.HideTimeUs is { } hideUs && now >= hideUs)
            {
                double exitU = Math.Clamp((now - hideUs) / (double)ExitFadeUs, 0.0, 1.0);
                lineExitFade = Math.Clamp(1.0 - exitU, 0.0, 1.0);
                if (lineExitFade <= 0.02)
                    continue;
            }

            double sizeScale = fallbackScale;
            double worldBoxW = 360.0 * fallbackScale;
            double worldBoxH = RefBoxHeightPx * fallbackScale;
            double axX = 1.0;
            double axY = 0.0;
            double ayX = 0.0;
            double ayY = 1.0;

            LineGeometrySample? lineGeom = FindLineGeometry(lines, particle.Source.BindingId);
            if (lineGeom is not null)
            {
                Rect2 box = lineGeom.BaseGeometry.InkBounds is { Width: > 1.0, Height: > 1.0 } ink
                    ? ink
                    : lineGeom.BaseGeometry.AdvanceBounds;
                Point2 c = box.Center;
                Vector2 rightVec = lineGeom.BaseGeometry.MapVectorAt(c, new Vector2(Math.Max(12.0, box.Width), 0.0));
                Vector2 downVec = lineGeom.BaseGeometry.MapVectorAt(c, new Vector2(0.0, Math.Max(8.0, box.Height)));
                worldBoxW = Math.Max(12.0, Math.Sqrt(rightVec.X * rightVec.X + rightVec.Y * rightVec.Y));
                worldBoxH = Math.Max(8.0, Math.Sqrt(downVec.X * downVec.X + downVec.Y * downVec.Y));
                axX = rightVec.X / worldBoxW;
                axY = rightVec.Y / worldBoxW;
                ayX = downVec.X / worldBoxH;
                ayY = downVec.Y / worldBoxH;
                sizeScale = Math.Clamp(worldBoxH / RefBoxHeightPx, 0.4, 6.0);
            }

            ulong seed = ComputeParticleSeed(particle);
            double u1 = frame.Random.GetUnitDouble("u1", seed);
            double u2 = frame.Random.GetUnitDouble("u2", seed);
            double u3 = frame.Random.GetUnitDouble("u3", seed);
            double u4 = frame.Random.GetUnitDouble("u4", seed);
            double uLayer = frame.Random.GetUnitDouble("ulr", seed);
            double ageSec = ageUs / 1_000_000.0;

            if (isButterfly)
            {
                int ordinal = particle.Id.Origin is ParticleOrigin.Burst b ? b.ParticleOrdinal : i;
                double dir = (ordinal & 1) == 0 ? 1.0 : -1.0;
                double cycle = ((ageSec * (0.20 + 0.06 * u1) + ordinal * 0.37) % 1.0);
                double passFade = Math.Clamp(cycle / 0.14, 0.0, 1.0) * Math.Clamp((1.0 - cycle) / 0.20, 0.0, 1.0);
                double lifeFade = Math.Clamp((1.0 - age01) / 0.18, 0.0, 1.0);
                double alpha = Math.Clamp(d.ButterflyColor.Alpha * passFade * lifeFade * lineExitFade * 0.88, 0.0, 1.0);
                if (alpha <= 0.015)
                    continue;

                double spanX = worldBoxW + 130.0 * sizeScale;
                double localX = dir * (-0.5 * spanX + spanX * cycle);
                double arcY = -worldBoxH * (0.68 + 0.36 * u2) - Math.Sin(cycle * Math.PI) * 32.0 * sizeScale;
                double waveY = Math.Sin(cycle * Math.PI * 3.0 + u3 * 6.28) * 14.0 * sizeScale;
                double localY = arcY + waveY;

                double prevCycle = Math.Max(0.0, cycle - 0.025);
                double prevX = dir * (-0.5 * spanX + spanX * prevCycle);
                double prevY = -worldBoxH * (0.68 + 0.36 * u2) - Math.Sin(prevCycle * Math.PI) * 32.0 * sizeScale
                    + Math.Sin(prevCycle * Math.PI * 3.0 + u3 * 6.28) * 14.0 * sizeScale;

                double px = particle.Birth.BirthPosition.X + axX * localX + ayX * localY;
                double py = particle.Birth.BirthPosition.Y + axY * localX + ayY * localY;
                double prevPx = particle.Birth.BirthPosition.X + axX * prevX + ayX * prevY;
                double prevPy = particle.Birth.BirthPosition.Y + axY * prevX + ayY * prevY;

                double wingOpen = 0.28 + 0.72 * Math.Abs(Math.Sin(timeSec * d.FlapHz * Math.PI + ordinal * 1.7));
                double sizePx = (34.0 + 10.0 * u4) * sizeScale;
                double heading = Math.Atan2(py - prevPy, px - prevPx) + Math.PI * 0.5;
                ColorRgba tint = ColorRgba.Lerp(d.ButterflyColor, d.FeatherColor, 0.20 + 0.28 * wingOpen).WithAlpha(alpha);

                var sprite = sizePx > 34.0 ? d.ButterflyLarge : d.ButterflySmall;
                var atlas = new AtlasSprite(
                    sprite,
                    BuildSpriteTransform(new Point2(px, py), Math.Max(5.0, sizePx * wingOpen), sizePx, heading),
                    tint);

                bool drawAbove = d.LayerMode == LayerAbove || (d.LayerMode == LayerMixed && (ordinal & 1) == 1 && uLayer > 0.65);
                if (drawAbove) wingsAbove.Add(atlas);
                else wingsBehind.Add(atlas);

                // Delicate moonlight dust trailing behind butterfly
                for (int t = 1; t <= 3; t++)
                {
                    double tc = Math.Max(0.0, cycle - t * 0.022);
                    double tx = dir * (-0.5 * spanX + spanX * tc);
                    double ty = -worldBoxH * (0.68 + 0.36 * u2) - Math.Sin(tc * Math.PI) * 32.0 * sizeScale
                        + Math.Sin(tc * Math.PI * 3.0 + u3 * 6.28) * 14.0 * sizeScale;
                    Point2 trailPt = new(
                        particle.Birth.BirthPosition.X + axX * tx + ayX * ty,
                        particle.Birth.BirthPosition.Y + axY * tx + ayY * ty);
                    double ta = alpha * (1.0 - t * 0.26) * 0.55;
                    Dot trailDot = new(trailPt, (1.8 - 0.35 * t) * sizeScale, tint.WithAlpha(ta));
                    if (drawAbove) embersAbove.Add(trailDot);
                    else embersBehind.Add(trailDot);
                }
            }
            else if (isFeather)
            {
                double fadeIn = Curves.EaseOut(Math.Clamp(age01 / 0.14, 0.0, 1.0));
                double fadeOut = age01 <= 0.62 ? 1.0 : 1.0 - Ease.InQuad(Math.Clamp((age01 - 0.62) / 0.38, 0.0, 1.0));
                bool drawAbove = d.LayerMode == LayerAbove || (d.LayerMode == LayerMixed && uLayer >= 0.66);
                double layerCap = drawAbove ? 0.62 : 0.88;
                double alpha = Math.Clamp(d.FeatherColor.Alpha * layerCap * fadeIn * fadeOut * lineExitFade, 0.0, 1.0);
                if (alpha <= 0.015)
                    continue;

                double edgeBiasY = u1 < 0.68 ? (-worldBoxH * (0.48 + 0.40 * u1)) : (worldBoxH * (0.46 + 0.35 * (u1 - 0.68)));
                double radialX = (u2 - 0.5) * 60.0 * sizeScale * Curves.EaseOut(Math.Min(1.0, age01 * 1.5));
                double phase = u3 * Math.PI * 2.0;
                double swayX = Math.Sin(ageSec * (1.2 + 0.6 * u4) * Math.PI * 2.0 + phase) * 18.0 * sizeScale;
                double fallY = (14.0 + 18.0 * u4) * ageSec * sizeScale - Math.Abs(Math.Cos(ageSec * 1.6 + phase)) * 5.0 * sizeScale;

                double px = particle.Birth.BirthPosition.X + axX * (radialX + swayX) + ayX * (edgeBiasY + fallY);
                double py = particle.Birth.BirthPosition.Y + axY * (radialX + swayX) + ayY * (edgeBiasY + fallY);

                double sizePx = (16.0 + 13.0 * u2) * sizeScale;
                double spinSign = (seed & 1UL) == 0UL ? 1.0 : -1.0;
                double angle = (u3 - 0.5) * 1.3 + spinSign * (0.42 + 0.48 * u4) * ageSec;
                double flip = 0.46 + 0.54 * Math.Abs(Math.Cos(ageSec * (1.2 + 0.8 * u4) + phase));

                ColorRgba tint = ColorRgba.Lerp(d.FeatherColor, d.ButterflyColor, u1 * 0.35).WithAlpha(alpha);
                bool useB = ((seed >> 3) & 1UL) == 1UL;
                SpriteHandle handle = useB
                    ? (sizePx > 32.0 ? d.FeatherBLarge : d.FeatherBSmall)
                    : (sizePx > 32.0 ? d.FeatherALarge : d.FeatherASmall);

                var atlas = new AtlasSprite(
                    handle,
                    BuildSpriteTransform(new Point2(px, py), sizePx, Math.Max(4.0, sizePx * flip), angle),
                    tint);

                if (drawAbove) wingsAbove.Add(atlas);
                else wingsBehind.Add(atlas);
            }
            else if (isEmber)
            {
                double speed = (0.22 + 0.22 * u2) * 1.1;
                double cycle = (ageSec * speed + u3) % 1.0;
                double localOx = (u1 - 0.5) * (worldBoxW + 140.0 * sizeScale) + Math.Sin(timeSec * 1.7 + u3 * 6.28) * 14.0 * sizeScale;
                double localOy = (worldBoxH * 0.92) - cycle * (worldBoxH * 2.55);

                double distCenter = Math.Abs(localOy);
                double centerAvoid = Math.Clamp((distCenter - worldBoxH * 0.26) / (worldBoxH * 0.36), 0.25, 1.0);
                double cycleFade = Math.Sin(cycle * Math.PI);
                double twinkle = 0.68 + 0.32 * Math.Sin(timeSec * 4.0 + u4 * 6.28);
                double lifeFade = Math.Clamp((1.0 - age01) / 0.22, 0.0, 1.0);
                double alpha = Math.Clamp(d.EmberColor.Alpha * cycleFade * twinkle * centerAvoid * lifeFade * lineExitFade * 0.68, 0.0, 1.0);
                if (alpha <= 0.015)
                    continue;

                Point2 pos = new(
                    particle.Birth.BirthPosition.X + axX * localOx + ayX * localOy,
                    particle.Birth.BirthPosition.Y + axY * localOx + ayY * localOy);

                double radius = (1.3 + 1.5 * u4) * sizeScale;
                bool drawAbove = d.LayerMode == LayerAbove || (d.LayerMode == LayerMixed && uLayer >= 0.72);
                Dot haloDot = new(pos, radius * 2.4, d.EmberColor.WithAlpha(alpha * 0.24));
                Dot coreDot = new(pos, radius, ColorRgba.Lerp(d.EmberColor, ColorRgba.White, 0.38).WithAlpha(alpha));
                if (drawAbove)
                {
                    embersAbove.Add(haloDot);
                    embersAbove.Add(coreDot);
                }
                else
                {
                    embersBehind.Add(haloDot);
                    embersBehind.Add(coreDot);
                }
            }
        }

        output.DrawAtlasSprites(WingsBehindOut, wingsBehind.Count == 0 ? ImmutableArray<AtlasSprite>.Empty : wingsBehind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawAtlasSprites(WingsAboveOut, wingsAbove.Count == 0 ? ImmutableArray<AtlasSprite>.Empty : wingsAbove.ToImmutable(), OverlayLayer.AboveText);
        output.DrawDots(EmbersBehindOut, embersBehind.Count == 0 ? ImmutableArray<Dot>.Empty : embersBehind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawDots(EmbersAboveOut, embersAbove.Count == 0 ? ImmutableArray<Dot>.Empty : embersAbove.ToImmutable(), OverlayLayer.AboveText);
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

    private static bool HasActivePresentationLoad(ImmutableArray<SourcePresentationLoad> loads, LineId lineId, long timeUs)
    {
        for (int i = 0; i < loads.Length; i++)
            if (loads[i].Binding.LineId == lineId && loads[i].Contains(timeUs)) return true;
        return false;
    }

    private static Affine2 BuildSpriteTransform(Point2 center, double widthPx, double heightPx, double angleRad)
    {
        double w = Math.Max(1.0, widthPx);
        double h = Math.Max(1.0, heightPx);
        double cos = Math.Cos(angleRad);
        double sin = Math.Sin(angleRad);
        double a = cos * w;
        double b = sin * w;
        double c = -sin * h;
        double d = cos * h;
        return new Affine2(a, b, c, d, center.X - 0.5 * (a + c), center.Y - 0.5 * (b + d));
    }

    private static ulong ComputeParticleSeed(ParticleView particle)
    {
        ulong h = unchecked((ulong)particle.BirthUs) ^ 0x9E3779B97F4A7C15UL;
        if (particle.Id.Origin is ParticleOrigin.Burst burst)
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
