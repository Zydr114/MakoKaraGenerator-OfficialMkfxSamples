using System;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record Settings(ColorRgba Main, ColorRgba Accent, double Density, double Size) : PreparedEffect
{
    public Path2 Panel { get; init; } = new Path2Builder()
        .MoveTo(new(.26,0)).LineTo(new(1,0)).LineTo(new(.75,1)).LineTo(new(0,1)).Close().Build();
    public Path2 Slash { get; init; } = new Path2Builder()
        .MoveTo(new(.2,0)).LineTo(new(1,0)).LineTo(new(.80,1)).LineTo(new(0,1)).Close().Build();
}

public sealed class FolioClapper : IPureKaraokeEffect<Settings>, IPureVisualEffect<Settings>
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
            double d=Math.Min(h*p.Size,l-h*.13), x=l-h*.10-d;
            if (d<h*.17) continue;
            Put(output,line.Target,p.Panel,x,y+h*.11,d,h*.85,Tint(p.Main,a));
            for(int i=0;i<3;i++)
            {
                double active = S((u*3-i)*2);
                Put(output,line.Target,p.Slash,x+d*(.33-.075*i),y+h*(.18+.245*i),.53*d,.185*h,Tint(p.Accent,a*(.38+.62*active)));
            }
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
