using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record PaperPetalSwarmData(
    int PetalsPerToken,
    double PetalSizePx,
    double WindSpeedPx,
    double FallSpeedPx,
    ColorRgba PetalColor,
    double ForegroundRatio,
    Mesh2D DeepPetalMesh,
    Mesh2D HeroPetalMesh) : PreparedEffect;

public sealed class PaperPetalSwarm : IPureKaraokeEffect<PaperPetalSwarmData>, IPureVisualEffect<PaperPetalSwarmData>
{
    private const double RefBoxHeightPx = 56.0;
    private const long EnterLifeUs = 4_800_000L;
    private const long TokenLifeUs = 3_000_000L;
    private const long ExitFadeUs = 900_000L;

    private static readonly EmitterId EnterEmitter = new("enter-petals");
    private static readonly EmitterId TokenEmitter = new("token-petals");
    private static readonly OutputId PetalsDeepOutput = new("petalsDeep");
    private static readonly OutputId PetalsHeroOutput = new("petalsHero");
    private static readonly OutputId PollenOutput = new("pollen");

    public PaperPetalSwarmData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        int petalsPerToken = (int)Math.Clamp(p.GetInteger("petalsPerToken"), 1L, 12L);
        double petalSizePx = Math.Clamp(p.GetNumber("petalSizePx"), 4.0, 36.0);
        double windSpeedPx = Math.Clamp(p.GetNumber("windSpeedPx"), -220.0, 220.0);
        double fallSpeedPx = Math.Clamp(p.GetNumber("fallSpeedPx"), -80.0, 180.0);
        ColorRgba petalColor = p.GetColor("petalColor");
        double foregroundRatio = Math.Clamp(p.GetNumber("foregroundRatio"), 0.0, 1.0);

        Path2 petalPath = BuildSakuraPetalPath();
        ColorRgba deepColor = petalColor.WithAlpha(Math.Clamp(petalColor.Alpha * 0.88, 0.0, 1.0));
        ColorRgba heroColor = ColorRgba.Lerp(petalColor, ColorRgba.White, 0.28)
            .WithAlpha(Math.Clamp(petalColor.Alpha * 0.78, 0.0, 1.0));

        Mesh2D deepPetalMesh = Mesh.FromPath(petalPath, deepColor);
        Mesh2D heroPetalMesh = Mesh.FromPath(petalPath, heroColor);

        long endUs = ResolveEndUs(source);
        var loadRange = new TimeRange(0L, endUs + 1_500_000L);
        var loads = source.Indexes.Presentations.GetRange(loadRange, new SourceFilter.Project());

        var enterSpec = new ParticleSpec
        {
            LifetimeUs = EnterLifeUs,
            SizePx = petalSizePx,
            Color = petalColor,
            SpreadPx = 0.0,
            TrailDurationUs = 0L,
            Velocity = Vector2.Zero,
            Rendering = ParticleRenderMode.Custom,
            Layer = OverlayLayer.BehindText,
            SeedStreamKey = "paper-petal-enter",
            Motion = ParticleMotion.ConstantVelocity,
        };

        var tokenSpec = enterSpec with
        {
            LifetimeUs = TokenLifeUs,
            SeedStreamKey = "paper-petal-token",
        };

        var enterSelector = new TimelineSelector(TimelineEventKind.BindingEntered, new TimelineScope.Project());
        var enterRows = ImmutableArray.CreateBuilder<BurstEventRow>();
        int enterCount = source.Timeline.Count(enterSelector);
        int enterBurst = Math.Clamp(petalsPerToken * 3, 6, 32);
        for (int i = 0; i < enterCount; i++)
        {
            if (source.Timeline.Nth(enterSelector, i) is BindingEntered ev)
            {
                enterRows.Add(new BurstEventRow(ev.EventId, enterBurst, new BurstAnchor.SourceLine(ev.Binding.LineId), enterSpec));
            }
        }

        var tokenSelector = new TimelineSelector(TimelineEventKind.TokenStarted, new TimelineScope.Project());
        var tokenRows = ImmutableArray.CreateBuilder<BurstEventRow>();
        int tokenCount = source.Timeline.Count(tokenSelector);
        for (int i = 0; i < tokenCount; i++)
        {
            if (source.Timeline.Nth(tokenSelector, i) is TokenStarted ev && HasActivePresentationLoad(loads, ev.LineId, ev.TimeUs))
            {
                tokenRows.Add(new BurstEventRow(ev.EventId, petalsPerToken, new BurstAnchor.SourceToken(ev.TokenId), tokenSpec));
            }
        }

        return new PaperPetalSwarmData(
            petalsPerToken,
            petalSizePx,
            windSpeedPx,
            fallSpeedPx,
            petalColor,
            foregroundRatio,
            deepPetalMesh,
            heroPetalMesh)
        {
            Particles = new ParticleSchedule(
                [],
                [
                    new EventBurstPlan(EnterEmitter, enterSelector, enterRows.ToImmutable()),
                    new EventBurstPlan(TokenEmitter, tokenSelector, tokenRows.ToImmutable()),
                ]),
            VisualOutputs =
            [
                new VisualOutputDeclaration(PetalsDeepOutput, VisualPrimitiveKind.Instances, VisualLayer.BehindText, 24576),
                new VisualOutputDeclaration(PetalsHeroOutput, VisualPrimitiveKind.Instances, VisualLayer.Foreground, 16384),
                new VisualOutputDeclaration(PollenOutput, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, PaperPetalSwarmData data, TextOutput output)
    {
        // Pure particle package: zero intrusion into text transforms, opacity, or style.
    }

    public void EvaluateVisuals(in VisualFrame frame, PaperPetalSwarmData data, VisualOutput output)
    {
        var alive = frame.Particles.Alive;
        if (alive.Length == 0)
        {
            output.DrawInstances(PetalsDeepOutput, data.DeepPetalMesh, ImmutableArray<Affine2>.Empty);
            output.DrawInstances(PetalsHeroOutput, data.HeroPetalMesh, ImmutableArray<Affine2>.Empty);
            output.DrawDots(PollenOutput, ImmutableArray<Dot>.Empty, OverlayLayer.AboveText);
            return;
        }

        var lines = frame.FinalGeometry.Lines;
        var deepTransforms = ImmutableArray.CreateBuilder<Affine2>();
        var heroTransforms = ImmutableArray.CreateBuilder<Affine2>();
        var pollenDots = ImmutableArray.CreateBuilder<Dot>();

        ColorRgba pollenTint = ColorRgba.Lerp(data.PetalColor, new ColorRgba(1.0, 0.94, 0.72, 1.0), 0.55);
        double fallbackScale = Math.Clamp(frame.CanvasSize.Y / 390.0, 0.5, 4.0);
        long now = frame.TimeUs;

        for (int i = 0; i < alive.Length; i++)
        {
            ParticleView particle = alive[i];
            bool isEnter = particle.Id.EmitterId == EnterEmitter;
            if (!isEnter && particle.Id.EmitterId != TokenEmitter)
                continue;

            long ageUs = now - particle.BirthUs;
            if (ageUs < 0L)
                continue;

            long lifeUs = Math.Max(1L, particle.DeathUs - particle.BirthUs);
            double lifeU = Math.Clamp(ageUs / (double)lifeUs, 0.0, 1.0);
            if (lifeU >= 0.99)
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
            double rSize = frame.Random.GetUnitDouble("petal_size", seed);
            double rLayer = frame.Random.GetUnitDouble("petal_layer", seed);
            double rPhase = frame.Random.GetUnitDouble("petal_phase", seed);
            double rSpeed = frame.Random.GetUnitDouble("petal_speed", seed);
            double rOx = frame.Random.GetUnitDouble("petal_ox", seed);
            double rOy = frame.Random.GetUnitDouble("petal_oy", seed);

            double ageSec = ageUs / 1_000_000.0;
            double bloomIn = Ease.OutCubic(Math.Clamp(ageSec / 0.16, 0.0, 1.0));
            double fadeOut = Math.Clamp((1.0 - lifeU) / 0.30, 0.0, 1.0);
            double envelope = bloomIn * fadeOut * lineExitFade;
            if (envelope <= 0.06)
                continue;

            bool isHero = rLayer < data.ForegroundRatio;
            double parallax = isHero ? 1.38 : 0.88;

            double localOriginX = isEnter
                ? (rOx - 0.5) * (worldBoxW + 120.0 * sizeScale)
                : (rOx - 0.5) * 42.0 * sizeScale;
            double localOriginY = isEnter
                ? (rOy - 0.65) * worldBoxH * 1.4
                : (rOy - 0.5) * worldBoxH * 0.72;

            double gustX = Math.Sin(ageSec * 2.4 + rPhase * Math.PI * 2.0) * 16.0 * parallax * sizeScale;
            double flutterY = Math.Cos(ageSec * 3.1 + rPhase * 4.7) * 9.0 * parallax * sizeScale;
            double vx = data.WindSpeedPx * (0.72 + 0.56 * rSpeed) * parallax * sizeScale;
            double vy = data.FallSpeedPx * (0.75 + 0.50 * rSize) * parallax * sizeScale;

            double dx = localOriginX + vx * ageSec + gustX;
            double dy = localOriginY + vy * ageSec + flutterY;

            double px = particle.Birth.BirthPosition.X + axX * dx + ayX * dy;
            double py = particle.Birth.BirthPosition.Y + axY * dx + ayY * dy;

            double baseScale = data.PetalSizePx * 0.58 * sizeScale * (0.68 + 0.55 * rSize) * (isHero ? 1.32 : 0.92);
            double scale = Math.Max(data.PetalSizePx * 0.08 * sizeScale, baseScale * Math.Max(0.08, envelope));

            double rx = ageSec * (2.0 + 1.4 * rSpeed) + rPhase * 5.0;
            double ry = ageSec * (2.6 + 1.6 * rSize) + rPhase * 3.1;
            double rz = ageSec * (1.4 + 1.2 * rOx) + rPhase * 6.28;

            Affine2 xf = BuildSafe3DPetalMatrix(px, py, scale, rx, ry, rz);
            if (isHero)
                heroTransforms.Add(xf);
            else
                deepTransforms.Add(xf);

            if ((seed & 1UL) == 0UL && lifeU < 0.85)
            {
                double dotAlpha = Math.Clamp(0.68 * envelope * (1.0 - lifeU), 0.0, 1.0);
                double dotRadius = (1.3 + 1.1 * rSize) * sizeScale;
                pollenDots.Add(new Dot(
                    new Point2(px - gustX * 0.35 + 5.0 * sizeScale, py - flutterY * 0.35 - 4.0 * sizeScale),
                    dotRadius,
                    pollenTint.WithAlpha(dotAlpha)));
            }
        }

        output.DrawInstances(
            PetalsDeepOutput,
            data.DeepPetalMesh,
            deepTransforms.Count == 0 ? ImmutableArray<Affine2>.Empty : deepTransforms.ToImmutable());

        output.DrawInstances(
            PetalsHeroOutput,
            data.HeroPetalMesh,
            heroTransforms.Count == 0 ? ImmutableArray<Affine2>.Empty : heroTransforms.ToImmutable());

        output.DrawDots(
            PollenOutput,
            pollenDots.Count == 0 ? ImmutableArray<Dot>.Empty : pollenDots.ToImmutable(),
            OverlayLayer.AboveText);
    }

    private static Path2 BuildSakuraPetalPath()
    {
        return new Path2Builder()
            .MoveTo(new Point2(0.0, -0.74))
            .QuadTo(new Point2(0.32, -1.04), new Point2(0.64, -0.70))
            .QuadTo(new Point2(0.82, -0.18), new Point2(0.46, 0.44))
            .LineTo(new Point2(0.0, 1.02))
            .LineTo(new Point2(-0.46, 0.44))
            .QuadTo(new Point2(-0.82, -0.18), new Point2(-0.64, -0.70))
            .QuadTo(new Point2(-0.32, -1.04), new Point2(0.0, -0.74))
            .Close()
            .Build(0.10);
    }

    private static Affine2 BuildSafe3DPetalMatrix(double px, double py, double scale, double rx, double ry, double rz)
    {
        double rawCosX = Math.Cos(rx);
        double sinX = Math.Sin(rx);
        double rawCosY = Math.Cos(ry);
        double sinY = Math.Sin(ry);
        double cosZ = Math.Cos(rz);
        double sinZ = Math.Sin(rz);

        double cosX = (rawCosX >= 0.0 ? 1.0 : -1.0) * Math.Max(Math.Abs(rawCosX), 0.12);
        double cosY = (rawCosY >= 0.0 ? 1.0 : -1.0) * Math.Max(Math.Abs(rawCosY), 0.12);

        double a = scale * (cosY * cosZ);
        double c = scale * (-cosY * sinZ);
        double b = scale * (sinZ * cosX + cosZ * sinY * sinX);
        double d = scale * (cosZ * cosX - sinZ * sinY * sinX);

        return new Affine2(a, b, c, d, px, py);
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
