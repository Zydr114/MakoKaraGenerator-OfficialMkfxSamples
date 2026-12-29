using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record GlassShatterExitData(
    int Columns,
    int Rows,
    double Gravity,
    double ScatterSpeed,
    double GlintIntensity,
    ColorRgba GlintColor,
    double PaddingPx,
    double EnterDurationMs) : PreparedEffect;

public sealed class GlassShatterExit : IPureKaraokeEffect<GlassShatterExitData>, IPureVisualEffect<GlassShatterExitData>
{
    private const long ExitDurationUs = 1_400_000L;
    private static readonly OutputId GlintsOutput = new("glints");

    public GlassShatterExitData Declare(DeclareContext source)
    {
        int columns = Math.Clamp((int)Math.Round(source.Parameters.GetNumber("columns")), 2, 16);
        int rows = Math.Clamp((int)Math.Round(source.Parameters.GetNumber("rows")), 1, 8);
        double gravity = Math.Clamp(source.Parameters.GetNumber("gravity"), 0.0, 1800.0);
        double scatterSpeed = Math.Clamp(source.Parameters.GetNumber("scatterSpeed"), 20.0, 600.0);
        double glintIntensity = Math.Clamp(source.Parameters.GetNumber("glintIntensity"), 0.0, 1.0);
        ColorRgba glintColor = source.Parameters.GetColor("glintColor");
        double paddingPx = Math.Clamp(source.Parameters.GetNumber("paddingPx"), 12.0, 120.0);
        double enterDurationMs = Math.Clamp(source.Parameters.GetNumber("enterDurationMs"), 150.0, 1200.0);

        return new GlassShatterExitData(
            columns,
            rows,
            gravity,
            scatterSpeed,
            glintIntensity,
            glintColor,
            paddingPx,
            enterDurationMs)
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(GlintsOutput, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, GlassShatterExitData data, TextOutput output)
    {
        var loads = frame.LineLoads;
        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            if (load.Phase == TextLinePhase.ExitReplica &&
                frame.GeometryIndex.Get(load.Target) is { DrawUnits.IsEmpty: false })
            {
                output.RequestReplacement(load.Target);
            }
        }

        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            var load = frame.GeometryIndex.GetLineLoad(token.BindingId);
            if (load is null || load.Phase == TextLinePhase.ExitReplica)
                continue;

            double lineEnterCheck = Animation.Enter(frame.TimeUs, load.RevealTimeUs, data.EnterDurationMs);
            if (lineEnterCheck >= 1.0)
                continue;

            // Compute visual X order within this line load for crisp center-out stagger
            double myX = 0.0;
            bool hasMyGeom = false;
            Point2 myPivot = default;
            bool canTransform = false;

            for (int g = 0; g < geometries.Length; g++)
            {
                if (geometries[g].WithRuby == token.WithRuby)
                {
                    myPivot = geometries[g].BaseGeometry.AdvanceBounds.Center;
                    myX = myPivot.X;
                    hasMyGeom = true;
                    canTransform = geometries[g].BaseGeometry.CanTransformIndependently;
                    break;
                }
            }

            int rank = 0;
            int count = 0;
            for (int j = 0; j < tokens.Length; j++)
            {
                if (tokens[j].BindingId != token.BindingId)
                    continue;

                count++;
                if (j == i)
                    continue;

                double otherX = 0.0;
                bool hasOther = false;
                for (int g = 0; g < geometries.Length; g++)
                {
                    if (geometries[g].WithRuby == tokens[j].WithRuby)
                    {
                        otherX = geometries[g].BaseGeometry.AdvanceBounds.Center.X;
                        hasOther = true;
                        break;
                    }
                }

                if (hasMyGeom && hasOther)
                {
                    if (otherX < myX - 0.5 || (Math.Abs(otherX - myX) <= 0.5 && j < i))
                        rank++;
                }
                else if (j < i)
                {
                    rank++;
                }
            }

            double halfSpan = Math.Max(0.5, (count - 1) * 0.5);
            double centerDist = count <= 1 ? 0.0 : Math.Abs(rank - halfSpan) / halfSpan;
            double delayMs = centerDist * (data.EnterDurationMs * 0.36);
            double charDurationMs = Math.Max(40.0, data.EnterDurationMs * 0.64);

            double u = Animation.Enter(frame.TimeUs, load.RevealTimeUs, charDurationMs, delayMs);
            if (u <= 0.0)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }
            if (u >= 1.0)
                continue;

            double alpha = Math.Clamp(u * 2.2, 0.0, 1.0);
            output.MultiplyOpacity(token.WithRuby, alpha);

            if (canTransform)
            {
                double spring = Ease.Spring(u, frequency: 1.5, damping: 7.5);
                double scale = Math.Max(0.05, 0.72 + 0.28 * spring);
                double dy = 20.0 * (1.0 - spring);
                output.AppendTransform(
                    token.WithRuby,
                    Affine2.Translation(0.0, dy).Compose(Affine2.ScaleAt(scale, myPivot)));
            }
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, GlassShatterExitData data, VisualOutput output)
    {
        var granted = frame.Replacements.GrantedTargets;
        var glints = ImmutableArray.CreateBuilder<Dot>();

        for (int i = 0; i < granted.Length; i++)
        {
            var target = granted[i];
            var surface = frame.TextSurfaces.Get(target, TextSurfaceParts.All);
            var r = surface.Bounds;
            if (r.Width <= 0 || r.Height <= 0)
            {
                output.ReplaceWithMesh(target, Mesh.Grid(new Rect2(0, 0, 1, 1), 1, 1), surface);
                continue;
            }

            SourcePresentationLoad? pres = target is TextTarget.Line lineTarget
                ? frame.Indexes.Presentations.Get(lineTarget.Value.BindingId)
                : null;

            long hideUs = pres?.HideTimeUs ?? frame.TimeUs;
            long elapsedUs = Math.Max(0L, frame.TimeUs - hideUs);
            double elapsedSec = elapsedUs / 1_000_000.0;
            double exitP = Math.Clamp(elapsedUs / (double)ExitDurationUs, 0.0, 1.0);

            int cols = data.Columns;
            int rows = data.Rows;
            int total = cols * rows;
            double cellW = r.Width / cols;
            double cellH = r.Height / rows;
            double cx = r.Left + r.Width * 0.5;
            double cy = r.Top + r.Height * 0.5;
            double halfW = Math.Max(1.0, r.Width * 0.5);
            double halfH = Math.Max(1.0, r.Height * 0.5);
            ulong lineSeed = (ulong)(pres?.LoadOrdinal ?? i) * 257UL;

            var transforms = ImmutableArray.CreateBuilder<Affine2>(total);
            var opacities = ImmutableArray.CreateBuilder<double>(total);

            for (int row = 0; row < rows; row++)
            {
                for (int col = 0; col < cols; col++)
                {
                    int idx = row * cols + col;
                    ulong baseKey = lineSeed + (ulong)(idx * 7);
                    double r0 = frame.Random.GetUnitDouble("shard", baseKey);
                    double r1 = frame.Random.GetUnitDouble("shard", baseKey + 1);
                    double r2 = frame.Random.GetUnitDouble("shard", baseKey + 2);
                    double r3 = frame.Random.GetUnitDouble("shard", baseKey + 3);
                    double r4 = frame.Random.GetUnitDouble("shard", baseKey + 4);

                    double sx = r.Left + (col + 0.5) * cellW;
                    double sy = r.Top + (row + 0.5) * cellH;
                    double nx = (sx - cx) / halfW;
                    double ny = (sy - cy) / halfH;

                    double speed = data.ScatterSpeed * (0.55 + 0.90 * r0);
                    double vx = nx * speed + (r1 - 0.5) * speed * 0.85;
                    double vy = ny * speed * 0.75 - (0.35 + 0.65 * r2) * speed * 0.60;

                    double dx = vx * elapsedSec;
                    double dy = vy * elapsedSec + 0.5 * data.Gravity * elapsedSec * elapsedSec;
                    double angle = (r3 - 0.5) * 9.5 * elapsedSec;
                    double scale = Math.Max(0.10, 1.0 - (0.25 + 0.35 * r4) * Ease.InQuad(exitP));

                    double cosA = Math.Cos(angle) * scale;
                    double sinA = Math.Sin(angle) * scale;
                    double tx = sx + dx - (cosA * sx - sinA * sy);
                    double ty = sy + dy - (sinA * sx + cosA * sy);

                    var shardTransform = new Affine2(cosA, sinA, -sinA, cosA, tx, ty);
                    transforms.Add(shardTransform);

                    double fadeWindow = Math.Clamp(exitP * (0.85 + 0.45 * r4), 0.0, 1.0);
                    double shardAlpha = Math.Clamp(1.0 - Math.Pow(fadeWindow, 1.75), 0.0, 1.0);
                    opacities.Add(shardAlpha);

                    if (data.GlintIntensity > 0.01 && shardAlpha > 0.04)
                    {
                        double envelope = Math.Sin(exitP * Math.PI);
                        double twinkle = 0.5 + 0.5 * Math.Sin(elapsedSec * (11.0 + 13.0 * r1) + r2 * 6.28318);
                        double glintAlpha = Math.Clamp(
                            data.GlintIntensity * data.GlintColor.Alpha * shardAlpha * envelope * (0.35 + 0.65 * twinkle),
                            0.0,
                            1.0);

                        if (glintAlpha > 0.02)
                        {
                            Point2 localSpot = new(sx + (r0 - 0.5) * cellW * 0.45, sy + (r1 - 0.5) * cellH * 0.45);
                            Point2 worldSpot = shardTransform.Map(localSpot);
                            ColorRgba glintCol = new(data.GlintColor.Red, data.GlintColor.Green, data.GlintColor.Blue, glintAlpha);
                            glints.Add(new Dot(worldSpot, 2.4 + 3.6 * twinkle, glintCol));

                            if (twinkle > 0.45)
                            {
                                ColorRgba coreCol = new(1.0, 1.0, 1.0, Math.Clamp(glintAlpha * 0.95, 0.0, 1.0));
                                glints.Add(new Dot(worldSpot, 1.5 + 1.5 * twinkle, coreCol));
                            }
                        }
                    }
                }
            }

            double pad = data.PaddingPx;
            var sampleBounds = new Rect2(r.Left - pad, r.Top - pad, r.Right + pad, r.Bottom + pad);
            var mesh = Mesh.FragmentsPadded(r, sampleBounds, cols, rows, transforms.MoveToImmutable(), opacities.MoveToImmutable());
            output.ReplaceWithMesh(target, mesh, surface);
        }

        output.DrawDots(GlintsOutput, glints.Count == 0 ? ImmutableArray<Dot>.Empty : glints.ToImmutable(), OverlayLayer.AboveText);
    }
}
