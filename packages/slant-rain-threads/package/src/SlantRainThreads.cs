using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record SlantRainThreadsData(
    double SlantRad,
    double ThreadLengthPx,
    double FallSpeedPx,
    ColorRgba RainColor,
    int LayerMode) : PreparedEffect;

public sealed class SlantRainThreads : IPureKaraokeEffect<SlantRainThreadsData>, IPureVisualEffect<SlantRainThreadsData>
{
    private const int LayerAbove = 0;
    private const int LayerBehind = 1;
    private const int LayerMixed = 2;
    private const double RefBoxHeightPx = 56.0;
    private const long EnterLifeUs = 5_000_000L;
    private const long TokenLifeUs = 4_200_000L;
    private const long ExitFadeUs = 850_000L;

    private static readonly EmitterId EnterEmitter = new("enter-rain");
    private static readonly EmitterId TokenEmitter = new("token-rain");
    private static readonly OutputId ThreadsBehindId = new("threads-behind");
    private static readonly OutputId ThreadsAboveId = new("threads-above");
    private static readonly OutputId MistBehindId = new("mist-behind");
    private static readonly OutputId MistAboveId = new("mist-above");

    public SlantRainThreadsData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        int rainDensity = (int)Math.Clamp(p.GetInteger("rainDensity"), 8L, 72L);
        double slantDeg = Math.Clamp(p.GetNumber("slantDeg"), -45.0, 45.0);
        double threadLengthPx = Math.Clamp(p.GetNumber("threadLengthPx"), 18.0, 130.0);
        double fallSpeedPx = Math.Clamp(p.GetNumber("fallSpeedPx"), 180.0, 1100.0);
        ColorRgba rainColor = p.GetColor("rainColor");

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
            SizePx = 2.0,
            Color = rainColor,
            SpreadPx = 0.0,
            TrailDurationUs = 0L,
            Velocity = Vector2.Zero,
            Rendering = ParticleRenderMode.Custom,
            Layer = layerMode == LayerBehind ? OverlayLayer.BehindText : OverlayLayer.AboveText,
            SeedStreamKey = "slant-rain-enter",
            Motion = ParticleMotion.ConstantVelocity,
        };

        var tokenSpec = enterSpec with
        {
            LifetimeUs = TokenLifeUs,
            SeedStreamKey = "slant-rain-token",
        };

        var enterSelector = new TimelineSelector(TimelineEventKind.BindingEntered, new TimelineScope.Project());
        var enterRows = ImmutableArray.CreateBuilder<BurstEventRow>();
        int enterCount = source.Timeline.Count(enterSelector);
        for (int i = 0; i < enterCount; i++)
        {
            if (source.Timeline.Nth(enterSelector, i) is BindingEntered ev)
            {
                enterRows.Add(new BurstEventRow(ev.EventId, rainDensity, new BurstAnchor.SourceLine(ev.Binding.LineId), enterSpec));
            }
        }

        int tokenBurst = Math.Clamp((int)Math.Round(rainDensity / 3.8), 3, 14);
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

        return new SlantRainThreadsData(
            slantDeg * (Math.PI / 180.0),
            threadLengthPx,
            fallSpeedPx,
            rainColor,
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
                new VisualOutputDeclaration(ThreadsBehindId, VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
                new VisualOutputDeclaration(ThreadsAboveId, VisualPrimitiveKind.Segments, OverlayLayer.AboveText),
                new VisualOutputDeclaration(MistBehindId, VisualPrimitiveKind.Dots, OverlayLayer.BehindText),
                new VisualOutputDeclaration(MistAboveId, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, SlantRainThreadsData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, SlantRainThreadsData d, VisualOutput output)
    {
        var alive = frame.Particles.Alive;
        if (alive.Length == 0)
        {
            output.DrawSegments(ThreadsBehindId, ImmutableArray<Segment>.Empty, OverlayLayer.BehindText);
            output.DrawSegments(ThreadsAboveId, ImmutableArray<Segment>.Empty, OverlayLayer.AboveText);
            output.DrawDots(MistBehindId, ImmutableArray<Dot>.Empty, OverlayLayer.BehindText);
            output.DrawDots(MistAboveId, ImmutableArray<Dot>.Empty, OverlayLayer.AboveText);
            return;
        }

        var lines = frame.FinalGeometry.Lines;
        var segBehind = ImmutableArray.CreateBuilder<Segment>(alive.Length * 2);
        var segAbove = ImmutableArray.CreateBuilder<Segment>(alive.Length * 2);
        var mistBehind = ImmutableArray.CreateBuilder<Dot>(alive.Length);
        var mistAbove = ImmutableArray.CreateBuilder<Dot>(alive.Length);

        double fallbackScale = Math.Clamp(frame.CanvasSize.Y / 390.0, 0.5, 4.0);
        double dirX = Math.Sin(d.SlantRad);
        double dirY = Math.Cos(d.SlantRad);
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
            double uX = frame.Random.GetUnitDouble("rx", seed);
            double uPhase = frame.Random.GetUnitDouble("rp", seed);
            double uSpeed = frame.Random.GetUnitDouble("rs", seed);
            double uLen = frame.Random.GetUnitDouble("rl", seed);
            double uLayer = frame.Random.GetUnitDouble("rlr", seed);

            bool drawAbove = d.LayerMode == LayerAbove || (d.LayerMode == LayerMixed && uLayer >= 0.62);
            double depth = drawAbove ? (1.05 + 0.35 * uLen) : (0.62 + 0.36 * uLen);

            double ageSec = ageUs / 1_000_000.0;
            double speed = d.FallSpeedPx * (0.78 + 0.42 * uSpeed) * depth * sizeScale;
            double travelSpan = worldBoxH * 3.1;
            double cycle = ((ageSec * speed / travelSpan) + uPhase) % 1.0;

            double passFade = Math.Clamp(cycle / 0.14, 0.0, 1.0) * Math.Clamp((1.0 - cycle) / 0.18, 0.0, 1.0);
            double fadeIn = Curves.EaseOut(Math.Clamp(age01 / 0.08, 0.0, 1.0));
            double fadeOut = age01 <= 0.72 ? 1.0 : 1.0 - Ease.InQuad(Math.Clamp((age01 - 0.72) / 0.28, 0.0, 1.0));

            double layerAlphaScale = drawAbove ? 0.56 : 0.86;
            double alpha = Math.Clamp(d.RainColor.Alpha * layerAlphaScale * passFade * fadeIn * fadeOut * lineExitFade, 0.0, 1.0);
            if (alpha <= 0.015)
                continue;

            double originLocalX = isEnter
                ? (uX - 0.5) * (worldBoxW + 220.0 * sizeScale)
                : (uX - 0.5) * 110.0 * sizeScale;

            double dist = (cycle - 0.5) * travelSpan;
            double headDx = originLocalX + dirX * dist;
            double headDy = dirY * dist;

            double len = d.ThreadLengthPx * depth * (0.74 + 0.52 * uLen) * sizeScale;
            double midDx = headDx - dirX * (len * 0.45);
            double midDy = headDy - dirY * (len * 0.45);
            double tailDx = headDx - dirX * len;
            double tailDy = headDy - dirY * len;

            Point2 pHead = new(
                particle.Birth.BirthPosition.X + axX * headDx + ayX * headDy,
                particle.Birth.BirthPosition.Y + axY * headDx + ayY * headDy);
            Point2 pMid = new(
                particle.Birth.BirthPosition.X + axX * midDx + ayX * midDy,
                particle.Birth.BirthPosition.Y + axY * midDx + ayY * midDy);
            Point2 pTail = new(
                particle.Birth.BirthPosition.X + axX * tailDx + ayX * tailDy,
                particle.Birth.BirthPosition.Y + axY * tailDx + ayY * tailDy);

            double width = (drawAbove ? 1.55 : 1.10) * sizeScale * (0.85 + 0.30 * uLen);
            ColorRgba headCol = ColorRgba.Lerp(d.RainColor, ColorRgba.White, 0.35).WithAlpha(alpha);
            ColorRgba tailCol = d.RainColor.WithAlpha(Math.Clamp(alpha * 0.42, 0.0, 1.0));

            Segment s0 = new(pTail, pMid, Math.Max(0.7, width * 0.68), tailCol);
            Segment s1 = new(pMid, pHead, Math.Max(0.9, width), headCol);
            if (drawAbove)
            {
                segAbove.Add(s0);
                segAbove.Add(s1);
            }
            else
            {
                segBehind.Add(s0);
                segBehind.Add(s1);
            }

            // Subtle drifting rain mist speck detached from thread tip
            if ((seed & 3UL) == 0UL && cycle > 0.50)
            {
                double mistAlpha = Math.Clamp(alpha * 0.18, 0.0, 1.0);
                double mistRadius = (2.2 + 2.2 * uLen) * sizeScale;
                Point2 mistPos = new(
                    pHead.X + (uLen - 0.5) * 42.0 * sizeScale,
                    pHead.Y + (uSpeed - 0.5) * 26.0 * sizeScale);
                Dot m = new(mistPos, mistRadius, d.RainColor.WithAlpha(mistAlpha));
                if (drawAbove)
                    mistAbove.Add(m);
                else
                    mistBehind.Add(m);
            }
        }

        output.DrawSegments(ThreadsBehindId, segBehind.Count == 0 ? ImmutableArray<Segment>.Empty : segBehind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawSegments(ThreadsAboveId, segAbove.Count == 0 ? ImmutableArray<Segment>.Empty : segAbove.ToImmutable(), OverlayLayer.AboveText);
        output.DrawDots(MistBehindId, mistBehind.Count == 0 ? ImmutableArray<Dot>.Empty : mistBehind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawDots(MistAboveId, mistAbove.Count == 0 ? ImmutableArray<Dot>.Empty : mistAbove.ToImmutable(), OverlayLayer.AboveText);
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
