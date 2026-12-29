using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record FacetedFoldBreatheData(
    int Columns,
    double FoldAmplitudePx,
    double BreathRate,
    bool IsStepped,
    double PaddingPx) : PreparedEffect;

public sealed class FacetedFoldBreathe
    : IPureKaraokeEffect<FacetedFoldBreatheData>,
      IPureVisualEffect<FacetedFoldBreatheData>
{
    private const long RampInUs = 100_000L;
    private const long RampOutUs = 160_000L;

    public FacetedFoldBreatheData Declare(DeclareContext source)
    {
        string gridEnum = source.Parameters.GetEnum("gridLayout");
        int columns = string.Equals(gridEnum, "2x2", StringComparison.Ordinal) ? 2 : 4;
        double foldAmplitudePx = Math.Clamp(source.Parameters.GetNumber("foldAmplitudePx"), 0.0, 24.0);
        double breathRate = Math.Clamp(source.Parameters.GetNumber("breathRate"), 0.2, 5.0);
        string modeEnum = source.Parameters.GetEnum("foldMode");
        bool isStepped = string.Equals(modeEnum, "stepped", StringComparison.Ordinal);
        double paddingPx = Math.Clamp(source.Parameters.GetNumber("paddingPx"), 16.0, 96.0);

        return new FacetedFoldBreatheData(columns, foldAmplitudePx, breathRate, isStepped, paddingPx);
    }

    public void Evaluate(in TextFrame frame, FacetedFoldBreatheData data, TextOutput output)
    {
        if (data.FoldAmplitudePx <= 0.05)
            return;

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

            if (ComputeLineActivityEnvelope(frame.TimeUs, line.Line.BindingId, tokens) <= 0.005)
                continue;

            output.RequestReplacement(line.Target);
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, FacetedFoldBreatheData data, VisualOutput output)
    {
        var granted = frame.Replacements.GrantedTargets;
        if (granted.IsEmpty)
            return;

        var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
        double timeSec = frame.TimeUs * 1e-6;

        for (int t = 0; t < granted.Length; t++)
        {
            TextTarget target = granted[t];
            TextSurface surface = frame.TextSurfaces.Get(target, TextSurfaceParts.All);
            Rect2 r = surface.Bounds;
            if (r.Width <= 1.0 || r.Height <= 1.0)
            {
                output.ReplaceWithMesh(target, Mesh.Grid(new Rect2(0, 0, 1, 1), 1, 1), surface);
                continue;
            }

            if (target is not TextTarget.Line lineTarget)
            {
                output.ReplaceWithMesh(target, Mesh.Grid(r, 1, 1), surface);
                continue;
            }

            double env = ComputeLineActivityEnvelope(frame.TimeUs, lineTarget.Value.BindingId, tokens);
            if (env <= 0.005)
            {
                output.ReplaceWithMesh(target, Mesh.Grid(r, 1, 1), surface);
                continue;
            }

            double pad = data.PaddingPx;
            Rect2 sample = new(r.Left - pad, r.Top - pad, r.Right + pad, r.Bottom + pad);
            int cols = data.Columns;
            const int rows = 2;

            double breathOsc = 0.68 + 0.32 * Math.Sin(timeSec * data.BreathRate * Math.PI * 2.0);
            double activeAmp = data.FoldAmplitudePx * env * breathOsc;

            Mesh2D mesh = data.IsStepped
                ? BuildSteppedMesh(r, sample, cols, rows, activeAmp, timeSec, data.BreathRate)
                : BuildValleyMesh(r, sample, cols, rows, activeAmp, env * breathOsc);

            output.ReplaceWithMesh(target, mesh, surface);
        }
    }

    private static Mesh2D BuildValleyMesh(
        Rect2 r,
        Rect2 sample,
        int cols,
        int rows,
        double foldY,
        double breathEnv)
    {
        double cellW = Math.Max(1.0, r.Width / cols);
        double midY = r.Center.Y;
        double midX = r.Center.X;
        double halfW = Math.Max(1.0, 0.5 * r.Width);

        // Seamless vertical scale & chevron shear centered on midY so internal horizontal seam stays watertight
        double scaleY = Math.Clamp(1.0 - 0.12 * breathEnv, 0.72, 1.0);
        double chevronSlope = Math.Clamp(foldY / Math.Max(20.0, r.Height), 0.0, 0.25) * 0.85;
        double accordionMax = Math.Min(cellW * 0.18, foldY * 0.60);

        var moves = ImmutableArray.CreateBuilder<Affine2>(cols * rows);

        for (int ro = 0; ro < rows; ro++)
        {
            double cShear = ro == 0 ? chevronSlope : -chevronSlope;

            for (int c = 0; c < cols; c++)
            {
                double x0 = r.Left + c * cellW;
                double x1 = r.Left + (c + 1) * cellW;

                double seamLeftX = x0 - accordionMax * ((x0 - midX) / halfW) * breathEnv;
                double seamRightX = x1 - accordionMax * ((x1 - midX) / halfW) * breathEnv;
                double scaleX = Math.Max(0.65, (seamRightX - seamLeftX) / cellW);
                double tx = seamLeftX - scaleX * x0 - cShear * midY;

                double z0 = ComputeSeamElevation(c, cols, foldY);
                double z1 = ComputeSeamElevation(c + 1, cols, foldY);
                double slopeY = (z1 - z0) / cellW;
                double ty = midY * (1.0 - scaleY) + z0 - slopeY * x0;

                moves.Add(new Affine2(scaleX, slopeY, cShear, scaleY, tx, ty));
            }
        }

        return Mesh.FragmentsPadded(r, sample, cols, rows, moves.MoveToImmutable());
    }

    private static Mesh2D BuildSteppedMesh(
        Rect2 r,
        Rect2 sample,
        int cols,
        int rows,
        double foldY,
        double timeSec,
        double breathRate)
    {
        double cellW = Math.Max(1.0, r.Width / cols);
        double cellH = Math.Max(1.0, r.Height / rows);
        var moves = ImmutableArray.CreateBuilder<Affine2>(cols * rows);

        for (int ro = 0; ro < rows; ro++)
        {
            for (int c = 0; c < cols; c++)
            {
                double phase = timeSec * breathRate * Math.PI * 2.0 + c * 0.85 + ro * Math.PI * 0.5;
                double wave = Math.Sin(phase);
                double sign = ((c + ro) % 2 == 0) ? 1.0 : -1.0;

                double cx = r.Left + (c + 0.5) * cellW;
                double cy = r.Top + (ro + 0.5) * cellH;

                double sx = Math.Clamp(1.0 + 0.04 * wave, 0.82, 1.15);
                double sy = Math.Clamp(1.0 - 0.045 * wave, 0.82, 1.15);
                double shearY = sign * Math.Clamp(foldY / Math.Max(40.0, r.Width), 0.0, 0.09);
                double dx = sign * foldY * 0.32 * wave;
                double dy = sign * foldY * 0.78 * (0.55 + 0.45 * wave);

                double tx = cx + dx - (sx * cx);
                double ty = cy + dy - (shearY * cx + sy * cy);

                moves.Add(new Affine2(sx, shearY, 0.0, sy, tx, ty));
            }
        }

        return Mesh.FragmentsPadded(r, sample, cols, rows, moves.MoveToImmutable());
    }

    private static double ComputeSeamElevation(int seamIndex, int cols, double foldY)
    {
        if (cols == 2)
        {
            // Symmetric central valley V-fold
            return seamIndex == 1 ? foldY : -0.25 * foldY;
        }

        // 4x2 symmetric W-fold crease
        return seamIndex switch
        {
            0 => -0.35 * foldY,
            1 => 0.85 * foldY,
            2 => -1.0 * foldY,
            3 => 0.85 * foldY,
            _ => -0.35 * foldY,
        };
    }

    private static double ComputeLineActivityEnvelope(long timeUs, BindingId bindingId, ImmutableArray<FrameToken> tokens)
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

        if (!hasTimed || maxEnd <= minStart)
            return 0.0;

        if (timeUs < minStart - RampInUs || timeUs > maxEnd + RampOutUs)
            return 0.0;

        double inEnv = timeUs < minStart
            ? Ease.OutCubic(Math.Clamp((timeUs - (minStart - RampInUs)) / (double)RampInUs, 0.0, 1.0))
            : 1.0;

        double outEnv = timeUs > maxEnd
            ? 1.0 - (0.5 - 0.5 * Math.Cos(Math.PI * Math.Clamp((timeUs - maxEnd) / (double)RampOutUs, 0.0, 1.0)))
            : 1.0;

        return Math.Clamp(inEnv * outEnv, 0.0, 1.0);
    }
}
