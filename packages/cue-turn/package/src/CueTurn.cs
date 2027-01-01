// 重唱书签 · Reprise    Sumi / MIT
using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record CueTurnPlan(
    double Size,
    double Future,
    double Gap,
    ColorRgba Ink,
    double Density,
    ImmutableDictionary<LineId,int> Round,
    ImmutableDictionary<LineId,int> Total,
    VectorHandle Glyph) : PreparedEffect;

public sealed class CueTurn : IPureKaraokeEffect<CueTurnPlan>, IPureVisualEffect<CueTurnPlan>
{
    public CueTurnPlan Declare(DeclareContext source)
    {
        var round = ImmutableDictionary.CreateBuilder<LineId,int>();
        var total = ImmutableDictionary.CreateBuilder<LineId,int>();
        foreach (var branch in source.Content.Branches)
        {
            var counts = new System.Collections.Generic.Dictionary<string,int>(StringComparer.Ordinal);
            foreach (var key in branch.LineIds)
            {
                var text = source.Content.GetLine(key).Text;
                int count = counts.ContainsKey(text) ? counts[text] : 0;
                round[key] = count;
                counts[text] = count + 1;
            }
            foreach (var key in branch.LineIds)
                total[key] = counts[source.Content.GetLine(key).Text];
        }
        return new CueTurnPlan(
            source.Parameters.GetNumber("size"),
            source.Parameters.GetNumber("future"),
            source.Parameters.GetNumber("gap"),
            source.Parameters.GetColor("ink"),
            source.Parameters.GetNumber("density"),
            round.ToImmutable(), total.ToImmutable(),
            source.Resources.GetVector("mark"))
        {
            VisualOutputs =
            [
                new(new("bars"), VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
                new(new("points"), VisualPrimitiveKind.Dots, OverlayLayer.BehindText),
                new(new("signs"), VisualPrimitiveKind.Paths, OverlayLayer.BehindText, VisualResourceKind.SvgVector)
            ]
        };
    }

    public void Evaluate(in TextFrame frame, CueTurnPlan d, TextOutput output)
    { }

    public void EvaluateVisuals(in VisualFrame frame, CueTurnPlan d, VisualOutput output)
    {
        var bars = ImmutableArray.CreateBuilder<Segment>();
        var dots = ImmutableArray.CreateBuilder<Dot>();
        var signs = ImmutableArray.CreateBuilder<VectorVisual>();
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

            if (!d.Round.ContainsKey(src.Id)) continue;
            int selected = Math.Min(7,d.Round[src.Id]);
            int count = Math.Min(8,d.Total[src.Id]);
            double hit = S((now-span.StartUs+285000)/285000d);
            double size = h*d.Size*.01;
            double x = Math.Max(0,Math.Min(box.Left,frame.CanvasSize.X-size*(1.7+.59*(count-1))));
            double width = size * (.73 + .27*hit);
            signs.Add(new(d.Glyph,new(width,0,0,size,x,y-size*.5),Tint(c,.64+.36*hit)));
            for (int i=0;i<count;i++)
            {
                double dx = x+size*(1.37+.59*i);
                double a = i==selected ? 1 : i<selected ? .36 : d.Future*.01;
                if (i==selected)
                {
                    double len = size*(.101+.119*hit);
                    Stroke(bars,dx-len,y,dx+len,y,.237*size,Tint(c,a));
                }
                else
                    DotAt(dots,dx,y,size*.107,Tint(c,a));
            }
        }
        if (bars.Count > 0) output.DrawSegments(new("bars"), bars.ToImmutable(), OverlayLayer.BehindText);
        if (dots.Count > 0) output.DrawDots(new("points"), dots.ToImmutable(), OverlayLayer.BehindText);
        if (signs.Count > 0) output.DrawPaths(new("signs"), signs.ToImmutable(), OverlayLayer.BehindText);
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
