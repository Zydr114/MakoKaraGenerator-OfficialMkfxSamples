using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record Paint(MaterialValue Fill, GlowValue Rim);
public sealed record RetroData(Paint Waiting, Paint Ready, Paint Sung, ShadowValue Shadow, GraphBindingValue Hollow) : PreparedEffect;

public sealed class RetroKaraoke : IPureKaraokeEffect<RetroData>
{
    private static ColorRgba Mix(ColorRgba a, ColorRgba b, double t) => new(
        a.Red + (b.Red-a.Red)*t, a.Green + (b.Green-a.Green)*t,
        a.Blue + (b.Blue-a.Blue)*t, a.Alpha + (b.Alpha-a.Alpha)*t);

    private static Paint Build(ColorRgba color, bool rainbow, int count, double shine, double width)
    {
        var white = new ColorRgba(1,1,1,1);
        var dark = new ColorRgba(0.025,0.01,0.055,1);
        var stops = ImmutableArray.CreateBuilder<GradientStop>();
        for (int i = 0; i < count; i++)
        {
            double y = (i + 0.5) / count;
            ColorRgba tone = color;
            if (rainbow)
            {
                var violet = new ColorRgba(0.52,0.14,0.89,1);
                tone = y < 0.4 ? Mix(new ColorRgba(1,0.96,0.13,1), color, y/0.4)
                    : y < 0.6 ? Mix(color, violet, (y-0.4)/0.2)
                    : Mix(violet, new ColorRgba(0,0.95,1,1), Math.Min(1,(y-0.6)/0.25));
            }
            // Narrow specular ridge followed by a dark seam at each band boundary.
            stops.Add(new GradientStop((double)i/count, Mix(tone,white,shine * (rainbow ? 0.82 : 0.55))));
            stops.Add(new GradientStop((i+0.29)/count, tone));
            stops.Add(new GradientStop((i+0.76)/count, tone));
            stops.Add(new GradientStop((i+1.0)/count, Mix(tone,dark,rainbow ? 0.79 : 0.34)));
        }
        var fill = MaterialValue.Gradient(new GradientValue(stops.ToImmutable(), angleDegrees:90,
            coordinateSpace:GradientCoordinateSpace.Glyph));
        return new Paint(fill, new GlowValue(Mix(color,white,shine*0.64),1,0.45,width));
    }

    public RetroData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        int count = (int)p.GetInteger("bands");
        double shine = p.GetNumber("shine");
        double width = p.GetNumber("width");
        return new(Build(p.GetColor("waiting"),false,5,shine,width),
            Build(p.GetColor("ready"),false,5,shine,width),
            Build(p.GetColor("pink"),true,count,shine,width),
            new ShadowValue(new ColorRgba(0,0,0,1),0.85,65,width,0.6),
            new GraphBindingValue(source.Resources.GetGraph("hollow"),new ParameterValues([]),
                GraphUniformValues.Empty,new GraphTransformValues([new("fit",new GraphTransformValue(
                    Affine2.Identity,new Rect2(0,0,source.CanvasSize.X,source.CanvasSize.Y)))])));
    }

    public void Evaluate(in TextFrame frame, RetroData data, TextOutput output)
    {
        var lines = frame.Presentations.LinesInBinding;
        foreach (var token in frame.Presentations.TokensInBinding)
        {
            var target = token.WithRuby;
            foreach (var geometry in frame.Geometry)
            {
                if (geometry.WithRuby != target || !geometry.BaseGeometry.CanTransformIndependently) continue;
                bool preparing = false;
                foreach (var line in lines)
                {
                    if (line.LineId != token.LineId || line.BindingId != token.BindingId) continue;
                    preparing = line.DisplayPhase == DisplayPhase.Preparing;
                    break;
                }
                var unsung = preparing ? data.Waiting : data.Ready;
                output.SetFill(target,TextState.Unsung,unsung.Fill);
                output.SetFill(target,TextState.Sung,data.Sung.Fill);
                output.SetStrokes(target,TextState.Both,Array.Empty<StrokeValue>());
                output.SetGlow(target,TextState.Unsung,unsung.Rim);
                output.SetGlow(target,TextState.Sung,data.Sung.Rim);
                output.SetShadow(target,TextState.Both,data.Shadow);
                output.SetWipe(target,WipeValue.Hard);
                if (!preparing) output.BindGraph(target,data.Hollow);
                break;
            }
        }
    }
}
