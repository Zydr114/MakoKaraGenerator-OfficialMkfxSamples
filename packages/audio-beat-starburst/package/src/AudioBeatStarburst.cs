using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record AudioBeatStarburstData(
    int BurstCount,
    double FallbackBpm,
    double Sensitivity,
    double BurstRadiusPx,
    ColorRgba BassColor,
    ColorRgba TrebleColor,
    Signal<float>? BassSignal,
    Signal<float>? TrebleSignal) : PreparedEffect;

public sealed class AudioBeatStarburst : IPureKaraokeEffect<AudioBeatStarburstData>, IPureVisualEffect<AudioBeatStarburstData>
{
    private const long BeatBurstLifeUs = 880_000L;
    private const double RefBoxHeightPx = 56.0;

    private static readonly EmitterId BeatBurstId = new("beat-starburst");
    private static readonly EmitterId AmbientDustId = new("ambient-stardust");
    private static readonly EmitterId TokenDustId = new("token-stardust");

    private static readonly OutputId RaysBehindId = new("rays-behind");
    private static readonly OutputId RaysAboveId = new("rays-above");
    private static readonly OutputId DustBehindId = new("dust-behind");
    private static readonly OutputId DustAboveId = new("dust-above");

    public AudioBeatStarburstData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        long endUs = ResolveEndUs(source);

        int burstCount = Math.Clamp((int)p.GetInteger("burstCount"), 6, 36);
        double fallbackBpm = Math.Clamp(p.GetNumber("fallbackBpm"), 60.0, 200.0);
        double sensitivity = Math.Clamp(p.GetNumber("sensitivity"), 0.3, 2.0);
        double burstRadiusPx = Math.Clamp(p.GetNumber("burstRadiusPx"), 40.0, 260.0);
        ColorRgba bassColor = p.GetColor("bassColor");
        ColorRgba trebleColor = p.GetColor("trebleColor");

        Signal<float>? bassSignal = source.Audio.Mix.Availability == AudioAvailability.Available
            ? source.Audio.Mix.Band(40.0, 180.0).AttackRelease(16.0, 160.0)
            : null;
        Signal<float>? trebleSignal = source.Audio.Mix.Availability == AudioAvailability.Available
            ? source.Audio.Mix.Band(2400.0, 9000.0).AttackRelease(16.0, 160.0)
            : null;

        var beatSpec = new ParticleSpec
        {
            LifetimeUs = BeatBurstLifeUs,
            SizePx = 6.0,
            Color = bassColor,
            SpreadPx = 0.0,
            TrailDurationUs = 0,
            Velocity = Vector2.Zero,
            Rendering = ParticleRenderMode.Custom,
            Layer = OverlayLayer.AboveText,
            SeedStreamKey = "beat-starburst",
            Motion = ParticleMotion.ConstantVelocity,
        };

        Point2 canvasCenter = new(source.CanvasSize.X * 0.5, source.CanvasSize.Y * 0.5);
        var beatPlan = new RhythmEmissionPlan(
            BeatBurstId,
            EmitterSource.AudioBeat(canvasCenter, count: burstCount),
            beatSpec);

        var dustSpec = beatSpec with
        {
            LifetimeUs = 4_600_000L,
            SizePx = 3.5,
            Color = trebleColor,
            Layer = OverlayLayer.BehindText,
            SeedStreamKey = "ambient-stardust",
        };

        var tokenDustSpec = dustSpec with
        {
            LifetimeUs = 2_400_000L,
            SeedStreamKey = "token-stardust",
        };

        var enterSel = new TimelineSelector(TimelineEventKind.BindingEntered, new TimelineScope.Project());
        var enterRows = ImmutableArray.CreateBuilder<BurstEventRow>();
        int enterCount = source.Timeline.Count(enterSel);
        for (int i = 0; i < enterCount; i++)
        {
            if (source.Timeline.Nth(enterSel, i) is BindingEntered ev)
            {
                enterRows.Add(new BurstEventRow(ev.EventId, 16, new BurstAnchor.SourceLine(ev.Binding.LineId), dustSpec));
            }
        }
        var lineDustPlan = new EventBurstPlan(AmbientDustId, enterSel, enterRows.ToImmutable());

        var loadRange = new TimeRange(0, endUs + 2_000_000L);
        var loads = source.Indexes.Presentations.GetRange(loadRange, new SourceFilter.Project());
        var tokenSel = new TimelineSelector(TimelineEventKind.TokenStarted, new TimelineScope.Project());
        var tokenRows = ImmutableArray.CreateBuilder<BurstEventRow>();
        int tokenCount = source.Timeline.Count(tokenSel);
        for (int i = 0; i < tokenCount; i++)
        {
            if (source.Timeline.Nth(tokenSel, i) is TokenStarted ev &&
                HasActivePresentationLoad(loads, ev.LineId, ev.TimeUs))
            {
                tokenRows.Add(new BurstEventRow(ev.EventId, 3, new BurstAnchor.SourceToken(ev.TokenId), tokenDustSpec));
            }
        }
        var tokenDustPlan = new EventBurstPlan(TokenDustId, tokenSel, tokenRows.ToImmutable());

        return new AudioBeatStarburstData(
            burstCount,
            fallbackBpm,
            sensitivity,
            burstRadiusPx,
            bassColor,
            trebleColor,
            bassSignal,
            trebleSignal)
        {
            Particles = new ParticleSchedule([], [lineDustPlan, tokenDustPlan])
            {
                Rhythm = [beatPlan],
            },
            VisualOutputs =
            [
                new VisualOutputDeclaration(RaysBehindId, VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
                new VisualOutputDeclaration(RaysAboveId, VisualPrimitiveKind.Segments, OverlayLayer.AboveText),
                new VisualOutputDeclaration(DustBehindId, VisualPrimitiveKind.Dots, OverlayLayer.BehindText),
                new VisualOutputDeclaration(DustAboveId, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, AudioBeatStarburstData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, AudioBeatStarburstData d, VisualOutput output)
    {
        var lines = frame.FinalGeometry.Lines;
        var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
        var tokenGeoms = frame.FinalGeometry.Tokens;
        var alive = frame.Particles.Alive;
        long now = frame.TimeUs;

        if (lines.Length == 0)
        {
            EmitEmpty(output);
            return;
        }

        var raysBehind = ImmutableArray.CreateBuilder<Segment>();
        var raysAbove = ImmutableArray.CreateBuilder<Segment>();
        var dustBehind = ImmutableArray.CreateBuilder<Dot>();
        var dustAbove = ImmutableArray.CreateBuilder<Dot>();

        // 1. Sample optional spectrum energy
        double bassEnergy = 0.65;
        double trebleEnergy = 0.55;
        if (d.BassSignal is not null && frame.Audio.Mix.AvailabilityAt(now) == AudioAvailability.Available)
        {
            float? b = d.BassSignal.Sample(now);
            float? t = d.TrebleSignal?.Sample(now);
            if (b is { } bv) bassEnergy = Math.Clamp(0.42 + bv * 2.2 * d.Sensitivity, 0.25, 1.45);
            if (t is { } tv) trebleEnergy = Math.Clamp(0.38 + tv * 2.8 * d.Sensitivity, 0.25, 1.45);
        }
        else
        {
            bassEnergy = Math.Clamp(0.75 * d.Sensitivity, 0.35, 1.35);
            trebleEnergy = Math.Clamp(0.68 * d.Sensitivity, 0.35, 1.35);
        }

        // 2. Locate active singing anchor (or first visible line center) for beat bursts
        Point2 beatAnchor = new(frame.CanvasSize.X * 0.5, frame.CanvasSize.Y * 0.5);
        double anchorScale = 1.0;
        double activeLineFade = 1.0;
        bool hasActiveAnchor = false;

        for (int t = 0; t < tokens.Length; t++)
        {
            var tok = tokens[t];
            if (!tok.Performance.IsCurrent)
                continue;

            for (int g = 0; g < tokenGeoms.Length; g++)
            {
                if (tokenGeoms[g].WithRuby != tok.WithRuby)
                    continue;
                Rect2 adv = tokenGeoms[g].BaseGeometry.AdvanceBounds;
                double prog = Math.Clamp(tok.Performance.Progress ?? 0.5, 0.0, 1.0);
                beatAnchor = tokenGeoms[g].BaseGeometry.MapPoint(new Point2(adv.Left + adv.Width * prog, adv.Center.Y));
                Vector2 dv = tokenGeoms[g].BaseGeometry.MapVectorAt(adv.Center, new Vector2(0.0, Math.Max(8.0, adv.Height)));
                anchorScale = Math.Clamp(Math.Sqrt(dv.X * dv.X + dv.Y * dv.Y) / RefBoxHeightPx, 0.45, 4.5);
                hasActiveAnchor = true;
                break;
            }
            if (hasActiveAnchor)
                break;
        }

        if (!hasActiveAnchor)
        {
            var lineGeom = lines[0];
            Rect2 box = lineGeom.BaseGeometry.InkBounds is { Width: > 1.0, Height: > 1.0 } ink ? ink : lineGeom.BaseGeometry.AdvanceBounds;
            beatAnchor = lineGeom.BaseGeometry.MapPoint(box.Center);
            Vector2 dv = lineGeom.BaseGeometry.MapVectorAt(box.Center, new Vector2(0.0, Math.Max(8.0, box.Height)));
            anchorScale = Math.Clamp(Math.Sqrt(dv.X * dv.X + dv.Y * dv.Y) / RefBoxHeightPx, 0.45, 4.5);
            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(lineGeom.Target.BindingId);
            if (pres?.HideTimeUs is { } hideUs && now >= hideUs)
            {
                double exitU = Math.Clamp((now - hideUs) / 900_000.0, 0.0, 1.0);
                activeLineFade = Math.Clamp(1.0 - exitU * exitU, 0.0, 1.0);
            }
        }

        // 3. Render ambient drifting stardust + check real audio beat bursts
        int realBeatParticles = 0;
        long lastBeatUs = long.MinValue;

        for (int i = 0; i < alive.Length; i++)
        {
            var particle = alive[i];
            if (particle.Id.EmitterId == BeatBurstId)
            {
                realBeatParticles++;
                long ageUs = now - particle.BirthUs;
                if (ageUs >= 0L && ageUs < BeatBurstLifeUs && activeLineFade > 0.02)
                {
                    int ord = particle.Id.Origin is ParticleOrigin.Burst bo ? bo.ParticleOrdinal : i;
                    ulong seed = ComputeParticleSeed(particle);
                    EmitStarburstRay(
                        frame.Random, beatAnchor, anchorScale, ageUs, BeatBurstLifeUs, ord, d.BurstCount,
                        seed, d, bassEnergy, trebleEnergy, activeLineFade,
                        raysBehind, raysAbove, dustBehind, dustAbove);

                    if (particle.BirthUs != lastBeatUs && ageUs < 340_000L)
                    {
                        lastBeatUs = particle.BirthUs;
                        EmitShockwaveRing(beatAnchor, anchorScale, ageUs, d, bassEnergy, activeLineFade, raysBehind);
                    }
                }
                continue;
            }

            bool isAmbientLine = particle.Id.EmitterId == AmbientDustId;
            if (!isAmbientLine && particle.Id.EmitterId != TokenDustId)
                continue;

            LineGeometrySample? lineGeom = FindLineGeometry(lines, particle.Source.BindingId);
            if (lineGeom is null)
                continue;

            long rawAgeUs = now - particle.BirthUs;
            if (rawAgeUs < 0L)
                continue;

            ulong dSeed = ComputeParticleSeed(particle);
            double rStagger = frame.Random.GetUnitDouble("stagger", dSeed);
            long staggerUs = isAmbientLine ? (long)(rStagger * 1_400_000.0) : (long)(rStagger * 140_000.0);
            long dAgeUs = rawAgeUs - staggerUs;
            if (dAgeUs < 0L)
                continue;

            long dLife = Math.Max(1L, particle.DeathUs - particle.BirthUs - staggerUs);
            double dAge01 = Math.Clamp(dAgeUs / (double)dLife, 0.0, 1.0);
            if (dAge01 <= 0.001 || dAge01 >= 0.995)
                continue;

            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(particle.Source.BindingId);
            double lineExitFade = 1.0;
            if (pres?.HideTimeUs is { } hideUs && now >= hideUs)
            {
                double exitU = Math.Clamp((now - hideUs) / 900_000.0, 0.0, 1.0);
                lineExitFade = Math.Clamp(1.0 - exitU * exitU, 0.0, 1.0);
            }
            if (lineExitFade <= 0.02)
                continue;

            Rect2 box = lineGeom.BaseGeometry.InkBounds is { Width: > 1.0, Height: > 1.0 } ink ? ink : lineGeom.BaseGeometry.AdvanceBounds;
            Vector2 downVec = lineGeom.BaseGeometry.MapVectorAt(box.Center, new Vector2(0.0, Math.Max(8.0, box.Height)));
            double scale = Math.Clamp(Math.Sqrt(downVec.X * downVec.X + downVec.Y * downVec.Y) / RefBoxHeightPx, 0.45, 4.5);

            double rx = frame.Random.GetUnitDouble("dx", dSeed);
            double ry = frame.Random.GetUnitDouble("dy", dSeed);
            double rPhase = frame.Random.GetUnitDouble("dph", dSeed);
            double rCol = frame.Random.GetUnitDouble("dcol", dSeed);
            double rLayer = frame.Random.GetUnitDouble("dlayer", dSeed);

            Point2 origin = isAmbientLine
                ? lineGeom.BaseGeometry.MapPoint(new Point2(box.Left - 45.0 + (box.Width + 90.0) * rx, box.Top - box.Height * 0.55 + box.Height * 2.1 * ry))
                : new Point2(particle.Birth.BirthPosition.X + (rx - 0.5) * 60.0 * scale, particle.Birth.BirthPosition.Y + (ry - 0.5) * 50.0 * scale);

            double ageSec = dAgeUs / 1_000_000.0;
            Point2 pos = new(
                origin.X + Math.Sin(ageSec * 1.8 + rPhase * 6.28) * 14.0 * scale,
                origin.Y - (14.0 + 18.0 * rx) * scale * ageSec);

            double fadeIn = Curves.EaseOut(Math.Clamp(dAge01 / 0.16, 0.0, 1.0));
            double fadeOut = dAge01 <= 0.50 ? 1.0 : 1.0 - Ease.InQuad(Math.Clamp((dAge01 - 0.50) / 0.50, 0.0, 1.0));
            double twinkle = 0.55 + 0.45 * Math.Sin(ageSec * 6.5 + rPhase * 6.28);
            double alpha = Math.Clamp(0.68 * fadeIn * fadeOut * lineExitFade * twinkle, 0.0, 1.0);
            if (alpha <= 0.015)
                continue;

            ColorRgba col = ColorRgba.Lerp(d.BassColor, d.TrebleColor, rCol);
            double radius = (1.2 + 1.8 * rx) * scale;
            Dot dot = new(pos, radius, col.WithAlpha(alpha));
            if (rLayer >= 0.65) dustAbove.Add(dot);
            else dustBehind.Add(dot);
        }

        // 4. Deterministic fallbackBpm bursts when no audio rhythm track or no beats exist
        bool audioRhythmReady = frame.Audio.Rhythm.Availability == AudioAvailability.Available &&
                                frame.Audio.Rhythm.Beats(0, now + 1L).Length > 0;
        if (realBeatParticles == 0 && !audioRhythmReady && activeLineFade > 0.02)
        {
            long periodUs = Math.Max(250_000L, (long)Math.Round(60_000_000.0 / d.FallbackBpm));
            long currentBeatIdx = now / periodUs;
            for (long bIdx = currentBeatIdx; bIdx >= Math.Max(0L, currentBeatIdx - 1); bIdx--)
            {
                long beatUs = bIdx * periodUs;
                long ageUs = now - beatUs;
                if (ageUs < 0L || ageUs >= BeatBurstLifeUs)
                    continue;

                if (ageUs < 340_000L)
                    EmitShockwaveRing(beatAnchor, anchorScale, ageUs, d, bassEnergy, activeLineFade, raysBehind);

                for (int k = 0; k < d.BurstCount; k++)
                {
                    ulong fSeed = unchecked((ulong)bIdx * 0xBF58476D1CE4E5B9UL) ^ unchecked((ulong)k * 0x94D049BB133111EBUL);
                    EmitStarburstRay(
                        frame.Random, beatAnchor, anchorScale, ageUs, BeatBurstLifeUs, k, d.BurstCount,
                        fSeed, d, bassEnergy, trebleEnergy, activeLineFade,
                        raysBehind, raysAbove, dustBehind, dustAbove);
                }
            }
        }

        output.DrawSegments(RaysBehindId, raysBehind.Count == 0 ? ImmutableArray<Segment>.Empty : raysBehind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawSegments(RaysAboveId, raysAbove.Count == 0 ? ImmutableArray<Segment>.Empty : raysAbove.ToImmutable(), OverlayLayer.AboveText);
        output.DrawDots(DustBehindId, dustBehind.Count == 0 ? ImmutableArray<Dot>.Empty : dustBehind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawDots(DustAboveId, dustAbove.Count == 0 ? ImmutableArray<Dot>.Empty : dustAbove.ToImmutable(), OverlayLayer.AboveText);
    }

    private static void EmitStarburstRay(
        DeterministicRandom random,
        Point2 origin,
        double scale,
        long ageUs,
        long lifeUs,
        int ordinal,
        int totalCount,
        ulong seed,
        AudioBeatStarburstData d,
        double bassEnergy,
        double trebleEnergy,
        double lineFade,
        ImmutableArray<Segment>.Builder raysBehind,
        ImmutableArray<Segment>.Builder raysAbove,
        ImmutableArray<Dot>.Builder dustBehind,
        ImmutableArray<Dot>.Builder dustAbove)
    {
        double age01 = Math.Clamp(ageUs / (double)lifeUs, 0.0, 1.0);
        if (age01 <= 0.001 || age01 >= 0.99)
            return;

        double r1 = random.GetUnitDouble("sb1", seed);
        double r2 = random.GetUnitDouble("sb2", seed);
        double r3 = random.GetUnitDouble("sb3", seed);
        double rLayer = random.GetUnitDouble("sbl", seed);

        double baseAngle = (ordinal / (double)Math.Max(1, totalCount)) * Math.PI * 2.0 + (r1 - 0.5) * 0.28;
        double reach = d.BurstRadiusPx * scale * (0.55 + 0.60 * r2) * Math.Clamp(0.75 + 0.35 * bassEnergy, 0.5, 1.5);

        double travel = Curves.EaseOut(Math.Clamp(age01 / 0.72, 0.0, 1.0));
        double tailLag = Curves.EaseOut(Math.Clamp(Math.Max(0.0, age01 - 0.14) / 0.76, 0.0, 1.0));
        double headDist = reach * travel;
        double tailDist = reach * tailLag * 0.86;

        double dx = Math.Cos(baseAngle);
        double dy = Math.Sin(baseAngle);

        Point2 head = new(origin.X + dx * headDist, origin.Y + dy * headDist);
        Point2 tail = new(origin.X + dx * tailDist, origin.Y + dy * tailDist);

        double fadeOut = age01 <= 0.32 ? 1.0 : 1.0 - Ease.InQuad(Math.Clamp((age01 - 0.32) / 0.68, 0.0, 1.0));
        double alpha = Math.Clamp(fadeOut * lineFade * (0.82 + 0.18 * trebleEnergy), 0.0, 1.0);
        if (alpha <= 0.015)
            return;

        ColorRgba tone = ColorRgba.Lerp(d.BassColor, d.TrebleColor, r3);
        ColorRgba coreWhite = ColorRgba.Lerp(tone, ColorRgba.White, 0.62);
        bool drawAbove = rLayer >= 0.78;

        double rayW = Math.Max(1.0, (1.6 + 1.8 * r2) * scale * (1.0 - 0.45 * age01));
        Segment glowRay = new(tail, head, rayW * 2.4, tone.WithAlpha(Math.Clamp(alpha * 0.34 * tone.Alpha, 0.0, 1.0)));
        Segment coreRay = new(tail, head, rayW, coreWhite.WithAlpha(Math.Clamp(alpha * 0.94 * tone.Alpha, 0.0, 1.0)));
        if (drawAbove) { raysAbove.Add(glowRay); raysAbove.Add(coreRay); }
        else { raysBehind.Add(glowRay); raysBehind.Add(coreRay); }

        double dotR = Math.Max(0.9, (1.8 + 2.2 * r2) * scale * (1.0 - 0.40 * age01));
        Dot headGlow = new(head, dotR * 2.1, tone.WithAlpha(Math.Clamp(alpha * 0.32 * tone.Alpha, 0.0, 1.0)));
        Dot headCore = new(head, dotR, coreWhite.WithAlpha(Math.Clamp(alpha * 0.96 * tone.Alpha, 0.0, 1.0)));
        if (drawAbove) { dustAbove.Add(headGlow); dustAbove.Add(headCore); }
        else { dustBehind.Add(headGlow); dustBehind.Add(headCore); }
    }

    private static void EmitShockwaveRing(
        Point2 center,
        double scale,
        long ageUs,
        AudioBeatStarburstData d,
        double bassEnergy,
        double lineFade,
        ImmutableArray<Segment>.Builder raysBehind)
    {
        double u = Math.Clamp(ageUs / 340_000.0, 0.0, 1.0);
        double r = d.BurstRadiusPx * 0.58 * scale * Curves.EaseOut(u) * Math.Clamp(0.8 + 0.25 * bassEnergy, 0.6, 1.4);
        if (r < 4.0)
            return;
        double alpha = Math.Clamp((1.0 - u) * (1.0 - u) * 0.55 * lineFade * d.BassColor.Alpha, 0.0, 1.0);
        if (alpha <= 0.015)
            return;

        ColorRgba col = d.BassColor.WithAlpha(alpha);
        const int segs = 24;
        double width = Math.Max(1.0, (2.6 - 1.6 * u) * scale);
        for (int s = 0; s < segs; s++)
        {
            double a0 = s * (Math.PI * 2.0 / segs);
            double a1 = (s + 1) * (Math.PI * 2.0 / segs);
            raysBehind.Add(new Segment(
                new Point2(center.X + Math.Cos(a0) * r, center.Y + Math.Sin(a0) * r),
                new Point2(center.X + Math.Cos(a1) * r, center.Y + Math.Sin(a1) * r),
                width, col));
        }
    }

    private static void EmitEmpty(VisualOutput output)
    {
        output.DrawSegments(RaysBehindId, ImmutableArray<Segment>.Empty, OverlayLayer.BehindText);
        output.DrawSegments(RaysAboveId, ImmutableArray<Segment>.Empty, OverlayLayer.AboveText);
        output.DrawDots(DustBehindId, ImmutableArray<Dot>.Empty, OverlayLayer.BehindText);
        output.DrawDots(DustAboveId, ImmutableArray<Dot>.Empty, OverlayLayer.AboveText);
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
