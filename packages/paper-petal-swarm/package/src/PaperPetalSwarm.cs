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
    Mesh2D HeroPetalMesh,
    ImmutableArray<GlowValue> GlowTable) : PreparedEffect;

public sealed class PaperPetalSwarm : IPureKaraokeEffect<PaperPetalSwarmData>, IPureVisualEffect<PaperPetalSwarmData>
{
    private const int GlowSteps = 32;
    private const long EnterDurationUs = 380_000L;
    private const double PetalLifeSec = 2.6;

    private static readonly OutputId PetalsDeepOutput = new("petalsDeep");
    private static readonly OutputId PetalsHeroOutput = new("petalsHero");
    private static readonly OutputId PollenOutput = new("pollen");

    public PaperPetalSwarmData Declare(DeclareContext source)
    {
        int petalsPerToken = (int)Math.Clamp(source.Parameters.GetInteger("petalsPerToken"), 1L, 12L);
        double petalSizePx = Math.Clamp(source.Parameters.GetNumber("petalSizePx"), 4.0, 36.0);
        double windSpeedPx = Math.Clamp(source.Parameters.GetNumber("windSpeedPx"), -220.0, 220.0);
        double fallSpeedPx = Math.Clamp(source.Parameters.GetNumber("fallSpeedPx"), -80.0, 180.0);
        ColorRgba petalColor = source.Parameters.GetColor("petalColor");
        double foregroundRatio = Math.Clamp(source.Parameters.GetNumber("foregroundRatio"), 0.0, 1.0);

        Path2 petalPath = BuildSakuraPetalPath();
        ColorRgba deepColor = petalColor.WithAlpha(Math.Clamp(petalColor.Alpha * 0.88, 0.0, 1.0));
        ColorRgba heroColor = ColorRgba.Lerp(petalColor, ColorRgba.White, 0.28)
            .WithAlpha(Math.Clamp(petalColor.Alpha * 0.78, 0.0, 1.0));

        Mesh2D deepPetalMesh = Mesh.FromPath(petalPath, deepColor);
        Mesh2D heroPetalMesh = Mesh.FromPath(petalPath, heroColor);

        var glowBuilder = ImmutableArray.CreateBuilder<GlowValue>(GlowSteps + 1);
        for (int i = 0; i <= GlowSteps; i++)
        {
            double t = i / (double)GlowSteps;
            glowBuilder.Add(new GlowValue(petalColor, Math.Clamp(0.65 * t, 0.0, 1.0), 11.0 * t + 2.0, spreadPx: 1.0 * t));
        }

        return new PaperPetalSwarmData(
            petalsPerToken,
            petalSizePx,
            windSpeedPx,
            fallSpeedPx,
            petalColor,
            foregroundRatio,
            deepPetalMesh,
            heroPetalMesh,
            glowBuilder.MoveToImmutable())
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(PetalsDeepOutput, VisualPrimitiveKind.Instances, VisualLayer.BehindText, 24576),
                new VisualOutputDeclaration(PetalsHeroOutput, VisualPrimitiveKind.Instances, VisualLayer.Foreground, 16384),
                new VisualOutputDeclaration(PollenOutput, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
            ],
        };
    }

    private static Path2 BuildSakuraPetalPath()
    {
        // Sculpted notched sakura-petal / origami-wing silhouette centered near (0, 0)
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

    public void Evaluate(in TextFrame frame, PaperPetalSwarmData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var loads = frame.LineLoads;
        var geometries = frame.Geometry;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            TextLineLoad? load = null;
            for (int l = 0; l < loads.Length; l++)
            {
                if (loads[l].Line.BindingId == token.BindingId)
                {
                    load = loads[l];
                    break;
                }
            }

            if (load is { Phase: TextLinePhase.ExitReplica })
            {
                double u = Math.Clamp(load.ExitProgress, 0.0, 1.0);
                double alpha = Math.Clamp(1.0 - u * u, 0.0, 1.0);
                output.MultiplyOpacity(token.WithRuby, alpha);
                if (alpha > 0.001)
                {
                    double driftX = (data.WindSpeedPx * 0.24) * u;
                    double driftY = (data.FallSpeedPx * 0.20) * u;
                    output.AppendTransform(token.WithRuby, Affine2.Translation(driftX, driftY));
                }
                continue;
            }

            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);
            long revealUs = pres?.RevealTimeUs ?? 0L;
            long enterElapsed = frame.TimeUs - revealUs;
            if (enterElapsed < EnterDurationUs)
            {
                double u = Math.Clamp(enterElapsed / (double)EnterDurationUs, 0.0, 1.0);
                double ease = Ease.OutCubic(u);
                output.MultiplyOpacity(token.WithRuby, ease);
                output.AppendTransform(token.WithRuby, Affine2.Translation(0.0, 12.0 * (1.0 - ease)));
            }

            if (!token.Performance.IsCurrent || token.Performance.Progress is not { } progress)
                continue;

            double envelope = Math.Sin(Math.Clamp(progress, 0.0, 1.0) * Math.PI);
            if (envelope <= 1e-4)
                continue;

            for (int g = 0; g < geometries.Length; g++)
            {
                var geometry = geometries[g];
                if (geometry.WithRuby != token.WithRuby || !geometry.BaseGeometry.CanTransformIndependently)
                    continue;

                double scale = Math.Max(0.05, 1.0 + 0.09 * envelope);
                Point2 pivot = geometry.BaseGeometry.AdvanceBounds.Center;
                output.AppendTransform(token.WithRuby,
                    Affine2.Translation(0.0, -5.0 * envelope).Compose(Affine2.ScaleAt(scale, pivot)));

                int bucket = Math.Clamp((int)Math.Round(envelope * GlowSteps), 1, GlowSteps);
                output.SetGlow(token.WithRuby, TextState.Sung, data.GlowTable[bucket]);
                break;
            }
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, PaperPetalSwarmData data, VisualOutput output)
    {
        var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
        var geoms = frame.FinalGeometry.Tokens;

        var deepTransforms = ImmutableArray.CreateBuilder<Affine2>();
        var heroTransforms = ImmutableArray.CreateBuilder<Affine2>();
        var pollenDots = ImmutableArray.CreateBuilder<Dot>();

        ColorRgba pollenTint = ColorRgba.Lerp(data.PetalColor, new ColorRgba(1.0, 0.94, 0.72, 1.0), 0.55);

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (token.Performance.TimeRange is not { } timeRange)
                continue;

            long tokenSpanUs = Math.Max(120_000L, timeRange.DurationUs);

            // Locate mapped geometry for this token
            int geomIdx = -1;
            for (int g = 0; g < geoms.Length; g++)
            {
                if (geoms[g].WithRuby == token.WithRuby)
                {
                    geomIdx = g;
                    break;
                }
            }
            if (geomIdx < 0)
                continue;

            var baseGeom = geoms[geomIdx].BaseGeometry;
            Rect2 adv = baseGeom.AdvanceBounds;
            if (adv.Width < 1.0 || adv.Height < 1.0)
                continue;

            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);
            double lineExitFade = 1.0;
            if (pres?.HideTimeUs is { } hideUs && frame.TimeUs >= hideUs)
            {
                double exitU = Math.Clamp((frame.TimeUs - hideUs) / 1_150_000.0, 0.0, 1.0);
                lineExitFade = Math.Clamp(1.0 - exitU, 0.0, 1.0);
            }
            if (lineExitFade <= 0.03)
                continue;

            for (int k = 0; k < data.PetalsPerToken; k++)
            {
                ulong seed = (ulong)(i * 31 + k * 7 + 13);
                double rSpawn = frame.Random.GetUnitDouble("petal_spawn", seed);
                double rSize = frame.Random.GetUnitDouble("petal_size", seed);
                double rLayer = frame.Random.GetUnitDouble("petal_layer", seed);
                double rPhase = frame.Random.GetUnitDouble("petal_phase", seed);
                double rSpeed = frame.Random.GetUnitDouble("petal_speed", seed);
                double rOffsetX = frame.Random.GetUnitDouble("petal_ox", seed);
                double rOffsetY = frame.Random.GetUnitDouble("petal_oy", seed);

                long spawnUs = timeRange.StartUs + (long)(rSpawn * tokenSpanUs * 0.65);
                if (frame.TimeUs < spawnUs)
                    continue;

                double ageSec = (frame.TimeUs - spawnUs) / 1_000_000.0;
                if (ageSec < 0.0 || ageSec > PetalLifeSec)
                    continue;

                double lifeU = ageSec / PetalLifeSec;
                // Smooth bloom-in and shrink-out envelope (keeping scale floor >= 0.08 * baseSize)
                double bloomIn = Ease.OutCubic(Math.Clamp(ageSec / 0.14, 0.0, 1.0));
                double fadeOut = Math.Clamp((1.0 - lifeU) / 0.35, 0.0, 1.0);
                double envelope = bloomIn * fadeOut * lineExitFade;
                if (envelope <= 0.08)
                    continue;

                Point2 localOrigin = new(
                    adv.Left + adv.Width * (0.20 + 0.60 * rOffsetX),
                    adv.Top + adv.Height * (0.22 + 0.56 * rOffsetY));
                Point2 canvasOrigin = baseGeom.MapPoint(localOrigin);

                bool isHero = rLayer < data.ForegroundRatio;
                double parallax = isHero ? 1.48 : 0.92;

                double gustX = Math.Sin(ageSec * 2.6 + rPhase * Math.PI * 2.0) * 18.0 * parallax;
                double flutterY = Math.Cos(ageSec * 3.4 + rPhase * 4.7) * 10.0 * parallax;

                double vx = data.WindSpeedPx * (0.72 + 0.56 * rSpeed) * parallax;
                double vy = data.FallSpeedPx * (0.75 + 0.50 * rSize) * parallax;

                double px = canvasOrigin.X + vx * ageSec + gustX;
                double py = canvasOrigin.Y + vy * ageSec + flutterY;

                double baseScale = data.PetalSizePx * (0.68 + 0.55 * rSize) * (isHero ? 1.38 : 0.94);
                double scale = Math.Max(data.PetalSizePx * 0.08, baseScale * Math.Max(0.08, envelope));

                // 3D tumbling orientation with guaranteed invertible cosine floor (>= 0.12)
                double rx = ageSec * (2.1 + 1.4 * rSpeed) + rPhase * 5.0;
                double ry = ageSec * (2.7 + 1.6 * rSize) + rPhase * 3.1;
                double rz = ageSec * (1.5 + 1.2 * rSpawn) + rPhase * 6.28;

                Affine2 xf = BuildSafe3DPetalMatrix(px, py, scale, rx, ry, rz);
                if (isHero)
                {
                    heroTransforms.Add(xf);
                }
                else
                {
                    deepTransforms.Add(xf);
                }

                // Delicate blossom pollen dot paired with selected petals
                if ((k & 1) == 0 && lifeU < 0.85)
                {
                    double dotAlpha = Math.Clamp(0.75 * envelope * (1.0 - lifeU), 0.0, 1.0);
                    double dotRadius = 1.6 + 1.4 * rSize;
                    pollenDots.Add(new Dot(
                        new Point2(px - gustX * 0.35 + 6.0, py - flutterY * 0.35 - 5.0),
                        dotRadius,
                        pollenTint.WithAlpha(dotAlpha)));
                }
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

    private static Affine2 BuildSafe3DPetalMatrix(double px, double py, double scale, double rx, double ry, double rz)
    {
        double rawCosX = Math.Cos(rx);
        double sinX = Math.Sin(rx);
        double rawCosY = Math.Cos(ry);
        double sinY = Math.Sin(ry);
        double cosZ = Math.Cos(rz);
        double sinZ = Math.Sin(rz);

        // Preserve sign and enforce >= 0.12 floor so determinant = scale^2 * cosX * cosY is never singular
        double cosX = (rawCosX >= 0.0 ? 1.0 : -1.0) * Math.Max(Math.Abs(rawCosX), 0.12);
        double cosY = (rawCosY >= 0.0 ? 1.0 : -1.0) * Math.Max(Math.Abs(rawCosY), 0.12);

        double a = scale * (cosY * cosZ);
        double c = scale * (-cosY * sinZ);
        double b = scale * (sinZ * cosX + cosZ * sinY * sinX);
        double d = scale * (cosZ * cosX - sinZ * sinY * sinX);

        return new Affine2(a, b, c, d, px, py);
    }
}
