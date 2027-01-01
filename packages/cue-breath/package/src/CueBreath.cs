// 换气逗点 · Breath Signs    Sumi / MIT
using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record CueBreathPlan(
    double Rest,
    double Warn,
    double Gap,
    ColorRgba Ink,
    double Density,
    ImmutableDictionary<TokenId, double> Breaks) : PreparedEffect;

public sealed class CueBreath : IPureKaraokeEffect<CueBreathPlan>, IPureVisualEffect<CueBreathPlan>
{
    public CueBreathPlan Declare(DeclareContext source)
    {
        // 倒序扫描，跨行时保留同一分支的下一个起唱时间。
        var breaks = ImmutableDictionary.CreateBuilder<TokenId, double>();
        var next = new System.Collections.Generic.Dictionary<BranchId, long>();
        var lines = source.Content.Lines;
        for (int j = lines.Length - 1; j >= 0; j--)
        {
            var line = lines[j];
            for (int k = line.TokenIds.Length - 1; k >= 0; k--)
            {
                var id = line.TokenIds[k];
                if (source.Content.GetToken(id).TimeRange is not { } note) continue;
                double rest = next.ContainsKey(line.BranchId)
                    ? Math.Max(0, (next[line.BranchId] - note.EndUs) / 1000d)
                    : 1000;
                if (k == line.TokenIds.Length - 1 || rest >= 50) breaks[id] = rest;
                next[line.BranchId] = note.StartUs;
            }
        }
        return new CueBreathPlan(
            source.Parameters.GetNumber("rest"),
            source.Parameters.GetNumber("warn"),
            source.Parameters.GetNumber("gap"),
            source.Parameters.GetColor("ink"),
            source.Parameters.GetNumber("density"),
            breaks.ToImmutable())
        {
            VisualOutputs =
            [
                new(new("bars"), VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
                new(new("points"), VisualPrimitiveKind.Dots, OverlayLayer.BehindText)
            ]
        };
    }

    public void Evaluate(in TextFrame frame, CueBreathPlan d, TextOutput output)
    { }

    public void EvaluateVisuals(in VisualFrame frame, CueBreathPlan d, VisualOutput output)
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

            for (int j = 0; j < src.TokenIds.Length; j++)
            {
                var key = src.TokenIds[j];
                if (!d.Breaks.ContainsKey(key) || frame.Content.GetToken(key).TimeRange is not { } note) continue;
                double gap = d.Breaks[key];
                bool rest = gap >= d.Rest;
                if (!rest && j < src.TokenIds.Length - 1) continue;
                double t = (note.EndUs - now) / 1000d;
                double enter = S((d.Warn - t) / (d.Warn*.62));
                double a = (.48 + .52 * enter) * S((t + gap + 120) / 170);
                if (a < .01) continue;
                foreach (var token in scene.Tokens)
                {
                    if (token.WithRuby.BindingId != id || token.WithRuby.TokenId != key || token.BaseGeometry.IsClipped) continue;
                    var rect = token.BaseGeometry.ProjectBounds(token.BaseGeometry.AdvanceBounds);
                    double x = rect.Right - .22*h;
                    if (!rest)
                    {
                        Stroke(bars,x-h*(.19+.12*enter),y,x+.035*h,y,.063*h,Tint(c,a));
                        break;
                    }
                    double open = Math.Min(1, gap / 850) * .102 + .081*enter;
                    double l = x-h*(.078+open);
                    Stroke(bars,l-.083*h,y-.096*h,l,y+.087*h,.057*h,Tint(c,a));
                    Stroke(bars,x+.083*h,y-.096*h,x,y+.087*h,.057*h,Tint(c,a));
                    DotAt(dots,x+.083*h,y-.096*h,.056*h,Tint(c,a));
                    break;
                }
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
