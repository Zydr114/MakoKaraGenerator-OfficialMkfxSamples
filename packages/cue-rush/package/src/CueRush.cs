// 快嘴连弧 · Quick Phrases    Sumi / MIT
using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record CueRushPlan(
    double Threshold,
    double Depth,
    double Gap,
    ColorRgba Ink,
    double Density) : PreparedEffect;

public sealed class CueRush : IPureKaraokeEffect<CueRushPlan>, IPureVisualEffect<CueRushPlan>
{
    public CueRushPlan Declare(DeclareContext source)
    {
        return new CueRushPlan(
            source.Parameters.GetNumber("threshold"),
            source.Parameters.GetNumber("depth"),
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

    public void Evaluate(in TextFrame frame, CueRushPlan d, TextOutput output)
    { }

    public void EvaluateVisuals(in VisualFrame frame, CueRushPlan d, VisualOutput output)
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

            int i = 0;
            while (i < src.TokenIds.Length)
            {
                int begin = i++;
                var first = frame.Content.GetToken(src.TokenIds[begin]);
                if (first.TimeRange is not { } from || from.DurationUs < 30000 || from.DurationUs > 1000*d.Threshold) continue;
                var end = from;
                while (i < src.TokenIds.Length)
                {
                    var next = frame.Content.GetToken(src.TokenIds[i]);
                    if (next.TimeRange is not { } to || to.StartUs - end.EndUs > 80000 ||
                        to.DurationUs < 30000 || to.DurationUs > 1000*d.Threshold || to.StartUs <= end.StartUs) break;
                    end = to;
                    i++;
                }
                if (i - begin < 2) continue;
                double l = double.MaxValue, r = double.MinValue;
                int located = 0;
                foreach (var token in scene.Tokens)
                {
                    if (token.WithRuby.BindingId != id || token.BaseGeometry.IsClipped) continue;
                    if (token.WithRuby.TokenId == src.TokenIds[begin] || token.WithRuby.TokenId == src.TokenIds[i-1])
                    {
                        var rect = token.BaseGeometry.ProjectBounds(token.BaseGeometry.AdvanceBounds);
                        l = Math.Min(l, rect.Left + .22*rect.Width);
                        r = Math.Max(r, rect.Right - .22*rect.Width);
                        located++;
                    }
                }
                if (located < 2 || r - l < 4) continue;
                double u = Math.Clamp((now-from.StartUs) / (double)(end.EndUs-from.StartUs), 0, 1);
                // 组内有快慢变化时，优先让读点与底字的实际扫色同列。
                if (scene.Playback.IsAvailable && from.StartUs <= now && now < end.EndUs)
                {
                    foreach (var cursor in scene.Playback.Cursors)
                    {
                        if (cursor.Identity.BindingId != id) continue;
                        double x = cursor.At(CursorAnchorMode.Baseline).Position.X;
                        u = Math.Clamp((x-l)/(r-l),0,1);
                        break;
                    }
                }
                double active = S((now-from.StartUs+175000)/190000d);
                double fade = S((end.EndUs+210000-now)/205000d);
                double dh = h * d.Depth * .01;
                for (int j = 0; j < 20; j++)
                {
                    double a = j*.05, b = (j+1)*.05;
                    Stroke(bars,l+(r-l)*a,y+4*dh*a*(1-a),l+(r-l)*b,y+4*dh*b*(1-b),
                        h*(.027+.023*Math.Sin(Math.PI*(a+b)*.5)),Tint(c,(.47+.43*active)*fade));
                }
                DotAt(dots,l+(r-l)*u,y+4*dh*u*(1-u),.073*h,Tint(c,active*fade));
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
