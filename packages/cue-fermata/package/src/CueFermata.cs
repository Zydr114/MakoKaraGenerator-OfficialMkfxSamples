// 延音小钟 · Fermata    Sumi / MIT
using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record CueFermataPlan(
    double Hold,
    double Ahead,
    double Scale,
    double Gap,
    ColorRgba Ink,
    double Density) : PreparedEffect;

public sealed class CueFermata : IPureKaraokeEffect<CueFermataPlan>, IPureVisualEffect<CueFermataPlan>
{
    public CueFermataPlan Declare(DeclareContext source)
    {
        return new CueFermataPlan(
            source.Parameters.GetNumber("hold"),
            source.Parameters.GetNumber("ahead"),
            source.Parameters.GetNumber("scale"),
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

    public void Evaluate(in TextFrame frame, CueFermataPlan d, TextOutput output)
    { }

    public void EvaluateVisuals(in VisualFrame frame, CueFermataPlan d, VisualOutput output)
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
                var source = frame.Content.GetToken(token.WithRuby.TokenId);
                if (source.TimeRange is not { } note || note.DurationUs < 1000 * d.Hold) continue;
                double u = (now - note.StartUs) / (double)note.DurationUs;
                double a = S((now - note.StartUs + d.Ahead * 1000) / 115000d)
                         * S((note.EndUs + 110000 - now) / 140000d);
                if (a < .01) continue;
                var rect = token.BaseGeometry.ProjectBounds(token.BaseGeometry.AdvanceBounds);
                double r = Math.Min(rect.Width * .37, h * d.Scale * .01);
                double x = rect.Center.X;
                double bottom = y + .5 * r;
                for (int j = 0; j < 20; j++)
                {
                    double from = Math.PI * j / 20;
                    double to = Math.PI * (j + 1) / 20;
                    Stroke(bars, x-r*Math.Cos(from), bottom-r*Math.Sin(from),
                           x-r*Math.Cos(to), bottom-r*Math.Sin(to), r*.205, Tint(c,a*(.94 - .43 * S(u*20-j))));
                }
                double angle = Math.PI * Math.Clamp(u, 0, 1);
                DotAt(dots,x,bottom,r*.205,Tint(c,a));
                DotAt(dots,x-r*Math.Cos(angle),bottom-r*Math.Sin(angle),r*.293,Tint(c,a*S(u*12)));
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
