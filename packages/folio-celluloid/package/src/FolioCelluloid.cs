using System;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record Settings(ColorRgba Main, ColorRgba Accent, double Density, double Pitch) : PreparedEffect
{
    public Path2 Paper { get; init; } = new Path2Builder()
        .MoveTo(new(0,0)).LineTo(new(1,0)).LineTo(new(1,1)).LineTo(new(0,1)).Close().Build();
    public Path2 Slot { get; init; } = new Path2Builder()
        .MoveTo(new(.08,0)).LineTo(new(.92,0)).QuadTo(new(1,0),new(1,.18)).LineTo(new(1,.82)).QuadTo(new(1,1),new(.92,1))
        .LineTo(new(.08,1)).QuadTo(new(0,1),new(0,.82)).LineTo(new(0,.18)).QuadTo(new(0,0),new(.08,0)).Close().Build();
}

public sealed class FolioCelluloid : IPureKaraokeEffect<Settings>, IPureVisualEffect<Settings>
{
    public Settings Declare(DeclareContext source) => new(
        source.Parameters.GetColor("main"),
        source.Parameters.GetColor("accent"),
        source.Parameters.GetNumber("density"),
        source.Parameters.GetNumber("pitch"))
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
            // 行的 BaseGeometry 不含注音，先合并排版坐标系中的字族墨迹。
            foreach (var family in frame.FinalGeometry.Tokens)
                if (family.WithRuby.BindingId == line.Target.BindingId && family.FamilyGeometry.InkBounds is { } full)
                    y = Math.Min(y, full.Top);
            double x = l-h*.20, width=w+.40*h;
            int count = Math.Clamp((int)(width/(p.Pitch*h)),4,28);
            double step=width/count;
            Put(output,line.Target,p.Paper,x,y-.255*h,width,b-y+h*.51,Tint(p.Main,a*.70));
            for(int j=0;j<count;j++)
            {
                double m = x + step*(j+.24);
                Put(output,line.Target,p.Slot,m,y-.19*h,step*.52,h*.073,new ColorRgba(1,1,1,a*.34));
                double hit = S(1-Math.Abs(j-u*(count-1)));
                Put(output,line.Target,p.Slot,m,b+.13*h,step*.52,h*.073,
                    new ColorRgba(1+(p.Accent.Red-1)*hit,1+(p.Accent.Green-1)*hit,1+(p.Accent.Blue-1)*hit,a*(.34+.66*hit)*p.Accent.Alpha));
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
