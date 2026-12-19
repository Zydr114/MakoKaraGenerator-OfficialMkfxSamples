using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct LinePrismMeta(
    bool IsChorus,
    ColorRgba Primary,
    ColorRgba Secondary,
    ImmutableArray<GraphBindingValue> BindingTable);

public sealed record DivergencePrismSliceData(
    VectorHandle StarVector,
    double MaxSliceStrength,
    double SparkleSizePx,
    bool ShowOrbitalArcs,
    bool ShowSlashBeams,
    ColorRgba PrimaryFallback,
    ColorRgba SecondaryFallback,
    ImmutableDictionary<LineId, LinePrismMeta> LineMetas,
    ImmutableArray<GraphBindingValue> FallbackBindings) : PreparedEffect;

public sealed class DivergencePrismSlice : IPureVisualEffect<DivergencePrismSliceData>
{
    private const int SliceSteps = 16;
    private static readonly OutputId SparklesOut = new("sparkles");
    private static readonly OutputId ArcsOut = new("arcs");

    public DivergencePrismSliceData Declare(DeclareContext source)
    {
        GraphHandle graph = source.Resources.GetGraph("prism-slice");
        VectorHandle starVec = source.Resources.GetVector("cross-star");

        ColorRgba primaryFb = source.Parameters.GetColor("primaryFallback");
        ColorRgba secondaryFb = source.Parameters.GetColor("secondaryFallback");
        double maxSlice = Math.Clamp(source.Parameters.GetNumber("sliceStrength"), 0.0, 1.0);
        double sparkleSize = Math.Clamp(source.Parameters.GetNumber("sparkleSizePx"), 16.0, 120.0);
        bool showArcs = source.Parameters.GetBoolean("showOrbitalArcs");
        bool showSlashes = source.Parameters.GetBoolean("showSlashBeams");

        var fallbackA = BuildBindingTable(graph, primaryFb, secondaryFb, maxSlice);
        var fallbackB = BuildBindingTable(graph, secondaryFb, primaryFb, maxSlice);

        var lineBuilder = ImmutableDictionary.CreateBuilder<LineId, LinePrismMeta>();
        var lines = source.Content.Lines;
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.HasPerformers)
            {
                var cols = line.PerformerColors;
                ColorRgba p = PerformerPalette.PrimaryOr(cols, primaryFb);
                ColorRgba s = line.IsChorus
                    ? PerformerPalette.Pick(cols, -1, secondaryFb)
                    : ShiftColor(p);
                var table = BuildBindingTable(graph, p, s, maxSlice);
                lineBuilder[line.Id] = new LinePrismMeta(line.IsChorus, p, s, table);
            }
            else
            {
                int mod = line.SourceOrder % 3;
                if (mod == 0)
                    lineBuilder[line.Id] = new LinePrismMeta(false, primaryFb, secondaryFb, fallbackA);
                else if (mod == 1)
                    lineBuilder[line.Id] = new LinePrismMeta(false, secondaryFb, primaryFb, fallbackB);
                else
                    lineBuilder[line.Id] = new LinePrismMeta(true, primaryFb, secondaryFb, fallbackA);
            }
        }

        return new DivergencePrismSliceData(
            starVec,
            maxSlice,
            sparkleSize,
            showArcs,
            showSlashes,
            primaryFb,
            secondaryFb,
            lineBuilder.ToImmutable(),
            fallbackA)
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(SparklesOut, VisualPrimitiveKind.Paths, OverlayLayer.AboveText, VisualResourceKind.SvgVector),
                new VisualOutputDeclaration(ArcsOut, VisualPrimitiveKind.Segments, OverlayLayer.AboveText, VisualResourceKind.None),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, DivergencePrismSliceData data, TextOutput output)
    {
        if (data.MaxSliceStrength <= 0.0)
            return;

        var loads = frame.LineLoads;
        if (loads.Length == 0)
            return;

        double audioPulse = 0.0;
        var audioSample = frame.Audio.GetAt(frame.TimeUs);
        if (audioSample.Availability == AudioAvailability.Available && audioSample.Values is { } av)
        {
            audioPulse = Math.Clamp(av.Pulse * 0.72 + av.BassLevel * 0.28, 0.0, 1.0);
        }

        for (int i = 0; i < loads.Length; i++)
        {
            var load = loads[i];
            if (load.Phase == TextLinePhase.ExitReplica)
                continue;

            var pres = frame.Indexes.Presentations.Get(load.Line.BindingId);
            long revealUs = pres?.RevealTimeUs ?? 0L;
            double enterSec = Math.Max(0.0, (frame.TimeUs - revealUs) * 1e-6);

            // Entrance glitch impulse + chorus sustain + audio beat kick
            double enterImpulse = enterSec < 0.42 ? Math.Pow(1.0 - enterSec / 0.42, 2.0) : 0.0;
            bool isChorus = data.LineMetas.ContainsKey(load.Line.LineId) && data.LineMetas[load.Line.LineId].IsChorus;
            double baseLevel = isChorus ? 0.28 : 0.10;
            double strength = Math.Clamp(baseLevel + audioPulse * 0.48 + enterImpulse * 0.72, 0.0, 1.0);

            int step = (int)Math.Round(strength * SliceSteps);
            if (step < 0) step = 0;
            if (step > SliceSteps) step = SliceSteps;

            var table = data.LineMetas.ContainsKey(load.Line.LineId)
                ? data.LineMetas[load.Line.LineId].BindingTable
                : data.FallbackBindings;
            output.BindGraph(load.Target, table[step]);
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, DivergencePrismSliceData data, VisualOutput output)
    {
        var stars = ImmutableArray.CreateBuilder<VectorVisual>();
        var segments = ImmutableArray.CreateBuilder<Segment>();

        double timeSec = frame.TimeUs * 1e-6;
        double audioPulse = 0.0;
        var audioSample = frame.Audio.GetAt(frame.TimeUs);
        if (audioSample.Availability == AudioAvailability.Available && audioSample.Values is { } av)
        {
            audioPulse = Math.Clamp(av.Pulse * 0.65 + av.BassLevel * 0.35, 0.0, 1.0);
        }

        // 1. Diagonal light-slash transition beam across newly revealed lines (MV frames 6, 15)
        if (data.ShowSlashBeams)
        {
            var lines = frame.FinalGeometry.Lines;
            for (int li = 0; li < lines.Length; li++)
            {
                var lineGeom = lines[li];
                var pres = frame.Indexes.Presentations.Get(lineGeom.Target.BindingId);
                if (pres is null)
                    continue;
                double elapsed = (frame.TimeUs - pres.RevealTimeUs) * 1e-6;
                if (elapsed < 0.0 || elapsed > 0.56)
                    continue;

                double u = Math.Clamp(elapsed / 0.56, 0.0, 1.0);
                double fade = Math.Sin(u * Math.PI);
                Point2 center = lineGeom.BaseGeometry.MapPoint(lineGeom.BaseGeometry.AdvanceBounds.Center);
                double travel = -460.0 + 920.0 * Curves.EaseOut(u);
                double sx = center.X + travel;
                double sy = center.Y;

                ColorRgba beamColA = data.LineMetas.ContainsKey(lineGeom.Target.LineId)
                    ? data.LineMetas[lineGeom.Target.LineId].Primary
                    : data.PrimaryFallback;
                ColorRgba beamColB = data.LineMetas.ContainsKey(lineGeom.Target.LineId)
                    ? data.LineMetas[lineGeom.Target.LineId].Secondary
                    : data.SecondaryFallback;

                // Dual crisp diagonal slash lines
                Point2 p0 = new(sx - 92.0, sy + 112.0);
                Point2 p1 = new(sx + 92.0, sy - 112.0);
                segments.Add(new Segment(p0, p1, 3.8 * fade + 0.6, WithAlpha(beamColA, 0.85 * fade)));
                segments.Add(new Segment(
                    new Point2(p0.X + 18.0, p0.Y),
                    new Point2(p1.X + 18.0, p1.Y),
                    2.0 * fade + 0.4,
                    WithAlpha(beamColB, 0.72 * fade)));
                segments.Add(new Segment(
                    new Point2(p0.X + 9.0, p0.Y),
                    new Point2(p1.X + 9.0, p1.Y),
                    1.2 * fade + 0.3,
                    new ColorRgba(1.0, 1.0, 1.0, Math.Clamp(0.9 * fade, 0.0, 1.0))));
            }
        }

        // 2. Cosmic 4-point cross-sparkle & chorus twin-star orbital arcs on playback cursors
        if (frame.FinalGeometry.Playback.IsAvailable)
        {
            var cursors = frame.FinalGeometry.Playback.GetCursors(CursorAnchorMode.AdvanceCenter);
            for (int ci = 0; ci < cursors.Length; ci++)
            {
                var cur = cursors[ci];
                Point2 pos = new(cur.Position.X, cur.Position.Y - 26.0);

                ColorRgba colA = data.PrimaryFallback;
                ColorRgba colB = data.SecondaryFallback;
                bool isChorus = false;
                if (data.LineMetas.ContainsKey(cur.LineId))
                {
                    var m = data.LineMetas[cur.LineId];
                    colA = m.Primary;
                    colB = m.Secondary;
                    isChorus = m.IsChorus;
                }

                double pop = 0.82 + 0.32 * audioPulse + 0.18 * Math.Sin(cur.Progress * Math.PI);
                double starSize = data.SparkleSizePx * pop;
                double rot = timeSec * 1.15 + cur.Progress * 1.4;

                ColorRgba tint = isChorus
                    ? LerpColor(colA, colB, 0.5 + 0.5 * Math.Sin(timeSec * 3.0), 0.94)
                    : WithAlpha(colA, 0.92);

                stars.Add(new VectorVisual(data.StarVector, BuildCenteredAffine(pos, starSize, starSize, rot), tint));
                // Bright white inner flare
                stars.Add(new VectorVisual(
                    data.StarVector,
                    BuildCenteredAffine(pos, starSize * 0.48, starSize * 0.48, -rot * 1.6),
                    new ColorRgba(1.0, 1.0, 1.0, 0.92)));

                if (data.ShowOrbitalArcs && isChorus)
                {
                    double r = data.SparkleSizePx * 0.95 + 10.0 * audioPulse;
                    double baseAng = timeSec * 2.1;
                    const int arcSegs = 10;
                    const double arcSpan = Math.PI * 0.72;
                    for (int s = 0; s < arcSegs; s++)
                    {
                        double a0 = baseAng + (s / (double)arcSegs) * arcSpan;
                        double a1 = baseAng + ((s + 1) / (double)arcSegs) * arcSpan;
                        double fadeArc = Math.Sin((s + 0.5) / arcSegs * Math.PI);
                        segments.Add(new Segment(
                            new Point2(pos.X + Math.Cos(a0) * r, pos.Y + Math.Sin(a0) * r),
                            new Point2(pos.X + Math.Cos(a1) * r, pos.Y + Math.Sin(a1) * r),
                            2.2,
                            WithAlpha(colA, 0.85 * fadeArc)));

                        double b0 = a0 + Math.PI;
                        double b1 = a1 + Math.PI;
                        segments.Add(new Segment(
                            new Point2(pos.X + Math.Cos(b0) * r, pos.Y + Math.Sin(b0) * r),
                            new Point2(pos.X + Math.Cos(b1) * r, pos.Y + Math.Sin(b1) * r),
                            2.2,
                            WithAlpha(colB, 0.85 * fadeArc)));
                    }
                }
            }
        }

        output.DrawPaths(SparklesOut, stars.Count == 0 ? ImmutableArray<VectorVisual>.Empty : stars.ToImmutable(), OverlayLayer.AboveText);
        output.DrawSegments(ArcsOut, segments.Count == 0 ? ImmutableArray<Segment>.Empty : segments.ToImmutable(), OverlayLayer.AboveText);
    }

    private static ImmutableArray<GraphBindingValue> BuildBindingTable(
        GraphHandle graph,
        ColorRgba primary,
        ColorRgba secondary,
        double maxSlice)
    {
        var builder = ImmutableArray.CreateBuilder<GraphBindingValue>(SliceSteps + 1);
        for (int i = 0; i <= SliceSteps; i++)
        {
            double frac = i / (double)SliceSteps;
            var paramsVal = new ParameterValues([
                new("primaryFallback", new ParameterValue.Color(primary)),
                new("secondaryFallback", new ParameterValue.Color(secondary)),
                new("sliceStrength", new ParameterValue.Number(Math.Clamp(maxSlice * frac, 0.0, 1.0))),
            ]);
            builder.Add(new GraphBindingValue(
                graph,
                paramsVal,
                GraphUniformValues.Empty,
                GraphTransformValues.Empty));
        }
        return builder.ToImmutable();
    }

    private static Affine2 BuildCenteredAffine(Point2 center, double width, double height, double rotRad)
    {
        double sx = Math.Max(0.05, width);
        double sy = Math.Max(0.05, height);
        double cos = Math.Cos(rotRad);
        double sin = Math.Sin(rotRad);
        double a = sx * cos;
        double b = sx * sin;
        double c = -sy * sin;
        double d = sy * cos;
        double tx = center.X - (a * 0.5 + c * 0.5);
        double ty = center.Y - (b * 0.5 + d * 0.5);
        return new Affine2(a, b, c, d, tx, ty);
    }

    private static ColorRgba ShiftColor(ColorRgba c)
        => new(
            Math.Clamp(c.Red * 0.65 + 0.35, 0.0, 1.0),
            Math.Clamp(c.Green * 0.58 + 0.42, 0.0, 1.0),
            Math.Clamp(c.Blue * 0.85 + 0.15, 0.0, 1.0),
            c.Alpha);

    private static ColorRgba WithAlpha(ColorRgba c, double alpha)
        => new(c.Red, c.Green, c.Blue, Math.Clamp(alpha, 0.0, 1.0));

    private static ColorRgba LerpColor(ColorRgba a, ColorRgba b, double t, double alpha)
    {
        double k = Math.Clamp(t, 0.0, 1.0);
        return new ColorRgba(
            Math.Clamp(a.Red + (b.Red - a.Red) * k, 0.0, 1.0),
            Math.Clamp(a.Green + (b.Green - a.Green) * k, 0.0, 1.0),
            Math.Clamp(a.Blue + (b.Blue - a.Blue) * k, 0.0, 1.0),
            Math.Clamp(alpha, 0.0, 1.0));
    }
}
