using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record VortexFluidTransitionData(
    bool EnterEnabled,
    long EnterDurationUs,
    long ExitDurationUs,
    long StaggerUs,
    CurveValue MotionCurve,
    ImmutableArray<GraphBindingValue> EnterGraphTable,
    ImmutableArray<GraphBindingValue> ExitGraphTable,
    ImmutableDictionary<TokenId, int> TokenSlots,
    ImmutableDictionary<TokenId, int> TokenOrderInLine) : PreparedEffect;

public sealed class VortexFluidTransition : IPureKaraokeEffect<VortexFluidTransitionData>
{
    private const int GraphSteps = 48;
    private const int MaxExactTokens = 256;

    public VortexFluidTransitionData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        bool enterEnabled = p.GetBoolean("enterEnabled");
        long enterDurationUs = Math.Clamp(p.GetDuration("enterDuration"), 150_000L, 1_600_000L);
        long exitDurationUs = Math.Clamp(p.GetDuration("exitDuration"), 200_000L, 1_300_000L);
        double staggerMs = Math.Clamp(p.GetNumber("staggerMs"), 0.0, 80.0);
        long staggerUs = (long)Math.Round(staggerMs * 1000.0);
        double swirlTurns = Math.Clamp(p.GetNumber("swirlTurns"), 0.35, 2.2);
        double vortexRadiusPx = Math.Clamp(p.GetNumber("vortexRadiusPx"), 44.0, 120.0);
        ColorRgba foamColor = p.GetColor("foamColor");
        ColorRgba deepColor = p.GetColor("deepColor");
        CurveValue motionCurve = p.GetCurve("motionCurve");

        double canvasW = Math.Max(1.0, source.CanvasSize.X);
        double canvasH = Math.Max(1.0, source.CanvasSize.Y);
        double canvasScale = Math.Max(0.45, Math.Min(canvasW, canvasH) / 720.0);
        double scaledRadius = Math.Clamp(vortexRadiusPx * canvasScale, 40.0, 130.0);

        GraphHandle graph = source.Resources.GetGraph("vortex-fluid");
        var fitTransform = new GraphTransformValues([
            new("fit", new GraphTransformValue(
                Affine2.Identity,
                new Rect2(0.0, 0.0, canvasW, canvasH)))
        ]);

        var tokenSlots = ImmutableDictionary.CreateBuilder<TokenId, int>();
        var tokenOrder = ImmutableDictionary.CreateBuilder<TokenId, int>();
        var centersBuilder = ImmutableArray.CreateBuilder<Point2>();

        var lines = source.Content.Lines;
        for (int li = 0; li < lines.Length; li++)
        {
            SourceLine line = lines[li];
            for (int ti = 0; ti < line.TokenIds.Length; ti++)
            {
                tokenOrder[line.TokenIds[ti]] = ti;
            }

            if (centersBuilder.Count >= MaxExactTokens || line.TimeRange is null)
                continue;

            TimeRange range = line.TimeRange.Value;
            long midUs = range.StartUs + (range.EndUs - range.StartUs) / 2L;
            BaseSceneGeometry layout = source.Indexes.Layout.GetBaseAt(
                midUs,
                new SourceFilter.Lines(ImmutableArray.Create(line.Id)));

            var samples = layout.Tokens;
            for (int si = 0; si < samples.Length && centersBuilder.Count < MaxExactTokens; si++)
            {
                TokenGeometrySample sample = samples[si];
                TokenId tid = sample.WithRuby.TokenId;
                if (tokenSlots.ContainsKey(tid))
                    continue;

                Rect2 box = sample.BaseGeometry.InkBounds ?? sample.BaseGeometry.AdvanceBounds;
                if (box.Width < 1.0 || box.Height < 1.0)
                {
                    box = sample.BaseGeometry.AdvanceBounds;
                }

                int slot = centersBuilder.Count;
                centersBuilder.Add(box.Center);
                tokenSlots[tid] = slot;
            }
        }

        // 确保至少有 1 个兜底中心（空工程防御）
        int slotCount = Math.Max(1, centersBuilder.Count);
        var centers = centersBuilder.Count > 0
            ? centersBuilder.ToImmutable()
            : ImmutableArray.Create(new Point2(canvasW * 0.5, canvasH * 0.5));

        int stride = GraphSteps + 1;
        var enterBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(slotCount * stride);
        var exitBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(slotCount * stride);

        for (int slot = 0; slot < slotCount; slot++)
        {
            Point2 c = centers[slot];
            double seedOffset = slot * 0.73 + 0.17;
            var centerUniform = UniformValue.Float2(c.X, c.Y);

            for (int s = 0; s <= GraphSteps; s++)
            {
                double prog = s / (double)GraphSteps;

                var enterUniforms = new GraphUniformValues([
                    new(("vortex", "mode"), UniformValue.Float(-1.0)),
                    new(("vortex", "progress"), UniformValue.Float(prog)),
                    new(("vortex", "centerPx"), centerUniform),
                    new(("vortex", "swirlTurns"), UniformValue.Float(swirlTurns)),
                    new(("vortex", "vortexRadiusPx"), UniformValue.Float(scaledRadius)),
                    new(("vortex", "seedOffset"), UniformValue.Float(seedOffset)),
                    new(("vortex", "foamColor"), UniformValue.Color(foamColor)),
                    new(("vortex", "deepColor"), UniformValue.Color(deepColor)),
                ]);
                enterBuilder.Add(new GraphBindingValue(graph, ParameterValues.Empty, enterUniforms, fitTransform));

                var exitUniforms = new GraphUniformValues([
                    new(("vortex", "mode"), UniformValue.Float(1.0)),
                    new(("vortex", "progress"), UniformValue.Float(prog)),
                    new(("vortex", "centerPx"), centerUniform),
                    new(("vortex", "swirlTurns"), UniformValue.Float(swirlTurns)),
                    new(("vortex", "vortexRadiusPx"), UniformValue.Float(scaledRadius)),
                    new(("vortex", "seedOffset"), UniformValue.Float(seedOffset)),
                    new(("vortex", "foamColor"), UniformValue.Color(foamColor)),
                    new(("vortex", "deepColor"), UniformValue.Color(deepColor)),
                ]);
                exitBuilder.Add(new GraphBindingValue(graph, ParameterValues.Empty, exitUniforms, fitTransform));
            }
        }

        return new VortexFluidTransitionData(
            enterEnabled,
            enterDurationUs,
            exitDurationUs,
            staggerUs,
            motionCurve,
            enterBuilder.MoveToImmutable(),
            exitBuilder.MoveToImmutable(),
            tokenSlots.ToImmutable(),
            tokenOrder.ToImmutable());
    }

    public void Evaluate(in TextFrame frame, VortexFluidTransitionData data, TextOutput output)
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

            int orderIdx = data.TokenOrderInLine.ContainsKey(token.TokenId)
                ? data.TokenOrderInLine[token.TokenId]
                : i;
            long delayUs = Math.Min(orderIdx * data.StaggerUs, 400_000L);
            int slot = data.TokenSlots.ContainsKey(token.TokenId)
                ? data.TokenSlots[token.TokenId]
                : -1;

            if (load is { Phase: TextLinePhase.ExitReplica })
            {
                long hideUs = load.HideTimeUs ?? frame.Indexes.Presentations.Get(token.BindingId)?.HideTimeUs ?? frame.TimeUs;
                long maxExitUs = Math.Max(100_000L, 1_380_000L - delayUs);
                long effExitUs = Math.Min(data.ExitDurationUs, maxExitUs);
                long elapsed = frame.TimeUs - hideUs - delayUs;
                if (elapsed <= 0L)
                    continue;

                double rawU = Math.Clamp(elapsed / (double)effExitUs, 0.0, 1.0);
                double u = Math.Clamp(data.MotionCurve.Evaluate(rawU), 0.0, 1.0);

                if (u >= 1.0 - 1e-4)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                if (u > 1e-4)
                {
                    if (slot >= 0)
                    {
                        int step = Math.Clamp((int)Math.Round(u * GraphSteps), 0, GraphSteps);
                        output.BindGraph(token.WithRuby, data.ExitGraphTable[slot * stride + step]);
                    }
                    else
                    {
                        output.MultiplyOpacity(token.WithRuby, 1.0 - u);
                    }
                }
                continue;
            }

            if (!data.EnterEnabled)
                continue;

            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);
            long revealUs = pres?.RevealTimeUs ?? 0L;
            long enterElapsed = frame.TimeUs - revealUs - delayUs;
            if (enterElapsed < 0L)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            double enterRawU = Math.Clamp(enterElapsed / (double)data.EnterDurationUs, 0.0, 1.0);
            if (enterRawU >= 1.0 - 1e-4)
                continue;

            double enterU = Math.Clamp(data.MotionCurve.Evaluate(enterRawU), 0.0, 1.0);
            if (enterU <= 1e-4)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            if (slot >= 0)
            {
                int enterStep = Math.Clamp((int)Math.Round(enterU * GraphSteps), 0, GraphSteps);
                output.BindGraph(token.WithRuby, data.EnterGraphTable[slot * stride + enterStep]);
            }
            else
            {
                output.MultiplyOpacity(token.WithRuby, enterU);
            }
        }
    }
}
