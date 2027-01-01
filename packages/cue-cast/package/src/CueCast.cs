// 分唱签 · Cast Tags    Sumi / MIT
using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record CueCastPlan(
    ColorRgba Other,
    double Size,
    double Signal,
    double Gap,
    ColorRgba Ink,
    double Density) : PreparedEffect;

public sealed class CueCast : IPureKaraokeEffect<CueCastPlan>, IPureVisualEffect<CueCastPlan>
{
    public CueCastPlan Declare(DeclareContext source)
    {
        return new CueCastPlan(
            source.Parameters.GetColor("other"),
            source.Parameters.GetNumber("size"),
            source.Parameters.GetNumber("signal"),
            source.Parameters.GetNumber("gap"),
            source.Parameters.GetColor("ink"),
            source.Parameters.GetNumber("density"))
        {
            VisualOutputs =
            [
                new(new("bars"), VisualPrimitiveKind.Segments, OverlayLayer.BehindText)
            ]
        };
    }

    public void Evaluate(in TextFrame frame, CueCastPlan d, TextOutput output)
    { }

    public void EvaluateVisuals(in VisualFrame frame, CueCastPlan d, VisualOutput output)
    {
        var bars = ImmutableArray.CreateBuilder<Segment>();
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

            for (int j=0; j<src.TokenIds.Length; j++)
            {
                var key = src.TokenIds[j];
                if (j > 0 && frame.Content.SamePerformers(src.TokenIds[j-1],key)) continue;
                var who = frame.Content.GetToken(key);
                double dt = ((who.TimeRange?.StartUs ?? span.StartUs) - now) / 1000d;
                double k = S((d.Signal - dt) / d.Signal) * S(1 + dt / 410);
                var people = who.PerformerColors;
                int count = Math.Clamp(people.Length,1,4);
                foreach (var token in scene.Tokens)
                {
                    if (token.WithRuby.BindingId != id || token.WithRuby.TokenId != key || token.BaseGeometry.IsClipped) continue;
                    var rect = token.BaseGeometry.ProjectBounds(token.BaseGeometry.AdvanceBounds);
                    double unit = Math.Min(h * d.Size * .01, rect.Width / (.29+.19*count));
                    double x = rect.Left + .21 * unit;
                    var fallback = (src.SourceOrder%2)==0 ? c : Tint(d.Other,alpha*d.Ink.Alpha);
                    var rule = people.Length > 0 ? c : fallback;
                    double r = unit * (.156 + .091 * k);
                    for (int i = 0; i < count; i++)
                    {
                        var col = people.Length > 0 ? Tint(people[i], alpha * d.Ink.Alpha) : fallback;
                        var color = Tint(col,.64 + .36 * k);
                        double at = x + i * .19 * unit;
                        Stroke(bars,at-.028*unit,y+r*.5,at+.028*unit,y-r*.5,.127*unit,color);
                    }
                    Stroke(bars,x+(.19*count-.052)*unit,y,x+(.19*count+.124+.14*k)*unit,y,
                        unit*.044,Tint(rule,.87));
                    break;
                }
            }
        }
        if (bars.Count > 0) output.DrawSegments(new("bars"), bars.ToImmutable(), OverlayLayer.BehindText);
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

    private static ColorRgba Rim(ColorRgba c)
        => new(.09, .105, .17, c.Alpha * .74);
}
