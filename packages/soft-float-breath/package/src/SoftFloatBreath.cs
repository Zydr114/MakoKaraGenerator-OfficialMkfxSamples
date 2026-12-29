using System;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record SoftFloatBreathData(
    double FloatHeightPx,
    double BreathScale,
    bool KeepHoverAfterSung,
    long ReleaseUs,
    bool HasGlow,
    GlowValue SoftGlow) : PreparedEffect;

/// <summary>
/// 柔和起唱微浮呼吸（SDK 2.10）：
/// 抒情慢歌首选的克制唱字强调。演唱时轻托上浮并微幅呼吸放大，叠加非覆盖式柔光，
/// 退场期（ExitReplica）透传让位，100% 保持原字体锐利可读。
/// </summary>
public sealed class SoftFloatBreath : IPureKaraokeEffect<SoftFloatBreathData>
{
    public SoftFloatBreathData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        double floatHeightPx = Math.Clamp(p.GetNumber("floatHeightPx"), 0.0, 28.0);
        double breathScale = Math.Clamp(p.GetNumber("breathScale"), 1.0, 1.4);
        bool keepHover = string.Equals(p.GetEnum("afterSungMode"), "hover", StringComparison.Ordinal);
        long releaseUs = Math.Max(60_000L, p.GetDuration("releaseDuration"));

        double glowBlurPx = Math.Clamp(p.GetNumber("glowBlurPx"), 0.0, 36.0);
        double glowOpacity = Math.Clamp(p.GetNumber("glowOpacity"), 0.0, 1.0);
        ColorRgba glowColor = p.GetColor("glowColor");
        bool hasGlow = glowBlurPx > 1e-4 && glowOpacity > 1e-4 && glowColor.Alpha > 1e-4;
        GlowValue softGlow = new GlowValue(glowColor, glowOpacity, glowBlurPx, spreadPx: 0.8);

        return new SoftFloatBreathData(
            floatHeightPx,
            breathScale,
            keepHover,
            releaseUs,
            hasGlow,
            softGlow);
    }

    public void Evaluate(in TextFrame frame, SoftFloatBreathData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            var load = frame.GeometryIndex.GetLineLoad(token.BindingId);
            if (load is { Phase: TextLinePhase.ExitReplica })
                continue;

            double motionWeight = 0.0;
            double glowWeight = 0.0;

            if (token.Performance.TimeRange is { } range && range.DurationUs > 0)
            {
                if (frame.TimeUs >= range.StartUs && frame.TimeUs < range.EndUs)
                {
                    double p = Math.Clamp((frame.TimeUs - range.StartUs) / (double)range.DurationUs, 0.0, 1.0);
                    double rise = Math.Sin(Math.Clamp(p / 0.35, 0.0, 1.0) * (Math.PI * 0.5));
                    double bell = 0.65 + 0.35 * Math.Sin(p * Math.PI);
                    motionWeight = data.KeepHoverAfterSung ? rise : rise * bell;
                    glowWeight = Math.Sin(p * Math.PI);
                }
                else if (frame.TimeUs >= range.EndUs)
                {
                    long afterUs = frame.TimeUs - range.EndUs;
                    if (data.KeepHoverAfterSung)
                    {
                        double settle = 0.5 - 0.5 * Math.Cos(Math.Clamp(afterUs / (double)data.ReleaseUs, 0.0, 1.0) * Math.PI);
                        motionWeight = 1.0 - 0.65 * settle;
                        glowWeight = 0.18 * (1.0 - settle);
                    }
                    else if (afterUs < data.ReleaseUs)
                    {
                        double t = Math.Clamp(afterUs / (double)data.ReleaseUs, 0.0, 1.0);
                        double fade = 1.0 - (0.5 - 0.5 * Math.Cos(t * Math.PI));
                        motionWeight = 0.65 * fade;
                        glowWeight = 0.25 * fade;
                    }
                }
            }
            else if (token.Performance.IsCurrent && token.Performance.Progress is { } progress)
            {
                double sinEnv = Math.Sin(Math.Clamp(progress, 0.0, 1.0) * Math.PI);
                motionWeight = sinEnv;
                glowWeight = sinEnv;
            }

            if (motionWeight <= 1e-4 && glowWeight <= 1e-4)
                continue;

            TokenGeometrySample? geom = null;
            for (int g = 0; g < geometries.Length; g++)
            {
                if (geometries[g].WithRuby == token.WithRuby)
                {
                    geom = geometries[g];
                    break;
                }
            }

            if (geom is null || !geom.BaseGeometry.CanTransformIndependently)
                continue;

            if (motionWeight > 1e-4)
            {
                double scale = Math.Max(0.05, 1.0 + (data.BreathScale - 1.0) * motionWeight);
                double liftY = -data.FloatHeightPx * motionWeight;
                Rect2 adv = geom.BaseGeometry.AdvanceBounds;
                Point2 pivot = new Point2(adv.Center.X, adv.Bottom);
                Affine2 xf = Affine2.Translation(0.0, liftY).Compose(Affine2.ScaleAt(scale, pivot));
                output.AppendTransform(token.WithRuby, xf);
            }

            if (data.HasGlow && glowWeight > 0.01)
            {
                output.AddGlow(token.WithRuby, TextState.Both, data.SoftGlow, Math.Clamp(glowWeight, 0.0, 1.0));
            }
        }
    }
}
