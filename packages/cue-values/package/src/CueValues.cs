// 音值短谱 · Note Values    Sumi / MIT
using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record CueValuesPlan(
    double Unit,
    double Hint,
    double Gap,
    ColorRgba Ink,
    double Density) : PreparedEffect;

public sealed class CueValues : IPureKaraokeEffect<CueValuesPlan>, IPureVisualEffect<CueValuesPlan>
{
    public CueValuesPlan Declare(DeclareContext source)
    {
        return new CueValuesPlan(
            source.Parameters.GetNumber("unit"),
            source.Parameters.GetNumber("hint"),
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

    public void Evaluate(in TextFrame frame, CueValuesPlan d, TextOutput output)
    { }

    public void EvaluateVisuals(in VisualFrame frame, CueValuesPlan d, VisualOutput output)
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
                if (source.TimeRange is not { } note || note.DurationUs < 30000) continue;
                var rect = token.BaseGeometry.ProjectBounds(token.BaseGeometry.AdvanceBounds);
                double spanX = Math.Min(.79 * rect.Width, h);
                if (spanX < 2) continue;
                double w = spanX * (.15 + .85 * Math.Min(1, note.DurationUs / (1000 * d.Unit)));
                double a = S((note.EndUs + 215000 - now) / 215000d);
                double u = Math.Clamp((now - note.StartUs) / (double)note.DurationUs, 0, 1);
                double left = rect.Center.X - w * .5;
                Stroke(bars,left,y,left + w,y,.055*h,Tint(c,a * d.Hint * .01));
                Stroke(bars,left,y,left + w*u,y,.073*h,Tint(c,a));
                double touch = S((now - note.StartUs) / 55000d) * S((note.EndUs + 75000 - now) / 92000d);
                DotAt(dots,left+w*u,y,h*.061,Tint(c,touch));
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
