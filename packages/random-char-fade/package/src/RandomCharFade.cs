using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record RandomCharFadeData(
    long StaggerSpanUs,
    long CharDurationUs,
    double StartScale,
    bool RandomExitOrder) : PreparedEffect;

/// <summary>
/// 错序随机显隐（SDK 2.10）：
/// 利用 Stagger.Random 与 Window.Fit 对独立字簇执行确定性随机次序微缩淡入与退场熄灭，
/// 演唱驻留期完全透传，已退场字符持续写零透明防闪现。
/// </summary>
public sealed class RandomCharFade : IPureKaraokeEffect<RandomCharFadeData>
{
    public RandomCharFadeData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        return new RandomCharFadeData(
            Math.Max(60_000L, (long)Math.Round(p.GetNumber("staggerSpanMs") * 1000.0)),
            Math.Max(80_000L, (long)Math.Round(p.GetNumber("charDurationMs") * 1000.0)),
            Math.Clamp(p.GetNumber("startScale"), 0.4, 1.2),
            p.GetBoolean("randomExitOrder"));
    }

    public void Evaluate(in TextFrame frame, RandomCharFadeData data, TextOutput output)
    {
        var loads = frame.LineLoads;

        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            var units = frame.Text.Select()
                .InLoad(load.Line.BindingId)
                .WithInk()
                .IndependentOnly()
                .InVisualOrder();

            int count = units.Length;
            if (count == 0)
                continue;

            long intervalUs = count > 1 ? data.StaggerSpanUs / (count - 1) : 0L;

            if (load.Phase == TextLinePhase.ExitReplica)
            {
                long hideUs = load.HideTimeUs ?? frame.TimeUs;
                long exitDurUs = Math.Max(1L, load.ExitDurationUs);
                var exitRanks = data.RandomExitOrder
                    ? Stagger.Random(count, frame.Random, "randExit")
                    : Stagger.Forward(count);
                var exitWindows = new Window(hideUs, exitDurUs).Fit(exitRanks, data.CharDurationUs, intervalUs);

                for (int i = 0; i < count; i++)
                {
                    var unit = units[i];
                    double u = exitWindows[i].Normalize(frame.TimeUs);
                    if (u >= 1.0)
                    {
                        output.MultiplyOpacity(unit.Target, 0.0);
                        continue;
                    }
                    if (u > 0.0)
                    {
                        double eased = Ease.OutCubic(u);
                        output.MultiplyOpacity(unit.Target, Math.Clamp(1.0 - eased, 0.0, 1.0));
                        double scale = Math.Max(0.05, 1.0 + (data.StartScale - 1.0) * eased);
                        if (Math.Abs(scale - 1.0) > 1e-4)
                            output.AppendTransform(unit.Target, Affine2.ScaleAt(scale, unit.Geometry.AdvanceBounds.Center));
                    }
                }
                continue;
            }

            long availEnterUs = data.StaggerSpanUs + data.CharDurationUs;
            var presLoad = frame.Indexes.Presentations.Get(load.Line.BindingId);
            long? hideTime = load.HideTimeUs ?? presLoad?.HideTimeUs;
            if (hideTime is { } hUs && hUs > load.RevealTimeUs)
            {
                availEnterUs = Math.Min(availEnterUs, Math.Max(120_000L, (long)((hUs - load.RevealTimeUs) * 0.7)));
            }

            var enterRanks = Stagger.Random(count, frame.Random, "randFade");
            var enterWindows = new Window(load.RevealTimeUs, availEnterUs).Fit(enterRanks, data.CharDurationUs, intervalUs);

            for (int i = 0; i < count; i++)
            {
                var unit = units[i];
                double u = enterWindows[i].Normalize(frame.TimeUs);
                if (u <= 0.0)
                {
                    output.MultiplyOpacity(unit.Target, 0.0);
                    continue;
                }
                if (u < 1.0)
                {
                    double eased = Ease.OutCubic(u);
                    output.MultiplyOpacity(unit.Target, Math.Clamp(eased, 0.0, 1.0));
                    double scale = Math.Max(0.05, data.StartScale + (1.0 - data.StartScale) * eased);
                    if (Math.Abs(scale - 1.0) > 1e-4)
                        output.AppendTransform(unit.Target, Affine2.ScaleAt(scale, unit.Geometry.AdvanceBounds.Center));
                }
            }
        }
    }
}
