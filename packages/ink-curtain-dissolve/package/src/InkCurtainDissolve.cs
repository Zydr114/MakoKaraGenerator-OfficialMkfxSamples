using System;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record InkCurtainDissolveData(
    double EnterDurationMs,
    long ExitDurationUs,
    double NoiseScale,
    double EdgeSoftness,
    double DriftPx,
    ColorRgba WispColor,
    GraphResource CurtainGraph,
    FloatSlot RevealEdgeSlot,
    FloatSlot ExitEdgeSlot,
    FloatSlot NoiseScaleSlot,
    FloatSlot EdgeSoftnessSlot,
    FloatSlot DriftPxSlot,
    ColorSlot WispColorSlot) : PreparedEffect;

public sealed class InkCurtainDissolve : IPureKaraokeEffect<InkCurtainDissolveData>
{
    public InkCurtainDissolveData Declare(DeclareContext source)
    {
        double enterDurationMs = Math.Clamp(source.Parameters.GetNumber("enterDurationMs"), 150.0, 2000.0);
        long exitDurationUs = Math.Clamp((long)Math.Round(source.Parameters.GetNumber("exitDurationMs") * 1000.0), 200_000L, 1_100_000L);
        double noiseScale = source.Parameters.GetNumber("noiseScale");
        double edgeSoftness = source.Parameters.GetNumber("edgeSoftness");
        double driftPx = source.Parameters.GetNumber("driftPx");
        ColorRgba wispColor = source.Parameters.GetColor("wispColor");

        GraphResource graph = source.Resources.Graph("ink-curtain");
        return new InkCurtainDissolveData(
            enterDurationMs,
            exitDurationUs,
            noiseScale,
            edgeSoftness,
            driftPx,
            wispColor,
            graph,
            graph.Float("curtain", "revealEdge"),
            graph.Float("curtain", "exitEdge"),
            graph.Float("curtain", "noiseScale"),
            graph.Float("curtain", "edgeSoftness"),
            graph.Float("curtain", "driftPx"),
            graph.Color("curtain", "wispColor"));
    }

    public void Evaluate(in TextFrame frame, InkCurtainDissolveData data, TextOutput output)
    {
        var loads = frame.LineLoads;
        for (int i = 0; i < loads.Length; i++)
        {
            var load = loads[i];
            if (load.Phase == TextLinePhase.ExitReplica)
            {
                long hideUs = load.HideTimeUs ?? frame.Indexes.Presentations.Get(load.Line.BindingId)?.HideTimeUs ?? frame.TimeUs;
                long availExitUs = Math.Clamp(Math.Min(load.ExitDurationUs, data.ExitDurationUs), 200_000L, 1_100_000L);
                double exitU = Animation.Progress(frame.TimeUs, hideUs, hideUs + availExitUs);
                double exitEdge = Math.Clamp(Math.Pow(exitU, 1.15), 0.0, 1.0);

                var handle = output.AppendGraph(load.Target, data.CurtainGraph, 1.0);
                handle.Set(data.RevealEdgeSlot, 1.0);
                handle.Set(data.ExitEdgeSlot, exitEdge);
                handle.Set(data.NoiseScaleSlot, data.NoiseScale);
                handle.Set(data.EdgeSoftnessSlot, data.EdgeSoftness);
                handle.Set(data.DriftPxSlot, data.DriftPx);
                handle.Set(data.WispColorSlot, data.WispColor);
                continue;
            }

            double enterU = Animation.Enter(frame.TimeUs, load.RevealTimeUs, data.EnterDurationMs);
            if (enterU < 1.0)
            {
                double revealEdge = Math.Clamp(Ease.OutCubic(enterU), 0.0, 1.0);
                var handle = output.AppendGraph(load.Target, data.CurtainGraph, 1.0);
                handle.Set(data.RevealEdgeSlot, revealEdge);
                handle.Set(data.ExitEdgeSlot, 0.0);
                handle.Set(data.NoiseScaleSlot, data.NoiseScale);
                handle.Set(data.EdgeSoftnessSlot, data.EdgeSoftness);
                handle.Set(data.DriftPxSlot, data.DriftPx);
                handle.Set(data.WispColorSlot, data.WispColor);
            }
        }
    }
}
