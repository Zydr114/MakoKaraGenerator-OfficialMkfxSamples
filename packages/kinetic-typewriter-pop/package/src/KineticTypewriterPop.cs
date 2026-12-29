using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record KineticTypewriterPopData(
    double StrikeDurationMs,
    double StaggerMs,
    double ImpactOvershoot,
    double RecoilPx,
    double FlashIntensity,
    double CarriageExitPx,
    MaterialValue FlashMaterial,
    ImmutableArray<GlowValue> GlowTable) : PreparedEffect;

public sealed class KineticTypewriterPop : IPureKaraokeEffect<KineticTypewriterPopData>
{
    private const int GlowSteps = 32;
    private const long InkFlashUs = 180_000;

    public KineticTypewriterPopData Declare(DeclareContext source)
    {
        double strikeDurationMs = Math.Clamp(source.Parameters.GetNumber("strikeDurationMs"), 60.0, 450.0);
        double staggerMs = Math.Clamp(source.Parameters.GetNumber("staggerMs"), 10.0, 120.0);
        double impactOvershoot = Math.Clamp(source.Parameters.GetNumber("impactOvershoot"), 0.0, 0.65);
        double recoilPx = Math.Clamp(source.Parameters.GetNumber("recoilPx"), 0.0, 20.0);
        double flashIntensity = Math.Clamp(source.Parameters.GetNumber("flashIntensity"), 0.0, 1.0);
        double glowBlurPx = Math.Clamp(source.Parameters.GetNumber("glowBlurPx"), 0.0, 36.0);
        double carriageExitPx = Math.Clamp(source.Parameters.GetNumber("carriageExitPx"), 20.0, 400.0);
        ColorRgba flashColor = source.Parameters.GetColor("flashColor");

        MaterialValue flashMaterial = MaterialValue.Solid(flashColor);

        ImmutableArray<GlowValue> glowTable = ImmutableArray<GlowValue>.Empty;
        if (glowBlurPx > 0.0 && flashColor.Alpha > 0.0)
        {
            var builder = ImmutableArray.CreateBuilder<GlowValue>(GlowSteps + 1);
            for (int i = 0; i <= GlowSteps; i++)
            {
                double t = i / (double)GlowSteps;
                double opacity = Math.Clamp(flashColor.Alpha * (0.25 + 0.70 * t), 0.0, 1.0);
                builder.Add(new GlowValue(flashColor, opacity, glowBlurPx * (0.45 + 0.55 * t), spreadPx: 1.5 * t));
            }
            glowTable = builder.MoveToImmutable();
        }

        return new(
            strikeDurationMs,
            staggerMs,
            impactOvershoot,
            recoilPx,
            flashIntensity,
            carriageExitPx,
            flashMaterial,
            glowTable);
    }

    public void Evaluate(in TextFrame frame, KineticTypewriterPopData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var loads = frame.LineLoads;

        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            var families = frame.GeometryIndex.GetFamilies(load.Target);
            if (families.IsEmpty)
                continue;

            if (load.Phase == TextLinePhase.ExitReplica)
            {
                EvaluateLineExit(load, families, data, output);
                continue;
            }

            EvaluateActiveLine(in frame, load, families, tokens, data, output);
        }
    }

    private static void EvaluateLineExit(
        TextLineLoad load,
        ImmutableArray<TokenGeometrySample> families,
        KineticTypewriterPopData data,
        TextOutput output)
    {
        double exitP = Math.Clamp(load.ExitProgress, 0.0, 1.0);
        double fadeU = Math.Clamp((exitP - 0.25) / 0.70, 0.0, 1.0);
        double opacity = Math.Clamp(1.0 - Ease.OutCubic(fadeU), 0.0, 1.0);

        double sweepX;
        double dropY;
        double scaleY;
        if (exitP < 0.14)
        {
            double bellU = exitP / 0.14;
            sweepX = 10.0 * Math.Sin(bellU * Math.PI);
            dropY = -3.0 * Math.Sin(bellU * Math.PI);
            scaleY = 1.0 - 0.06 * Math.Sin(bellU * Math.PI);
        }
        else
        {
            double slideU = (exitP - 0.14) / 0.86;
            double easeSlide = Ease.InQuad(slideU);
            sweepX = -data.CarriageExitPx * easeSlide;
            dropY = 6.0 * easeSlide;
            scaleY = 1.0;
        }

        for (int i = 0; i < families.Length; i++)
        {
            var family = families[i];
            output.MultiplyOpacity(family.WithRuby, opacity);

            if (opacity > 0.001 && family.BaseGeometry.CanTransformIndependently)
            {
                Point2 pivot = family.BaseGeometry.AdvanceBounds.Center;
                Affine2 xform = ComposePivotTransform(pivot, sweepX, dropY, 1.0, Math.Max(0.05, scaleY), 0.0);
                output.AppendTransform(family.WithRuby, xform);
            }
        }
    }

    private static void EvaluateActiveLine(
        in TextFrame frame,
        TextLineLoad load,
        ImmutableArray<TokenGeometrySample> families,
        ImmutableArray<FrameToken> tokens,
        KineticTypewriterPopData data,
        TextOutput output)
    {
        int count = families.Length;
        long strikeUs = (long)Math.Round(data.StrikeDurationMs * 1000.0);
        long staggerUs = (long)Math.Round(data.StaggerMs * 1000.0);

        var presLoad = frame.Indexes.Presentations.Get(load.Line.BindingId);
        long? hideUs = load.HideTimeUs ?? presLoad?.HideTimeUs;
        if (hideUs is { } hUs && hUs > load.RevealTimeUs)
        {
            long lineSpanUs = hUs - load.RevealTimeUs;
            long maxEnterUs = Math.Max(120_000L, (long)(lineSpanUs * 0.55));
            long rawTotalUs = (count - 1) * staggerUs + strikeUs;
            if (rawTotalUs > maxEnterUs && rawTotalUs > 0)
            {
                double ratio = maxEnterUs / (double)rawTotalUs;
                staggerUs = Math.Max(8_000L, (long)Math.Round(staggerUs * ratio));
                strikeUs = Math.Max(45_000L, (long)Math.Round(strikeUs * ratio));
            }
        }

        for (int i = 0; i < count; i++)
        {
            var family = families[i];
            int rank = ComputeVisualRank(families, i);
            long enterStartUs = load.RevealTimeUs + rank * staggerUs;

            if (frame.TimeUs < enterStartUs)
            {
                output.MultiplyOpacity(family.WithRuby, 0.0);
                continue;
            }

            double enterU = Animation.Progress(frame.TimeUs, enterStartUs, enterStartUs + strikeUs);
            double opacity = enterU < 1.0 ? Math.Clamp(enterU / 0.22, 0.0, 1.0) : 1.0;
            output.MultiplyOpacity(family.WithRuby, opacity);

            double dx = 0.0;
            double dy = 0.0;
            double sx = 1.0;
            double sy = 1.0;
            double rotRad = 0.0;
            double flashAlpha = 0.0;
            double glowWeight = 0.0;

            // 1. Keybar entrance impact + damped settle
            if (enterU < 1.0)
            {
                double dropPhase = Ease.OutCubic(Math.Clamp(enterU / 0.32, 0.0, 1.0));
                dy += -16.0 * (1.0 - dropPhase);

                double impactWave = Math.Exp(-5.2 * enterU) * Math.Sin(enterU * Math.PI * 2.5) * (1.0 - enterU);
                double pop = data.ImpactOvershoot * impactWave;
                sx += pop * 1.05;
                sy += pop * 0.85;
                dy += data.RecoilPx * 0.5 * Math.Exp(-5.5 * enterU) * Math.Sin(enterU * Math.PI * 2.0);
                flashAlpha = Math.Max(flashAlpha, data.FlashIntensity * 0.60 * Math.Exp(-5.0 * enterU) * (1.0 - enterU));
            }

            // 2. Physical recoil tremor propagated from immediately succeeding 1-2 keystrokes
            for (int j = 0; j < count; j++)
            {
                if (j == i)
                    continue;
                int otherRank = ComputeVisualRank(families, j);
                int diff = otherRank - rank;
                if (diff == 1 || diff == 2)
                {
                    long otherStart = load.RevealTimeUs + otherRank * staggerUs;
                    if (frame.TimeUs >= otherStart && frame.TimeUs < otherStart + strikeUs)
                    {
                        double uN = (frame.TimeUs - otherStart) / (double)strikeUs;
                        if (uN < 0.78)
                        {
                            double w = diff == 1 ? 1.0 : 0.42;
                            double tremor = w * data.RecoilPx * Math.Exp(-6.0 * uN) * Math.Sin(uN * Math.PI * 5.0);
                            dy += Math.Abs(tremor) * 0.70;
                            dx += tremor * 0.35;
                            rotRad += (tremor / 90.0) * 0.6;
                        }
                    }
                }
            }

            // 3. Singing onset micro-kick + transient ink-impact fill layer + neighbor mechanical vibration
            int myTokenIdx = FindTokenIndex(tokens, family.WithRuby);
            if (myTokenIdx >= 0)
            {
                var myToken = tokens[myTokenIdx];
                if (myToken.Performance.TimeRange is { } tr && frame.TimeUs >= tr.StartUs)
                {
                    long sinceUs = frame.TimeUs - tr.StartUs;
                    if (sinceUs < strikeUs)
                    {
                        double onsetU = sinceUs / (double)strikeUs;
                        double strikeWave = Math.Exp(-4.5 * onsetU) * Math.Sin(onsetU * Math.PI * 2.5) * (1.0 - onsetU);
                        dy += data.RecoilPx * 1.15 * Math.Exp(-4.5 * onsetU) * Math.Sin(onsetU * Math.PI * 2.5);
                        sx += data.ImpactOvershoot * 0.85 * strikeWave;
                        sy += data.ImpactOvershoot * 0.75 * strikeWave;
                        glowWeight = Math.Max(glowWeight, myToken.Performance.IsCurrent ? Math.Max(0.45, 1.0 - 0.55 * onsetU) : (1.0 - onsetU));
                    }
                    else if (myToken.Performance.IsCurrent)
                    {
                        dy -= 2.0;
                        glowWeight = Math.Max(glowWeight, 0.42);
                    }

                    if (sinceUs < InkFlashUs)
                    {
                        double flashU = sinceUs / (double)InkFlashUs;
                        flashAlpha = Math.Max(flashAlpha, data.FlashIntensity * (1.0 - Ease.OutCubic(flashU)));
                    }
                }
            }

            // Neighbor vibration from currently striking tokens in the same line
            for (int t = 0; t < tokens.Length; t++)
            {
                var otherTok = tokens[t];
                if (otherTok.BindingId != load.Line.BindingId || otherTok.WithRuby == family.WithRuby)
                    continue;
                if (otherTok.Performance.TimeRange is not { } otr || frame.TimeUs < otr.StartUs)
                    continue;

                long oSinceUs = frame.TimeUs - otr.StartUs;
                if (oSinceUs >= 165_000)
                    continue;

                int otherFamIdx = FindFamilyIndex(families, otherTok.WithRuby);
                if (otherFamIdx < 0)
                    continue;

                int otherRank = ComputeVisualRank(families, otherFamIdx);
                int dist = Math.Abs(rank - otherRank);
                if (dist == 1 || dist == 2)
                {
                    double uO = oSinceUs / 165_000.0;
                    double w = dist == 1 ? 0.75 : 0.35;
                    double vib = w * data.RecoilPx * Math.Exp(-5.5 * uO) * Math.Sin(uO * Math.PI * 6.0);
                    dy += Math.Abs(vib) * 0.55;
                    dx += vib * 0.40;
                    rotRad += (vib / 100.0) * 0.5;
                }
            }

            // Apply transform safely
            if (family.BaseGeometry.CanTransformIndependently &&
                (Math.Abs(dx) > 1e-4 || Math.Abs(dy) > 1e-4 || Math.Abs(sx - 1.0) > 1e-4 || Math.Abs(sy - 1.0) > 1e-4 || Math.Abs(rotRad) > 1e-4))
            {
                Point2 pivot = family.BaseGeometry.AdvanceBounds.Center;
                Affine2 xform = ComposePivotTransform(
                    pivot,
                    dx,
                    dy,
                    Math.Max(0.05, sx),
                    Math.Max(0.05, sy),
                    rotRad);
                output.AppendTransform(family.WithRuby, xform);
            }

            // Apply transient ink-impact fill layer
            if (flashAlpha > 0.01)
            {
                output.AddMaterialLayer(
                    family.WithRuby,
                    TextState.Both,
                    MaterialPart.Fill,
                    data.FlashMaterial,
                    BlendMode.Add,
                    Math.Clamp(flashAlpha, 0.0, 1.0));
            }

            // Apply additive transient glow from prebuilt table (never overwrites user glow)
            if (!data.GlowTable.IsEmpty && glowWeight > 0.02)
            {
                int bucket = Math.Clamp((int)Math.Round(glowWeight * GlowSteps), 1, GlowSteps);
                output.AddGlow(family.WithRuby, TextState.Both, data.GlowTable[bucket], weight: 1.0);
            }
        }
    }

    private static int ComputeVisualRank(ImmutableArray<TokenGeometrySample> families, int index)
    {
        double myX = families[index].BaseGeometry.AdvanceBounds.Center.X;
        int rank = 0;
        for (int j = 0; j < families.Length; j++)
        {
            if (j == index)
                continue;
            double otherX = families[j].BaseGeometry.AdvanceBounds.Center.X;
            if (otherX < myX - 1e-3 || (Math.Abs(otherX - myX) <= 1e-3 && j < index))
                rank++;
        }
        return rank;
    }

    private static int FindTokenIndex(ImmutableArray<FrameToken> tokens, TokenFamilyTarget target)
    {
        for (int i = 0; i < tokens.Length; i++)
        {
            if (tokens[i].WithRuby == target)
                return i;
        }
        return -1;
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
