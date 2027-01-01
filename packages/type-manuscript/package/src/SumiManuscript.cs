using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

// 原稿用纸  ·  Manuscript
public sealed record Settings(
    double Rise,
    double Width,
    ColorRgba Mark,
    double EnterMs,
    double ExitMs) : PreparedEffect;

public sealed class SumiManuscript : IPureKaraokeEffect<Settings>, IPureVisualEffect<Settings>
{
    public Settings Declare(DeclareContext source)
    {
        var p = source.Parameters;
        return new Settings(
            p.GetNumber("rise"),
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
            int row = 0;
            while (row < run.Length && run[row].BindingId != load.Line.BindingId) ++row;
            for (int i = 0; i < letters.Length; i++)
            {
                var f = letters[i];
                if (!f.BaseGeometry.CanTransformIndependently) continue;
                var box = f.BaseGeometry.AdvanceBounds;
                double h = Math.Max(1.0, box.Height);
                var c = box.Center;
                // 首音没有预备时间时，提前给出可读的字面。
                double head = 0.0;

                int guess = row + i;
                bool aligned = guess < run.Length && run[guess].WithRuby == f.WithRuby;
                for (int j = aligned ? guess : 0; j < run.Length; ++j)
                {
                    if (run[j].WithRuby != f.WithRuby) continue;
                    if (!closing && run[j].Performance.TimeRange is { } r)
                        head = 0.68 * (1.0 - S((r.StartUs - start) / (d.EnterMs * 1000.0)));
                    break;
                }
                double v = u + head * (1.0 - u);
                double q = .18 * (1 - S(v * 1.15));
                output.MultiplyOpacity(f.WithRuby, closing ? S(v * 1.02) : S(v * 1.78));
                output.AppendTransform(f.WithRuby, new Affine2(1, 0, 0, 1 - q, 0, f.BaseGeometry.Baseline.Y * q));
            }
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
            double y = box.Bottom + h * .11;
            double height = h * d.Rise * (.40 + .60 * S((1.0 - u) * 1.45));
            var rule = ink.ScaleAlpha(.77);
            double prev = double.MinValue;
            double begin = double.MaxValue, endX = double.MinValue;
            for (int j = 0; j < frame.FinalGeometry.Tokens.Length && marks.Count < 770; ++j)
            {
                var f = frame.FinalGeometry.Tokens[j];
                if (f.WithRuby.BindingId != line.Target.BindingId) continue;
                var g = f.BaseGeometry;
                var area = g.ProjectBounds(g.AdvanceBounds);
                begin = Math.Min(begin, area.Left);
                endX = Math.Max(endX, area.Right);
                if (Math.Abs(area.Left - prev) >= 2.5 * t)
                {
                    prev = area.Left;
                    marks.Add(new Segment(new Point2(prev, y), new Point2(prev, y - height), t, rule));
                }
            }
            if (endX - begin >= 2.5 * t)
            {
                marks.Add(new Segment(new Point2(begin, y), new Point2(endX, y), t, ink));
                marks.Add(new Segment(new Point2(endX, y), new Point2(endX, y - height), t, rule));
            }
        }
        output.DrawSegments(new OutputId("marks"), marks.ToImmutable(), OverlayLayer.BehindText);
    }
}
