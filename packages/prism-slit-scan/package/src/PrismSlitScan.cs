using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record PrismSlitScanData(
    int SlitCount,
    double WaveAmplitudePx,
    double WaveWidthRatio,
    double PrismOffsetPx,
    double PrismOpacity,
    double PaddingPx,
    ImmutableArray<int> QuadIndices) : PreparedEffect;

public sealed class PrismSlitScan : IPureKaraokeEffect<PrismSlitScanData>, IPureVisualEffect<PrismSlitScanData>
{
    private readonly record struct SlitTransform(double Env, double Dy, double ScaleX, double Tx);

    private static readonly OutputId CyanGhostOut = new("prism-cyan");
    private static readonly OutputId MagentaGhostOut = new("prism-magenta");

    public PrismSlitScanData Declare(DeclareContext source)
    {
        int slitCount = (int)Math.Clamp(source.Parameters.GetInteger("slitCount"), 8L, 48L);
        double waveAmplitudePx = source.Parameters.GetNumber("waveAmplitudePx");
        double waveWidthRatio = Math.Clamp(source.Parameters.GetNumber("waveWidthRatio"), 0.08, 0.60);
        double prismOffsetPx = source.Parameters.GetNumber("prismOffsetPx");
        double prismOpacity = Math.Clamp(source.Parameters.GetNumber("prismOpacity"), 0.0, 1.0);
        double paddingPx = Math.Clamp(source.Parameters.GetNumber("paddingPx"), 16.0, 96.0);

        var idxBuilder = ImmutableArray.CreateBuilder<int>(slitCount * 6);
        for (int s = 0; s < slitCount; s++)
        {
            int v = s * 4;
            idxBuilder.Add(v + 0);
            idxBuilder.Add(v + 1);
            idxBuilder.Add(v + 2);
            idxBuilder.Add(v + 0);
            idxBuilder.Add(v + 2);
            idxBuilder.Add(v + 3);
        }

        int maxVerts = slitCount * 4;
        return new PrismSlitScanData(
            slitCount,
            waveAmplitudePx,
            waveWidthRatio,
            prismOffsetPx,
            prismOpacity,
            paddingPx,
            idxBuilder.MoveToImmutable())
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(CyanGhostOut, VisualPrimitiveKind.TextSurface, VisualLayer.BehindText, maxVerts),
                new VisualOutputDeclaration(MagentaGhostOut, VisualPrimitiveKind.TextSurface, VisualLayer.BehindText, maxVerts),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, PrismSlitScanData data, TextOutput output)
    {
        var loads = frame.LineLoads;
        var tokens = frame.Presentations.TokensInBinding;
        for (int i = 0; i < loads.Length; i++)
        {
            var line = loads[i];
            if (line.Phase == TextLinePhase.ExitReplica)
                continue;
            GeometrySample? geom = frame.GeometryIndex.Get(line.Target);
            if (geom is null || geom.DrawUnits.IsEmpty)
                continue;
            if (!HasNearActiveSinging(frame.TimeUs, line.Line.BindingId, tokens))
                continue;
            output.RequestReplacement(line.Target);
        }
    }

    private static bool HasNearActiveSinging(long timeUs, BindingId bindingId, ImmutableArray<FrameToken> tokens)
    {
        long minStart = long.MaxValue;
        long maxEnd = long.MinValue;
        bool hasTimed = false;
        for (int i = 0; i < tokens.Length; i++)
        {
            var tok = tokens[i];
            if (tok.BindingId != bindingId)
                continue;
            if (tok.Performance.TimeRange is { } tr)
            {
                hasTimed = true;
                if (tr.StartUs < minStart) minStart = tr.StartUs;
                if (tr.EndUs > maxEnd) maxEnd = tr.EndUs;
            }
        }
        return hasTimed && maxEnd > minStart && timeUs >= minStart - 80_000L && timeUs <= maxEnd + 160_000L;
    }

    private static double ComputeWaveCenterU(in VisualFrame frame, TextTarget target, Rect2 inkBounds)
    {
        if (target is not TextTarget.Line lineTarget)
            return -0.5;

        BindingId targetBinding = lineTarget.Value.BindingId;
        var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
        var tokenGeoms = frame.FinalGeometry.Tokens;

        long minStart = long.MaxValue;
        long maxEnd = long.MinValue;
        bool hasAnyTimed = false;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (token.BindingId != targetBinding)
                continue;

            if (token.Performance.TimeRange is { } tr)
            {
                hasAnyTimed = true;
                if (tr.StartUs < minStart) minStart = tr.StartUs;
                if (tr.EndUs > maxEnd) maxEnd = tr.EndUs;
            }

            if (token.Performance.IsCurrent && token.Performance.Progress is { } p)
            {
                double clampedP = Math.Clamp(p, 0.0, 1.0);
                for (int g = 0; g < tokenGeoms.Length; g++)
                {
                    if (tokenGeoms[g].WithRuby != token.WithRuby)
                        continue;

                    Rect2 tBounds = tokenGeoms[g].BaseGeometry.ProjectBounds(tokenGeoms[g].BaseGeometry.AdvanceBounds);
                    double cursorX = tBounds.Left + tBounds.Width * clampedP;
                    return Math.Clamp((cursorX - inkBounds.Left) / Math.Max(1.0, inkBounds.Width), -0.15, 1.15);
                }
            }
        }

        if (!hasAnyTimed || maxEnd <= minStart)
            return -0.5;

        if (frame.TimeUs < minStart)
            return -0.5;
        if (frame.TimeUs >= maxEnd)
            return 1.5;

        return (frame.TimeUs - minStart) / (double)(maxEnd - minStart);
    }

    private static double WarpEdgeU(double u, double waveCenterU, double waveWidthRatio)
    {
        double dist = (u - waveCenterU) / waveWidthRatio;
        double env = Math.Exp(-dist * dist * 2.2);
        // Continuous monotonic horizontal breathing compression with zero inter-slit gaps
        return u - 0.16 * waveWidthRatio * dist * env;
    }

    private static SlitTransform ComputeSlitTransform(
        int slitIndex,
        int slitCount,
        Rect2 r,
        double waveCenterU,
        double waveWidthRatio,
        double waveAmplitudePx,
        double timeSec)
    {
        double uLeft = slitIndex / (double)slitCount;
        double uRight = (slitIndex + 1) / (double)slitCount;
        double uMid = 0.5 * (uLeft + uRight);

        double dist = (uMid - waveCenterU) / waveWidthRatio;
        double env = Math.Exp(-dist * dist * 2.2);
        if (env < 0.008)
            return new SlitTransform(0.0, 0.0, 1.0, 0.0);

        double origLeft = r.Left + r.Width * uLeft;
        double origRight = r.Left + r.Width * uRight;
        double origW = Math.Max(1e-4, origRight - origLeft);

        double warpedLeft = r.Left + r.Width * WarpEdgeU(uLeft, waveCenterU, waveWidthRatio);
        double warpedRight = r.Left + r.Width * WarpEdgeU(uRight, waveCenterU, waveWidthRatio);

        double scaleX = Math.Max(0.25, (warpedRight - warpedLeft) / origW);
        double tx = warpedLeft - scaleX * origLeft;
        double dy = waveAmplitudePx * env * Math.Sin(dist * Math.PI * 0.90 + timeSec * 4.2);

        return new SlitTransform(env, dy, scaleX, tx);
    }

    private static Mesh2D BuildPrismGhostMesh(
        Rect2 r,
        Rect2 sample,
        int slitCount,
        double waveCenterU,
        double waveWidthRatio,
        double waveAmplitudePx,
        double timeSec,
        double offsetX,
        double offsetY,
        ColorRgba baseTint,
        ImmutableArray<int> indices)
    {
        var verts = ImmutableArray.CreateBuilder<Vertex2>(slitCount * 4);
        double sliceW = r.Width / slitCount;

        for (int s = 0; s < slitCount; s++)
        {
            SlitTransform st = ComputeSlitTransform(s, slitCount, r, waveCenterU, waveWidthRatio, waveAmplitudePx, timeSec);

            double x0 = s == 0 ? sample.Left : r.Left + sliceW * s;
            double x1 = s == slitCount - 1 ? sample.Right : r.Left + sliceW * (s + 1);
            double y0 = sample.Top;
            double y1 = sample.Bottom;

            double u0 = (x0 - r.Left) / r.Width;
            double u1 = (x1 - r.Left) / r.Width;
            double v0 = (y0 - r.Top) / r.Height;
            double v1 = (y1 - r.Top) / r.Height;

            double tx = st.Tx + offsetX * st.Env;
            double ty = st.Dy + offsetY * st.Env;

            double px0 = st.ScaleX * x0 + tx;
            double px1 = st.ScaleX * x1 + tx;
            double py0 = y0 + ty;
            double py1 = y1 + ty;

            double alpha = Math.Clamp(baseTint.Alpha * st.Env, 0.0, 1.0);
            ColorRgba col = new(baseTint.Red, baseTint.Green, baseTint.Blue, alpha);

            verts.Add(new Vertex2(new Vector2(px0, py0), new Vector2(u0, v0), col));
            verts.Add(new Vertex2(new Vector2(px1, py0), new Vector2(u1, v0), col));
            verts.Add(new Vertex2(new Vector2(px1, py1), new Vector2(u1, v1), col));
            verts.Add(new Vertex2(new Vector2(px0, py1), new Vector2(u0, v1), col));
        }

        return new Mesh2D(verts.MoveToImmutable(), indices);
    }

    public void EvaluateVisuals(in VisualFrame frame, PrismSlitScanData data, VisualOutput output)
    {
        var granted = frame.Replacements.GrantedTargets;
        double timeSec = frame.TimeUs * 1e-6;

        TextSurface? bestSurface = null;
        Rect2 bestR = default;
        Rect2 bestSample = default;
        double bestWaveCenterU = -0.5;
        double bestScore = 0.0;

        for (int t = 0; t < granted.Length; t++)
        {
            TextTarget target = granted[t];
            TextSurface surface = frame.TextSurfaces.Get(target, TextSurfaceParts.All);
            Rect2 r = surface.Bounds;
            if (r.Width <= 0.0 || r.Height <= 0.0)
            {
                output.ReplaceWithMesh(target, Mesh.Grid(new Rect2(0, 0, 1, 1), 1, 1), surface);
                continue;
            }

            double waveCenterU = ComputeWaveCenterU(frame, target, r);
            if (waveCenterU < -0.35 || waveCenterU > 1.35)
            {
                output.ReplaceWithMesh(target, Mesh.Grid(r, 1, 1), surface);
                continue;
            }

            double pad = data.PaddingPx;
            Rect2 sample = new(r.Left - pad, r.Top - pad, r.Right + pad, r.Bottom + pad);

            var transforms = ImmutableArray.CreateBuilder<Affine2>(data.SlitCount);
            double maxEnv = 0.0;

            for (int s = 0; s < data.SlitCount; s++)
            {
                SlitTransform st = ComputeSlitTransform(s, data.SlitCount, r, waveCenterU, data.WaveWidthRatio, data.WaveAmplitudePx, timeSec);
                if (st.Env > maxEnv)
                    maxEnv = st.Env;

                transforms.Add(new Affine2(st.ScaleX, 0.0, 0.0, 1.0, st.Tx, st.Dy));
            }

            Mesh2D mesh = Mesh.FragmentsPadded(r, sample, data.SlitCount, 1, transforms.MoveToImmutable());
            output.ReplaceWithMesh(target, mesh, surface);

            if (maxEnv > bestScore)
            {
                bestScore = maxEnv;
                bestSurface = surface;
                bestR = r;
                bestSample = sample;
                bestWaveCenterU = waveCenterU;
            }
        }

        if (bestSurface is { } activeSurface && bestScore > 0.04 && data.PrismOpacity > 0.01 && data.PrismOffsetPx > 0.1)
        {
            Mesh2D cyanMesh = BuildPrismGhostMesh(
                bestR,
                bestSample,
                data.SlitCount,
                bestWaveCenterU,
                data.WaveWidthRatio,
                data.WaveAmplitudePx,
                timeSec,
                -data.PrismOffsetPx,
                -0.25 * data.PrismOffsetPx,
                new ColorRgba(0.08, 0.94, 1.0, data.PrismOpacity),
                data.QuadIndices);

            Mesh2D magentaMesh = BuildPrismGhostMesh(
                bestR,
                bestSample,
                data.SlitCount,
                bestWaveCenterU,
                data.WaveWidthRatio,
                data.WaveAmplitudePx,
                timeSec,
                data.PrismOffsetPx,
                0.25 * data.PrismOffsetPx,
                new ColorRgba(1.0, 0.14, 0.78, data.PrismOpacity),
                data.QuadIndices);

            output.DrawMesh2D(CyanGhostOut, cyanMesh, activeSurface);
            output.DrawMesh2D(MagentaGhostOut, magentaMesh, activeSurface);
        }
    }
}
