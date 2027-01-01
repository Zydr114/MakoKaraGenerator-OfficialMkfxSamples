using System;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record Settings(ColorRgba Main, ColorRgba Accent, double Density, double Depth, double Height) : PreparedEffect
{
    public Path2 Paper { get; init; } = new Path2Builder()
        .MoveTo(new(0,0)).LineTo(new(1,0)).LineTo(new(1,1)).LineTo(new(0,1)).Close().Build();
}

public sealed class FolioDuplex : IPureKaraokeEffect<Settings>, IPureVisualEffect<Settings>
{
    public Settings Declare(DeclareContext source) => new(
        source.Parameters.GetColor("main"),
        source.Parameters.GetColor("accent"),
        source.Parameters.GetNumber("density"),
        source.Parameters.GetNumber("depth"),
        source.Parameters.GetNumber("height"))
    {
        VisualOutputs = [ new(new("ink"), VisualPrimitiveKind.DynamicPath, VisualLayer.BehindText, 8192) ]
    };

    public void Evaluate(in TextFrame frame, Settings p, TextOutput output)
    {

    }

    public void EvaluateVisuals(in VisualFrame frame, Settings p, VisualOutput output)
    {
        int budget = 8;
        foreach (var line in frame.FinalGeometry.Lines)
        {
            if (budget <= 0) break;
            var g = line.BaseGeometry;
            if (g.IsClipped || g.InkBounds is not { } ink || ink.Width < 2 || ink.Height < 2) continue;
            double w = ink.Width, h = ink.Height;
            double l = ink.Left, r = ink.Right, y = ink.Top, b = ink.Bottom;
            var slot = frame.Indexes.Presentations.Get(line.Target.BindingId);
            var source = frame.Content.GetLine(line.Target.LineId);
            var span = source.TimeRange;
            double u = span is { } s && s.DurationUs > 0
                ? Math.Clamp((frame.TimeUs-s.StartUs)/(double)s.DurationUs,0,1) : 0;
            double reveal = S((frame.TimeUs-(slot?.RevealTimeUs ?? 0L))/215000.0);
            double a = p.Density * reveal;
            if (slot?.HideTimeUs is { } end) a *= S((end-frame.TimeUs)/145000.0);
            if (a<.003) continue;
            budget--;
            double d = h*p.Depth*(.42+.58*reveal);
            double t = h*p.Height;
            Put(output,line.Target,p.Paper,l-.14*h+d,b+.10*h-t+d,w+.28*h,t,Tint(p.Accent,a));
            Put(output,line.Target,p.Paper,l-.14*h,b+.10*h-t,w+.28*h,t,Tint(p.Main,a));
        }
    }

    private static double S(double x)
    {
        x = Math.Clamp(x, 0, 1);
        return x * x * (3 - 2 * x);
    }
    private static ColorRgba Tint(ColorRgba c, double a) =>
        new(c.Red,c.Green,c.Blue,c.Alpha*Math.Clamp(a,0,1));
    private static void Put(VisualOutput target, LineTarget line, Path2 path, double x, double y, double width, double height, ColorRgba color)
    {
        if (Math.Abs(width)<.05 || Math.Abs(height)<.05 || color.Alpha<.002) return;
        target.DrawAttachedPath(new("ink"), line,
            path.Transform(new Affine2(width,0,0,height,x,y)),color,GlyphAnchor.Layout);
    }
}
