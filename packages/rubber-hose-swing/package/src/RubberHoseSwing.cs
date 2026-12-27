using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record RubberHoseSwingData(
    double BendStrength,
    double TwistAngleRad,
    double HopHeightPx,
    double TiltAngleRad,
    double FallbackBpm,
    double SingingBoost,
    ImmutableArray<long> BeatTimesUs) : PreparedEffect;

public sealed class RubberHoseSwing : IPureKaraokeEffect<RubberHoseSwingData>
{
    private const long EnterCharUs = 320_000;
    private const long EnterStaggerUs = 45_000;
    private const long EnterMaxWindowUs = 680_000;
    private const long ExitCharUs = 400_000;
    private const long ExitStaggerUs = 40_000;

    public RubberHoseSwingData Declare(DeclareContext source)
    {
        double bendStrength = source.Parameters.GetNumber("bendStrength");
        double twistAngleRad = source.Parameters.GetNumber("twistAngleDeg") * (Math.PI / 180.0);
        double hopHeightPx = source.Parameters.GetNumber("hopHeightPx");
        double tiltAngleRad = source.Parameters.GetNumber("tiltAngleDeg") * (Math.PI / 180.0);
        double fallbackBpm = source.Parameters.GetNumber("fallbackBpm");
        double singingBoost = source.Parameters.GetNumber("singingBoost");

        ImmutableArray<long> beatTimesUs = ImmutableArray<long>.Empty;
        if (source.Audio.Rhythm.Availability == AudioAvailability.Available)
        {
            var beats = source.Audio.Rhythm.Beats();
            if (beats.Length >= 2)
            {
                var builder = ImmutableArray.CreateBuilder<long>(beats.Length);
                for (int i = 0; i < beats.Length; i++)
                {
                    if (beats[i].Confidence >= 0.15f)
                        builder.Add(beats[i].TimeUs);
                }
                if (builder.Count >= 2)
                    beatTimesUs = builder.ToImmutable();
            }
        }

        return new RubberHoseSwingData(
            bendStrength,
            twistAngleRad,
            hopHeightPx,
            tiltAngleRad,
            fallbackBpm,
            singingBoost,
            beatTimesUs);
    }

    public void Evaluate(in TextFrame frame, RubberHoseSwingData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;
        var loads = frame.LineLoads;

        double beatCount = ComputeContinuousBeatCount(frame.TimeUs, data.BeatTimesUs, data.FallbackBpm);
        // Classic 1930s two-beat swing pendulum + double-bounce hop per beat
        double swingPhase = Math.PI * beatCount;
        double baseSway = Math.Sin(swingPhase);
        double beatHop = Math.Abs(Math.Sin(swingPhase));

        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            var bindingId = load.Line.BindingId;

            int lineTokenCount = 0;
            for (int i = 0; i < tokens.Length; i++)
            {
                if (tokens[i].BindingId == bindingId)
                    lineTokenCount++;
            }
            if (lineTokenCount == 0)
                continue;

            bool isExit = load.Phase == TextLinePhase.ExitReplica;

            for (int i = 0; i < tokens.Length; i++)
            {
                var token = tokens[i];
                if (token.BindingId != bindingId)
                    continue;

                var geom = FindTokenGeometry(geometries, token.WithRuby);
                if (geom is null || !geom.BaseGeometry.CanTransformIndependently)
                    continue;

                int visualIndex = ComputeVisualRank(tokens, geometries, i, bindingId);
                double parity = (visualIndex % 2 == 0) ? 1.0 : -1.0;

                Rect2 baseAdvance = geom.BaseGeometry.AdvanceBounds;
                Point2 center = baseAdvance.Center;
                Point2 bottomPivot = new Point2(center.X, Math.Max(center.Y, geom.BaseGeometry.Baseline.Y));

                // Compute conservative local bounds relative to AdvanceBounds.Center (including ruby & stroke padding)
                Rect2 familyBounds = geom.FamilyGeometry.InkBounds is { } ink
                    ? UnionRect(baseAdvance, ink)
                    : baseAdvance;
                double maxAbsX = Math.Max(20.0, Math.Max(Math.Abs(familyBounds.Left - center.X), Math.Abs(familyBounds.Right - center.X)) + 24.0);
                double maxAbsY = Math.Max(20.0, Math.Max(Math.Abs(familyBounds.Top - center.Y), Math.Abs(familyBounds.Bottom - center.Y)) + 24.0);

                // Strictly guarantee |k * x| < pi * 0.45 and 1 - k * y > 0.3 across entire bounds
                double maxSafeK = Math.Min((Math.PI * 0.45) / maxAbsX, 0.70 / maxAbsY);

                if (isExit)
                {
                    long hideTimeUs = load.HideTimeUs ?? frame.TimeUs;
                    long exitDurUs = Math.Max(1L, load.ExitDurationUs);
                    double exitU = ComputeStaggeredProgress(
                        frame.TimeUs, hideTimeUs, exitDurUs, visualIndex, lineTokenCount, ExitCharUs, ExitStaggerUs);

                    if (exitU >= 1.0)
                    {
                        output.MultiplyOpacity(token.WithRuby, 0.0);
                        continue;
                    }
                    if (exitU > 0.0)
                    {
                        double fade = Math.Clamp(1.0 - Ease.OutCubic(exitU), 0.0, 1.0);
                        output.MultiplyOpacity(token.WithRuby, fade);
                        double exitK = Math.Clamp(parity * maxSafeK * 0.55 * Math.Sin(exitU * Math.PI), -maxSafeK, maxSafeK);
                        output.AppendDeformer(token.WithRuby, Deform.Bend(exitK));
                        double exitScale = Math.Max(0.05, 1.0 - 0.35 * Ease.InQuad(exitU));
                        output.AppendTransform(
                            token.WithRuby,
                            Affine2.Translation(0.0, 28.0 * Ease.InQuad(exitU))
                                .Compose(Affine2.ScaleAt(exitScale, bottomPivot)));
                    }
                    continue;
                }

                // Staggered cheerful rubber entrance
                long lineRevealUs = load.RevealTimeUs;
                long availEnterUs = EnterMaxWindowUs;
                if (load.HideTimeUs is { } hideUs && hideUs > lineRevealUs)
                    availEnterUs = Math.Min(EnterMaxWindowUs, Math.Max(200_000L, hideUs - lineRevealUs));

                double enterU = ComputeStaggeredProgress(
                    frame.TimeUs, lineRevealUs, availEnterUs, visualIndex, lineTokenCount, EnterCharUs, EnterStaggerUs);

                if (enterU <= 0.0)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }
                if (enterU < 1.0)
                {
                    output.MultiplyOpacity(token.WithRuby, Math.Clamp(Ease.OutCubic(enterU), 0.0, 1.0));
                    double pop = Ease.OutBack(enterU);
                    double enterScale = Math.Max(0.05, 0.62 + 0.38 * pop);
                    output.AppendTransform(
                        token.WithRuby,
                        Affine2.Translation(0.0, 22.0 * (1.0 - pop)).Compose(Affine2.ScaleAt(enterScale, bottomPivot)));
                }

                // Singing emphasis: joyful lift + extra swing boost on current syllable
                double singFactor = 1.0;
                double singLift = 0.0;
                if (token.Performance.IsCurrent && token.Performance.Progress is { } prog)
                {
                    double arch = Math.Sin(Math.Clamp(prog, 0.0, 1.0) * Math.PI);
                    singFactor = 1.0 + (data.SingingBoost - 1.0) * arch;
                    singLift = 12.0 * arch;
                }
                else if (token.Performance.IsSung)
                {
                    singFactor = 1.08;
                }

                double swayVal = baseSway * parity;
                double rawK = swayVal * data.BendStrength * singFactor * maxSafeK;
                double clampedK = Math.Clamp(rawK, -maxSafeK, maxSafeK);
                if (Math.Abs(clampedK) > 1e-6)
                    output.AppendDeformer(token.WithRuby, Deform.Bend(clampedK));

                double twistRad = swayVal * data.TwistAngleRad * Math.Min(1.25, singFactor);
                if (Math.Abs(twistRad) > 1e-5)
                    output.AppendDeformer(token.WithRuby, Deform.Twist(twistRad));

                // Joyful cartoon squash-hop + alternating tilt around bottom pivot
                double hopY = data.HopHeightPx * beatHop * (token.Performance.IsCurrent ? 1.25 : 0.75) + singLift;
                double tiltRad = swayVal * data.TiltAngleRad;
                double squashSy = Math.Clamp(1.0 + 0.07 * (beatHop - 0.5) * singFactor, 0.75, 1.30);
                double squashSx = Math.Clamp(1.0 / squashSy, 0.05, 4.0);

                Affine2 swingXf = Affine2.Translation(0.0, -hopY)
                    .Compose(RotationAt(tiltRad, bottomPivot))
                    .Compose(ScaleAtXY(squashSx, squashSy, bottomPivot));
                output.AppendTransform(token.WithRuby, swingXf);
            }
        }
    }

    private static double ComputeContinuousBeatCount(long timeUs, ImmutableArray<long> beatTimesUs, double fallbackBpm)
    {
        if (beatTimesUs.Length < 2)
            return (timeUs / 1_000_000.0) * (fallbackBpm / 60.0);

        long firstBeat = beatTimesUs[0];
        long lastBeat = beatTimesUs[beatTimesUs.Length - 1];
        double avgBeatUs = (lastBeat - firstBeat) / (double)(beatTimesUs.Length - 1);
        if (avgBeatUs <= 1.0)
            return (timeUs / 1_000_000.0) * (fallbackBpm / 60.0);

        if (timeUs < firstBeat)
            return (timeUs - firstBeat) / avgBeatUs;
        if (timeUs >= lastBeat)
            return (beatTimesUs.Length - 1) + (timeUs - lastBeat) / avgBeatUs;

        int lo = 0;
        int hi = beatTimesUs.Length - 2;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (timeUs < beatTimesUs[mid])
                hi = mid - 1;
            else if (timeUs >= beatTimesUs[mid + 1])
                lo = mid + 1;
            else
            {
                long span = Math.Max(1L, beatTimesUs[mid + 1] - beatTimesUs[mid]);
                return mid + (timeUs - beatTimesUs[mid]) / (double)span;
            }
        }
        return (timeUs / 1_000_000.0) * (fallbackBpm / 60.0);
    }

    private static Rect2 UnionRect(Rect2 a, Rect2 b)
        => new Rect2(
            Math.Min(a.Left, b.Left),
            Math.Min(a.Top, b.Top),
            Math.Max(a.Right, b.Right),
            Math.Max(a.Bottom, b.Bottom));

    private static TokenGeometrySample? FindTokenGeometry(ImmutableArray<TokenGeometrySample> geometries, TokenFamilyTarget target)
    {
        for (int i = 0; i < geometries.Length; i++)
        {
            if (geometries[i].WithRuby == target)
                return geometries[i];
        }
        return null;
    }

    private static int ComputeVisualRank(
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        int targetIndex,
        BindingId bindingId)
    {
        var targetGeom = FindTokenGeometry(geometries, tokens[targetIndex].WithRuby);
        double targetX = targetGeom is not null ? targetGeom.BaseGeometry.AdvanceBounds.Center.X : 0.0;
        int rank = 0;

        for (int j = 0; j < tokens.Length; j++)
        {
            if (j == targetIndex || tokens[j].BindingId != bindingId)
                continue;
            var otherGeom = FindTokenGeometry(geometries, tokens[j].WithRuby);
            double otherX = otherGeom is not null ? otherGeom.BaseGeometry.AdvanceBounds.Center.X : 0.0;
            if (otherX < targetX - 1e-3 || (Math.Abs(otherX - targetX) <= 1e-3 && j < targetIndex))
                rank++;
        }
        return rank;
    }

    private static double ComputeStaggeredProgress(
        long timeUs,
        long startUs,
        long windowUs,
        int rank,
        int count,
        long nominalCharUs,
        long nominalStaggerUs)
    {
        long totalNeeded = (long)Math.Max(0, count - 1) * nominalStaggerUs + nominalCharUs;
        double scale = (windowUs > 0 && totalNeeded > windowUs) ? windowUs / (double)totalNeeded : 1.0;
        long effCharUs = Math.Max(1L, (long)Math.Round(nominalCharUs * scale));
        long effStaggerUs = (long)Math.Round(nominalStaggerUs * scale);
        long itemStart = startUs + rank * effStaggerUs;
        return Animation.Progress(timeUs, itemStart, itemStart + effCharUs);
    }

    private static Affine2 RotationAt(double angleRad, Point2 pivot)
    {
        double cos = Math.Cos(angleRad);
        double sin = Math.Sin(angleRad);
        double tx = pivot.X - cos * pivot.X + sin * pivot.Y;
        double ty = pivot.Y - sin * pivot.X - cos * pivot.Y;
        return new Affine2(cos, sin, -sin, cos, tx, ty);
    }

    private static Affine2 ScaleAtXY(double sx, double sy, Point2 pivot)
    {
        double safeSx = Math.Max(0.05, sx);
        double safeSy = Math.Max(0.05, sy);
        return new Affine2(safeSx, 0.0, 0.0, safeSy, pivot.X * (1.0 - safeSx), pivot.Y * (1.0 - safeSy));
    }
}
