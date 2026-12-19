using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record KaraokeTiltPulseData(
    double PeakScale,
    double MaxTiltRad,
    double LiftPx,
    double AttackUs,
    double TailDecayUs,
    bool PreserveAfterSung,
    ImmutableArray<GlowValue> GlowTable,
    ImmutableArray<ShadowValue> AuraTable,
    ImmutableArray<MaterialValue> FillTable,
    ImmutableDictionary<TokenId, ulong> TokenSeedTable) : PreparedEffect;

public sealed class KaraokeTiltPulse : IPureKaraokeEffect<KaraokeTiltPulseData>
{
    private const int StyleSteps = 32;

    public KaraokeTiltPulseData Declare(DeclareContext source)
    {
        double peakScale = Math.Clamp(source.Parameters.GetNumber("peakScale"), 0.8, 2.2);
        double maxTiltDeg = Math.Clamp(source.Parameters.GetNumber("maxTiltDeg"), 0.0, 30.0);
        double maxTiltRad = maxTiltDeg * (Math.PI / 180.0);
        double liftPx = source.Parameters.GetNumber("liftPx");
        double attackUs = Math.Max(10_000.0, source.Parameters.GetDuration("attackDuration"));
        double tailDecayUs = Math.Max(0.0, source.Parameters.GetDuration("tailDecayDuration"));
        bool preserveAfterSung = source.Parameters.GetBoolean("preserveAfterSung");

        bool enablePulseFill = source.Parameters.GetBoolean("enablePulseFill");
        ColorRgba baseFillColor = source.Parameters.GetColor("baseFillColor");
        ColorRgba pulseFillColor = source.Parameters.GetColor("pulseFillColor");

        double rimBlurPx = Math.Clamp(source.Parameters.GetNumber("rimBlurPx"), 0.0, 24.0);
        double rimSpreadPx = Math.Clamp(source.Parameters.GetNumber("rimSpreadPx"), 0.0, 12.0);
        double rimOpacity = Math.Clamp(source.Parameters.GetNumber("rimOpacity"), 0.0, 1.0);
        ColorRgba rimColor = source.Parameters.GetColor("rimColor");

        double auraBlurPx = Math.Clamp(source.Parameters.GetNumber("auraBlurPx"), 0.0, 48.0);
        double auraOpacity = Math.Clamp(source.Parameters.GetNumber("auraOpacity"), 0.0, 1.0);
        ColorRgba auraColor = source.Parameters.GetColor("auraColor");

        ImmutableArray<GlowValue> glowTable = ImmutableArray<GlowValue>.Empty;
        if ((rimBlurPx > 0.0 || rimSpreadPx > 0.0) && rimOpacity > 0.0)
        {
            var glowBuilder = ImmutableArray.CreateBuilder<GlowValue>(StyleSteps + 1);
            for (int i = 0; i <= StyleSteps; i++)
            {
                double t = i / (double)StyleSteps;
                double op = Math.Clamp(rimOpacity * t, 0.0, 1.0);
                glowBuilder.Add(new GlowValue(rimColor, op, rimBlurPx, spreadPx: rimSpreadPx * t));
            }
            glowTable = glowBuilder.MoveToImmutable();
        }

        ImmutableArray<ShadowValue> auraTable = ImmutableArray<ShadowValue>.Empty;
        if (auraBlurPx > 0.0 && auraOpacity > 0.0)
        {
            var auraBuilder = ImmutableArray.CreateBuilder<ShadowValue>(StyleSteps + 1);
            for (int i = 0; i <= StyleSteps; i++)
            {
                double t = i / (double)StyleSteps;
                double op = Math.Clamp(auraOpacity * t, 0.0, 1.0);
                auraBuilder.Add(new ShadowValue(auraColor, op, angleDegrees: 90.0, distancePx: 0.0, blurRadiusPx: auraBlurPx));
            }
            auraTable = auraBuilder.MoveToImmutable();
        }

        ImmutableArray<MaterialValue> fillTable = ImmutableArray<MaterialValue>.Empty;
        if (enablePulseFill)
        {
            var fillBuilder = ImmutableArray.CreateBuilder<MaterialValue>(StyleSteps + 1);
            for (int i = 0; i <= StyleSteps; i++)
            {
                double t = i / (double)StyleSteps;
                ColorRgba col = LerpColor(baseFillColor, pulseFillColor, t);
                fillBuilder.Add(MaterialValue.Solid(col));
            }
            fillTable = fillBuilder.MoveToImmutable();
        }

        var seedBuilder = ImmutableDictionary.CreateBuilder<TokenId, ulong>();
        var srcTokens = source.Content.Tokens;
        for (int i = 0; i < srcTokens.Length; i++)
        {
            seedBuilder.Add(srcTokens[i].Id, (ulong)i);
        }

        return new KaraokeTiltPulseData(
            peakScale,
            maxTiltRad,
            liftPx,
            attackUs,
            tailDecayUs,
            preserveAfterSung,
            glowTable,
            auraTable,
            fillTable,
            seedBuilder.ToImmutable());
    }

    public void Evaluate(in TextFrame frame, KaraokeTiltPulseData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;
        var loads = frame.LineLoads;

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
                continue;

            double motionEnvelope = 0.0;
            double styleEnvelope = 0.0;

            if (token.Performance.TimeRange is { } range)
            {
                long durUs = Math.Max(1L, range.DurationUs);
                long elapsedUs = frame.TimeUs - range.StartUs;

                if (elapsedUs >= 0L && frame.TimeUs < range.EndUs)
                {
                    double attackDur = Math.Min(data.AttackUs, durUs * 0.45);
                    double attackP = attackDur > 1.0 ? Math.Clamp(elapsedUs / attackDur, 0.0, 1.0) : 1.0;
                    double p = Math.Clamp(elapsedUs / (double)durUs, 0.0, 1.0);
                    double sustain = 1.0 - 0.18 * p * p;
                    motionEnvelope = Curves.EaseOut(attackP) * sustain;
                    styleEnvelope = Curves.EaseOut(attackP) * (1.0 - 0.12 * p);
                }
                else if (frame.TimeUs >= range.EndUs)
                {
                    if (data.PreserveAfterSung)
                    {
                        styleEnvelope = 1.0;
                    }
                    else if (data.TailDecayUs > 1.0)
                    {
                        long postUs = frame.TimeUs - range.EndUs;
                        if (postUs < (long)data.TailDecayUs)
                        {
                            double decayU = Math.Clamp(postUs / data.TailDecayUs, 0.0, 1.0);
                            double decay = 1.0 - Curves.EaseOut(decayU);
                            motionEnvelope = 0.82 * decay;
                            styleEnvelope = 0.88 * decay;
                        }
                    }
                }
            }
            else if (token.Performance.IsCurrent && token.Performance.Progress is { } progress)
            {
                double sinEnv = Math.Sin(Math.Clamp(progress, 0.0, 1.0) * Math.PI);
                motionEnvelope = sinEnv;
                styleEnvelope = sinEnv;
            }
            else if (data.PreserveAfterSung && token.Performance.IsSung)
            {
                styleEnvelope = 1.0;
            }

            if (motionEnvelope <= 1e-4 && styleEnvelope <= 1e-4)
                continue;

            TokenGeometrySample? geometry = null;
            for (int g = 0; g < geometries.Length; g++)
            {
                if (geometries[g].WithRuby == token.WithRuby)
                {
                    geometry = geometries[g];
                    break;
                }
            }

            if (geometry is null || !geometry.BaseGeometry.CanTransformIndependently)
                continue;

            if (motionEnvelope > 1e-4)
            {
                double scale = Math.Max(0.05, 1.0 + (data.PeakScale - 1.0) * motionEnvelope);

                ulong seedIdx = data.TokenSeedTable.ContainsKey(token.TokenId)
                    ? data.TokenSeedTable[token.TokenId]
                    : (ulong)i;
                double randUnit = frame.Random.GetUnitDouble("tilt", seedIdx);
                double signedFactor = (i & 1) == 0 ? (0.45 + 0.55 * randUnit) : -(0.45 + 0.55 * randUnit);
                double angle = data.MaxTiltRad * signedFactor * motionEnvelope;

                double cos = Math.Cos(angle);
                double sin = Math.Sin(angle);
                double a = scale * cos;
                double b = scale * sin;
                double c = -scale * sin;
                double d = scale * cos;

                Point2 pivot = geometry.BaseGeometry.AdvanceBounds.Center;
                double tx = pivot.X - (a * pivot.X + c * pivot.Y);
                double ty = pivot.Y - (b * pivot.X + d * pivot.Y) - data.LiftPx * motionEnvelope;

                output.AppendTransform(token.WithRuby, new Affine2(a, b, c, d, tx, ty));
            }

            if (styleEnvelope > 0.01)
            {
                int bucket = Math.Clamp((int)Math.Round(styleEnvelope * StyleSteps), 1, StyleSteps);

                if (!data.GlowTable.IsEmpty)
                    output.SetGlow(token.WithRuby, TextState.Both, data.GlowTable[bucket]);

                if (!data.AuraTable.IsEmpty)
                    output.SetShadow(token.WithRuby, TextState.Both, data.AuraTable[bucket]);

                if (!data.FillTable.IsEmpty)
                    output.SetFill(token.WithRuby, TextState.Both, data.FillTable[bucket]);
            }
        }
    }

    private static ColorRgba LerpColor(ColorRgba a, ColorRgba b, double t)
    {
        double u = Math.Clamp(t, 0.0, 1.0);
        return new ColorRgba(
            Math.Clamp(a.Red + (b.Red - a.Red) * u, 0.0, 1.0),
            Math.Clamp(a.Green + (b.Green - a.Green) * u, 0.0, 1.0),
            Math.Clamp(a.Blue + (b.Blue - a.Blue) * u, 0.0, 1.0),
            Math.Clamp(a.Alpha + (b.Alpha - a.Alpha) * u, 0.0, 1.0));
    }
}
