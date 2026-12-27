using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record VortexAssembleData(
    double SpiralTurns,
    double SpiralRadiusPx,
    long EnterDurationUs,
    long StaggerUs,
    long ExitDurationUs,
    double ArcOpacity,
    ColorRgba SparkColor,
    ImmutableArray<GlowValue> GlowTable) : PreparedEffect;

public sealed class VortexAssemble : IPureKaraokeEffect<VortexAssembleData>, IPureVisualEffect<VortexAssembleData>
{
    private const int GlowSteps = 32;
    private static readonly OutputId ArcsOut = new("arcs");
    private static readonly OutputId SparksOut = new("sparks");

    public VortexAssembleData Declare(DeclareContext source)
    {
        double spiralTurns = source.Parameters.GetNumber("spiralTurns");
        double spiralRadiusPx = source.Parameters.GetNumber("spiralRadiusPx");
        long enterUs = Math.Max(150_000L, (long)Math.Round(source.Parameters.GetNumber("enterDurationMs") * 1000.0));
        long staggerUs = Math.Max(0L, (long)Math.Round(source.Parameters.GetNumber("staggerMs") * 1000.0));
        long exitUs = Math.Clamp((long)Math.Round(source.Parameters.GetNumber("exitDurationMs") * 1000.0), 200_000L, 1_100_000L);
        double arcOpacity = Math.Clamp(source.Parameters.GetNumber("arcOpacity"), 0.0, 1.0);
        ColorRgba sparkColor = source.Parameters.GetColor("sparkColor");
        double glowBlurPx = source.Parameters.GetNumber("glowBlurPx");
        double glowOpacity = source.Parameters.GetNumber("glowOpacity");

        ImmutableArray<GlowValue> glowTable = ImmutableArray<GlowValue>.Empty;
        if (glowBlurPx > 0.0 && glowOpacity > 0.0)
        {
            var builder = ImmutableArray.CreateBuilder<GlowValue>(GlowSteps + 1);
            for (int i = 0; i <= GlowSteps; i++)
            {
                double t = i / (double)GlowSteps;
                builder.Add(new GlowValue(sparkColor, Math.Clamp(glowOpacity * t, 0.0, 1.0), glowBlurPx, spreadPx: 1.2 * t));
            }
            glowTable = builder.MoveToImmutable();
        }

        return new VortexAssembleData(
            spiralTurns,
            spiralRadiusPx,
            enterUs,
            staggerUs,
            exitUs,
            arcOpacity,
            sparkColor,
            glowTable)
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(ArcsOut, VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
                new VisualOutputDeclaration(SparksOut, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, VortexAssembleData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            var load = frame.GeometryIndex.GetLineLoad(token.BindingId);
            if (load is null)
                continue;

            int geomIdx = FindGeometryIndex(geometries, token.WithRuby);
            if (geomIdx < 0)
                continue;
            var geom = geometries[geomIdx];
            if (!geom.BaseGeometry.CanTransformIndependently)
                continue;

            Point2 pivot = geom.BaseGeometry.AdvanceBounds.Center;
            int lineCount = CountTokensInBinding(tokens, token.BindingId);
            int visRank = ComputeVisualRank(tokens, geometries, i, token.BindingId, pivot.X);

            if (load.Phase == TextLinePhase.ExitReplica)
            {
                long hideUs = load.HideTimeUs ?? frame.Indexes.Presentations.Get(token.BindingId)?.HideTimeUs ?? frame.TimeUs;
                double u = SampleCenterOutWindow(frame.TimeUs, hideUs, Math.Min(load.ExitDurationUs, data.ExitDurationUs),
                    Math.Max(180_000L, (long)Math.Round(Math.Min(load.ExitDurationUs, data.ExitDurationUs) * 0.62)),
                    Math.Min(data.StaggerUs, 50_000L), lineCount, visRank);

                if (u >= 1.0)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }
                if (u > 0.0)
                {
                    double easeIn = Ease.InQuad(u);
                    Vector2 offset = ComputeExitSpiralOffset(easeIn, visRank, data.SpiralRadiusPx, data.SpiralTurns);
                    double scale = Math.Max(0.05, 1.0 - 0.52 * easeIn);
                    double spin = -easeIn * 0.58;
                    double alpha = Math.Clamp(1.0 - Ease.InQuad(Math.Clamp((u - 0.08) / 0.92, 0.0, 1.0)), 0.0, 1.0);
                    output.MultiplyOpacity(token.WithRuby, alpha);
                    output.AppendTransform(token.WithRuby, MakeSpinScaleAffine(pivot, spin, scale, offset.X, offset.Y));
                }
                continue;
            }

            // Entrance phase (CenterOut + Window.Fit)
            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);
            long availEnterUs = pres?.HideTimeUs is { } hUs && hUs > load.RevealTimeUs
                ? Math.Max(150_000L, hUs - load.RevealTimeUs)
                : data.EnterDurationUs + data.StaggerUs * Math.Max(1, lineCount);

            double enterU = SampleCenterOutWindow(frame.TimeUs, load.RevealTimeUs, availEnterUs, data.EnterDurationUs, data.StaggerUs, lineCount, visRank);
            if (enterU < 1.0)
            {
                if (enterU <= 0.0)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                double ease = Ease.OutCubic(enterU);
                Vector2 offset = ComputeEnterSpiralOffset(ease, visRank, data.SpiralRadiusPx, data.SpiralTurns);
                double scale = Math.Max(0.05, 0.38 + 0.62 * ease);
                double spin = (1.0 - ease) * 0.45 * ((visRank & 1) == 0 ? 1.0 : -1.0);
                double alpha = Math.Clamp(Ease.OutCubic(Math.Clamp(enterU * 1.45, 0.0, 1.0)), 0.0, 1.0);
                output.MultiplyOpacity(token.WithRuby, alpha);
                output.AppendTransform(token.WithRuby, MakeSpinScaleAffine(pivot, spin, scale, offset.X, offset.Y));
                continue;
            }

            // Singing star-pulse accent (crisp & readable)
            if (token.Performance.IsCurrent && token.Performance.Progress is { } progress)
            {
                double env = Math.Sin(Math.Clamp(progress, 0.0, 1.0) * Math.PI);
                if (env > 1e-4)
                {
                    double scale = Math.Max(0.05, 1.0 + 0.07 * env);
                    output.AppendTransform(token.WithRuby,
                        Affine2.Translation(0.0, -5.0 * env).Compose(Affine2.ScaleAt(scale, pivot)));

                    if (!data.GlowTable.IsEmpty)
                    {
                        int bucket = Math.Clamp((int)Math.Round(env * GlowSteps), 1, GlowSteps);
                        output.SetGlow(token.WithRuby, TextState.Sung, data.GlowTable[bucket]);
                    }
                }
            }
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, VortexAssembleData data, VisualOutput output)
    {
        var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
        var geoms = frame.FinalGeometry.Tokens;
        var arcs = ImmutableArray.CreateBuilder<Segment>();
        var sparks = ImmutableArray.CreateBuilder<Dot>();

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            int geomIdx = FindGeometryIndex(geoms, token.WithRuby);
            if (geomIdx < 0)
                continue;

            var geom = geoms[geomIdx];
            if (!geom.BaseGeometry.CanTransformIndependently)
                continue;

            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);
            if (pres is null)
                continue;

            Point2 localCenter = geom.BaseGeometry.AdvanceBounds.Center;
            Point2 worldPos = geom.BaseGeometry.MapPoint(localCenter);
            int lineCount = CountTokensInBinding(tokens, token.BindingId);
            int visRank = ComputeVisualRank(tokens, geoms, i, token.BindingId, localCenter.X);

            if (pres.HideTimeUs is { } hideUs && frame.TimeUs >= hideUs)
            {
                long availExitUs = Math.Clamp(data.ExitDurationUs, 200_000L, 1_100_000L);
                long charExitUs = Math.Max(180_000L, (long)Math.Round(availExitUs * 0.62));
                double u = SampleCenterOutWindow(frame.TimeUs, hideUs, availExitUs, charExitUs, Math.Min(data.StaggerUs, 50_000L), lineCount, visRank);
                if (u > 0.02 && u < 0.98)
                {
                    double easeIn = Ease.InQuad(u);
                    Vector2 curOff = ComputeExitSpiralOffset(easeIn, visRank, data.SpiralRadiusPx, data.SpiralTurns);
                    double fade = Math.Clamp(1.0 - easeIn, 0.0, 1.0);
                    EmitExitSpiralVisuals(worldPos, curOff, u, visRank, fade, data, frame.Random, i, arcs, sparks);
                }
                continue;
            }

            long availEnterUs = pres.HideTimeUs is { } hUs && hUs > pres.RevealTimeUs
                ? Math.Max(150_000L, hUs - pres.RevealTimeUs)
                : data.EnterDurationUs + data.StaggerUs * Math.Max(1, lineCount);
            double enterU = SampleCenterOutWindow(frame.TimeUs, pres.RevealTimeUs, availEnterUs, data.EnterDurationUs, data.StaggerUs, lineCount, visRank);

            if (enterU > 0.02 && enterU < 0.98)
            {
                double ease = Ease.OutCubic(enterU);
                Vector2 curOff = ComputeEnterSpiralOffset(ease, visRank, data.SpiralRadiusPx, data.SpiralTurns);
                double fade = Math.Sin(enterU * Math.PI);
                EmitEnterSpiralVisuals(worldPos, curOff, enterU, visRank, fade, data, frame.Random, i, arcs, sparks);
                continue;
            }

            if (token.Performance.IsCurrent && token.Performance.Progress is { } progress)
            {
                double env = Math.Sin(Math.Clamp(progress, 0.0, 1.0) * Math.PI);
                if (env > 0.05)
                {
                    EmitSingingStarAccent(worldPos, progress, env, data, frame.Random, i, arcs, sparks);
                }
            }
        }

        output.DrawSegments(ArcsOut, arcs.Count == 0 ? ImmutableArray<Segment>.Empty : arcs.ToImmutable(), OverlayLayer.BehindText);
        output.DrawDots(SparksOut, sparks.Count == 0 ? ImmutableArray<Dot>.Empty : sparks.ToImmutable(), OverlayLayer.AboveText);
    }

    private static void EmitEnterSpiralVisuals(
        Point2 worldPos,
        Vector2 curOff,
        double u,
        int visRank,
        double fade,
        VortexAssembleData data,
        DeterministicRandom random,
        int tokenIdx,
        ImmutableArray<Segment>.Builder arcs,
        ImmutableArray<Dot>.Builder sparks)
    {
        const int steps = 10;
        double tailWindow = 0.28;
        Point2 prev = worldPos;
        for (int s = 1; s <= steps; s++)
        {
            double frac = s / (double)steps;
            double pastU = Math.Max(0.0, u - frac * tailWindow);
            double pastEase = Ease.OutCubic(pastU);
            Vector2 pastOff = ComputeEnterSpiralOffset(pastEase, visRank, data.SpiralRadiusPx, data.SpiralTurns);
            Point2 pt = new(worldPos.X + (pastOff.X - curOff.X), worldPos.Y + (pastOff.Y - curOff.Y));

            double segAlpha = Math.Clamp(data.ArcOpacity * fade * (1.0 - frac) * data.SparkColor.Alpha, 0.0, 1.0);
            if (segAlpha > 0.01)
            {
                ColorRgba col = new(data.SparkColor.Red, data.SparkColor.Green, data.SparkColor.Blue, segAlpha);
                arcs.Add(new Segment(prev, pt, 2.2 * (1.0 - 0.55 * frac), col));
            }
            prev = pt;
        }

        for (int k = 0; k < 3; k++)
        {
            double jitterAngle = random.GetUnitDouble("enter-spark", (ulong)(tokenIdx * 16 + k)) * Math.PI * 2.0 + u * 4.5;
            double jitterR = (1.0 - u) * (18.0 + 16.0 * k);
            Point2 dotPos = new(worldPos.X + Math.Cos(jitterAngle) * jitterR, worldPos.Y + Math.Sin(jitterAngle) * jitterR);
            double dotAlpha = Math.Clamp(fade * 0.9 * data.SparkColor.Alpha, 0.0, 1.0);
            if (dotAlpha > 0.01)
            {
                ColorRgba col = new(
                    Math.Min(1.0, data.SparkColor.Red + 0.25),
                    Math.Min(1.0, data.SparkColor.Green + 0.15),
                    Math.Min(1.0, data.SparkColor.Blue + 0.1),
                    dotAlpha);
                sparks.Add(new Dot(dotPos, 2.8 * (1.0 - 0.4 * u), col));
            }
        }
    }

    private static void EmitExitSpiralVisuals(
        Point2 worldPos,
        Vector2 curOff,
        double u,
        int visRank,
        double fade,
        VortexAssembleData data,
        DeterministicRandom random,
        int tokenIdx,
        ImmutableArray<Segment>.Builder arcs,
        ImmutableArray<Dot>.Builder sparks)
    {
        const int steps = 10;
        double tailWindow = 0.26;
        Point2 prev = worldPos;
        for (int s = 1; s <= steps; s++)
        {
            double frac = s / (double)steps;
            double pastU = Math.Max(0.0, u - frac * tailWindow);
            double pastEase = Ease.InQuad(pastU);
            Vector2 pastOff = ComputeExitSpiralOffset(pastEase, visRank, data.SpiralRadiusPx, data.SpiralTurns);
            Point2 pt = new(worldPos.X + (pastOff.X - curOff.X), worldPos.Y + (pastOff.Y - curOff.Y));

            double segAlpha = Math.Clamp(data.ArcOpacity * fade * (1.0 - frac) * data.SparkColor.Alpha, 0.0, 1.0);
            if (segAlpha > 0.01)
            {
                ColorRgba col = new(data.SparkColor.Red, data.SparkColor.Green, data.SparkColor.Blue, segAlpha);
                arcs.Add(new Segment(prev, pt, 2.0 * (1.0 - 0.5 * frac), col));
            }
            prev = pt;
        }

        for (int k = 0; k < 4; k++)
        {
            double angle = random.GetUnitDouble("exit-spark", (ulong)(tokenIdx * 16 + k)) * Math.PI * 2.0 - u * 5.0;
            double dist = 10.0 + 44.0 * u * (0.5 + 0.25 * k);
            Point2 dotPos = new(worldPos.X + Math.Cos(angle) * dist, worldPos.Y + Math.Sin(angle) * dist - 8.0 * u);
            double dotAlpha = Math.Clamp(fade * 0.85 * data.SparkColor.Alpha, 0.0, 1.0);
            if (dotAlpha > 0.01)
            {
                ColorRgba col = new(data.SparkColor.Red, data.SparkColor.Green, data.SparkColor.Blue, dotAlpha);
                sparks.Add(new Dot(dotPos, 2.5 * (1.0 - 0.6 * u), col));
            }
        }
    }

    private static void EmitSingingStarAccent(
        Point2 worldPos,
        double progress,
        double env,
        VortexAssembleData data,
        DeterministicRandom random,
        int tokenIdx,
        ImmutableArray<Segment>.Builder arcs,
        ImmutableArray<Dot>.Builder sparks)
    {
        double orbitR = 26.0 + 18.0 * Ease.OutCubic(progress);
        double alpha = Math.Clamp(data.ArcOpacity * 0.55 * env * data.SparkColor.Alpha, 0.0, 1.0);
        if (alpha > 0.01)
        {
            ColorRgba col = new(data.SparkColor.Red, data.SparkColor.Green, data.SparkColor.Blue, alpha);
            const int arcSegs = 12;
            double startAngle = progress * Math.PI * 2.0;
            for (int s = 0; s < arcSegs; s++)
            {
                double a0 = startAngle + s * (Math.PI * 1.1 / arcSegs);
                double a1 = startAngle + (s + 1) * (Math.PI * 1.1 / arcSegs);
                arcs.Add(new Segment(
                    new Point2(worldPos.X + Math.Cos(a0) * orbitR, worldPos.Y + Math.Sin(a0) * orbitR),
                    new Point2(worldPos.X + Math.Cos(a1) * orbitR, worldPos.Y + Math.Sin(a1) * orbitR),
                    1.6,
                    col));
            }
        }

        for (int k = 0; k < 3; k++)
        {
            double a = k * (Math.PI * 2.0 / 3.0) + progress * 3.8 + random.GetUnitDouble("sing-star", (ulong)(tokenIdx * 8 + k));
            double r = orbitR * (0.85 + 0.25 * (k % 2));
            double dotAlpha = Math.Clamp(0.85 * env * data.SparkColor.Alpha, 0.0, 1.0);
            if (dotAlpha > 0.01)
            {
                ColorRgba col = new(
                    Math.Min(1.0, data.SparkColor.Red + 0.2),
                    Math.Min(1.0, data.SparkColor.Green + 0.15),
                    Math.Min(1.0, data.SparkColor.Blue + 0.1),
                    dotAlpha);
                sparks.Add(new Dot(new Point2(worldPos.X + Math.Cos(a) * r, worldPos.Y + Math.Sin(a) * r), 2.4 * env + 0.8, col));
            }
        }
    }

    private static Vector2 ComputeEnterSpiralOffset(double ease, int visRank, double maxRadius, double turns)
    {
        double remain = Math.Max(0.0, 1.0 - ease);
        double r = maxRadius * Math.Pow(remain, 1.35);
        double baseAngle = ((visRank & 1) == 0 ? 0.35 : -0.45) + visRank * 0.68;
        double theta = baseAngle + remain * turns * Math.PI * 2.0;
        return new Vector2(Math.Cos(theta) * r, Math.Sin(theta) * r);
    }

    private static Vector2 ComputeExitSpiralOffset(double easeIn, int visRank, double maxRadius, double turns)
    {
        double r = maxRadius * 0.82 * Math.Pow(easeIn, 1.25);
        double baseAngle = visRank * 0.72;
        // Clockwise spiral drift (negative angular direction)
        double theta = baseAngle - easeIn * turns * Math.PI * 1.55;
        return new Vector2(Math.Cos(theta) * r, Math.Sin(theta) * r - 14.0 * easeIn);
    }

    private static double SampleCenterOutWindow(
        long timeUs,
        long startUs,
        long availUs,
        long charDurationUs,
        long staggerUs,
        int lineCount,
        int visRank)
    {
        if (lineCount <= 0)
            return 1.0;
        var ranks = Stagger.CenterOut(lineCount);
        var windows = new Window(startUs, Math.Max(100_000L, availUs)).Fit(ranks, charDurationUs, staggerUs);
        int idx = Math.Clamp(visRank, 0, windows.Length - 1);
        return windows[idx].Normalize(timeUs);
    }

    private static int FindGeometryIndex(ImmutableArray<TokenGeometrySample> geometries, TokenFamilyTarget target)
    {
        for (int g = 0; g < geometries.Length; g++)
        {
            if (geometries[g].WithRuby == target)
                return g;
        }
        return -1;
    }

    private static int CountTokensInBinding(ImmutableArray<FrameToken> tokens, BindingId bindingId)
    {
        int count = 0;
        for (int i = 0; i < tokens.Length; i++)
        {
            if (tokens[i].BindingId == bindingId)
                count++;
        }
        return count;
    }

    private static int ComputeVisualRank(
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        int tokenIndex,
        BindingId bindingId,
        double myCenterX)
    {
        int rank = 0;
        for (int j = 0; j < tokens.Length; j++)
        {
            if (j == tokenIndex || tokens[j].BindingId != bindingId)
                continue;

            int gIdx = FindGeometryIndex(geometries, tokens[j].WithRuby);
            if (gIdx < 0)
                continue;

            double otherX = geometries[gIdx].BaseGeometry.AdvanceBounds.Center.X;
            if (otherX < myCenterX - 1e-3 || (Math.Abs(otherX - myCenterX) <= 1e-3 && j < tokenIndex))
                rank++;
        }
        return rank;
    }

    private static Affine2 MakeSpinScaleAffine(Point2 pivot, double angleRad, double scale, double tx, double ty)
    {
        double s = Math.Max(0.05, scale);
        double cos = Math.Cos(angleRad);
        double sin = Math.Sin(angleRad);
        double a = s * cos;
        double b = s * sin;
        double c = -s * sin;
        double d = s * cos;
        double outTx = pivot.X + tx - (a * pivot.X + c * pivot.Y);
        double outTy = pivot.Y + ty - (b * pivot.X + d * pivot.Y);
        return new Affine2(a, b, c, d, outTx, outTy);
    }
}
