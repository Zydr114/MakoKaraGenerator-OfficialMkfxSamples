using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record EmberBurnFadeData(
    bool EnterEnabled,
    long EnterDurationUs,
    long ExitDurationUs,
    double SparkDensity,
    double CanvasScale,
    ColorRgba EmberColor,
    ColorRgba CoreColor,
    CurveValue MotionCurve,
    ImmutableArray<GraphBindingValue> EnterGraphTable,
    ImmutableArray<GraphBindingValue> ExitGraphTable,
    ImmutableDictionary<LineId, int> LineSeedLanes) : PreparedEffect;

public sealed class EmberBurnFade : IPureKaraokeEffect<EmberBurnFadeData>, IPureVisualEffect<EmberBurnFadeData>
{
    private const int GraphSteps = 64;
    private const int SeedLanes = 4;
    private static readonly OutputId EmbersOutId = new("embers");

    public EmberBurnFadeData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        bool enterEnabled = p.GetBoolean("enterEnabled");
        long enterDurationUs = Math.Clamp(p.GetDuration("enterDuration"), 100_000L, 1_800_000L);
        long exitDurationUs = Math.Clamp(p.GetDuration("exitDuration"), 100_000L, 1_500_000L);
        double burnScalePx = Math.Clamp(p.GetNumber("burnScalePx"), 18.0, 140.0);
        double edgeWidth = Math.Clamp(p.GetNumber("edgeWidth"), 0.03, 0.28);
        double sparkDensity = Math.Clamp(p.GetNumber("sparkDensity"), 0.0, 1.5);
        ColorRgba emberColor = p.GetColor("emberColor");
        ColorRgba coreColor = p.GetColor("coreColor");
        CurveValue motionCurve = p.GetCurve("motionCurve");

        double canvasScale = Math.Max(0.45, Math.Min(source.CanvasSize.X, source.CanvasSize.Y) / 720.0);
        double scaledBurnPx = burnScalePx * canvasScale;

        GraphHandle graph = source.Resources.GetGraph("ember-burn");
        var fitTransform = new GraphTransformValues([
            new("fit", new GraphTransformValue(
                Affine2.Identity,
                new Rect2(0.0, 0.0, Math.Max(1.0, source.CanvasSize.X), Math.Max(1.0, source.CanvasSize.Y))))
        ]);

        var enterBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(SeedLanes * (GraphSteps + 1));
        var exitBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(SeedLanes * (GraphSteps + 1));

        for (int lane = 0; lane < SeedLanes; lane++)
        {
            double seedOffset = lane * 1.49 + 0.19;
            for (int s = 0; s <= GraphSteps; s++)
            {
                double prog = s / (double)GraphSteps;

                var enterUniforms = new GraphUniformValues([
                    new(("burn", "mode"), UniformValue.Float(-1.0)),
                    new(("burn", "progress"), UniformValue.Float(prog)),
                    new(("burn", "scalePx"), UniformValue.Float(scaledBurnPx)),
                    new(("burn", "edgeWidth"), UniformValue.Float(edgeWidth)),
                    new(("burn", "seedOffset"), UniformValue.Float(seedOffset)),
                    new(("burn", "emberColor"), UniformValue.Color(emberColor)),
                    new(("burn", "coreColor"), UniformValue.Color(coreColor)),
                ]);
                enterBuilder.Add(new GraphBindingValue(graph, ParameterValues.Empty, enterUniforms, fitTransform));

                var exitUniforms = new GraphUniformValues([
                    new(("burn", "mode"), UniformValue.Float(1.0)),
                    new(("burn", "progress"), UniformValue.Float(prog)),
                    new(("burn", "scalePx"), UniformValue.Float(scaledBurnPx)),
                    new(("burn", "edgeWidth"), UniformValue.Float(edgeWidth)),
                    new(("burn", "seedOffset"), UniformValue.Float(seedOffset)),
                    new(("burn", "emberColor"), UniformValue.Color(emberColor)),
                    new(("burn", "coreColor"), UniformValue.Color(coreColor)),
                ]);
                exitBuilder.Add(new GraphBindingValue(graph, ParameterValues.Empty, exitUniforms, fitTransform));
            }
        }

        var lineLanes = ImmutableDictionary.CreateBuilder<LineId, int>();
        var lines = source.Content.Lines;
        for (int i = 0; i < lines.Length; i++)
        {
            lineLanes[lines[i].Id] = i % SeedLanes;
        }

        return new EmberBurnFadeData(
            enterEnabled,
            enterDurationUs,
            exitDurationUs,
            sparkDensity,
            canvasScale,
            emberColor,
            coreColor,
            motionCurve,
            enterBuilder.MoveToImmutable(),
            exitBuilder.MoveToImmutable(),
            lineLanes.ToImmutable())
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(EmbersOutId, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, EmberBurnFadeData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;
        var loads = frame.LineLoads;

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

            int lane = 0;
            if (load is not null && data.LineSeedLanes.ContainsKey(load.Line.LineId))
            {
                lane = data.LineSeedLanes[load.Line.LineId];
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
                    output.BindGraph(token.WithRuby, data.ExitGraphTable[lane * (GraphSteps + 1) + step]);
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
            output.BindGraph(token.WithRuby, data.EnterGraphTable[lane * (GraphSteps + 1) + enterStep]);
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, EmberBurnFadeData data, VisualOutput output)
    {
        var dots = ImmutableArray.CreateBuilder<Dot>();
        int sparksPerToken = (int)Math.Round(4.0 * data.SparkDensity);

        if (sparksPerToken > 0)
        {
            var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
            var geoms = frame.FinalGeometry.Tokens;

            for (int i = 0; i < tokens.Length; i++)
            {
                var token = tokens[i];
                SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);
                if (pres is null)
                    continue;

                long revealUs = pres.RevealTimeUs;
                long? hideUsOpt = pres.HideTimeUs;

                double activeU = 0.0;
                bool isExiting = hideUsOpt is { } hideUs && frame.TimeUs >= hideUs;
                if (isExiting && hideUsOpt is { } exitHideUs)
                {
                    double rawU = Math.Clamp((frame.TimeUs - exitHideUs) / (double)data.ExitDurationUs, 0.0, 1.0);
                    activeU = Math.Clamp(data.MotionCurve.Evaluate(rawU), 0.0, 1.0);
                }
                else if (data.EnterEnabled && frame.TimeUs >= revealUs)
                {
                    double rawU = Math.Clamp((frame.TimeUs - revealUs) / (double)data.EnterDurationUs, 0.0, 1.0);
                    if (rawU < 1.0 - 1e-4)
                        activeU = Math.Clamp(data.MotionCurve.Evaluate(rawU), 0.0, 1.0);
                }

                if (activeU <= 0.03 || activeU >= 0.96)
                    continue;

                TokenGeometrySample? geom = null;
                for (int g = 0; g < geoms.Length; g++)
                {
                    if (geoms[g].WithRuby == token.WithRuby)
                    {
                        geom = geoms[g];
                        break;
                    }
                }

                if (geom is null || !geom.BaseGeometry.CanTransformIndependently)
                    continue;

                Rect2 box = geom.BaseGeometry.AdvanceBounds;
                double envelope = Math.Sin(activeU * Math.PI);
                for (int s = 0; s < sparksPerToken; s++)
                {
                    ulong seed = (ulong)(i * 31 + s) + (isExiting ? 9000UL : 1000UL);
                    double rx = frame.Random.GetUnitDouble("emberX", seed);
                    double ry = frame.Random.GetUnitDouble("emberY", seed);
                    double rSpeed = frame.Random.GetUnitDouble("emberSpd", seed);
                    double rPhase = frame.Random.GetUnitDouble("emberPh", seed);

                    double localP = Math.Clamp((activeU - rPhase * 0.25) / 0.75, 0.0, 1.0);
                    if (localP <= 0.01 || localP >= 0.99)
                        continue;

                    Point2 origin = geom.BaseGeometry.MapPoint(new Point2(
                        box.Left + box.Width * rx,
                        box.Top + box.Height * (0.20 + 0.65 * ry)));

                    double risePx = (24.0 + 48.0 * rSpeed) * localP * data.CanvasScale;
                    double swayPx = Math.Sin(localP * 7.5 + rPhase * 6.283) * 8.0 * data.CanvasScale;
                    Point2 pos = new(origin.X + swayPx, origin.Y - risePx);

                    double sparkFade = Math.Sin(localP * Math.PI) * envelope;
                    double radius = (1.5 + 1.8 * rSpeed) * data.CanvasScale * (0.45 + 0.55 * sparkFade);
                    ColorRgba col = LerpColor(data.CoreColor, data.EmberColor, localP);
                    dots.Add(new Dot(pos, radius, new ColorRgba(col.Red, col.Green, col.Blue, Math.Clamp(sparkFade * 0.92, 0.0, 1.0))));
                }
            }
        }

        output.DrawDots(EmbersOutId, dots.Count == 0 ? ImmutableArray<Dot>.Empty : dots.ToImmutable(), OverlayLayer.AboveText);
    }

    private static ColorRgba LerpColor(ColorRgba a, ColorRgba b, double t)
    {
        double k = Math.Clamp(t, 0.0, 1.0);
        return new ColorRgba(
            a.Red + (b.Red - a.Red) * k,
            a.Green + (b.Green - a.Green) * k,
            a.Blue + (b.Blue - a.Blue) * k,
            a.Alpha + (b.Alpha - a.Alpha) * k);
    }
}
