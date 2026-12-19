using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record InkCurrentTransitionData(
    bool EnterEnabled,
    long EnterDurationUs,
    long ExitDurationUs,
    double StaggerRatio,
    CurveValue MotionCurve,
    ImmutableArray<GraphBindingValue> EnterGraphTable,
    ImmutableArray<GraphBindingValue> ExitGraphTable,
    ImmutableDictionary<LineId, int> LineSeedLanes,
    ImmutableDictionary<LineId, long> LineStarts,
    ImmutableDictionary<TokenId, double> TokenOffsets) : PreparedEffect;

public sealed class InkCurrentTransition : IPureKaraokeEffect<InkCurrentTransitionData>
{
    private const int GraphSteps = 64;
    private const int SeedLanes = 4;

    public InkCurrentTransitionData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        bool enterEnabled = p.GetBoolean("enterEnabled");
        long enterDurationUs = Math.Clamp(p.GetDuration("enterDuration"), 120_000L, 1_800_000L);
        long exitDurationUs = Math.Clamp(p.GetDuration("exitDuration"), 120_000L, 1_400_000L);
        double currentPx = Math.Clamp(p.GetNumber("currentPx"), 6.0, 36.0);
        double angleDeg = Math.Clamp(p.GetNumber("angleDeg"), -60.0, 60.0);
        double curlStrength = Math.Clamp(p.GetNumber("curlStrength"), 0.0, 1.2);
        double staggerRatio = Math.Clamp(p.GetNumber("staggerRatio"), 0.0, 0.60);
        ColorRgba inkColor = p.GetColor("inkColor");
        CurveValue motionCurve = p.GetCurve("motionCurve");

        double canvasScale = Math.Max(0.45, Math.Min(source.CanvasSize.X, source.CanvasSize.Y) / 720.0);
        double scaledCurrentPx = Math.Min(36.0, currentPx * canvasScale);
        double angleRad = angleDeg * (Math.PI / 180.0);

        GraphHandle graph = source.Resources.GetGraph("ink-current");
        var fitTransform = new GraphTransformValues([
            new("fit", new GraphTransformValue(
                Affine2.Identity,
                new Rect2(0.0, 0.0, Math.Max(1.0, source.CanvasSize.X), Math.Max(1.0, source.CanvasSize.Y))))
        ]);

        var enterBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(SeedLanes * (GraphSteps + 1));
        var exitBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(SeedLanes * (GraphSteps + 1));

        for (int lane = 0; lane < SeedLanes; lane++)
        {
            double seedOffset = lane * 1.61 + 0.13;
            for (int s = 0; s <= GraphSteps; s++)
            {
                double prog = s / (double)GraphSteps;

                var enterUniforms = new GraphUniformValues([
                    new(("inkCurrent", "mode"), UniformValue.Float(-1.0)),
                    new(("inkCurrent", "progress"), UniformValue.Float(prog)),
                    new(("inkCurrent", "currentPx"), UniformValue.Float(scaledCurrentPx)),
                    new(("inkCurrent", "angleRad"), UniformValue.Float(angleRad)),
                    new(("inkCurrent", "curlStrength"), UniformValue.Float(curlStrength)),
                    new(("inkCurrent", "seedOffset"), UniformValue.Float(seedOffset)),
                    new(("inkCurrent", "inkColor"), UniformValue.Color(inkColor)),
                ]);
                enterBuilder.Add(new GraphBindingValue(graph, ParameterValues.Empty, enterUniforms, fitTransform));

                var exitUniforms = new GraphUniformValues([
                    new(("inkCurrent", "mode"), UniformValue.Float(1.0)),
                    new(("inkCurrent", "progress"), UniformValue.Float(prog)),
                    new(("inkCurrent", "currentPx"), UniformValue.Float(scaledCurrentPx)),
                    new(("inkCurrent", "angleRad"), UniformValue.Float(angleRad)),
                    new(("inkCurrent", "curlStrength"), UniformValue.Float(curlStrength)),
                    new(("inkCurrent", "seedOffset"), UniformValue.Float(seedOffset)),
                    new(("inkCurrent", "inkColor"), UniformValue.Color(inkColor)),
                ]);
                exitBuilder.Add(new GraphBindingValue(graph, ParameterValues.Empty, exitUniforms, fitTransform));
            }
        }

        var lineLanes = ImmutableDictionary.CreateBuilder<LineId, int>();
        var lineStarts = ImmutableDictionary.CreateBuilder<LineId, long>();
        var tokenOffsets = ImmutableDictionary.CreateBuilder<TokenId, double>();
        var lines = source.Content.Lines;
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            lineLanes[line.Id] = i % SeedLanes;
            if (line.TimeRange is { IsValid: true } range)
            {
                lineStarts[line.Id] = range.StartUs;
            }

            var tokenIds = line.TokenIds;
            int count = tokenIds.Length;
            double denom = Math.Max(1, count - 1);
            for (int t = 0; t < count; t++)
            {
                tokenOffsets[tokenIds[t]] = count > 1 ? t / denom : 0.0;
            }
        }

        return new InkCurrentTransitionData(
            enterEnabled,
            enterDurationUs,
            exitDurationUs,
            staggerRatio,
            motionCurve,
            enterBuilder.MoveToImmutable(),
            exitBuilder.MoveToImmutable(),
            lineLanes.ToImmutable(),
            lineStarts.ToImmutable(),
            tokenOffsets.ToImmutable());
    }

    public void Evaluate(in TextFrame frame, InkCurrentTransitionData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        if (tokens.Length == 0)
            return;

        var geometries = frame.Geometry;
        var loads = frame.LineLoads;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            TokenGeometrySample? geometry = FindGeometry(geometries, token.WithRuby);
            if (geometry is null || !geometry.BaseGeometry.CanTransformIndependently)
                continue;

            TextLineLoad? load = FindLineLoad(loads, token.BindingId);
            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);

            int lane = 0;
            if (load is not null && data.LineSeedLanes.ContainsKey(load.Line.LineId))
            {
                lane = data.LineSeedLanes[load.Line.LineId];
            }

            double tokenOffset = data.TokenOffsets.ContainsKey(token.TokenId)
                ? data.TokenOffsets[token.TokenId]
                : 0.0;

            if (load is { Phase: TextLinePhase.ExitReplica })
            {
                long maxWindowUs = load.ExitDurationUs;
                long effectiveExitUs = maxWindowUs > 0L
                    ? Math.Min(data.ExitDurationUs, maxWindowUs)
                    : data.ExitDurationUs;

                if (effectiveExitUs <= 0L)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                long hideUs = load.HideTimeUs ?? pres?.HideTimeUs ?? frame.TimeUs;
                double elapsedUs = Math.Max(0.0, (double)(frame.TimeUs - hideUs));
                double charDurationUs = Math.Max(1.0, effectiveExitUs * (1.0 - data.StaggerRatio));
                double charStartUs = tokenOffset * effectiveExitUs * data.StaggerRatio;
                double rawU = Math.Clamp((elapsedUs - charStartUs) / charDurationUs, 0.0, 1.0);
                double u = Math.Clamp(data.MotionCurve.Evaluate(rawU), 0.0, 1.0);

                if (rawU >= 1.0 - 1e-4 || u >= 1.0 - 1e-4)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                if (u > 1e-4)
                {
                    int step = Math.Clamp((int)Math.Round(u * GraphSteps), 0, GraphSteps);
                    output.BindGraph(token.WithRuby, data.ExitGraphTable[lane * (GraphSteps + 1) + step]);
                }
                continue;
            }

            if (!data.EnterEnabled)
                continue;

            long revealUs = pres is not null
                ? pres.RevealTimeUs
                : (data.LineStarts.ContainsKey(token.LineId) ? data.LineStarts[token.LineId] : 0L);

            long effectiveEnterUs = data.EnterDurationUs;
            if (pres?.HideTimeUs is { } lineHideUs && lineHideUs > revealUs)
            {
                effectiveEnterUs = Math.Min(effectiveEnterUs, lineHideUs - revealUs);
            }
            if (effectiveEnterUs <= 0L)
                continue;

            double enterElapsedUs = frame.TimeUs - revealUs;
            if (enterElapsedUs < 0.0)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            double enterCharDurationUs = Math.Max(1.0, effectiveEnterUs * (1.0 - data.StaggerRatio));
            double enterCharStartUs = tokenOffset * effectiveEnterUs * data.StaggerRatio;
            double enterRawU = Math.Clamp((enterElapsedUs - enterCharStartUs) / enterCharDurationUs, 0.0, 1.0);
            if (enterRawU >= 1.0 - 1e-4)
                continue;

            double enterU = Math.Clamp(data.MotionCurve.Evaluate(enterRawU), 0.0, 1.0);
            if (enterU <= 1e-4)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            int enterStep = Math.Clamp((int)Math.Round(enterU * GraphSteps), 0, GraphSteps);
            output.BindGraph(token.WithRuby, data.EnterGraphTable[lane * (GraphSteps + 1) + enterStep]);
        }
    }

    private static TokenGeometrySample? FindGeometry(
        ImmutableArray<TokenGeometrySample> geometries,
        TokenFamilyTarget target)
    {
        for (int i = 0; i < geometries.Length; i++)
        {
            if (geometries[i].WithRuby == target)
                return geometries[i];
        }
        return null;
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
