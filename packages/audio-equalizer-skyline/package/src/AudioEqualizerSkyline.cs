using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record AudioEqualizerSkylineData(
    int BarCount,
    double MaxBarHeightPx,
    double BarWidthPx,
    double Sensitivity,
    double PeakScale,
    ColorRgba BarColor,
    ColorRgba PeakColor,
    Mesh2D BarMesh,
    Mesh2D ActiveBarMesh,
    ImmutableArray<Signal<float>> BandSignals,
    ImmutableArray<Signal<float>> PeakSignals,
    ImmutableArray<GlowValue> GlowTable) : PreparedEffect;

public sealed class AudioEqualizerSkyline : IPureKaraokeEffect<AudioEqualizerSkylineData>, IPureVisualEffect<AudioEqualizerSkylineData>
{
    private const int BandCount = 8;
    private const int GlowSteps = 32;
    private const long EnterDurationUs = 320_000L;
    private const long ExitFallbackDurationUs = 1_000_000L;

    private static readonly OutputId BarsOutput = new("bars");
    private static readonly OutputId ActiveBarsOutput = new("activeBars");
    private static readonly OutputId PeaksOutput = new("peaks");

    public AudioEqualizerSkylineData Declare(DeclareContext source)
    {
        int barCount = (int)Math.Clamp(source.Parameters.GetInteger("barCount"), 8L, 64L);
        double maxBarHeightPx = Math.Clamp(source.Parameters.GetNumber("maxBarHeightPx"), 16.0, 180.0);
        double barWidthPx = Math.Clamp(source.Parameters.GetNumber("barWidthPx"), 2.0, 24.0);
        double sensitivity = Math.Clamp(source.Parameters.GetNumber("sensitivity"), 0.2, 3.0);
        ColorRgba barColor = source.Parameters.GetColor("barColor");
        ColorRgba peakColor = source.Parameters.GetColor("peakColor");
        double glowOpacity = Math.Clamp(source.Parameters.GetNumber("glowOpacity"), 0.0, 1.0);
        double peakScale = Math.Clamp(source.Parameters.GetNumber("peakScale"), 1.0, 1.35);

        Mesh2D barMesh = BuildGradientBarMesh(barColor, peakColor, activeHighlight: false);
        Mesh2D activeBarMesh = BuildGradientBarMesh(barColor, peakColor, activeHighlight: true);

        ImmutableArray<Signal<float>> bandSignals = ImmutableArray<Signal<float>>.Empty;
        ImmutableArray<Signal<float>> peakSignals = ImmutableArray<Signal<float>>.Empty;

        if (source.Audio.Mix.Availability == AudioAvailability.Available)
        {
            double[] edges = [40.0, 100.0, 200.0, 400.0, 800.0, 1600.0, 3200.0, 6400.0, 14000.0];
            var bandBuilder = ImmutableArray.CreateBuilder<Signal<float>>(BandCount);
            var peakBuilder = ImmutableArray.CreateBuilder<Signal<float>>(BandCount);
            for (int b = 0; b < BandCount; b++)
            {
                Signal<float> smoothed = source.Audio.Mix.Band(edges[b], edges[b + 1]).AttackRelease(16.0, 130.0);
                bandBuilder.Add(smoothed);
                peakBuilder.Add(smoothed.AttackRelease(0.0, 520.0));
            }
            bandSignals = bandBuilder.MoveToImmutable();
            peakSignals = peakBuilder.MoveToImmutable();
        }

        ImmutableArray<GlowValue> glowTable = ImmutableArray<GlowValue>.Empty;
        if (glowOpacity > 0.001)
        {
            var glowBuilder = ImmutableArray.CreateBuilder<GlowValue>(GlowSteps + 1);
            for (int i = 0; i <= GlowSteps; i++)
            {
                double t = i / (double)GlowSteps;
                glowBuilder.Add(new GlowValue(barColor, Math.Clamp(glowOpacity * t, 0.0, 1.0), 12.0 * t + 2.0, spreadPx: 1.0 * t));
            }
            glowTable = glowBuilder.MoveToImmutable();
        }

        return new AudioEqualizerSkylineData(
            barCount,
            maxBarHeightPx,
            barWidthPx,
            sensitivity,
            peakScale,
            barColor,
            peakColor,
            barMesh,
            activeBarMesh,
            bandSignals,
            peakSignals,
            glowTable)
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(BarsOutput, VisualPrimitiveKind.Instances, VisualLayer.BehindText, 16384),
                new VisualOutputDeclaration(ActiveBarsOutput, VisualPrimitiveKind.Instances, VisualLayer.BehindLine, 8192),
                new VisualOutputDeclaration(PeaksOutput, VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
            ],
        };
    }

    private static Mesh2D BuildGradientBarMesh(ColorRgba barColor, ColorRgba peakColor, bool activeHighlight)
    {
        ColorRgba baseCol = activeHighlight
            ? ColorRgba.Lerp(barColor, peakColor, 0.25).WithAlpha(Math.Clamp(barColor.Alpha * 0.35, 0.0, 1.0))
            : barColor.WithAlpha(Math.Clamp(barColor.Alpha * 0.16, 0.0, 1.0));
        ColorRgba midCol = activeHighlight
            ? ColorRgba.Lerp(barColor, peakColor, 0.50).WithAlpha(Math.Clamp(barColor.Alpha * 0.78, 0.0, 1.0))
            : barColor.WithAlpha(Math.Clamp(barColor.Alpha * 0.52, 0.0, 1.0));
        ColorRgba topCol = activeHighlight
            ? ColorRgba.Lerp(peakColor, ColorRgba.White, 0.25).WithAlpha(Math.Clamp(peakColor.Alpha * 0.94, 0.0, 1.0))
            : ColorRgba.Lerp(barColor, peakColor, 0.35).WithAlpha(Math.Clamp(barColor.Alpha * 0.85, 0.0, 1.0));

        var verts = ImmutableArray.Create(
            new Vertex2(new Vector2(-0.5, 0.0), new Vector2(0.0, 1.0), baseCol),
            new Vertex2(new Vector2(0.5, 0.0), new Vector2(1.0, 1.0), baseCol),
            new Vertex2(new Vector2(-0.5, -0.55), new Vector2(0.0, 0.45), midCol),
            new Vertex2(new Vector2(0.5, -0.55), new Vector2(1.0, 0.45), midCol),
            new Vertex2(new Vector2(-0.5, -1.0), new Vector2(0.0, 0.0), topCol),
            new Vertex2(new Vector2(0.5, -1.0), new Vector2(1.0, 0.0), topCol));

        var indices = ImmutableArray.Create(
            0, 1, 2, 2, 1, 3,
            2, 3, 4, 4, 3, 5);

        return new Mesh2D(verts, indices);
    }

    public void Evaluate(in TextFrame frame, AudioEqualizerSkylineData data, TextOutput output)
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
                    output.AppendTransform(token.WithRuby, Affine2.Translation(0.0, 10.0 * u));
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
                output.AppendTransform(token.WithRuby, Affine2.Translation(0.0, 14.0 * (1.0 - ease)));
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
                    double liftFactor = Math.Clamp((data.PeakScale - 1.0) / 0.07, 0.0, 1.5);
                    Point2 pivot = geometry.BaseGeometry.AdvanceBounds.Center;
                    output.AppendTransform(token.WithRuby,
                        Affine2.Translation(0.0, -3.5 * liftFactor * envelope).Compose(Affine2.ScaleAt(scale, pivot)));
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

    public void EvaluateVisuals(in VisualFrame frame, AudioEqualizerSkylineData data, VisualOutput output)
    {
        var lines = frame.FinalGeometry.Lines;
        var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
        var tokenGeoms = frame.FinalGeometry.Tokens;

        var barTransforms = ImmutableArray.CreateBuilder<Affine2>();
        var activeTransforms = ImmutableArray.CreateBuilder<Affine2>();
        var peakSegments = ImmutableArray.CreateBuilder<Segment>();

        double tSec = frame.TimeUs / 1_000_000.0;
        var bandVals = ImmutableArray.CreateBuilder<double>(BandCount);
        var peakVals = ImmutableArray.CreateBuilder<double>(BandCount);
        double realEnergySum = 0.0;

        if (!data.BandSignals.IsEmpty)
        {
            for (int b = 0; b < BandCount; b++)
            {
                float? v = data.BandSignals[b].Sample(frame.TimeUs);
                float? p = data.PeakSignals[b].Sample(frame.TimeUs);
                double rawV = v is { } fv ? Math.Max(0.0, (double)fv) : 0.0;
                double rawP = p is { } fp ? Math.Max(rawV, (double)fp) : rawV;
                // Normalize typical spectral bin amplitude into [0, 1]
                double normV = Math.Clamp(Math.Pow(rawV * 5.2 * data.Sensitivity, 0.72), 0.0, 1.0);
                double normP = Math.Clamp(Math.Pow(rawP * 5.2 * data.Sensitivity, 0.72), normV, 1.0);
                double synthFloor = ComputeSyntheticBand(tSec, b, data.Sensitivity) * 0.28;
                normV = Math.Max(normV, synthFloor);
                normP = Math.Max(normP, synthFloor + 0.04);
                bandVals.Add(normV);
                peakVals.Add(normP);
                realEnergySum += rawV;
            }
        }
        else
        {
            for (int b = 0; b < BandCount; b++)
            {
                bandVals.Add(0.0);
                peakVals.Add(0.0);
            }
        }

        // Smooth deterministic harmonic fallback when audio is unavailable or silent
        double realWeight = Math.Clamp((realEnergySum - 0.002) / 0.015, 0.0, 1.0);
        if (realWeight < 0.999)
        {
            for (int b = 0; b < BandCount; b++)
            {
                double synth = ComputeSyntheticBand(tSec, b, data.Sensitivity);
                double synthPeak = Math.Max(synth,
                    Math.Max(ComputeSyntheticBand(tSec - 0.14, b, data.Sensitivity),
                             ComputeSyntheticBand(tSec - 0.28, b, data.Sensitivity)));
                double blendedBand = bandVals[b] * realWeight + synth * (1.0 - realWeight);
                bandVals[b] = blendedBand;
                peakVals[b] = Math.Max(blendedBand, peakVals[b] * realWeight + synthPeak * (1.0 - realWeight));
            }
        }

        LineTarget? primaryLineTarget = null;
        int primaryLineIndex = -1;

        for (int l = 0; l < lines.Length; l++)
        {
            var lineGeom = lines[l];
            for (int t = 0; t < tokens.Length; t++)
            {
                if (tokens[t].LineId == lineGeom.Target.LineId &&
                    tokens[t].BindingId == lineGeom.Target.BindingId &&
                    tokens[t].Performance.IsCurrent)
                {
                    primaryLineTarget = lineGeom.Target;
                    primaryLineIndex = l;
                    break;
                }
            }
            if (primaryLineTarget is not null)
                break;
        }
        if (primaryLineTarget is null && lines.Length > 0)
        {
            primaryLineTarget = lines[0].Target;
            primaryLineIndex = 0;
        }

        for (int l = 0; l < lines.Length; l++)
        {
            var lineGeom = lines[l];
            Rect2 adv = lineGeom.BaseGeometry.AdvanceBounds;
            if (adv.Width < 4.0)
                continue;

            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(lineGeom.Target.BindingId);
            double lineAlpha = 1.0;
            if (pres is not null)
            {
                long enterElapsed = frame.TimeUs - pres.RevealTimeUs;
                if (enterElapsed < EnterDurationUs)
                {
                    lineAlpha *= Ease.OutCubic(Math.Clamp(enterElapsed / (double)EnterDurationUs, 0.0, 1.0));
                }
                if (pres.HideTimeUs is { } hideUs && frame.TimeUs >= hideUs)
                {
                    double exitU = Math.Clamp((frame.TimeUs - hideUs) / (double)ExitFallbackDurationUs, 0.0, 1.0);
                    lineAlpha *= Math.Clamp(1.0 - exitU * exitU, 0.0, 1.0);
                }
            }
            if (lineAlpha <= 0.02)
                continue;

            // Find current singing X on this line in local coordinates
            bool hasCursorX = false;
            double cursorLocalX = adv.Left;
            double lineSungRatio = 0.0;
            int lineTokenCount = 0;
            int lineSungCount = 0;

            for (int t = 0; t < tokens.Length; t++)
            {
                var tok = tokens[t];
                if (tok.BindingId != lineGeom.Target.BindingId)
                    continue;
                lineTokenCount++;
                if (tok.Performance.IsSung)
                    lineSungCount++;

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
                }
            }
            if (!hasCursorX && lineTokenCount > 0)
            {
                lineSungRatio = lineSungCount / (double)lineTokenCount;
                cursorLocalX = adv.Left + adv.Width * lineSungRatio;
            }

            double pad = 8.0;
            double spanLeft = adv.Left - pad;
            double spanRight = adv.Right + pad;
            double spanWidth = Math.Max(16.0, spanRight - spanLeft);
            double baselineY = lineGeom.ProgressPath.BaselineY;

            // Map baseline rail endpoints
            Point2 railStart = lineGeom.BaseGeometry.MapPoint(new Point2(spanLeft, baselineY + 2.0));
            Point2 railEnd = lineGeom.BaseGeometry.MapPoint(new Point2(spanRight, baselineY + 2.0));
            ColorRgba railCol = data.BarColor.WithAlpha(Math.Clamp(0.28 * lineAlpha, 0.0, 1.0));
            peakSegments.Add(new Segment(railStart, railEnd, 1.5, railCol));

            if (hasCursorX)
            {
                Point2 hotRailEnd = lineGeom.BaseGeometry.MapPoint(new Point2(Math.Clamp(cursorLocalX, spanLeft, spanRight), baselineY + 2.0));
                ColorRgba hotRailCol = data.PeakColor.WithAlpha(Math.Clamp(0.70 * lineAlpha, 0.0, 1.0));
                peakSegments.Add(new Segment(railStart, hotRailEnd, 2.2, hotRailCol));
            }

            int count = data.BarCount;
            double slotWidth = spanWidth / count;
            double actualBarW = Math.Clamp(Math.Min(data.BarWidthPx, slotWidth * 0.72), 1.8, 24.0);
            bool isPrimary = (l == primaryLineIndex);

            for (int c = 0; c < count; c++)
            {
                double u = (c + 0.5) / count;
                double localX = spanLeft + u * spanWidth;

                // Symmetrical skyline frequency mapping (bass in center, treble toward wings)
                double mir = 1.0 - Math.Abs(u * 2.0 - 1.0);
                double bandPos = (1.0 - mir) * (BandCount - 1);
                int b0 = Math.Clamp((int)Math.Floor(bandPos), 0, BandCount - 1);
                int b1 = Math.Clamp(b0 + 1, 0, BandCount - 1);
                double frac = bandPos - b0;

                double rawBand = bandVals[b0] * (1.0 - frac) + bandVals[b1] * frac;
                double rawPeak = peakVals[b0] * (1.0 - frac) + peakVals[b1] * frac;

                // Add subtle column ripple so adjacent bars stay visually distinct
                double ripple = 0.88 + 0.12 * Math.Sin(c * 1.37 + tSec * 4.2);

                // Amplify bars nearest the currently sung token
                double distX = Math.Abs(localX - cursorLocalX);
                double prox = hasCursorX ? Math.Exp(-(distX * distX) / (2.0 * 58.0 * 58.0)) : 0.0;
                double boost = 0.70 + 0.30 * (1.0 - mir * 0.35) + 0.85 * prox;

                double heightPx = Math.Max(3.0, data.MaxBarHeightPx * Math.Clamp(rawBand * ripple * boost, 0.04, 1.05) * lineAlpha);
                double peakHeightPx = Math.Max(heightPx + 3.0, data.MaxBarHeightPx * Math.Clamp(rawPeak * ripple * boost, 0.06, 1.12) * lineAlpha);

                Point2 foot = lineGeom.BaseGeometry.MapPoint(new Point2(localX, baselineY));
                Point2 unitUpTarget = lineGeom.BaseGeometry.MapPoint(new Point2(localX, baselineY - 1.0));
                Vector2 upVec = new(unitUpTarget.X - foot.X, unitUpTarget.Y - foot.Y);
                double upLen = Math.Sqrt(upVec.X * upVec.X + upVec.Y * upVec.Y);
                if (upLen < 1e-4)
                {
                    upVec = new Vector2(0.0, -1.0);
                }
                else
                {
                    upVec = new Vector2(upVec.X / upLen, upVec.Y / upLen);
                }
                // Local mesh has X in [-0.5, 0.5], Y in [-1.0, 0.0] (so -Y goes along upVec)
                // Right vector is perpendicular clockwise to upVec: (-upVec.Y, upVec.X)
                Vector2 rightVec = new(-upVec.Y, upVec.X);

                Affine2 barXf = new(
                    rightVec.X * actualBarW,
                    rightVec.Y * actualBarW,
                    -upVec.X * heightPx,
                    -upVec.Y * heightPx,
                    foot.X,
                    foot.Y);

                if (isPrimary && prox > 0.32)
                {
                    activeTransforms.Add(barXf);
                }
                else
                {
                    barTransforms.Add(barXf);
                }

                // Glowing peak-hold cap tick hovering above each bar
                Point2 capCenter = new(foot.X + upVec.X * (peakHeightPx + 2.5), foot.Y + upVec.Y * (peakHeightPx + 2.5));
                double halfCap = actualBarW * 0.55;
                Point2 capL = new(capCenter.X - rightVec.X * halfCap, capCenter.Y - rightVec.Y * halfCap);
                Point2 capR = new(capCenter.X + rightVec.X * halfCap, capCenter.Y + rightVec.Y * halfCap);
                double capAlpha = Math.Clamp((0.55 + 0.45 * prox) * data.PeakColor.Alpha * lineAlpha, 0.0, 1.0);
                ColorRgba capCol = ColorRgba.Lerp(data.BarColor, data.PeakColor, 0.55 + 0.45 * prox).WithAlpha(capAlpha);
                peakSegments.Add(new Segment(capL, capR, 2.2 + 0.8 * prox, capCol));
            }
        }

        output.DrawInstances(
            BarsOutput,
            data.BarMesh,
            barTransforms.Count == 0 ? ImmutableArray<Affine2>.Empty : barTransforms.ToImmutable());

        if (primaryLineTarget is not null)
        {
            output.DrawInstances(
                ActiveBarsOutput,
                data.ActiveBarMesh,
                activeTransforms.Count == 0 ? ImmutableArray<Affine2>.Empty : activeTransforms.ToImmutable(),
                primaryLineTarget);
        }

        output.DrawSegments(
            PeaksOutput,
            peakSegments.Count == 0 ? ImmutableArray<Segment>.Empty : peakSegments.ToImmutable(),
            OverlayLayer.BehindText);
    }

    private static double ComputeSyntheticBand(double tSec, int band, double sensitivity)
    {
        double f1 = 2.1 + band * 0.47;
        double f2 = 4.3 + band * 0.83;
        double p1 = Math.Abs(Math.Sin(tSec * f1 + band * 0.91));
        double p2 = Math.Abs(Math.Cos(tSec * f2 - band * 0.53));
        double pulse = Math.Pow(Math.Max(0.0, Math.Sin(tSec * Math.PI * 2.0)), 4.0);
        double bassTilt = 1.0 - band * 0.06;
        double val = (0.16 + 0.44 * p1 + 0.22 * p2 * p2 + 0.20 * pulse * bassTilt) * Math.Clamp(0.65 + 0.35 * sensitivity, 0.3, 1.6);
        return Math.Clamp(val, 0.06, 0.98);
    }
}
