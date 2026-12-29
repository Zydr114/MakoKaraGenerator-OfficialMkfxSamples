using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record ShojiUnfoldData(
    int Panels,
    double EnterDurationMs,
    double ExitSlidePx,
    double PaddingPx,
    GlowValue? WarmGlow) : PreparedEffect;

public sealed class ShojiUnfold : IPureKaraokeEffect<ShojiUnfoldData>, IPureVisualEffect<ShojiUnfoldData>
{
    private const long ExitDurationUs = 650_000L;

    public ShojiUnfoldData Declare(DeclareContext source)
    {
        int panels = Math.Clamp((int)Math.Round(source.Parameters.GetNumber("panels")), 2, 12);
        double enterDurationMs = Math.Clamp(source.Parameters.GetNumber("enterDurationMs"), 150.0, 1500.0);
        double exitSlidePx = source.Parameters.GetNumber("exitSlidePx");
        double paddingPx = Math.Clamp(source.Parameters.GetNumber("paddingPx"), 16.0, 140.0);
        double glowBlurPx = source.Parameters.GetNumber("glowBlurPx");
        double glowOpacity = Math.Clamp(source.Parameters.GetNumber("glowOpacity"), 0.0, 1.0);
        ColorRgba accentColor = source.Parameters.GetColor("accentColor");

        GlowValue? warmGlow = glowBlurPx > 0.0 && glowOpacity > 0.0
            ? new GlowValue(accentColor, glowOpacity, glowBlurPx, spreadPx: 1.2)
            : null;

        return new ShojiUnfoldData(panels, enterDurationMs, exitSlidePx, paddingPx, warmGlow);
    }

    public void Evaluate(in TextFrame frame, ShojiUnfoldData data, TextOutput output)
    {
        var loads = frame.LineLoads;
        var tokens = frame.Presentations.TokensInBinding;

        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            if (frame.GeometryIndex.Get(load.Target) is not { DrawUnits.IsEmpty: false })
                continue;

            if (load.Phase == TextLinePhase.ExitReplica)
            {
                output.RequestReplacement(load.Target);
                if (data.WarmGlow is not null)
                {
                    double exitP = Math.Clamp(load.ExitProgress, 0.0, 1.0);
                    double gw = Math.Sin(exitP * Math.PI) * Math.Clamp(1.0 - exitP, 0.0, 1.0);
                    if (gw > 0.02)
                    {
                        for (int i = 0; i < tokens.Length; i++)
                        {
                            if (tokens[i].BindingId == load.Line.BindingId)
                                output.AddGlow(tokens[i].WithRuby, TextState.Both, data.WarmGlow, gw);
                        }
                    }
                }
                continue;
            }

            double enterU = Animation.Enter(frame.TimeUs, load.RevealTimeUs, data.EnterDurationMs);
            if (enterU < 1.0)
            {
                output.RequestReplacement(load.Target);
                if (data.WarmGlow is not null && enterU > 0.02)
                {
                    double gw = Math.Sin(enterU * Math.PI);
                    if (gw > 0.02)
                    {
                        for (int i = 0; i < tokens.Length; i++)
                        {
                            if (tokens[i].BindingId == load.Line.BindingId)
                                output.AddGlow(tokens[i].WithRuby, TextState.Both, data.WarmGlow, gw);
                        }
                    }
                }
            }
            // Singing dwell (enterU >= 1.0): 100% pass-through original text style!
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, ShojiUnfoldData data, VisualOutput output)
    {
        var granted = frame.Replacements.GrantedTargets;
        for (int i = 0; i < granted.Length; i++)
        {
            var target = granted[i];
            var surface = frame.TextSurfaces.Get(target, TextSurfaceParts.All);
            var r = surface.Bounds;
            if (r.Width <= 0 || r.Height <= 0)
            {
                output.ReplaceWithMesh(target, Mesh.Grid(new Rect2(0, 0, 1, 1), 1, 1), surface);
                continue;
            }

            SourcePresentationLoad? pres = target is TextTarget.Line lineTarget
                ? frame.Indexes.Presentations.Get(lineTarget.Value.BindingId)
                : null;

            double fold;
            double alpha;
            double slideX;
            double slideY;

            if (pres is { HideTimeUs: { } hideUs } && frame.TimeUs >= hideUs)
            {
                double exitP = Math.Clamp((frame.TimeUs - hideUs) / (double)ExitDurationUs, 0.0, 1.0);
                double ease = Math.Pow(exitP, 1.15);
                fold = Math.Max(0.06, 1.0 - 0.94 * ease);
                alpha = Math.Clamp((1.0 - exitP) * 1.35, 0.0, 1.0);
                slideX = data.ExitSlidePx * ease;
                slideY = -12.0 * ease;
            }
            else
            {
                long revealUs = pres?.RevealTimeUs ?? 0L;
                double enterP = Animation.Enter(frame.TimeUs, revealUs, data.EnterDurationMs);
                double ease = Ease.OutCubic(enterP);
                fold = Math.Max(0.06, 0.06 + 0.94 * ease);
                alpha = enterP <= 0.0 ? 0.0 : Math.Clamp(enterP * 1.35, 0.0, 1.0);
                slideX = 0.0;
                slideY = 10.0 * (1.0 - ease);
            }

            int n = data.Panels;
            double w = r.Width / n;
            double wPrime = w * fold;
            double cx = r.Left + r.Width * 0.5;
            double cy = r.Top + r.Height * 0.5;
            double hingeAmp = (1.0 - fold) * Math.Min(36.0, r.Height * 0.28);
            double sy = Math.Max(0.06, 1.0 - 0.04 * (1.0 - fold));

            var transforms = ImmutableArray.CreateBuilder<Affine2>(n);
            var opacities = ImmutableArray.CreateBuilder<double>(n);

            for (int k = 0; k < n; k++)
            {
                double x0 = r.Left + k * w;
                double xMapped0 = cx + slideX + (k - n * 0.5) * wPrime;
                double dY0 = ((k & 1) == 0 ? 0.5 : -0.5) * hingeAmp;
                double dY1 = (((k + 1) & 1) == 0 ? 0.5 : -0.5) * hingeAmp;
                double slopeY = (dY1 - dY0) / w;

                double tx = xMapped0 - fold * x0;
                double ty = cy * (1.0 - sy) + dY0 - slopeY * x0 + slideY;
                transforms.Add(new Affine2(fold, slopeY, 0.0, sy, tx, ty));

                double shade = (k & 1) == 0 ? 1.0 : (0.72 + 0.28 * fold);
                opacities.Add(Math.Clamp(alpha * shade, 0.0, 1.0));
            }

            double pad = data.PaddingPx;
            var sampleBounds = new Rect2(r.Left - pad, r.Top - pad, r.Right + pad, r.Bottom + pad);
            var mesh = Mesh.FragmentsPadded(r, sampleBounds, n, 1, transforms.MoveToImmutable(), opacities.MoveToImmutable());
            output.ReplaceWithMesh(target, mesh, surface);
        }
    }
}
