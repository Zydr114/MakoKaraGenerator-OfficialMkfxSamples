using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record CharPopZoomData(
    double StartScale,
    double Overshoot,
    long StaggerUs,
    long EnterDurationUs,
    long ExitDurationUs) : PreparedEffect;

public sealed class CharPopZoom : IPureKaraokeEffect<CharPopZoomData>
{
    public CharPopZoomData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        return new CharPopZoomData(
            Math.Clamp(p.GetNumber("startScale"), 0.10, 0.95),
            Math.Clamp(p.GetNumber("overshoot"), 0.0, 0.35),
            (long)Math.Round(Math.Clamp(p.GetNumber("staggerMs"), 0.0, 120.0) * 1000.0),
            (long)Math.Round(Math.Clamp(p.GetNumber("enterDurationMs"), 100.0, 1200.0) * 1000.0),
            (long)Math.Round(Math.Clamp(p.GetNumber("exitDurationMs"), 100.0, 1200.0) * 1000.0));
    }

    public void Evaluate(in TextFrame frame, CharPopZoomData data, TextOutput output)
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
                EvaluateExit(in frame, load, units, visualCount, minX, xSpan, data, output);
            else
                EvaluateEnter(in frame, load, units, visualCount, minX, xSpan, data, output);
        }
    }

    private static void EvaluateEnter(
        in TextFrame frame,
        TextLineLoad load,
        ImmutableArray<TextClusterGeometrySample> units,
        int visualCount,
        double minX,
        double xSpan,
        CharPopZoomData data,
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

            double t = Math.Clamp(elapsedUs / (double)charUs, 0.0, 1.0);
            double ease = Ease.OutCubic(t);
            double bump = data.Overshoot * Math.Sin(t * Math.PI) * (1.0 - t) * 1.85;
            double scale = Math.Max(0.05, data.StartScale + (1.0 - data.StartScale) * ease + bump);
            double opacity = Math.Clamp(Ease.OutCubic(Math.Clamp(t / 0.68, 0.0, 1.0)), 0.0, 1.0);

            output.MultiplyOpacity(unit.Target, opacity);
            output.AppendTransform(unit.Target, Affine2.ScaleAt(scale, unit.Geometry.AdvanceBounds.Center));
        }
    }

    private static void EvaluateExit(
        in TextFrame frame,
        TextLineLoad load,
        ImmutableArray<TextClusterGeometrySample> units,
        int visualCount,
        double minX,
        double xSpan,
        CharPopZoomData data,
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
        long charUs = Math.Max(50_000L, totalWindowUs - totalStaggerUs);

        var pres = frame.Indexes.Presentations.Get(load.Line.BindingId);
        long hideUs = load.HideTimeUs ?? pres?.HideTimeUs ?? frame.TimeUs;
        long lineElapsedUs = Math.Max(0L, frame.TimeUs - hideUs);

        for (int i = 0; i < units.Length; i++)
        {
            var unit = units[i];
            double normX = Math.Clamp((unit.Geometry.AdvanceBounds.Center.X - minX) / xSpan, 0.0, 1.0);
            long delayUs = (long)Math.Round(normX * totalStaggerUs);
            if (lineElapsedUs <= delayUs)
                continue;

            long uElapsed = lineElapsedUs - delayUs;
            if (uElapsed >= charUs)
            {
                output.MultiplyOpacity(unit.Target, 0.0);
                continue;
            }

            double t = Math.Clamp(uElapsed / (double)charUs, 0.0, 1.0);
            double ease = t * t * t;
            double scale = Math.Max(0.05, 1.0 - (1.0 - data.StartScale) * ease);
            double opacity = Math.Clamp(1.0 - Ease.OutCubic(t), 0.0, 1.0);

            if (opacity <= 0.002)
            {
                output.MultiplyOpacity(unit.Target, 0.0);
                continue;
            }

            output.MultiplyOpacity(unit.Target, opacity);
            output.AppendTransform(unit.Target, Affine2.ScaleAt(scale, unit.Geometry.AdvanceBounds.Center));
        }
    }
}
