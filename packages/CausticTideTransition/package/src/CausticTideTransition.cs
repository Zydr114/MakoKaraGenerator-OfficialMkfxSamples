using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record CausticTideTransitionData(
    bool EnterEnabled,
    long EnterDurationUs,
    long ExitDurationUs,
    CurveValue MotionCurve,
    ImmutableArray<GraphBindingValue> EnterGraphTable,
    ImmutableArray<GraphBindingValue> ExitGraphTable,
    ImmutableDictionary<LineId, int> LineSlots) : PreparedEffect;

public sealed class CausticTideTransition : IPureKaraokeEffect<CausticTideTransitionData>
{
    private const int GraphSteps = 56;
    private const int MaxExactLines = 64;

    public CausticTideTransitionData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        bool enterEnabled = p.GetBoolean("enterEnabled");
        long enterDurationUs = Math.Clamp(p.GetDuration("enterDuration"), 180_000L, 1_600_000L);
        long exitDurationUs = Math.Clamp(p.GetDuration("exitDuration"), 200_000L, 1_400_000L);
        double waveAngleDeg = Math.Clamp(p.GetNumber("waveAngleDeg"), -45.0, 45.0);
        double waveAngleRad = waveAngleDeg * Math.PI / 180.0;
        double crestWidthPx = Math.Clamp(p.GetNumber("crestWidthPx"), 40.0, 180.0);
        double refractPx = Math.Clamp(p.GetNumber("refractPx"), 0.0, 26.0);
        double prismPx = Math.Clamp(p.GetNumber("prismPx"), 0.0, 6.0);
        ColorRgba causticColor = p.GetColor("causticColor");
        ColorRgba foamColor = p.GetColor("foamColor");
        CurveValue motionCurve = p.GetCurve("motionCurve");

        double canvasW = Math.Max(1.0, source.CanvasSize.X);
        double canvasH = Math.Max(1.0, source.CanvasSize.Y);
        double canvasScale = Math.Max(0.45, Math.Min(canvasW, canvasH) / 720.0);
        double scaledCrestW = Math.Clamp(crestWidthPx * canvasScale, 36.0, 220.0);
        double scaledRefract = Math.Min(26.0, refractPx * canvasScale);
        double scaledPrism = Math.Min(6.0, prismPx * canvasScale);

        GraphHandle graph = source.Resources.GetGraph("caustic-tide");
        var fitTransform = new GraphTransformValues([
            new("fit", new GraphTransformValue(
                Affine2.Identity,
                new Rect2(0.0, 0.0, canvasW, canvasH)))
        ]);

        var lineSlots = ImmutableDictionary.CreateBuilder<LineId, int>();
        var rectsBuilder = ImmutableArray.CreateBuilder<Rect2>();
        var lines = source.Content.Lines;

        for (int li = 0; li < lines.Length && rectsBuilder.Count < MaxExactLines; li++)
        {
            SourceLine line = lines[li];
            Rect2 rect = new Rect2(canvasW * 0.12, canvasH * 0.38, canvasW * 0.88, canvasH * 0.62);

            if (line.TimeRange is not null)
            {
                TimeRange range = line.TimeRange.Value;
                long midUs = range.StartUs + (range.EndUs - range.StartUs) / 2L;
                BaseSceneGeometry layout = source.Indexes.Layout.GetBaseAt(
                    midUs,
                    new SourceFilter.Lines(ImmutableArray.Create(line.Id)));

                bool hasBox = false;
                double minX = 0.0;
                double minY = 0.0;
                double maxX = 0.0;
                double maxY = 0.0;

                var tokens = layout.Tokens;
                for (int ti = 0; ti < tokens.Length; ti++)
                {
                    Rect2 tb = tokens[ti].FamilyGeometry.AdvanceBounds;
                    if (!hasBox)
                    {
                        minX = tb.Left;
                        minY = tb.Top;
                        maxX = tb.Right;
                        maxY = tb.Bottom;
                        hasBox = true;
                    }
                    else
                    {
                        if (tb.Left < minX) minX = tb.Left;
                        if (tb.Top < minY) minY = tb.Top;
                        if (tb.Right > maxX) maxX = tb.Right;
                        if (tb.Bottom > maxY) maxY = tb.Bottom;
                    }
                }

                if (hasBox && maxX > minX + 1.0 && maxY > minY + 1.0)
                {
                    rect = new Rect2(minX, minY, maxX, maxY);
                }
            }

            lineSlots[line.Id] = rectsBuilder.Count;
            rectsBuilder.Add(rect);
        }

        int slotCount = Math.Max(1, rectsBuilder.Count);
        var lineRects = rectsBuilder.Count > 0
            ? rectsBuilder.ToImmutable()
            : ImmutableArray.Create(new Rect2(canvasW * 0.12, canvasH * 0.38, canvasW * 0.88, canvasH * 0.62));

        int stride = GraphSteps + 1;
        var enterBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(slotCount * stride);
        var exitBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(slotCount * stride);

        for (int slot = 0; slot < slotCount; slot++)
        {
            Rect2 r = lineRects[slot];
            var rectUniform = UniformValue.Float4(r.Left, r.Top, r.Right, r.Bottom);
            double seedOffset = slot * 1.13 + 0.19;

            for (int s = 0; s <= GraphSteps; s++)
            {
                double prog = s / (double)GraphSteps;

                var enterUniforms = new GraphUniformValues([
                    new(("tide", "mode"), UniformValue.Float(-1.0)),
                    new(("tide", "progress"), UniformValue.Float(prog)),
                    new(("tide", "lineRect"), rectUniform),
                    new(("tide", "waveAngleRad"), UniformValue.Float(waveAngleRad)),
                    new(("tide", "crestWidthPx"), UniformValue.Float(scaledCrestW)),
                    new(("tide", "refractPx"), UniformValue.Float(scaledRefract)),
                    new(("tide", "prismPx"), UniformValue.Float(scaledPrism)),
                    new(("tide", "seedOffset"), UniformValue.Float(seedOffset)),
                    new(("tide", "causticColor"), UniformValue.Color(causticColor)),
                    new(("tide", "foamColor"), UniformValue.Color(foamColor)),
                ]);
                enterBuilder.Add(new GraphBindingValue(graph, ParameterValues.Empty, enterUniforms, fitTransform));

                var exitUniforms = new GraphUniformValues([
                    new(("tide", "mode"), UniformValue.Float(1.0)),
                    new(("tide", "progress"), UniformValue.Float(prog)),
                    new(("tide", "lineRect"), rectUniform),
                    new(("tide", "waveAngleRad"), UniformValue.Float(waveAngleRad)),
                    new(("tide", "crestWidthPx"), UniformValue.Float(scaledCrestW)),
                    new(("tide", "refractPx"), UniformValue.Float(scaledRefract)),
                    new(("tide", "prismPx"), UniformValue.Float(scaledPrism)),
                    new(("tide", "seedOffset"), UniformValue.Float(seedOffset)),
                    new(("tide", "causticColor"), UniformValue.Color(causticColor)),
                    new(("tide", "foamColor"), UniformValue.Color(foamColor)),
                ]);
                exitBuilder.Add(new GraphBindingValue(graph, ParameterValues.Empty, exitUniforms, fitTransform));
            }
        }

        return new CausticTideTransitionData(
            enterEnabled,
            enterDurationUs,
            exitDurationUs,
            motionCurve,
            enterBuilder.MoveToImmutable(),
            exitBuilder.MoveToImmutable(),
            lineSlots.ToImmutable());
    }

    public void Evaluate(in TextFrame frame, CausticTideTransitionData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;
        var loads = frame.LineLoads;
        int stride = GraphSteps + 1;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            TokenGeometrySample? geometry = null;
            for (int g = 0; g < geometries.Length; g++)
            {
                if (geometries[g].WithRuby == token.WithRuby)
                {
                    geometry = geometries[g];
                    break;
                }
            }

            if (geometry is null || !geometry.BaseGeometry.CanTransformIndependently)
                continue;

            TextLineLoad? load = null;
            for (int l = 0; l < loads.Length; l++)
            {
                if (loads[l].Line.BindingId == token.BindingId)
                {
                    load = loads[l];
                    break;
                }
            }

            int slot = 0;
            if (load is not null && data.LineSlots.ContainsKey(load.Line.LineId))
            {
                slot = data.LineSlots[load.Line.LineId];
            }

            if (load is { Phase: TextLinePhase.ExitReplica })
            {
                long hideUs = load.HideTimeUs ?? frame.Indexes.Presentations.Get(token.BindingId)?.HideTimeUs ?? frame.TimeUs;
                double rawU = Math.Clamp((frame.TimeUs - hideUs) / (double)data.ExitDurationUs, 0.0, 1.0);
                double u = Math.Clamp(data.MotionCurve.Evaluate(rawU), 0.0, 1.0);

                if (u >= 1.0 - 1e-4)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                if (u > 1e-4)
                {
                    int step = Math.Clamp((int)Math.Round(u * GraphSteps), 0, GraphSteps);
                    output.BindGraph(token.WithRuby, data.ExitGraphTable[slot * stride + step]);
                }
                continue;
            }

            if (!data.EnterEnabled)
                continue;

            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);
            long revealUs = pres?.RevealTimeUs ?? 0L;
            if (frame.TimeUs < revealUs)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            double enterRawU = Math.Clamp((frame.TimeUs - revealUs) / (double)data.EnterDurationUs, 0.0, 1.0);
            if (enterRawU >= 1.0 - 1e-4)
                continue;

            double enterU = Math.Clamp(data.MotionCurve.Evaluate(enterRawU), 0.0, 1.0);
            if (enterU <= 1e-4)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            int enterStep = Math.Clamp((int)Math.Round(enterU * GraphSteps), 0, GraphSteps);
            output.BindGraph(token.WithRuby, data.EnterGraphTable[slot * stride + enterStep]);
        }
    }
}
