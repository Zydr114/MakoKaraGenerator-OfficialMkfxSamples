using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record RisingEmberAshData(
    double RiseSpeedPx,
    double AshRatio,
    double TurbulencePx,
    ColorRgba EmberColor,
    ColorRgba AshColor,
    int LayerMode,
    Mesh2D AshFlakeMesh) : PreparedEffect;

public sealed class RisingEmberAsh : IPureKaraokeEffect<RisingEmberAshData>, IPureVisualEffect<RisingEmberAshData>
{
    private const int LayerAbove = 0;
    private const int LayerBehind = 1;
    private const int LayerMixed = 2;
    private const int MaxBatchVertices = 8192;
    private const double RefBoxHeightPx = 56.0;

    private static readonly EmitterId LineEmberId = new("line-embers");
    private static readonly EmitterId TokenEmberId = new("token-embers");

    private static readonly OutputId DotsBehindId = new("embers-behind");
    private static readonly OutputId DotsAboveId = new("embers-above");
    private static readonly OutputId AshBehindId = new("ash-behind");
    private static readonly OutputId AshAboveId = new("ash-above");

    public RisingEmberAshData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        long endUs = ResolveEndUs(source);

        int burstCount = Math.Clamp((int)p.GetInteger("burstCount"), 6, 48);
        double riseSpeedPx = Math.Clamp(p.GetNumber("riseSpeedPx"), 20.0, 180.0);
        double ashRatio = Math.Clamp(p.GetNumber("ashRatio"), 0.0, 0.85);
        double turbulencePx = Math.Clamp(p.GetNumber("turbulencePx"), 4.0, 72.0);
        ColorRgba emberColor = p.GetColor("emberColor");
        ColorRgba ashColor = p.GetColor("ashColor");

        string layerEnum = p.GetEnum("layer");
        int layerMode = string.Equals(layerEnum, "behind", StringComparison.Ordinal)
            ? LayerBehind
            : string.Equals(layerEnum, "above", StringComparison.Ordinal)
                ? LayerAbove
                : LayerMixed;

        var lineSpec = new ParticleSpec
        {
            LifetimeUs = 4_800_000L,
            SizePx = 6.0,
            Color = emberColor,
            SpreadPx = 0.0,
            TrailDurationUs = 0,
            Velocity = Vector2.Zero,
            Rendering = ParticleRenderMode.Custom,
            Layer = layerMode == LayerBehind ? OverlayLayer.BehindText : OverlayLayer.AboveText,
            SeedStreamKey = "rising-ember-line",
            Motion = ParticleMotion.ConstantVelocity,
        };

        var tokenSpec = lineSpec with
        {
            LifetimeUs = 2_600_000L,
            SeedStreamKey = "rising-ember-token",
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
                    burstCount,
                    new BurstAnchor.SourceLine(ev.Binding.LineId),
                    lineSpec));
            }
        }
        var linePlan = new EventBurstPlan(LineEmberId, enterSel, enterRows.ToImmutable());

        var loadRange = new TimeRange(0, endUs + 2_000_000L);
        var loads = source.Indexes.Presentations.GetRange(loadRange, new SourceFilter.Project());
        var tokenSel = new TimelineSelector(TimelineEventKind.TokenStarted, new TimelineScope.Project());
        var tokenRows = ImmutableArray.CreateBuilder<BurstEventRow>();
        int tokenBurst = Math.Clamp((int)Math.Ceiling(burstCount / 4.0), 2, 10);
        int tokenCount = source.Timeline.Count(tokenSel);
        for (int i = 0; i < tokenCount; i++)
        {
            if (source.Timeline.Nth(tokenSel, i) is TokenStarted ev &&
                HasActivePresentationLoad(loads, ev.LineId, ev.TimeUs))
            {
                tokenRows.Add(new BurstEventRow(
                    ev.EventId,
                    tokenBurst,
                    new BurstAnchor.SourceToken(ev.TokenId),
                    tokenSpec));
            }
        }
        var tokenPlan = new EventBurstPlan(TokenEmberId, tokenSel, tokenRows.ToImmutable());

        return new RisingEmberAshData(
            riseSpeedPx,
            ashRatio,
            turbulencePx,
            emberColor,
            ashColor,
            layerMode,
            BuildAshFlakeMesh(ashColor))
        {
            Particles = new ParticleSchedule([], [linePlan, tokenPlan]),
            VisualOutputs =
            [
                new VisualOutputDeclaration(DotsBehindId, VisualPrimitiveKind.Dots, OverlayLayer.BehindText),
                new VisualOutputDeclaration(DotsAboveId, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
                new VisualOutputDeclaration(AshBehindId, VisualPrimitiveKind.Instances, VisualLayer.BehindText, MaxBatchVertices),
                new VisualOutputDeclaration(AshAboveId, VisualPrimitiveKind.Instances, VisualLayer.AboveText, MaxBatchVertices),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, RisingEmberAshData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, RisingEmberAshData d, VisualOutput output)
    {
        var alive = frame.Particles.Alive;
        var lines = frame.FinalGeometry.Lines;
        if (alive.Length == 0 || lines.Length == 0)
        {
            EmitEmpty(output, d);
            return;
        }

        var dotsBehind = ImmutableArray.CreateBuilder<Dot>(d.LayerMode == LayerAbove ? 0 : alive.Length * 2);
        var dotsAbove = ImmutableArray.CreateBuilder<Dot>(d.LayerMode == LayerBehind ? 0 : alive.Length * 2);
        var ashBehind = ImmutableArray.CreateBuilder<Affine2>(d.LayerMode == LayerAbove ? 0 : alive.Length);
        var ashAbove = ImmutableArray.CreateBuilder<Affine2>(d.LayerMode == LayerBehind ? 0 : alive.Length);

        long now = frame.TimeUs;
        ColorRgba hotCore = new(1.0, 0.94, 0.72, 1.0);
        ColorRgba coolChar = ColorRgba.Lerp(d.AshColor, new ColorRgba(0.18, 0.14, 0.12, d.AshColor.Alpha), 0.45);

        for (int i = 0; i < alive.Length; i++)
        {
            var particle = alive[i];
            bool isLineBurst = particle.Id.EmitterId == LineEmberId;
            if (!isLineBurst && particle.Id.EmitterId != TokenEmberId)
                continue;

            LineGeometrySample? lineGeom = FindLineGeometry(lines, particle.Source.BindingId);
            if (lineGeom is null)
                continue;

            long rawAgeUs = now - particle.BirthUs;
            if (rawAgeUs < 0L)
                continue;

            ulong seed = ComputeParticleSeed(particle);
            double rStagger = frame.Random.GetUnitDouble("stagger", seed);
            long staggerUs = isLineBurst ? (long)(rStagger * 950_000.0) : (long)(rStagger * 160_000.0);
            long ageUs = rawAgeUs - staggerUs;
            if (ageUs < 0L)
                continue;

            long totalLife = Math.Max(1L, particle.DeathUs - particle.BirthUs - staggerUs);
            double age01 = Math.Clamp(ageUs / (double)totalLife, 0.0, 1.0);
            if (age01 <= 0.001 || age01 >= 0.995)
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

            Rect2 box = lineGeom.BaseGeometry.InkBounds is { Width: > 1.0, Height: > 1.0 } ink
                ? ink
                : lineGeom.BaseGeometry.AdvanceBounds;
            Vector2 downVec = lineGeom.BaseGeometry.MapVectorAt(box.Center, new Vector2(0.0, Math.Max(8.0, box.Height)));
            double worldBoxH = Math.Max(8.0, Math.Sqrt(downVec.X * downVec.X + downVec.Y * downVec.Y));
            double scale = Math.Clamp(worldBoxH / RefBoxHeightPx, 0.45, 5.0);

            double rKind = frame.Random.GetUnitDouble("kind", seed);
            double rX = frame.Random.GetUnitDouble("rx", seed);
            double rY = frame.Random.GetUnitDouble("ry", seed);
            double rSpeed = frame.Random.GetUnitDouble("spd", seed);
            double rSize = frame.Random.GetUnitDouble("sz", seed);
            double rPhase = frame.Random.GetUnitDouble("ph", seed);
            double rLayer = frame.Random.GetUnitDouble("layer", seed);

            Point2 origin;
            if (isLineBurst)
            {
                double localX = box.Left - 24.0 + (box.Width + 48.0) * rX;
                double localY = box.Bottom + 6.0 + (rY - 0.35) * box.Height * 0.65;
                origin = lineGeom.BaseGeometry.MapPoint(new Point2(localX, localY));
            }
            else
            {
                origin = new Point2(
                    particle.Birth.BirthPosition.X + (rX - 0.5) * 44.0 * scale,
                    particle.Birth.BirthPosition.Y + (0.28 + 0.32 * rY) * worldBoxH);
            }

            double ageSec = ageUs / 1_000_000.0;
            bool isAsh = rKind < d.AshRatio;
            double riseRate = d.RiseSpeedPx * scale * (isAsh ? (0.58 + 0.45 * rSpeed) : (0.82 + 0.56 * rSpeed));

            Point2 swirl = Motion.CurlNoise(origin, d.TurbulencePx * scale, 1.35 + 0.65 * rPhase, ageUs, (uint)(seed & 0xFFFFFFFFUL));
            double spiralX = Math.Sin(ageSec * (2.6 + 1.4 * rSpeed) + rPhase * Math.PI * 2.0) * (10.0 + 12.0 * age01) * scale;
            double driftX = (rPhase - 0.5) * 26.0 * scale * ageSec;

            double px = swirl.X + spiralX + driftX;
            double py = swirl.Y - riseRate * ageSec;

            double fadeIn = Curves.EaseOut(Math.Clamp(age01 / 0.14, 0.0, 1.0));
            double fadeOut = age01 <= 0.45 ? 1.0 : 1.0 - Ease.InQuad(Math.Clamp((age01 - 0.45) / 0.55, 0.0, 1.0));
            double flicker = isAsh ? 1.0 : (0.68 + 0.32 * Math.Sin(ageSec * (9.0 + 8.0 * rSpeed) + rPhase * 6.28));
            double alpha = Math.Clamp(fadeIn * fadeOut * lineExitFade * flicker, 0.0, 1.0);
            if (alpha <= 0.015)
                continue;

            bool drawAbove = d.LayerMode == LayerAbove || (d.LayerMode == LayerMixed && rLayer >= 0.48);

            if (isAsh)
            {
                double flakeSize = (6.8 + 7.2 * rSize) * scale * (0.68 + 0.32 * fadeIn) * (1.0 - 0.32 * age01);
                if (flakeSize <= 1.0)
                    continue;
                double rx = ageSec * (2.2 + 1.5 * rSpeed) + rPhase * 5.0;
                double ry = ageSec * (2.8 + 1.6 * rSize) + rX * 4.0;
                double rz = ageSec * (1.6 + 1.2 * rY) + rPhase * 6.28;
                Affine2 mat = BuildSafe3DMatrix(px, py, flakeSize, rx, ry, rz);
                if (drawAbove) ashAbove.Add(mat);
                else ashBehind.Add(mat);

                if (age01 < 0.48)
                {
                    double coalAlpha = Math.Clamp(alpha * (1.0 - age01 / 0.48) * 0.55, 0.0, 1.0);
                    Dot coalGlow = new(new Point2(px, py), flakeSize * 0.42, d.EmberColor.WithAlpha(coalAlpha));
                    if (drawAbove) dotsAbove.Add(coalGlow);
                    else dotsBehind.Add(coalGlow);
                }
                continue;
            }

            // Cooling ember trajectory: white-gold core -> bright ember -> deep red/char
            double coolT = Math.Clamp(age01 * 1.15, 0.0, 1.0);
            ColorRgba emberTone = coolT < 0.35
                ? ColorRgba.Lerp(hotCore, d.EmberColor, coolT / 0.35)
                : ColorRgba.Lerp(d.EmberColor, coolChar, (coolT - 0.35) / 0.65);

            double radius = (1.6 + 2.4 * rSize) * scale * (0.55 + 0.45 * fadeIn) * (1.0 - 0.42 * age01);
            Dot halo = new(
                new Point2(px, py),
                Math.Max(1.1, radius * 2.2),
                d.EmberColor.WithAlpha(Math.Clamp(alpha * 0.28 * d.EmberColor.Alpha, 0.0, 1.0)));
            Dot core = new(
                new Point2(px, py),
                Math.Max(0.7, radius),
                emberTone.WithAlpha(Math.Clamp(alpha * 0.94 * d.EmberColor.Alpha, 0.0, 1.0)));

            if (drawAbove) { dotsAbove.Add(halo); dotsAbove.Add(core); }
            else { dotsBehind.Add(halo); dotsBehind.Add(core); }
        }

        output.DrawDots(DotsBehindId, dotsBehind.Count == 0 ? ImmutableArray<Dot>.Empty : dotsBehind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawDots(DotsAboveId, dotsAbove.Count == 0 ? ImmutableArray<Dot>.Empty : dotsAbove.ToImmutable(), OverlayLayer.AboveText);
        output.DrawInstances(AshBehindId, d.AshFlakeMesh, ashBehind.Count == 0 ? ImmutableArray<Affine2>.Empty : ashBehind.ToImmutable());
        output.DrawInstances(AshAboveId, d.AshFlakeMesh, ashAbove.Count == 0 ? ImmutableArray<Affine2>.Empty : ashAbove.ToImmutable());
    }

    private static void EmitEmpty(VisualOutput output, RisingEmberAshData d)
    {
        output.DrawDots(DotsBehindId, ImmutableArray<Dot>.Empty, OverlayLayer.BehindText);
        output.DrawDots(DotsAboveId, ImmutableArray<Dot>.Empty, OverlayLayer.AboveText);
        output.DrawInstances(AshBehindId, d.AshFlakeMesh, ImmutableArray<Affine2>.Empty);
        output.DrawInstances(AshAboveId, d.AshFlakeMesh, ImmutableArray<Affine2>.Empty);
    }

    private static Mesh2D BuildAshFlakeMesh(ColorRgba ashColor)
    {
        ColorRgba darkEdge = ColorRgba.Lerp(ashColor, new ColorRgba(0.08, 0.06, 0.06, ashColor.Alpha), 0.72);
        ColorRgba warmInner = ColorRgba.Lerp(ashColor, new ColorRgba(1.0, 0.52, 0.18, ashColor.Alpha), 0.45);

        var verts = ImmutableArray.Create(
            new Vertex2(new Vector2(0.0, 0.0), new Vector2(0.5, 0.5), warmInner),
            new Vertex2(new Vector2(-0.18, -0.78), new Vector2(0.4, 0.0), darkEdge),
            new Vertex2(new Vector2(0.52, -0.34), new Vector2(0.9, 0.3), darkEdge),
            new Vertex2(new Vector2(0.44, 0.48), new Vector2(0.8, 0.8), darkEdge),
            new Vertex2(new Vector2(-0.22, 0.72), new Vector2(0.3, 1.0), darkEdge),
            new Vertex2(new Vector2(-0.62, 0.06), new Vector2(0.0, 0.5), darkEdge));

        var indices = ImmutableArray.Create(
            0, 1, 2,
            0, 2, 3,
            0, 3, 4,
            0, 4, 5,
            0, 5, 1);

        return new Mesh2D(verts, indices);
    }

    private static Affine2 BuildSafe3DMatrix(double px, double py, double scale, double rx, double ry, double rz)
    {
        double rawCosX = Math.Cos(rx);
        double sinX = Math.Sin(rx);
        double rawCosY = Math.Cos(ry);
        double sinY = Math.Sin(ry);
        double cosZ = Math.Cos(rz);
        double sinZ = Math.Sin(rz);

        double cosX = (rawCosX >= 0.0 ? 1.0 : -1.0) * Math.Max(Math.Abs(rawCosX), 0.14);
        double cosY = (rawCosY >= 0.0 ? 1.0 : -1.0) * Math.Max(Math.Abs(rawCosY), 0.14);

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
