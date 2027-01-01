using System;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record Settings(double Scale, double Gap) : PreparedEffect;

public sealed class VoiceRubyLens : IPureKaraokeEffect<Settings>
{
    public Settings Declare(DeclareContext source) => new(
        source.Parameters.GetNumber("scale"),
        source.Parameters.GetNumber("gap"));

    public void Evaluate(in TextFrame frame, Settings p, TextOutput output)
    {
        foreach (var unit in frame.Text.Select().RubyOnly().WithInk().IndependentOnly().InVisualOrder())
        {
            var g = unit.Geometry;
            var box = g.AdvanceBounds;
            if (box.Width < 1 || box.Height < 1 || unit.OwnerTokens.Length != 1) continue;
            var sweep = frame.Sweep.Get(unit.Target);
            if (!sweep.IsAvailable || sweep.InGap) continue;
            double u = sweep.ProjectTo(box);
            if (u <= 0 || u >= 1) continue;
            double e = S(u/.31)*S((1-u)/.39);
            var pivot = new Point2(box.Center.X,box.Bottom);
            var lens = Affine2.ScaleAt(1+(p.Scale-1)*e,pivot);
            output.AppendTransform(unit.Target, Affine2.Translation(0,-e*box.Height*p.Gap).Compose(lens));
        }
    }

    private static double S(double x)
    {
        x = Math.Clamp(x, 0, 1);
        return x * x * (3 - 2 * x);
    }
}
