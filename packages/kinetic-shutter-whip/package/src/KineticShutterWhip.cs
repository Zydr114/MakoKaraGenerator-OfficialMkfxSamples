using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record KineticShutterWhipData(
    double WhipDistancePx,
    long EnterDurationUs,
    double KickPx,
    double ShearAmount,
    double SpeedLineOpacity,
    ColorRgba SpeedLineColor) : PreparedEffect;

public sealed class KineticShutterWhip : IPureKaraokeEffect<KineticShutterWhipData>, IPureVisualEffect<KineticShutterWhipData>
{
    private const double DecayRate = 6.5;
    private const long BrakeDurationUs = 110_000L;
    private const double ExitWhipRatio = 0.56;
    private static readonly OutputId SpeedLinesOutput = new("speedlines");

    public KineticShutterWhipData Declare(DeclareContext source)
    {
        double whipDistancePx = source.Parameters.GetNumber("whipDistancePx");
        long enterDurationUs = Math.Max(50_000L, (long)Math.Round(source.Parameters.GetNumber("enterDurationMs") * 1000.0));
        double kickPx = source.Parameters.GetNumber("kickPx");
        double shearAmount = Math.Clamp(source.Parameters.GetNumber("shearAmount"), 0.0, 0.65);
        double speedLineOpacity = Math.Clamp(source.Parameters.GetNumber("speedLineOpacity"), 0.0, 1.0);
        ColorRgba speedLineColor = source.Parameters.GetColor("speedLineColor");

        return new KineticShutterWhipData(
            whipDistancePx,
            enterDurationUs,
            kickPx,
            shearAmount,
            speedLineOpacity,
            speedLineColor)
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(SpeedLinesOutput, VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
            ],
        };
    }

    private static double ExpDecayRemaining(double u)
    {
        double denom = 1.0 - Math.Exp(-DecayRate);
        return Math.Clamp((Math.Exp(-DecayRate * u) - Math.Exp(-DecayRate)) / denom, 0.0, 1.0);
    }

    private static double ExpDecayVelocityNorm(double u)
    {
        return Math.Clamp(Math.Exp(-DecayRate * u), 0.0, 1.0);
    }

    private static double ComputeBrakeOvershoot(long enterElapsed, long enterDurationUs)
    {
        long brakeStart = (long)Math.Round(enterDurationUs * 0.65);
        long totalWindow = enterDurationUs + BrakeDurationUs - brakeStart;
        if (enterElapsed <= brakeStart || enterElapsed >= enterDurationUs + BrakeDurationUs || totalWindow <= 0L)
            return 0.0;

        double k = Math.Clamp((enterElapsed - brakeStart) / (double)totalWindow, 0.0, 1.0);
        return Math.Sin(k * Math.PI * 2.0) * Math.Exp(-3.2 * k);
    }

    public void Evaluate(in TextFrame frame, KineticShutterWhipData data, TextOutput output)
    {
        var loads = frame.LineLoads;
        var tokens = frame.Presentations.TokensInBinding;

        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            GeometrySample? lineGeom = frame.GeometryIndex.Get(load.Target);
            double pivotY = lineGeom?.AdvanceBounds.Center.Y ?? 360.0;

            double tx = 0.0;
            double shear = 0.0;

            if (load.Phase == TextLinePhase.ExitReplica)
            {
                double exitP = Math.Clamp(load.ExitProgress, 0.0, 1.0);
                double w = Math.Clamp(exitP / ExitWhipRatio, 0.0, 1.0);
                double accel = 0.32 * w + 0.68 * w * w;
                double velNorm = w < 1.0 ? Math.Clamp(0.32 + 1.36 * w, 0.0, 1.2) : 0.0;

                // Entrance sweeps right (-whip -> 0); exit whips swiftly left (0 -> -whip, opposite velocity).
                tx = -data.WhipDistancePx * accel;
                shear = data.ShearAmount * velNorm;

                if (Math.Abs(tx) > 1e-4 || Math.Abs(shear) > 1e-4)
                {
                    shear = Math.Clamp(shear, -0.65, 0.65);
                    output.AppendTransform(load.Target, new Affine2(1.0, 0.0, shear, 1.0, tx - shear * pivotY, 0.0));
                }

                double exitAlpha = w < 0.30
                    ? 1.0
                    : Math.Clamp(1.0 - (w - 0.30) / 0.62, 0.0, 1.0);

                for (int i = 0; i < tokens.Length; i++)
                {
                    if (tokens[i].BindingId == load.Line.BindingId)
                        output.MultiplyOpacity(tokens[i].WithRuby, exitAlpha);
                }
                continue;
            }

            long enterElapsed = frame.TimeUs - load.RevealTimeUs;
            if (enterElapsed < 0L)
            {
                for (int i = 0; i < tokens.Length; i++)
                {
                    if (tokens[i].BindingId == load.Line.BindingId)
                        output.MultiplyOpacity(tokens[i].WithRuby, 0.0);
                }
                continue;
            }

            // Strictly skip all transforms/opacity after entrance + brake recoil -> 100% pass-through during singing dwell!
            if (enterElapsed >= data.EnterDurationUs + BrakeDurationUs)
                continue;

            double enterAlpha = 1.0;
            if (enterElapsed < data.EnterDurationUs)
            {
                double u = Math.Clamp(enterElapsed / (double)data.EnterDurationUs, 0.0, 1.0);
                double rem = ExpDecayRemaining(u);
                double velNorm = ExpDecayVelocityNorm(u);

                tx = -data.WhipDistancePx * rem;
                shear = -data.ShearAmount * velNorm;
                enterAlpha = Math.Clamp(u / 0.18, 0.0, 1.0);
            }

            double brake = ComputeBrakeOvershoot(enterElapsed, data.EnterDurationUs);
            if (Math.Abs(brake) > 1e-4 && data.KickPx > 1e-4)
            {
                tx += data.KickPx * brake;
                shear += 0.12 * data.ShearAmount * brake;
            }

            if (Math.Abs(tx) > 1e-4 || Math.Abs(shear) > 1e-4)
            {
                shear = Math.Clamp(shear, -0.65, 0.65);
                output.AppendTransform(load.Target, new Affine2(1.0, 0.0, shear, 1.0, tx - shear * pivotY, 0.0));
            }

            if (enterAlpha < 0.9999)
            {
                for (int i = 0; i < tokens.Length; i++)
                {
                    if (tokens[i].BindingId == load.Line.BindingId)
                        output.MultiplyOpacity(tokens[i].WithRuby, enterAlpha);
                }
            }
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, KineticShutterWhipData data, VisualOutput output)
    {
        var segments = ImmutableArray.CreateBuilder<Segment>();

        if (data.SpeedLineOpacity > 0.01)
        {
            var lines = frame.FinalGeometry.Lines;

            for (int l = 0; l < lines.Length; l++)
            {
                var line = lines[l];
                SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(line.Target.BindingId);
                if (pres is null)
                    continue;

                double velNorm = 0.0;
                double dirSign = 1.0;

                if (pres.HideTimeUs is { } hideUs && frame.TimeUs >= hideUs)
                {
                    long exitWhipUs = (long)Math.Round(560_000.0 * ExitWhipRatio);
                    long elapsedExit = frame.TimeUs - hideUs;
                    if (elapsedExit < exitWhipUs)
                    {
                        double w = Math.Clamp(elapsedExit / (double)exitWhipUs, 0.0, 1.0);
                        velNorm = Math.Clamp(0.32 + 1.36 * w, 0.0, 1.0) * (1.0 - Math.Clamp((w - 0.55) / 0.45, 0.0, 1.0));
                        dirSign = -1.0;
                    }
                }
                else
                {
                    long enterElapsed = frame.TimeUs - pres.RevealTimeUs;
                    if (enterElapsed >= 0L && enterElapsed < data.EnterDurationUs)
                    {
                        double u = Math.Clamp(enterElapsed / (double)data.EnterDurationUs, 0.0, 1.0);
                        velNorm = ExpDecayVelocityNorm(u);
                        dirSign = 1.0;
                    }
                }

                if (velNorm <= 0.04)
                    continue;

                Rect2 localBounds = line.BaseGeometry.InkBounds ?? line.BaseGeometry.AdvanceBounds;
                if (localBounds.Width <= 0.0 || localBounds.Height <= 0.0)
                    continue;

                Rect2 worldBounds = line.BaseGeometry.ProjectBounds(localBounds);
                double top = worldBounds.Top - 16.0;
                double height = Math.Max(24.0, worldBounds.Height + 32.0);
                double spanWidth = Math.Max(120.0, worldBounds.Width);

                const int lineCount = 12;
                ulong seedBase = (ulong)l * 64UL;
                for (int s = 0; s < lineCount; s++)
                {
                    double ry = frame.Random.GetUnitDouble("shutter_y", seedBase + (ulong)s);
                    double rx = frame.Random.GetUnitDouble("shutter_x", seedBase + (ulong)s);
                    double rl = frame.Random.GetUnitDouble("shutter_l", seedBase + (ulong)s);

                    double y = top + ry * height;
                    double streakLen = (90.0 + 260.0 * rl) * (0.35 + 0.65 * velNorm);
                    double anchorX = worldBounds.Left + rx * spanWidth - dirSign * streakLen * 0.35;
                    double x0 = anchorX;
                    double x1 = anchorX + dirSign * streakLen;
                    double width = 1.2 + 2.2 * rl * velNorm;
                    double alpha = Math.Clamp(data.SpeedLineOpacity * data.SpeedLineColor.Alpha * velNorm * (0.45 + 0.55 * rl), 0.0, 1.0);
                    if (alpha <= 0.01)
                        continue;

                    ColorRgba col = new(data.SpeedLineColor.Red, data.SpeedLineColor.Green, data.SpeedLineColor.Blue, alpha);
                    segments.Add(new Segment(new Point2(x0, y), new Point2(x1, y), width, col));
                }
            }
        }

        output.DrawSegments(
            SpeedLinesOutput,
            segments.Count == 0 ? ImmutableArray<Segment>.Empty : segments.ToImmutable(),
            OverlayLayer.BehindText);
    }
}
