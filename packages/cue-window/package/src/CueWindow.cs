// 跟读视窗 · Reading Window    Sumi / MIT
using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record CueWindowPlan(
    double Ahead,
    double Tail,
    double Floor,
    double Gap,
    ColorRgba Ink,
    double Density) : PreparedEffect;

public sealed class CueWindow : IPureKaraokeEffect<CueWindowPlan>, IPureVisualEffect<CueWindowPlan>
{
    public CueWindowPlan Declare(DeclareContext source)
    {
        return new CueWindowPlan(
            source.Parameters.GetNumber("ahead"),
            source.Parameters.GetNumber("tail"),
            source.Parameters.GetNumber("floor"),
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

    public void Evaluate(in TextFrame frame, CueWindowPlan d, TextOutput output)
    {
        foreach (var token in frame.Presentations.TokensInBinding)
        {
            if (token.Performance.TimeRange is not { } t || token.Performance.ProgressSource == ProgressSource.Line ||
                frame.Text.Get(token.WithRuby)?.CanTransformIndependently != true) continue;
            double w = Weight(t,frame.TimeUs,d.Ahead,d.Tail);
            double floor = .01*d.Floor;
            output.MultiplyOpacity(token.WithRuby, floor + w*(1-floor));
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, CueWindowPlan d, VisualOutput output)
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

            double left=double.MaxValue, right=double.MinValue;
            foreach (var token in scene.Tokens)
            {
                if (token.WithRuby.BindingId != id || token.BaseGeometry.IsClipped ||
                    !src.TokenIds.Contains(token.WithRuby.TokenId)) continue;
                var note = frame.Content.GetToken(token.WithRuby.TokenId);
                if (note.TimeRange is not { } t) continue;
                double w = Weight(t,now,d.Ahead,d.Tail);
                if (w < .002) continue;
                var rect = token.BaseGeometry.ProjectBounds(token.BaseGeometry.AdvanceBounds);
                left = Math.Min(left, rect.Right - w*rect.Width);
                right = Math.Max(right, rect.Left + w*rect.Width);
            }
            if (right-left < .3*h) continue;
            var tint = Tint(c,.97 * S((right-left)/h));
            double r = Math.Min(.167*h, .205*(right-left));
            Stroke(bars,left,y,left+r,y,.056*h,tint);
            Stroke(bars,left,y,left,y-.112*h,.049*h,tint);
            Stroke(bars,right-r,y,right,y,.056*h,tint);
            Stroke(bars,right,y,right,y-.112*h,.049*h,tint);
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

    private static double Weight(TimeRange t, long now, double ahead, double tail)
        => S((now-t.StartUs+1000*ahead+125000)/220000d)
         * S((t.EndUs-now+1000*tail+125000)/220000d);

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
