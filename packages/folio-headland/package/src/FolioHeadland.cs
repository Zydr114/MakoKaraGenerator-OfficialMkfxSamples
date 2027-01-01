using System;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record Settings(ColorRgba Main, ColorRgba Accent, double Density, double Height) : PreparedEffect
{
    public Path2 Sun { get; init; } = new Path2Builder()
        .MoveTo(new(.5,0)).CubicTo(new(.78,0),new(1,.22),new(1,.5)).CubicTo(new(1,.78),new(.78,1),new(.5,1))
        .CubicTo(new(.22,1),new(0,.78),new(0,.5)).CubicTo(new(0,.22),new(.22,0),new(.5,0)).Close().Build();
    public Path2 Back { get; init; } = new Path2Builder()
        .MoveTo(new(0,1)).LineTo(new(.09,.68)).LineTo(new(.15,.71)).LineTo(new(.32,.16)).LineTo(new(.34,.23)).LineTo(new(.38,.08))
        .LineTo(new(.46,.44)).LineTo(new(.49,.4)).LineTo(new(.58,.73)).LineTo(new(.69,.53)).LineTo(new(.82,.7)).LineTo(new(1,1)).Close().Build();
    public Path2 Fore { get; init; } = new Path2Builder()
        .MoveTo(new(0,1)).QuadTo(new(.28,.53),new(.44,.86)).QuadTo(new(.55,.92),new(.69,.72)).LineTo(new(.90,.39)).LineTo(new(1,1)).Close().Build();
}

public sealed class FolioHeadland : IPureKaraokeEffect<Settings>, IPureVisualEffect<Settings>
{
    public Settings Declare(DeclareContext source) => new(
        source.Parameters.GetColor("main"),
        source.Parameters.GetColor("accent"),
        source.Parameters.GetNumber("density"),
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
            double d = Math.Min(w*.28,h*p.Height);
            double pos = b+h*.067;
            Put(output,line.Target,p.Sun,l+w*.64,pos+d*(.01+u*.34),d*.71,d*.71,Tint(p.Accent,a));
            Put(output,line.Target,p.Back,l,pos,w,d,Tint(p.Main,a*.63));
            Put(output,line.Target,p.Fore,l,pos,w,d,Tint(p.Main,a));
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
