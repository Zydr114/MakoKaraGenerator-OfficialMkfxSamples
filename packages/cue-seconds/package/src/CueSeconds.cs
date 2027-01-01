// 句尾秒签 · Seconds Left    Sumi / MIT
using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record CueSecondsPlan(
    double Height,
    double Waiting,
    double Gap,
    ColorRgba Ink,
    double Density) : PreparedEffect;

public sealed class CueSeconds : IPureKaraokeEffect<CueSecondsPlan>, IPureVisualEffect<CueSecondsPlan>
{
    public CueSecondsPlan Declare(DeclareContext source)
    {
        return new CueSecondsPlan(
            source.Parameters.GetNumber("height"),
            source.Parameters.GetNumber("waiting"),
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

    public void Evaluate(in TextFrame frame, CueSecondsPlan d, TextOutput output)
    { }

    public void EvaluateVisuals(in VisualFrame frame, CueSecondsPlan d, VisualOutput output)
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

            double dt = Math.Max(0,(span.EndUs-Math.Max(span.StartUs,now))/1_000_000d);
            int left = Math.Min(99,(int)Math.Ceiling(dt));
            if (left == 0) continue;
            double height = d.Height*h*.01;
            double x = box.Right-height*.76;
            double q = Math.Clamp(dt-Math.Ceiling(dt)+1,0,1);
            double a = S((now-span.StartUs+180000)/195000d);
            var tone = Tint(c, a+(1-a)*d.Waiting*.01);
            int digits = left > 9 ? 2 : 1;
            for (int i=0;i<digits;i++)
            {
                int n = i==0 ? left%10 : left/10;
                int mask = n switch { 0=>63,1=>6,2=>91,3=>79,4=>102,5=>109,6=>125,7=>7,8=>127,_=>111 };
                double dx = x - i*height*.89;
                double dy = y-height*.52;
                // 七段数码笔画避开交点，让字角保留一点纸白。
                for (int j=0;j<7;j++)
                {
                    if ((mask & (1<<j)) == 0) continue;
                    double w = height*.133;
                    if (j == 0 || j == 3 || j == 6)
                    {
                        double yy = dy+(j==3 ? 1 : j==6 ? .5 : 0)*height;
                        Stroke(bars,dx+height*.09,yy,dx+height*.53,yy,w,tone);
                    }
                    else
                    {
                        double xx = dx + (j==1 || j==2 ? .62 : 0)*height;
                        double yy = dy + (j==1 || j==5 ? 0 : .5)*height;
                        Stroke(bars,xx,yy+.06*height,xx,yy+.44*height,w,tone);
                    }
                }
            }
            double end = x - (.31 + .89*(digits-1))*height;
            double begin = end-1.37*height;
            Stroke(bars,begin,y,end,y,.10*height,Tint(tone,.58));
            DotAt(dots,begin+(end-begin)*q,y,.145*height,tone);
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
