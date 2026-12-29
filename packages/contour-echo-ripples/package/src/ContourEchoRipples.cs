using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record ContourEchoRipplesData(
    double RippleRadiusPx,
    double RingDensity,
    ColorRgba RippleColor,
    ColorRgba AccentColor,
    double SweepSensitivity,
    GraphResource EchoGraph,
    FloatSlot ContourBoostSlot,
    FloatSlot SweepImpulseSlot,
    FloatSlot RipplePhaseSlot,
    GlowValue RimGlow) : PreparedEffect;

public sealed class ContourEchoRipples : IPureKaraokeEffect<ContourEchoRipplesData>
{
    public ContourEchoRipplesData Declare(DeclareContext source)
    {
        double rippleRadiusPx = Math.Clamp(source.Parameters.GetNumber("rippleRadiusPx"), 8.0, 30.0);
        double ringDensity = Math.Clamp(source.Parameters.GetNumber("ringDensity"), 2.0, 8.0);
        ColorRgba rippleColor = source.Parameters.GetColor("rippleColor");
        ColorRgba accentColor = source.Parameters.GetColor("accentColor");
        double sweepSensitivity = Math.Clamp(source.Parameters.GetNumber("sweepSensitivity"), 0.2, 2.5);

        ParameterValues graphParams = new([
            new("rippleRadiusPx", new ParameterValue.Number(rippleRadiusPx)),
            new("ringDensity", new ParameterValue.Number(ringDensity)),
            new("rippleColor", new ParameterValue.Color(rippleColor)),
            new("accentColor", new ParameterValue.Color(accentColor)),
            new("sweepSensitivity", new ParameterValue.Number(sweepSensitivity)),
        ]);

        GraphResource echoGraph = source.Resources.Graph("contour-echo-graph", graphParams);
        FloatSlot contourBoostSlot = echoGraph.Float("ripples", "contourBoost");
        FloatSlot sweepImpulseSlot = echoGraph.Float("ripples", "sweepImpulse");
        FloatSlot ripplePhaseSlot = echoGraph.Float("ripples", "ripplePhase");

        GlowValue rimGlow = new(rippleColor, Math.Clamp(0.45 * rippleColor.Alpha, 0.0, 0.65), 6.0, spreadPx: 0.5);

        return new ContourEchoRipplesData(
            rippleRadiusPx,
            ringDensity,
            rippleColor,
            accentColor,
            sweepSensitivity,
            echoGraph,
            contourBoostSlot,
            sweepImpulseSlot,
            ripplePhaseSlot,
            rimGlow);
    }

    public void Evaluate(in TextFrame frame, ContourEchoRipplesData data, TextOutput output)
    {
        var loads = frame.LineLoads;
        if (loads.Length == 0)
            return;

        var tokens = frame.Presentations.TokensInBinding;
        double timeSec = frame.TimeUs / 1_000_000.0;

        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            BindingId bindingId = load.Line.BindingId;

            double lineWeight = load.Phase == TextLinePhase.ExitReplica
                ? Math.Clamp(1.0 - load.ExitProgress, 0.0, 1.0)
                : 1.0;
            if (lineWeight <= 0.01)
                continue;

            var units = frame.Text.Select().InLoad(bindingId).IndependentOnly().InVisualOrder();
            double totalOutlineLen = 0.0;
            int validUnitCount = 0;
            int totalInkSpans = 0;
            int activeSpanUnits = 0;

            for (int u = 0; u < units.Length; u++)
            {
                var unit = units[u];
                if (!unit.Geometry.CanTransformIndependently)
                    continue;
                if (!frame.Shapes.TryGetOutline(unit, out var outline) || outline.TotalLength <= 0.0)
                    continue;

                validUnitCount++;
                totalOutlineLen += outline.TotalLength;

                var sweep = frame.Sweep.Get(unit.Target);
                if (sweep.IsAvailable)
                {
                    var spans = sweep.GetInkSpans(unit);
                    if (spans.Length > 0)
                    {
                        totalInkSpans += spans.Length;
                        activeSpanUnits++;
                    }
                }
            }

            if (validUnitCount == 0)
                continue;

            double avgOutlineLen = totalOutlineLen / validUnitCount;
            double contourBoost = Math.Clamp((avgOutlineLen / 220.0) * 0.65 + 0.30, 0.25, 1.40);
            double spanDensity = activeSpanUnits > 0 ? totalInkSpans / (double)activeSpanUnits : 0.0;

            double currentProgBoost = 0.0;
            for (int i = 0; i < tokens.Length; i++)
            {
                var token = tokens[i];
                if (token.BindingId != bindingId)
                    continue;

                if (token.Performance.IsCurrent && token.Performance.Progress is { } prog)
                {
                    double env = Math.Sin(Math.Clamp(prog, 0.0, 1.0) * Math.PI);
                    currentProgBoost = Math.Max(currentProgBoost, env);
                    double glowW = Math.Clamp(env * (0.45 + 0.35 * Math.Min(1.0, spanDensity * 0.5)) * data.SweepSensitivity * 0.65, 0.0, 1.0);
                    if (glowW > 0.02)
                        output.AddGlow(token.WithRuby, TextState.Sung, data.RimGlow, glowW);
                }
            }

            double sweepImpulse = Math.Clamp((spanDensity * 0.42 + currentProgBoost * 0.65) * data.SweepSensitivity, 0.0, 1.5);
            double ripplePhase = (timeSec * 0.72 * data.SweepSensitivity) % 100.0;

            var handle = output.AppendGraph(load.Target, data.EchoGraph, lineWeight);
            handle.Set(data.ContourBoostSlot, contourBoost);
            handle.Set(data.SweepImpulseSlot, sweepImpulse);
            handle.Set(data.RipplePhaseSlot, ripplePhase);
        }
    }
}
