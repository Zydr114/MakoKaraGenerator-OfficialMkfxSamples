// 假名分读 · Mora    Sumi / MIT
using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record CueMoraPlan(
    double Standby,
    double Size,
    double Gap,
    ColorRgba Ink,
    double Density) : PreparedEffect;

public sealed class CueMora : IPureKaraokeEffect<CueMoraPlan>, IPureVisualEffect<CueMoraPlan>
{
    public CueMoraPlan Declare(DeclareContext source)
    {
        return new CueMoraPlan(
            source.Parameters.GetNumber("standby"),
            source.Parameters.GetNumber("size"),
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

    public void Evaluate(in TextFrame frame, CueMoraPlan d, TextOutput output)
    { }

    public void EvaluateVisuals(in VisualFrame frame, CueMoraPlan d, VisualOutput output)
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

            foreach (var token in scene.Tokens)
            {
                if (token.WithRuby.BindingId != id || token.BaseGeometry.IsClipped) continue;
                if (!src.TokenIds.Contains(token.WithRuby.TokenId)) continue;
                var origin = frame.Content.GetToken(token.WithRuby.TokenId);
                var rect = token.BaseGeometry.ProjectBounds(token.BaseGeometry.AdvanceBounds);
                double x = rect.Center.X;
                bool split = false;
                foreach (var ruby in token.Ruby)
                {
                    var run = frame.Content.GetRuby(ruby.RubyId);
                    int n = run.Segments.Length;
                    if (n < 2) continue;
                    bool timed = true;
                    foreach (var part in run.Segments)
                        if (part.TimeRange is null) timed = false;
                    if (!timed) continue;
                    split = true;
                    double step = Math.Min(.257*h*d.Size*.01, rect.Width*.87/n);
                    for (int j=0; j<n; j++)
                    {
                        var time = run.Segments[j].TimeRange;
                        if (time is not { } t) continue;
                        double u = (now - t.StartUs) / (double)t.DurationUs;
                        double lift = S((now - t.StartUs + 96000) / 112000d) * S((t.EndUs + 45000 - now) / 98000d);
                        double a = (d.Standby*.01 + lift*(1-d.Standby*.01)) * S((t.EndUs + 260000 - now)/210000d);
                        double xx = x + (j-.5*(n-1))*step;
                        DotAt(dots,xx,y-.35*step*lift,step*(.20+.094*lift),Tint(c,a));
                        // 与点相接，读音结束时缩回点内，不多出另一颗“假名”。
                        double baseY = y-.35*step*lift;
                        Stroke(bars,xx,baseY,xx,baseY+.72*step*(1-Math.Clamp(u,0,1)),.24*step,Tint(c,lift));
                    }
                    break;
                }
                if (split || origin.TimeRange is not { } note) continue;
                double single = S((now-note.StartUs+55000)/90000d) * S((note.EndUs+60000-now)/98000d);
                DotAt(dots,x,y,.05*h*d.Size*.01,Tint(c,.78*single));
            }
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
