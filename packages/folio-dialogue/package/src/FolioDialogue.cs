using System;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record Settings(ColorRgba Main, ColorRgba Accent, double Density, double Size) : PreparedEffect
{
    public Path2 Corner { get; init; } = new Path2Builder()
        .MoveTo(new(0,0)).LineTo(new(1,0)).LineTo(new(1,.16)).LineTo(new(.17,.16)).LineTo(new(.17,1.2)).LineTo(new(0,1.2)).Close().Build();
}

public sealed class FolioDialogue : IPureKaraokeEffect<Settings>, IPureVisualEffect<Settings>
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
            // 首尾长注音可越出正文的左右边界。
            foreach (var family in frame.FinalGeometry.Tokens)
                if (family.WithRuby.BindingId == line.Target.BindingId && family.FamilyGeometry.InkBounds is { } full)
                {
                    l = Math.Min(l, full.Left);
                    r = Math.Max(r, full.Right);
                }
            double size = h*p.Size;
            double offset = (.151 + .14*(1-reveal))*h;
            for(int j=0;j<2;j++)
            {
                double v = j==0 ? 1 : -1;
                double x0 = j==0 ? l-offset-.65*size : r+offset+.65*size;
                double y0 = j==0 ? y+.018*h : b+.04*h;
                double rate = S((u-.20)/.60);
                Put(output,line.Target,p.Corner,x0,y0,v*size,v*size,Tint(p.Main,a*.90));
                Put(output,line.Target,p.Corner,x0,y0,v*size,v*size,Tint(p.Accent,a*(j==0?1-rate:rate)));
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
