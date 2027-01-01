using System;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record Settings(ColorRgba Main, ColorRgba Accent, double Density, double Pad) : PreparedEffect
{
    public Path2 Paper { get; init; } = new Path2Builder()
        .MoveTo(new(.005,.047)).LineTo(new(.14,.027)).LineTo(new(.19,.045)).LineTo(new(.74,.008)).LineTo(new(.80,.028)).LineTo(new(.995,0))
        .LineTo(new(.990,.25)).LineTo(new(1,.31)).LineTo(new(.992,.38)).LineTo(new(.998,.961)).LineTo(new(.58,.981)).LineTo(new(.55,.958))
        .LineTo(new(.09,1)).LineTo(new(.0,.986)).LineTo(new(.009,.42)).LineTo(new(.003,.37)).Close().Build();
    public Path2 Tape { get; init; } = new Path2Builder()
        .MoveTo(new(0,.65)).LineTo(new(.86,0)).LineTo(new(1,.36)).LineTo(new(.13,1)).Close().Build();
}

public sealed class FolioCensor : IPureKaraokeEffect<Settings>, IPureVisualEffect<Settings>
{
    public Settings Declare(DeclareContext source) => new(
        source.Parameters.GetColor("main"),
        source.Parameters.GetColor("accent"),
        source.Parameters.GetNumber("density"),
        source.Parameters.GetNumber("pad"))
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
            // 假名可能向上、向两端探出。纸面与胶带包住整行，厚度仍按正文确定。
            foreach (var family in frame.FinalGeometry.Tokens)
                if (family.WithRuby.BindingId == line.Target.BindingId && family.FamilyGeometry.InkBounds is { } full)
                {
                    y = Math.Min(y,full.Top);
                    l = Math.Min(l,full.Left);
                    r = Math.Max(r,full.Right);
                }
            double m = h*p.Pad;
            Put(output,line.Target,p.Paper,l-m,y-h*.18,r-l+2*m,b-y+h*.34,Tint(p.Main,a*.76));
            Put(output,line.Target,p.Tape,l-m-h*.115,y-h*.265,h*.46,h*.29,Tint(p.Accent,a*.86));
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
