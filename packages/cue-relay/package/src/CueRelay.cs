// 双行交棒 · Relay    Sumi / MIT
using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record CueRelayPlan(
    double Handoff,
    double Standby,
    double Gap,
    ColorRgba Ink,
    double Density) : PreparedEffect;

public sealed class CueRelay : IPureKaraokeEffect<CueRelayPlan>, IPureVisualEffect<CueRelayPlan>
{
    public CueRelayPlan Declare(DeclareContext source)
    {
        return new CueRelayPlan(
            source.Parameters.GetNumber("handoff"),
            source.Parameters.GetNumber("standby"),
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

    public void Evaluate(in TextFrame frame, CueRelayPlan d, TextOutput output)
    { }

    public void EvaluateVisuals(in VisualFrame frame, CueRelayPlan d, VisualOutput output)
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

            double entry = (now - span.StartUs) / (1000 * d.Handoff);
            double exit = (span.EndUs - now) / (1000 * d.Handoff);
            double left = box.Left + .09*h;
            double right = box.Right - .09*h;
            double on = S((entry + .75) * 1.8);
            double leave = S(1 - exit);
            double keep = on * d.Standby * .01 * (1 - leave);
            double rise = 1 - S(entry * 2.6);
            // 两端以相反的权重衔接，换行时避免画穿整个画面的移动线。
            for (int j = 0; j < 3; j++)
            {
                double speed = S((entry + .83 - j*.15) * 2.25);
                double pass = S((1.1 - exit - j*.14)*2.7);
                double a = speed * rise;
                double b = pass * S((exit - .22 + j*.14)*2.45);
                double x0 = left + (.222*j + .095*(1 - speed))*h;
                double x1 = right - (.222*(2-j) + .08*(1-pass))*h;
                double dh = h*(.071 + j*.019);
                Stroke(bars, x0-.034*h,y+dh,x0+.034*h,y-dh,h*.091,Tint(c,Math.Max(j==0 ? keep : 0,a)));
                Stroke(bars, x1-.034*h,y+dh,x1+.034*h,y-dh,h*.091,Tint(c,b));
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
