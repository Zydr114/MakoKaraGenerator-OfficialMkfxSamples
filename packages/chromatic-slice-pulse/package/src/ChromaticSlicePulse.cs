using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record ChromaticSlicePulseData(
    int SliceCount,
    double MaxOffsetPx,
    long PulseDurationUs,
    double SliceRandomness,
    double SafePaddingPx,
    ImmutableDictionary<TokenId, ulong> TokenSeeds) : PreparedEffect;

/// <summary>
/// 唱字切片错位脉冲（SDK 2.10 重构）：
/// 仅在每个音节起唱瞬间的 120~200ms 内申请 RequestReplacement，使用 Mesh.FragmentsPadded
/// 横向切分为 4~8 条带留边水平切片并施加确定性错位抖动与迅速合拢；静止时段跳过接管，保持原字逐像素清晰。
/// </summary>
public sealed class ChromaticSlicePulse : IPureKaraokeEffect<ChromaticSlicePulseData>, IPureVisualEffect<ChromaticSlicePulseData>
{
    public ChromaticSlicePulseData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        int sliceCount = Math.Clamp((int)Math.Round(p.GetNumber("sliceCount")), 4, 8);
        double maxOffsetPx = Math.Clamp(p.GetNumber("maxOffsetPx"), 2.0, 48.0);
        long pulseDurationUs = (long)Math.Round(Math.Clamp(p.GetNumber("pulseDurationMs"), 120.0, 200.0) * 1000.0);
        double sliceRandomness = Math.Clamp(p.GetNumber("sliceRandomness"), 0.0, 1.0);
        double safePaddingPx = Math.Clamp(p.GetNumber("safePaddingPx"), 16.0, 80.0);

        var seedMap = ImmutableDictionary.CreateBuilder<TokenId, ulong>();
        var srcTokens = source.Content.Tokens;
        for (int i = 0; i < srcTokens.Length; i++)
            seedMap[srcTokens[i].Id] = (ulong)i + 1UL;

        return new ChromaticSlicePulseData(
            sliceCount,
            maxOffsetPx,
            pulseDurationUs,
            sliceRandomness,
            safePaddingPx,
            seedMap.ToImmutable());
    }

    public void Evaluate(in TextFrame frame, ChromaticSlicePulseData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;
        if (tokens.Length == 0 || geometries.Length == 0)
            return;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            var load = frame.GeometryIndex.GetLineLoad(token.BindingId);
            if (load is null || load.Phase == TextLinePhase.ExitReplica)
                continue;

            if (token.Performance.TimeRange is not { IsValid: true } tr)
                continue;

            if (frame.TimeUs < tr.StartUs || frame.TimeUs >= tr.StartUs + data.PulseDurationUs)
                continue;

            var geom = FindGeometry(geometries, token.WithRuby);
            if (geom is null
                || !geom.BaseGeometry.CanTransformIndependently
                || geom.BaseGeometry.InkBounds is null)
            {
                continue;
            }

            output.RequestReplacement(token.WithRuby);
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, ChromaticSlicePulseData data, VisualOutput output)
    {
        var granted = frame.Replacements.GrantedTargets;
        if (granted.Length == 0)
            return;

        var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
        int rows = data.SliceCount;
        double pad = data.SafePaddingPx;

        for (int i = 0; i < granted.Length; i++)
        {
            TextTarget target = granted[i];
            var surface = frame.TextSurfaces.Get(target, TextSurfaceParts.All);
            Rect2 r = surface.Bounds;
            if (r.Width <= 0.0 || r.Height <= 0.0)
            {
                output.ReplaceWithMesh(target, Mesh.Grid(new Rect2(0, 0, 1, 1), 1, 1), surface);
                continue;
            }

            FrameToken? matched = FindTokenForTarget(tokens, target);
            if (matched is not { Performance.TimeRange: { IsValid: true } tr })
            {
                output.ReplaceWithMesh(target, Mesh.Grid(r, 1, 1), surface);
                continue;
            }

            double u = Math.Clamp((frame.TimeUs - tr.StartUs) / (double)data.PulseDurationUs, 0.0, 1.0);
            if (u <= 0.001 || u >= 0.999)
            {
                output.ReplaceWithMesh(target, Mesh.Grid(r, 1, 1), surface);
                continue;
            }

            // Sharp burst right after onset, snapping cleanly back to 0 at end of 120~200ms pulse
            double env = Math.Sin(Math.PI * u) * Math.Pow(1.0 - u, 0.35);
            ulong baseSeed = data.TokenSeeds.ContainsKey(matched.TokenId)
                ? data.TokenSeeds[matched.TokenId]
                : (ulong)(tr.StartUs & 0x7FFF_FFFFL) + 1UL;

            var transforms = ImmutableArray.CreateBuilder<Affine2>(rows);
            var opacities = ImmutableArray.CreateBuilder<double>(rows);

            for (int s = 0; s < rows; s++)
            {
                ulong sliceSeed = baseSeed * 131UL + (ulong)s * 37UL + 7UL;
                double rDir = frame.Random.GetUnitDouble("slice-dir", sliceSeed);
                double rAmp = frame.Random.GetUnitDouble("slice-amp", sliceSeed);
                double rPhase = frame.Random.GetUnitDouble("slice-phase", sliceSeed);

                double sign = ((s & 1) == 0 ? 1.0 : -1.0) * (rDir < 0.25 ? -1.0 : 1.0);
                double ampScale = (1.0 - data.SliceRandomness * 0.45) + data.SliceRandomness * 0.85 * rAmp;
                double osc = Math.Sin(u * Math.PI * 2.5 + rPhase * Math.PI * 1.6 * data.SliceRandomness);
                double burst = 0.65 * Math.Sign(osc == 0.0 ? 1.0 : osc) * Math.Sqrt(Math.Abs(osc)) + 0.35 * osc;

                double dx = sign * data.MaxOffsetPx * env * ampScale * burst;
                double dy = (s - (rows - 1) * 0.5) * 1.4 * env * (0.4 + 0.6 * data.SliceRandomness);

                transforms.Add(Affine2.Translation(dx, dy));
                opacities.Add(Math.Clamp(1.0 - 0.14 * env * (1.0 - rAmp), 0.75, 1.0));
            }

            Rect2 sample = new Rect2(r.Left - pad, r.Top - pad, r.Right + pad, r.Bottom + pad);
            Mesh2D mesh = Mesh.FragmentsPadded(
                r,
                sample,
                columns: 1,
                rows: rows,
                transforms.MoveToImmutable(),
                opacities.MoveToImmutable());
            output.ReplaceWithMesh(target, mesh, surface);
        }
    }

    private static FrameToken? FindTokenForTarget(ImmutableArray<FrameToken> tokens, TextTarget target)
    {
        for (int i = 0; i < tokens.Length; i++)
        {
            if (tokens[i].WithRuby == target)
                return tokens[i];
        }
        return null;
    }

    private static TokenGeometrySample? FindGeometry(ImmutableArray<TokenGeometrySample> geometries, TokenFamilyTarget target)
    {
        for (int i = 0; i < geometries.Length; i++)
        {
            if (geometries[i].WithRuby == target)
                return geometries[i];
        }
        return null;
    }
}
