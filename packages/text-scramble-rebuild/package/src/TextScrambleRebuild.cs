using System;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

// 乱码重组 · Scramble Rebuild
public sealed record ScrambleSettings(
    double EnterMs,
    double ExitMs,
    double Density,
    double JitterPx,
    double ScanGlow,
    GraphResource Graph,
    FloatSlot ProgressSlot,
    FloatSlot ModeSlot,
    Float4Slot BoxSlot,
    FloatSlot DensitySlot,
    FloatSlot JitterSlot,
    FloatSlot ScanGlowSlot) : PreparedEffect;

public sealed class TextScrambleRebuild : IPureKaraokeEffect<ScrambleSettings>
{
    public ScrambleSettings Declare(DeclareContext source)
    {
        var p = source.Parameters;
        var g = source.Resources.Graph("text-scramble-rebuild-graph");
        return new ScrambleSettings(
            p.GetNumber("enterMs"),
            p.GetNumber("exitMs"),
            p.GetNumber("scrambleDensity"),
            p.GetNumber("jitterStrength"),
            p.GetNumber("scanGlow"),
            g,
            g.Float("scramble", "progress"),
            g.Float("scramble", "mode"),
            g.Float4("scramble", "boxPx"),
            g.Float("scramble", "density"),
            g.Float("scramble", "jitterPx"),
            g.Float("scramble", "scanGlow"));
    }

    private static double Sat(double u) => Math.Clamp(u, 0.0, 1.0);
    private static double Smooth(double u)
    {
        u = Sat(u);
        return u * u * (3.0 - 2.0 * u);
    }

    private static uint Hash32(uint x)
    {
        x ^= x >> 16;
        x *= 0x7feb352du;
        x ^= x >> 15;
        x *= 0x846ca68bu;
        x ^= x >> 16;
        return x;
    }

    public void Evaluate(in TextFrame frame, ScrambleSettings d, TextOutput output)
    {
        long now = frame.TimeUs;
        var loads = frame.LineLoads;

        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            bool closing = load.Phase == TextLinePhase.ExitReplica;
            long start = load.RevealTimeUs;
            double progress;

            if (closing)
            {
                long age = load.HideTimeUs is { } end
                    ? now - end
                    : (long)(load.ExitProgress * load.ExitDurationUs);
                double exitSpanUs = Math.Max(1.0, d.ExitMs * 1000.0);
                double remain = 1.0 - Sat(age / exitSpanUs);

                // 同槽位新行入场时平滑让位，避免两句重叠
                if (remain > 0.0 && frame.Text.Get(load.Target) is { } prior)
                {
                    var a = prior.MapPoint(prior.AdvanceBounds.Center);
                    for (int n = 0; n < loads.Length; n++)
                    {
                        var next = loads[n];
                        if (next.Phase == TextLinePhase.ExitReplica || next.Line.ParentId != load.Line.ParentId) continue;
                        if (frame.Text.Get(next.Target) is not { } fresh) continue;
                        var b = fresh.MapPoint(fresh.AdvanceBounds.Center);
                        var baseY = prior.MapPoint(new Point2(prior.AdvanceBounds.Center.X, prior.AdvanceBounds.Bottom));
                        if (Math.Abs(a.Y - b.Y) <= 1.6 * Math.Abs(baseY.Y - a.Y) + 1.0)
                            remain *= 1.0 - Smooth((now - next.RevealTimeUs) / 95_000.0);
                    }
                }

                if (remain <= 0.0005)
                {
                    // 退场完成必须持续写 0 透明度，防止重新闪现。
                    output.MultiplyOpacity(load.Target, 0.0);
                    continue;
                }

                progress = 1.0 - remain;
            }
            else
            {
                long elapsed = now - start;
                if (elapsed < 0)
                {
                    output.MultiplyOpacity(load.Target, 0.0);
                    continue;
                }

                long? hide = load.HideTimeUs ?? frame.Indexes.Presentations.Get(load.Line.BindingId)?.HideTimeUs;
                double spanUs = Math.Max(1.0, d.EnterMs * 1000.0);
                if (hide is { } until)
                {
                    spanUs = Math.Min(spanUs, Math.Max(1.0, 0.65 * (until - start)));
                }

                progress = Sat(elapsed / spanUs);
                // 入场彻底完成：零接管退出
                if (progress >= 1.0) continue;
            }

            // 对可独立变换字簇叠加微弱的离散错位抖动，增强乱码机械重组感
            var units = frame.Text.Select()
                .InLoad(load.Line.BindingId)
                .BaseOnly()
                .WithInk()
                .IndependentOnly()
                .InVisualOrder();

            if (units.Length > 0)
            {
                long tick = now / 45_000L; // ~22 Hz 步频
                for (int i = 0; i < units.Length; i++)
                {
                    var unit = units[i];
                    if (!unit.Geometry.CanTransformIndependently) continue;

                    double colFrac = units.Length > 1 ? (double)i / (units.Length - 1) : 0.0;
                    double stagger = closing ? (1.0 - colFrac) * 0.36 : colFrac * 0.44;
                    double span = closing ? 0.64 : 0.56;
                    double localT = Sat((progress - stagger) / span);

                    double chaos = closing
                        ? Smooth(localT / 0.75)
                        : 1.0 - Smooth((localT - 0.12) / 0.78);

                    if (chaos <= 0.02) continue;

                    uint hX = Hash32((uint)tick ^ ((uint)(i + 1) * 0x9e3779b9u));
                    uint hY = Hash32((uint)tick ^ ((uint)(i + 1) * 0x85ebca6bu) ^ 0xA5A5A5A5u);
                    double rx = ((hX & 0xFFFFu) / 32768.0) - 1.0;
                    double ry = ((hY & 0xFFFFu) / 32768.0) - 1.0;

                    double dx = Math.Round(rx * d.JitterPx * 0.45 * chaos);
                    double dy = Math.Round(ry * d.JitterPx * 0.25 * chaos);
                    if (Math.Abs(dx) >= 0.5 || Math.Abs(dy) >= 0.5)
                    {
                        output.AppendTransform(unit.Target, Affine2.Translation(dx, dy));
                    }
                }
            }

            if (frame.Text.Get(load.Target) is not { } line) continue;
            var area = line.ProjectBounds(line.InkBounds ?? line.AdvanceBounds);
            var handle = output.AppendGraph(load.Target, d.Graph, 1.0);
            handle.Set(d.ProgressSlot, progress);
            handle.Set(d.ModeSlot, closing ? 1.0 : 0.0);
            handle.Set(d.BoxSlot, area.Left, area.Top, area.Width, area.Height);
            handle.Set(d.DensitySlot, d.Density);
            handle.Set(d.JitterSlot, d.JitterPx);
            handle.Set(d.ScanGlowSlot, d.ScanGlow);
        }
    }
}
