using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record FireflyMeadowGlowData(
    double WanderRadiusPx,
    double BlinkSpeedHz,
    double GlowRadiusPx,
    ColorRgba FireflyColor,
    ColorRgba AmberColor,
    int LayerMode) : PreparedEffect;

public sealed class FireflyMeadowGlow : IPureKaraokeEffect<FireflyMeadowGlowData>, IPureVisualEffect<FireflyMeadowGlowData>
{
    private const int LayerAbove = 0;
    private const int LayerBehind = 1;
    private const int LayerMixed = 2;
    private const double RefBoxHeightPx = 56.0;
    private const long EnterLifeUs = 5_000_000L;
    private const long TokenLifeUs = 4_000_000L;
    private const long ExitFadeUs = 900_000L;

    private static readonly EmitterId EnterEmitter = new("enter-fireflies");
    private static readonly EmitterId TokenEmitter = new("token-fireflies");
    private static readonly OutputId BehindId = new("fireflies-behind");
    private static readonly OutputId AboveId = new("fireflies-above");

    public FireflyMeadowGlowData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        int fireflyCount = (int)Math.Clamp(p.GetInteger("fireflyCount"), 6L, 48L);
        double wanderRadiusPx = Math.Clamp(p.GetNumber("wanderRadiusPx"), 16.0, 140.0);
        double blinkSpeedHz = Math.Clamp(p.GetNumber("blinkSpeedHz"), 0.2, 3.0);
        double glowRadiusPx = Math.Clamp(p.GetNumber("glowRadiusPx"), 5.0, 32.0);
        ColorRgba fireflyColor = p.GetColor("fireflyColor");
        ColorRgba amberColor = new(1.0, 0.84, 0.34, fireflyColor.Alpha);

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
            SizePx = glowRadiusPx,
            Color = fireflyColor,
            SpreadPx = 0.0,
            TrailDurationUs = 0L,
            Velocity = Vector2.Zero,
            Rendering = ParticleRenderMode.Custom,
            Layer = layerMode == LayerBehind ? OverlayLayer.BehindText : OverlayLayer.AboveText,
            SeedStreamKey = "firefly-enter",
            Motion = ParticleMotion.ConstantVelocity,
        };

        var tokenSpec = enterSpec with
        {
            LifetimeUs = TokenLifeUs,
            SeedStreamKey = "firefly-token",
        };

        var enterSelector = new TimelineSelector(TimelineEventKind.BindingEntered, new TimelineScope.Project());
        var enterRows = ImmutableArray.CreateBuilder<BurstEventRow>();
        int enterCount = source.Timeline.Count(enterSelector);
        for (int i = 0; i < enterCount; i++)
        {
            if (source.Timeline.Nth(enterSelector, i) is BindingEntered ev)
            {
                enterRows.Add(new BurstEventRow(ev.EventId, fireflyCount, new BurstAnchor.SourceLine(ev.Binding.LineId), enterSpec));
            }
        }

        int tokenBurst = Math.Clamp((int)Math.Round(fireflyCount / 7.0), 1, 6);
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

        return new FireflyMeadowGlowData(
            wanderRadiusPx,
            blinkSpeedHz,
            glowRadiusPx,
            fireflyColor,
            amberColor,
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
                new VisualOutputDeclaration(BehindId, VisualPrimitiveKind.Dots, OverlayLayer.BehindText),
                new VisualOutputDeclaration(AboveId, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, FireflyMeadowGlowData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, FireflyMeadowGlowData d, VisualOutput output)
    {
        var alive = frame.Particles.Alive;
        if (alive.Length == 0)
        {
            output.DrawDots(BehindId, ImmutableArray<Dot>.Empty, OverlayLayer.BehindText);
            output.DrawDots(AboveId, ImmutableArray<Dot>.Empty, OverlayLayer.AboveText);
            return;
        }

        var lines = frame.FinalGeometry.Lines;
        var behind = ImmutableArray.CreateBuilder<Dot>(d.LayerMode == LayerAbove ? 0 : alive.Length * 3);
        var above = ImmutableArray.CreateBuilder<Dot>(d.LayerMode == LayerBehind ? 0 : alive.Length * 3);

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
            double uPhase = frame.Random.GetUnitDouble("uphs", seed);
            double uWarm = frame.Random.GetUnitDouble("uwrm", seed);
            double uSize = frame.Random.GetUnitDouble("usz", seed);
            double uRate = frame.Random.GetUnitDouble("urt", seed);
            double uLayer = frame.Random.GetUnitDouble("ulr", seed);

            // Spread around lyric periphery (above, below, flanks)
            double localOx = isEnter
                ? (uX - 0.5) * (worldBoxW + 170.0 * sizeScale)
                : (uX - 0.5) * 90.0 * sizeScale;
            double bandSide = uY < 0.5 ? -1.0 : 1.0;
            double localOy = bandSide * worldBoxH * (0.45 + 0.85 * Math.Abs(uY - 0.5) * 2.0);

            double ageSec = ageUs / 1_000_000.0;
            Point2 origin = new(
                particle.Birth.BirthPosition.X + axX * localOx + ayX * localOy,
                particle.Birth.BirthPosition.Y + axY * localOx + ayY * localOy - 14.0 * ageSec * sizeScale);

            uint curlSeed = unchecked((uint)(seed ^ (seed >> 32)));
            double amplitude = d.WanderRadiusPx * sizeScale * (0.65 + 0.65 * uSize);
            Point2 pos = Motion.CurlNoise(origin, amplitude, 0.42, ageUs, curlSeed);

            // Organic breathing blink (peaks warmly, dims softly)
            double blinkWave = 0.5 + 0.5 * Math.Sin((ageSec * d.BlinkSpeedHz * (0.75 + 0.50 * uRate) + uPhase) * Math.PI * 2.0);
            double pulse = 0.14 + 0.86 * Math.Pow(blinkWave, 2.1);

            double fadeIn = Curves.EaseOut(Math.Clamp(age01 / 0.12, 0.0, 1.0));
            double fadeOut = age01 <= 0.72 ? 1.0 : 1.0 - Ease.InQuad(Math.Clamp((age01 - 0.72) / 0.28, 0.0, 1.0));
            double baseAlpha = d.FireflyColor.Alpha * fadeIn * fadeOut * lineExitFade * pulse;
            if (baseAlpha <= 0.015)
                continue;

            ColorRgba hue = ColorRgba.Lerp(d.FireflyColor, d.AmberColor, uWarm * 0.65);
            ColorRgba coreTint = ColorRgba.Lerp(hue, ColorRgba.White, 0.72);
            double haloR = d.GlowRadiusPx * sizeScale * (0.72 + 0.48 * uSize) * (0.75 + 0.35 * pulse);
            double coreR = Math.Max(1.2, haloR * 0.21);

            bool drawAbove = d.LayerMode == LayerAbove || (d.LayerMode == LayerMixed && uLayer >= 0.58);
            double layerAtten = drawAbove ? 0.78 : 1.0;
            // Dual/triple-layer soft radial bloom + crisp bright center dot
            Dot d0 = new(pos, haloR, hue.WithAlpha(Math.Clamp(baseAlpha * 0.18 * layerAtten, 0.0, 1.0)));
            Dot d1 = new(pos, haloR * 0.46, hue.WithAlpha(Math.Clamp(baseAlpha * 0.42 * layerAtten, 0.0, 1.0)));
            Dot d2 = new(pos, coreR, coreTint.WithAlpha(Math.Clamp(baseAlpha * 0.96, 0.0, 1.0)));
            if (drawAbove)
            {
                above.Add(d0);
                above.Add(d1);
                above.Add(d2);
            }
            else
            {
                behind.Add(d0);
                behind.Add(d1);
                behind.Add(d2);
            }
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

    private static bool HasActivePresentationLoad(ImmutableArray<SourcePresentationLoad> loads, LineId lineId, long timeUs)
    {
        for (int i = 0; i < loads.Length; i++)
            if (loads[i].Binding.LineId == lineId && loads[i].Contains(timeUs)) return true;
        return false;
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
