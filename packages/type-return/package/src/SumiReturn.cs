using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

// 换行回钩  ·  Carriage Return
public sealed record Settings(
    double Length,
    double Step,
    double Width,
    ColorRgba Mark,
    double EnterMs,
    double ExitMs) : PreparedEffect;

public sealed class SumiReturn : IPureKaraokeEffect<Settings>, IPureVisualEffect<Settings>
{
    public Settings Declare(DeclareContext source)
    {
        var p = source.Parameters;
        return new Settings(
            p.GetNumber("length"),
            p.GetNumber("step"),
            p.GetNumber("width"),
            p.GetColor("mark"),
            p.GetNumber("enterMs"),
            p.GetNumber("exitMs"))
        {
            VisualOutputs = [new VisualOutputDeclaration(
                new OutputId("marks"), VisualPrimitiveKind.Segments, OverlayLayer.BehindText)]
        };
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
            double priority = 0;
            if (!closing)
                for (int j = 0; j < run.Length; ++j)
                    if (run[j].BindingId == load.Line.BindingId && run[j].Performance.TimeRange is { } r)
                        priority = Math.Max(priority, .43 * (1.0 - S((r.StartUs - start) / (d.EnterMs * 1000.0))));
            double v = u + priority * (1.0 - u);

            if (frame.Text.Get(load.Target) is not { } line) continue;
            double h = Math.Max(1, line.AdvanceBounds.Height);
            double x = d.Step * h * (1.0 - S(v)) * (closing ? -1.0 : 1.0);
            output.AppendTransform(load.Target, Affine2.Translation(x, 0));
            output.MultiplyOpacity(load.Target, closing ? S(u * .89) : S(v * 1.58));
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, Settings d, VisualOutput output)
    {
        var marks = ImmutableArray.CreateBuilder<Segment>();
        long now = frame.TimeUs;
        for (int i = 0; i < frame.FinalGeometry.Lines.Length && marks.Count < 720; ++i)
        {
            var line = frame.FinalGeometry.Lines[i];
            var app = frame.Indexes.Presentations.Get(line.Target.BindingId);
            if (app is null || now < app.RevealTimeUs || line.BaseGeometry.IsClipped) continue;
            long end = app.HideTimeUs ?? long.MaxValue;
            bool closing = now >= end;
            double length = closing ? d.ExitMs * 1000.0 : Math.Min(d.EnterMs * 1000.0, (end - app.RevealTimeUs) * .56);
            if (length < 1.0) continue;
            double u = closing ? 1.0 - Sat((now - end) / length) : Sat((now - app.RevealTimeUs) / length);
            if (u <= .001 || u >= .999) continue;
            var geo = line.BaseGeometry;
            var box = geo.ProjectBounds(geo.InkBounds ?? geo.AdvanceBounds);
            if (box.Width < 2.0 || box.Height < 2.0) continue;
            double h = Math.Clamp(box.Height, 12.0, frame.CanvasSize.Y * .32);
            double t = Math.Clamp(d.Width * h, 1.0, 9.0);
            double alpha = S(u * 4.0) * S((1.0 - u) * 2.16);
            if (closing)
            {
                for (int j = 0; j < frame.FinalGeometry.Lines.Length; ++j)
                {
                    if (j == i) continue;
                    var other = frame.FinalGeometry.Lines[j];
                    var info = frame.Indexes.Presentations.Get(other.Target.BindingId);
                    if (info is null || info.Binding.ParentId != app.Binding.ParentId || now >= (info.HideTimeUs ?? long.MaxValue)) continue;
                    var alt = other.BaseGeometry;
                    var area = alt.ProjectBounds(alt.InkBounds ?? alt.AdvanceBounds);
                    if (Math.Abs(area.Center.Y - box.Center.Y) < Math.Max(area.Height, box.Height) * .65) alpha = 0;
                }
            }
            if (alpha <= .005) continue;
            var ink = d.Mark.ScaleAlpha(alpha);
            double near = double.MaxValue;
            var next = box;
            if (closing)
            {
                for (int k = 0; k < frame.FinalGeometry.Lines.Length; ++k)
                {
                    var test = frame.FinalGeometry.Lines[k];
                    if (k == i || test.BranchId != line.BranchId || test.BaseGeometry.IsClipped) continue;
                    var live = frame.Indexes.Presentations.Get(test.Target.BindingId);
                    if (live is null || now < live.RevealTimeUs || now >= (live.HideTimeUs ?? long.MaxValue)) continue;
                    var g = test.BaseGeometry;
                    var a = g.ProjectBounds(g.InkBounds ?? g.AdvanceBounds);
                    double space = Math.Max(a.Top - box.Bottom, box.Top - a.Bottom);
                    if (space >= .25 * h && space < near && space < 2.6 * h)
                    {
                        near = space;
                        next = a;
                    }
                }
            }
            if (near < double.MaxValue)
            {
                double side = next.Center.Y > box.Center.Y ? 1 : -1;
                double y = side == 1 ? (box.Bottom + next.Top) * .5 : (box.Top + next.Bottom) * .5;
                double xA = box.Right + h * .105;
                double xB = next.Left - h * .105;
                double reach = Math.Min(.23 * h, .29 * near);
                double head = S((1.0 - u) * 1.17) * (1.0 + d.Length);
                for (int k = 0; k < 20; ++k)
                {
                    double a = Sat(head - (1.0 - k / 20.0) * d.Length);
                    double b = Sat(head - (1.0 - (k + 1.0) / 20.0) * d.Length);
                    if (b - a < .002) continue;
                    double y0 = y + side * reach * (S((a - .67) * 3.0) - S((.33 - a) * 3.0));
                    double y1 = y + side * reach * (S((b - .67) * 3.0) - S((.33 - b) * 3.0));
                    double x0 = xA + (xB - xA) * S(a);
                    double x1 = xA + (xB - xA) * S(b);
                    if (Math.Abs(x0 - x1) + Math.Abs(y0 - y1) < .05) continue;
                    marks.Add(new Segment(new Point2(x0,y0), new Point2(x1,y1),
                        t * (.46 + k * .037), ink.ScaleAlpha(.32 + k * .035)));
                }
            }
            else
            {
                double shift = (closing ? 1 : -1) * h * (.16 + .19 * (1.0 - S(u)));
                double x = (closing ? box.Right : box.Left) + shift;
                double y = box.Center.Y;
                double arm = h * .162 * (closing ? -1 : 1);
                marks.Add(new Segment(new Point2(x, y - .14 * h), new Point2(x, y + .11 * h), t, ink));
                marks.Add(new Segment(new Point2(x, y + .11 * h), new Point2(x + arm, y + .11 * h), t, ink));
            }
        }
        output.DrawSegments(new OutputId("marks"), marks.ToImmutable(), OverlayLayer.BehindText);
    }
}
