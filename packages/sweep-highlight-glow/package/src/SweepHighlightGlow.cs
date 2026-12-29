using System;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record SweepHighlightGlowData(
    WipeValue WipeStyle,
    bool HasGlow,
    GlowValue PulseGlow,
    long PreCueUs) : PreparedEffect;

/// <summary>
/// 逐字扫光高亮辉光（SDK 2.10）：
/// 零位移、零形变的纯样式跟唱强调，通过 SetWipe 高亮光带与非覆盖式 AddGlow 瞬态辉光脉冲
/// 突显当前演唱音节，并支持起唱前温和预亮提示。
/// </summary>
public sealed class SweepHighlightGlow : IPureKaraokeEffect<SweepHighlightGlowData>
{
    private const long TailFadeUs = 220_000;

    public SweepHighlightGlowData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        ColorRgba hiColor = p.GetColor("highlightColor");
        double hiWidth = Math.Clamp(p.GetNumber("highlightWidthRatio"), 0.05, 1.6);
        double feather = Math.Clamp(p.GetNumber("wipeFeatherRatio"), 0.0, 1.2);

        WipeHighlightValue hi = new WipeHighlightValue(hiColor, hiWidth, opacity: 1.0, WipeHighlightBlend.Screen);
        WipeValue wipeStyle = new WipeValue(feather, hi);

        double glowOpacity = Math.Clamp(p.GetNumber("glowOpacity"), 0.0, 1.0);
        double glowBlurPx = Math.Clamp(p.GetNumber("glowBlurPx"), 0.0, 42.0);
        ColorRgba glowColor = p.GetColor("glowColor");
        bool hasGlow = glowOpacity > 1e-4 && glowBlurPx > 1e-4 && glowColor.Alpha > 1e-4;
        GlowValue pulseGlow = new GlowValue(glowColor, glowOpacity, glowBlurPx, spreadPx: 1.4);

        long preCueUs = Math.Max(0L, (long)Math.Round(p.GetNumber("preCueMs") * 1000.0));

        return new SweepHighlightGlowData(wipeStyle, hasGlow, pulseGlow, preCueUs);
    }

    public void Evaluate(in TextFrame frame, SweepHighlightGlowData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            var load = frame.GeometryIndex.GetLineLoad(token.BindingId);
            if (load is { Phase: TextLinePhase.ExitReplica })
                continue;

            output.SetWipe(token.WithRuby, data.WipeStyle);

            if (!data.HasGlow)
                continue;

            double glowWeight = 0.0;
            if (token.Performance.TimeRange is { } range && range.DurationUs > 0)
            {
                if (frame.TimeUs < range.StartUs)
                {
                    if (data.PreCueUs > 0)
                    {
                        long untilUs = range.StartUs - frame.TimeUs;
                        if (untilUs < data.PreCueUs)
                        {
                            double u = 1.0 - Math.Clamp(untilUs / (double)data.PreCueUs, 0.0, 1.0);
                            glowWeight = 0.35 * (0.5 - 0.5 * Math.Cos(u * Math.PI));
                        }
                    }
                }
                else if (frame.TimeUs < range.EndUs)
                {
                    double p = Math.Clamp((frame.TimeUs - range.StartUs) / (double)range.DurationUs, 0.0, 1.0);
                    double attack = Ease.OutCubic(Math.Clamp(p / 0.22, 0.0, 1.0));
                    double sustain = 0.72 + 0.28 * Math.Sin(p * Math.PI);
                    glowWeight = 0.35 + 0.65 * attack * sustain;
                }
                else
                {
                    long afterUs = frame.TimeUs - range.EndUs;
                    if (afterUs < TailFadeUs)
                    {
                        double t = Math.Clamp(afterUs / (double)TailFadeUs, 0.0, 1.0);
                        glowWeight = 0.72 * (1.0 - Ease.OutCubic(t));
                    }
                }
            }
            else if (token.Performance.IsCurrent && token.Performance.Progress is { } progress)
            {
                glowWeight = 0.4 + 0.6 * Math.Sin(Math.Clamp(progress, 0.0, 1.0) * Math.PI);
            }

            if (glowWeight > 0.01)
                output.AddGlow(token.WithRuby, TextState.Both, data.PulseGlow, Math.Clamp(glowWeight, 0.0, 1.0));
        }
    }
}
