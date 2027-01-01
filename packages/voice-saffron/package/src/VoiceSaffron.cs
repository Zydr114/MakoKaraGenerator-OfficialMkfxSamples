using System;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record Settings(ColorRgba Marker, double Height, double Mix) : PreparedEffect
{
    public Path2 Swash { get; init; } = new Path2Builder()
        .MoveTo(new(.07,.1)).LineTo(new(1.038,0)).LineTo(new(.966,.89))
        .LineTo(new(.90,.92)).LineTo(new(.02,1)).LineTo(new(-.03,.96)).Close().Build();
}

public sealed class VoiceSaffron : IPureKaraokeEffect<Settings>, IPureVisualEffect<Settings>
{
    public Settings Declare(DeclareContext source) => new(
        source.Parameters.GetColor("marker"),
        source.Parameters.GetNumber("height"),
        source.Parameters.GetNumber("mix"))
    {
        VisualOutputs = [ new(new("ink"), VisualPrimitiveKind.DynamicPath, VisualLayer.BehindText, 8192) ]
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
            left--;
            if (u<=0) continue;
            double w = box.Width;
            double height = p.Height*h;
            var mark = p.Swash.Transform(new Affine2(w,0,0,height,box.Left,geo.Baseline.Y-height*.37));
            output.DrawSweptPath(new("ink"),mark,Tint(p.Marker,p.Mix),sweep,SweepRegion.Sung,featherPx:1.3);
        }
    }

    private static ColorRgba Tint(ColorRgba c, double a) =>
        new(c.Red,c.Green,c.Blue,c.Alpha*Math.Clamp(a,0,1));
}
