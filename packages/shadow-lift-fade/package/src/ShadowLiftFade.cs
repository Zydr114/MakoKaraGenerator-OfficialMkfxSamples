using System;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record ShadowLiftFadeData(
    double LiftDistancePx,
    bool HasShadow,
    ShadowValue LiftShadow,
    long EnterDurationUs) : PreparedEffect;

/// <summary>
/// 浮影轻起（SDK 2.10）：
/// 文字伴随 SDK 2.1 非覆盖式临时柔影（AddShadow）自贴地状态缓缓浮起落定，
/// 退场轻落淡出，演唱驻留期 100% 透传原字。
/// </summary>
public sealed class ShadowLiftFade : IPureKaraokeEffect<ShadowLiftFadeData>
{
    private const long StaggerUs = 24_000;

    public ShadowLiftFadeData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        double liftPx = Math.Clamp(p.GetNumber("liftDistancePx"), 0.0, 48.0);
        double blurPx = Math.Clamp(p.GetNumber("shadowBlurPx"), 2.0, 40.0);
        double opacity = Math.Clamp(p.GetNumber("shadowOpacity"), 0.0, 1.0);
        long enterUs = Math.Max(120_000L, (long)Math.Round(p.GetNumber("enterDurationMs") * 1000.0));

        bool hasShadow = opacity > 1e-4;
        ShadowValue liftShadow = new ShadowValue(
            new ColorRgba(0.02, 0.04, 0.10, 1.0),
            opacity,
            angleDegrees: 90.0,
            distancePx: Math.Max(4.0, liftPx * 0.65),
            blurRadiusPx: blurPx);

        return new ShadowLiftFadeData(liftPx, hasShadow, liftShadow, enterUs);
    }

    public void Evaluate(in TextFrame frame, ShadowLiftFadeData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;
        var loads = frame.LineLoads;

        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            var bindingId = load.Line.BindingId;

            int lineCount = 0;
            for (int i = 0; i < tokens.Length; i++)
            {
                if (tokens[i].BindingId == bindingId)
                    lineCount++;
            }
            if (lineCount == 0)
                continue;

            bool isExit = load.Phase == TextLinePhase.ExitReplica;
            int idxInLine = 0;

            for (int i = 0; i < tokens.Length; i++)
            {
                var token = tokens[i];
                if (token.BindingId != bindingId)
                    continue;

                int ord = idxInLine++;
                var geom = FindGeometry(geometries, token.WithRuby);
                if (geom is null || !geom.BaseGeometry.CanTransformIndependently)
                    continue;

                Point2 pivot = geom.BaseGeometry.AdvanceBounds.Center;

                if (isExit)
                {
                    long hideUs = load.HideTimeUs ?? frame.TimeUs;
                    long exitDurUs = Math.Max(1L, load.ExitDurationUs);
                    double exitU = ComputeStaggered(frame.TimeUs, hideUs, exitDurUs, ord, lineCount, 300_000L, 18_000L);
                    if (exitU >= 1.0)
                    {
                        output.MultiplyOpacity(token.WithRuby, 0.0);
                        continue;
                    }
                    if (exitU > 0.0)
                    {
                        double eased = Ease.OutCubic(exitU);
                        output.MultiplyOpacity(token.WithRuby, Math.Clamp(1.0 - eased, 0.0, 1.0));
                        double dropY = data.LiftDistancePx * 0.65 * eased;
                        double scale = Math.Max(0.05, 1.0 - 0.05 * eased);
                        output.AppendTransform(token.WithRuby, Affine2.Translation(0.0, dropY).Compose(Affine2.ScaleAt(scale, pivot)));
                        if (data.HasShadow)
                        {
                            double sw = Math.Sin(exitU * Math.PI) * (1.0 - eased);
                            if (sw > 0.01)
                                output.AddShadow(token.WithRuby, TextState.Both, data.LiftShadow, sw);
                        }
                    }
                    continue;
                }

                long availEnterUs = data.EnterDurationUs + Math.Max(0, lineCount - 1) * StaggerUs;
                var presLoad = frame.Indexes.Presentations.Get(bindingId);
                long? hideTime = load.HideTimeUs ?? presLoad?.HideTimeUs;
                if (hideTime is { } hUs && hUs > load.RevealTimeUs)
                    availEnterUs = Math.Min(availEnterUs, Math.Max(140_000L, (long)((hUs - load.RevealTimeUs) * 0.65)));

                double enterU = ComputeStaggered(frame.TimeUs, load.RevealTimeUs, availEnterUs, ord, lineCount, data.EnterDurationUs, StaggerUs);
                if (enterU <= 0.0)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }
                if (enterU < 1.0)
                {
                    double eased = Ease.OutCubic(enterU);
                    output.MultiplyOpacity(token.WithRuby, Math.Clamp(eased, 0.0, 1.0));
                    double dy = data.LiftDistancePx * (1.0 - eased);
                    double scale = Math.Max(0.05, 0.94 + 0.06 * eased);
                    output.AppendTransform(token.WithRuby, Affine2.Translation(0.0, dy).Compose(Affine2.ScaleAt(scale, pivot)));
                    if (data.HasShadow)
                    {
                        double sw = Math.Sin(enterU * Math.PI);
                        if (sw > 0.01)
                            output.AddShadow(token.WithRuby, TextState.Both, data.LiftShadow, sw);
                    }
                }
            }
        }
    }

    private static double ComputeStaggered(long timeUs, long startUs, long windowUs, int rank, int count, long charUs, long staggerUs)
    {
        long totalNeeded = (long)Math.Max(0, count - 1) * staggerUs + charUs;
        double scale = (windowUs > 0 && totalNeeded > windowUs) ? windowUs / (double)totalNeeded : 1.0;
        long effChar = Math.Max(1L, (long)Math.Round(charUs * scale));
        long effStagger = (long)Math.Round(staggerUs * scale);
        long s = startUs + rank * effStagger;
        return Animation.Progress(timeUs, s, s + effChar);
    }

    private static TokenGeometrySample? FindGeometry(
        System.Collections.Immutable.ImmutableArray<TokenGeometrySample> geometries,
        TokenFamilyTarget target)
    {
        for (int i = 0; i < geometries.Length; i++)
        {
            if (geometries[i].WithRuby == target)
                return geometries[i];
        }
        return null;
    }
}
