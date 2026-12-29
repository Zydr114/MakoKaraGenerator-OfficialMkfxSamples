using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record StardustFadeData(
    int DotsPerChar,
    double DotRadiusPx,
    ColorRgba DotColor,
    long EnterDurationUs,
    long ExitDurationUs) : PreparedEffect;

public sealed class StardustFade
    : IPureKaraokeEffect<StardustFadeData>,
      IPureVisualEffect<StardustFadeData>
{
    private static readonly OutputId DotsOut = new("dots");

    public StardustFadeData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        int dotsPerChar = (int)Math.Clamp(p.GetInteger("dotsPerChar"), 1L, 12L);
        double dotRadiusPx = Math.Clamp(p.GetNumber("dotRadiusPx"), 0.8, 6.0);
        ColorRgba dotColor = p.GetColor("dotColor");
        long enterDurationUs = (long)Math.Round(Math.Clamp(p.GetNumber("enterDurationMs"), 120.0, 1200.0) * 1000.0);
        long exitDurationUs = (long)Math.Round(Math.Clamp(p.GetNumber("exitDurationMs"), 120.0, 1200.0) * 1000.0);

        return new StardustFadeData(
            dotsPerChar,
            dotRadiusPx,
            dotColor,
            enterDurationUs,
            exitDurationUs)
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(DotsOut, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, StardustFadeData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        if (tokens.Length == 0)
            return;

        var loads = frame.LineLoads;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            var load = FindLineLoad(loads, token.BindingId);
            if (load is null)
                continue;

            var pres = frame.Indexes.Presentations.Get(token.BindingId);

            if (load.Phase == TextLinePhase.ExitReplica)
            {
                long maxWindowUs = load.ExitDurationUs > 0L ? load.ExitDurationUs : data.ExitDurationUs;
                long effExitUs = Math.Min(data.ExitDurationUs, maxWindowUs);
                if (effExitUs <= 0L)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                long hideUs = load.HideTimeUs ?? pres?.HideTimeUs ?? frame.TimeUs;
                long elapsedUs = Math.Max(0L, frame.TimeUs - hideUs);
                if (elapsedUs >= effExitUs)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                double t = Math.Clamp(elapsedUs / (double)effExitUs, 0.0, 1.0);
                double opacity = Math.Clamp(1.0 - Ease.OutCubic(t), 0.0, 1.0);
                output.MultiplyOpacity(token.WithRuby, opacity);
                continue;
            }

            long revealUs = load.RevealTimeUs;
            long effEnterUs = data.EnterDurationUs;
            long? lineHideUs = load.HideTimeUs ?? pres?.HideTimeUs;
            if (lineHideUs is { } hUs && hUs > revealUs)
                effEnterUs = Math.Min(effEnterUs, hUs - revealUs);

            if (effEnterUs <= 0L)
                continue;

            long enterElapsed = frame.TimeUs - revealUs;
            if (enterElapsed <= 0L)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            if (enterElapsed >= effEnterUs)
                continue;

            double enterT = Math.Clamp(enterElapsed / (double)effEnterUs, 0.0, 1.0);
            output.MultiplyOpacity(token.WithRuby, Math.Clamp(Ease.OutCubic(enterT), 0.0, 1.0));
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, StardustFadeData data, VisualOutput output)
    {
        var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
        var geoms = frame.FinalGeometry.Tokens;
        var dots = ImmutableArray.CreateBuilder<Dot>();

        if (data.DotColor.Alpha > 0.01)
        {
            for (int i = 0; i < tokens.Length; i++)
            {
                var token = tokens[i];
                var pres = frame.Indexes.Presentations.Get(token.BindingId);
                if (pres is null)
                    continue;

                bool inExit = pres.HideTimeUs is { } hUs && frame.TimeUs >= hUs;
                double phaseU = -1.0;
                bool isExitPhase = false;

                if (inExit)
                {
                    long hideUs = pres.HideTimeUs!.Value;
                    long effExitUs = data.ExitDurationUs;
                    if (effExitUs > 0L)
                    {
                        long elapsed = frame.TimeUs - hideUs;
                        if (elapsed >= 0L && elapsed < effExitUs)
                        {
                            phaseU = Math.Clamp(elapsed / (double)effExitUs, 0.0, 1.0);
                            isExitPhase = true;
                        }
                    }
                }
                else
                {
                    long effEnterUs = data.EnterDurationUs;
                    if (pres.HideTimeUs is { } lHide && lHide > pres.RevealTimeUs)
                        effEnterUs = Math.Min(effEnterUs, lHide - pres.RevealTimeUs);

                    if (effEnterUs > 0L)
                    {
                        long elapsed = frame.TimeUs - pres.RevealTimeUs;
                        if (elapsed > 0L && elapsed < effEnterUs)
                            phaseU = Math.Clamp(elapsed / (double)effEnterUs, 0.0, 1.0);
                    }
                }

                if (phaseU < 0.0)
                    continue;

                int gIdx = FindGeometry(geoms, token.WithRuby);
                if (gIdx < 0)
                    continue;

                var geom = geoms[gIdx];
                if (geom.BaseGeometry.InkBounds is not { } box || box.Width <= 0.5 || box.Height <= 0.5)
                    continue;

                double envelope = Math.Sin(phaseU * Math.PI);
                if (envelope <= 0.02)
                    continue;

                for (int d = 0; d < data.DotsPerChar; d++)
                {
                    ulong seedBase = (ulong)(i * 31 + d + 1);
                    double rx = frame.Random.GetUnitDouble("stardust_x", seedBase);
                    double ry = frame.Random.GetUnitDouble("stardust_y", seedBase);
                    double rSize = frame.Random.GetUnitDouble("stardust_s", seedBase);
                    double rPhase = frame.Random.GetUnitDouble("stardust_p", seedBase);

                    double localX = box.Left + box.Width * (0.08 + 0.84 * rx);
                    double localY = box.Top + box.Height * (0.08 + 0.84 * ry);
                    if (isExitPhase)
                        localY -= 14.0 * Ease.OutCubic(phaseU) * (0.5 + 0.5 * rSize);
                    else
                        localY += 8.0 * (1.0 - Ease.OutCubic(phaseU)) * (rPhase - 0.5);

                    Point2 worldPt = geom.BaseGeometry.MapPoint(new Point2(localX, localY));
                    double twinkle = 0.55 + 0.45 * Math.Sin((phaseU * 2.5 + rPhase) * Math.PI * 2.0);
                    double alpha = Math.Clamp(data.DotColor.Alpha * envelope * twinkle * 0.88, 0.0, 1.0);
                    double radius = Math.Max(0.5, data.DotRadiusPx * (0.55 + 0.70 * rSize) * (0.6 + 0.4 * envelope));
                    dots.Add(new Dot(worldPt, radius, data.DotColor.WithAlpha(alpha)));
                }
            }
        }

        output.DrawDots(DotsOut, dots.Count == 0 ? ImmutableArray<Dot>.Empty : dots.ToImmutable(), OverlayLayer.AboveText);
    }

    private static TextLineLoad? FindLineLoad(ImmutableArray<TextLineLoad> loads, BindingId bindingId)
    {
        for (int i = 0; i < loads.Length; i++)
        {
            if (loads[i].Line.BindingId == bindingId)
                return loads[i];
        }
        return null;
    }

    private static int FindGeometry(ImmutableArray<TokenGeometrySample> geometries, TokenFamilyTarget target)
    {
        for (int i = 0; i < geometries.Length; i++)
        {
            if (geometries[i].WithRuby == target)
                return i;
        }
        return -1;
    }
}
