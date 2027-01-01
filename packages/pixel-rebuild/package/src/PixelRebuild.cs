using System;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

// 像素重构 · Pixel Rebuild
public sealed record PixelRebuildSettings(
    double EnterMs,
    double ExitMs,
    double PixelSizePx,
    double ScatterPx,
    double EdgeSparkle,
    GraphResource Graph,
    FloatSlot ProgressSlot,
    FloatSlot ModeSlot,
    Float4Slot BoxSlot,
    FloatSlot PixelSizeSlot,
    FloatSlot ScatterSlot,
    FloatSlot EdgeSparkleSlot) : PreparedEffect;

public sealed class PixelRebuild : IPureKaraokeEffect<PixelRebuildSettings>
{
    public PixelRebuildSettings Declare(DeclareContext source)
    {
        var p = source.Parameters;
        var g = source.Resources.Graph("pixel-rebuild-graph");
        return new PixelRebuildSettings(
            p.GetNumber("enterMs"),
            p.GetNumber("exitMs"),
            p.GetNumber("pixelSizePx"),
            p.GetNumber("scatterPx"),
            p.GetNumber("edgeSparkle"),
            g,
            g.Float("rebuild", "progress"),
            g.Float("rebuild", "mode"),
            g.Float4("rebuild", "boxPx"),
            g.Float("rebuild", "pixelSizePx"),
            g.Float("rebuild", "scatterPx"),
            g.Float("rebuild", "edgeSparkle"));
    }

    private static double Sat(double u) => Math.Clamp(u, 0.0, 1.0);
    private static double Smooth(double u)
    {
        u = Sat(u);
        return u * u * (3.0 - 2.0 * u);
    }

    public void Evaluate(in TextFrame frame, PixelRebuildSettings d, TextOutput output)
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

                // 同槽位换句让位平滑过渡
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
                    // 退场完成后持续写 0 透明度，防止宿主按默认 1.0 闪回。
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
                if (progress >= 1.0) continue;
            }

            // 共享连字检查：遇不可独立连字时改用整行安全像素缩放淡出，避免撕裂连笔
            var families = frame.Text.GetFamilies(load.Target);
            if (families.Length == 0) continue;

            bool hasJoined = false;
            for (int k = 0; k < families.Length; k++)
            {
                if (!families[k].BaseGeometry.CanTransformIndependently && families[k].BaseGeometry.InkBounds != null)
                {
                    hasJoined = true;
                    break;
                }
            }

            if (hasJoined)
            {
                output.MultiplyOpacity(load.Target, closing ? Smooth(1.0 - progress) : Smooth(progress));
                continue;
            }

            if (frame.Text.Get(load.Target) is not { } line) continue;
            var area = line.ProjectBounds(line.InkBounds ?? line.AdvanceBounds);
            var handle = output.AppendGraph(load.Target, d.Graph, 1.0);
            handle.Set(d.ProgressSlot, progress);
            handle.Set(d.ModeSlot, closing ? 1.0 : 0.0);
            handle.Set(d.BoxSlot, area.Left, area.Top, area.Width, area.Height);
            handle.Set(d.PixelSizeSlot, d.PixelSizePx);
            handle.Set(d.ScatterSlot, d.ScatterPx);
            handle.Set(d.EdgeSparkleSlot, d.EdgeSparkle);
        }
    }
}
