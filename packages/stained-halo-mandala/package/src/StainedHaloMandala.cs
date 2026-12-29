using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record StainedHaloMandalaData(
    double HaloRadiusPx,
    double RingThicknessPx,
    double SealLineWidthPx,
    double RotationSpeed,
    int RuneCount,
    double PeakScale,
    ColorRgba PrimaryColor,
    ColorRgba SecondaryColor,
    Mesh2D UnitOuterRing,
    Mesh2D UnitInnerRing,
    Mesh2D RuneShardMesh,
    ImmutableArray<GlowValue> GlowTable) : PreparedEffect;

public sealed class StainedHaloMandala : IPureKaraokeEffect<StainedHaloMandalaData>, IPureVisualEffect<StainedHaloMandalaData>
{
    private const int GlowSteps = 32;
    private const long EnterDurationUs = 360_000L;
    private const long VisualExitFadeUs = 750_000L;

    private static readonly OutputId HaloRingsOutput = new("haloRings");
    private static readonly OutputId OuterStarOutput = new("outerStar");
    private static readonly OutputId InnerSealOutput = new("innerSeal");
    private static readonly OutputId RuneShardsOutput = new("runeShards");

    public StainedHaloMandalaData Declare(DeclareContext source)
    {
        double haloRadiusPx = source.Parameters.GetNumber("haloRadiusPx");
        double ringThicknessPx = source.Parameters.GetNumber("ringThicknessPx");
        double sealLineWidthPx = source.Parameters.GetNumber("sealLineWidthPx");
        double rotationSpeed = source.Parameters.GetNumber("rotationSpeed");
        int runeCount = Math.Clamp((int)Math.Round(source.Parameters.GetNumber("runeCount")), 4, 12);
        double peakScale = source.Parameters.GetNumber("peakScale");
        double glowBlurPx = source.Parameters.GetNumber("glowBlurPx");
        ColorRgba primaryColor = source.Parameters.GetColor("primaryColor");
        ColorRgba secondaryColor = source.Parameters.GetColor("secondaryColor");

        double outerThicknessRatio = Math.Clamp(ringThicknessPx / Math.Max(20.0, haloRadiusPx), 0.03, 0.20);
        Mesh2D unitOuterRing = Mesh.Ring(new Point2(0.0, 0.0), 1.0 - outerThicknessRatio, 1.0, 48, ColorRgba.White);
        Mesh2D unitInnerRing = Mesh.Ring(new Point2(0.0, 0.0), 0.62 - outerThicknessRatio * 0.65, 0.62, 48, ColorRgba.White);
        Mesh2D runeShardMesh = BuildRuneShardMesh(primaryColor, secondaryColor);

        ImmutableArray<GlowValue> glowTable = ImmutableArray<GlowValue>.Empty;
        if (glowBlurPx > 0.0 && primaryColor.Alpha > 0.0)
        {
            var builder = ImmutableArray.CreateBuilder<GlowValue>(GlowSteps + 1);
            for (int i = 0; i <= GlowSteps; i++)
            {
                double t = i / (double)GlowSteps;
                builder.Add(new GlowValue(primaryColor, Math.Clamp(0.70 * primaryColor.Alpha * t, 0.0, 1.0), glowBlurPx, spreadPx: 1.5 * t));
            }
            glowTable = builder.MoveToImmutable();
        }

        return new StainedHaloMandalaData(
            haloRadiusPx,
            ringThicknessPx,
            sealLineWidthPx,
            rotationSpeed,
            runeCount,
            peakScale,
            primaryColor,
            secondaryColor,
            unitOuterRing,
            unitInnerRing,
            runeShardMesh,
            glowTable)
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(HaloRingsOutput, VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 16384),
                new VisualOutputDeclaration(OuterStarOutput, VisualPrimitiveKind.Polyline, VisualLayer.BehindLine, 4096),
                new VisualOutputDeclaration(InnerSealOutput, VisualPrimitiveKind.Polyline, VisualLayer.BetweenStrokeAndFill, 4096),
                new VisualOutputDeclaration(RuneShardsOutput, VisualPrimitiveKind.Instances, VisualLayer.BehindLine, 8192),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, StainedHaloMandalaData data, TextOutput output)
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
                double alpha = u >= 1.0 ? 0.0 : Math.Clamp(1.0 - u * u, 0.0, 1.0);
                output.MultiplyOpacity(token.WithRuby, alpha);
                if (alpha > 0.0)
                {
                    output.AppendTransform(token.WithRuby, Affine2.Translation(0.0, 12.0 * u));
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
                output.MultiplyOpacity(token.WithRuby, Math.Clamp(ease, 0.0, 1.0));
                output.AppendTransform(token.WithRuby, Affine2.Translation(0.0, 14.0 * (1.0 - ease)));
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

                if (data.PeakScale > 1.001)
                {
                    double scale = Math.Max(0.05, 1.0 + (data.PeakScale - 1.0) * envelope);
                    double liftFactor = Math.Clamp((data.PeakScale - 1.0) / 0.08, 0.0, 1.5);
                    Point2 pivot = geometry.BaseGeometry.AdvanceBounds.Center;
                    output.AppendTransform(token.WithRuby,
                        Affine2.Translation(0.0, -3.2 * liftFactor * envelope).Compose(Affine2.ScaleAt(scale, pivot)));
                }

                if (!data.GlowTable.IsEmpty)
                {
                    int bucket = Math.Clamp((int)Math.Round(envelope * GlowSteps), 1, GlowSteps);
                    output.SetGlow(token.WithRuby, TextState.Sung, data.GlowTable[bucket]);
                }
                break;
            }
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, StainedHaloMandalaData data, VisualOutput output)
    {
        var lines = frame.FinalGeometry.Lines;
        if (lines.Length == 0)
            return;

        var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
        var geoms = frame.FinalGeometry.Tokens;
        double timeSec = frame.TimeUs * 1e-6;

        // Pick primary active line
        LineTarget? primaryTarget = null;
        double primaryLineAlpha = 0.0;
        int bestScore = -1;

        for (int l = 0; l < lines.Length; l++)
        {
            var line = lines[l];
            double lineAlpha = ComputeLineVisualAlpha(in frame, line.Target.BindingId);
            if (lineAlpha <= 0.01)
                continue;

            bool hasCurrent = false;
            bool hasSung = false;
            for (int i = 0; i < tokens.Length; i++)
            {
                if (tokens[i].BindingId != line.Target.BindingId)
                    continue;
                if (tokens[i].Performance.IsCurrent)
                {
                    hasCurrent = true;
                    break;
                }
                if (tokens[i].Performance.IsSung)
                    hasSung = true;
            }

            int score = hasCurrent ? 3 : (hasSung ? 2 : 1);
            if (score > bestScore)
            {
                bestScore = score;
                primaryTarget = line.Target;
                primaryLineAlpha = lineAlpha;
            }
        }

        if (primaryTarget is null)
            return;

        var ringVertices = ImmutableArray.CreateBuilder<Vertex2>();
        var ringIndices = ImmutableArray.CreateBuilder<int>();
        var runeTransforms = ImmutableArray.CreateBuilder<Affine2>();
        var outerStarPts = ImmutableArray.CreateBuilder<Point2>();
        var innerSealPts = ImmutableArray.CreateBuilder<Point2>();

        Point2 heroCenter = new(0.0, 0.0);
        double heroRadius = 0.0;
        double heroAlpha = 0.0;
        bool hasHero = false;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (token.BindingId != primaryTarget.BindingId)
                continue;

            if (!token.Performance.IsCurrent || token.Performance.Progress is not { } progress)
                continue;

            double p = Math.Clamp(progress, 0.0, 1.0);
            double blossom = ComputeMandalaEnvelope(p);
            double alpha = Math.Clamp(blossom * primaryLineAlpha, 0.0, 1.0);
            if (alpha <= 0.02 || blossom <= 0.02)
                continue;

            int geomIdx = FindGeometryIndex(geoms, token.WithRuby);
            if (geomIdx < 0)
                continue;

            var geom = geoms[geomIdx].BaseGeometry;
            Point2 center = geom.MapPoint(geom.AdvanceBounds.Center);
            double radius = Math.Max(8.0, data.HaloRadiusPx * blossom);

            // Accumulate outer & inner rings into single Mesh2D
            AppendScaledColoredMesh(
                ringVertices,
                ringIndices,
                data.UnitOuterRing,
                center,
                radius,
                data.PrimaryColor.WithAlpha(Math.Clamp(data.PrimaryColor.Alpha * alpha, 0.0, 1.0)));

            AppendScaledColoredMesh(
                ringVertices,
                ringIndices,
                data.UnitInnerRing,
                center,
                radius,
                data.SecondaryColor.WithAlpha(Math.Clamp(data.SecondaryColor.Alpha * alpha * 0.85, 0.0, 1.0)));

            // Orbiting rune shards around outer ring
            double baseSpin = -timeSec * data.RotationSpeed * 1.2 + i * 0.5;
            double shardScale = Math.Max(0.05, radius * 0.16);
            double orbitRadius = radius * 1.12;
            for (int r = 0; r < data.RuneCount; r++)
            {
                double ang = baseSpin + r * (Math.PI * 2.0 / data.RuneCount);
                Point2 pos = new(center.X + Math.Cos(ang) * orbitRadius, center.Y + Math.Sin(ang) * orbitRadius);
                runeTransforms.Add(MakeRotationScaleTranslate(ang, shardScale, pos));
            }

            if (!hasHero || p < 0.85)
            {
                hasHero = true;
                heroCenter = center;
                heroRadius = radius;
                heroAlpha = alpha;
            }
        }

        if (hasHero && heroRadius > 8.0)
        {
            // Inscribed {8/3} sacred octagram rotating clockwise (BehindLine)
            double rotOuter = timeSec * data.RotationSpeed;
            BuildStarPolygon(outerStarPts, heroCenter, heroRadius * 0.92, 8, 3, rotOuter);

            // Counter-rotating {12/5} sacred dodecagram seal (BetweenStrokeAndFill)
            double rotInner = -timeSec * data.RotationSpeed * 1.45;
            BuildStarPolygon(innerSealPts, heroCenter, heroRadius * 0.60, 12, 5, rotInner);
        }

        // Submit each batch at most once per frame
        Mesh2D ringsMesh = ringVertices.Count > 0
            ? new Mesh2D(ringVertices.ToImmutable(), ringIndices.ToImmutable())
            : new Mesh2D(ImmutableArray<Vertex2>.Empty, ImmutableArray<int>.Empty);
        output.DrawMesh2D(HaloRingsOutput, ringsMesh, primaryTarget);

        output.DrawInstances(
            RuneShardsOutput,
            data.RuneShardMesh,
            runeTransforms.Count == 0 ? ImmutableArray<Affine2>.Empty : runeTransforms.ToImmutable(),
            primaryTarget);

        if (outerStarPts.Count >= 2)
        {
            ColorRgba starCol = data.PrimaryColor.WithAlpha(Math.Clamp(data.PrimaryColor.Alpha * heroAlpha * 0.92, 0.0, 1.0));
            output.DrawPolyline(OuterStarOutput, outerStarPts.ToImmutable(), data.SealLineWidthPx, starCol, primaryTarget);
        }

        if (innerSealPts.Count >= 2)
        {
            ColorRgba sealCol = data.SecondaryColor.WithAlpha(Math.Clamp(data.SecondaryColor.Alpha * heroAlpha * 0.68, 0.0, 1.0));
            output.DrawPolyline(InnerSealOutput, innerSealPts.ToImmutable(), Math.Max(0.8, data.SealLineWidthPx * 0.78), sealCol, primaryTarget);
        }
    }

    private static double ComputeMandalaEnvelope(double progress)
    {
        if (progress < 0.28)
        {
            double u = Math.Clamp(progress / 0.28, 0.0, 1.0);
            return Math.Clamp(Ease.OutBack(u), 0.0, 1.12);
        }
        if (progress > 0.72)
        {
            double u = Math.Clamp((progress - 0.72) / 0.28, 0.0, 1.0);
            return Math.Clamp(1.0 - Ease.InQuad(u), 0.0, 1.0);
        }
        return 1.0 + 0.04 * Math.Sin((progress - 0.28) / 0.44 * Math.PI);
    }

    private static void BuildStarPolygon(
        ImmutableArray<Point2>.Builder points,
        Point2 center,
        double radius,
        int vertexCount,
        int step,
        double rotationRad)
    {
        int idx = 0;
        for (int k = 0; k <= vertexCount; k++)
        {
            double angle = rotationRad + idx * (Math.PI * 2.0 / vertexCount);
            points.Add(new Point2(
                center.X + Math.Cos(angle) * radius,
                center.Y + Math.Sin(angle) * radius));
            idx = (idx + step) % vertexCount;
        }
    }

    private static void AppendScaledColoredMesh(
        ImmutableArray<Vertex2>.Builder dstVerts,
        ImmutableArray<int>.Builder dstIdx,
        Mesh2D unitMesh,
        Point2 center,
        double radius,
        ColorRgba tint)
    {
        int baseVert = dstVerts.Count;
        var srcVerts = unitMesh.Vertices;
        var srcIdx = unitMesh.Indices;

        for (int v = 0; v < srcVerts.Length; v++)
        {
            Vertex2 sv = srcVerts[v];
            Vector2 pos = new(center.X + sv.Position.X * radius, center.Y + sv.Position.Y * radius);
            dstVerts.Add(new Vertex2(pos, sv.UV, tint));
        }

        for (int i = 0; i < srcIdx.Length; i++)
        {
            dstIdx.Add(baseVert + srcIdx[i]);
        }
    }

    private static Mesh2D BuildRuneShardMesh(ColorRgba primary, ColorRgba secondary)
    {
        ColorRgba tipCol = new(1.0, 1.0, 1.0, Math.Clamp(primary.Alpha, 0.0, 1.0));
        ColorRgba midCol = new(primary.Red, primary.Green, primary.Blue, Math.Clamp(primary.Alpha * 0.9, 0.0, 1.0));
        ColorRgba tailCol = new(secondary.Red, secondary.Green, secondary.Blue, Math.Clamp(secondary.Alpha * 0.78, 0.0, 1.0));

        // Sacred diamond-spear rune shard pointing outward along +X
        ImmutableArray<Vertex2> vertices = ImmutableArray.Create(
            new Vertex2(new Vector2(1.0, 0.0), new Vector2(1.0, 0.5), tipCol),
            new Vertex2(new Vector2(0.0, -0.52), new Vector2(0.5, 0.0), midCol),
            new Vertex2(new Vector2(-0.65, 0.0), new Vector2(0.0, 0.5), tailCol),
            new Vertex2(new Vector2(0.0, 0.52), new Vector2(0.5, 1.0), midCol));

        ImmutableArray<int> indices = ImmutableArray.Create(
            0, 1, 2,
            0, 2, 3);

        return new Mesh2D(vertices, indices);
    }

    private static Affine2 MakeRotationScaleTranslate(double angleRad, double scale, Point2 center)
    {
        double s = Math.Max(0.05, scale);
        double c = Math.Cos(angleRad) * s;
        double sn = Math.Sin(angleRad) * s;
        return new Affine2(c, sn, -sn, c, center.X, center.Y);
    }

    private static double ComputeLineVisualAlpha(in VisualFrame frame, BindingId bindingId)
    {
        SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(bindingId);
        if (pres is null)
            return 1.0;

        double enterAlpha = 1.0;
        long enterElapsed = frame.TimeUs - pres.RevealTimeUs;
        if (enterElapsed < EnterDurationUs)
        {
            enterAlpha = Math.Clamp(enterElapsed / (double)EnterDurationUs, 0.0, 1.0);
        }

        double exitAlpha = 1.0;
        if (pres.HideTimeUs is { } hideUs && frame.TimeUs >= hideUs)
        {
            double u = Math.Clamp((frame.TimeUs - hideUs) / (double)VisualExitFadeUs, 0.0, 1.0);
            exitAlpha = 1.0 - u * u;
        }

        return Math.Clamp(enterAlpha * exitAlpha, 0.0, 1.0);
    }

    private static int FindGeometryIndex(ImmutableArray<TokenGeometrySample> geoms, TokenFamilyTarget target)
    {
        for (int g = 0; g < geoms.Length; g++)
        {
            if (geoms[g].WithRuby == target)
                return g;
        }
        return -1;
    }
}
