using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record GeometricMaskWipeData(
    long EnterDurationUs,
    long ExitDurationUs,
    bool ReverseExit,
    ImmutableArray<GraphBindingValue> EnterTable,
    ImmutableArray<GraphBindingValue> ExitTable) : PreparedEffect;

public sealed class GeometricMaskWipe : IPureKaraokeEffect<GeometricMaskWipeData>
{
    private const int TableSteps = 48;

    public GeometricMaskWipeData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        string maskShape = p.GetEnum("maskShape");
        int shapeMode = maskShape switch
        {
            "split" => 1,
            "diamond" => 2,
            "ellipse" => 3,
            _ => 0,
        };
        double angleRad = Math.Clamp(p.GetNumber("angleDeg"), 0.0, 360.0) * (Math.PI / 180.0);
        double feather = Math.Clamp(p.GetNumber("feather"), 0.01, 0.45);
        bool reverseExit = p.GetBoolean("reverseExit");
        long enterDurationUs = (long)Math.Round(Math.Clamp(p.GetNumber("enterDurationMs"), 120.0, 1500.0) * 1000.0);
        long exitDurationUs = (long)Math.Round(Math.Clamp(p.GetNumber("exitDurationMs"), 120.0, 1500.0) * 1000.0);

        GraphHandle graph = source.Resources.GetGraph("geometric-wipe");
        Rect2 canvasBounds = new(0.0, 0.0, source.CanvasSize.X, source.CanvasSize.Y);
        var fitTransform = new GraphTransformValues(
            [new("fit", new GraphTransformValue(Affine2.Identity, canvasBounds))]);

        var enterBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(TableSteps + 1);
        var exitBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(TableSteps + 1);

        for (int i = 0; i <= TableSteps; i++)
        {
            double t = i / (double)TableSteps;
            var enterUniforms = new GraphUniformValues([
                new(("wipe", "shapeMode"), UniformValue.Int(shapeMode)),
                new(("wipe", "angleRad"), UniformValue.Float(angleRad)),
                new(("wipe", "feather"), UniformValue.Float(feather)),
                new(("wipe", "progress"), UniformValue.Float(t)),
                new(("wipe", "invert"), UniformValue.Float(0.0)),
            ]);
            enterBuilder.Add(new GraphBindingValue(graph, ParameterValues.Empty, enterUniforms, fitTransform));

            double exitProgress = reverseExit ? (1.0 - t) : t;
            double exitInvert = reverseExit ? 0.0 : 1.0;
            var exitUniforms = new GraphUniformValues([
                new(("wipe", "shapeMode"), UniformValue.Int(shapeMode)),
                new(("wipe", "angleRad"), UniformValue.Float(angleRad)),
                new(("wipe", "feather"), UniformValue.Float(feather)),
                new(("wipe", "progress"), UniformValue.Float(exitProgress)),
                new(("wipe", "invert"), UniformValue.Float(exitInvert)),
            ]);
            exitBuilder.Add(new GraphBindingValue(graph, ParameterValues.Empty, exitUniforms, fitTransform));
        }

        return new GeometricMaskWipeData(
            enterDurationUs,
            exitDurationUs,
            reverseExit,
            enterBuilder.MoveToImmutable(),
            exitBuilder.MoveToImmutable());
    }

    public void Evaluate(in TextFrame frame, GeometricMaskWipeData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        if (tokens.Length == 0)
            return;

        var loads = frame.LineLoads;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            var load = FindLineLoad(loads, token.BindingId);
            if (load is null)
                continue;

            var pres = frame.Indexes.Presentations.Get(token.BindingId);

            if (load.Phase == TextLinePhase.ExitReplica)
            {
                long maxWindowUs = load.ExitDurationUs > 0L ? load.ExitDurationUs : data.ExitDurationUs;
                long effExitUs = Math.Min(data.ExitDurationUs, maxWindowUs);
                if (effExitUs <= 0L)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                long hideUs = load.HideTimeUs ?? pres?.HideTimeUs ?? frame.TimeUs;
                long elapsedUs = Math.Max(0L, frame.TimeUs - hideUs);
                if (elapsedUs >= effExitUs)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                double t = Math.Clamp(elapsedUs / (double)effExitUs, 0.0, 1.0);
                double ease = Ease.OutCubic(t);
                int bucket = Math.Clamp((int)Math.Round(ease * TableSteps), 0, TableSteps);
                output.BindGraph(token.WithRuby, data.ExitTable[bucket]);
                continue;
            }

            long revealUs = load.RevealTimeUs;
            long effEnterUs = data.EnterDurationUs;
            long? lineHideUs = load.HideTimeUs ?? pres?.HideTimeUs;
            if (lineHideUs is { } hUs && hUs > revealUs)
                effEnterUs = Math.Min(effEnterUs, hUs - revealUs);

            if (effEnterUs <= 0L)
                continue;

            long enterElapsed = frame.TimeUs - revealUs;
            if (enterElapsed <= 0L)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            if (enterElapsed >= effEnterUs)
                continue;

            double enterT = Math.Clamp(enterElapsed / (double)effEnterUs, 0.0, 1.0);
            double enterEase = Ease.OutCubic(enterT);
            int enterBucket = Math.Clamp((int)Math.Round(enterEase * TableSteps), 0, TableSteps);
            output.BindGraph(token.WithRuby, data.EnterTable[enterBucket]);
        }
    }

    private static TextLineLoad? FindLineLoad(ImmutableArray<TextLineLoad> loads, BindingId bindingId)
    {
        for (int i = 0; i < loads.Length; i++)
        {
            if (loads[i].Line.BindingId == bindingId)
                return loads[i];
        }
        return null;
    }
}
