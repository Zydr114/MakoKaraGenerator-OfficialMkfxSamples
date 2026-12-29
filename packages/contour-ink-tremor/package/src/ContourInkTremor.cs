using System;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record ContourInkTremorData(
    double TremorAmpPx,
    double DensityGain,
    double TremorHz,
    double LiftPx,
    bool SyncRuby) : PreparedEffect;

public sealed class ContourInkTremor : IPureKaraokeEffect<ContourInkTremorData>
{
    public ContourInkTremorData Declare(DeclareContext source)
    {
        double tremorAmpPx = Math.Clamp(source.Parameters.GetNumber("tremorAmpPx"), 0.0, 12.0);
        double densityGain = Math.Clamp(source.Parameters.GetNumber("densityGain"), 1.0, 3.0);
        double tremorHz = Math.Clamp(source.Parameters.GetNumber("tremorHz"), 8.0, 60.0);
        double liftPx = Math.Clamp(source.Parameters.GetNumber("liftPx"), 0.0, 16.0);
        bool syncRuby = source.Parameters.GetBoolean("syncRuby");

        return new ContourInkTremorData(tremorAmpPx, densityGain, tremorHz, liftPx, syncRuby);
    }

    public void Evaluate(in TextFrame frame, ContourInkTremorData data, TextOutput output)
    {
        if (data.TremorAmpPx <= 1e-4 && data.LiftPx <= 1e-4)
            return;

        double timeSec = frame.TimeUs * 1e-6;
        double omega = data.TremorHz * Math.PI * 2.0;
        var loads = frame.LineLoads;

        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            if (load.Phase == TextLinePhase.ExitReplica)
                continue;
            if (frame.TimeUs < load.RevealTimeUs)
                continue;

            var units = data.SyncRuby
                ? frame.Text.Select().InLoad(load.Line.BindingId).WithInk().IndependentOnly().InVisualOrder()
                : frame.Text.Select().InLoad(load.Line.BindingId).BaseOnly().WithInk().IndependentOnly().InVisualOrder();

            for (int u = 0; u < units.Length; u++)
            {
                var unit = units[u];
                if (!unit.Geometry.CanTransformIndependently)
                    continue;

                if (!frame.Shapes.TryGetOutline(unit, out var outline) || outline is null || outline.TotalLength <= 0.0)
                    continue;

                var sweep = frame.Sweep.Get(unit.Target);
                if (!sweep.IsAvailable)
                    continue;

                // Query real intersection between sweep frontier and glyph ink (holes yield 0 spans)
                var spans = sweep.GetInkSpans(unit);
                if (spans.Length == 0)
                    continue;

                double outlineH = Math.Max(4.0, outline.Bounds.Height);
                double inkLen = 0.0;
                for (int s = 0; s < spans.Length; s++)
                {
                    double dySpan = spans[s].End.Y - spans[s].Start.Y;
                    double dxSpan = spans[s].End.X - spans[s].Start.X;
                    inkLen += Math.Sqrt(dxSpan * dxSpan + dySpan * dySpan);
                }
                double inkCoverage = Math.Clamp(inkLen / outlineH, 0.05, 1.0);

                // Multi-stroke intersections amplify tremor cleanly while single-stroke stays delicate
                double multiBoost = spans.Length >= 2
                    ? (0.72 + 0.28 * Math.Min(4, spans.Length)) * (data.DensityGain / 1.5)
                    : 0.34;
                double densityWeight = Math.Clamp(multiBoost * (0.55 + 0.45 * inkCoverage), 0.15, 2.2);

                double unitSeed = frame.Random.GetUnitDouble("inkTremorSeed", (ulong)(u * 131 + l * 17 + 7));
                double phase = timeSec * omega + unitSeed * Math.PI * 2.0;

                double dx = data.TremorAmpPx * densityWeight * Math.Sin(phase);
                double dy = -data.LiftPx * Math.Min(1.25, densityWeight)
                    + data.TremorAmpPx * 0.72 * densityWeight * Math.Cos(phase * 1.37 + 0.9);
                double rotRad = (data.TremorAmpPx * 0.008) * densityWeight * Math.Sin(phase * 0.83);

                if (Math.Abs(dx) < 1e-4 && Math.Abs(dy) < 1e-4 && Math.Abs(rotRad) < 1e-5)
                    continue;

                Point2 pivot = unit.Geometry.AdvanceBounds.Center;
                double cos = Math.Cos(rotRad);
                double sin = Math.Sin(rotRad);
                double tx = pivot.X + dx - (cos * pivot.X - sin * pivot.Y);
                double ty = pivot.Y + dy - (sin * pivot.X + cos * pivot.Y);

                output.AppendTransform(unit.Target, new Affine2(cos, sin, -sin, cos, tx, ty));
            }
        }
    }
}
