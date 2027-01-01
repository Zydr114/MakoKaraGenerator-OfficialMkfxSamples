// 变速路标 · Change of Pace    Sumi / MIT
using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record CueTempoPlan(
    double Ratio,
    double Ahead,
    ColorRgba Slow,
    double Size,
    double Gap,
    ColorRgba Ink,
    double Density,
    VectorHandle Glyph) : PreparedEffect;

public sealed class CueTempo : IPureKaraokeEffect<CueTempoPlan>, IPureVisualEffect<CueTempoPlan>
{
    public CueTempoPlan Declare(DeclareContext source)
    {
        return new CueTempoPlan(
            source.Parameters.GetNumber("ratio"),
            source.Parameters.GetNumber("ahead"),
            source.Parameters.GetColor("slow"),
            source.Parameters.GetNumber("size"),
            source.Parameters.GetNumber("gap"),
            source.Parameters.GetColor("ink"),
            source.Parameters.GetNumber("density"),
            source.Resources.GetVector("mark"))
        {
            VisualOutputs =
            [
                new(new("signs"), VisualPrimitiveKind.Paths, OverlayLayer.BehindText, VisualResourceKind.SvgVector)
            ]
        };
    }

    public void Evaluate(in TextFrame frame, CueTempoPlan d, TextOutput output)
    { }

    public void EvaluateVisuals(in VisualFrame frame, CueTempoPlan d, VisualOutput output)
    {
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

            for (int j = 1; j < src.TokenIds.Length; j++)
            {
                if (frame.Content.GetToken(src.TokenIds[j-1]).TimeRange is not { } prev ||
                    frame.Content.GetToken(src.TokenIds[j]).TimeRange is not { } next) continue;
                if (prev.DurationUs < 65000 || next.DurationUs < 65000 || next.StartUs - prev.EndUs > 135000) continue;
                double ratio = next.DurationUs / (double)prev.DurationUs;
                if (Math.Max(ratio,1/ratio) < d.Ratio*.01) continue;
                double dt = (next.StartUs-now)/1000d;
                double f = S((d.Ahead-dt)/170) * S((dt+260)/245);
                if (f<.01) continue;
                foreach (var token in scene.Tokens)
                {
                    if (token.WithRuby.BindingId != id || token.WithRuby.TokenId != src.TokenIds[j] || token.BaseGeometry.IsClipped) continue;
                    var rect = token.BaseGeometry.ProjectBounds(token.BaseGeometry.AdvanceBounds);
                    double s = Math.Min(.79*rect.Width,h*d.Size*.01);
                    if (s<2) break;
                    double sign = ratio<1 ? 1 : -1;
                    double go = S(1-dt/390);
                    double x = rect.Center.X + sign * (.214*go-.146)*s;
                    signs.Add(new(d.Glyph,new(s*sign,0,0,s,x-sign*s*.5,y-s*.5),Tint(ratio<1 ? c : Tint(d.Slow,alpha),f)));
                    break;
                }
            }
        }
        if (signs.Count > 0) output.DrawPaths(new("signs"), signs.ToImmutable(), OverlayLayer.BehindText);
    }

    private static double S(double u)
    {
        u = Math.Clamp(u, 0, 1);
        return u * u * (3 - 2 * u);
    }

    private static ColorRgba Tint(ColorRgba c, double a)
        => c.WithAlpha(Math.Clamp(c.Alpha * a, 0, 1));
}
