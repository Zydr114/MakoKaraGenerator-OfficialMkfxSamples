// 对位游标 · Sightline    Sumi / MIT
using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record CueSightPlan(
    double Size,
    double Upper,
    double Gap,
    ColorRgba Ink,
    double Density,
    VectorHandle Glyph) : PreparedEffect;

public sealed class CueSight : IPureKaraokeEffect<CueSightPlan>, IPureVisualEffect<CueSightPlan>
{
    public CueSightPlan Declare(DeclareContext source)
    {
        return new CueSightPlan(
            source.Parameters.GetNumber("size"),
            source.Parameters.GetNumber("upper"),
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

    public void Evaluate(in TextFrame frame, CueSightPlan d, TextOutput output)
    { }

    public void EvaluateVisuals(in VisualFrame frame, CueSightPlan d, VisualOutput output)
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

            if (!scene.Playback.IsAvailable) continue;
            double top = box.Top;
            foreach (var token in scene.Tokens)
            {
                if (token.WithRuby.BindingId != id) continue;
                foreach (var ruby in token.Ruby)
                {
                    var rt = ruby.Geometry;
                    if (rt.InkBounds is { } area && !rt.IsClipped)
                        top = Math.Min(top, rt.ProjectBounds(area).Top);
                }
            }
            double s = h*d.Size*.01;
            foreach (var track in scene.Playback.Cursors)
            {
                if (track.Identity.BindingId != id) continue;
                var head = track.At(CursorAnchorMode.Baseline);
                double x = head.Position.X;
                if (x < 0 || x > frame.CanvasSize.X || s < 1) continue;
                signs.Add(new(d.Glyph,new(s,0,0,s,x-.5*s,y-.5*s),c));
                double above = top - .14*h;
                if (d.Upper > 0 && above > s)
                    signs.Add(new(d.Glyph,new(.86*s,0,0,-.86*s,x-.43*s,above),Tint(c,d.Upper*.01)));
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
