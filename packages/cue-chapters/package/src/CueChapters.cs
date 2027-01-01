// 连句页码 · Phrase Index    Sumi / MIT
using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record CueChaptersPlan(
    double Rest,
    double Size,
    double Gap,
    ColorRgba Ink,
    double Density,
    ImmutableDictionary<LineId,int> Number,
    ImmutableDictionary<LineId,int> Count,
    VectorHandle Glyph) : PreparedEffect;

public sealed class CueChapters : IPureKaraokeEffect<CueChaptersPlan>, IPureVisualEffect<CueChaptersPlan>
{
    public CueChaptersPlan Declare(DeclareContext source)
    {
        var number = ImmutableDictionary.CreateBuilder<LineId,int>();
        var count = ImmutableDictionary.CreateBuilder<LineId,int>();
        double limit = source.Parameters.GetNumber("rest") * 1000;
        foreach (var branch in source.Content.Branches)
        {
            var ids = branch.LineIds;
            int i = 0;
            while (i < ids.Length)
            {
                int begin = i++;
                while (i < ids.Length &&
                       source.Content.GetLine(ids[i-1]).TimeRange is { } prior &&
                       source.Content.GetLine(ids[i]).TimeRange is { } next &&
                       next.StartUs >= prior.StartUs && next.StartUs-prior.EndUs <= limit) i++;
                for (int k=begin;k<i;k++)
                {
                    number[ids[k]] = k-begin;
                    count[ids[k]] = i-begin;
                }
            }
        }
        return new CueChaptersPlan(
            source.Parameters.GetNumber("rest"),
            source.Parameters.GetNumber("size"),
            source.Parameters.GetNumber("gap"),
            source.Parameters.GetColor("ink"),
            source.Parameters.GetNumber("density"),
            number.ToImmutable(), count.ToImmutable(),
            source.Resources.GetVector("mark"))
        {
            VisualOutputs =
            [
                new(new("bars"), VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
                new(new("signs"), VisualPrimitiveKind.Paths, OverlayLayer.BehindText, VisualResourceKind.SvgVector)
            ]
        };
    }

    public void Evaluate(in TextFrame frame, CueChaptersPlan d, TextOutput output)
    { }

    public void EvaluateVisuals(in VisualFrame frame, CueChaptersPlan d, VisualOutput output)
    {
        var bars = ImmutableArray.CreateBuilder<Segment>();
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

            if (!d.Number.ContainsKey(src.Id)) continue;
            int total = d.Count[src.Id], current = d.Number[src.Id];
            int first = Math.Max(0,Math.Min(current-2,total-6));
            int end = Math.Min(first+6,total);
            double width = Math.Min(h*d.Size*.01, box.Width/((end-first)*1.42));
            if (width < 1) continue;
            double lift = S((now-span.StartUs+280000)/280000d);
            for (int i=first; i<end; i++)
            {
                double x = box.Left + width*(i-first)*1.38;
                bool selected = i==current;
                double height = width*(selected ? .58+.19*lift : .46);
                double bottom = y+.28*width;
                var tint = Tint(c,selected ? .62+.38*lift : i<current ? .32 : .60);
                if (i == total-1)
                    signs.Add(new(d.Glyph,new(width*1.16,0,0,height*1.22,x-width*.08,bottom-height*1.08),tint));
                else
                    Stroke(bars,x,bottom-height*.5,x+width,bottom-height*.5,height,tint);
                if (selected)
                {
                    double u = Math.Clamp((now-span.StartUs)/(double)span.DurationUs,0,1);
                    double yy = bottom + .26*width;
                    Stroke(bars,x,yy,x+width,yy,width*.105,Tint(tint,.41));
                    Stroke(bars,x,yy,x+u*width,yy,width*.136,tint);
                }
            }
        }
        if (bars.Count > 0) output.DrawSegments(new("bars"), bars.ToImmutable(), OverlayLayer.BehindText);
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

    private static ColorRgba Rim(ColorRgba c)
        => new(.09, .105, .17, c.Alpha * .74);
}
