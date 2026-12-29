using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record BreezeDriftFadeData(
    double FallDistancePx,
    double WindDriftPx,
    double TiltRad,
    long StaggerUs,
    long EnterDurationUs,
    long ExitDurationUs) : PreparedEffect;

public sealed class BreezeDriftFade : IPureKaraokeEffect<BreezeDriftFadeData>
{
    public BreezeDriftFadeData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        double fallDistancePx = Math.Clamp(p.GetNumber("fallDistancePx"), 10.0, 240.0);
        double windDriftPx = Math.Clamp(p.GetNumber("windDriftPx"), -220.0, 220.0);
        double tiltRad = Math.Clamp(p.GetNumber("tiltDegrees"), 0.0, 45.0) * (Math.PI / 180.0);
        long staggerUs = (long)Math.Round(Math.Clamp(p.GetNumber("staggerMs"), 0.0, 120.0) * 1000.0);
        long enterDurationUs = (long)Math.Round(Math.Clamp(p.GetNumber("enterDurationMs"), 100.0, 1500.0) * 1000.0);
        long exitDurationUs = (long)Math.Round(Math.Clamp(p.GetNumber("exitDurationMs"), 150.0, 2000.0) * 1000.0);

        return new BreezeDriftFadeData(
            fallDistancePx,
            windDriftPx,
            tiltRad,
            staggerUs,
            enterDurationUs,
            exitDurationUs);
    }

    public void Evaluate(in TextFrame frame, BreezeDriftFadeData data, TextOutput output)
    {
        var loads = frame.LineLoads;
        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            var units = frame.Text.Select()
                .InLoad(load.Line.BindingId)
                .WithInk()
                .IndependentOnly()
                .InVisualOrder();

            if (units.Length == 0)
                continue;

            int baseCount = 0;
            double minX = double.MaxValue;
            double maxX = double.MinValue;
            for (int i = 0; i < units.Length; i++)
            {
                double cx = units[i].Geometry.AdvanceBounds.Center.X;
                if (cx < minX) minX = cx;
                if (cx > maxX) maxX = cx;
                if (!units[i].Target.RubyId.HasValue)
                    baseCount++;
            }

            int visualCount = Math.Max(1, baseCount > 0 ? baseCount : units.Length);
            double xSpan = Math.Max(1.0, maxX - minX);

            if (load.Phase == TextLinePhase.ExitReplica)
            {
                EvaluateExit(in frame, load, units, visualCount, minX, xSpan, data, output);
            }
            else
            {
                EvaluateEnter(in frame, load, units, visualCount, minX, xSpan, data, output);
            }
        }
    }

    private static void EvaluateEnter(
        in TextFrame frame,
        TextLineLoad load,
        ImmutableArray<TextClusterGeometrySample> units,
        int visualCount,
        double minX,
        double xSpan,
        BreezeDriftFadeData data,
        TextOutput output)
    {
        long revealUs = load.RevealTimeUs;
        long staggerUs = data.StaggerUs;
        long charUs = data.EnterDurationUs;

        var pres = frame.Indexes.Presentations.Get(load.Line.BindingId);
        long? hideUs = load.HideTimeUs ?? pres?.HideTimeUs;
        if (hideUs is { } hUs && hUs > revealUs)
        {
            long availUs = Math.Max(80_000L, (long)((hUs - revealUs) * 0.72));
            long totalUs = (visualCount - 1) * staggerUs + charUs;
            if (totalUs > availUs && totalUs > 0)
            {
                double ratio = availUs / (double)totalUs;
                staggerUs = (long)Math.Round(staggerUs * ratio);
                charUs = Math.Max(40_000L, (long)Math.Round(charUs * ratio));
            }
        }

        long totalStaggerUs = (visualCount - 1) * staggerUs;
        for (int i = 0; i < units.Length; i++)
        {
            var unit = units[i];
            double normX = Math.Clamp((unit.Geometry.AdvanceBounds.Center.X - minX) / xSpan, 0.0, 1.0);
            long unitStartUs = revealUs + (long)Math.Round(normX * totalStaggerUs);

            if (frame.TimeUs <= unitStartUs)
            {
                output.MultiplyOpacity(unit.Target, 0.0);
                continue;
            }

            long elapsedUs = frame.TimeUs - unitStartUs;
            if (elapsedUs >= charUs)
                continue;

            double rawT = Math.Clamp(elapsedUs / (double)charUs, 0.0, 1.0);
            double ease = Ease.OutCubic(rawT);
            double remain = 1.0 - ease;

            double jitter = frame.Random.GetUnitDouble("breeze_enter", (ulong)(unit.Target.UnitIndex + 1));
            double sway = Math.Sin(rawT * Math.PI) * (jitter - 0.5) * 14.0;
            double dx = -data.WindDriftPx * 0.48 * remain + sway * remain;
            double dy = -data.FallDistancePx * remain;
            double rot = -data.TiltRad * (0.65 + 0.7 * jitter) * remain;
            double scale = Math.Max(0.05, 0.90 + 0.10 * ease);

            output.MultiplyOpacity(unit.Target, Math.Clamp(ease, 0.0, 1.0));
            Point2 pivot = unit.Geometry.AdvanceBounds.Center;
            output.AppendTransform(unit.Target, ComposePivotTransform(pivot, dx, dy, scale, rot));
        }
    }

    private static void EvaluateExit(
        in TextFrame frame,
        TextLineLoad load,
        ImmutableArray<TextClusterGeometrySample> units,
        int visualCount,
        double minX,
        double xSpan,
        BreezeDriftFadeData data,
        TextOutput output)
    {
        long maxWindowUs = load.ExitDurationUs > 0L ? load.ExitDurationUs : data.ExitDurationUs;
        long totalWindowUs = Math.Min(data.ExitDurationUs, maxWindowUs);
        if (totalWindowUs <= 0L)
        {
            for (int i = 0; i < units.Length; i++)
                output.MultiplyOpacity(units[i].Target, 0.0);
            return;
        }

        long staggerUs = Math.Min(data.StaggerUs, totalWindowUs / Math.Max(1, visualCount + 1));
        long totalStaggerUs = (visualCount - 1) * staggerUs;
        long charUs = Math.Max(60_000L, totalWindowUs - totalStaggerUs);

        var pres = frame.Indexes.Presentations.Get(load.Line.BindingId);
        long hideUs = load.HideTimeUs ?? pres?.HideTimeUs ?? frame.TimeUs;
        long lineElapsedUs = Math.Max(0L, frame.TimeUs - hideUs);

        for (int i = 0; i < units.Length; i++)
        {
            var unit = units[i];
            double normX = Math.Clamp((unit.Geometry.AdvanceBounds.Center.X - minX) / xSpan, 0.0, 1.0);
            long unitDelayUs = (long)Math.Round(normX * totalStaggerUs);
            if (lineElapsedUs <= unitDelayUs)
                continue;

            long uElapsed = lineElapsedUs - unitDelayUs;
            if (uElapsed >= charUs)
            {
                output.MultiplyOpacity(unit.Target, 0.0);
                continue;
            }

            double rawT = Math.Clamp(uElapsed / (double)charUs, 0.0, 1.0);
            double motion = Ease.InQuad(rawT);
            double fade = 1.0 - Ease.OutCubic(rawT);

            if (fade <= 0.002)
            {
                output.MultiplyOpacity(unit.Target, 0.0);
                continue;
            }

            double jitterA = frame.Random.GetUnitDouble("breeze_exit_a", (ulong)(unit.Target.UnitIndex + 1));
            double jitterB = frame.Random.GetUnitDouble("breeze_exit_b", (ulong)(unit.Target.UnitIndex + 1));

            double dx = data.WindDriftPx * (0.75 + 0.50 * jitterA) * motion + Math.Sin(rawT * Math.PI * 1.5 + jitterB * 3.14) * 10.0 * rawT;
            double dy = -data.FallDistancePx * (0.65 + 0.55 * jitterB) * motion;
            double rotSign = jitterA >= 0.5 ? 1.0 : -1.0;
            double rot = rotSign * data.TiltRad * (0.7 + 0.6 * jitterB) * motion;
            double scale = Math.Max(0.05, 1.0 - 0.14 * motion);

            output.MultiplyOpacity(unit.Target, Math.Clamp(fade, 0.0, 1.0));
            Point2 pivot = unit.Geometry.AdvanceBounds.Center;
            output.AppendTransform(unit.Target, ComposePivotTransform(pivot, dx, dy, scale, rot));
        }
    }

    private static Affine2 ComposePivotTransform(Point2 pivot, double tx, double ty, double scale, double rotRad)
    {
        double s = Math.Max(0.05, scale);
        double cos = Math.Cos(rotRad);
        double sin = Math.Sin(rotRad);
        double a = s * cos;
        double b = s * sin;
        double c = -s * sin;
        double d = s * cos;
        double finalTx = pivot.X + tx - (a * pivot.X + c * pivot.Y);
        double finalTy = pivot.Y + ty - (b * pivot.X + d * pivot.Y);
        return new Affine2(a, b, c, d, finalTx, finalTy);
    }
}
