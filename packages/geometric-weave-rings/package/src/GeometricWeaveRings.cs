using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record GeometricWeaveRingsData(
    string WeaveStyle,
    int RingCount,
    ColorRgba LineColor,
    double BeatExpand,
    double FallbackBpm,
    ImmutableArray<AudioRhythmEvent> Beats) : PreparedEffect;

public sealed class GeometricWeaveRings
    : IPureKaraokeEffect<GeometricWeaveRingsData>,
      IPureVisualEffect<GeometricWeaveRingsData>
{
    private const int MaxLineSlots = 4;
    private const int RingSegments = 56;
    private const long EnterFadeUs = 260_000L;
    private const long ExitFadeUs = 320_000L;
    private const long BeatLifeUs = 1_150_000L;
    private const double Tau = Math.PI * 2.0;

    private static readonly ImmutableArray<OutputId> RingOutputs =
    [
        new OutputId("ring-0"),
        new OutputId("ring-1"),
        new OutputId("ring-2"),
        new OutputId("ring-3"),
    ];

    private static readonly ImmutableArray<OutputId> WeaveOutputs =
    [
        new OutputId("weave-0"),
        new OutputId("weave-1"),
        new OutputId("weave-2"),
        new OutputId("weave-3"),
    ];

    private readonly record struct BeatPulse(double Progress, double Strength, int Index);

    public GeometricWeaveRingsData Declare(DeclareContext source)
    {
        string weaveStyle = source.Parameters.GetEnum("weaveStyle");
        int ringCount = (int)Math.Clamp(source.Parameters.GetInteger("ringCount"), 1L, 5L);
        ColorRgba lineColor = source.Parameters.GetColor("lineColor");
        double beatExpand = Math.Clamp(source.Parameters.GetNumber("beatExpand"), 0.0, 0.8);
        double fallbackBpm = Math.Clamp(source.Parameters.GetNumber("fallbackBpm"), 60.0, 200.0);

        ImmutableArray<AudioRhythmEvent> beats = source.Audio.Rhythm.Availability == AudioAvailability.Available
            ? source.Audio.Rhythm.Beats()
            : ImmutableArray<AudioRhythmEvent>.Empty;

        return new GeometricWeaveRingsData(weaveStyle, ringCount, lineColor, beatExpand, fallbackBpm, beats)
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(RingOutputs[0], VisualPrimitiveKind.Polyline, VisualLayer.BehindLine, 256),
                new VisualOutputDeclaration(RingOutputs[1], VisualPrimitiveKind.Polyline, VisualLayer.BehindLine, 256),
                new VisualOutputDeclaration(RingOutputs[2], VisualPrimitiveKind.Polyline, VisualLayer.BehindLine, 256),
                new VisualOutputDeclaration(RingOutputs[3], VisualPrimitiveKind.Polyline, VisualLayer.BehindLine, 256),
                new VisualOutputDeclaration(WeaveOutputs[0], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 8192),
                new VisualOutputDeclaration(WeaveOutputs[1], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 8192),
                new VisualOutputDeclaration(WeaveOutputs[2], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 8192),
                new VisualOutputDeclaration(WeaveOutputs[3], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 8192),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, GeometricWeaveRingsData data, TextOutput output)
    {
        // Pure BehindLine geometric rings & weave: zero text transforms or opacity modifications.
    }

    public void EvaluateVisuals(in VisualFrame frame, GeometricWeaveRingsData data, VisualOutput output)
    {
        var lines = frame.FinalGeometry.Lines;
        var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
        var tokenGeoms = frame.FinalGeometry.Tokens;
        double tSec = frame.TimeUs / 1_000_000.0;

        BeatPulse latestBeat = ResolveLatestBeat(frame.TimeUs, data);
        double beatKick = latestBeat.Progress >= 0.0
            ? Math.Exp(-latestBeat.Progress * 3.2) * latestBeat.Strength
            : 0.0;

        int slot = 0;
        for (int i = 0; i < lines.Length && slot < MaxLineSlots; i++)
        {
            var line = lines[i];
            if (line.BaseGeometry.IsClipped)
                continue;

            Rect2 localBounds = line.BaseGeometry.InkBounds ?? line.BaseGeometry.AdvanceBounds;
            if (localBounds.Width <= 2.0 || localBounds.Height <= 2.0)
                continue;

            Rect2 worldRect = line.BaseGeometry.ProjectBounds(localBounds);
            if (!double.IsFinite(worldRect.Left) || !double.IsFinite(worldRect.Right) ||
                !double.IsFinite(worldRect.Top) || !double.IsFinite(worldRect.Bottom))
                continue;
            if (worldRect.Width <= 4.0 || worldRect.Height <= 4.0)
                continue;

            double lineAlpha = ComputeLineEnvelope(frame, line.Target.BindingId);
            if (lineAlpha <= 0.005)
                continue;

            Point2 lineCenter = new((worldRect.Left + worldRect.Right) * 0.5, (worldRect.Top + worldRect.Bottom) * 0.5);
            Point2 activeAnchor = ResolveActiveAnchor(line.Target.BindingId, tokens, tokenGeoms, lineCenter);

            double lineH = Math.Max(36.0, worldRect.Height);
            double baseRadius = Math.Clamp(lineH * 1.15, 48.0, 118.0);
            double expandScale = 1.0 + data.BeatExpand * beatKick;

            // 1. Primary concentric hero ring via DrawPolyline (VisualLayer.BehindLine)
            double heroR = baseRadius * expandScale;
            var ringPts = ImmutableArray.CreateBuilder<Point2>(RingSegments + 1);
            for (int s = 0; s <= RingSegments; s++)
            {
                double ang = (s / (double)RingSegments) * Tau + tSec * 0.35;
                ringPts.Add(new Point2(activeAnchor.X + Math.Cos(ang) * heroR, activeAnchor.Y + Math.Sin(ang) * heroR));
            }
            double heroAlpha = Math.Clamp(data.LineColor.Alpha * lineAlpha * (0.48 + 0.34 * beatKick), 0.0, 1.0);
            output.DrawPolyline(
                RingOutputs[slot],
                ringPts.MoveToImmutable(),
                1.5,
                data.LineColor.WithAlpha(heroAlpha),
                line.Target);

            // 2. Additional concentric rings + 5-state geometric weave motifs via DrawMesh2D
            var verts = ImmutableArray.CreateBuilder<Vertex2>(2048);
            var indices = ImmutableArray.CreateBuilder<int>(6144);

            for (int r = 1; r < data.RingCount; r++)
            {
                double ratio = r switch
                {
                    1 => 0.68,
                    2 => 1.32,
                    3 => 1.62,
                    _ => 0.44,
                };
                double ringR = baseRadius * ratio * (1.0 + data.BeatExpand * beatKick * (0.65 + 0.20 * r));
                double ringAlpha = Math.Clamp(data.LineColor.Alpha * lineAlpha * (0.36 - 0.04 * r + 0.22 * beatKick), 0.05, 0.85);
                double startAng = (r % 2 == 0 ? 1.0 : -1.0) * tSec * (0.28 + 0.08 * r) + r * 0.8;
                double sweepAng = r % 2 == 0 ? Tau * 0.84 : -Tau * 0.72;
                AppendSmoothArc(verts, indices, activeAnchor, ringR, startAng, sweepAng, width: 1.3, data.LineColor.WithAlpha(ringAlpha));
            }

            // Emit rhythmic 5-state weave motif driven by recent beat (or deterministic fallback BPM)
            if (latestBeat.Progress >= 0.0 && latestBeat.Progress < 1.0)
            {
                int mode = data.WeaveStyle switch
                {
                    "orbital" => 0,
                    "lattice" => 1,
                    "bracket" => 2,
                    "crosshair" => 3,
                    _ => latestBeat.Index % 5,
                };

                EmitWeaveMotif(
                    verts,
                    indices,
                    mode,
                    latestBeat.Progress,
                    latestBeat.Strength,
                    lineAlpha,
                    worldRect,
                    lineCenter,
                    activeAnchor,
                    baseRadius * expandScale,
                    data.LineColor);
            }

            // Subtle horizontal axis rail connecting line ends
            double railPad = 36.0;
            ColorRgba railCore = data.LineColor.WithAlpha(Math.Clamp(data.LineColor.Alpha * lineAlpha * 0.26, 0.0, 1.0));
            ColorRgba railEdge = data.LineColor.WithAlpha(0.0);
            AppendLineSegment(verts, indices, new Point2(worldRect.Left - railPad, lineCenter.Y), new Point2(worldRect.Left - 8.0, lineCenter.Y), 1.1, railEdge, railCore);
            AppendLineSegment(verts, indices, new Point2(worldRect.Right + 8.0, lineCenter.Y), new Point2(worldRect.Right + railPad, lineCenter.Y), 1.1, railCore, railEdge);

            Mesh2D weaveMesh = verts.Count > 0 && indices.Count >= 3
                ? new Mesh2D(verts.ToImmutable(), indices.ToImmutable())
                : new Mesh2D(ImmutableArray<Vertex2>.Empty, ImmutableArray<int>.Empty);
            output.DrawMesh2D(WeaveOutputs[slot], weaveMesh, line.Target);

            slot++;
        }
    }

    private static BeatPulse ResolveLatestBeat(long timeUs, GeometricWeaveRingsData data)
    {
        if (!data.Beats.IsEmpty)
        {
            int idx = UpperBoundBeat(data.Beats, timeUs) - 1;
            if (idx >= 0)
            {
                AudioRhythmEvent ev = data.Beats[idx];
                long ageUs = timeUs - ev.TimeUs;
                if (ageUs >= 0L && ageUs < BeatLifeUs)
                {
                    double u = Math.Clamp(ageUs / (double)BeatLifeUs, 0.0, 1.0);
                    return new BeatPulse(u, Math.Clamp(ev.Strength, 0.35, 1.0), idx);
                }
            }
            return new BeatPulse(-1.0, 0.0, 0);
        }

        // Deterministic fallbackBpm grid when audio track or rhythm analysis is absent
        long periodUs = Math.Max(200_000L, (long)Math.Round(60_000_000.0 / data.FallbackBpm));
        long safeTimeUs = Math.Max(0L, timeUs);
        int beatIdx = (int)(safeTimeUs / periodUs);
        long beatStartUs = beatIdx * periodUs;
        long ageFallbackUs = safeTimeUs - beatStartUs;
        double uFallback = Math.Clamp(ageFallbackUs / (double)Math.Min(BeatLifeUs, periodUs * 2L), 0.0, 1.0);
        double strength = (beatIdx % 4 == 0) ? 0.92 : 0.68;
        return new BeatPulse(uFallback, strength, beatIdx);
    }

    private static int UpperBoundBeat(ImmutableArray<AudioRhythmEvent> beats, long timeUs)
    {
        int lo = 0;
        int hi = beats.Length;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (beats[mid].TimeUs <= timeUs)
                lo = mid + 1;
            else
                hi = mid;
        }
        return lo;
    }

    private static void EmitWeaveMotif(
        ImmutableArray<Vertex2>.Builder verts,
        ImmutableArray<int>.Builder indices,
        int mode,
        double beatU,
        double strength,
        double lineAlpha,
        Rect2 worldRect,
        Point2 lineCenter,
        Point2 anchor,
        double radius,
        ColorRgba lineColor)
    {
        double trimStart = SmoothStep5(Math.Clamp((beatU - 0.10) / 0.90, 0.0, 1.0));
        double trimEnd = Math.Sin(Math.Clamp(beatU / 0.86, 0.0, 1.0) * (Math.PI * 0.5));
        double fadeIn = SmoothStep5(Math.Clamp(beatU / 0.14, 0.0, 1.0));
        double fadeOut = SmoothStep5(Math.Clamp((1.0 - beatU) / 0.36, 0.0, 1.0));
        double alpha = Math.Clamp(lineColor.Alpha * lineAlpha * fadeIn * fadeOut * (0.55 + 0.35 * strength), 0.0, 1.0);
        if (alpha <= 0.01 || trimEnd <= trimStart + 0.01)
            return;

        ColorRgba col = lineColor.WithAlpha(alpha);
        switch (mode)
        {
            case 0:
            {
                // Orbital segmented dash arcs
                const int dashes = 4;
                double slotStep = 1.0 / dashes;
                for (int d = 0; d < dashes; d++)
                {
                    double a0 = Math.Max(trimStart, d * slotStep);
                    double a1 = Math.Min(trimEnd, d * slotStep + slotStep * 0.56);
                    if (a1 <= a0 + 0.015)
                        continue;
                    double ang0 = 0.4 + Tau * 0.85 * a0;
                    double ang1 = 0.4 + Tau * 0.85 * a1;
                    AppendSmoothArc(verts, indices, anchor, radius * 1.18, ang0, ang1 - ang0, 1.5, col);
                }
                break;
            }
            case 1:
            {
                // Bilateral split tangent lines above and below line center
                double halfLen = Math.Max(radius * 1.25, worldRect.Width * 0.38);
                double yOff = radius * 0.68;
                Point2 r0 = new(anchor.X + halfLen * trimStart, lineCenter.Y - yOff);
                Point2 r1 = new(anchor.X + halfLen * trimEnd, lineCenter.Y - yOff);
                Point2 l0 = new(anchor.X - halfLen * trimStart, lineCenter.Y + yOff);
                Point2 l1 = new(anchor.X - halfLen * trimEnd, lineCenter.Y + yOff);
                AppendLineSegment(verts, indices, r0, r1, 1.4, col, col);
                AppendLineSegment(verts, indices, l0, l1, 1.4, col, col);
                break;
            }
            case 2:
            {
                // Opposing corner brackets framing the active anchor
                double bx = radius * 0.95;
                double by = radius * 0.72;
                double arm = radius * 0.55;
                Point2 tlCorner = new(anchor.X - bx, lineCenter.Y - by);
                Point2 brCorner = new(anchor.X + bx, lineCenter.Y + by);
                AppendLineSegment(verts, indices, tlCorner, new Point2(tlCorner.X + arm * (trimEnd - trimStart), tlCorner.Y), 1.4, col, col);
                AppendLineSegment(verts, indices, tlCorner, new Point2(tlCorner.X, tlCorner.Y + arm * (trimEnd - trimStart)), 1.4, col, col);
                AppendLineSegment(verts, indices, brCorner, new Point2(brCorner.X - arm * (trimEnd - trimStart), brCorner.Y), 1.4, col, col);
                AppendLineSegment(verts, indices, brCorner, new Point2(brCorner.X, brCorner.Y - arm * (trimEnd - trimStart)), 1.4, col, col);
                break;
            }
            case 3:
            {
                // Crosshair reticle lines passing behind active syllable
                double spanX = radius * 1.25;
                double spanY = radius * 0.95;
                AppendLineSegment(verts, indices, new Point2(anchor.X - spanX * trimEnd, anchor.Y), new Point2(anchor.X - spanX * trimStart, anchor.Y), 1.3, col, col);
                AppendLineSegment(verts, indices, new Point2(anchor.X + spanX * trimStart, anchor.Y), new Point2(anchor.X + spanX * trimEnd, anchor.Y), 1.3, col, col);
                AppendLineSegment(verts, indices, new Point2(anchor.X, anchor.Y - spanY * trimEnd), new Point2(anchor.X, anchor.Y - spanY * trimStart), 1.3, col, col);
                AppendLineSegment(verts, indices, new Point2(anchor.X, anchor.Y + spanY * trimStart), new Point2(anchor.X, anchor.Y + spanY * trimEnd), 1.3, col, col);
                break;
            }
            default:
            {
                // Dual counter-sweeping precision arcs
                AppendSmoothArc(verts, indices, anchor, radius * 0.86, Math.PI * 0.25 + Tau * 0.7 * trimStart, Tau * 0.7 * (trimEnd - trimStart), 1.6, col);
                AppendSmoothArc(verts, indices, anchor, radius * 1.12, -Math.PI * 0.75 - Tau * 0.6 * trimStart, -Tau * 0.6 * (trimEnd - trimStart), 1.2, col.WithAlpha(alpha * 0.75));
                break;
            }
        }
    }

    private static void AppendSmoothArc(
        ImmutableArray<Vertex2>.Builder verts,
        ImmutableArray<int>.Builder indices,
        Point2 center,
        double radius,
        double startAng,
        double sweepAng,
        double width,
        ColorRgba color)
    {
        double absSweep = Math.Abs(sweepAng);
        if (absSweep <= 0.03 || radius <= 2.0 || color.Alpha <= 0.005)
            return;

        int steps = Math.Clamp((int)Math.Ceiling(absSweep / Tau * 48.0), 8, 64);
        double halfW = Math.Max(0.4, width * 0.5);
        int baseV = verts.Count;

        for (int s = 0; s <= steps; s++)
        {
            double u = s / (double)steps;
            double ang = startAng + sweepAng * u;
            double cos = Math.Cos(ang);
            double sin = Math.Sin(ang);

            double endFade = Math.Clamp(Math.Min(u, 1.0 - u) * 8.0, 0.0, 1.0);
            double a = absSweep >= Tau * 0.98 ? color.Alpha : color.Alpha * endFade;
            ColorRgba vc = color.WithAlpha(Math.Clamp(a, 0.0, 1.0));

            verts.Add(new Vertex2(new Vector2(center.X + cos * (radius - halfW), center.Y + sin * (radius - halfW)), new Vector2(u, 0.0), vc));
            verts.Add(new Vertex2(new Vector2(center.X + cos * (radius + halfW), center.Y + sin * (radius + halfW)), new Vector2(u, 1.0), vc));
        }

        for (int s = 0; s < steps; s++)
        {
            int v0 = baseV + s * 2;
            indices.Add(v0); indices.Add(v0 + 1); indices.Add(v0 + 3);
            indices.Add(v0); indices.Add(v0 + 3); indices.Add(v0 + 2);
        }
    }

    private static void AppendLineSegment(
        ImmutableArray<Vertex2>.Builder verts,
        ImmutableArray<int>.Builder indices,
        Point2 p0,
        Point2 p1,
        double width,
        ColorRgba c0,
        ColorRgba c1)
    {
        double dx = p1.X - p0.X;
        double dy = p1.Y - p0.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len <= 0.5)
            return;

        double halfW = Math.Max(0.35, width * 0.5);
        double nx = -dy / len * halfW;
        double ny = dx / len * halfW;

        int v0 = verts.Count;
        verts.Add(new Vertex2(new Vector2(p0.X - nx, p0.Y - ny), new Vector2(0.0, 0.0), c0));
        verts.Add(new Vertex2(new Vector2(p0.X + nx, p0.Y + ny), new Vector2(0.0, 1.0), c0));
        verts.Add(new Vertex2(new Vector2(p1.X + nx, p1.Y + ny), new Vector2(1.0, 1.0), c1));
        verts.Add(new Vertex2(new Vector2(p1.X - nx, p1.Y - ny), new Vector2(1.0, 0.0), c1));

        indices.Add(v0); indices.Add(v0 + 1); indices.Add(v0 + 2);
        indices.Add(v0); indices.Add(v0 + 2); indices.Add(v0 + 3);
    }

    private static Point2 ResolveActiveAnchor(
        BindingId bindingId,
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geoms,
        Point2 fallback)
    {
        for (int i = 0; i < tokens.Length; i++)
        {
            var tok = tokens[i];
            if (tok.BindingId != bindingId || !tok.Performance.IsCurrent)
                continue;
            for (int g = 0; g < geoms.Length; g++)
            {
                if (geoms[g].WithRuby == tok.WithRuby)
                    return geoms[g].BaseGeometry.MapPoint(geoms[g].BaseGeometry.AdvanceBounds.Center);
            }
        }
        return fallback;
    }

    private static double ComputeLineEnvelope(in VisualFrame frame, BindingId bindingId)
    {
        SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(bindingId);
        if (pres is null)
            return 1.0;

        double enterAlpha = 1.0;
        long enterElapsed = frame.TimeUs - pres.RevealTimeUs;
        if (enterElapsed < EnterFadeUs)
            enterAlpha = Ease.OutCubic(Math.Clamp(enterElapsed / (double)EnterFadeUs, 0.0, 1.0));

        double exitAlpha = 1.0;
        if (pres.HideTimeUs is { } hideUs && frame.TimeUs >= hideUs)
        {
            double u = Math.Clamp((frame.TimeUs - hideUs) / (double)ExitFadeUs, 0.0, 1.0);
            exitAlpha = Math.Clamp(1.0 - u * u, 0.0, 1.0);
        }

        return Math.Clamp(enterAlpha * exitAlpha, 0.0, 1.0);
    }

    private static double SmoothStep5(double t)
    {
        double x = Math.Clamp(t, 0.0, 1.0);
        return x * x * x * (x * (x * 6.0 - 15.0) + 10.0);
    }
}
