using System;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record Settings(ColorRgba Pen, double Size, double Mix) : PreparedEffect
{
    // 64 个不可变笔迹在声明阶段一次建好，帧内只挑选和缩放。
    public System.Collections.Immutable.ImmutableArray<Path2> Strokes { get; init; } = MakeStrokes();

    private static System.Collections.Immutable.ImmutableArray<Path2> MakeStrokes()
    {
        var list = System.Collections.Immutable.ImmutableArray.CreateBuilder<Path2>(64);
        var path = new Path2Builder().MoveTo(new(21,-49))
            .CubicTo(new(-58,-57),new(-74,34),new(-12,48))
            .CubicTo(new(48,62),new(74,-38),new(10,-43)).Build();
        for (int k=1;k<=64;k++)
        {
            double end = k/64.0;
            int steps = Math.Max(3,(int)Math.Ceiling(46*end));
            var ring = new Path2Builder();
            for (int j=0; j<=2*steps+1; j++)
            {
                bool outside = j<=steps;
                double t = end * (outside ? j : 2*steps+1-j)/steps;
                var sample = path.Sample(t);
                double press = (.63 + 1.52 * Math.Sin(Math.PI*t)) * (outside ? 1 : -1);
                var pos = new Point2((sample.Position.X+press*sample.Normal.X),
                                     (sample.Position.Y+press*sample.Normal.Y));
                if (j==0) ring.MoveTo(pos); else ring.LineTo(pos);
            }
            list.Add(ring.Close().Build());
        }
        return list.ToImmutable();
    }
}

public sealed class VoiceProofRing : IPureKaraokeEffect<Settings>, IPureVisualEffect<Settings>
{
    public Settings Declare(DeclareContext source) => new(
        source.Parameters.GetColor("pen"),
        source.Parameters.GetNumber("size"),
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
            if (u <= 0 || u >= 1 || sweep.InGap) continue;
            left--;
            double w = Math.Max(ink.Width,box.Width*.84)*p.Size;
            double a = Math.Max(ink.Height,h*.62)*p.Size;
            // 顺着铅笔中心线取样，两侧的压力先升后降，尾端留缝。
            double end = S(u/.67);
            if (end<.015) continue;
            var ring = p.Strokes[Math.Clamp((int)Math.Round(64*end),1,64)-1];
            output.DrawAttachedPath(new("ink"),unit.Target,ring.Transform(new Affine2(w*.01,0,0,a*.01,0,0)),
                Tint(p.Pen,p.Mix*S(u*6)*S((1-u)*4)),GlyphAnchor.InkCenter);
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
