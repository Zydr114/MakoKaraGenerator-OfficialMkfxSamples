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
    bool EnableRandomTilt,
    bool HasGlow,
    GlowValue PulseGlow,
    bool HasAura,
    ShadowValue PulseAura,
    ImmutableDictionary<TokenId, ulong> TokenSeedTable) : PreparedEffect;

/// <summary>
/// 轻快弹跳微倾（SDK 2.10 重构）：
/// 起唱瞬间触发弹出放大、确定性交替/随机微倾与非覆盖式瞬态辉光/柔影脉冲（AddGlow / AddShadow），
/// 完整保留原有文字材质与配色。
/// </summary>
public sealed class KaraokeTiltPulse : IPureKaraokeEffect<KaraokeTiltPulseData>
{
    public KaraokeTiltPulseData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        double peakScale = Math.Clamp(p.GetNumber("peakScale"), 0.9, 2.0);
        double maxTiltDeg = Math.Clamp(p.GetNumber("maxTiltDeg"), 0.0, 25.0);
        double maxTiltRad = maxTiltDeg * (Math.PI / 180.0);
        double liftPx = p.GetNumber("liftPx");
        double attackUs = Math.Max(10_000.0, p.GetDuration("attackDuration"));
        double tailDecayUs = Math.Max(0.0, p.GetDuration("tailDecayDuration"));
        bool enableRandomTilt = p.GetBoolean("enableRandomTilt");

        double glowOpacity = Math.Clamp(p.GetNumber("glowOpacity"), 0.0, 1.0);
        double glowBlurPx = Math.Clamp(p.GetNumber("glowBlurPx"), 0.0, 36.0);
        ColorRgba glowColor = p.GetColor("glowColor");
        bool hasGlow = glowOpacity > 1e-4 && glowBlurPx > 1e-4 && glowColor.Alpha > 1e-4;
        GlowValue pulseGlow = new GlowValue(glowColor, glowOpacity, glowBlurPx, spreadPx: 1.5);

        double auraOpacity = Math.Clamp(p.GetNumber("auraOpacity"), 0.0, 1.0);
        double auraBlurPx = Math.Clamp(p.GetNumber("auraBlurPx"), 0.0, 40.0);
        ColorRgba auraColor = p.GetColor("auraColor");
        bool hasAura = auraOpacity > 1e-4 && auraBlurPx > 1e-4 && auraColor.Alpha > 1e-4;
        ShadowValue pulseAura = new ShadowValue(auraColor, auraOpacity, angleDegrees: 90.0, distancePx: 0.0, blurRadiusPx: auraBlurPx);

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
            enableRandomTilt,
            hasGlow,
            pulseGlow,
            hasAura,
            pulseAura,
            seedBuilder.ToImmutable());
    }

    public void Evaluate(in TextFrame frame, KaraokeTiltPulseData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            var load = frame.GeometryIndex.GetLineLoad(token.BindingId);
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
                else if (frame.TimeUs >= range.EndUs && data.TailDecayUs > 1.0)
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
            else if (token.Performance.IsCurrent && token.Performance.Progress is { } progress)
            {
                double sinEnv = Math.Sin(Math.Clamp(progress, 0.0, 1.0) * Math.PI);
                motionEnvelope = sinEnv;
                styleEnvelope = sinEnv;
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

                double angle = 0.0;
                if (data.MaxTiltRad > 1e-5)
                {
                    double signedFactor;
                    if (data.EnableRandomTilt)
                    {
                        ulong seedIdx = data.TokenSeedTable.ContainsKey(token.TokenId)
                            ? data.TokenSeedTable[token.TokenId]
                            : (ulong)i;
                        double randUnit = frame.Random.GetUnitDouble("tilt", seedIdx);
                        signedFactor = (i & 1) == 0 ? (0.45 + 0.55 * randUnit) : -(0.45 + 0.55 * randUnit);
                    }
                    else
                    {
                        signedFactor = (i & 1) == 0 ? 1.0 : -1.0;
                    }
                    angle = data.MaxTiltRad * signedFactor * motionEnvelope;
                }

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

            double clampedStyle = Math.Clamp(styleEnvelope, 0.0, 1.0);
            if (clampedStyle > 0.01)
            {
                if (data.HasGlow)
                    output.AddGlow(token.WithRuby, TextState.Both, data.PulseGlow, clampedStyle);
                if (data.HasAura)
                    output.AddShadow(token.WithRuby, TextState.Both, data.PulseAura, clampedStyle);
            }
        }
    }
}
