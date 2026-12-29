using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record ConstellationStarwebData(
    double StarRadiusPx,
    double WebWidthPx,
    double OrbitSpreadPx,
    double SpinSpeed,
    double PeakScale,
    ColorRgba GoldColor,
    ColorRgba CyanColor,
    Mesh2D StarFlareMesh,
    Mesh2D StarHaloMesh,
    ImmutableArray<GlowValue> GlowTable) : PreparedEffect;

public sealed class ConstellationStarweb : IPureKaraokeEffect<ConstellationStarwebData>, IPureVisualEffect<ConstellationStarwebData>
{
    private const int GlowSteps = 32;
    private const long EnterDurationUs = 360_000L;
    private const long VisualExitFadeUs = 750_000L;

    private static readonly OutputId StarHalosOutput = new("starHalos");
    private static readonly OutputId StarFlaresOutput = new("starFlares");
    private static readonly OutputId ConstellationWebOutput = new("constellationWeb");
    private static readonly OutputId StarNodesOutput = new("starNodes");

    public ConstellationStarwebData Declare(DeclareContext source)
    {
        double starRadiusPx = source.Parameters.GetNumber("starRadiusPx");
        double webWidthPx = source.Parameters.GetNumber("webWidthPx");
        double orbitSpreadPx = source.Parameters.GetNumber("orbitSpreadPx");
        double spinSpeed = source.Parameters.GetNumber("spinSpeed");
        double peakScale = source.Parameters.GetNumber("peakScale");
        double glowBlurPx = source.Parameters.GetNumber("glowBlurPx");
        ColorRgba goldColor = source.Parameters.GetColor("goldColor");
        ColorRgba cyanColor = source.Parameters.GetColor("cyanColor");

        Mesh2D starFlareMesh = BuildFourPointStarMesh(goldColor);
        Mesh2D starHaloMesh = BuildHaloDiamondMesh(cyanColor);

        ImmutableArray<GlowValue> glowTable = ImmutableArray<GlowValue>.Empty;
        if (glowBlurPx > 0.0 && cyanColor.Alpha > 0.0)
        {
            var builder = ImmutableArray.CreateBuilder<GlowValue>(GlowSteps + 1);
            for (int i = 0; i <= GlowSteps; i++)
            {
                double t = i / (double)GlowSteps;
                builder.Add(new GlowValue(cyanColor, Math.Clamp(0.75 * cyanColor.Alpha * t, 0.0, 1.0), glowBlurPx, spreadPx: 1.4 * t));
            }
            glowTable = builder.MoveToImmutable();
        }

        return new ConstellationStarwebData(
            starRadiusPx,
            webWidthPx,
            orbitSpreadPx,
            spinSpeed,
            peakScale,
            goldColor,
            cyanColor,
            starFlareMesh,
            starHaloMesh,
            glowTable)
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(StarHalosOutput, VisualPrimitiveKind.Instances, VisualLayer.BehindLine, 8192),
                new VisualOutputDeclaration(StarFlaresOutput, VisualPrimitiveKind.Instances, VisualLayer.AboveLine, 8192),
                new VisualOutputDeclaration(ConstellationWebOutput, VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
                new VisualOutputDeclaration(StarNodesOutput, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, ConstellationStarwebData data, TextOutput output)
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
                    output.AppendTransform(token.WithRuby, Affine2.Translation(0.0, -14.0 * u));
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
                        Affine2.Translation(0.0, -3.5 * liftFactor * envelope).Compose(Affine2.ScaleAt(scale, pivot)));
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

    public void EvaluateVisuals(in VisualFrame frame, ConstellationStarwebData data, VisualOutput output)
    {
        var lines = frame.FinalGeometry.Lines;
        var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
        var geoms = frame.FinalGeometry.Tokens;

        var webSegments = ImmutableArray.CreateBuilder<Segment>();
        var starDots = ImmutableArray.CreateBuilder<Dot>();
        var haloTransforms = ImmutableArray.CreateBuilder<Affine2>();
        var flareTransforms = ImmutableArray.CreateBuilder<Affine2>();

        double timeSec = frame.TimeUs * 1e-6;

        // Pick primary active line for BehindLine / AboveLine instance layers
        LineTarget? primaryTarget = null;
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
            }
        }

        // Build constellation graph across ALL visible lines
        for (int l = 0; l < lines.Length; l++)
        {
            BindingId bindingId = lines[l].Target.BindingId;
            double lineAlpha = ComputeLineVisualAlpha(in frame, bindingId);
            if (lineAlpha <= 0.01)
                continue;

            var anchors = ImmutableArray.CreateBuilder<Point2>();
            var anchorProgress = ImmutableArray.CreateBuilder<double>();
            var anchorIsCurrent = ImmutableArray.CreateBuilder<bool>();
            bool isPrimary = primaryTarget is not null && bindingId == primaryTarget.BindingId;

            int lineTokenOrder = 0;
            for (int i = 0; i < tokens.Length; i++)
            {
                var token = tokens[i];
                if (token.BindingId != bindingId)
                    continue;

                if (!token.Performance.IsSung && !token.Performance.IsCurrent)
                {
                    lineTokenOrder++;
                    continue;
                }

                int geomIdx = FindGeometryIndex(geoms, token.WithRuby);
                if (geomIdx < 0)
                {
                    lineTokenOrder++;
                    continue;
                }

                var geom = geoms[geomIdx].BaseGeometry;
                Rect2 adv = geom.AdvanceBounds;
                ulong seed = (ulong)(l * 128 + lineTokenOrder);

                double rx = (frame.Random.GetUnitDouble("const_x", seed) - 0.5) * 2.0 * data.OrbitSpreadPx;
                double alternatingY = (lineTokenOrder % 2 == 0) ? -1.0 : 1.0;
                double ry = alternatingY * (0.42 * adv.Height + data.OrbitSpreadPx * (0.35 + 0.65 * frame.Random.GetUnitDouble("const_y", seed)));

                Point2 worldAnchor = geom.MapPoint(new Point2(adv.Center.X + rx, adv.Center.Y + ry));
                double prog = token.Performance.Progress is { } pVal ? Math.Clamp(pVal, 0.0, 1.0) : 1.0;

                anchors.Add(worldAnchor);
                anchorProgress.Add(prog);
                anchorIsCurrent.Add(token.Performance.IsCurrent);

                // Twinkling star core dot
                double twinkle = 0.72 + 0.28 * Math.Sin(timeSec * 4.2 + lineTokenOrder * 1.3);
                double dotRadius = token.Performance.IsCurrent ? (3.2 + 2.0 * Math.Sin(prog * Math.PI)) : (2.3 * twinkle);
                ColorRgba coreCol = token.Performance.IsCurrent
                    ? data.GoldColor.WithAlpha(Math.Clamp(data.GoldColor.Alpha * lineAlpha, 0.0, 1.0))
                    : data.CyanColor.WithAlpha(Math.Clamp(data.CyanColor.Alpha * 0.9 * lineAlpha * twinkle, 0.0, 1.0));
                starDots.Add(new Dot(worldAnchor, dotRadius, coreCol));

                // Micro-satellites around active glyph
                if (token.Performance.IsCurrent)
                {
                    for (int m = 0; m < 3; m++)
                    {
                        double orbAngle = timeSec * 2.1 + m * (Math.PI * 2.0 / 3.0) + lineTokenOrder;
                        double orbDist = 14.0 + 12.0 * prog;
                        Point2 satPt = new(
                            worldAnchor.X + Math.Cos(orbAngle) * orbDist,
                            worldAnchor.Y + Math.Sin(orbAngle) * orbDist);
                        starDots.Add(new Dot(satPt, 1.6, data.GoldColor.WithAlpha(Math.Clamp(0.75 * Math.Sin(prog * Math.PI) * lineAlpha, 0.0, 1.0))));
                    }
                }

                // Instances on primary active line
                if (isPrimary)
                {
                    double haloScale = Math.Max(0.05, data.StarRadiusPx * (token.Performance.IsCurrent ? (1.15 + 0.45 * Math.Sin(prog * Math.PI)) : (0.78 + 0.16 * twinkle)));
                    double haloRot = -timeSec * data.SpinSpeed * 0.45 + lineTokenOrder * 0.6;
                    haloTransforms.Add(MakeRotationScaleTranslate(haloRot, haloScale, worldAnchor));

                    if (token.Performance.IsCurrent || prog > 0.85)
                    {
                        double pulse = token.Performance.IsCurrent ? (0.55 + 0.85 * Math.Sin(prog * Math.PI)) : 0.42;
                        double flareScale = Math.Max(0.05, data.StarRadiusPx * pulse);
                        double flareRot = timeSec * data.SpinSpeed + lineTokenOrder * 0.9;
                        flareTransforms.Add(MakeRotationScaleTranslate(flareRot, flareScale, worldAnchor));
                    }
                }

                lineTokenOrder++;
            }

            // Connect consecutive star nodes into constellation edges
            for (int k = 0; k < anchors.Count - 1; k++)
            {
                Point2 p0 = anchors[k];
                Point2 p1 = anchors[k + 1];
                bool activeEdge = anchorIsCurrent[k + 1];
                double grow = activeEdge ? Ease.OutCubic(anchorProgress[k + 1]) : 1.0;

                Point2 pEnd = new(MathEx.Lerp(p0.X, p1.X, grow), MathEx.Lerp(p0.Y, p1.Y, grow));
                if ((pEnd.X - p0.X) * (pEnd.X - p0.X) + (pEnd.Y - p0.Y) * (pEnd.Y - p0.Y) < 1.0)
                    continue;

                ColorRgba edgeCol = activeEdge
                    ? data.GoldColor.WithAlpha(Math.Clamp(data.GoldColor.Alpha * 0.92 * lineAlpha, 0.0, 1.0))
                    : data.CyanColor.WithAlpha(Math.Clamp(data.CyanColor.Alpha * 0.72 * lineAlpha, 0.0, 1.0));
                webSegments.Add(new Segment(p0, pEnd, activeEdge ? data.WebWidthPx * 1.25 : data.WebWidthPx, edgeCol));

                // Secondary constellation triangulation chord (k to k+2)
                if (k + 2 < anchors.Count)
                {
                    Point2 p2 = anchors[k + 2];
                    double dx = p2.X - p0.X;
                    double dy = p2.Y - p0.Y;
                    double distSq = dx * dx + dy * dy;
                    if (distSq > 9.0 && distSq < 185.0 * 185.0)
                    {
                        double chordGrow = anchorIsCurrent[k + 2] ? Ease.OutCubic(anchorProgress[k + 2]) : 1.0;
                        Point2 chordEnd = new(MathEx.Lerp(p0.X, p2.X, chordGrow), MathEx.Lerp(p0.Y, p2.Y, chordGrow));
                        ColorRgba chordCol = data.CyanColor.WithAlpha(Math.Clamp(data.CyanColor.Alpha * 0.34 * lineAlpha, 0.0, 1.0));
                        webSegments.Add(new Segment(p0, chordEnd, Math.Max(0.75, data.WebWidthPx * 0.65), chordCol));
                    }
                }
            }
        }

        if (primaryTarget is not null)
        {
            output.DrawInstances(
                StarHalosOutput,
                data.StarHaloMesh,
                haloTransforms.Count == 0 ? ImmutableArray<Affine2>.Empty : haloTransforms.ToImmutable(),
                primaryTarget);

            output.DrawInstances(
                StarFlaresOutput,
                data.StarFlareMesh,
                flareTransforms.Count == 0 ? ImmutableArray<Affine2>.Empty : flareTransforms.ToImmutable(),
                primaryTarget);
        }

        output.DrawSegments(
            ConstellationWebOutput,
            webSegments.Count == 0 ? ImmutableArray<Segment>.Empty : webSegments.ToImmutable(),
            OverlayLayer.BehindText);

        output.DrawDots(
            StarNodesOutput,
            starDots.Count == 0 ? ImmutableArray<Dot>.Empty : starDots.ToImmutable(),
            OverlayLayer.AboveText);
    }

    private static Mesh2D BuildFourPointStarMesh(ColorRgba color)
    {
        ColorRgba core = new(1.0, 1.0, 1.0, Math.Clamp(color.Alpha, 0.0, 1.0));
        ColorRgba tip = new(color.Red, color.Green, color.Blue, Math.Clamp(color.Alpha * 0.72, 0.0, 1.0));
        ColorRgba waist = new(color.Red, color.Green, color.Blue, Math.Clamp(color.Alpha * 0.45, 0.0, 1.0));

        const double w = 0.21;
        ImmutableArray<Vertex2> vertices = ImmutableArray.Create(
            new Vertex2(Vector2.Zero, new Vector2(0.5, 0.5), core),
            new Vertex2(new Vector2(0.0, -1.0), new Vector2(0.5, 0.0), tip),
            new Vertex2(new Vector2(w, -w), new Vector2(0.5 + w * 0.5, 0.5 - w * 0.5), waist),
            new Vertex2(new Vector2(1.0, 0.0), new Vector2(1.0, 0.5), tip),
            new Vertex2(new Vector2(w, w), new Vector2(0.5 + w * 0.5, 0.5 + w * 0.5), waist),
            new Vertex2(new Vector2(0.0, 1.0), new Vector2(0.5, 1.0), tip),
            new Vertex2(new Vector2(-w, w), new Vector2(0.5 - w * 0.5, 0.5 + w * 0.5), waist),
            new Vertex2(new Vector2(-1.0, 0.0), new Vector2(0.0, 0.5), tip),
            new Vertex2(new Vector2(-w, -w), new Vector2(0.5 - w * 0.5, 0.5 - w * 0.5), waist));

        ImmutableArray<int> indices = ImmutableArray.Create(
            0, 1, 2,
            0, 2, 3,
            0, 3, 4,
            0, 4, 5,
            0, 5, 6,
            0, 6, 7,
            0, 7, 8,
            0, 8, 1);

        return new Mesh2D(vertices, indices);
    }

    private static Mesh2D BuildHaloDiamondMesh(ColorRgba color)
    {
        ColorRgba inner = new(color.Red, color.Green, color.Blue, Math.Clamp(color.Alpha * 0.42, 0.0, 1.0));
        ColorRgba outer = new(color.Red, color.Green, color.Blue, 0.0);

        var verts = ImmutableArray.CreateBuilder<Vertex2>(9);
        var idx = ImmutableArray.CreateBuilder<int>(24);
        verts.Add(new Vertex2(Vector2.Zero, new Vector2(0.5, 0.5), inner));

        for (int s = 0; s < 8; s++)
        {
            double a = s * (Math.PI * 2.0 / 8.0);
            double r = (s % 2 == 0) ? 1.15 : 0.72;
            double x = Math.Cos(a) * r;
            double y = Math.Sin(a) * r;
            verts.Add(new Vertex2(new Vector2(x, y), new Vector2(0.5 + 0.4 * x, 0.5 + 0.4 * y), outer));

            int next = (s == 7) ? 1 : (s + 2);
            idx.Add(0);
            idx.Add(s + 1);
            idx.Add(next);
        }

        return new Mesh2D(verts.MoveToImmutable(), idx.MoveToImmutable());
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
