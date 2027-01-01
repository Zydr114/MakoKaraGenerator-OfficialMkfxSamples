// 主行提灯 · On Air    Sumi / MIT
using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record CueLanternPlan(
    double Standby,
    double Ahead,
    double Size,
    double Gap,
    ColorRgba Ink,
    double Density,
    VectorHandle Glyph) : PreparedEffect;

public sealed class CueLantern : IPureKaraokeEffect<CueLanternPlan>, IPureVisualEffect<CueLanternPlan>
{
    public CueLanternPlan Declare(DeclareContext source)
    {
        return new CueLanternPlan(
            source.Parameters.GetNumber("standby"),
            source.Parameters.GetNumber("ahead"),
            source.Parameters.GetNumber("size"),
            source.Parameters.GetNumber("gap"),
            source.Parameters.GetColor("ink"),
            source.Parameters.GetNumber("density"),
            source.Resources.GetVector("mark"))
        {
            VisualOutputs =
            [
                new(new("wick"), VisualPrimitiveKind.Dots, OverlayLayer.BehindText),
                new(new("signs"), VisualPrimitiveKind.Paths, OverlayLayer.BehindText, VisualResourceKind.SvgVector)
            ]
        };
    }

    public void Evaluate(in TextFrame frame, CueLanternPlan d, TextOutput output)
    {
        foreach (var token in frame.Presentations.TokensInBinding)
        {
            var line = frame.Content.GetLine(token.LineId);
            if (line.TimeRange is not { } t || frame.Text.Get(token.WithRuby)?.CanTransformIndependently != true) continue;
            double on = S((frame.TimeUs-t.StartUs+d.Ahead*1000)/(d.Ahead*1000));
            output.MultiplyOpacity(token.WithRuby, d.Standby*.01+(1-d.Standby*.01)*on);
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, CueLanternPlan d, VisualOutput output)
    {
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
            // 靠左时在首字下方绘制，避免在边缘切掉灯牌。
            double h = Math.Min(frame.CanvasSize.Y * .195, box.Height);
            double y = box.Bottom + h * d.Gap * .01;
            var c = Tint(d.Ink, alpha);

            double start = S((now-span.StartUs+1000*d.Ahead)/(d.Ahead*1000));
            double q = Math.Clamp((now-span.StartUs)/(double)span.DurationUs,0,1);
            double size = h * d.Size * .01;
            double x = box.Left - h * .14 - size;
            double top = box.Center.Y - size * .5;
            if (x < size*.15)
            {
                x = box.Left;
                top = y - size*.38;
            }
            double slide = h*.068*(1-start);
            signs.Add(new(d.Glyph,new(size,0,0,size,x-slide,top),Tint(c,.29+.71*start)));
            // SDK 按输出 ID 排序。wick 置于 signs 之后，让灯心保持可见。
            double r = size * .168 * Math.Sqrt(1-q) * start;
            DotAt(dots,x+.42*size-slide,top+.50*size,r,Tint(c,start));
        }
        if (dots.Count > 0) output.DrawDots(new("wick"), dots.ToImmutable(), OverlayLayer.BehindText);
        if (signs.Count > 0) output.DrawPaths(new("signs"), signs.ToImmutable(), OverlayLayer.BehindText);
    }

    private static double S(double u)
    {
        u = Math.Clamp(u, 0, 1);
        return u * u * (3 - 2 * u);
    }

    private static ColorRgba Tint(ColorRgba c, double a)
        => c.WithAlpha(Math.Clamp(c.Alpha * a, 0, 1));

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
