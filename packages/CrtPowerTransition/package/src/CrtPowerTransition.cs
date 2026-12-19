using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record CrtPowerTransitionData(
    bool EnterEnabled,
    long EnterDurationUs,
    long ExitDurationUs,
    CurveValue MotionCurve,
    ImmutableArray<GraphBindingValue> GraphTable,
    ImmutableArray<Point2> LineCenters,
    ImmutableDictionary<LineId, int> LineSlots) : PreparedEffect;

public sealed class CrtPowerTransition : IPureKaraokeEffect<CrtPowerTransitionData>
{
    private const int GraphSteps = 56;
    private const int MaxExactLines = 64;

    public CrtPowerTransitionData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        bool enterEnabled = p.GetBoolean("enterEnabled");
        long enterDurationUs = Math.Clamp(p.GetDuration("enterDuration"), 180_000L, 1_600_000L);
        long exitDurationUs = Math.Clamp(p.GetDuration("exitDuration"), 200_000L, 1_400_000L);
        ColorRgba phosphorColor = p.GetColor("phosphorColor");
        double scanlineStrength = Math.Clamp(p.GetNumber("scanlineStrength"), 0.0, 0.85);
        double rgbSplitPx = Math.Clamp(p.GetNumber("rgbSplitPx"), 0.0, 12.0);
        double beamGlow = Math.Clamp(p.GetNumber("beamGlow"), 0.0, 1.8);
        CurveValue motionCurve = p.GetCurve("motionCurve");

        double canvasW = Math.Max(1.0, source.CanvasSize.X);
        double canvasH = Math.Max(1.0, source.CanvasSize.Y);
        double canvasScale = Math.Max(0.45, Math.Min(canvasW, canvasH) / 720.0);
        double scaledSplit = Math.Clamp(rgbSplitPx * canvasScale, 0.0, 14.0);

        GraphHandle graph = source.Resources.GetGraph("crt-power");
        var fitTransform = new GraphTransformValues([
            new("fit", new GraphTransformValue(
                Affine2.Identity,
                new Rect2(0.0, 0.0, canvasW, canvasH)))
        ]);

        var lineSlots = ImmutableDictionary.CreateBuilder<LineId, int>();
        var rectsBuilder = ImmutableArray.CreateBuilder<Rect2>();
        var centersBuilder = ImmutableArray.CreateBuilder<Point2>();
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

                var layoutTokens = layout.Tokens;
                for (int ti = 0; ti < layoutTokens.Length; ti++)
                {
                    Rect2 tb = layoutTokens[ti].FamilyGeometry.AdvanceBounds;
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
            centersBuilder.Add(new Point2(0.5 * (rect.Left + rect.Right), 0.5 * (rect.Top + rect.Bottom)));
        }

        int slotCount = Math.Max(1, rectsBuilder.Count);
        var lineRects = rectsBuilder.Count > 0
            ? rectsBuilder.ToImmutable()
            : ImmutableArray.Create(new Rect2(canvasW * 0.12, canvasH * 0.38, canvasW * 0.88, canvasH * 0.62));
        var lineCenters = centersBuilder.Count > 0
            ? centersBuilder.ToImmutable()
            : ImmutableArray.Create(new Point2(canvasW * 0.5, canvasH * 0.5));

        int stride = GraphSteps + 1;
        var tableBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(slotCount * stride);

        for (int slot = 0; slot < slotCount; slot++)
        {
            Rect2 r = lineRects[slot];
            var rectUniform = UniformValue.Float4(r.Left, r.Top, r.Right, r.Bottom);

            for (int s = 0; s <= GraphSteps; s++)
            {
                double openAmount = s / (double)GraphSteps;
                var uniforms = new GraphUniformValues([
                    new(("crt", "openAmount"), UniformValue.Float(openAmount)),
                    new(("crt", "lineRect"), rectUniform),
                    new(("crt", "scanlineStrength"), UniformValue.Float(scanlineStrength)),
                    new(("crt", "rgbSplitPx"), UniformValue.Float(scaledSplit)),
                    new(("crt", "beamGlow"), UniformValue.Float(beamGlow)),
                    new(("crt", "phosphorColor"), UniformValue.Color(phosphorColor)),
                ]);
                tableBuilder.Add(new GraphBindingValue(graph, ParameterValues.Empty, uniforms, fitTransform));
            }
        }

        return new CrtPowerTransitionData(
            enterEnabled,
            enterDurationUs,
            exitDurationUs,
            motionCurve,
            tableBuilder.MoveToImmutable(),
            lineCenters,
            lineSlots.ToImmutable());
    }

    private static double EaseOutCubic(double t)
    {
        double inv = 1.0 - t;
        return 1.0 - inv * inv * inv;
    }

    private static double EaseOutQuart(double t)
    {
        double inv = 1.0 - t;
        return 1.0 - inv * inv * inv * inv;
    }

    private static Affine2 ComputeCrtTransform(Point2 center, double pOpen)
    {
        double scaleX;
        double scaleY;

        if (pOpen < 0.38)
        {
            double hT = Math.Clamp(pOpen / 0.38, 0.0, 1.0);
            scaleX = 0.05 + 0.95 * EaseOutCubic(hT);
            scaleY = 0.05 + 0.015 * hT;
        }
        else
        {
            double vT = Math.Clamp((pOpen - 0.38) / 0.62, 0.0, 1.0);
            scaleX = 1.0 + 0.035 * Math.Sin(vT * Math.PI) * (1.0 - vT);
            scaleY = 0.065 + 0.935 * EaseOutQuart(vT);
        }

        double tx = center.X * (1.0 - scaleX);
        double ty = center.Y * (1.0 - scaleY);
        return new Affine2(scaleX, 0.0, 0.0, scaleY, tx, ty);
    }

    public void Evaluate(in TextFrame frame, CrtPowerTransitionData data, TextOutput output)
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

            Point2 lineCenter = data.LineCenters[slot];

            if (load is { Phase: TextLinePhase.ExitReplica })
            {
                long hideUs = load.HideTimeUs ?? frame.Indexes.Presentations.Get(token.BindingId)?.HideTimeUs ?? frame.TimeUs;
                double rawU = Math.Clamp((frame.TimeUs - hideUs) / (double)data.ExitDurationUs, 0.0, 1.0);
                double u = Math.Clamp(data.MotionCurve.Evaluate(rawU), 0.0, 1.0);

                if (rawU >= 1.0 - 1e-4 || u >= 1.0 - 1e-4)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                if (u > 1e-4)
                {
                    double pOpen = Math.Clamp(1.0 - u, 0.0, 1.0);
                    output.AppendTransform(token.WithRuby, ComputeCrtTransform(lineCenter, pOpen));
                    int step = Math.Clamp((int)Math.Round(pOpen * GraphSteps), 0, GraphSteps);
                    output.BindGraph(token.WithRuby, data.GraphTable[slot * stride + step]);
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

            output.AppendTransform(token.WithRuby, ComputeCrtTransform(lineCenter, enterU));
            int enterStep = Math.Clamp((int)Math.Round(enterU * GraphSteps), 0, GraphSteps);
            output.BindGraph(token.WithRuby, data.GraphTable[slot * stride + enterStep]);
        }
    }
}
