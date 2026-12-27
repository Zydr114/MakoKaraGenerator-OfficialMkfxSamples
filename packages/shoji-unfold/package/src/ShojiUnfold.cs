using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record ShojiUnfoldData(
    int Panels,
    double EnterDurationMs,
    double ExitSlidePx,
    double PaddingPx,
    double LiftPx,
    ImmutableArray<GlowValue> GlowTable) : PreparedEffect;

public sealed class ShojiUnfold : IPureKaraokeEffect<ShojiUnfoldData>, IPureVisualEffect<ShojiUnfoldData>
{
    private const int GlowSteps = 32;
    private const long ExitDurationUs = 650_000L;

    public ShojiUnfoldData Declare(DeclareContext source)
    {
        int panels = Math.Clamp((int)Math.Round(source.Parameters.GetNumber("panels")), 2, 12);
        double enterDurationMs = Math.Clamp(source.Parameters.GetNumber("enterDurationMs"), 150.0, 1500.0);
        double exitSlidePx = source.Parameters.GetNumber("exitSlidePx");
        double paddingPx = Math.Clamp(source.Parameters.GetNumber("paddingPx"), 16.0, 140.0);
        double liftPx = source.Parameters.GetNumber("liftPx");
        double glowBlurPx = source.Parameters.GetNumber("glowBlurPx");
        double glowOpacity = source.Parameters.GetNumber("glowOpacity");
        ColorRgba accentColor = source.Parameters.GetColor("accentColor");

        ImmutableArray<GlowValue> glowTable = ImmutableArray<GlowValue>.Empty;
        if (glowBlurPx > 0.0 && glowOpacity > 0.0)
        {
            var builder = ImmutableArray.CreateBuilder<GlowValue>(GlowSteps + 1);
            for (int i = 0; i <= GlowSteps; i++)
            {
                double t = i / (double)GlowSteps;
                builder.Add(new GlowValue(accentColor, Math.Clamp(glowOpacity * t, 0.0, 1.0), glowBlurPx, spreadPx: 1.2 * t));
            }
            glowTable = builder.MoveToImmutable();
        }

        return new ShojiUnfoldData(panels, enterDurationMs, exitSlidePx, paddingPx, liftPx, glowTable);
    }

    public void Evaluate(in TextFrame frame, ShojiUnfoldData data, TextOutput output)
    {
        var loads = frame.LineLoads;
        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            if (frame.GeometryIndex.Get(load.Target) is not { DrawUnits.IsEmpty: false })
                continue;

            if (load.Phase == TextLinePhase.ExitReplica)
            {
                output.RequestReplacement(load.Target);
                continue;
            }

            double enterU = Animation.Enter(frame.TimeUs, load.RevealTimeUs, data.EnterDurationMs);
            if (enterU < 1.0)
            {
                output.RequestReplacement(load.Target);
            }
        }

        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            var load = frame.GeometryIndex.GetLineLoad(token.BindingId);
            if (load is null || load.Phase == TextLinePhase.ExitReplica)
                continue;

            double enterU = Animation.Enter(frame.TimeUs, load.RevealTimeUs, data.EnterDurationMs);
            if (enterU < 1.0)
                continue;

            if (!token.Performance.IsCurrent || token.Performance.Progress is not { } progress)
                continue;

            double envelope = Math.Sin(Math.Clamp(progress, 0.0, 1.0) * Math.PI);
            if (envelope <= 1e-4)
                continue;

            for (int g = 0; g < geometries.Length; g++)
            {
                var geometry = geometries[g];
                if (geometry.WithRuby != token.WithRuby || !geometry.BaseGeometry.CanTransformIndependently)
                    continue;

                double scale = Math.Max(0.05, 1.0 + 0.045 * envelope);
                Point2 pivot = geometry.BaseGeometry.AdvanceBounds.Center;
                output.AppendTransform(
                    token.WithRuby,
                    Affine2.Translation(0.0, -data.LiftPx * envelope).Compose(Affine2.ScaleAt(scale, pivot)));

                if (!data.GlowTable.IsEmpty)
                {
                    int bucket = Math.Clamp((int)Math.Round(envelope * GlowSteps), 1, GlowSteps);
                    output.SetGlow(token.WithRuby, TextState.Sung, data.GlowTable[bucket]);
                }
                break;
            }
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
                alpha = Math.Clamp(0.20 + enterP * 1.15, 0.0, 1.0);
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
