using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct Seed(double X,double Y,double R,double T);
public sealed record PrismData(
    ImmutableArray<GraphBindingValue> Glass, ImmutableArray<GraphBindingValue> Opal,
    ImmutableArray<Seed> Seeds, SpriteHandle Shard, SpriteHandle Star, SpriteHandle Lens,
    int Count, int Cap, double Lift, double Motion) : PreparedEffect;

public sealed class Prism : IPureVisualEffect<PrismData>
{
    private static readonly OutputId Jewels=new("jewels");
    private const int Steps=64;
    private static double Sat(double x)=>Math.Clamp(x,0.0,1.0);
    private static double Ease(double x)=>x*x*(3-2*x);

    private static ImmutableArray<GraphBindingValue> Build(DeclareContext src, bool glass, int level)
    {
        var table=ImmutableArray.CreateBuilder<GraphBindingValue>(2*Steps+1);
        var graph=src.Resources.GetGraph(glass?"refract":"opal");
        for(int i=-Steps;i<=Steps;i++)
        {
            var values=ImmutableDictionary.CreateBuilder<string,ParameterValue>(StringComparer.Ordinal);
            values.Add("phase",new ParameterValue.Number((double)i/Steps));
            values.Add("qualityLevel",new ParameterValue.Number(level));
            values.Add("motion",new ParameterValue.Number(src.Parameters.GetNumber("motion")));
            values.Add("fire",new ParameterValue.Number(src.Parameters.GetNumber("fire")));
            values.Add("halo",new ParameterValue.Number(src.Parameters.GetNumber("halo")));
            if(glass) values.Add("bend",new ParameterValue.Number(src.Parameters.GetNumber("bend")));
            table.Add(new GraphBindingValue(graph,new ParameterValues(values.ToImmutable()),GraphUniformValues.Empty,GraphTransformValues.Empty));
        }
        return table.MoveToImmutable();
    }

    public PrismData Declare(DeclareContext src)
    {
        int level=src.Parameters.GetEnum("quality") switch { "balanced"=>0, "cinematic"=>2, _=>1 };
        int d=(int)src.Parameters.GetInteger("density");
        int cap=d==0?0:(int)Math.Ceiling((level==0?128:level==1?256:384)*d/100.0);
        var seeds=ImmutableArray.CreateBuilder<Seed>(cap);
        for(int i=0;i<cap;i++)
        {
            ulong j=(ulong)i;
            seeds.Add(new Seed(src.Random.GetUnitDouble("x",j),src.Random.GetUnitDouble("y",j),
                src.Random.GetUnitDouble("r",j),src.Random.GetUnitDouble("t",j)));
        }
        return new PrismData(Build(src,true,level),Build(src,false,level),seeds.MoveToImmutable(),
            src.Resources.GetSprite("shard","hd"),src.Resources.GetSprite("star","hd"),src.Resources.GetSprite("lens","hd"),
            (cap+3)/4,cap,src.Parameters.GetNumber("lift"),src.Parameters.GetNumber("motion"))
        {
            VisualOutputs=[new VisualOutputDeclaration(Jewels,VisualPrimitiveKind.Sprites,OverlayLayer.AboveText,VisualResourceKind.SvgAtlas)]
        };
    }

    public void Evaluate(in TextFrame frame,PrismData data,TextOutput output)
    {
        var tokens=frame.Presentations.TokensInBinding;
        var geoms=frame.Geometry;
        var loads=frame.LineLoads;
        var table=frame.OutputMode==OutputMode.Transparent?data.Opal:data.Glass;
        for(int l=0;l<loads.Length;l++)
        {
            var load=loads[l];
            var pres=frame.Indexes.Presentations.Get(load.Line.BindingId);
            double age=(frame.TimeUs-(pres?.RevealTimeUs??0L))/1000000.0;
            bool leaving=load.Phase==TextLinePhase.ExitReplica;
            double phase=leaving?load.ExitProgress:Sat(age/.215)-1;
            output.BindGraph(load.Target,table[Steps+(int)Math.Round(Steps*phase)]);
            for(int i=0;i<tokens.Length;i++)
            {
                var tok=tokens[i];
                if(tok.BindingId!=load.Line.BindingId)continue;
                for(int j=0;j<geoms.Length;j++)
                {
                    if(geoms[j].WithRuby!=tok.WithRuby)continue;
                    var geo=geoms[j].BaseGeometry;
                    if(!geo.CanTransformIndependently)break;
                    var box=geo.AdvanceBounds;
                    var c=box.Center;
                    double h=box.Height;
                    double local=tok.Performance.IsCurrent && tok.Performance.Progress is {} progress?Math.Sin(Math.PI*progress):0;
                    double enter=1-Ease(Sat((age-.018*(i%8))/.31));
                    double fall=leaving?Ease(Sat(phase*2.25)):0;
                    double drift=(j%2==0?1:-1)*fall;
                    double angle=.10*enter+.16*drift*data.Motion;
                    double sx=(1-.56*enter)*(1+local*.075);
                    double sy=1+.08*enter+.055*local;
                    double a=sx*Math.Cos(angle),b=sx*Math.Sin(angle),u=-sy*Math.Sin(angle),v=sy*Math.Cos(angle);
                    double dy=h*(.31*enter-local*data.Lift-fall*(.91+.13*(j%3))*(.65+.45*data.Motion));
                    output.AppendTransform(tok.WithRuby,new Affine2(a,b,u,v,c.X-a*c.X-u*c.Y+.18*h*drift*data.Motion,c.Y-b*c.X-v*c.Y+dy));
                    if(leaving)output.MultiplyOpacity(tok.WithRuby,1-Ease(Sat(phase*1.88)));
                    break;
                }
            }
        }
    }

    private static Affine2 At(double x,double y,double w,double h,double angle)
    {
        double a=Math.Cos(angle)*w,b=Math.Sin(angle)*w,c=-Math.Sin(angle)*h,d=Math.Cos(angle)*h;
        return new Affine2(a,b,c,d,x-.5*(a+c),y-.5*(b+d));
    }

    public void EvaluateVisuals(in VisualFrame frame,PrismData data,VisualOutput output)
    {
        var batch=ImmutableArray.CreateBuilder<AtlasSprite>();
        var g=frame.FinalGeometry;
        double scale=Math.Clamp(frame.CanvasSize.Y/720.0,.35,4);
        double t=frame.TimeUs/1000000.0;
        var song=frame.Audio.GetAt(frame.TimeUs);
        double beat=song.Values is {} val?val.Pulse:.5+.5*Math.Cos(4*Math.PI*t);
        int taken=0;
        // The playhead is a separate two-sprite ornament, even with density zero.
        if(g.Playback.IsAvailable)
        {
            var heads=g.Playback.Cursors;
            for(int j=0;j<Math.Min(8,heads.Length);j++)
            {
                var cur=heads[j].At(CursorAnchorMode.AdvanceCenter);
                var pos=cur.Position;
                double x=pos.X,y=pos.Y+scale*5*Math.Sin(t*6);
                double r=(24+4*beat)*scale;
                batch.Add(new AtlasSprite(data.Lens,At(x,y,r,r,.1*Math.Cos(t*4)),new ColorRgba(1,1,1,.94)));
                batch.Add(new AtlasSprite(data.Star,At(x-.32*r,y-.34*r,2.15*r,1.50*r,.13),new ColorRgba(1,1,1,.97)));
                if(data.Cap==0)continue;
                for(int i=0;i<data.Count && taken<data.Cap;i++)
                {
                    var s=data.Seeds[(i+17*j)%data.Cap];
                    double p=t*(.82+s.T)+s.X;
                    p-=Math.Floor(p);
                    double dx=scale*((s.Y-.71)*112*p-78*p);
                    double dy=scale*((s.R-.5)*235*Math.Sqrt(p)-22*p+40*p*p);
                    double size=scale*(i%4==0?32:5+11*s.Y)*(.61+.39*Math.Sin(Math.PI*p));
                    batch.Add(new AtlasSprite(i%4==0?data.Star:data.Shard,At(x+dx,y+dy,size*.78,size,s.T+3*p),
                        new ColorRgba(1,.86+.14*s.Y,.72+.28*s.R,Sat(Math.Sin(Math.PI*p)*.91))));
                    taken++;
                }
            }
        }
        // A small, staggered glint sets off the cut at the top of the active glyph.
        var tokens=g.Presentations.TokensInBinding;
        for(int i=0;i<tokens.Length && taken<data.Cap;i++)
        {
            var tok=tokens[i];
            if(!tok.Performance.IsCurrent || tok.Performance.Progress is not {} p)continue;
            for(int j=0;j<g.Tokens.Length;j++)
            {
                var item=g.Tokens[j];
                if(item.WithRuby!=tok.WithRuby || item.BaseGeometry.InkBounds is not {} ink)continue;
                var at=item.MapPoint(new Point2(ink.Left+ink.Width*(.22+.56*p),ink.Top+.06*ink.Height));
                double flare=Sat(Math.Sin(Math.PI*p));
                double len=scale*(9+43*flare);
                batch.Add(new AtlasSprite(data.Star,At(at.X,at.Y,1.5*len,len,.16+.35*p),new ColorRgba(.88,1,1,flare)));
                taken++;
                break;
            }
        }
        // Each crystal's position is reconstructed from the binding's actual hide time.
        for(int j=0;j<g.Tokens.Length && taken<data.Cap;j++)
        {
            var geo=g.Tokens[j];
            var pres=frame.Indexes.Presentations.Get(geo.WithRuby.BindingId);
            if(pres?.HideTimeUs is not {} hide || frame.TimeUs<hide)continue;
            double u=Sat((frame.TimeUs-hide)/850000.0);
            if(u>=1)continue;
            var box=geo.BaseGeometry.AdvanceBounds;
            var c=geo.BaseGeometry.MapPoint(box.Center);
            for(int i=0;i<(data.Count+1)/2 && taken<data.Cap;i++)
            {
                var s=data.Seeds[(i+13*j)%data.Cap];
                double age=Sat((u-.12*s.Y)/.88);
                double fade=Sat(Math.Sin(Math.PI*Math.Sqrt(age))*(1-age)*1.25);
                if(fade<.01)continue;
                double x=c.X+scale*(s.X-.5)*(75+220*age*data.Motion);
                double y=c.Y+scale*((s.Y-.5)*(88+175*age)-60*age+230*age*age)*data.Motion;
                double size=scale*(8+19*s.T)*(1-.62*age);
                bool glint=i%6==0;
                if(glint)size*=1.7;
                batch.Add(new AtlasSprite(glint?data.Star:data.Shard,
                    At(x,y,size*(glint?1:.24+.47*Math.Abs(Math.Cos(s.R*8+age*5))),size,s.X*5+age*(s.T-.5)*10),
                    new ColorRgba(1,.85+.15*s.R,.92,fade)));
                taken++;
            }
        }
        output.DrawAtlasSprites(Jewels,batch.ToImmutable(),OverlayLayer.AboveText);
    }
}
