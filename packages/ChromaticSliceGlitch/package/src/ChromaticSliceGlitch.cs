using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record ChromaticSliceGlitchData(
    double GlitchIntensity,
    double BurstDurationUs,
    double BeatSensitivity,
    ImmutableArray<GraphBindingValue> GlitchTable) : PreparedEffect;

public sealed class ChromaticSliceGlitch : IPureKaraokeEffect<ChromaticSliceGlitchData>
{
    private const int TableSteps = 32;

    public ChromaticSliceGlitchData Declare(DeclareContext source)
    {
        double glitchIntensity = Math.Clamp(source.Parameters.GetNumber("glitchIntensity"), 0.0, 1.0);
        double sliceShiftPx = Math.Clamp(source.Parameters.GetNumber("sliceShiftPx"), 0.0, 40.0);
        double rgbSplitPx = Math.Clamp(source.Parameters.GetNumber("rgbSplitPx"), 0.0, 20.0);
        double bandDensity = Math.Clamp(source.Parameters.GetNumber("bandDensity"), 1.0, 20.0);
        double burstDurationUs = Math.Max(40_000.0, source.Parameters.GetDuration("burstDuration"));
        double beatSensitivity = Math.Clamp(source.Parameters.GetNumber("beatSensitivity"), 0.0, 1.0);

        GraphHandle graph = source.Resources.GetGraph("token-slice-glitch");
        Rect2 canvasBounds = new(0.0, 0.0, source.CanvasSize.X, source.CanvasSize.Y);
        var fitTransform = new GraphTransformValues(
            [new("fit", new GraphTransformValue(Affine2.Identity, canvasBounds))]);

        var tableBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(TableSteps + 1);
        for (int i = 0; i <= TableSteps; i++)
        {
            double level = glitchIntensity * (i / (double)TableSteps);
            var p = new ParameterValues([
                new("glitchIntensity", new ParameterValue.Number(level)),
                new("sliceShiftPx", new ParameterValue.Number(sliceShiftPx)),
                new("rgbSplitPx", new ParameterValue.Number(rgbSplitPx)),
                new("bandDensity", new ParameterValue.Number(bandDensity)),
                new("burstFrequency", new ParameterValue.Number(0.0))
            ]);
            tableBuilder.Add(new GraphBindingValue(graph, p, GraphUniformValues.Empty, fitTransform));
        }

        return new ChromaticSliceGlitchData(
            glitchIntensity,
            burstDurationUs,
            beatSensitivity,
            tableBuilder.MoveToImmutable());
    }

    public void Evaluate(in TextFrame frame, ChromaticSliceGlitchData data, TextOutput output)
    {
        if (data.GlitchIntensity <= 1e-4 || data.GlitchTable.IsEmpty)
            return;

        double beatKick = 0.0;
        if (data.BeatSensitivity > 1e-4)
        {
            var audioSample = frame.Audio.GetAt(frame.TimeUs);
            if (audioSample.Availability == AudioAvailability.Available && audioSample.Values is { } audio)
            {
                double rawPulse = Math.Max(audio.Pulse, audio.BassLevel * 0.75);
                if (rawPulse > 0.45)
                {
                    double norm = Math.Clamp((rawPulse - 0.45) / 0.55, 0.0, 1.0);
                    beatKick = norm * data.BeatSensitivity;
                }
            }
        }

        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            double triggerStrength = 0.0;

            if (token.Performance.TimeRange is { } range)
            {
                long elapsedUs = frame.TimeUs - range.StartUs;
                if (elapsedUs >= 0L && elapsedUs < (long)data.BurstDurationUs)
                {
                    double u = Math.Clamp(elapsedUs / data.BurstDurationUs, 0.0, 1.0);
                    double attack = u < 0.08 ? u / 0.08 : 1.0;
                    double decay = Math.Pow(1.0 - u, 1.6);
                    triggerStrength = Math.Max(triggerStrength, attack * decay);
                }

                if (token.Performance.IsCurrent && beatKick > 0.0)
                {
                    triggerStrength = Math.Max(triggerStrength, beatKick);
                }
            }

            if (triggerStrength <= 0.03)
                continue;

            int bucket = Math.Clamp((int)Math.Round(triggerStrength * TableSteps), 0, TableSteps);
            if (bucket <= 0)
                continue;

            for (int g = 0; g < geometries.Length; g++)
            {
                if (geometries[g].WithRuby != token.WithRuby)
                    continue;

                if (geometries[g].BaseGeometry.CanTransformIndependently)
                {
                    output.BindGraph(token.WithRuby, data.GlitchTable[bucket]);
                }
                break;
            }
        }
    }
}
