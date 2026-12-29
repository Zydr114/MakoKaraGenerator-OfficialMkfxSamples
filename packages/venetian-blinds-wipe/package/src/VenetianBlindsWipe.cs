using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record VenetianBlindsWipeData(
    int Slats,
    double StaggerMs,
    double EnterDurationMs,
    double ShearAmount,
    double ExitDriftPx,
    double PaddingPx) : PreparedEffect;

public sealed class VenetianBlindsWipe : IPureKaraokeEffect<VenetianBlindsWipeData>, IPureVisualEffect<VenetianBlindsWipeData>
{
    private const long ExitDurationUs = 600_000L;

    public VenetianBlindsWipeData Declare(DeclareContext source)
    {
        int slats = Math.Clamp((int)Math.Round(source.Parameters.GetNumber("slats")), 2, 12);
        double staggerMs = Math.Clamp(source.Parameters.GetNumber("staggerMs"), 0.0, 150.0);
        double enterDurationMs = Math.Clamp(source.Parameters.GetNumber("enterDurationMs"), 150.0, 1200.0);
        double shearAmount = Math.Clamp(source.Parameters.GetNumber("shearAmount"), -1.0, 1.0);
        double exitDriftPx = source.Parameters.GetNumber("exitDriftPx");
        double paddingPx = Math.Clamp(source.Parameters.GetNumber("paddingPx"), 12.0, 120.0);

        return new VenetianBlindsWipeData(slats, staggerMs, enterDurationMs, shearAmount, exitDriftPx, paddingPx);
    }

    public void Evaluate(in TextFrame frame, VenetianBlindsWipeData data, TextOutput output)
    {
        double totalEnterMs = data.EnterDurationMs + (data.Slats - 1) * data.StaggerMs;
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

            double enterU = Animation.Enter(frame.TimeUs, load.RevealTimeUs, totalEnterMs);
            if (enterU < 1.0)
            {
                output.RequestReplacement(load.Target);
            }
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, VenetianBlindsWipeData data, VisualOutput output)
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

            bool isExit = pres is { HideTimeUs: { } hideUs } && frame.TimeUs >= hideUs;
            int slats = data.Slats;
            double slatH = r.Height / slats;

            var transforms = ImmutableArray.CreateBuilder<Affine2>(slats);
            var opacities = ImmutableArray.CreateBuilder<double>(slats);

            long rawStaggerUs = (long)Math.Round(data.StaggerMs * 1000.0);
            long maxStaggerPerSlatUs = slats > 1 ? Math.Max(0L, (ExitDurationUs - 180_000L) / (slats - 1)) : 0L;
            long exitStaggerUs = Math.Min(rawStaggerUs, maxStaggerPerSlatUs);
            long exitSlatDurUs = Math.Max(120_000L, ExitDurationUs - exitStaggerUs * Math.Max(0, slats - 1));

            for (int row = 0; row < slats; row++)
            {
                double sy;
                double shear;
                double driftY;
                double alpha;

                if (isExit)
                {
                    long exitBaseUs = pres!.HideTimeUs!.Value;
                    int rank = (slats - 1) - row;
                    long slatStartUs = exitBaseUs + rank * exitStaggerUs;
                    double p = Math.Clamp((frame.TimeUs - slatStartUs) / (double)exitSlatDurUs, 0.0, 1.0);
                    double ease = Math.Pow(p, 1.15);
                    sy = Math.Max(0.06, 1.0 - 0.94 * ease);
                    shear = -data.ShearAmount * ease;
                    driftY = -data.ExitDriftPx * ease;
                    alpha = Math.Clamp(1.0 - Math.Pow(p, 1.8), 0.0, 1.0);
                }
                else
                {
                    long revealUs = pres?.RevealTimeUs ?? 0L;
                    double delayMs = row * data.StaggerMs;
                    double p = Animation.Enter(frame.TimeUs, revealUs, data.EnterDurationMs, delayMs);
                    double ease = Ease.OutCubic(p);
                    sy = Math.Max(0.06, 0.06 + 0.94 * ease);
                    shear = data.ShearAmount * (1.0 - ease);
                    driftY = 8.0 * (1.0 - ease);
                    alpha = p <= 0.0 ? 0.0 : Math.Clamp(p * 1.35, 0.0, 1.0);
                }

                double yMid = r.Top + (row + 0.5) * slatH;
                double tx = -shear * yMid;
                double ty = yMid * (1.0 - sy) + driftY;

                transforms.Add(new Affine2(1.0, 0.0, shear, sy, tx, ty));
                opacities.Add(alpha);
            }

            double pad = data.PaddingPx;
            var sampleBounds = new Rect2(r.Left - pad, r.Top - pad, r.Right + pad, r.Bottom + pad);
            var mesh = Mesh.FragmentsPadded(r, sampleBounds, 1, slats, transforms.MoveToImmutable(), opacities.MoveToImmutable());
            output.ReplaceWithMesh(target, mesh, surface);
        }
    }
}
