using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record GravityJellyRippleData(
    double RippleRadiusPx,
    double JellyAmplitudePx,
    double WaveSpeedPx,
    double GlossSigma,
    double GlossIntensity,
    ColorRgba SheenColor,
    MaterialValue SheenMaterial,
    GraphResource GlossGraph,
    FloatSlot GlossIntensitySlot,
    FloatSlot FocusUSlot,
    FloatSlot FocusWidthSlot,
    ColorSlot SheenColorSlot) : PreparedEffect;

public sealed class GravityJellyRipple : IPureKaraokeEffect<GravityJellyRippleData>
{
    public GravityJellyRippleData Declare(DeclareContext source)
    {
        double rippleRadiusPx = Math.Clamp(source.Parameters.GetNumber("rippleRadiusPx"), 80.0, 900.0);
        double jellyAmplitudePx = Math.Clamp(source.Parameters.GetNumber("jellyAmplitudePx"), 0.0, 22.0);
        double waveSpeedPx = Math.Clamp(source.Parameters.GetNumber("waveSpeedPx"), 120.0, 1800.0);
        double glossSigma = Math.Clamp(source.Parameters.GetNumber("glossSigma"), 0.0, 10.0);
        double glossIntensity = Math.Clamp(source.Parameters.GetNumber("glossIntensity"), 0.0, 1.0);
        ColorRgba sheenColor = source.Parameters.GetColor("sheenColor");

        MaterialValue sheenMaterial = MaterialValue.Solid(sheenColor);
        GraphResource glossGraph = source.Resources.Graph("jelly-gloss");
        FloatSlot intensitySlot = glossGraph.Float("gloss", "glossIntensity");
        FloatSlot focusUSlot = glossGraph.Float("gloss", "focusU");
        FloatSlot focusWidthSlot = glossGraph.Float("gloss", "focusWidth");
        ColorSlot sheenColorSlot = glossGraph.Color("gloss", "sheenColor");

        return new(
            rippleRadiusPx,
            jellyAmplitudePx,
            waveSpeedPx,
            glossSigma,
            glossIntensity,
            sheenColor,
            sheenMaterial,
            glossGraph,
            intensitySlot,
            focusUSlot,
            focusWidthSlot,
            sheenColorSlot);
    }

    public void Evaluate(in TextFrame frame, GravityJellyRippleData data, TextOutput output)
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
        GravityJellyRippleData data,
        TextOutput output)
    {
        double exitP = Math.Clamp(load.ExitProgress, 0.0, 1.0);
        double opacity = Math.Clamp(1.0 - Ease.OutCubic(exitP), 0.0, 1.0);

        for (int i = 0; i < families.Length; i++)
        {
            var family = families[i];
            output.MultiplyOpacity(family.WithRuby, opacity);

            if (opacity > 0.001 && family.BaseGeometry.CanTransformIndependently)
            {
                double wobble = Math.Sin(exitP * Math.PI * 3.0) * (1.0 - exitP);
                double sx = Math.Max(0.05, 1.0 + 0.14 * wobble - 0.18 * exitP);
                double sy = Math.Max(0.05, 1.0 - 0.12 * wobble + 0.22 * exitP);
                Point2 pivot = family.BaseGeometry.AdvanceBounds.Center;
                Affine2 xform = ComposePivotTransform(pivot, 0.0, -24.0 * Ease.InQuad(exitP), sx, sy, 0.0);
                output.AppendTransform(family.WithRuby, xform);

                double waveAmp = Math.Clamp(data.JellyAmplitudePx * 0.55 * Math.Sin(exitP * Math.PI), 0.0, 14.0);
                if (waveAmp > 0.1)
                    output.AppendDeformer(family.WithRuby, Deform.Wave(waveAmp, 0.04, phase: exitP * 8.0 + i * 0.7));
            }
        }
    }

    private static void EvaluateActiveLine(
        in TextFrame frame,
        TextLineLoad load,
        ImmutableArray<TokenGeometrySample> families,
        ImmutableArray<FrameToken> tokens,
        GravityJellyRippleData data,
        TextOutput output)
    {
        int count = families.Length;
        long enterDurUs = 300_000;
        long staggerUs = 32_000;

        var presLoad = frame.Indexes.Presentations.Get(load.Line.BindingId);
        long? hideUs = load.HideTimeUs ?? presLoad?.HideTimeUs;
        if (hideUs is { } hUs && hUs > load.RevealTimeUs)
        {
            long lineSpanUs = hUs - load.RevealTimeUs;
            long maxEnterUs = Math.Max(140_000L, (long)(lineSpanUs * 0.50));
            long rawTotalUs = (count - 1) * staggerUs + enterDurUs;
            if (rawTotalUs > maxEnterUs && rawTotalUs > 0)
            {
                double ratio = maxEnterUs / (double)rawTotalUs;
                staggerUs = Math.Max(8_000L, (long)Math.Round(staggerUs * ratio));
                enterDurUs = Math.Max(80_000L, (long)Math.Round(enterDurUs * ratio));
            }
        }

        double minLineX = families[0].BaseGeometry.AdvanceBounds.Left;
        double maxLineX = families[0].BaseGeometry.AdvanceBounds.Right;
        for (int i = 1; i < count; i++)
        {
            Rect2 ab = families[i].BaseGeometry.AdvanceBounds;
            if (ab.Left < minLineX) minLineX = ab.Left;
            if (ab.Right > maxLineX) maxLineX = ab.Right;
        }
        double lineWidth = Math.Max(1.0, maxLineX - minLineX);

        double maxLineGlossWeight = 0.0;
        double activeFocusU = 0.5;

        for (int i = 0; i < count; i++)
        {
            var family = families[i];
            long enterStart = load.RevealTimeUs + i * staggerUs;
            if (frame.TimeUs < enterStart)
            {
                output.MultiplyOpacity(family.WithRuby, 0.0);
                continue;
            }

            double enterU = Animation.Progress(frame.TimeUs, enterStart, enterStart + enterDurUs);
            double enterAlpha = enterU < 1.0 ? Math.Clamp(enterU / 0.35, 0.0, 1.0) : 1.0;
            output.MultiplyOpacity(family.WithRuby, enterAlpha);

            Point2 myCenter = family.BaseGeometry.AdvanceBounds.Center;
            double dx = 0.0;
            double dy = 0.0;
            double sx = 1.0;
            double sy = 1.0;
            double waveAmp = 0.0;
            double bulgeStrength = 0.0;
            double sheenAlpha = 0.0;

            if (enterU < 1.0)
            {
                double spring = Ease.Elastic(enterU);
                double settle = 1.0 - spring;
                sx = Math.Max(0.05, 1.0 - 0.16 * settle);
                sy = Math.Max(0.05, 1.0 + 0.18 * settle);
                dy += 14.0 * (1.0 - Ease.OutCubic(enterU));
            }

            for (int t = 0; t < tokens.Length; t++)
            {
                var tok = tokens[t];
                if (tok.BindingId != load.Line.BindingId)
                    continue;
                if (tok.Performance.TimeRange is not { } tr || frame.TimeUs < tr.StartUs)
                    continue;

                double dtSec = (frame.TimeUs - tr.StartUs) / 1_000_000.0;
                if (dtSec > 1.35)
                    continue;

                if (tok.WithRuby == family.WithRuby)
                {
                    if (tok.Performance.IsCurrent && tok.Performance.Progress is { } prog)
                    {
                        double env = Math.Sin(Math.Clamp(prog, 0.0, 1.0) * Math.PI);
                        double squash = Math.Sin(Math.Clamp(prog, 0.0, 1.0) * Math.PI * 2.0) * (1.0 - prog);
                        dy -= 7.0 * env;
                        sx += 0.12 * env + 0.08 * squash;
                        sy += 0.10 * env - 0.08 * squash;
                        bulgeStrength = Math.Max(bulgeStrength, 0.26 * env);
                        sheenAlpha += 0.45 * env;
                        if (env > maxLineGlossWeight)
                        {
                            maxLineGlossWeight = env;
                            activeFocusU = Math.Clamp((myCenter.X - minLineX) / lineWidth, 0.0, 1.0);
                        }
                    }
                    continue;
                }

                int srcIdx = FindFamilyIndex(families, tok.WithRuby);
                if (srcIdx < 0)
                    continue;

                Point2 srcCenter = families[srcIdx].BaseGeometry.AdvanceBounds.Center;
                double deltaX = myCenter.X - srcCenter.X;
                double deltaY = myCenter.Y - srcCenter.Y;
                double dist = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
                if (dist > data.RippleRadiusPx || dist < 1e-3)
                    continue;

                double waveFront = data.WaveSpeedPx * dtSec;
                double ringDelta = dist - waveFront;
                double sigma = Math.Max(32.0, data.RippleRadiusPx * 0.26);
                double spatialAtten = Math.Exp(-dist / Math.Max(50.0, data.RippleRadiusPx * 0.65));
                double timeAtten = Math.Exp(-dtSec * 2.8);
                double waveEnv = Math.Exp(-(ringDelta * ringDelta) / (2.0 * sigma * sigma)) * spatialAtten * timeAtten;

                if (waveEnv > 0.015)
                {
                    double dirX = deltaX / dist;
                    double dirY = deltaY / dist;
                    double osc = Math.Cos(ringDelta * 0.045);

                    dx += dirX * data.JellyAmplitudePx * 1.15 * waveEnv * Math.Max(0.2, osc);
                    dy += dirY * data.JellyAmplitudePx * 0.45 * waveEnv - data.JellyAmplitudePx * 0.65 * waveEnv * Math.Sin(dtSec * 14.0 - dist * 0.03);
                    sx += 0.06 * waveEnv * osc;
                    sy -= 0.05 * waveEnv * osc;
                    waveAmp += data.JellyAmplitudePx * 0.78 * waveEnv;
                    sheenAlpha += 0.52 * waveEnv;
                }
            }

            if (family.BaseGeometry.CanTransformIndependently)
            {
                double safeWaveAmp = Math.Clamp(waveAmp, 0.0, 16.0);
                if (safeWaveAmp > 0.15)
                {
                    output.AppendDeformer(
                        family.WithRuby,
                        Deform.Wave(safeWaveAmp, 0.045, phase: (frame.TimeUs / 130_000.0) - myCenter.X * 0.025));
                }

                double safeBulge = Math.Clamp(bulgeStrength, 0.0, 0.42);
                if (safeBulge > 0.01)
                {
                    double bulgeRadius = Math.Max(42.0, family.BaseGeometry.AdvanceBounds.Width * 0.85);
                    output.AppendDeformer(
                        family.WithRuby,
                        Deform.Bulge(new Point2(0.0, 0.0), bulgeRadius, safeBulge));
                }

                if (Math.Abs(dx) > 1e-4 || Math.Abs(dy) > 1e-4 || Math.Abs(sx - 1.0) > 1e-4 || Math.Abs(sy - 1.0) > 1e-4)
                {
                    Affine2 xform = ComposePivotTransform(
                        myCenter,
                        dx,
                        dy,
                        Math.Max(0.05, sx),
                        Math.Max(0.05, sy),
                        0.0);
                    output.AppendTransform(family.WithRuby, xform);
                }
            }

            if (sheenAlpha > 0.02)
            {
                output.AddMaterialLayer(
                    family.WithRuby,
                    TextState.Both,
                    MaterialPart.Fill,
                    data.SheenMaterial,
                    BlendMode.Screen,
                    Math.Clamp(sheenAlpha, 0.0, 0.75));
            }
        }

        if (maxLineGlossWeight > 0.04 && (data.GlossSigma > 0.0 || data.GlossIntensity > 0.0))
        {
            var binding = output.AppendGraph(load.Target, data.GlossGraph, Math.Clamp(maxLineGlossWeight, 0.0, 1.0));
            binding.Set(data.GlossIntensitySlot, data.GlossIntensity * maxLineGlossWeight);
            binding.Set(data.FocusUSlot, activeFocusU);
            binding.Set(data.FocusWidthSlot, Math.Clamp(1.6 / Math.Max(2.0, count), 0.09, 0.32));
            binding.Set(data.SheenColorSlot, data.SheenColor);
        }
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
