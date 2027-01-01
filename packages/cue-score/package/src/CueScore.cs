// 折叠时谱 · Pocket Score    Sumi / MIT
using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record CueScorePlan(
    double Size,
    ColorRgba Needle,
    double Split,
    double Gap,
    ColorRgba Ink,
    double Density) : PreparedEffect;

public sealed class CueScore : IPureKaraokeEffect<CueScorePlan>, IPureVisualEffect<CueScorePlan>
{
    public CueScorePlan Declare(DeclareContext source)
    {
        return new CueScorePlan(
            source.Parameters.GetNumber("size"),
            source.Parameters.GetColor("needle"),
            source.Parameters.GetNumber("split"),
            source.Parameters.GetNumber("gap"),
            source.Parameters.GetColor("ink"),
            source.Parameters.GetNumber("density"))
        {
            VisualOutputs =
            [
                new(new("bars"), VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
                new(new("points"), VisualPrimitiveKind.Dots, OverlayLayer.BehindText)
            ]
        };
    }

    public void Evaluate(in TextFrame frame, CueScorePlan d, TextOutput output)
    { }

    public void EvaluateVisuals(in VisualFrame frame, CueScorePlan d, VisualOutput output)
    {
        var bars = ImmutableArray.CreateBuilder<Segment>();
        var dots = ImmutableArray.CreateBuilder<Dot>();
        var scene = frame.FinalGeometry;
        long now = frame.TimeUs;
        foreach (var line in scene.Lines)
        {
            var g = line.BaseGeometry;
            if (g.IsClipped || g.InkBounds is not { } local) continue;
            var box = g.ProjectBounds(local);
            if (box.Width < 2 || box.Height < 2) continue;
            var id = line.Target.BindingId;
            var src = frame.Content.GetLine(line.Target.LineId);
            // 源行可能包含额外展示时间，优先采用定时词元的实际边界。
            var range = src.TimeRange;
            if (src.TokenIds.Length > 0 &&
                frame.Content.GetToken(src.TokenIds[0]).TimeRange is { } firstTime &&
                frame.Content.GetToken(src.TokenIds[src.TokenIds.Length - 1]).TimeRange is { } lastTime &&
                lastTime.EndUs > firstTime.StartUs)
                range = new TimeRange(firstTime.StartUs, lastTime.EndUs);
            if (range is not { } span || !span.IsValid) continue;
            var load = frame.Indexes.Presentations.Get(id);
            long shown = load?.RevealTimeUs ?? span.StartUs;
            long until = Math.Min(load?.HideTimeUs ?? span.EndUs, span.EndUs);
            double alpha = d.Density * .01 * S((now - shown) / 105000d) * S((until - now) / 85000d);
            if (alpha < .004) continue;
            // 只在字面下方绘制，压缩时不盖住原字或扫色。
            double h = Math.Min(frame.CanvasSize.Y * .195, box.Height);
            double y = box.Bottom + h * d.Gap * .01;
            var c = Tint(d.Ink, alpha);

            double w = Math.Min(h*d.Size*.01,box.Width*.9);
            double x = box.Center.X - w*.5;
            foreach (var key in src.TokenIds)
            {
                if (frame.Content.GetToken(key).TimeRange is not { } t) continue;
                double unit = w / span.DurationUs;
                double pad = Math.Min(h*d.Split*.005,t.DurationUs*unit*.18);
                double a = x + unit*(t.StartUs - span.StartUs) + pad;
                double b = x + unit*(t.EndUs - span.StartUs) - pad;
                double active = S((now-t.StartUs+35000)/80000d) * S((t.EndUs-now+55000)/80000d);
                double done = S((now-t.EndUs)/190000d);
                Stroke(bars,a,y,b,y,h*(.042+.058*active),Tint(c,.54+.45*active-.23*done));
            }
            double p = Math.Clamp((now-span.StartUs)/(double)span.DurationUs,0,1);
            double head = x + p*w;
            double ready = S((now-span.StartUs+200000)/170000d);
            var cursor = Tint(d.Needle,alpha*ready);
            Stroke(bars,head,y-.136*h,head,y+.076*h,.031*h,cursor);
            DotAt(dots,head,y-.135*h,.046*h,cursor);
        }
        if (bars.Count > 0) output.DrawSegments(new("bars"), bars.ToImmutable(), OverlayLayer.BehindText);
        if (dots.Count > 0) output.DrawDots(new("points"), dots.ToImmutable(), OverlayLayer.BehindText);
    }

    private static double S(double u)
    {
        u = Math.Clamp(u, 0, 1);
        return u * u * (3 - 2 * u);
    }

    private static ColorRgba Tint(ColorRgba c, double a)
        => c.WithAlpha(Math.Clamp(c.Alpha * a, 0, 1));

    // 两层同色相轮廓在切换深浅底时维持可辨认的边界。
    private static void Stroke(ImmutableArray<Segment>.Builder lines,
        double x, double y, double x1, double y1, double w, ColorRgba ink)
    {
        double dx = x1 - x, dy = y1 - y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len < .25 || w < .15 || ink.Alpha < .004 || lines.Count > 4000) return;
        double pad = Math.Max(.7, w * .31);
        double ex = dx / len * pad, ey = dy / len * pad;
        lines.Add(new(new(x - ex, y - ey), new(x1 + ex, y1 + ey), w + 2 * pad, Rim(ink)));
        lines.Add(new(new(x, y), new(x1, y1), w, ink));
    }

    private static void DotAt(ImmutableArray<Dot>.Builder points,
        double x, double y, double r, ColorRgba ink)
    {
        if (r < .25 || ink.Alpha < .004 || points.Count > 2000) return;
        points.Add(new(new(x,y), r + Math.Max(.7, .32 * r), Rim(ink)));
        points.Add(new(new(x,y), r, ink));
    }

    private static ColorRgba Rim(ColorRgba c)
        => new(.09, .105, .17, c.Alpha * .74);
}
