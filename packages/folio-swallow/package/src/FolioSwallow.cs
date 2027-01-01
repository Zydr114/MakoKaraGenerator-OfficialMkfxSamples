using System;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record Settings(ColorRgba Main, ColorRgba Accent, double Density, double Size) : PreparedEffect
{
    public Path2 Bird { get; init; } = new Path2Builder()
        .MoveTo(new(0,.65)).QuadTo(new(.20,-.05),new(.48,.36)).QuadTo(new(.72,-.06),new(1,0))
        .QuadTo(new(.69,.16),new(.53,.71)).LineTo(new(.36,1)).LineTo(new(.42,.63)).QuadTo(new(.19,.13),new(0,.65)).Close().Build();
}

public sealed class FolioSwallow : IPureKaraokeEffect<Settings>, IPureVisualEffect<Settings>
{
    public Settings Declare(DeclareContext source) => new(
        source.Parameters.GetColor("main"),
        source.Parameters.GetColor("accent"),
        source.Parameters.GetNumber("density"),
        source.Parameters.GetNumber("size"))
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
            double d = h*p.Size;
            double v = S(u);
            double x = r+h*.103+d*.14*v;
            double z = y+h*.21-d*.30*v;
            Put(output,line.Target,p.Bird,x-d*.036,z-d*.004,d*1.07,d*.63,new ColorRgba(.10,.17,.22,.82*a*p.Main.Alpha));
            Put(output,line.Target,p.Bird,x,z,d,d*.55,Tint(p.Main,a));
            double q = S((u-.20)/.80);
            Put(output,line.Target,p.Bird,r+.06*h+d*.13*q,y-.21*h-d*.24*q,d*.65,d*.39,Tint(p.Accent,a));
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
