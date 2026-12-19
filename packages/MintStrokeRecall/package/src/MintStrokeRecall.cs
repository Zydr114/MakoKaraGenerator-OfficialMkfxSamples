using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record MintStrokeRecallData(
    bool EnterEnabled,
    long EnterDurationUs,
    long ExitDurationUs,
    long StaggerUs,
    CurveValue MotionCurve,
    MaterialValue UnsungFill,
    MaterialValue SungFill,
    WipeValue Wipe,
    GlowValue? SungGlow,
    ImmutableArray<GraphBindingValue> EnterGraphTable,
    ImmutableArray<GraphBindingValue> ExitGraphTable,
    ImmutableDictionary<TokenId, int> TokenSlots) : PreparedEffect;

public sealed class MintStrokeRecall : IPureKaraokeEffect<MintStrokeRecallData>
{
    private const int GraphSteps = 48;
    private const int MaxExactTokens = 256;
    private const long MaxExitWindowUs = 1_740_000L;

    public MintStrokeRecallData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        bool enterEnabled = p.GetBoolean("enterEnabled");
        long enterDurationUs = Math.Clamp(p.GetDuration("enterDuration"), 200_000L, 1_800_000L);
        long exitDurationUs = Math.Clamp(p.GetDuration("exitDuration"), 300_000L, 1_600_000L);
        double staggerMs = Math.Clamp(p.GetNumber("staggerMs"), 0.0, 240.0);
        long staggerUs = (long)Math.Round(staggerMs * 1000.0);
        double outlineWidthPx = Math.Clamp(p.GetNumber("outlineWidthPx"), 1.0, 6.0);
        double glowIntensity = Math.Clamp(p.GetNumber("glowIntensity"), 0.0, 1.5);
        ColorRgba mintColor = p.GetColor("mintColor");
        ColorRgba deepMintColor = p.GetColor("deepMintColor");
        ColorRgba unsungColor = p.GetColor("unsungColor");
        CurveValue motionCurve = p.GetCurve("motionCurve");

        double canvasW = Math.Max(1.0, source.CanvasSize.X);
        double canvasH = Math.Max(1.0, source.CanvasSize.Y);
        double canvasScale = Math.Max(0.45, Math.Min(canvasW, canvasH) / 720.0);
        double scaledOutlinePx = Math.Clamp(outlineWidthPx * canvasScale, 1.0, 6.0);

        MaterialValue unsungFill = MaterialValue.Solid(unsungColor);
        MaterialValue sungFill = MaterialValue.Gradient(new GradientValue(
            [
                new GradientStop(0.0, mintColor),
                new GradientStop(1.0, deepMintColor)
            ],
            angleDegrees: 105.0,
            coordinateSpace: GradientCoordinateSpace.Line,
            colorSpace: GradientColorSpace.Oklch));

        WipeValue wipe = new WipeValue(
            featherRatio: 0.14,
            highlight: new WipeHighlightValue(
                ColorRgba.Lerp(mintColor, ColorRgba.White, 0.55),
                widthRatio: 0.22,
                opacity: 0.72,
                blend: WipeHighlightBlend.Screen));

        GlowValue? sungGlow = glowIntensity > 0.01
            ? new GlowValue(mintColor, opacity: Math.Clamp(0.28 * glowIntensity, 0.0, 0.55), blurRadiusPx: 6.0 * canvasScale)
            : null;

        GraphHandle graph = source.Resources.GetGraph("mint-stroke-graph");
        var fitTransform = new GraphTransformValues([
            new("fit", new GraphTransformValue(
                Affine2.Identity,
                new Rect2(0.0, 0.0, canvasW, canvasH)))
        ]);

        var tokenSlots = ImmutableDictionary.CreateBuilder<TokenId, int>();
        var centersBuilder = ImmutableArray.CreateBuilder<Point2>();
        var halfSizesBuilder = ImmutableArray.CreateBuilder<Point2>();

        var lines = source.Content.Lines;
        for (int li = 0; li < lines.Length; li++)
        {
            SourceLine line = lines[li];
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

                Rect2 box = sample.FamilyGeometry.InkBounds ?? sample.BaseGeometry.InkBounds ?? sample.BaseGeometry.AdvanceBounds;
                if (box.Width < 1.0 || box.Height < 1.0)
                {
                    box = sample.BaseGeometry.AdvanceBounds;
                }

                Point2 worldCenter = sample.BaseGeometry.MapPoint(box.Center);
                Point2 worldTL = sample.BaseGeometry.MapPoint(new Point2(box.Left, box.Top));
                Point2 worldBR = sample.BaseGeometry.MapPoint(new Point2(box.Right, box.Bottom));
                double halfW = Math.Max(18.0, Math.Abs(worldBR.X - worldTL.X) * 0.54);
                double halfH = Math.Max(18.0, Math.Abs(worldBR.Y - worldTL.Y) * 0.54);

                int slot = centersBuilder.Count;
                centersBuilder.Add(worldCenter);
                halfSizesBuilder.Add(new Point2(halfW, halfH));
                tokenSlots[tid] = slot;
            }
        }

        int slotCount = Math.Max(1, centersBuilder.Count);
        var centers = centersBuilder.Count > 0
            ? centersBuilder.ToImmutable()
            : ImmutableArray.Create(new Point2(canvasW * 0.5, canvasH * 0.5));
        var halfSizes = halfSizesBuilder.Count > 0
            ? halfSizesBuilder.ToImmutable()
            : ImmutableArray.Create(new Point2(52.0 * canvasScale, 52.0 * canvasScale));

        int stride = GraphSteps + 1;
        var enterBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(slotCount * stride);
        var exitBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(slotCount * stride);

        for (int slot = 0; slot < slotCount; slot++)
        {
            Point2 c = centers[slot];
            Point2 hs = halfSizes[slot];
            double seedOffset = slot * 0.87 + 0.19;
            var centerUniform = UniformValue.Float2(c.X, c.Y);
            var halfSizeUniform = UniformValue.Float2(hs.X, hs.Y);

            for (int s = 0; s <= GraphSteps; s++)
            {
                double prog = s / (double)GraphSteps;

                var enterUniforms = new GraphUniformValues([
                    new(("recall", "mode"), UniformValue.Float(-1.0)),
                    new(("recall", "progress"), UniformValue.Float(prog)),
                    new(("recall", "centerPx"), centerUniform),
                    new(("recall", "halfSizePx"), halfSizeUniform),
                    new(("recall", "outlineWidthPx"), UniformValue.Float(scaledOutlinePx)),
                    new(("recall", "glowIntensity"), UniformValue.Float(glowIntensity)),
                    new(("recall", "seedOffset"), UniformValue.Float(seedOffset)),
                    new(("recall", "mintColor"), UniformValue.Color(mintColor)),
                    new(("recall", "deepMintColor"), UniformValue.Color(deepMintColor)),
                ]);
                enterBuilder.Add(new GraphBindingValue(graph, ParameterValues.Empty, enterUniforms, fitTransform));

                var exitUniforms = new GraphUniformValues([
                    new(("recall", "mode"), UniformValue.Float(1.0)),
                    new(("recall", "progress"), UniformValue.Float(prog)),
                    new(("recall", "centerPx"), centerUniform),
                    new(("recall", "halfSizePx"), halfSizeUniform),
                    new(("recall", "outlineWidthPx"), UniformValue.Float(scaledOutlinePx)),
                    new(("recall", "glowIntensity"), UniformValue.Float(glowIntensity)),
                    new(("recall", "seedOffset"), UniformValue.Float(seedOffset)),
                    new(("recall", "mintColor"), UniformValue.Color(mintColor)),
                    new(("recall", "deepMintColor"), UniformValue.Color(deepMintColor)),
                ]);
                exitBuilder.Add(new GraphBindingValue(graph, ParameterValues.Empty, exitUniforms, fitTransform));
            }
        }

        return new MintStrokeRecallData(
            enterEnabled,
            enterDurationUs,
            exitDurationUs,
            staggerUs,
            motionCurve,
            unsungFill,
            sungFill,
            wipe,
            sungGlow,
            enterBuilder.MoveToImmutable(),
            exitBuilder.MoveToImmutable(),
            tokenSlots.ToImmutable());
    }

    public void Evaluate(in TextFrame frame, MintStrokeRecallData data, TextOutput output)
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

            // 应用薄荷清透扫字外观（确保退场副本与静置帧色彩无缝衔接）
            output.SetFill(token.WithRuby, TextState.Unsung, data.UnsungFill);
            output.SetFill(token.WithRuby, TextState.Sung, data.SungFill);
            output.SetWipe(token.WithRuby, data.Wipe);
            if (data.SungGlow is not null)
            {
                output.SetGlow(token.WithRuby, TextState.Sung, data.SungGlow);
            }

            TextLineLoad? load = null;
            for (int l = 0; l < loads.Length; l++)
            {
                if (loads[l].Line.BindingId == token.BindingId)
                {
                    load = loads[l];
                    break;
                }
            }

            // 无分配同行从左到右字序统计（天然隔离 Active 与 ExitReplica）
            double myX = geometry.BaseGeometry.AdvanceBounds.Center.X;
            int rank = 0;
            int count = 0;
            for (int j = 0; j < tokens.Length; j++)
            {
                var other = tokens[j];
                if (other.BindingId != token.BindingId)
                    continue;

                double otherX = myX;
                for (int og = 0; og < geometries.Length; og++)
                {
                    if (geometries[og].WithRuby == other.WithRuby)
                    {
                        otherX = geometries[og].BaseGeometry.AdvanceBounds.Center.X;
                        break;
                    }
                }

                count++;
                if (otherX < myX - 0.5 || (Math.Abs(otherX - myX) <= 0.5 && j < i))
                {
                    rank++;
                }
            }

            int slot = data.TokenSlots.ContainsKey(token.TokenId)
                ? data.TokenSlots[token.TokenId]
                : -1;

            if (load is { Phase: TextLinePhase.ExitReplica })
            {
                long hideUs = load.HideTimeUs ?? frame.Indexes.Presentations.Get(token.BindingId)?.HideTimeUs ?? frame.TimeUs;
                long windowUs = load.ExitDurationUs > 0L ? Math.Min(load.ExitDurationUs - 40_000L, MaxExitWindowUs) : MaxExitWindowUs;
                windowUs = Math.Max(300_000L, windowUs);

                long effStaggerUs = data.StaggerUs;
                long effExitUs = data.ExitDurationUs;
                long totalNeeded = Math.Max(0, count - 1) * effStaggerUs + effExitUs;
                if (totalNeeded > windowUs && totalNeeded > 0L)
                {
                    double scale = windowUs / (double)totalNeeded;
                    effStaggerUs = (long)(effStaggerUs * scale);
                    effExitUs = Math.Max(160_000L, (long)(effExitUs * scale));
                }

                long delayUs = rank * effStaggerUs;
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
            long enterStaggerUs = Math.Min(data.StaggerUs, 90_000L);
            if (pres?.HideTimeUs is { } lineHideUs && lineHideUs > revealUs)
            {
                long availUs = Math.Max(250_000L, (lineHideUs - revealUs) / 2L);
                long neededEnter = Math.Max(0, count - 1) * enterStaggerUs + data.EnterDurationUs;
                if (neededEnter > availUs && neededEnter > 0L)
                {
                    double scale = availUs / (double)neededEnter;
                    enterStaggerUs = (long)(enterStaggerUs * scale);
                }
            }

            long enterElapsed = frame.TimeUs - revealUs - rank * enterStaggerUs;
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
