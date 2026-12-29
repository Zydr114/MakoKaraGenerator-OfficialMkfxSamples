using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record AmbientSnowfallDriftData(
    SpriteHandle CrystalSmall,
    SpriteHandle CrystalLarge,
    SpriteHandle SoftSmall,
    SpriteHandle SoftLarge,
    double FlakeSizePx,
    double WindAngleRad,
    double FallSpeedPx,
    ColorRgba SnowColor,
    int LayerMode) : PreparedEffect;

public sealed class AmbientSnowfallDrift : IPureKaraokeEffect<AmbientSnowfallDriftData>, IPureVisualEffect<AmbientSnowfallDriftData>
{
    private const int LayerAbove = 0;
    private const int LayerBehind = 1;
    private const int LayerMixed = 2;
    private const double RefBoxHeightPx = 56.0;
    private const long EnterLifeUs = 5_000_000L;
    private const long TokenLifeUs = 3_800_000L;
    private const long ExitFadeUs = 900_000L;

    private static readonly EmitterId EnterEmitter = new("enter-snow");
    private static readonly EmitterId TokenEmitter = new("token-snow");
    private static readonly OutputId BehindId = new("snow-behind");
    private static readonly OutputId AboveId = new("snow-above");

    public AmbientSnowfallDriftData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        int snowDensity = (int)Math.Clamp(p.GetInteger("snowDensity"), 8L, 64L);
        double flakeSizePx = Math.Clamp(p.GetNumber("flakeSizePx"), 6.0, 48.0);
        double windAngleDeg = Math.Clamp(p.GetNumber("windAngleDeg"), -65.0, 65.0);
        double fallSpeedPx = Math.Clamp(p.GetNumber("fallSpeedPx"), 12.0, 160.0);
        ColorRgba snowColor = p.GetColor("snowColor");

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
            SizePx = flakeSizePx,
            Color = snowColor,
            SpreadPx = 0.0,
            TrailDurationUs = 0L,
            Velocity = Vector2.Zero,
            Rendering = ParticleRenderMode.Custom,
            Layer = layerMode == LayerBehind ? OverlayLayer.BehindText : OverlayLayer.AboveText,
            SeedStreamKey = "ambient-snow-enter",
            Motion = ParticleMotion.ConstantVelocity,
        };

        var tokenSpec = enterSpec with
        {
            LifetimeUs = TokenLifeUs,
            SeedStreamKey = "ambient-snow-token",
        };

        var enterSelector = new TimelineSelector(TimelineEventKind.BindingEntered, new TimelineScope.Project());
        var enterRows = ImmutableArray.CreateBuilder<BurstEventRow>();
        int enterCount = source.Timeline.Count(enterSelector);
        for (int i = 0; i < enterCount; i++)
        {
            if (source.Timeline.Nth(enterSelector, i) is BindingEntered ev)
            {
                enterRows.Add(new BurstEventRow(ev.EventId, snowDensity, new BurstAnchor.SourceLine(ev.Binding.LineId), enterSpec));
            }
        }

        int tokenBurst = Math.Clamp((int)Math.Round(snowDensity / 5.5), 2, 10);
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

        return new AmbientSnowfallDriftData(
            source.Resources.GetSprite("flake-crystal", "small"),
            source.Resources.GetSprite("flake-crystal", "large"),
            source.Resources.GetSprite("flake-soft", "small"),
            source.Resources.GetSprite("flake-soft", "large"),
            flakeSizePx,
            windAngleDeg * (Math.PI / 180.0),
            fallSpeedPx,
            snowColor,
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

    public void Evaluate(in TextFrame frame, AmbientSnowfallDriftData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, AmbientSnowfallDriftData d, VisualOutput output)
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
        double windFactor = Math.Tan(d.WindAngleRad);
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
            double uSpeed = frame.Random.GetUnitDouble("uspd", seed);
            double uPhase = frame.Random.GetUnitDouble("uphs", seed);
            double uSize = frame.Random.GetUnitDouble("usz", seed);
            double uSpin = frame.Random.GetUnitDouble("uspn", seed);

            // Three distinct parallax depth planes
            int tier = (int)(seed % 3UL);
            double depthScale = tier switch { 0 => 0.56, 1 => 0.88, _ => 1.32 };
            double depthSpeed = tier switch { 0 => 0.65, 1 => 0.96, _ => 1.28 };
            double depthAlpha = tier switch { 0 => 0.62, 1 => 0.88, _ => 0.72 };

            double ageSec = ageUs / 1_000_000.0;
            double fallSpeed = d.FallSpeedPx * depthSpeed * (0.78 + 0.44 * uSpeed) * sizeScale;
            double windVx = fallSpeed * windFactor;

            double startX = isEnter
                ? (uX - 0.5) * (worldBoxW + 200.0 * sizeScale) - windVx * 0.6
                : (uX - 0.5) * 90.0 * sizeScale;
            double startY = isEnter
                ? -worldBoxH * (1.25 - 1.55 * uY)
                : -worldBoxH * (0.85 + 0.65 * uY);

            double swayX = Math.Sin(ageSec * (1.4 + 0.9 * uPhase) + uPhase * Math.PI * 2.0) * 16.0 * depthScale * sizeScale;
            double loopSpan = worldBoxH * 2.8;
            double rawDy = startY + fallSpeed * ageSec;
            double wrappedDy = -worldBoxH * 1.45 + ((rawDy + worldBoxH * 1.45) % loopSpan + loopSpan) % loopSpan;
            double passT = (wrappedDy + worldBoxH * 1.45) / loopSpan;
            double passFade = Math.Clamp(passT / 0.12, 0.0, 1.0) * Math.Clamp((1.0 - passT) / 0.16, 0.0, 1.0);

            double localDx = startX + windVx * (wrappedDy - startY) / Math.Max(1.0, fallSpeed) + swayX;
            double x = particle.Birth.BirthPosition.X + axX * localDx + ayX * wrappedDy;
            double y = particle.Birth.BirthPosition.Y + axY * localDx + ayY * wrappedDy;

            double fadeIn = Curves.EaseOut(Math.Clamp(age01 / 0.10, 0.0, 1.0));
            double fadeOut = age01 <= 0.72 ? 1.0 : 1.0 - Ease.InQuad(Math.Clamp((age01 - 0.72) / 0.28, 0.0, 1.0));
            double alpha = Math.Clamp(d.SnowColor.Alpha * depthAlpha * passFade * fadeIn * fadeOut * lineExitFade, 0.0, 1.0);
            double size = d.FlakeSizePx * sizeScale * depthScale * (0.82 + 0.34 * uSize);
            if (size <= 1.2 || alpha <= 0.015)
                continue;

            bool useSoft = tier == 2 || ((seed >> 3) & 1UL) == 1UL;
            SpriteHandle sprite = useSoft
                ? (size > 32.0 ? d.SoftLarge : d.SoftSmall)
                : (size > 32.0 ? d.CrystalLarge : d.CrystalSmall);

            double spinDir = uSpin < 0.5 ? -1.0 : 1.0;
            double angleRad = uPhase * Math.PI * 2.0 + spinDir * ageSec * (0.55 + 0.85 * uSpin) + lineAngleRad;
            ColorRgba tint = tier == 0
                ? ColorRgba.Lerp(d.SnowColor, new ColorRgba(0.76, 0.89, 1.0, 1.0), 0.35).WithAlpha(alpha)
                : d.SnowColor.WithAlpha(alpha);

            var atlasSprite = new AtlasSprite(sprite, BuildCenteredTransform(new Point2(x, y), size, angleRad), tint);

            bool drawAbove = d.LayerMode == LayerAbove || (d.LayerMode == LayerMixed && tier == 2);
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
