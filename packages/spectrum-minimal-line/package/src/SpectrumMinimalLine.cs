using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record SpectrumMinimalLineData(
    ColorRgba LineColor,
    double MaxAmplitudePx,
    double LineWidthPx,
    double BaselineOffsetPx,
    double FallbackBpm) : PreparedEffect;

public sealed class SpectrumMinimalLine
    : IPureKaraokeEffect<SpectrumMinimalLineData>,
      IPureVisualEffect<SpectrumMinimalLineData>
{
    private const int MaxLineSlots = 4;
    private const int SpectrumBins = 64;
    private const int SamplePoints = 49;
    private const long EnterFadeUs = 220_000L;
    private const long ExitFadeUs = 260_000L;

    private static readonly ImmutableArray<OutputId> GlowOutputs =
    [
        new OutputId("glow-0"),
        new OutputId("glow-1"),
        new OutputId("glow-2"),
        new OutputId("glow-3"),
    ];

    private static readonly ImmutableArray<OutputId> WaveOutputs =
    [
        new OutputId("wave-0"),
        new OutputId("wave-1"),
        new OutputId("wave-2"),
        new OutputId("wave-3"),
    ];

    public SpectrumMinimalLineData Declare(DeclareContext source)
    {
        ColorRgba lineColor = source.Parameters.GetColor("lineColor");
        double maxAmplitudePx = Math.Clamp(source.Parameters.GetNumber("maxAmplitudePx"), 6.0, 64.0);
        double lineWidthPx = Math.Clamp(source.Parameters.GetNumber("lineWidthPx"), 0.8, 5.0);
        double baselineOffsetPx = Math.Clamp(source.Parameters.GetNumber("baselineOffsetPx"), 0.0, 48.0);
        double fallbackBpm = Math.Clamp(source.Parameters.GetNumber("fallbackBpm"), 60.0, 180.0);

        return new SpectrumMinimalLineData(
            lineColor,
            maxAmplitudePx,
            lineWidthPx,
            baselineOffsetPx,
            fallbackBpm)
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(GlowOutputs[0], VisualPrimitiveKind.Polyline, VisualLayer.BehindLine, 512),
                new VisualOutputDeclaration(GlowOutputs[1], VisualPrimitiveKind.Polyline, VisualLayer.BehindLine, 512),
                new VisualOutputDeclaration(GlowOutputs[2], VisualPrimitiveKind.Polyline, VisualLayer.BehindLine, 512),
                new VisualOutputDeclaration(GlowOutputs[3], VisualPrimitiveKind.Polyline, VisualLayer.BehindLine, 512),
                new VisualOutputDeclaration(WaveOutputs[0], VisualPrimitiveKind.Polyline, VisualLayer.BehindLine, 512),
                new VisualOutputDeclaration(WaveOutputs[1], VisualPrimitiveKind.Polyline, VisualLayer.BehindLine, 512),
                new VisualOutputDeclaration(WaveOutputs[2], VisualPrimitiveKind.Polyline, VisualLayer.BehindLine, 512),
                new VisualOutputDeclaration(WaveOutputs[3], VisualPrimitiveKind.Polyline, VisualLayer.BehindLine, 512),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, SpectrumMinimalLineData data, TextOutput output)
    {
    }

    public void EvaluateVisuals(in VisualFrame frame, SpectrumMinimalLineData data, VisualOutput output)
    {
        var lines = frame.FinalGeometry.Lines;
        if (lines.Length == 0)
            return;

        double timeSec = frame.TimeUs / 1_000_000.0;
        AudioSpectrumSample spectrum = frame.Audio.Mix.Spectrum(frame.TimeUs, FrequencyScale.Logarithmic, SpectrumBins);
        bool hasSpectrum = spectrum.Availability == AudioAvailability.Available && !spectrum.Bins.IsEmpty;

        var rawBins = ImmutableArray.CreateBuilder<double>(SamplePoints);
        double energySum = 0.0;
        if (hasSpectrum)
        {
            int maxUsefulBin = Math.Min(spectrum.Bins.Length - 1, 54);
            for (int i = 0; i < SamplePoints; i++)
            {
                double u = i / (double)(SamplePoints - 1);
                double mir = 1.0 - Math.Abs(u * 2.0 - 1.0);
                double binPos = (1.0 - mir) * (maxUsefulBin * 0.85) + 1.0;
                int b0 = Math.Clamp((int)Math.Floor(binPos), 0, spectrum.Bins.Length - 1);
                int b1 = Math.Clamp(b0 + 1, 0, spectrum.Bins.Length - 1);
                double frac = binPos - b0;
                double raw = Math.Max(0.0, spectrum.Bins[b0] * (1.0 - frac) + spectrum.Bins[b1] * frac);
                energySum += raw;
                double norm = Math.Clamp(Math.Pow(raw * 10.5, 0.56), 0.0, 1.0);
                rawBins.Add(norm);
            }
        }
        else
        {
            for (int i = 0; i < SamplePoints; i++)
                rawBins.Add(0.0);
        }

        double realWeight = hasSpectrum ? Math.Clamp((energySum - 0.003) / 0.03, 0.0, 1.0) : 0.0;

        // Multi-tap Gaussian-like smoothing across bins so narrow spectral peaks form sleek organic waves
        var pass1 = ImmutableArray.CreateBuilder<double>(SamplePoints);
        for (int i = 0; i < SamplePoints; i++)
        {
            double acc = 0.0;
            double wSum = 0.0;
            for (int k = -2; k <= 2; k++)
            {
                int idx = Math.Clamp(i + k, 0, SamplePoints - 1);
                double w = k == 0 ? 0.36 : (Math.Abs(k) == 1 ? 0.22 : 0.10);
                acc += rawBins[idx] * w;
                wSum += w;
            }
            pass1.Add(acc / wSum);
        }

        var smoothAmps = ImmutableArray.CreateBuilder<double>(SamplePoints);
        double beatFreq = (data.FallbackBpm / 60.0) * Math.PI * 2.0;
        for (int i = 0; i < SamplePoints; i++)
        {
            double u = i / (double)(SamplePoints - 1);
            int iPrev = Math.Max(0, i - 1);
            int iNext = Math.Min(SamplePoints - 1, i + 1);
            double realSmoothed = 0.25 * pass1[iPrev] + 0.50 * pass1[i] + 0.25 * pass1[iNext];

            double beatPulse = Math.Pow(Math.Max(0.0, Math.Sin(timeSec * beatFreq * 0.5)), 3.0);
            double mir = 1.0 - Math.Abs(u * 2.0 - 1.0);
            double synthWave =
                (0.24 + 0.48 * beatPulse * (0.45 + 0.55 * mir))
                * (0.50 + 0.50 * Math.Abs(Math.Sin(u * Math.PI * 4.5 + timeSec * 4.0)))
                + 0.16 * Math.Abs(Math.Cos(u * Math.PI * 8.0 - timeSec * 5.8));
            synthWave = Math.Clamp(synthWave, 0.05, 0.94);

            double blended = realSmoothed * realWeight + synthWave * (1.0 - realWeight);
            double taper = Math.Pow(Math.Sin(u * Math.PI), 0.65);
            smoothAmps.Add(blended * taper);
        }

        var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
        var tokenGeoms = frame.FinalGeometry.Tokens;

        int slot = 0;
        for (int l = 0; l < lines.Length && slot < MaxLineSlots; l++)
        {
            var line = lines[l];
            if (line.BaseGeometry.IsClipped)
                continue;

            Rect2 adv = line.BaseGeometry.AdvanceBounds;
            if (adv.Width < 12.0)
                continue;

            double lineAlpha = ComputeLineVisualAlpha(in frame, line.Target.BindingId);
            if (lineAlpha <= 0.01)
                continue;

            // Find current singing cursor X (optional localized boost)
            bool hasCursorX = false;
            double cursorLocalX = adv.Left;
            for (int t = 0; t < tokens.Length; t++)
            {
                var tok = tokens[t];
                if (tok.BindingId != line.Target.BindingId)
                    continue;
                if (tok.Performance.IsCurrent && tok.Performance.Progress is { } prog)
                {
                    for (int g = 0; g < tokenGeoms.Length; g++)
                    {
                        if (tokenGeoms[g].WithRuby == tok.WithRuby)
                        {
                            Rect2 tokAdv = tokenGeoms[g].BaseGeometry.AdvanceBounds;
                            cursorLocalX = tokAdv.Left + tokAdv.Width * Math.Clamp(prog, 0.0, 1.0);
                            hasCursorX = true;
                            break;
                        }
                    }
                    break;
                }
            }

            double padX = 12.0;
            double spanLeft = adv.Left - padX;
            double spanWidth = adv.Width + padX * 2.0;
            double baseLineY = line.ProgressPath.BaselineY + data.BaselineOffsetPx;

            var pts = ImmutableArray.CreateBuilder<Point2>(SamplePoints);
            for (int i = 0; i < SamplePoints; i++)
            {
                double u = i / (double)(SamplePoints - 1);
                double lx = spanLeft + u * spanWidth;
                double prox = hasCursorX
                    ? Math.Exp(-Math.Pow(lx - cursorLocalX, 2.0) / (2.0 * 72.0 * 72.0))
                    : 0.0;
                double amp = smoothAmps[i] * (1.0 + 0.35 * prox);
                double ly = baseLineY - data.MaxAmplitudePx * amp * lineAlpha;
                pts.Add(line.BaseGeometry.MapPoint(new Point2(lx, ly)));
            }

            ImmutableArray<Point2> linePts = pts.MoveToImmutable();
            double coreAlpha = Math.Clamp(data.LineColor.Alpha * lineAlpha, 0.0, 1.0);
            ColorRgba glowCol = data.LineColor.WithAlpha(Math.Clamp(coreAlpha * 0.24, 0.0, 1.0));
            ColorRgba coreCol = data.LineColor.WithAlpha(coreAlpha);

            output.DrawPolyline(GlowOutputs[slot], linePts, data.LineWidthPx * 2.8, glowCol, line.Target);
            output.DrawPolyline(WaveOutputs[slot], linePts, data.LineWidthPx, coreCol, line.Target);
            slot++;
        }
    }

    private static double ComputeLineVisualAlpha(in VisualFrame frame, BindingId bindingId)
    {
        SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(bindingId);
        if (pres is null)
            return 1.0;

        double enterAlpha = 1.0;
        long enterElapsed = frame.TimeUs - pres.RevealTimeUs;
        if (enterElapsed < EnterFadeUs)
            enterAlpha = Math.Clamp(enterElapsed / (double)EnterFadeUs, 0.0, 1.0);

        double exitAlpha = 1.0;
        if (pres.HideTimeUs is { } hideUs && frame.TimeUs >= hideUs)
        {
            double u = Math.Clamp((frame.TimeUs - hideUs) / (double)ExitFadeUs, 0.0, 1.0);
            exitAlpha = 1.0 - u * u;
        }

        return Math.Clamp(enterAlpha * exitAlpha, 0.0, 1.0);
    }
}
