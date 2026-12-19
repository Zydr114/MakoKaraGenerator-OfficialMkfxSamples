using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record GlyphPulseEchoData(
    long TailDurationUs,
    CurveValue MotionCurve,
    ImmutableDictionary<TokenId, ImmutableArray<GraphBindingValue>> TokenTables) : PreparedEffect;

public sealed class GlyphPulseEcho : IPureKaraokeEffect<GlyphPulseEchoData>
{
    private const int GraphSteps = 28;

    public GlyphPulseEchoData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        double echoCount = Math.Clamp((double)p.GetInteger("echoCount"), 1.0, 4.0);
        double maxScale = Math.Clamp(p.GetNumber("maxScale"), 1.2, 2.2);
        double echoOpacity = Math.Clamp(p.GetNumber("echoOpacity"), 0.15, 0.95);
        double dispersion = Math.Clamp(p.GetNumber("dispersion"), 0.0, 1.0);
        ColorRgba tintColor = p.GetColor("tintColor");
        long tailDurationUs = Math.Clamp(p.GetDuration("tailDuration"), 0L, 600_000L);
        CurveValue motionCurve = p.GetCurve("motionCurve");

        double canvasW = Math.Max(1.0, source.CanvasSize.X);
        double canvasH = Math.Max(1.0, source.CanvasSize.Y);
        double canvasScale = Math.Max(0.45, Math.Min(canvasW, canvasH) / 720.0);
        double maxOffsetPx = Math.Clamp(96.0 * canvasScale, 48.0, 116.0);

        GraphHandle graph = source.Resources.GetGraph("glyph-pulse-graph");
        var fitTransform = new GraphTransformValues([
            new("fit", new GraphTransformValue(
                Affine2.Identity,
                new Rect2(0.0, 0.0, canvasW, canvasH)))
        ]);

        var tablesBuilder = ImmutableDictionary.CreateBuilder<TokenId, ImmutableArray<GraphBindingValue>>();
        var lines = source.Content.Lines;

        for (int li = 0; li < lines.Length; li++)
        {
            var line = lines[li];
            if (!line.TimeRange.HasValue || !line.TimeRange.Value.IsValid)
                continue;

            TimeRange lineRange = line.TimeRange.Value;
            long sampleTimeUs = lineRange.StartUs + lineRange.DurationUs / 2L;
            var filter = new SourceFilter.Lines(ImmutableArray.Create(line.Id));
            BaseSceneGeometry baseScene = source.Indexes.Layout.GetBaseAt(sampleTimeUs, filter);
            var geoTokens = baseScene.Tokens;

            for (int ti = 0; ti < geoTokens.Length; ti++)
            {
                TokenGeometrySample tg = geoTokens[ti];
                if (!tg.BaseGeometry.CanTransformIndependently)
                    continue;

                TokenId tokenId = tg.WithRuby.TokenId;
                if (tablesBuilder.ContainsKey(tokenId))
                    continue;

                Rect2 box = tg.BaseGeometry.InkBounds ?? tg.BaseGeometry.AdvanceBounds;
                Point2 center = box.Center;

                var stepBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(GraphSteps + 1);
                for (int s = 0; s <= GraphSteps; s++)
                {
                    double prog = s / (double)GraphSteps;
                    var uniforms = new GraphUniformValues([
                        new(("pulse", "progress"), UniformValue.Float(prog)),
                        new(("pulse", "center"), UniformValue.Float2(center.X, center.Y)),
                        new(("pulse", "echoCount"), UniformValue.Float(echoCount)),
                        new(("pulse", "maxScale"), UniformValue.Float(maxScale)),
                        new(("pulse", "echoOpacity"), UniformValue.Float(echoOpacity)),
                        new(("pulse", "dispersion"), UniformValue.Float(dispersion)),
                        new(("pulse", "tintColor"), UniformValue.Color(tintColor)),
                        new(("pulse", "maxOffsetPx"), UniformValue.Float(maxOffsetPx)),
                    ]);
                    stepBuilder.Add(new GraphBindingValue(graph, ParameterValues.Empty, uniforms, fitTransform));
                }

                tablesBuilder[tokenId] = stepBuilder.MoveToImmutable();
            }
        }

        return new GlyphPulseEchoData(
            tailDurationUs,
            motionCurve,
            tablesBuilder.ToImmutable());
    }

    public void Evaluate(in TextFrame frame, GlyphPulseEchoData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;
        var loads = frame.LineLoads;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (!data.TokenTables.ContainsKey(token.TokenId))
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

            if (load is { Phase: TextLinePhase.ExitReplica })
                continue;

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

            double rawU = 0.0;
            bool active = false;
            var perf = token.Performance;

            if (perf.TimeRange.HasValue && perf.TimeRange.Value.IsValid)
            {
                TimeRange tr = perf.TimeRange.Value;
                long totalUs = Math.Max(1L, tr.DurationUs + data.TailDurationUs);
                long elapsedUs = frame.TimeUs - tr.StartUs;
                if (elapsedUs > 0L && elapsedUs < totalUs)
                {
                    rawU = elapsedUs / (double)totalUs;
                    active = true;
                }
            }
            else if (perf.IsCurrent && perf.Progress.HasValue)
            {
                rawU = Math.Clamp(perf.Progress.Value, 0.0, 1.0);
                active = rawU > 0.002 && rawU < 0.998;
            }

            if (!active)
                continue;

            double u = Math.Clamp(data.MotionCurve.Evaluate(rawU), 0.0, 1.0);
            if (u <= 0.002 || u >= 0.998)
                continue;

            int step = Math.Clamp((int)Math.Round(u * GraphSteps), 0, GraphSteps);
            var table = data.TokenTables[token.TokenId];
            output.BindGraph(token.WithRuby, table[step]);
        }
    }
}
