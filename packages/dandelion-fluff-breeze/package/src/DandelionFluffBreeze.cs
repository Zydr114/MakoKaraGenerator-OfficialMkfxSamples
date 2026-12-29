using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record DandelionFluffBreezeData(
    SpriteHandle FluffSmall,
    SpriteHandle FluffLarge,
    SpriteHandle SeedSmall,
    SpriteHandle SeedLarge,
    double BreezeSpeedPx,
    double LiftSpeedPx,
    double FluffSizePx,
    ColorRgba FluffColor,
    int LayerMode) : PreparedEffect;

public sealed class DandelionFluffBreeze : IPureKaraokeEffect<DandelionFluffBreezeData>, IPureVisualEffect<DandelionFluffBreezeData>
{
    private const int LayerAbove = 0;
    private const int LayerBehind = 1;
    private const int LayerMixed = 2;
    private const double RefBoxHeightPx = 56.0;
    private const long EnterLifeUs = 5_000_000L;
    private const long TokenLifeUs = 3_800_000L;
    private const long ExitFadeUs = 900_000L;

    private static readonly EmitterId EnterEmitter = new("enter-fluff");
    private static readonly EmitterId TokenEmitter = new("token-fluff");
    private static readonly OutputId BehindId = new("fluff-behind");
    private static readonly OutputId AboveId = new("fluff-above");

    public DandelionFluffBreezeData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        int fluffCount = (int)Math.Clamp(p.GetInteger("fluffCount"), 6L, 48L);
        double breezeSpeedPx = Math.Clamp(p.GetNumber("breezeSpeedPx"), -180.0, 180.0);
        double liftSpeedPx = Math.Clamp(p.GetNumber("liftSpeedPx"), 8.0, 120.0);
        double fluffSizePx = Math.Clamp(p.GetNumber("fluffSizePx"), 10.0, 56.0);
        ColorRgba fluffColor = p.GetColor("fluffColor");

        string layerEnum = p.GetEnum("layer");
        int layerMode = string.Equals(layerEnum, "behind", StringComparison.Ordinal)
            ? LayerBehind
            : string.Equals(layerEnum, "above", StringComparison.Ordinal)
                ? LayerAbove
                : LayerMixed;

        long endUs = ResolveEndUs(source);
        var loadRange = new TimeRange(0L, endUs + 1_500_000L);
        var loads = source.Indexes.Presentations.GetRange(loadRange, new SourceFilter.Project());

        var enterSpec = new ParticleSpec
        {
            LifetimeUs = EnterLifeUs,
            SizePx = fluffSizePx,
            Color = fluffColor,
            SpreadPx = 0.0,
            TrailDurationUs = 0L,
            Velocity = Vector2.Zero,
            Rendering = ParticleRenderMode.Custom,
            Layer = layerMode == LayerBehind ? OverlayLayer.BehindText : OverlayLayer.AboveText,
            SeedStreamKey = "dandelion-enter",
            Motion = ParticleMotion.ConstantVelocity,
        };

        var tokenSpec = enterSpec with
        {
            LifetimeUs = TokenLifeUs,
            SeedStreamKey = "dandelion-token",
        };

        var enterSelector = new TimelineSelector(TimelineEventKind.BindingEntered, new TimelineScope.Project());
        var enterRows = ImmutableArray.CreateBuilder<BurstEventRow>();
        int enterCount = source.Timeline.Count(enterSelector);
        for (int i = 0; i < enterCount; i++)
        {
            if (source.Timeline.Nth(enterSelector, i) is BindingEntered ev)
            {
                enterRows.Add(new BurstEventRow(ev.EventId, fluffCount, new BurstAnchor.SourceLine(ev.Binding.LineId), enterSpec));
            }
        }

        int tokenBurst = Math.Clamp((int)Math.Round(fluffCount / 6.5), 2, 7);
        var tokenSelector = new TimelineSelector(TimelineEventKind.TokenStarted, new TimelineScope.Project());
        var tokenRows = ImmutableArray.CreateBuilder<BurstEventRow>();
        int tokenCount = source.Timeline.Count(tokenSelector);
        for (int i = 0; i < tokenCount; i++)
        {
            if (source.Timeline.Nth(tokenSelector, i) is TokenStarted ev && HasActivePresentationLoad(loads, ev.LineId, ev.TimeUs))
            {
                tokenRows.Add(new BurstEventRow(ev.EventId, tokenBurst, new BurstAnchor.SourceToken(ev.TokenId), tokenSpec));
            }
        }

        return new DandelionFluffBreezeData(
            source.Resources.GetSprite("dandelion-fluff", "small"),
            source.Resources.GetSprite("dandelion-fluff", "large"),
            source.Resources.GetSprite("dandelion-seed", "small"),
            source.Resources.GetSprite("dandelion-seed", "large"),
            breezeSpeedPx,
            liftSpeedPx,
            fluffSizePx,
            fluffColor,
            layerMode)
        {
            Particles = new ParticleSchedule(
                [],
                [
                    new EventBurstPlan(EnterEmitter, enterSelector, enterRows.ToImmutable()),
                    new EventBurstPlan(TokenEmitter, tokenSelector, tokenRows.ToImmutable()),
                ]),
            VisualOutputs =
            [
                new VisualOutputDeclaration(BehindId, VisualPrimitiveKind.Sprites, OverlayLayer.BehindText, VisualResourceKind.SvgAtlas),
                new VisualOutputDeclaration(AboveId, VisualPrimitiveKind.Sprites, OverlayLayer.AboveText, VisualResourceKind.SvgAtlas),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, DandelionFluffBreezeData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, DandelionFluffBreezeData d, VisualOutput output)
    {
        var alive = frame.Particles.Alive;
        if (alive.Length == 0)
        {
            output.DrawAtlasSprites(BehindId, ImmutableArray<AtlasSprite>.Empty, OverlayLayer.BehindText);
            output.DrawAtlasSprites(AboveId, ImmutableArray<AtlasSprite>.Empty, OverlayLayer.AboveText);
            return;
        }

        var lines = frame.FinalGeometry.Lines;
        var behind = ImmutableArray.CreateBuilder<AtlasSprite>(d.LayerMode == LayerAbove ? 0 : alive.Length);
        var above = ImmutableArray.CreateBuilder<AtlasSprite>(d.LayerMode == LayerBehind ? 0 : alive.Length);

        double fallbackScale = Math.Clamp(frame.CanvasSize.Y / 390.0, 0.5, 4.0);
        long now = frame.TimeUs;

        for (int i = 0; i < alive.Length; i++)
        {
            var particle = alive[i];
            bool isEnter = particle.Id.EmitterId == EnterEmitter;
            if (!isEnter && particle.Id.EmitterId != TokenEmitter)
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
            double lineAngleRad = 0.0;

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
                lineAngleRad = Math.Atan2(axY, axX);
                sizeScale = Math.Clamp(worldBoxH / RefBoxHeightPx, 0.4, 6.0);
            }

            ulong seed = ComputeParticleSeed(particle);
            double uX = frame.Random.GetUnitDouble("ux", seed);
            double uY = frame.Random.GetUnitDouble("uy", seed);
            double uBurst = frame.Random.GetUnitDouble("ubrst", seed);
            double uSize = frame.Random.GetUnitDouble("usz", seed);
            double uPhase = frame.Random.GetUnitDouble("uphs", seed);
            double uLayer = frame.Random.GetUnitDouble("ulr", seed);

            double ageSec = ageUs / 1_000_000.0;
            double depth = (seed % 3UL) switch { 0 => 0.66, 1 => 0.96, _ => 1.28 };

            double originLocalX = isEnter
                ? (uX - 0.5) * (worldBoxW + 150.0 * sizeScale)
                : (uX - 0.5) * 38.0 * sizeScale;
            double originLocalY = isEnter
                ? (uY - 0.45) * worldBoxH * 1.35
                : (uY - 0.40) * worldBoxH * 0.70;

            Point2 origin = new(
                particle.Birth.BirthPosition.X + axX * originLocalX + ayX * originLocalY,
                particle.Birth.BirthPosition.Y + axY * originLocalX + ayY * originLocalY);

            // Air-damped initial launch on TokenStarted + gentle steady breeze float
            double launchMag = isEnter ? 0.55 : (1.15 + 0.65 * uBurst);
            Vector2 launchVel = new(
                (d.BreezeSpeedPx * (0.85 + 0.45 * uBurst) + (uX - 0.5) * 40.0) * launchMag * sizeScale,
                (-d.LiftSpeedPx * (0.95 + 0.55 * uY) - (isEnter ? 8.0 : 32.0)) * launchMag * sizeScale);

            Point2 dragged = Motion.Drag(origin, launchVel, 1.55, ageUs);

            // Residual gentle steady breeze + buoyant oscillation
            double steadyDriftX = d.BreezeSpeedPx * 0.34 * ageSec * depth * sizeScale;
            double steadyLiftY = -d.LiftSpeedPx * 0.38 * ageSec * depth * sizeScale;
            double floatSwayX = Math.Sin(ageSec * 1.85 + uPhase * 6.28) * 12.0 * sizeScale;
            double floatBobY = Math.Cos(ageSec * 2.35 + uPhase * 4.5) * 8.0 * sizeScale;

            double x = dragged.X + steadyDriftX + floatSwayX;
            double y = dragged.Y + steadyLiftY + floatBobY;

            double fadeIn = Curves.EaseOut(Math.Clamp(age01 / 0.14, 0.0, 1.0));
            double fadeOut = age01 <= 0.62 ? 1.0 : 1.0 - Ease.InQuad(Math.Clamp((age01 - 0.62) / 0.38, 0.0, 1.0));
            bool drawAbove = d.LayerMode == LayerAbove || (d.LayerMode == LayerMixed && uLayer >= 0.56);
            double layerAtten = drawAbove ? 0.72 : 0.94;
            double alpha = Math.Clamp(d.FluffColor.Alpha * layerAtten * fadeIn * fadeOut * lineExitFade, 0.0, 1.0);

            double size = d.FluffSizePx * sizeScale * depth * (0.76 + 0.44 * uSize);
            if (size <= 1.5 || alpha <= 0.015)
                continue;

            bool useSeedVariant = ((seed >> 2) & 1UL) == 1UL;
            SpriteHandle sprite = useSeedVariant
                ? (size > 32.0 ? d.SeedLarge : d.SeedSmall)
                : (size > 32.0 ? d.FluffLarge : d.FluffSmall);

            double breezeLean = Math.Clamp(d.BreezeSpeedPx / 180.0, -0.65, 0.65);
            double tilt = breezeLean * 0.48 + Math.Sin(ageSec * 1.7 + uPhase * 6.28) * 0.32 + lineAngleRad;
            double scaleX = size * Math.Max(0.45, 0.85 + 0.15 * Math.Cos(ageSec * 2.1 + uPhase * 5.0));

            var atlasSprite = new AtlasSprite(
                sprite,
                BuildFluffTransform(new Point2(x, y), scaleX, size, tilt),
                d.FluffColor.WithAlpha(alpha));

            if (drawAbove)
                above.Add(atlasSprite);
            else
                behind.Add(atlasSprite);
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

    private static bool HasActivePresentationLoad(ImmutableArray<SourcePresentationLoad> loads, LineId lineId, long timeUs)
    {
        for (int i = 0; i < loads.Length; i++)
            if (loads[i].Binding.LineId == lineId && loads[i].Contains(timeUs)) return true;
        return false;
    }

    private static Affine2 BuildFluffTransform(Point2 center, double widthPx, double heightPx, double angleRad)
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
