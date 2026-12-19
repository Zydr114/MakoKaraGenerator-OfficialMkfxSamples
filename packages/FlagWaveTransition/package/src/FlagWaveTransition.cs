using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct FlagOrder(int Rank, int Count);

public readonly record struct FlagWindow(long CharUs, long StaggerUs);

public sealed record FlagWaveData(
    bool EnterEnabled,
    long EnterDurationUs,
    long EnterStaggerUs,
    long ExitDurationUs,
    long ExitStaggerUs,
    double DriftPx,
    CurveValue MotionCurve,
    ImmutableArray<GraphBindingValue> StrengthTable) : PreparedEffect;

public sealed class FlagWaveTransition : IPureKaraokeEffect<FlagWaveData>
{
    private const int Steps = 64;

    public FlagWaveData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        bool enterEnabled = p.GetBoolean("enterEnabled");
        long enterDurationUs = Math.Clamp(p.GetDuration("enterDuration"), 180_000L, 1_600_000L);
        long enterStaggerUs = Math.Clamp(p.GetDuration("enterStagger"), 0L, 220_000L);
        long exitDurationUs = Math.Clamp(p.GetDuration("exitDuration"), 180_000L, 1_400_000L);
        long exitStaggerUs = Math.Clamp(p.GetDuration("exitStagger"), 0L, 200_000L);
        double waveAmpPx = Math.Clamp(p.GetNumber("waveAmpPx"), 4.0, 38.0);
        double wavelengthPx = Math.Clamp(p.GetNumber("wavelengthPx"), 85.0, 420.0);
        double windSpeed = Math.Clamp(p.GetNumber("windSpeed"), 0.4, 4.0);
        double sheenStrength = Math.Clamp(p.GetNumber("sheenStrength"), 0.0, 1.0);
        ColorRgba sheenColor = p.GetColor("sheenColor");
        CurveValue motionCurve = p.GetCurve("motionCurve");

        double canvasW = Math.Max(1.0, source.CanvasSize.X);
        double canvasH = Math.Max(1.0, source.CanvasSize.Y);
        double canvasScale = Math.Max(0.45, Math.Min(canvasW, canvasH) / 720.0);
        double scaledAmp = Math.Clamp(waveAmpPx * canvasScale, 4.0, 38.0);
        double scaledWl = Math.Clamp(wavelengthPx * canvasScale, 60.0, 520.0);

        GraphHandle graph = source.Resources.GetGraph("flag-wave");
        var fitTransform = new GraphTransformValues([
            new("fit", new GraphTransformValue(
                Affine2.Identity,
                new Rect2(0.0, 0.0, canvasW, canvasH)))
        ]);

        var table = ImmutableArray.CreateBuilder<GraphBindingValue>(Steps + 1);
        for (int s = 0; s <= Steps; s++)
        {
            double strength = s / (double)Steps;
            var uniforms = new GraphUniformValues([
                new(("wave", "strength"), UniformValue.Float(strength)),
                new(("wave", "waveAmpPx"), UniformValue.Float(scaledAmp)),
                new(("wave", "wavelengthPx"), UniformValue.Float(scaledWl)),
                new(("wave", "windSpeed"), UniformValue.Float(windSpeed)),
                new(("wave", "sheenStrength"), UniformValue.Float(sheenStrength)),
                new(("wave", "sheenColor"), UniformValue.Color(sheenColor)),
            ]);
            table.Add(new GraphBindingValue(graph, ParameterValues.Empty, uniforms, fitTransform));
        }

        return new FlagWaveData(
            enterEnabled,
            enterDurationUs,
            enterStaggerUs,
            exitDurationUs,
            exitStaggerUs,
            26.0 * canvasScale,
            motionCurve,
            table.MoveToImmutable());
    }

    public void Evaluate(in TextFrame frame, FlagWaveData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;
        var loads = frame.LineLoads;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            TokenGeometrySample? geometry = FindGeometry(geometries, token.WithRuby);
            if (geometry is null || !geometry.BaseGeometry.CanTransformIndependently)
                continue;

            TextLineLoad? load = FindLoad(loads, token.BindingId);
            FlagOrder order = ComputeOrder(tokens, geometries, token.BindingId, i);
            double midX = geometry.BaseGeometry.AdvanceBounds.Center.X;
            double midY = geometry.BaseGeometry.AdvanceBounds.Center.Y;

            if (load is { Phase: TextLinePhase.ExitReplica })
            {
                long hideUs = load.HideTimeUs ?? frame.Indexes.Presentations.Get(token.BindingId)?.HideTimeUs ?? frame.TimeUs;
                long exitDur = load.ExitDurationUs > 0 ? load.ExitDurationUs : 1_400_000L;
                FlagWindow win = FitWindow(data.ExitDurationUs, data.ExitStaggerUs, order.Count, exitDur);
                long startUs = hideUs + order.Rank * win.StaggerUs;
                double rawU = Math.Clamp((frame.TimeUs - startUs) / (double)win.CharUs, 0.0, 1.0);

                if (rawU >= 1.0 - 1e-4)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                if (rawU <= 1e-4)
                    continue;

                double u = Math.Clamp(rawU * rawU * 0.45 + rawU * 0.55, 0.0, 1.0);
                double strength = Math.Clamp(Math.Pow(u, 0.72), 0.0, 1.0);
                double fade = Math.Clamp(1.0 - Math.Pow(Math.Clamp((u - 0.12) / 0.88, 0.0, 1.0), 1.4), 0.0, 1.0);
                double dx = data.DriftPx * 1.15 * u;
                double dy = -data.DriftPx * 0.35 * u * u;
                double rot = 0.075 * Math.Sin(u * Math.PI * 1.2);

                ApplyWave(output, token.WithRuby, data, midX, midY, strength, dx, dy, rot, fade);
                continue;
            }

            if (!data.EnterEnabled)
                continue;

            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);
            long revealUs = pres?.RevealTimeUs ?? 0L;
            long visibleUs = pres?.HideTimeUs is { } h && h > revealUs ? h - revealUs : 1_800_000L;
            FlagWindow enterWin = FitWindow(data.EnterDurationUs, data.EnterStaggerUs, order.Count, Math.Max(300_000L, visibleUs));
            long enterStartUs = revealUs + order.Rank * enterWin.StaggerUs;

            if (frame.TimeUs < enterStartUs)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            double enterRawU = Math.Clamp((frame.TimeUs - enterStartUs) / (double)enterWin.CharUs, 0.0, 1.0);
            if (enterRawU >= 1.0 - 1e-4)
                continue;

            double eased = Math.Clamp(data.MotionCurve.Evaluate(enterRawU), 0.0, 1.0);
            double remain = 1.0 - eased;
            double enterFade = Math.Clamp(Curves.EaseOut(Math.Min(1.0, enterRawU * 2.1)), 0.0, 1.0);
            double enterDx = -data.DriftPx * remain;
            double enterDy = data.DriftPx * 0.22 * remain;
            double enterRot = -0.065 * remain;

            ApplyWave(output, token.WithRuby, data, midX, midY, remain, enterDx, enterDy, enterRot, enterFade);
        }
    }

    private static void ApplyWave(
        TextOutput output,
        TokenFamilyTarget target,
        FlagWaveData data,
        double midX,
        double midY,
        double strength,
        double dx,
        double dy,
        double rot,
        double opacity)
    {
        double s = Math.Clamp(strength, 0.0, 1.0);
        if (s > 0.01)
        {
            int step = Math.Clamp((int)Math.Round(s * Steps), 0, Steps);
            output.BindGraph(target, data.StrengthTable[step]);
        }

        if (Math.Abs(dx) > 0.05 || Math.Abs(dy) > 0.05 || Math.Abs(rot) > 0.001)
        {
            double c = Math.Cos(rot);
            double sn = Math.Sin(rot);
            double tx = midX - c * midX + sn * midY + dx;
            double ty = midY - sn * midX - c * midY + dy;
            output.AppendTransform(target, new Affine2(c, sn, -sn, c, tx, ty));
        }

        if (opacity < 0.999)
        {
            output.MultiplyOpacity(target, Math.Clamp(opacity, 0.0, 1.0));
        }
    }

    private static FlagWindow FitWindow(long charUs, long staggerUs, int count, long budgetUs)
    {
        if (count <= 1)
            return new FlagWindow(Math.Max(80_000L, Math.Min(charUs, budgetUs)), 0L);

        long total = charUs + (count - 1) * staggerUs;
        if (total <= budgetUs)
            return new FlagWindow(charUs, staggerUs);

        double ratio = budgetUs / (double)Math.Max(1L, total);
        return new FlagWindow(
            Math.Max(60_000L, (long)Math.Floor(charUs * ratio)),
            Math.Max(0L, (long)Math.Floor(staggerUs * ratio)));
    }

    private static FlagOrder ComputeOrder(
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        BindingId bindingId,
        int selfIndex)
    {
        double selfX = GetTokenCenterX(geometries, tokens[selfIndex].WithRuby);
        int count = 0;
        int rank = 0;
        for (int j = 0; j < tokens.Length; j++)
        {
            if (tokens[j].BindingId != bindingId)
                continue;
            count++;
            if (j == selfIndex)
                continue;
            double otherX = GetTokenCenterX(geometries, tokens[j].WithRuby);
            if (otherX < selfX - 0.5 || (Math.Abs(otherX - selfX) <= 0.5 && j < selfIndex))
            {
                rank++;
            }
        }
        return new FlagOrder(rank, Math.Max(1, count));
    }

    private static double GetTokenCenterX(ImmutableArray<TokenGeometrySample> geometries, TokenFamilyTarget target)
    {
        for (int g = 0; g < geometries.Length; g++)
        {
            if (geometries[g].WithRuby == target)
                return geometries[g].BaseGeometry.AdvanceBounds.Center.X;
        }
        return 0.0;
    }

    private static TokenGeometrySample? FindGeometry(ImmutableArray<TokenGeometrySample> geometries, TokenFamilyTarget target)
    {
        for (int g = 0; g < geometries.Length; g++)
        {
            if (geometries[g].WithRuby == target)
                return geometries[g];
        }
        return null;
    }

    private static TextLineLoad? FindLoad(ImmutableArray<TextLineLoad> loads, BindingId bindingId)
    {
        for (int l = 0; l < loads.Length; l++)
        {
            if (loads[l].Line.BindingId == bindingId)
                return loads[l];
        }
        return null;
    }
}
