using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record OrigamiFlipCascadeData(
    long EnterDurationUs,
    long StaggerUs,
    double TiltAngleRad,
    long ExitDurationUs,
    double GlowOpacity,
    GlowValue? FoldGlow) : PreparedEffect;

public sealed class OrigamiFlipCascade : IPureKaraokeEffect<OrigamiFlipCascadeData>
{
    private const double MinCosFloor = 0.05;

    public OrigamiFlipCascadeData Declare(DeclareContext source)
    {
        long enterUs = Math.Max(120_000L, (long)Math.Round(source.Parameters.GetNumber("enterDurationMs") * 1000.0));
        long staggerUs = Math.Max(0L, (long)Math.Round(source.Parameters.GetNumber("staggerMs") * 1000.0));
        double tiltRad = source.Parameters.GetNumber("tiltAngleDeg") * (Math.PI / 180.0);
        long exitUs = Math.Clamp((long)Math.Round(source.Parameters.GetNumber("exitDurationMs") * 1000.0), 200_000L, 1_100_000L);
        double glowBlurPx = source.Parameters.GetNumber("glowBlurPx");
        double glowOpacity = Math.Clamp(source.Parameters.GetNumber("glowOpacity"), 0.0, 1.0);
        ColorRgba glowColor = source.Parameters.GetColor("glowColor");

        GlowValue? foldGlow = glowBlurPx > 0.0 && glowOpacity > 0.0
            ? new GlowValue(glowColor, glowOpacity, glowBlurPx, spreadPx: 1.2)
            : null;

        return new OrigamiFlipCascadeData(enterUs, staggerUs, tiltRad, exitUs, glowOpacity, foldGlow);
    }

    public void Evaluate(in TextFrame frame, OrigamiFlipCascadeData data, TextOutput output)
    {
        var loads = frame.LineLoads;
        var tokens = frame.Presentations.TokensInBinding;

        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            var baseClusters = frame.Text.Select()
                .InLoad(load.Line.BindingId)
                .BaseOnly()
                .WithInk()
                .IndependentOnly()
                .InVisualOrder();

            var rubyClusters = frame.Text.Select()
                .InLoad(load.Line.BindingId)
                .RubyOnly()
                .WithInk()
                .IndependentOnly()
                .InVisualOrder();

            if (load.Phase == TextLinePhase.Active)
            {
                EvaluateEntrance(frame, load, tokens, baseClusters, rubyClusters, data, output);
            }
            else if (load.Phase == TextLinePhase.ExitReplica)
            {
                EvaluateExit(frame, load, tokens, baseClusters, rubyClusters, data, output);
            }
        }
    }

    private static void EvaluateEntrance(
        in TextFrame frame,
        TextLineLoad load,
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TextClusterGeometrySample> baseClusters,
        ImmutableArray<TextClusterGeometrySample> rubyClusters,
        OrigamiFlipCascadeData data,
        TextOutput output)
    {
        if (baseClusters.Length == 0)
            return;

        SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(load.Line.BindingId);
        long availUs = pres?.HideTimeUs is { } hideUs && hideUs > load.RevealTimeUs
            ? Math.Max(120_000L, hideUs - load.RevealTimeUs)
            : data.EnterDurationUs + data.StaggerUs * Math.Max(1, baseClusters.Length);

        var ranks = Stagger.Forward(baseClusters.Length);
        var windows = new Window(load.RevealTimeUs, availUs).Fit(ranks, data.EnterDurationUs, data.StaggerUs);

        double maxLandingGlow = 0.0;
        for (int i = 0; i < baseClusters.Length; i++)
        {
            var cluster = baseClusters[i];
            double u = windows[i].Normalize(frame.TimeUs);
            if (u >= 1.0)
                continue;

            if (u <= 0.0)
            {
                output.MultiplyOpacity(cluster.Target, 0.0);
                continue;
            }

            ApplyEntranceFold(cluster, u, i, data.TiltAngleRad, output);

            // Subtle landing shimmer around u in [0.45, 1.0)
            if (u > 0.45)
            {
                double g = Math.Sin(((u - 0.45) / 0.55) * Math.PI);
                if (g > maxLandingGlow)
                    maxLandingGlow = g;
            }
        }

        for (int r = 0; r < rubyClusters.Length; r++)
        {
            var ruby = rubyClusters[r];
            int hostIdx = FindNearestBaseCluster(baseClusters, ruby.Geometry.AdvanceBounds.Center.X);
            double u = hostIdx >= 0 ? windows[hostIdx].Normalize(frame.TimeUs) : 1.0;
            if (u >= 1.0)
                continue;

            if (u <= 0.0)
            {
                output.MultiplyOpacity(ruby.Target, 0.0);
                continue;
            }

            ApplyEntranceFold(ruby, u, hostIdx >= 0 ? hostIdx : r, data.TiltAngleRad * 0.85, output);
        }

        if (data.FoldGlow is not null && maxLandingGlow > 0.02)
        {
            for (int t = 0; t < tokens.Length; t++)
            {
                var token = tokens[t];
                if (token.BindingId != load.Line.BindingId)
                    continue;

                double tokenGlow = 0.0;
                for (int i = 0; i < baseClusters.Length; i++)
                {
                    if (!BelongsToToken(baseClusters[i], token.TokenId))
                        continue;
                    double u = windows[i].Normalize(frame.TimeUs);
                    if (u > 0.45 && u < 1.0)
                    {
                        double g = Math.Sin(((u - 0.45) / 0.55) * Math.PI);
                        if (g > tokenGlow)
                            tokenGlow = g;
                    }
                }
                if (tokenGlow > 0.02)
                {
                    output.AddGlow(token.WithRuby, TextState.Both, data.FoldGlow, tokenGlow);
                }
            }
        }
    }

    private static void EvaluateExit(
        in TextFrame frame,
        TextLineLoad load,
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TextClusterGeometrySample> baseClusters,
        ImmutableArray<TextClusterGeometrySample> rubyClusters,
        OrigamiFlipCascadeData data,
        TextOutput output)
    {
        long hideUs = load.HideTimeUs ?? frame.Indexes.Presentations.Get(load.Line.BindingId)?.HideTimeUs ?? frame.TimeUs;
        long totalExitUs = Math.Clamp(Math.Min(load.ExitDurationUs, data.ExitDurationUs), 200_000L, 1_100_000L);
        long charExitUs = Math.Max(160_000L, (long)Math.Round(totalExitUs * 0.56));
        long exitStaggerUs = Math.Min(data.StaggerUs, 50_000L);

        if (baseClusters.Length > 0)
        {
            var ranks = Stagger.Forward(baseClusters.Length);
            var windows = new Window(hideUs, totalExitUs).Fit(ranks, charExitUs, exitStaggerUs);

            for (int i = 0; i < baseClusters.Length; i++)
            {
                var cluster = baseClusters[i];
                double u = windows[i].Normalize(frame.TimeUs);
                if (u >= 1.0)
                {
                    output.MultiplyOpacity(cluster.Target, 0.0);
                    continue;
                }
                if (u <= 0.0)
                    continue;

                ApplyExitTumble(cluster, u, i, data.TiltAngleRad, output);
            }

            for (int r = 0; r < rubyClusters.Length; r++)
            {
                var ruby = rubyClusters[r];
                int hostIdx = FindNearestBaseCluster(baseClusters, ruby.Geometry.AdvanceBounds.Center.X);
                double u = hostIdx >= 0 ? windows[hostIdx].Normalize(frame.TimeUs) : Math.Clamp(load.ExitProgress, 0.0, 1.0);
                if (u >= 1.0)
                {
                    output.MultiplyOpacity(ruby.Target, 0.0);
                    continue;
                }
                if (u <= 0.0)
                    continue;

                ApplyExitTumble(ruby, u, hostIdx >= 0 ? hostIdx : r, data.TiltAngleRad * 0.85, output);
            }

            if (data.FoldGlow is not null)
            {
                for (int t = 0; t < tokens.Length; t++)
                {
                    var token = tokens[t];
                    if (token.BindingId != load.Line.BindingId)
                        continue;

                    double tokenGlow = 0.0;
                    for (int i = 0; i < baseClusters.Length; i++)
                    {
                        if (!BelongsToToken(baseClusters[i], token.TokenId))
                            continue;
                        double u = windows[i].Normalize(frame.TimeUs);
                        if (u > 0.02 && u < 0.72)
                        {
                            double g = Math.Sin((u / 0.72) * Math.PI);
                            if (g > tokenGlow)
                                tokenGlow = g;
                        }
                    }
                    if (tokenGlow > 0.02)
                    {
                        output.AddGlow(token.WithRuby, TextState.Both, data.FoldGlow, tokenGlow);
                    }
                }
            }
        }

        // Fallback for any shared/non-independent token in this exiting line
        double fallbackAlpha = Math.Clamp(1.0 - Ease.InQuad(Math.Clamp(load.ExitProgress, 0.0, 1.0)), 0.0, 1.0);
        var geometries = frame.Geometry;
        for (int g = 0; g < geometries.Length; g++)
        {
            var geom = geometries[g];
            if (geom.WithRuby.BindingId != load.Line.BindingId)
                continue;
            if (!geom.BaseGeometry.CanTransformIndependently || baseClusters.Length == 0)
            {
                output.MultiplyOpacity(geom.WithRuby, fallbackAlpha);
            }
        }
    }

    private static void ApplyEntranceFold(
        TextClusterGeometrySample cluster,
        double u,
        int index,
        double tiltRad,
        TextOutput output)
    {
        double ease = Ease.OutCubic(u);
        double fold = 1.0 - ease;
        double side = (index & 1) == 0 ? 1.0 : -1.0;

        double rx = fold * (Math.PI * 0.56);
        double ry = fold * 0.44 * side;
        double rz = tiltRad * fold;
        double scale = Math.Max(0.05, 0.72 + 0.28 * ease);
        double alpha = Math.Clamp(Ease.OutCubic(Math.Clamp(u * 1.65, 0.0, 1.0)), 0.0, 1.0);

        Point2 pivot = cluster.Geometry.AdvanceBounds.Center;
        output.MultiplyOpacity(cluster.Target, alpha);
        output.AppendTransform(cluster.Target, Make3DFoldAffine(pivot, rx, ry, rz, scale, -12.0 * fold, -22.0 * fold));
    }

    private static void ApplyExitTumble(
        TextClusterGeometrySample cluster,
        double u,
        int index,
        double tiltRad,
        TextOutput output)
    {
        double easeIn = Ease.InQuad(u);
        double side = (index & 1) == 0 ? 1.0 : -1.0;

        double rx = -easeIn * (Math.PI * 0.58);
        double ry = easeIn * 0.62 * side;
        double rz = -tiltRad * easeIn;
        double scale = Math.Max(0.05, 1.0 - 0.52 * easeIn);
        double alpha = Math.Clamp(1.0 - Ease.InQuad(Math.Clamp((u - 0.12) / 0.88, 0.0, 1.0)), 0.0, 1.0);

        Point2 pivot = cluster.Geometry.AdvanceBounds.Center;
        output.MultiplyOpacity(cluster.Target, alpha);
        output.AppendTransform(cluster.Target, Make3DFoldAffine(pivot, rx, ry, rz, scale, 22.0 * easeIn, -30.0 * easeIn));
    }

    private static Affine2 Make3DFoldAffine(Point2 pivot, double rx, double ry, double rz, double scale, double tx, double ty)
    {
        double cosX = ClampSignedCos(Math.Cos(rx));
        double sinX = Math.Sin(rx);
        double cosY = ClampSignedCos(Math.Cos(ry));
        double sinY = Math.Sin(ry);
        double cosZ = Math.Cos(rz);
        double sinZ = Math.Sin(rz);

        double s = Math.Max(0.05, scale);
        double a = s * (cosY * cosZ);
        double c = s * (-cosY * sinZ);
        double b = s * (sinZ * cosX + cosZ * sinY * sinX);
        double d = s * (cosZ * cosX - sinZ * sinY * sinX);

        double outTx = pivot.X + tx - (a * pivot.X + c * pivot.Y);
        double outTy = pivot.Y + ty - (b * pivot.X + d * pivot.Y);
        return new Affine2(a, b, c, d, outTx, outTy);
    }

    private static double ClampSignedCos(double cosValue)
    {
        if (Math.Abs(cosValue) >= MinCosFloor)
            return cosValue;
        return cosValue >= 0.0 ? MinCosFloor : -MinCosFloor;
    }

    private static int FindNearestBaseCluster(ImmutableArray<TextClusterGeometrySample> baseClusters, double targetX)
    {
        int bestIdx = -1;
        double bestDist = double.MaxValue;
        for (int i = 0; i < baseClusters.Length; i++)
        {
            double dist = Math.Abs(baseClusters[i].Geometry.AdvanceBounds.Center.X - targetX);
            if (dist < bestDist)
            {
                bestDist = dist;
                bestIdx = i;
            }
        }
        return bestIdx;
    }

    private static bool BelongsToToken(TextClusterGeometrySample unit, TokenId tokenId)
    {
        var owners = unit.OwnerTokens;
        for (int i = 0; i < owners.Length; i++)
        {
            if (owners[i] == tokenId)
                return true;
        }
        return false;
    }
}
