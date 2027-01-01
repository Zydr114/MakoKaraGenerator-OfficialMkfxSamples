using System;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record CatPawSettings(
    ColorRgba ShadowColor,
    double ShadowOpacity,
    double PawScale,
    bool EnableBeatMode,
    BeatClock Clock,
    VectorHandle PawVector) : PreparedEffect;

public sealed class CatPawBeatShadow : IPureKaraokeEffect<CatPawSettings>, IPureVisualEffect<CatPawSettings>
{
    private static readonly OutputId PawOut = new("pawShadows");
    private const long OnsetDurationUs = 920_000L;
    private const long BeatDurationUs = 540_000L;

    public CatPawSettings Declare(DeclareContext source)
    {
        double bpm = source.Parameters.GetNumber("fallbackBpm");
        string mode = source.Parameters.GetEnum("triggerMode");

        return new CatPawSettings(
            source.Parameters.GetColor("shadowColor"),
            source.Parameters.GetNumber("shadowOpacity"),
            source.Parameters.GetNumber("pawScale"),
            string.Equals(mode, "onsetAndBeat", StringComparison.Ordinal),
            new BeatClock(bpm, 0L),
            source.Resources.GetVector("cat-paw"))
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(PawOut, VisualPrimitiveKind.Paths, OverlayLayer.BehindText, VisualResourceKind.SvgVector)
            ]
        };
    }

    public void Evaluate(in TextFrame frame, CatPawSettings data, TextOutput output)
    {
    }

    public void EvaluateVisuals(in VisualFrame frame, CatPawSettings data, VisualOutput output)
    {
        var geoms = frame.FinalGeometry.Tokens;
        var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
        long nowUs = frame.TimeUs;

        // 预先在循环外计算最近节拍脉冲，避免帧内重复查询音频节拍索引
        bool hasRecentBeat = false;
        long beatAgeUs = 0L;
        long beatIndex = 0L;
        double beatStrength = 0.85;

        if (data.EnableBeatMode)
        {
            if (frame.Audio.Rhythm.Availability == AudioAvailability.Available)
            {
                long winStart = Math.Max(0L, nowUs - BeatDurationUs);
                var beats = frame.Audio.Rhythm.Beats(winStart, nowUs + 1L);
                if (beats.Length > 0)
                {
                    var latest = beats[beats.Length - 1];
                    beatAgeUs = nowUs - latest.TimeUs;
                    if (beatAgeUs >= 0 && beatAgeUs < BeatDurationUs)
                    {
                        hasRecentBeat = true;
                        beatIndex = latest.TimeUs / 100_000L;
                        beatStrength = Math.Clamp(0.65 + 0.35 * latest.Strength, 0.5, 1.0);
                    }
                }
            }

            if (!hasRecentBeat && data.Clock.BeatDurationUs > 1000.0)
            {
                double b = data.Clock.BeatAt(nowUs);
                long bIdx = (long)Math.Floor(b);
                long lastBeatUs = (long)Math.Round(bIdx * data.Clock.BeatDurationUs);
                beatAgeUs = nowUs - lastBeatUs;
                if (bIdx >= 0 && beatAgeUs >= 0 && beatAgeUs < BeatDurationUs)
                {
                    hasRecentBeat = true;
                    beatIndex = bIdx;
                    beatStrength = (bIdx % 2 == 0) ? 0.95 : 0.72;
                }
            }
        }

        int budget = 48;

        for (int i = 0; i < geoms.Length; i++)
        {
            if (budget <= 0) break;

            var tokenGeom = geoms[i];
            var baseGeo = tokenGeom.BaseGeometry;
            if (!baseGeo.CanTransformIndependently || baseGeo.InkBounds is not { } ink) continue;
            if (ink.Width < 2.0 || ink.Height < 2.0) continue;

            var pres = frame.Indexes.Presentations.Get(tokenGeom.WithRuby.BindingId);
            long revealUs = pres?.RevealTimeUs ?? 0L;
            double lineFade = Smooth((nowUs - revealUs) / 150_000.0);
            if (pres?.HideTimeUs is { } hideUs)
            {
                lineFade *= Smooth((hideUs - nowUs) / 150_000.0);
            }
            if (lineFade < 0.01) continue;

            // 查找对应 FrameToken 以获取演唱时钟和进度
            TimeRange? tokenRange = null;
            bool isCurrent = false;
            for (int k = 0; k < tokens.Length; k++)
            {
                if (tokens[k].WithRuby == tokenGeom.WithRuby)
                {
                    tokenRange = tokens[k].Performance.TimeRange;
                    isCurrent = tokens[k].Performance.IsCurrent;
                    break;
                }
            }

            if (tokenRange is null) continue;
            var tr = tokenRange.Value;
            ulong seed = (ulong)(uint)(i + 1) * 2654435761UL
                       ^ (ulong)(uint)(tr.StartUs / 1000L) * 2246822519UL;

            // 选取字族内首个真实独立字符簇作为附着目标（若不可独立则使用 TokenFamilyTarget）
            TextTarget attachTarget = tokenGeom.WithRuby;
            double refHeight = ink.Height;

            // 1) 起唱点拍背后猫爪虚影
            long onsetAgeUs = nowUs - tr.StartUs;
            if (onsetAgeUs >= 0L && onsetAgeUs < OnsetDurationUs)
            {
                budget--;
                double u = onsetAgeUs / (double)OnsetDurationUs;

                // 按压微弹（先略微压缩再弹开），随后柔雾扩散消散
                double pressCurve = u < 0.24
                    ? Ease.OutBack(u / 0.24)
                    : 1.0 + 0.28 * Ease.OutCubic((u - 0.24) / 0.76);

                double alphaCurve = Smooth(u / 0.07) * (1.0 - Ease.InQuad(Math.Max(0.0, (u - 0.14) / 0.86)));
                double alpha = Math.Clamp(data.ShadowOpacity * lineFade * alphaCurve, 0.0, 1.0);

                if (alpha > 0.012)
                {
                    double sign = (i % 2 == 0) ? -1.0 : 1.0;
                    double tiltDeg = sign * (9.0 + 11.0 * frame.Random.GetUnitDouble("paw_tilt", seed));
                    double tiltRad = tiltDeg * (Math.PI / 180.0);

                    double pawSize = Math.Max(refHeight, 36.0) * 1.18 * data.PawScale * (0.74 + 0.26 * pressCurve);
                    double offX = sign * refHeight * (0.06 + 0.06 * frame.Random.GetUnitDouble("paw_ox", seed));
                    double offY = refHeight * (0.08 + 0.06 * Ease.OutCubic(u));

                    DrawPaw(output, attachTarget, data.PawVector, data.ShadowColor.WithAlpha(data.ShadowColor.Alpha * alpha),
                        pawSize, tiltRad, offX, offY);
                }
            }

            // 2) 音频节拍强拍脉冲猫爪虚影（在当前正在演唱的词元背后叠加轻盈节奏共振印记）
            if (hasRecentBeat && isCurrent && budget > 0)
            {
                // 避免与同一词元刚起唱瞬间完全重叠（错开 90ms）
                if (Math.Abs(onsetAgeUs - beatAgeUs) > 90_000L)
                {
                    budget--;
                    double bu = beatAgeUs / (double)BeatDurationUs;
                    double beatPress = bu < 0.25
                        ? Ease.OutBack(bu / 0.25)
                        : 1.0 + 0.34 * Ease.OutCubic((bu - 0.25) / 0.75);
                    double beatAlphaCurve = Smooth(bu / 0.08) * (1.0 - Ease.InQuad(Math.Max(0.0, (bu - 0.12) / 0.88)));
                    double beatAlpha = Math.Clamp(data.ShadowOpacity * 0.72 * beatStrength * lineFade * beatAlphaCurve, 0.0, 1.0);

                    if (beatAlpha > 0.012)
                    {
                        double bSign = (beatIndex % 2 == 0) ? 1.0 : -1.0;
                        double bTilt = bSign * 14.0 * (Math.PI / 180.0);
                        double bSize = Math.Max(refHeight, 36.0) * 1.28 * data.PawScale * (0.78 + 0.24 * beatPress);
                        double bOffX = bSign * refHeight * 0.10;
                        double bOffY = refHeight * (0.10 + 0.08 * Ease.OutCubic(bu));

                        DrawPaw(output, attachTarget, data.PawVector, data.ShadowColor.WithAlpha(data.ShadowColor.Alpha * beatAlpha),
                            bSize, bTilt, bOffX, bOffY);
                    }
                }
            }
        }
    }

    private static void DrawPaw(
        VisualOutput output,
        TextTarget target,
        VectorHandle vector,
        ColorRgba tint,
        double size,
        double angleRad,
        double offsetX,
        double offsetY)
    {
        if (size < 2.0 || tint.Alpha < 0.008) return;

        double cos = Math.Cos(angleRad);
        double sin = Math.Sin(angleRad);
        double a = size * cos;
        double b = size * sin;
        double c = -size * sin;
        double d = size * cos;
        double tx = offsetX - 0.5 * (a + c);
        double ty = offsetY - 0.5 * (b + d);

        output.DrawAttachedVector(
            PawOut,
            target,
            new VectorVisual(vector, new Affine2(a, b, c, d, tx, ty), tint),
            GlyphAnchor.InkCenter,
            GeometryFollow.Full);
    }

    private static double Smooth(double u)
    {
        u = Math.Clamp(u, 0.0, 1.0);
        return u * u * (3.0 - 2.0 * u);
    }
}
