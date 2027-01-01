using System;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record Settings(double Room, double Spread) : PreparedEffect;

public sealed class VoiceWhiteSpace : IPureKaraokeEffect<Settings>
{
    public Settings Declare(DeclareContext source) => new(
        source.Parameters.GetNumber("room"),
        source.Parameters.GetNumber("spread"));

    public void Evaluate(in TextFrame frame, Settings p, TextOutput output)
    {
        foreach (var load in frame.LineLoads)
        {
            var families = frame.Text.GetFamilies(load.Target);
            if (families.Length < 3) continue;
            var sweep = frame.Sweep.Get(load.Target);
            if (!sweep.IsAvailable || sweep.Progress <= 0 || sweep.Progress >= 1) continue;
            double x = sweep.Position.X;
            foreach (var token in families)
            {
                var g = token.BaseGeometry;
                if (!g.CanTransformIndependently || g.InkBounds is null) continue;
                var box = g.AdvanceBounds;
                double em = box.Height;
                if (em < 1) continue;
                double d = (box.Center.X-x)/em;
                double edge = Math.Min(Math.Abs(box.Center.X-families[0].BaseGeometry.AdvanceBounds.Center.X),
                                       Math.Abs(box.Center.X-families[families.Length-1].BaseGeometry.AdvanceBounds.Center.X))/em;
                double v = Math.Sin(Math.PI*.5*Math.Clamp(d*1.58,-1,1))*(1-S(Math.Abs(d)/p.Spread))*S(edge/1.6);
                double fade = S(8*sweep.Progress)*S(8*(1-sweep.Progress));
                if (Math.Abs(v)>.001) output.AppendTransform(token.WithRuby,Affine2.Translation(em*p.Room*v*fade,0));
            }
        }
    }

    private static double S(double x)
    {
        x = Math.Clamp(x, 0, 1);
        return x * x * (3 - 2 * x);
    }
}
