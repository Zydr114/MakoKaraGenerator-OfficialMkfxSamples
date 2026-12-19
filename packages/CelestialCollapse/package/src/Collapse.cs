using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct Dust(double Angle,double Radius,double Speed,double Id);
public sealed record Galaxy(GraphBindingValue Graph,ImmutableArray<GridWarp> Tides,ImmutableArray<Dust> Dust,
    ImageHandle Disc,ImageHandle Stream,ImageHandle Ring,ImageHandle Flare,ImageHandle Streak,
    double Size,double Light,double Pulse,double Motion,double Bpm,int Level):PreparedEffect;

public sealed class Collapse : IPureVisualEffect<Galaxy>
{
    const double Tau=2*Math.PI;
    private static readonly OutputId Back=new("orbit"),Front=new("flares");
    static double Sat(double x)=>Math.Clamp(x,0.0,1.0);
    static double S(double x){x=Sat(x);return x*x*(3-2*x);}
    static double Fract(double x)=>x-Math.Floor(x);
    static Affine2 Place(double x,double y,double w,double h,double angle){
        double a=w*Math.Cos(angle),b=w*Math.Sin(angle),c=-h*Math.Sin(angle),d=h*Math.Cos(angle);
        return new Affine2(a,b,c,d,x-(a+c)*.5,y-(b+d)*.5);
    }
    static ColorRgba White(double a)=>new ColorRgba(1,1,1,Sat(a));

    public Galaxy Declare(DeclareContext src){
        var p=src.Parameters;
        int quality=p.GetEnum("quality") switch {"balanced"=>0,"cinematic"=>2,_=>1};
        int n=(int)Math.Ceiling((quality==0?360:quality==1?960:1800)*p.GetInteger("density")/100.0);
        var dust=ImmutableArray.CreateBuilder<Dust>(n);
        for(int j=0;j<n;j++){
            ulong i=(ulong)j;
            dust.Add(new Dust(Tau*src.Random.GetUnitDouble("azimuth",i),src.Random.GetUnitDouble("distance",i),
                src.Random.GetUnitDouble("velocity",i),src.Random.GetUnitDouble("mass",i)));
        }
        var vals=new ParameterValues([new("glow",new ParameterValue.Number(p.GetNumber("glow"))),
                                       new("detail",new ParameterValue.Number(quality))]);
        var binding=new GraphBindingValue(src.Resources.GetGraph("plasma"),vals,GraphUniformValues.Empty,GraphTransformValues.Empty);
        // A continuous periodic shear keeps every triangle's orientation and area.
        var tides=ImmutableArray.CreateBuilder<GridWarp>();
        if(quality>0 && p.GetNumber("motion")>0){
            double w=src.CanvasSize.X+560,h=src.CanvasSize.Y+560;
            double amplitude=Math.Min(16,src.CanvasSize.Y*.016)*p.GetNumber("motion");
            var domain=new Rect2(-w,-h,w,h);
            for(int frame=0;frame<32;frame++){
                var points=ImmutableArray.CreateBuilder<Point2>(33*9);
                for(int row=0;row<=8;row++)for(int col=0;col<=32;col++){
                    double x=w*(col/16.0-1),y=h*(row/4.0-1);
                    points.Add(new Point2(x,y+amplitude*Math.Sin(col*1.69+Tau*frame/32)));
                }
                tides.Add(new GridWarp(domain,32,8,points.MoveToImmutable()));
            }
        }
        return new Galaxy(binding,tides.ToImmutable(),dust.MoveToImmutable(),src.Resources.GetImage("assets/disc.png"),
            src.Resources.GetImage("assets/stream.png"),src.Resources.GetImage("assets/ring.png"),
            src.Resources.GetImage("assets/flare.png"),src.Resources.GetImage("assets/streak.png"),
            p.GetNumber("size"),p.GetNumber("strength"),p.GetNumber("pulse"),p.GetNumber("motion"),p.GetNumber("bpm"),quality)
        {
            VisualOutputs=[new VisualOutputDeclaration(Back,VisualPrimitiveKind.Sprites,OverlayLayer.BehindText),
                           new VisualOutputDeclaration(Front,VisualPrimitiveKind.Sprites,OverlayLayer.AboveText)]
        };
    }

    // The same line progress path defines the singularity for both text and decoration.
    static Point2 End(LineGeometrySample line){
        return line.BaseGeometry.MapPoint(line.ProgressPath.At(1,CursorAnchorMode.AdvanceCenter));
    }
    static Point2 Local(Affine2 m,Point2 w,Point2 fallback){
        double k=m.A*m.D-m.B*m.C;
        if(Math.Abs(k)<.000001)return fallback;
        double x=w.X-m.Tx,y=w.Y-m.Ty;
        return new Point2((m.D*x-m.C*y)/k,(m.A*y-m.B*x)/k);
    }
    public void Evaluate(in TextFrame f,Galaxy g,TextOutput dst){
        var loads=f.LineLoads;
        var words=f.Presentations.TokensInBinding;
        double sc=Math.Clamp(f.CanvasSize.Y/720.0,.3,4);
        var audio=f.Audio.GetAt(f.TimeUs).Values;
        double pulse=g.Pulse*(audio is {} av ? .45*av.BassLevel+.55*av.Pulse:Math.Pow(1-Fract(f.TimeUs*g.Bpm/60000000.0),4));
        for(int l=0;l<loads.Length;l++){
            var load=loads[l];var id=load.Line.BindingId;
            var src=f.Indexes.Presentations.Get(id);
            double age=(f.TimeUs-(src?.RevealTimeUs??0))/1000000.0;
            double u=load.Phase==TextLinePhase.ExitReplica?load.ExitProgress:0;
            dst.BindGraph(load.Target,g.Graph);
            Point2 anchor=new Point2(f.CanvasSize.X*.5,f.CanvasSize.Y*.5);
            for(int k=0;k<f.LineGeometry.Length;k++)
                if(f.LineGeometry[k].Target.BindingId==id){anchor=End(f.LineGeometry[k]);break;}
            double drift=S(u*5.5);
            anchor=new Point2(anchor.X,anchor.Y-146*sc*drift);
            for(int i=0;i<words.Length;i++){
                var w=words[i];if(w.BindingId!=id)continue;
                for(int k=0;k<f.Geometry.Length;k++){
                    var item=f.Geometry[k]; if(item.WithRuby!=w.WithRuby)continue;
                    var geo=item.BaseGeometry;
                    if(!geo.CanTransformIndependently)break;
                    var box=geo.AdvanceBounds;var mid=box.Center;
                    double active=w.Performance.IsCurrent && w.Performance.Progress is {} p?Math.Sin(p*Math.PI):0;
                    double enter=1-S((age-.012*(i%7))/.206);
                    if(!g.Tides.IsEmpty && u>0 && u<.55 && k<48){
                        var warp=g.Tides[(int)(Fract(u*1.55)*32)];
                        var dom=warp.Domain;
                        var ext=item.FamilyGeometry.InkBounds??box;
                        if(Math.Min(ext.Left,box.Left)>dom.Left+320 && Math.Max(ext.Right,box.Right)<dom.Right-320
                            && Math.Min(ext.Top,box.Top)>dom.Top+320 && Math.Max(ext.Bottom,box.Bottom)<dom.Bottom-320)
                            dst.SetWarp(w.WithRuby,warp);
                    }
                    double travel=S(u*1.64);
                    double spin=(1.48*travel+.21*enter)*g.Motion;
                    var end=Local(geo.BaseWorldMatrix,anchor,mid);
                    double dx=mid.X-end.X,dy=mid.Y-end.Y;
                    double bx=end.X+(dx*Math.Cos(spin)-dy*Math.Sin(spin))*(1-travel);
                    double by=end.Y+(dx*Math.Sin(spin)*.34+dy*Math.Cos(spin))*(1-travel)-box.Height*drift*(1-travel);
                    double kick=active*(.95+.45*pulse);
                    bx+=enter*box.Width*.52*Math.Cos(3.5*i)*g.Motion;
                    by+=box.Height*(enter*.71*Math.Sin(i*7.4+1.3)*g.Motion-kick*.115);
                    double shear=Math.Sin(travel*Math.PI)*g.Motion;
                    double sx=(1+.12*kick+.45*shear)*(1-.89*travel)*(1-.65*enter);
                    double sy=(1+.13*kick-.35*shear)*(1-.93*travel)*(1+.6*enter*g.Motion);
                    double r=spin*(1.04+travel)+enter*.19*Math.Sin(i*6.9);
                    double a=sx*Math.Cos(r),b=sx*Math.Sin(r),c=-sy*Math.Sin(r),d=sy*Math.Cos(r);
                    dst.AppendTransform(w.WithRuby,new Affine2(a,b,c,d,bx-a*mid.X-c*mid.Y,by-b*mid.X-d*mid.Y));
                    dst.MultiplyOpacity(w.WithRuby,Sat((1-enter)*(1-S(u*1.73))));
                    break;
                }
            }
        }
    }
    public void EvaluateVisuals(in VisualFrame f,Galaxy g,VisualOutput dst){
        if(g.Light<=0)return;
        var bg=ImmutableArray.CreateBuilder<Sprite>();
        var fg=ImmutableArray.CreateBuilder<Sprite>();
        var geo=f.FinalGeometry;var lines=geo.Lines;
        double t=f.TimeUs/1000000.0,sc=Math.Clamp(f.CanvasSize.Y/720.0,.3,4);
        var sound=f.Audio.GetAt(f.TimeUs).Values;
        double phase=sound is {} s && s.BeatPhase is {} b && s.BeatConfidence>.28?b:Fract(t*g.Bpm/60);
        double beat=g.Pulse*(sound is {} v ? .6*v.Pulse+.4*v.BassLevel:Math.Pow(1-phase,3));
        int count=Math.Min(6,lines.Length);
        for(int j=0;j<count;j++){
            var line=lines[j];var id=line.Target.BindingId;
            var info=f.Indexes.Presentations.Get(id);
            double age=(f.TimeUs-(info?.RevealTimeUs??0))/1000000.0;
            double u=info?.HideTimeUs is {} hide?Sat((f.TimeUs-hide)/1350000.0):0;
            double reveal=S(age/.32),collapse=S(u*1.32);
            double opacity=g.Light*S(age/.19)*(1-S((u-.62)/.38));
            if(opacity<.001)continue;
            var path=line.ProgressPath;
            var cent=line.BaseGeometry.MapPoint(path.At(.5,CursorAnchorMode.AdvanceCenter));
            var head=End(line);bool playing=false;
            if(geo.Playback.IsAvailable)
                for(int z=0;z<geo.Playback.Cursors.Length;z++){
                    var cur=geo.Playback.Cursors[z];
                    if(cur.Identity.BindingId!=id)continue;
                    head=cur.At(CursorAnchorMode.AdvanceCenter).Position;playing=true;break;
                }
            if(u<=0 && !playing)head=cent;
            double x=head.X,y=head.Y-146*sc*S(u*5.5);
            double tilt=-.28+.12*Math.Sin(t*1.4)+u*1.7;
            double radius=(104+11*beat+6*Math.Sin(t*2.45))*sc*g.Size*(.54+.46*reveal)*(1-.93*collapse);
            double diskOpacity=opacity*(playing || u>0?1:.46);
            bg.Add(new Sprite(g.Disc,Place(x,y,7.70*radius,4.62*radius,tilt),White(diskOpacity)));
            bg.Add(new Sprite(g.Stream,Place(x,y,3.32*radius,3.32*radius,t*1.47+u*3),
                new ColorRgba(.92,.55,1,.76*diskOpacity)));
            double pulseR=radius*(2.5+2.1*phase);
            bg.Add(new Sprite(g.Ring,Place(x,y,pulseR,pulseR,t*.33),
                new ColorRgba(.99,.71,.94,Sat(diskOpacity*beat*(1-phase)*1.7))));
            for(int k=0;k<=g.Level+1;k++){
                double a=tilt+Math.Sin(t*.72+2.7*k)*.37;
                double span=radius*(5.25+1.29*k);
                double height=span*(.32+.1*Math.Sin(t*.8+k*2));
                bg.Add(new Sprite(g.Ring,Place(x,y,span,height,a),new ColorRgba(.72,.60,1,.52*diskOpacity)));
                double arg=t*(1.8-.28*k)+1.9*k+u*4;
                double dx=span*.426*Math.Cos(arg),dy=height*.426*Math.Sin(arg);
                double px=x+Math.Cos(a)*dx-Math.Sin(a)*dy,py=y+Math.Cos(a)*dy+Math.Sin(a)*dx;
                double spark=(.28+.32*Math.Pow(.5+.5*Math.Cos(arg),3))*radius;
                bg.Add(new Sprite(g.Flare,Place(px,py,spark,spark,a),White(opacity)));
            }
            if(playing || u>0){
                double burst=1.9*Math.Exp(-Math.Pow((u-.55)*12,2));
                double w=sc*(84+beat*32+235*burst);
                fg.Add(new Sprite(g.Flare,Place(x,y,w,w*.64,tilt*.4),White(opacity)));
                fg.Add(new Sprite(g.Flare,Place(x,y,w*2.55,w*.13,tilt*.25),White(opacity*.81)));
            }
            // A strided split keeps the cap per instance, even with overlapping exit replicas.
            for(int i=j;i<g.Dust.Length;i+=count){
                var dust=g.Dust[i];double r=dust.Radius;
                double a=dust.Angle+t*(.22+dust.Speed*1.8)/(r+.52)+4.7*collapse;
                double reach=(1.09+2.7*r*r+1.4*(1-reveal))*(1+beat*r*.34);
                double dx=radius*reach*Math.Cos(a),dy=radius*reach*Math.Sin(a)*(.16+.51*dust.Speed);
                double theta=tilt+.18*Math.Sin(i*17.3);
                double px=x+dx*Math.Cos(theta)-dy*Math.Sin(theta);
                double py=y+dx*Math.Sin(theta)+dy*Math.Cos(theta);
                double width=sc*(1.9+4.5*dust.Id),length=width*(1.5+3.9*beat+5*collapse+1.8*(1-r));
                double lum=Sat(opacity*(.48+.52*Math.Sin(a*3+i*3.1))*(.74+dust.Id));
                var tint=dust.Speed>.51?new ColorRgba(1,.65,.29,lum):new ColorRgba(.61,.69,1,lum);
                double ang=theta+Math.Atan2((.16+.51*dust.Speed)*Math.Cos(a),-Math.Sin(a));
                if(i%23==0)bg.Add(new Sprite(g.Flare,Place(px,py,width*6,width*6,ang),White(lum)));
                else bg.Add(new Sprite(g.Streak,Place(px,py,length,width,ang),tint));
            }
        }
        dst.DrawSprites(Back,bg.ToImmutable(),OverlayLayer.BehindText);
        dst.DrawSprites(Front,fg.ToImmutable(),OverlayLayer.AboveText);
    }
}
