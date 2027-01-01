using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

// 干压书脊  ·  Blind Deboss
public sealed record Settings(
    double Radius,
    ColorRgba FaceInk,
    ColorRgba ShadeInk,
    double EnterMs,
    double ExitMs,
    GraphResource Plate, FloatSlot Open, Float4Slot Box, FloatSlot Early,
    FloatSlot RadiusSlot,
    ColorSlot FaceInkSlot,
    ColorSlot ShadeInkSlot) : PreparedEffect;

public sealed class SumiBlindDeboss : IPureKaraokeEffect<Settings>
{
    public Settings Declare(DeclareContext source)
    {
        var p = source.Parameters;
        var g = source.Resources.Graph("type-blind-deboss-plate");
        return new Settings(
            p.GetNumber("radius"),
            p.GetColor("faceInk"),
            p.GetColor("shadeInk"),
            p.GetNumber("enterMs"),
            p.GetNumber("exitMs"),
            g, g.Float("plate","openT"), g.Float4("plate","boxPx"), g.Float("plate","early"),
            g.Float("plate","radius"),
            g.Color("plate","faceInk"),
            g.Color("plate","shadeInk"));
    }

    private static double Sat(double u) => Math.Clamp(u, 0.0, 1.0);
    private static double S(double u)
    {
        u = Sat(u);
        return u * u * (3.0 - 2.0 * u);
    }

    public void Evaluate(in TextFrame frame, Settings d, TextOutput output)
    {
        foreach (var load in frame.LineLoads)
        {
            bool closing = load.Phase == TextLinePhase.ExitReplica;
            long start = load.RevealTimeUs;
            long now = frame.TimeUs;
            double u;

            if (closing)
            {
                // 已结束的副本必须持续隐藏，即使有其他效果延长了寿命。
                long age = load.HideTimeUs is { } end ? now - end : (long)(load.ExitProgress * load.ExitDurationUs);
                u = d.ExitMs <= 0 ? 0 : 1.0 - Sat(age / (d.ExitMs * 1000.0));
                // 同槽换句要让位；上下双行共享容器时再比较两行的世界坐标。
                if (u > 0 && frame.Text.Get(load.Target) is { } prior)
                {
                    var a = prior.MapPoint(prior.AdvanceBounds.Center);
                    foreach (var next in frame.LineLoads)
                    {
                        if (next.Phase == TextLinePhase.ExitReplica || next.Line.ParentId != load.Line.ParentId) continue;
                        if (frame.Text.Get(next.Target) is not { } fresh) continue;
                        var b = fresh.MapPoint(fresh.AdvanceBounds.Center);
                        var baseY = prior.MapPoint(new Point2(prior.AdvanceBounds.Center.X, prior.AdvanceBounds.Bottom));
                        if (Math.Abs(a.Y - b.Y) <= 1.6 * Math.Abs(baseY.Y - a.Y) + 1.0)
                            u *= 1.0 - S((now - next.RevealTimeUs) / 95000.0);
                    }
                }
                if (u <= 0.0001)
                {
                    output.MultiplyOpacity(load.Target, 0.0);
                    continue;
                }
            }
            else
            {
                long elapsed = now - start;
                if (elapsed >= d.EnterMs * 1000.0) continue;
                long? hide = load.HideTimeUs ?? frame.Indexes.Presentations.Get(load.Line.BindingId)?.HideTimeUs;
                double span = d.EnterMs * 1000.0;
                if (hide is { } until) span = Math.Min(span, Math.Max(1.0, 0.56 * (until - start)));
                u = Sat(elapsed / span);
                if (u >= 1.0) continue;
            }

            var letters = frame.Text.GetFamilies(load.Target);
            if (letters.Length == 0) continue;
            // 遇到跨词连字时，整句一并淡入淡出，避免留下孤立笔画。
            bool joined = false;
            for (int k = 0; k < letters.Length; ++k)
                if (!letters[k].BaseGeometry.CanTransformIndependently && letters[k].BaseGeometry.InkBounds != null) joined = true;
            if (joined)
            {
                output.MultiplyOpacity(load.Target, closing ? S(u) : S(.42 + .82 * u));
                continue;
            }
            var run = frame.Presentations.TokensInBinding;
            double early = 0.0;
            if (!closing)
            {
                for (int i = 0; i < run.Length; ++i)
                    if (run[i].BindingId == load.Line.BindingId && run[i].Performance.TimeRange is { } r)
                        early = Math.Max(early, .8 * (1.0 - S((r.StartUs - start) / (d.EnterMs * 1000.0))));
            }
            if (frame.Text.Get(load.Target) is not { } line) continue;
            var area = line.ProjectBounds(line.InkBounds ?? line.AdvanceBounds);
            var handle = output.AppendGraph(load.Target, d.Plate, 1.0);
            handle.Set(d.Open, u);
            handle.Set(d.Box, area.Left, area.Top, area.Width, area.Height);
            handle.Set(d.Early, early);
            handle.Set(d.RadiusSlot, d.Radius);
            handle.Set(d.FaceInkSlot, d.FaceInk);
            handle.Set(d.ShadeInkSlot, d.ShadeInk);
        }
    }
}
