using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record DreamyBokehOrbsData(
    SpriteHandle DiscSmall,
    SpriteHandle DiscLarge,
    SpriteHandle RingSmall,
    SpriteHandle RingLarge,
    double MaxSizePx,
    double DriftSpeedPx,
    double BreathSoftness,
    ColorRgba ColorA,
    ColorRgba ColorB,
    double FallbackBpm,
    int LayerMode,
    Signal<float>? RmsSignal) : PreparedEffect;

public sealed class DreamyBokehOrbs : IPureKaraokeEffect<DreamyBokehOrbsData>, IPureVisualEffect<DreamyBokehOrbsData>
{
    private const int LayerAbove = 0;
    private const int LayerBehind = 1;
    private const int LayerMixed = 2;
    private const double RefBoxHeightPx = 56.0;

    private static readonly EmitterId LineBokehId = new("line-bokeh");
    private static readonly EmitterId TokenBokehId = new("token-bokeh");
    private static readonly OutputId OrbsBehindId = new("orbs-behind");
    private static readonly OutputId OrbsAboveId = new("orbs-above");

    public DreamyBokehOrbsData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        long endUs = ResolveEndUs(source);

        int orbCount = Math.Clamp((int)p.GetInteger("orbCount"), 6, 48);
        double maxSizePx = Math.Clamp(p.GetNumber("maxSizePx"), 18.0, 120.0);
        double driftSpeedPx = Math.Clamp(p.GetNumber("driftSpeedPx"), 6.0, 80.0);
        double breathSoftness = Math.Clamp(p.GetNumber("breathSoftness"), 0.1, 1.0);
        ColorRgba colorA = p.GetColor("colorA");
        ColorRgba colorB = p.GetColor("colorB");
        double fallbackBpm = Math.Clamp(p.GetNumber("fallbackBpm"), 40.0, 180.0);

        string layerEnum = p.GetEnum("layer");
        int layerMode = string.Equals(layerEnum, "behind", StringComparison.Ordinal)
            ? LayerBehind
            : string.Equals(layerEnum, "above", StringComparison.Ordinal)
                ? LayerAbove
                : LayerMixed;

        Signal<float>? rmsSignal = source.Audio.Mix.Availability == AudioAvailability.Available
            ? source.Audio.Mix.Rms().AttackRelease(24.0, 240.0)
            : null;

        var lineSpec = new ParticleSpec
        {
            LifetimeUs = 4_900_000L,
            SizePx = maxSizePx,
            Color = colorA,
            SpreadPx = 0.0,
            TrailDurationUs = 0,
            Velocity = Vector2.Zero,
            Rendering = ParticleRenderMode.Custom,
            Layer = layerMode == LayerAbove ? OverlayLayer.AboveText : OverlayLayer.BehindText,
            SeedStreamKey = "bokeh-line",
            Motion = ParticleMotion.ConstantVelocity,
        };

        var tokenSpec = lineSpec with
        {
            LifetimeUs = 3_200_000L,
            SeedStreamKey = "bokeh-token",
        };

        var enterSel = new TimelineSelector(TimelineEventKind.BindingEntered, new TimelineScope.Project());
        var enterRows = ImmutableArray.CreateBuilder<BurstEventRow>();
        int enterCount = source.Timeline.Count(enterSel);
        for (int i = 0; i < enterCount; i++)
        {
            if (source.Timeline.Nth(enterSel, i) is BindingEntered ev)
            {
                enterRows.Add(new BurstEventRow(
                    ev.EventId,
                    orbCount,
                    new BurstAnchor.SourceLine(ev.Binding.LineId),
                    lineSpec));
            }
        }
        var linePlan = new EventBurstPlan(LineBokehId, enterSel, enterRows.ToImmutable());

        var loadRange = new TimeRange(0, endUs + 2_000_000L);
        var loads = source.Indexes.Presentations.GetRange(loadRange, new SourceFilter.Project());
        var tokenSel = new TimelineSelector(TimelineEventKind.TokenStarted, new TimelineScope.Project());
        var tokenRows = ImmutableArray.CreateBuilder<BurstEventRow>();
        int refillCount = Math.Clamp((int)Math.Ceiling(orbCount / 8.0), 1, 5);
        int tokenCount = source.Timeline.Count(tokenSel);
        for (int i = 0; i < tokenCount; i++)
        {
            if (source.Timeline.Nth(tokenSel, i) is TokenStarted ev &&
                HasActivePresentationLoad(loads, ev.LineId, ev.TimeUs))
            {
                tokenRows.Add(new BurstEventRow(
                    ev.EventId,
                    refillCount,
                    new BurstAnchor.SourceToken(ev.TokenId),
                    tokenSpec));
            }
        }
        var tokenPlan = new EventBurstPlan(TokenBokehId, tokenSel, tokenRows.ToImmutable());

        return new DreamyBokehOrbsData(
            source.Resources.GetSprite("bokeh-disc", "small"),
            source.Resources.GetSprite("bokeh-disc", "large"),
            source.Resources.GetSprite("bokeh-ring", "small"),
            source.Resources.GetSprite("bokeh-ring", "large"),
            maxSizePx,
            driftSpeedPx,
            breathSoftness,
            colorA,
            colorB,
            fallbackBpm,
            layerMode,
            rmsSignal)
        {
            Particles = new ParticleSchedule([], [linePlan, tokenPlan]),
            VisualOutputs =
            [
                new VisualOutputDeclaration(OrbsBehindId, VisualPrimitiveKind.Sprites, OverlayLayer.BehindText, VisualResourceKind.SvgAtlas),
                new VisualOutputDeclaration(OrbsAboveId, VisualPrimitiveKind.Sprites, OverlayLayer.AboveText, VisualResourceKind.SvgAtlas),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, DreamyBokehOrbsData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, DreamyBokehOrbsData d, VisualOutput output)
    {
        var alive = frame.Particles.Alive;
        var lines = frame.FinalGeometry.Lines;
        if (alive.Length == 0 || lines.Length == 0)
        {
            output.DrawAtlasSprites(OrbsBehindId, ImmutableArray<AtlasSprite>.Empty, OverlayLayer.BehindText);
            output.DrawAtlasSprites(OrbsAboveId, ImmutableArray<AtlasSprite>.Empty, OverlayLayer.AboveText);
            return;
        }

        var behind = ImmutableArray.CreateBuilder<AtlasSprite>(d.LayerMode == LayerAbove ? 0 : alive.Length);
        var above = ImmutableArray.CreateBuilder<AtlasSprite>(d.LayerMode == LayerBehind ? 0 : alive.Length);

        long now = frame.TimeUs;
        double nowSec = now / 1_000_000.0;

        double audioPulse = 0.0;
        if (d.RmsSignal is not null && frame.Audio.Mix.AvailabilityAt(now) == AudioAvailability.Available)
        {
            float? rms = d.RmsSignal.Sample(now);
            if (rms is { } rv)
                audioPulse = Math.Clamp(rv * 2.4, 0.0, 1.0);
        }
        else
        {
            double beatHz = d.FallbackBpm / 60.0;
            audioPulse = 0.5 + 0.5 * Math.Sin(nowSec * beatHz * Math.PI);
        }

        for (int i = 0; i < alive.Length; i++)
        {
            var particle = alive[i];
            bool isLineBurst = particle.Id.EmitterId == LineBokehId;
            if (!isLineBurst && particle.Id.EmitterId != TokenBokehId)
                continue;

            LineGeometrySample? lineGeom = FindLineGeometry(lines, particle.Source.BindingId);
            if (lineGeom is null)
                continue;

            long rawAgeUs = now - particle.BirthUs;
            if (rawAgeUs < 0L)
                continue;

            ulong seed = ComputeParticleSeed(particle);
            double rStagger = frame.Random.GetUnitDouble("stagger", seed);
            long staggerUs = isLineBurst ? (long)(rStagger * 850_000.0) : (long)(rStagger * 180_000.0);
            long ageUs = rawAgeUs - staggerUs;
            if (ageUs < 0L)
                continue;

            long life = Math.Max(1L, particle.DeathUs - particle.BirthUs - staggerUs);
            double age01 = Math.Clamp(ageUs / (double)life, 0.0, 1.0);
            if (age01 <= 0.001 || age01 >= 0.995)
                continue;

            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(particle.Source.BindingId);
            double lineExitFade = 1.0;
            if (pres?.HideTimeUs is { } hideUs && now >= hideUs)
            {
                double exitU = Math.Clamp((now - hideUs) / 950_000.0, 0.0, 1.0);
                lineExitFade = Math.Clamp(1.0 - exitU * exitU, 0.0, 1.0);
            }
            if (lineExitFade <= 0.02)
                continue;

            Rect2 box = lineGeom.BaseGeometry.InkBounds is { Width: > 1.0, Height: > 1.0 } ink
                ? ink
                : lineGeom.BaseGeometry.AdvanceBounds;
            Vector2 downVec = lineGeom.BaseGeometry.MapVectorAt(box.Center, new Vector2(0.0, Math.Max(8.0, box.Height)));
            double worldBoxH = Math.Max(8.0, Math.Sqrt(downVec.X * downVec.X + downVec.Y * downVec.Y));
            double scale = Math.Clamp(worldBoxH / RefBoxHeightPx, 0.45, 4.5);

            double rX = frame.Random.GetUnitDouble("bx", seed);
            double rY = frame.Random.GetUnitDouble("by", seed);
            double rTier = frame.Random.GetUnitDouble("tier", seed);
            double rRing = frame.Random.GetUnitDouble("ring", seed);
            double rDir = frame.Random.GetUnitDouble("dir", seed);
            double rPhase = frame.Random.GetUnitDouble("ph", seed);
            double rCol = frame.Random.GetUnitDouble("col", seed);
            double rLayer = frame.Random.GetUnitDouble("layer", seed);

            Point2 origin;
            if (isLineBurst)
            {
                double localX = box.Left - 56.0 + (box.Width + 112.0) * rX;
                double localY = box.Top - box.Height * 0.85 + box.Height * 2.70 * rY;
                origin = lineGeom.BaseGeometry.MapPoint(new Point2(localX, localY));
            }
            else
            {
                origin = new Point2(
                    particle.Birth.BirthPosition.X + (rX - 0.5) * 140.0 * scale,
                    particle.Birth.BirthPosition.Y + (rY - 0.5) * 120.0 * scale);
            }

            double ageSec = ageUs / 1_000_000.0;

            // Three bokeh depth tiers: small crisp (0.34), medium soft (0.64), large out-of-focus (1.0)
            double tierMul = rTier < 0.36 ? 0.34 : (rTier < 0.76 ? 0.64 : 1.0);
            double speed = d.DriftSpeedPx * scale * (0.55 + 0.75 * tierMul);
            double angle = (rDir - 0.5) * Math.PI * 1.4 - Math.PI * 0.5;
            double swayX = Math.Sin(nowSec * (0.85 + 0.45 * rPhase) + rPhase * 6.28) * 14.0 * scale * tierMul;
            double swayY = Math.Cos(nowSec * (0.70 + 0.40 * rDir) + rX * 6.28) * 10.0 * scale * tierMul;

            Point2 pos = new(
                origin.X + Math.Cos(angle) * speed * ageSec + swayX,
                origin.Y + Math.Sin(angle) * speed * ageSec * 0.65 + swayY);

            double fadeIn = Curves.EaseOut(Math.Clamp(age01 / 0.20, 0.0, 1.0));
            double fadeOut = age01 <= 0.55 ? 1.0 : 1.0 - Ease.InQuad(Math.Clamp((age01 - 0.55) / 0.45, 0.0, 1.0));
            double breathWave = 0.5 + 0.5 * Math.Sin(nowSec * (1.6 + 1.1 * rPhase) + rPhase * 6.28);
            double breathMod = (1.0 - 0.36 * d.BreathSoftness) + (0.24 * breathWave + 0.26 * audioPulse) * d.BreathSoftness;

            double orbSize = Math.Max(6.0, d.MaxSizePx * scale * tierMul * (0.86 + 0.22 * breathMod));
            bool isRing = rRing < 0.32;

            ColorRgba baseTone = ColorRgba.Lerp(d.ColorA, d.ColorB, rCol);
            bool drawAbove = d.LayerMode == LayerAbove || (d.LayerMode == LayerMixed && rLayer >= 0.74);
            double discBoost = isRing ? 1.0 : 1.24;
            double tierAlpha = tierMul > 0.85 ? 0.46 : (tierMul > 0.5 ? 0.64 : 0.82);
            double layerCap = drawAbove ? 0.38 : 0.96;
            double alpha = Math.Clamp(baseTone.Alpha * tierAlpha * discBoost * layerCap * fadeIn * fadeOut * lineExitFade * (0.78 + 0.22 * breathMod), 0.0, 1.0);
            if (alpha <= 0.015)
                continue;

            SpriteHandle sprite = isRing
                ? (orbSize > 44.0 ? d.RingLarge : d.RingSmall)
                : (orbSize > 44.0 ? d.DiscLarge : d.DiscSmall);

            Affine2 mat = new(orbSize, 0.0, 0.0, orbSize, pos.X - orbSize * 0.5, pos.Y - orbSize * 0.5);
            var item = new AtlasSprite(sprite, mat, baseTone.WithAlpha(alpha));
            if (drawAbove) above.Add(item);
            else behind.Add(item);
        }

        output.DrawAtlasSprites(OrbsBehindId, behind.Count == 0 ? ImmutableArray<AtlasSprite>.Empty : behind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawAtlasSprites(OrbsAboveId, above.Count == 0 ? ImmutableArray<AtlasSprite>.Empty : above.ToImmutable(), OverlayLayer.AboveText);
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
