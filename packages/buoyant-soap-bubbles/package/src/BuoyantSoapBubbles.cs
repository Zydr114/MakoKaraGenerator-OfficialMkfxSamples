using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record BuoyantSoapBubblesData(
    SpriteHandle CyanSmall,
    SpriteHandle CyanLarge,
    SpriteHandle RoseSmall,
    SpriteHandle RoseLarge,
    double RiseSpeedPx,
    double BubbleSizePx,
    double SwayAmplitudePx,
    ColorRgba ColorA,
    ColorRgba ColorB,
    int LayerMode) : PreparedEffect;

public sealed class BuoyantSoapBubbles : IPureKaraokeEffect<BuoyantSoapBubblesData>, IPureVisualEffect<BuoyantSoapBubblesData>
{
    private const int LayerAbove = 0;
    private const int LayerBehind = 1;
    private const int LayerMixed = 2;
    private const double RefBoxHeightPx = 56.0;
    private const long EnterLifeUs = 5_000_000L;
    private const long TokenLifeUs = 3_800_000L;
    private const long ExitFadeUs = 900_000L;

    private static readonly EmitterId EnterEmitter = new("enter-bubbles");
    private static readonly EmitterId TokenEmitter = new("token-bubbles");
    private static readonly OutputId BehindId = new("bubbles-behind");
    private static readonly OutputId AboveId = new("bubbles-above");

    public BuoyantSoapBubblesData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        int bubbleCount = (int)Math.Clamp(p.GetInteger("bubbleCount"), 6L, 48L);
        double riseSpeedPx = Math.Clamp(p.GetNumber("riseSpeedPx"), 12.0, 140.0);
        double bubbleSizePx = Math.Clamp(p.GetNumber("bubbleSizePx"), 10.0, 64.0);
        double swayAmplitudePx = Math.Clamp(p.GetNumber("swayAmplitudePx"), 0.0, 60.0);
        ColorRgba colorA = p.GetColor("colorA");
        ColorRgba colorB = p.GetColor("colorB");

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
            SizePx = bubbleSizePx,
            Color = colorA,
            SpreadPx = 0.0,
            TrailDurationUs = 0L,
            Velocity = Vector2.Zero,
            Rendering = ParticleRenderMode.Custom,
            Layer = layerMode == LayerBehind ? OverlayLayer.BehindText : OverlayLayer.AboveText,
            SeedStreamKey = "bubbles-enter",
            Motion = ParticleMotion.ConstantVelocity,
        };

        var tokenSpec = enterSpec with
        {
            LifetimeUs = TokenLifeUs,
            SeedStreamKey = "bubbles-token",
        };

        var enterSelector = new TimelineSelector(TimelineEventKind.BindingEntered, new TimelineScope.Project());
        var enterRows = ImmutableArray.CreateBuilder<BurstEventRow>();
        int enterCount = source.Timeline.Count(enterSelector);
        for (int i = 0; i < enterCount; i++)
        {
            if (source.Timeline.Nth(enterSelector, i) is BindingEntered ev)
            {
                enterRows.Add(new BurstEventRow(ev.EventId, bubbleCount, new BurstAnchor.SourceLine(ev.Binding.LineId), enterSpec));
            }
        }

        int tokenBurst = Math.Clamp((int)Math.Round(bubbleCount / 7.0), 1, 6);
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

        return new BuoyantSoapBubblesData(
            source.Resources.GetSprite("bubble-cyan", "small"),
            source.Resources.GetSprite("bubble-cyan", "large"),
            source.Resources.GetSprite("bubble-rose", "small"),
            source.Resources.GetSprite("bubble-rose", "large"),
            riseSpeedPx,
            bubbleSizePx,
            swayAmplitudePx,
            colorA,
            colorB,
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

    public void Evaluate(in TextFrame frame, BuoyantSoapBubblesData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, BuoyantSoapBubblesData d, VisualOutput output)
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
            double uX = frame.Random.GetUnitDouble("ux", seed);
            double uY = frame.Random.GetUnitDouble("uy", seed);
            double uSize = frame.Random.GetUnitDouble("usz", seed);
            double uSpeed = frame.Random.GetUnitDouble("uspd", seed);
            double uPhase = frame.Random.GetUnitDouble("uphs", seed);
            double uCol = frame.Random.GetUnitDouble("ucol", seed);
            double uLayer = frame.Random.GetUnitDouble("ulr", seed);

            double ageSec = ageUs / 1_000_000.0;
            double speed = d.RiseSpeedPx * (0.68 + 0.64 * uSpeed) * sizeScale;
            double loopSpan = worldBoxH * 2.75;

            double startY = isEnter
                ? worldBoxH * (1.15 - 1.55 * uY)
                : worldBoxH * (0.72 + 0.40 * uY);
            double rawDy = startY - speed * ageSec;
            double wrappedDy = worldBoxH * 1.25 - (((worldBoxH * 1.25 - rawDy) % loopSpan + loopSpan) % loopSpan);
            double passT = (worldBoxH * 1.25 - wrappedDy) / loopSpan;
            double passFade = Math.Clamp(passT / 0.14, 0.0, 1.0) * Math.Clamp((1.0 - passT) / 0.22, 0.0, 1.0);

            double swayX = Math.Sin(ageSec * (1.5 + 0.9 * uSpeed) + uPhase * Math.PI * 2.0) * d.SwayAmplitudePx * sizeScale;
            double localDx = (isEnter ? (uX - 0.5) * (worldBoxW + 170.0 * sizeScale) : (uX - 0.5) * 90.0 * sizeScale) + swayX;

            double x = particle.Birth.BirthPosition.X + axX * localDx + ayX * wrappedDy;
            double y = particle.Birth.BirthPosition.Y + axY * localDx + ayY * wrappedDy;

            double fadeIn = Curves.EaseOut(Math.Clamp(age01 / 0.12, 0.0, 1.0));
            double fadeOut = age01 <= 0.72 ? 1.0 : 1.0 - Ease.InQuad(Math.Clamp((age01 - 0.72) / 0.28, 0.0, 1.0));
            bool drawAbove = d.LayerMode == LayerAbove || (d.LayerMode == LayerMixed && uLayer >= 0.58);
            double layerAtten = drawAbove ? 0.68 : 0.92;

            ColorRgba picked = ColorRgba.Lerp(d.ColorA, d.ColorB, uCol);
            double alpha = Math.Clamp(picked.Alpha * layerAtten * passFade * fadeIn * fadeOut * lineExitFade, 0.0, 1.0);

            double popExpand = passT > 0.80 ? 1.0 + 0.16 * ((passT - 0.80) / 0.20) : 1.0;
            double baseSize = d.BubbleSizePx * sizeScale * (0.52 + 0.88 * uSize) * popExpand;
            if (baseSize <= 1.5 || alpha <= 0.015)
                continue;

            // Gentle elastic soap-film wobble
            double wobble = 0.06 * Math.Sin(ageSec * 3.4 + uPhase * 6.28);
            double wPx = baseSize * (1.0 + wobble);
            double hPx = baseSize * (1.0 - wobble);
            double angleRad = Math.Sin(ageSec * 1.1 + uPhase * 4.0) * 0.18;

            bool useRose = ((seed >> 2) & 1UL) == 1UL;
            SpriteHandle sprite = useRose
                ? (baseSize > 32.0 ? d.RoseLarge : d.RoseSmall)
                : (baseSize > 32.0 ? d.CyanLarge : d.CyanSmall);

            var atlasSprite = new AtlasSprite(
                sprite,
                BuildBubbleTransform(new Point2(x, y), wPx, hPx, angleRad),
                picked.WithAlpha(alpha));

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

    private static Affine2 BuildBubbleTransform(Point2 center, double widthPx, double heightPx, double angleRad)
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
