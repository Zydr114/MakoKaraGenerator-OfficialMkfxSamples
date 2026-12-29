using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record NeonCircuitTracesData(
    double TraceLengthPx,
    double TraceWidthPx,
    double PulseSpeed,
    ColorRgba TraceColor,
    ColorRgba PulseColor,
    double ViaRadiusPx,
    double PeakScale,
    Mesh2D DiamondMesh,
    ImmutableArray<GlowValue> GlowTable) : PreparedEffect;

public sealed class NeonCircuitTraces : IPureKaraokeEffect<NeonCircuitTracesData>, IPureVisualEffect<NeonCircuitTracesData>
{
    private const int GlowSteps = 32;
    private const long EnterDurationUs = 280_000L;

    private static readonly OutputId TracesOutput = new("traces");
    private static readonly OutputId ViasOutput = new("vias");
    private static readonly OutputId PulsesOutput = new("pulses");
    private static readonly OutputId InnerBusOutput = new("innerBus");

    public NeonCircuitTracesData Declare(DeclareContext source)
    {
        double traceLengthPx = Math.Clamp(source.Parameters.GetNumber("traceLengthPx"), 18.0, 140.0);
        double traceWidthPx = Math.Clamp(source.Parameters.GetNumber("traceWidthPx"), 1.0, 6.0);
        double pulseSpeed = Math.Clamp(source.Parameters.GetNumber("pulseSpeed"), 0.3, 3.0);
        ColorRgba traceColor = source.Parameters.GetColor("traceColor");
        ColorRgba pulseColor = source.Parameters.GetColor("pulseColor");
        double viaRadiusPx = Math.Clamp(source.Parameters.GetNumber("viaRadiusPx"), 1.5, 8.0);
        double peakScale = Math.Clamp(source.Parameters.GetNumber("peakScale"), 1.0, 1.35);
        double glowOpacity = Math.Clamp(source.Parameters.GetNumber("glowOpacity"), 0.0, 1.0);

        Mesh2D diamondMesh = BuildPulseDiamondMesh(traceColor, pulseColor);

        ImmutableArray<GlowValue> glowTable = ImmutableArray<GlowValue>.Empty;
        if (glowOpacity > 0.001)
        {
            var glowBuilder = ImmutableArray.CreateBuilder<GlowValue>(GlowSteps + 1);
            for (int i = 0; i <= GlowSteps; i++)
            {
                double t = i / (double)GlowSteps;
                glowBuilder.Add(new GlowValue(traceColor, Math.Clamp(glowOpacity * t, 0.0, 1.0), 10.0 * t + 2.0, spreadPx: 1.2 * t));
            }
            glowTable = glowBuilder.MoveToImmutable();
        }

        return new NeonCircuitTracesData(
            traceLengthPx,
            traceWidthPx,
            pulseSpeed,
            traceColor,
            pulseColor,
            viaRadiusPx,
            peakScale,
            diamondMesh,
            glowTable)
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(TracesOutput, VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
                new VisualOutputDeclaration(ViasOutput, VisualPrimitiveKind.Dots, OverlayLayer.BehindText),
                new VisualOutputDeclaration(PulsesOutput, VisualPrimitiveKind.Instances, VisualLayer.BehindText, 8192),
                new VisualOutputDeclaration(InnerBusOutput, VisualPrimitiveKind.Ribbon, VisualLayer.BetweenStrokeAndFill, 4096),
            ],
        };
    }

    private static Mesh2D BuildPulseDiamondMesh(ColorRgba traceColor, ColorRgba pulseColor)
    {
        ColorRgba coreCol = ColorRgba.Lerp(pulseColor, ColorRgba.White, 0.55).WithAlpha(1.0);
        ColorRgba rimCol = ColorRgba.Lerp(traceColor, pulseColor, 0.5).WithAlpha(Math.Clamp(pulseColor.Alpha * 0.92, 0.0, 1.0));

        var verts = ImmutableArray.Create(
            new Vertex2(new Vector2(0.0, 0.0), new Vector2(0.5, 0.5), coreCol),
            new Vertex2(new Vector2(8.0, 0.0), new Vector2(1.0, 0.5), rimCol),
            new Vertex2(new Vector2(0.0, -3.6), new Vector2(0.5, 0.0), rimCol),
            new Vertex2(new Vector2(-8.0, 0.0), new Vector2(0.0, 0.5), rimCol),
            new Vertex2(new Vector2(0.0, 3.6), new Vector2(0.5, 1.0), rimCol));

        var indices = ImmutableArray.Create(
            0, 1, 2,
            0, 2, 3,
            0, 3, 4,
            0, 4, 1);

        return new Mesh2D(verts, indices);
    }

    public void Evaluate(in TextFrame frame, NeonCircuitTracesData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var loads = frame.LineLoads;
        var geometries = frame.Geometry;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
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
            {
                double u = Math.Clamp(load.ExitProgress, 0.0, 1.0);
                double alpha = Math.Clamp(1.0 - u * u, 0.0, 1.0);
                output.MultiplyOpacity(token.WithRuby, alpha);
                if (alpha > 0.001)
                {
                    output.AppendTransform(token.WithRuby, Affine2.Translation(0.0, 8.0 * u));
                }
                continue;
            }

            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);
            long revealUs = pres?.RevealTimeUs ?? 0L;
            long enterElapsed = frame.TimeUs - revealUs;
            if (enterElapsed < EnterDurationUs)
            {
                double u = Math.Clamp(enterElapsed / (double)EnterDurationUs, 0.0, 1.0);
                double ease = Ease.OutCubic(u);
                output.MultiplyOpacity(token.WithRuby, ease);
                output.AppendTransform(token.WithRuby, Affine2.Translation(12.0 * (1.0 - ease), 0.0));
            }

            if (!token.Performance.IsCurrent || token.Performance.Progress is not { } progress)
                continue;

            double envelope = Math.Sin(Math.Clamp(progress, 0.0, 1.0) * Math.PI);
            if (envelope <= 1e-4)
                continue;

            for (int g = 0; g < geometries.Length; g++)
            {
                var geometry = geometries[g];
                if (geometry.WithRuby != token.WithRuby || !geometry.BaseGeometry.CanTransformIndependently)
                    continue;

                if (data.PeakScale > 1.001)
                {
                    double scale = Math.Max(0.05, 1.0 + (data.PeakScale - 1.0) * envelope);
                    double liftFactor = Math.Clamp((data.PeakScale - 1.0) / 0.06, 0.0, 1.5);
                    Point2 pivot = geometry.BaseGeometry.AdvanceBounds.Center;
                    output.AppendTransform(token.WithRuby,
                        Affine2.Translation(0.0, -3.0 * liftFactor * envelope).Compose(Affine2.ScaleAt(scale, pivot)));
                }

                if (!data.GlowTable.IsEmpty)
                {
                    int bucket = Math.Clamp((int)Math.Round(envelope * GlowSteps), 1, GlowSteps);
                    output.SetGlow(token.WithRuby, TextState.Sung, data.GlowTable[bucket]);
                }
                break;
            }
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, NeonCircuitTracesData data, VisualOutput output)
    {
        var lines = frame.FinalGeometry.Lines;
        var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
        var tokenGeoms = frame.FinalGeometry.Tokens;

        var traceSegs = ImmutableArray.CreateBuilder<Segment>();
        var viaDots = ImmutableArray.CreateBuilder<Dot>();
        var pulseTransforms = ImmutableArray.CreateBuilder<Affine2>();

        LineGeometrySample? primaryLine = null;
        double primaryCursorLocalX = 0.0;
        bool hasActiveCursor = false;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (!token.Performance.IsCurrent && !token.Performance.IsSung)
                continue;

            if (token.Performance.TimeRange is not { } timeRange)
                continue;

            int geomIdx = -1;
            for (int g = 0; g < tokenGeoms.Length; g++)
            {
                if (tokenGeoms[g].WithRuby == token.WithRuby)
                {
                    geomIdx = g;
                    break;
                }
            }
            if (geomIdx < 0)
                continue;

            var tokSample = tokenGeoms[geomIdx];
            var baseGeom = tokSample.BaseGeometry;
            Rect2 adv = baseGeom.AdvanceBounds;
            if (adv.Width < 2.0)
                continue;
            double topAnchorY = tokSample.Ruby.Length > 0
                ? (tokSample.FamilyGeometry.InkBounds is { } famInk ? famInk.Top - 3.0 : adv.Top - 18.0)
                : adv.Top + 2.0;

            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);
            double lineFade = 1.0;
            if (pres?.HideTimeUs is { } hideUs && frame.TimeUs >= hideUs)
            {
                double exitU = Math.Clamp((frame.TimeUs - hideUs) / 950_000.0, 0.0, 1.0);
                lineFade = Math.Clamp(1.0 - exitU * exitU, 0.0, 1.0);
            }
            if (lineFade <= 0.02)
                continue;

            double ageSec = Math.Max(0.0, (frame.TimeUs - timeRange.StartUs) / 1_000_000.0);
            double progress = token.Performance.Progress is { } p ? Math.Clamp(p, 0.0, 1.0) : 1.0;
            bool isHot = token.Performance.IsCurrent || ageSec < 1.3;

            if (token.Performance.IsCurrent && primaryLine is null)
            {
                for (int l = 0; l < lines.Length; l++)
                {
                    if (lines[l].Target.LineId == token.LineId && lines[l].Target.BindingId == token.BindingId)
                    {
                        primaryLine = lines[l];
                        primaryCursorLocalX = adv.Left + adv.Width * progress;
                        hasActiveCursor = true;
                        break;
                    }
                }
            }

            // Radiate 2 orthogonal + 45-deg chamfered PCB traces from baseline corners
            double baselineY = baseGeom.Baseline.Y;
            double drawFrac = token.Performance.IsCurrent ? Ease.OutCubic(Math.Clamp(progress * 1.45, 0.0, 1.0)) : 1.0;
            double afterglow = isHot ? (token.Performance.IsCurrent ? 1.0 : Math.Clamp(1.0 - (ageSec - 0.35) / 1.15, 0.32, 1.0)) : 0.28;
            double traceAlpha = Math.Clamp(data.TraceColor.Alpha * afterglow * lineFade, 0.0, 1.0);
            ColorRgba segCol = data.TraceColor.WithAlpha(traceAlpha);

            for (int branch = 0; branch < 2; branch++)
            {
                bool goDown = ((i + branch) & 1) == 0;
                double dirY = goDown ? 1.0 : -1.0;
                double dirX = (branch == 0) ? -1.0 : 1.0;

                double anchorX = (branch == 0) ? (adv.Left + 3.0) : (adv.Right - 3.0);
                double anchorY = goDown ? (baselineY + 3.0) : topAnchorY;

                double randLen = 0.78 + 0.42 * frame.Random.GetUnitDouble("trace_len", (ulong)(i * 11 + branch));
                double stubLen = (10.0 + 6.0 * (i % 2)) * randLen;
                double diagLen = (12.0 + 6.0 * ((i + branch) % 3)) * randLen;
                double runLen = Math.Max(8.0, data.TraceLengthPx * randLen - stubLen - diagLen);

                Point2 p0 = baseGeom.MapPoint(new Point2(anchorX, anchorY));
                Point2 p1 = baseGeom.MapPoint(new Point2(anchorX, anchorY + dirY * stubLen));
                Point2 p2 = baseGeom.MapPoint(new Point2(anchorX + dirX * diagLen, anchorY + dirY * (stubLen + diagLen)));
                Point2 p3 = baseGeom.MapPoint(new Point2(anchorX + dirX * (diagLen + runLen), anchorY + dirY * (stubLen + diagLen)));

                double l01 = Distance(p0, p1);
                double l12 = Distance(p1, p2);
                double l23 = Distance(p2, p3);
                double totalLen = l01 + l12 + l23;
                if (totalLen < 2.0)
                    continue;

                double activeLen = totalLen * drawFrac;
                AppendPartialPolyline(traceSegs, p0, p1, p2, p3, l01, l12, l23, activeLen, data.TraceWidthPx, segCol);

                // Junction via dot at chamfer knee p1
                if (activeLen > l01)
                {
                    viaDots.Add(new Dot(p1, data.ViaRadiusPx * 0.62, segCol));
                }

                // Terminal circular solder pad via (outer copper pad + bright inner core)
                if (drawFrac >= 0.92)
                {
                    double padScale = isHot ? 1.0 : 0.80;
                    viaDots.Add(new Dot(p3, data.ViaRadiusPx * padScale, segCol));
                    viaDots.Add(new Dot(p3, data.ViaRadiusPx * 0.45 * padScale,
                        data.PulseColor.WithAlpha(Math.Clamp(traceAlpha * 1.1, 0.0, 1.0))));
                }

                // Glowing data-pulse diamond racing along the chamfered path
                if (isHot && drawFrac > 0.25)
                {
                    double phase = (ageSec * data.PulseSpeed + (i * 0.19 + branch * 0.47)) % 1.0;
                    double pulseDist = phase * activeLen;
                    PolySample sample = SamplePolyline(p0, p1, p2, p3, l01, l12, l23, pulseDist);
                    Point2 pos = sample.Position;
                    Vector2 tangent = sample.Tangent;

                    double dScale = Math.Max(0.45, (0.75 + 0.35 * Math.Sin(phase * Math.PI)) * lineFade);
                    pulseTransforms.Add(new Affine2(
                        tangent.X * dScale,
                        tangent.Y * dScale,
                        -tangent.Y * dScale,
                        tangent.X * dScale,
                        pos.X,
                        pos.Y));
                }
            }
        }

        // Internal cyberpunk circuit pulse bar inside the active line (BetweenStrokeAndFill)
        if (primaryLine is null && lines.Length > 0)
        {
            primaryLine = lines[0];
            primaryCursorLocalX = primaryLine.BaseGeometry.AdvanceBounds.Left + primaryLine.BaseGeometry.AdvanceBounds.Width * 0.25;
        }

        if (primaryLine is not null)
        {
            Rect2 lineAdv = primaryLine.BaseGeometry.AdvanceBounds;
            double centerY = primaryLine.ProgressPath.CenterY;
            double leftX = lineAdv.Left;
            double rightX = hasActiveCursor
                ? Math.Clamp(primaryCursorLocalX, leftX + 6.0, lineAdv.Right)
                : Math.Min(lineAdv.Right, leftX + Math.Max(12.0, lineAdv.Width * 0.15));

            if (rightX - leftX >= 6.0)
            {
                double midX = leftX + (rightX - leftX) * 0.55;
                Point2 r0 = primaryLine.BaseGeometry.MapPoint(new Point2(leftX, centerY));
                Point2 r1 = primaryLine.BaseGeometry.MapPoint(new Point2(midX, centerY));
                Point2 r2 = primaryLine.BaseGeometry.MapPoint(new Point2(rightX, centerY));

                double busAlpha = hasActiveCursor ? 0.52 : 0.22;
                ColorRgba busCol = ColorRgba.Lerp(data.TraceColor, data.PulseColor, 0.45).WithAlpha(busAlpha);
                output.DrawRibbon(
                    InnerBusOutput,
                    ImmutableArray.Create(r0, r1, r2),
                    6.5,
                    busCol,
                    primaryLine.Target);
            }
        }

        output.DrawSegments(
            TracesOutput,
            traceSegs.Count == 0 ? ImmutableArray<Segment>.Empty : traceSegs.ToImmutable(),
            OverlayLayer.BehindText);

        output.DrawDots(
            ViasOutput,
            viaDots.Count == 0 ? ImmutableArray<Dot>.Empty : viaDots.ToImmutable(),
            OverlayLayer.BehindText);

        output.DrawInstances(
            PulsesOutput,
            data.DiamondMesh,
            pulseTransforms.Count == 0 ? ImmutableArray<Affine2>.Empty : pulseTransforms.ToImmutable());
    }

    private static double Distance(Point2 a, Point2 b)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static void AppendPartialPolyline(
        ImmutableArray<Segment>.Builder segs,
        Point2 p0, Point2 p1, Point2 p2, Point2 p3,
        double l01, double l12, double l23,
        double maxLen, double width, ColorRgba col)
    {
        if (maxLen <= 0.5)
            return;

        if (maxLen <= l01)
        {
            double t = maxLen / Math.Max(1e-4, l01);
            segs.Add(new Segment(p0, LerpPoint(p0, p1, t), width, col));
            return;
        }
        segs.Add(new Segment(p0, p1, width, col));

        double rem = maxLen - l01;
        if (rem <= l12)
        {
            double t = rem / Math.Max(1e-4, l12);
            segs.Add(new Segment(p1, LerpPoint(p1, p2, t), width, col));
            return;
        }
        segs.Add(new Segment(p1, p2, width, col));

        rem -= l12;
        if (rem > 0.5)
        {
            double t = Math.Clamp(rem / Math.Max(1e-4, l23), 0.0, 1.0);
            segs.Add(new Segment(p2, LerpPoint(p2, p3, t), width, col));
        }
    }

    private readonly record struct PolySample(Point2 Position, Vector2 Tangent);

    private static PolySample SamplePolyline(
        Point2 p0, Point2 p1, Point2 p2, Point2 p3,
        double l01, double l12, double l23,
        double dist)
    {
        if (dist <= l01)
        {
            double t = Math.Clamp(dist / Math.Max(1e-4, l01), 0.0, 1.0);
            return new PolySample(LerpPoint(p0, p1, t), UnitDir(p0, p1));
        }
        double rem = dist - l01;
        if (rem <= l12)
        {
            double t = Math.Clamp(rem / Math.Max(1e-4, l12), 0.0, 1.0);
            return new PolySample(LerpPoint(p1, p2, t), UnitDir(p1, p2));
        }
        rem -= l12;
        double t3 = Math.Clamp(rem / Math.Max(1e-4, l23), 0.0, 1.0);
        return new PolySample(LerpPoint(p2, p3, t3), UnitDir(p2, p3));
    }

    private static Point2 LerpPoint(Point2 a, Point2 b, double t)
        => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

    private static Vector2 UnitDir(Point2 a, Point2 b)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        return len < 1e-4 ? new Vector2(1.0, 0.0) : new Vector2(dx / len, dy / len);
    }
}
