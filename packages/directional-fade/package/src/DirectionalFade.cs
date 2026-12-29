using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record DirectionalFadeData(
    long EnterDurationUs,
    Vector2 EnterStartOffset,
    CurveValue EnterCurve,
    long ExitDurationUs,
    Vector2 ExitEndOffset,
    CurveValue ExitCurve) : PreparedEffect;

public sealed class DirectionalFade : IPureKaraokeEffect<DirectionalFadeData>
{
    public DirectionalFadeData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        long enterDurationUs = (long)Math.Round(Math.Clamp(p.GetNumber("enterDurationMs"), 0.0, 1500.0) * 1000.0);
        double enterDistancePx = Math.Clamp(p.GetNumber("enterDistancePx"), 0.0, 240.0);
        Vector2 enterStartOffset = ResolveEnterOffset(p.GetEnum("enterDirection"), enterDistancePx);
        CurveValue enterCurve = p.GetCurve("enterCurve");

        long exitDurationUs = (long)Math.Round(Math.Clamp(p.GetNumber("exitDurationMs"), 0.0, 1500.0) * 1000.0);
        double exitDistancePx = Math.Clamp(p.GetNumber("exitDistancePx"), 0.0, 240.0);
        Vector2 exitEndOffset = ResolveExitOffset(p.GetEnum("exitDirection"), exitDistancePx);
        CurveValue exitCurve = p.GetCurve("exitCurve");

        return new DirectionalFadeData(
            enterDurationUs,
            enterStartOffset,
            enterCurve,
            exitDurationUs,
            exitEndOffset,
            exitCurve);
    }

    public void Evaluate(in TextFrame frame, DirectionalFadeData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        if (tokens.Length == 0)
            return;

        var loads = frame.LineLoads;
        var geometries = frame.Geometry;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            var load = FindLineLoad(loads, token.BindingId);
            if (load is null)
                continue;

            bool canTransform = CanTransformToken(geometries, token.WithRuby);

            if (load.Phase == TextLinePhase.ExitReplica)
            {
                long maxWindowUs = load.ExitDurationUs;
                long effectiveExitUs = maxWindowUs > 0L
                    ? Math.Min(data.ExitDurationUs, maxWindowUs)
                    : data.ExitDurationUs;

                if (effectiveExitUs <= 0L)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                var presLoad = frame.Indexes.Presentations.Get(token.BindingId);
                long hideUs = load.HideTimeUs ?? presLoad?.HideTimeUs ?? frame.TimeUs;
                long exitElapsedUs = Math.Max(0L, frame.TimeUs - hideUs);
                if (exitElapsedUs >= effectiveExitUs)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                double rawT = Math.Clamp(exitElapsedUs / (double)effectiveExitUs, 0.0, 1.0);
                double motion = data.ExitCurve.Evaluate(rawT);
                double opacity = Math.Clamp(1.0 - motion, 0.0, 1.0);
                if (opacity <= 0.002)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                output.MultiplyOpacity(token.WithRuby, opacity);
                if (canTransform)
                {
                    double dx = data.ExitEndOffset.X * motion;
                    double dy = data.ExitEndOffset.Y * motion;
                    if (Math.Abs(dx) > 0.01 || Math.Abs(dy) > 0.01)
                        output.AppendTransform(token.WithRuby, Affine2.Translation(dx, dy));
                }
                continue;
            }

            if (data.EnterDurationUs <= 0L)
                continue;

            long revealUs = load.RevealTimeUs;
            long effectiveEnterUs = data.EnterDurationUs;
            var pres = frame.Indexes.Presentations.Get(token.BindingId);
            long? lineHideUs = load.HideTimeUs ?? pres?.HideTimeUs;
            if (lineHideUs is { } hUs && hUs > revealUs)
                effectiveEnterUs = Math.Min(effectiveEnterUs, hUs - revealUs);

            if (effectiveEnterUs <= 0L)
                continue;

            long enterElapsedUs = frame.TimeUs - revealUs;
            if (enterElapsedUs < 0L)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            if (enterElapsedUs >= effectiveEnterUs)
                continue;

            double enterT = Math.Clamp(enterElapsedUs / (double)effectiveEnterUs, 0.0, 1.0);
            double enterMotion = data.EnterCurve.Evaluate(enterT);
            double enterOpacity = Math.Clamp(enterMotion, 0.0, 1.0);
            if (enterOpacity <= 0.002)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            output.MultiplyOpacity(token.WithRuby, enterOpacity);
            if (canTransform)
            {
                double remain = 1.0 - enterMotion;
                double enterDx = data.EnterStartOffset.X * remain;
                double enterDy = data.EnterStartOffset.Y * remain;
                if (Math.Abs(enterDx) > 0.01 || Math.Abs(enterDy) > 0.01)
                    output.AppendTransform(token.WithRuby, Affine2.Translation(enterDx, enterDy));
            }
        }
    }

    private static Vector2 ResolveEnterOffset(string direction, double distancePx)
    {
        double dist = Math.Max(0.0, distancePx);
        return direction switch
        {
            "fromLeft" => new Vector2(-dist, 0.0),
            "fromRight" => new Vector2(dist, 0.0),
            "fromTop" => new Vector2(0.0, -dist),
            "fromBottom" => new Vector2(0.0, dist),
            _ => Vector2.Zero,
        };
    }

    private static Vector2 ResolveExitOffset(string direction, double distancePx)
    {
        double dist = Math.Max(0.0, distancePx);
        return direction switch
        {
            "toLeft" => new Vector2(-dist, 0.0),
            "toRight" => new Vector2(dist, 0.0),
            "toTop" => new Vector2(0.0, -dist),
            "toBottom" => new Vector2(0.0, dist),
            _ => Vector2.Zero,
        };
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

    private static bool CanTransformToken(ImmutableArray<TokenGeometrySample> geometries, TokenFamilyTarget target)
    {
        for (int i = 0; i < geometries.Length; i++)
        {
            if (geometries[i].WithRuby == target)
                return geometries[i].BaseGeometry.CanTransformIndependently;
        }
        return false;
    }
}
