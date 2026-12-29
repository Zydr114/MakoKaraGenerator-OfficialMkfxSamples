using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record OceanTideDeformerData(
    double WaveAmpPx,
    double WaveFreq,
    double TideSpeed,
    double BulgeStrength,
    double ShearAmount,
    double AudioGain,
    double CrestOpacity,
    bool HasSpectrum,
    Signal<float> BassSignal,
    MaterialValue CrestMaterial) : PreparedEffect;

/// <summary>
/// 海浪弹性变形链（SDK 2.10 优化版）：
/// 组合 Deform.Wave、Deform.Bulge 与 Deform.Shear 变形链并接入 audio.spectrum 低频能量
/// （无音轨时自动回退为时间波相），严格聚焦演唱期，入场前与 ExitReplica 阶段完全透传。
/// </summary>
public sealed class OceanTideDeformer : IPureKaraokeEffect<OceanTideDeformerData>
{
    private const long RampInUs = 240_000;

    public OceanTideDeformerData Declare(DeclareContext source)
    {
        double waveAmpPx = source.Parameters.GetNumber("waveAmpPx");
        double waveFreq = source.Parameters.GetNumber("waveFreq");
        double tideSpeed = source.Parameters.GetNumber("tideSpeed");
        double bulgeStrength = source.Parameters.GetNumber("bulgeStrength");
        double shearAmount = source.Parameters.GetNumber("shearAmount");
        double audioGain = source.Parameters.GetNumber("audioGain");
        ColorRgba crestColor = source.Parameters.GetColor("crestColor");
        double crestOpacity = source.Parameters.GetNumber("crestOpacity");

        bool hasSpectrum = source.Audio.Mix.Availability == AudioAvailability.Available;
        Signal<float> bassSignal = source.Audio.Mix
            .Band(35.0, 150.0)
            .AttackRelease(25.0, 180.0)
            .Smooth(60.0);

        ColorRgba deepAqua = crestColor.AdjustLightness(-0.38).AdjustChroma(0.15);
        ColorRgba foamTip = crestColor.AdjustLightness(0.55);
        GradientValue crestGrad = new GradientValue(
            [
                new GradientStop(0.0, deepAqua.WithAlpha(0.15)),
                new GradientStop(0.55, crestColor.WithAlpha(0.88)),
                new GradientStop(1.0, foamTip.WithAlpha(1.0))
            ],
            angleDegrees: -90.0,
            coordinateSpace: GradientCoordinateSpace.Glyph,
            colorSpace: GradientColorSpace.Oklch);

        return new OceanTideDeformerData(
            waveAmpPx,
            waveFreq,
            tideSpeed,
            bulgeStrength,
            shearAmount,
            audioGain,
            crestOpacity,
            hasSpectrum,
            bassSignal,
            MaterialValue.Gradient(crestGrad));
    }

    public void Evaluate(in TextFrame frame, OceanTideDeformerData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;
        var loads = frame.LineLoads;

        double tSec = frame.TimeUs / 1_000_000.0;
        double audioEnergy = 0.0;
        if (data.HasSpectrum && data.BassSignal.Sample(frame.TimeUs) is { } bassVal)
            audioEnergy = Math.Clamp(bassVal * data.AudioGain, 0.0, 1.35);

        double phaseBase = tSec * data.TideSpeed;

        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            if (load.Phase == TextLinePhase.ExitReplica)
                continue;

            if (frame.TimeUs < load.RevealTimeUs)
                continue;

            double lineRamp = SmoothStep(Math.Clamp((frame.TimeUs - load.RevealTimeUs) / (double)RampInUs, 0.0, 1.0));
            if (lineRamp <= 1e-3)
                continue;

            var bindingId = load.Line.BindingId;

            for (int i = 0; i < tokens.Length; i++)
            {
                var token = tokens[i];
                if (token.BindingId != bindingId)
                    continue;

                var geom = FindTokenGeometry(geometries, token.WithRuby);
                if (geom is null || !geom.BaseGeometry.CanTransformIndependently || geom.BaseGeometry.InkBounds is null)
                    continue;

                int rank = ComputeVisualRank(tokens, geometries, i, bindingId);
                Rect2 bounds = geom.BaseGeometry.AdvanceBounds;
                double worldX = geom.BaseGeometry.BaseWorldMatrix.Map(bounds.Center).X;

                double spatialPhase = worldX * 0.014 - phaseBase;
                double crestWave = 0.5 + 0.5 * Math.Sin(spatialPhase);
                double swaySin = Math.Sin(spatialPhase + 0.65);

                double tideFactor = 0.45 + 0.55 * crestWave + 0.65 * audioEnergy * (0.4 + 0.6 * crestWave);

                double singBoost = token.Performance.IsCurrent
                    ? 1.0 + 0.45 * Math.Sin(Math.Clamp(token.Performance.Progress ?? 0.5, 0.0, 1.0) * Math.PI)
                    : (token.Performance.IsSung ? 0.80 : 0.45);

                double ampScale = lineRamp * singBoost;
                double waveAmp = data.WaveAmpPx * tideFactor * ampScale;
                double wavePhase = phaseBase + rank * 0.55;

                // 1. Wave deformer along Y
                if (waveAmp > 0.05)
                    output.AppendDeformer(token.WithRuby, Deform.Wave(waveAmp, data.WaveFreq, wavePhase));

                // 2. Bulge deformer traveling across local glyph center
                double bulgeRadius = Math.Max(28.0, Math.Max(bounds.Width, bounds.Height) * 0.90);
                double bulgeCenterX = Math.Clamp(bounds.Width * 0.35 * Math.Cos(spatialPhase), -40.0, 40.0);
                double bulgeStr = Math.Max(0.0, data.BulgeStrength * crestWave * ampScale * (0.7 + 0.5 * audioEnergy));
                if (bulgeStr > 1e-4)
                    output.AppendDeformer(token.WithRuby, Deform.Bulge(new Point2(bulgeCenterX, 0.0), bulgeRadius, bulgeStr));

                // 3. Shear deformer leaning with the tide slope
                double shearX = Math.Clamp(data.ShearAmount * swaySin * ampScale, -0.45, 0.45);
                if (Math.Abs(shearX) > 1e-4)
                    output.AppendDeformer(token.WithRuby, Deform.Shear(shearX, 0.0));

                // Subtle vertical bobbing on wave crest
                double bobY = -5.5 * (crestWave - 0.5) * ampScale * (1.0 + 0.5 * audioEnergy);
                if (Math.Abs(bobY) > 0.05)
                    output.AppendTransform(token.WithRuby, Affine2.Translation(0.0, bobY));

                // Transient shimmering seafoam crest highlight on TextState.Sung
                if (data.CrestOpacity > 1e-3 && (token.Performance.IsCurrent || token.Performance.IsSung))
                {
                    double crestIntensity = Math.Clamp(
                        data.CrestOpacity * lineRamp * (0.20 + 0.80 * crestWave) * (0.85 + 0.35 * audioEnergy),
                        0.0,
                        1.0);
                    output.AddMaterialLayer(
                        token.WithRuby,
                        TextState.Sung,
                        MaterialPart.Fill,
                        data.CrestMaterial,
                        BlendMode.Normal,
                        crestIntensity);
                }
            }
        }
    }

    private static double SmoothStep(double u)
    {
        double c = Math.Clamp(u, 0.0, 1.0);
        return c * c * (3.0 - 2.0 * c);
    }

    private static TokenGeometrySample? FindTokenGeometry(ImmutableArray<TokenGeometrySample> geometries, TokenFamilyTarget target)
    {
        for (int i = 0; i < geometries.Length; i++)
        {
            if (geometries[i].WithRuby == target)
                return geometries[i];
        }
        return null;
    }

    private static int ComputeVisualRank(
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        int targetIndex,
        BindingId bindingId)
    {
        var targetGeom = FindTokenGeometry(geometries, tokens[targetIndex].WithRuby);
        double targetX = targetGeom is not null ? targetGeom.BaseGeometry.AdvanceBounds.Center.X : 0.0;
        int rank = 0;

        for (int j = 0; j < tokens.Length; j++)
        {
            if (j == targetIndex || tokens[j].BindingId != bindingId)
                continue;
            var otherGeom = FindTokenGeometry(geometries, tokens[j].WithRuby);
            double otherX = otherGeom is not null ? otherGeom.BaseGeometry.AdvanceBounds.Center.X : 0.0;
            if (otherX < targetX - 1e-3 || (Math.Abs(otherX - targetX) <= 1e-3 && j < targetIndex))
                rank++;
        }
        return rank;
    }
}
