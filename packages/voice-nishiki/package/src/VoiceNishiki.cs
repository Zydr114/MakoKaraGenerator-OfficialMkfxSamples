using System;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record Settings(ColorRgba Gold, double Weight, double Mix) : PreparedEffect
{
    public Path2 Line { get; init; } = new Path2Builder()
        .MoveTo(new(0,0)).LineTo(new(1,0)).LineTo(new(1,1)).LineTo(new(0,1)).Close().Build();
}

public sealed class VoiceNishiki : IPureKaraokeEffect<Settings>, IPureVisualEffect<Settings>
{
    public Settings Declare(DeclareContext source) => new(
        source.Parameters.GetColor("gold"),
        source.Parameters.GetNumber("weight"),
        source.Parameters.GetNumber("mix"))
    {
        VisualOutputs = [ new(new("ink"), VisualPrimitiveKind.DynamicPath, VisualLayer.AboveText, 8192) ]
    };

    public void Evaluate(in TextFrame frame, Settings p, TextOutput output)
    {

    }

    public void EvaluateVisuals(in VisualFrame frame, Settings p, VisualOutput output)
    {
        int left = 96;
        foreach (var family in frame.FinalGeometry.Tokens)
        foreach (var unit in family.Clusters)
        {
            if (left <= 0) return;
            if (unit.Target.RubyId != null || unit.OwnerTokens.Length != 1) continue;
            var geo = unit.Geometry;
            if (!geo.CanTransformIndependently || geo.InkBounds is not { } ink) continue;
            var box = geo.AdvanceBounds;
            double h = box.Height;
            if (h < 1 || box.Width < 1 || ink.Width < 1 || ink.Height < 1) continue;
            var sweep = frame.Sweep.Get(unit.Target);
            if (!sweep.IsAvailable) continue;
            double u = sweep.ProjectTo(box);
            if (u <= 0 || u >= 1 || sweep.InGap) continue;
            left--;
            double w = h*p.Weight;
            double opacity = p.Mix*S(u*7)*S((1-u)*7);
            var spans = sweep.GetInkSpans(unit);
            for(int i=0; i<Math.Min(12,spans.Length); i++)
            {
                var seg = spans[i];
                double size = Math.Abs(seg.End.Y-seg.Start.Y);
                if (size < .6) continue;
                var line = p.Line.Transform(new Affine2(w,0,0,size,seg.Center.X-w*.5,seg.Center.Y-size*.5));
                output.DrawAttachedPath(new("ink"),unit.Target,line,Tint(p.Gold,opacity),GlyphAnchor.Layout);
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
}
