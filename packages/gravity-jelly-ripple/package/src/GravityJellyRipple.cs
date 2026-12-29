using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record GravityJellyRippleData(
    double RippleRadiusPx,
    double JellyAmplitudePx,
    double WaveSpeedPx,
    double GlossSigma,
    double GlossIntensity,
    ColorRgba SheenColor,
    MaterialValue SheenMaterial,
    ImmutableArray<GraphBindingValue> GlossTable) : PreparedEffect;

/// <summary>
/// 果冻涟漪波导（SDK 2.10 优化版 · hybrid）：
/// 唱响音节在字心激发 Deform.Bulge + Deform.Wave 膨胀波并向左右邻字传导衰减涟漪；
/// 仅对处于波峰态的字族局部 BindGraph 绽放 Q 弹柔光，图尾串联全画布 outputBounds 单位 Transform（fit）防止同行其余文字被裁切；
/// 入场前与 ExitReplica 退场期完全透传。
/// </summary>
public sealed class GravityJellyRipple : IPureKaraokeEffect<GravityJellyRippleData>
{
    private const int TableSteps = 16;

    public GravityJellyRippleData Declare(DeclareContext source)
    {
        double rippleRadiusPx = Math.Clamp(source.Parameters.GetNumber("rippleRadiusPx"), 80.0, 900.0);
        double jellyAmplitudePx = Math.Clamp(source.Parameters.GetNumber("jellyAmplitudePx"), 0.0, 22.0);
        double waveSpeedPx = Math.Clamp(source.Parameters.GetNumber("waveSpeedPx"), 120.0, 1800.0);
        double glossSigma = Math.Clamp(source.Parameters.GetNumber("glossSigma"), 0.0, 10.0);
        double glossIntensity = Math.Clamp(source.Parameters.GetNumber("glossIntensity"), 0.0, 1.0);
        ColorRgba sheenColor = source.Parameters.GetColor("sheenColor");

        MaterialValue sheenMaterial = MaterialValue.Solid(sheenColor);
        GraphHandle glossGraph = source.Resources.GetGraph("jelly-gloss");
        Rect2 canvasBounds = new(0.0, 0.0, source.CanvasSize.X, source.CanvasSize.Y);
        var fitTransform = new GraphTransformValues(
            [new("fit", new GraphTransformValue(Affine2.Identity, canvasBounds))]);

        var tableBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(TableSteps + 1);
        for (int i = 0; i <= TableSteps; i++)
        {
            double k = i / (double)TableSteps;
            double sigma = glossSigma * k;
            double intensity = glossIntensity * k;
            var gp = new ParameterValues(
            [
                new("glossSigma", new ParameterValue.Number(sigma)),
                new("glossIntensity", new ParameterValue.Number(intensity)),
                new("sheenColor", new ParameterValue.Color(sheenColor)),
            ]);
            tableBuilder.Add(new GraphBindingValue(glossGraph, gp, GraphUniformValues.Empty, fitTransform));
        }

        return new GravityJellyRippleData(
            rippleRadiusPx,
            jellyAmplitudePx,
            waveSpeedPx,
            glossSigma,
            glossIntensity,
            sheenColor,
            sheenMaterial,
            tableBuilder.MoveToImmutable());
    }

    public void Evaluate(in TextFrame frame, GravityJellyRippleData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var loads = frame.LineLoads;

        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            if (load.Phase == TextLinePhase.ExitReplica)
                continue;

            var families = frame.GeometryIndex.GetFamilies(load.Target);
            if (families.IsEmpty)
                continue;

            EvaluateActiveLine(in frame, load, families, tokens, data, output);
        }
    }

    private static void EvaluateActiveLine(
        in TextFrame frame,
        TextLineLoad load,
        ImmutableArray<TokenGeometrySample> families,
        ImmutableArray<FrameToken> tokens,
        GravityJellyRippleData data,
        TextOutput output)
    {
        int count = families.Length;
        bool hasGloss = data.GlossSigma > 1e-3 || data.GlossIntensity > 1e-3;

        for (int i = 0; i < count; i++)
        {
            var family = families[i];
            Point2 myCenter = family.BaseGeometry.AdvanceBounds.Center;
            double dx = 0.0;
            double dy = 0.0;
            double sx = 1.0;
            double sy = 1.0;
            double waveAmp = 0.0;
            double bulgeStrength = 0.0;
            double sheenAlpha = 0.0;
            double crestGlossWeight = 0.0;

            for (int t = 0; t < tokens.Length; t++)
            {
                var tok = tokens[t];
                if (tok.BindingId != load.Line.BindingId)
                    continue;
                if (tok.Performance.TimeRange is not { } tr || frame.TimeUs < tr.StartUs)
                    continue;

                double dtSec = (frame.TimeUs - tr.StartUs) / 1_000_000.0;
                if (dtSec > 1.35)
                    continue;

                if (tok.WithRuby == family.WithRuby)
                {
                    if (tok.Performance.IsCurrent && tok.Performance.Progress is { } prog)
                    {
                        double env = Math.Sin(Math.Clamp(prog, 0.0, 1.0) * Math.PI);
                        double squash = Math.Sin(Math.Clamp(prog, 0.0, 1.0) * Math.PI * 2.0) * (1.0 - prog);
                        dy -= 7.0 * env;
                        sx += 0.12 * env + 0.08 * squash;
                        sy += 0.10 * env - 0.08 * squash;
                        bulgeStrength = Math.Max(bulgeStrength, 0.28 * env);
                        sheenAlpha += 0.45 * env;
                        if (env > crestGlossWeight)
                            crestGlossWeight = env;
                    }
                    continue;
                }

                int srcIdx = FindFamilyIndex(families, tok.WithRuby);
                if (srcIdx < 0)
                    continue;

                Point2 srcCenter = families[srcIdx].BaseGeometry.AdvanceBounds.Center;
                double deltaX = myCenter.X - srcCenter.X;
                double deltaY = myCenter.Y - srcCenter.Y;
                double dist = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
                if (dist > data.RippleRadiusPx || dist < 1e-3)
                    continue;

                double waveFront = data.WaveSpeedPx * dtSec;
                double ringDelta = dist - waveFront;
                double sigma = Math.Max(32.0, data.RippleRadiusPx * 0.26);
                double spatialAtten = Math.Exp(-dist / Math.Max(50.0, data.RippleRadiusPx * 0.65));
                double timeAtten = Math.Exp(-dtSec * 2.8);
                double waveEnv = Math.Exp(-(ringDelta * ringDelta) / (2.0 * sigma * sigma)) * spatialAtten * timeAtten;

                if (waveEnv > 0.015)
                {
                    double dirX = deltaX / dist;
                    double dirY = deltaY / dist;
                    double osc = Math.Cos(ringDelta * 0.045);

                    dx += dirX * data.JellyAmplitudePx * 1.15 * waveEnv * Math.Max(0.2, osc);
                    dy += dirY * data.JellyAmplitudePx * 0.45 * waveEnv - data.JellyAmplitudePx * 0.65 * waveEnv * Math.Sin(dtSec * 14.0 - dist * 0.03);
                    sx += 0.06 * waveEnv * osc;
                    sy -= 0.05 * waveEnv * osc;
                    waveAmp += data.JellyAmplitudePx * 0.78 * waveEnv;
                    sheenAlpha += 0.50 * waveEnv;
                    if (waveEnv * 0.75 > crestGlossWeight)
                        crestGlossWeight = waveEnv * 0.75;
                }
            }

            if (family.BaseGeometry.CanTransformIndependently && family.BaseGeometry.InkBounds is not null)
            {
                double safeWaveAmp = Math.Clamp(waveAmp, 0.0, 16.0);
                if (safeWaveAmp > 0.15)
                {
                    output.AppendDeformer(
                        family.WithRuby,
                        Deform.Wave(safeWaveAmp, 0.045, phase: (frame.TimeUs / 130_000.0) - myCenter.X * 0.025));
                }

                double safeBulge = Math.Clamp(bulgeStrength, 0.0, 0.42);
                if (safeBulge > 0.01)
                {
                    double bulgeRadius = Math.Max(42.0, family.BaseGeometry.AdvanceBounds.Width * 0.85);
                    output.AppendDeformer(
                        family.WithRuby,
                        Deform.Bulge(new Point2(0.0, 0.0), bulgeRadius, safeBulge));
                }

                if (Math.Abs(dx) > 1e-4 || Math.Abs(dy) > 1e-4 || Math.Abs(sx - 1.0) > 1e-4 || Math.Abs(sy - 1.0) > 1e-4)
                {
                    Affine2 xform = ComposePivotTransform(
                        myCenter,
                        dx,
                        dy,
                        Math.Max(0.05, sx),
                        Math.Max(0.05, sy),
                        0.0);
                    output.AppendTransform(family.WithRuby, xform);
                }
            }

            if (sheenAlpha > 0.02)
            {
                output.AddMaterialLayer(
                    family.WithRuby,
                    TextState.Both,
                    MaterialPart.Fill,
                    data.SheenMaterial,
                    BlendMode.Screen,
                    Math.Clamp(sheenAlpha, 0.0, 0.72));
            }

            // Local BindGraph ONLY on crest tokenFamily targets; graph ends with full-canvas 'fit' node to prevent clipping siblings
            if (hasGloss && crestGlossWeight > 0.08 && family.BaseGeometry.InkBounds is not null)
            {
                int bucket = Math.Clamp((int)Math.Round(crestGlossWeight * TableSteps), 0, TableSteps);
                if (bucket > 0)
                    output.BindGraph(family.WithRuby, data.GlossTable[bucket]);
            }
        }
    }

    private static int FindFamilyIndex(ImmutableArray<TokenGeometrySample> families, TokenFamilyTarget target)
    {
        for (int i = 0; i < families.Length; i++)
        {
            if (families[i].WithRuby == target)
                return i;
        }
        return -1;
    }

    private static Affine2 ComposePivotTransform(
        Point2 pivot,
        double tx,
        double ty,
        double scaleX,
        double scaleY,
        double rotationRad)
    {
        double cos = Math.Cos(rotationRad);
        double sin = Math.Sin(rotationRad);
        double a = scaleX * cos;
        double b = scaleX * sin;
        double c = -scaleY * sin;
        double d = scaleY * cos;
        double finalTx = pivot.X + tx - (a * pivot.X + c * pivot.Y);
        double finalTy = pivot.Y + ty - (b * pivot.X + d * pivot.Y);
        return new Affine2(a, b, c, d, finalTx, finalTy);
    }
}
