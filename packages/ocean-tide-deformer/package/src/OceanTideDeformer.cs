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

public sealed class OceanTideDeformer : IPureKaraokeEffect<OceanTideDeformerData>
{
    private const long EnterCharUs = 380_000;
    private const long EnterStaggerUs = 45_000;
    private const long EnterMaxWindowUs = 750_000;
    private const long ExitCharUs = 450_000;
    private const long ExitStaggerUs = 45_000;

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

        // Deterministic baseline wave surge combined with audio bass boost
        double phaseBase = tSec * data.TideSpeed;

        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            var bindingId = load.Line.BindingId;

            int lineTokenCount = 0;
            for (int i = 0; i < tokens.Length; i++)
            {
                if (tokens[i].BindingId == bindingId)
                    lineTokenCount++;
            }
            if (lineTokenCount == 0)
                continue;

            bool isExit = load.Phase == TextLinePhase.ExitReplica;

            for (int i = 0; i < tokens.Length; i++)
            {
                var token = tokens[i];
                if (token.BindingId != bindingId)
                    continue;

                var geom = FindTokenGeometry(geometries, token.WithRuby);
                if (geom is null || !geom.BaseGeometry.CanTransformIndependently)
                    continue;

                int rank = ComputeVisualRank(tokens, geometries, i, bindingId);
                Rect2 bounds = geom.BaseGeometry.AdvanceBounds;
                double worldX = geom.BaseGeometry.BaseWorldMatrix.Map(bounds.Center).X;

                // Spatial wave phase across canvas X
                double spatialPhase = worldX * 0.014 - phaseBase;
                double crestWave = 0.5 + 0.5 * Math.Sin(spatialPhase);
                double swaySin = Math.Sin(spatialPhase + 0.65);

                double tideFactor = 0.45 + 0.55 * crestWave + 0.65 * audioEnergy * (0.4 + 0.6 * crestWave);

                if (isExit)
                {
                    long hideTimeUs = load.HideTimeUs ?? frame.TimeUs;
                    long exitDurUs = Math.Max(1L, load.ExitDurationUs);
                    double exitU = ComputeStaggeredProgress(
                        frame.TimeUs, hideTimeUs, exitDurUs, rank, lineTokenCount, ExitCharUs, ExitStaggerUs);

                    if (exitU >= 1.0)
                    {
                        output.MultiplyOpacity(token.WithRuby, 0.0);
                        continue;
                    }
                    if (exitU > 0.0)
                    {
                        double wash = Ease.InQuad(exitU);
                        output.MultiplyOpacity(token.WithRuby, Math.Clamp(1.0 - Ease.OutCubic(exitU), 0.0, 1.0));
                        output.AppendDeformer(token.WithRuby, Deform.Wave(data.WaveAmpPx * (1.0 + wash), data.WaveFreq, phaseBase + rank * 0.45));
                        output.AppendDeformer(token.WithRuby, Deform.Shear(Math.Clamp(data.ShearAmount * 1.4 * wash, -0.45, 0.45), 0.0));
                        output.AppendTransform(token.WithRuby, Affine2.Translation(32.0 * wash, -12.0 * Math.Sin(exitU * Math.PI)));
                    }
                    continue;
                }

                // Staggered tidal entrance
                long lineRevealUs = load.RevealTimeUs;
                long availEnterUs = EnterMaxWindowUs;
                if (load.HideTimeUs is { } hideUs && hideUs > lineRevealUs)
                    availEnterUs = Math.Min(EnterMaxWindowUs, Math.Max(200_000L, hideUs - lineRevealUs));

                double enterU = ComputeStaggeredProgress(
                    frame.TimeUs, lineRevealUs, availEnterUs, rank, lineTokenCount, EnterCharUs, EnterStaggerUs);

                if (enterU <= 0.0)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }
                if (enterU < 1.0)
                {
                    double ease = Ease.OutCubic(enterU);
                    output.MultiplyOpacity(token.WithRuby, Math.Clamp(ease, 0.0, 1.0));
                    output.AppendTransform(token.WithRuby, Affine2.Translation(-22.0 * (1.0 - ease), 14.0 * (1.0 - ease)));
                }

                // Singing boost amplifies the wave crest and bulge on current/sung tokens
                double singBoost = token.Performance.IsCurrent
                    ? 1.0 + 0.45 * Math.Sin(Math.Clamp(token.Performance.Progress ?? 0.5, 0.0, 1.0) * Math.PI)
                    : (token.Performance.IsSung ? 0.85 : 0.55);

                double waveAmp = data.WaveAmpPx * tideFactor * singBoost;
                double wavePhase = phaseBase + rank * 0.55;

                // 1. Wave deformer along Y
                output.AppendDeformer(token.WithRuby, Deform.Wave(waveAmp, data.WaveFreq, wavePhase));

                // 2. Bulge deformer traveling across local glyph center (radius > 0, strength >= 0)
                double bulgeRadius = Math.Max(28.0, Math.Max(bounds.Width, bounds.Height) * 0.90);
                double bulgeCenterX = Math.Clamp(bounds.Width * 0.35 * Math.Cos(spatialPhase), -40.0, 40.0);
                double bulgeStr = Math.Max(0.0, data.BulgeStrength * crestWave * singBoost * (0.7 + 0.5 * audioEnergy));
                if (bulgeStr > 1e-4)
                    output.AppendDeformer(token.WithRuby, Deform.Bulge(new Point2(bulgeCenterX, 0.0), bulgeRadius, bulgeStr));

                // 3. Shear deformer leaning with the tide slope (1 - sx*sy == 1 > 0)
                double shearX = Math.Clamp(data.ShearAmount * swaySin * singBoost, -0.45, 0.45);
                if (Math.Abs(shearX) > 1e-4)
                    output.AppendDeformer(token.WithRuby, Deform.Shear(shearX, 0.0));

                // Subtle vertical bobbing on wave crest
                double bobY = -5.5 * (crestWave - 0.5) * singBoost * (1.0 + 0.5 * audioEnergy);
                output.AppendTransform(token.WithRuby, Affine2.Translation(0.0, bobY));

                // Transient shimmering seafoam crest highlight on TextState.Sung modulated by wave crest height
                if (data.CrestOpacity > 1e-3 && (token.Performance.IsCurrent || token.Performance.IsSung))
                {
                    double crestIntensity = Math.Clamp(
                        data.CrestOpacity * (0.20 + 0.80 * crestWave) * (0.85 + 0.35 * audioEnergy),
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

    private static double ComputeStaggeredProgress(
        long timeUs,
        long startUs,
        long windowUs,
        int rank,
        int count,
        long nominalCharUs,
        long nominalStaggerUs)
    {
        long totalNeeded = (long)Math.Max(0, count - 1) * nominalStaggerUs + nominalCharUs;
        double scale = (windowUs > 0 && totalNeeded > windowUs) ? windowUs / (double)totalNeeded : 1.0;
        long effCharUs = Math.Max(1L, (long)Math.Round(nominalCharUs * scale));
        long effStaggerUs = (long)Math.Round(nominalStaggerUs * scale);
        long itemStart = startUs + rank * effStaggerUs;
        return Animation.Progress(timeUs, itemStart, itemStart + effCharUs);
    }
}
