using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record RubberHoseSwingData(
    double BendStrength,
    double ShearStrength,
    double HopHeightPx,
    double TiltAngleRad,
    double FallbackBpm,
    double SingingBoost,
    ImmutableArray<long> BeatTimesUs) : PreparedEffect;

/// <summary>
/// 橡皮管摇摆节奏（SDK 2.10 优化版）：
/// 优先响应 audio.rhythm 节拍相位，无音轨时平滑切换 fallbackBpm 节拍器；
/// 通过 Deform.Bend + Deform.Shear 驱动唱响字簇左右弹性弯折摇摆，严格钳制 |k·x| < π 杜绝折叠，
/// 入场前与 ExitReplica 阶段完全透传。
/// </summary>
public sealed class RubberHoseSwing : IPureKaraokeEffect<RubberHoseSwingData>
{
    private const long RampInUs = 200_000;

    public RubberHoseSwingData Declare(DeclareContext source)
    {
        double bendStrength = Math.Clamp(source.Parameters.GetNumber("bendStrength"), 0.0, 0.95);
        double shearStrength = Math.Clamp(source.Parameters.GetNumber("twistAngleDeg") / 35.0, 0.0, 1.0) * 0.28;
        double hopHeightPx = Math.Clamp(source.Parameters.GetNumber("hopHeightPx"), 0.0, 45.0);
        double tiltAngleRad = Math.Clamp(source.Parameters.GetNumber("tiltAngleDeg"), 0.0, 25.0) * (Math.PI / 180.0);
        double fallbackBpm = Math.Clamp(source.Parameters.GetNumber("fallbackBpm"), 60.0, 200.0);
        double singingBoost = Math.Clamp(source.Parameters.GetNumber("singingBoost"), 1.0, 2.0);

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
            shearStrength,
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
        double swingPhase = Math.PI * beatCount;
        double baseSway = Math.Sin(swingPhase);
        double beatHop = Math.Abs(Math.Sin(swingPhase));

        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            if (load.Phase == TextLinePhase.ExitReplica)
                continue;

            if (frame.TimeUs < load.RevealTimeUs)
                continue;

            double lineRamp = SmoothStep(Math.Clamp((frame.TimeUs - load.RevealTimeUs) / (double)RampInUs, 0.0, 1.0));
            if (lineRamp <= 1e-3)
                continue;

            var bindingId = load.Line.BindingId;

            for (int i = 0; i < tokens.Length; i++)
            {
                var token = tokens[i];
                if (token.BindingId != bindingId)
                    continue;

                var geom = FindTokenGeometry(geometries, token.WithRuby);
                if (geom is null || !geom.BaseGeometry.CanTransformIndependently || geom.BaseGeometry.InkBounds is null)
                    continue;

                int visualIndex = ComputeVisualRank(tokens, geometries, i, bindingId);
                double parity = (visualIndex % 2 == 0) ? 1.0 : -1.0;

                Rect2 baseAdvance = geom.BaseGeometry.AdvanceBounds;
                Point2 center = baseAdvance.Center;
                Point2 bottomPivot = new Point2(center.X, Math.Max(center.Y, geom.BaseGeometry.Baseline.Y));

                Rect2 familyBounds = geom.FamilyGeometry.InkBounds is { } ink
                    ? UnionRect(baseAdvance, ink)
                    : baseAdvance;
                double maxAbsX = Math.Max(20.0, Math.Max(Math.Abs(familyBounds.Left - center.X), Math.Abs(familyBounds.Right - center.X)) + 24.0);
                double maxAbsY = Math.Max(20.0, Math.Max(Math.Abs(familyBounds.Top - center.Y), Math.Abs(familyBounds.Bottom - center.Y)) + 24.0);

                // Strictly guarantee |k * x| < pi * 0.45 and 1 - k * y > 0.3 across entire bounds
                double maxSafeK = Math.Min((Math.PI * 0.45) / maxAbsX, 0.70 / maxAbsY);

                double singFactor = 0.75;
                double singLift = 0.0;
                if (token.Performance.IsCurrent && token.Performance.Progress is { } prog)
                {
                    double arch = Math.Sin(Math.Clamp(prog, 0.0, 1.0) * Math.PI);
                    singFactor = 1.0 + (data.SingingBoost - 1.0) * arch;
                    singLift = 11.0 * arch;
                }
                else if (token.Performance.IsSung)
                {
                    singFactor = 0.92;
                }

                double swayVal = baseSway * parity * lineRamp;
                double rawK = swayVal * data.BendStrength * singFactor * maxSafeK;
                double clampedK = Math.Clamp(rawK, -maxSafeK, maxSafeK);
                if (Math.Abs(clampedK) > 1e-6)
                    output.AppendDeformer(token.WithRuby, Deform.Bend(clampedK));

                double shearX = Math.Clamp(swayVal * data.ShearStrength * Math.Min(1.25, singFactor), -0.35, 0.35);
                if (Math.Abs(shearX) > 1e-4)
                    output.AppendDeformer(token.WithRuby, Deform.Shear(shearX, 0.0));

                double hopY = (data.HopHeightPx * beatHop * (token.Performance.IsCurrent ? 1.22 : 0.65) + singLift) * lineRamp;
                double tiltRad = swayVal * data.TiltAngleRad;
                double squashSy = Math.Clamp(1.0 + 0.07 * (beatHop - 0.5) * singFactor * lineRamp, 0.75, 1.30);
                double squashSx = Math.Clamp(1.0 / squashSy, 0.05, 4.0);

                Affine2 swingXf = Affine2.Translation(0.0, -hopY)
                    .Compose(RotationAt(tiltRad, bottomPivot))
                    .Compose(ScaleAtXY(squashSx, squashSy, bottomPivot));
                output.AppendTransform(token.WithRuby, swingXf);
            }
        }
    }

    private static double SmoothStep(double u)
    {
        double c = Math.Clamp(u, 0.0, 1.0);
        return c * c * (3.0 - 2.0 * c);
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
