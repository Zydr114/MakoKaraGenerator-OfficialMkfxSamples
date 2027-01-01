// 起唱四点 · Pickup    Sumi / MIT
using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record CuePickupPlan(
    double Step,
    double Release,
    double Scale,
    double Gap,
    ColorRgba Ink,
    double Density) : PreparedEffect;

public sealed class CuePickup : IPureKaraokeEffect<CuePickupPlan>, IPureVisualEffect<CuePickupPlan>
{
    public CuePickupPlan Declare(DeclareContext source)
    {
        return new CuePickupPlan(
            source.Parameters.GetNumber("step"),
            source.Parameters.GetNumber("release"),
            source.Parameters.GetNumber("scale"),
            source.Parameters.GetNumber("gap"),
            source.Parameters.GetColor("ink"),
            source.Parameters.GetNumber("density"))
        {
            VisualOutputs =
            [
                new(new("points"), VisualPrimitiveKind.Dots, OverlayLayer.BehindText)
            ]
        };
    }

    public void Evaluate(in TextFrame frame, CuePickupPlan d, TextOutput output)
    { }

    public void EvaluateVisuals(in VisualFrame frame, CuePickupPlan d, VisualOutput output)
    {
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

            double dt = (span.StartUs - now) / 1000d;
            if (dt < -d.Release || dt > d.Step * 4 + 90) continue;
            double u = h * d.Scale / 100;
            double x = box.Left + Math.Min(.42 * h, box.Width * .5);
            double fade = S((4 * d.Step + 90 - dt) / 90.0) * S(1 + dt / d.Release);
            // 每次减去一个点的同时，让余下的点向首字中心聚拢。
            double width = 0;
            for (int j = 1; j < 4; j++) width += S((dt - j * d.Step) / (d.Step * .48));
            for (int j = 0; j < 4; j++)
            {
                double life = j == 0 ? 1 : S((dt - j * d.Step) / (d.Step * .36));
                double aim = j == 0 ? S(1 - dt / d.Step) : 0;
                DotAt(dots, x + (j - width * .5) * u * .252,
                    y - .059 * aim * u, u * (.067 + .022 * aim) * (.4 + .6 * life), Tint(c, fade * life));
            }
        }
        if (dots.Count > 0) output.DrawDots(new("points"), dots.ToImmutable(), OverlayLayer.BehindText);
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
