using System;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record AnalogGrainNoiseData(
    GraphBindingValue GraphBinding) : PreparedEffect;

public sealed class AnalogGrainNoise : IPureKaraokeEffect<AnalogGrainNoiseData>
{
    public AnalogGrainNoiseData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        string mode = p.GetEnum("noiseMode");
        int modeIndex = mode switch
        {
            "mono" => 0,
            "static" => 2,
            _ => 1,
        };

        double strength = Math.Clamp(p.GetNumber("strength"), 0.0, 1.0);
        double grainSize = Math.Clamp(p.GetNumber("grainSize"), 0.8, 6.0);
        double chromaAmount = Math.Clamp(p.GetNumber("chromaAmount"), 0.0, 1.0);
        double stepFps = Math.Clamp(p.GetNumber("stepFps"), 2.0, 30.0);

        GraphHandle graph = source.Resources.GetGraph("analog-grain-noise-graph");
        var paramValues = new ParameterValues([
            new("strength", new ParameterValue.Number(strength)),
            new("grainSize", new ParameterValue.Number(grainSize)),
            new("chromaAmount", new ParameterValue.Number(chromaAmount)),
            new("stepFps", new ParameterValue.Number(stepFps)),
        ]);
        var uniforms = new GraphUniformValues([
            new(("noise", "modeIndex"), UniformValue.Int(modeIndex)),
        ]);

        return new AnalogGrainNoiseData(
            new GraphBindingValue(graph, paramValues, uniforms, GraphTransformValues.Empty));
    }

    public void Evaluate(in TextFrame frame, AnalogGrainNoiseData data, TextOutput output)
    {
        var loads = frame.LineLoads;
        for (int i = 0; i < loads.Length; i++)
        {
            output.BindGraph(loads[i].Target, data.GraphBinding);
        }
    }
}
