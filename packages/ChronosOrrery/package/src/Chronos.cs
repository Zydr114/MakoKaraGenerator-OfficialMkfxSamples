using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct Filings(double Phase,double Axis,double Speed,double Radius);
public sealed record Clockwork(
    GraphBindingValue Graph, ImmutableArray<long> Changes, ImmutableArray<Filings> Dust,
    SpriteHandle Dial,SpriteHandle Calendar,SpriteHandle Bezel,SpriteHandle Rose,
    SpriteHandle Orbit,SpriteHandle Needle,SpriteHandle Minute,SpriteHandle Wing,
    SpriteHandle Big,SpriteHandle Medium,SpriteHandle Small,SpriteHandle Rail,
    SpriteHandle Plate,SpriteHandle Jewel,SpriteHandle Star,SpriteHandle Watch,ImageHandle Flare,ImageHandle Speck,
    int Quality,double Size,double Light,double Motion,double Bpm,double Pulse,double Speed):PreparedEffect;

public sealed class Chronos:IPureVisualEffect<Clockwork>
{
    const double Tau=2*Math.PI;
    private static readonly OutputId Wheels=new("wheels"),Hands=new("hands"),Gilt=new("gilt");
    static double Sat(double x)=>Math.Clamp(x,0.0,1.0);
    static double Ease(double x){x=Sat(x);return x*x*(3-2*x);}
    static double Fract(double x)=>x-Math.Floor(x);
    static ColorRgba White(double a)=>new ColorRgba(1,1,1,Sat(a));
    static Affine2 At(double x,double y,double w,double h,double r){
        double a=w*Math.Cos(r),b=w*Math.Sin(r),c=-h*Math.Sin(r),d=h*Math.Cos(r);
        return new Affine2(a,b,c,d,x-(a+c)*.5,y-(b+d)*.5);
    }
    static AtlasSprite Wheel(SpriteHandle h,double x,double y,double d,double angle,double a)
        =>new AtlasSprite(h,At(x,y,d,d,angle),White(a));
    public Clockwork Declare(DeclareContext src){
        var p=src.Parameters;
        int q=p.GetEnum("quality") switch {"balanced"=>0,"cinematic"=>2,_=>1};
        string word=p.GetText("motif");
        var steps=ImmutableArray.CreateBuilder<long>();
        var fallback=ImmutableArray.CreateBuilder<long>();
        // Real vocal events only. One advancement per source line, regardless of repeated syllables.
        var seen=ImmutableHashSet.CreateBuilder<LineId>();
        var events=src.Timeline.Events;
        for(int i=0;i<events.Length;i++){
            var e=events[i];
            if(e is LinePerformanceStarted && fallback.Count<5)fallback.Add(e.TimeUs);
            if(e is TokenStarted start && steps.Count<5 && word.Length!=0 &&
               start.Source.Text.Contains(word,StringComparison.Ordinal) && !seen.Contains(start.LineId)){
                seen.Add(start.LineId);steps.Add(start.TimeUs);
            }
        }
        var changes=steps.Count>1?steps.ToImmutable():fallback.ToImmutable();
        int n=(int)Math.Ceiling((q==0?96:q==1?256:512)*p.GetInteger("density")/100.0);
        var points=ImmutableArray.CreateBuilder<Filings>(n);
        for(int i=0;i<n;i++){
            ulong j=(ulong)i;
            points.Add(new Filings(src.Random.GetUnitDouble("phase",j),src.Random.GetUnitDouble("axis",j),
                src.Random.GetUnitDouble("speed",j),src.Random.GetUnitDouble("radius",j)));
        }
        var args=new ParameterValues([new("glow",new ParameterValue.Number(p.GetNumber("glow"))),
            new("detail",new ParameterValue.Number(q))]);
        var graph=new GraphBindingValue(src.Resources.GetGraph("engrave"),args,GraphUniformValues.Empty,GraphTransformValues.Empty);
        return new Clockwork(graph,changes,points.MoveToImmutable(),
            src.Resources.GetSprite("dial","hd"),src.Resources.GetSprite("calendar","hd"),
            src.Resources.GetSprite("bezel","hd"),src.Resources.GetSprite("rose","hd"),
            src.Resources.GetSprite("orbit","hd"),src.Resources.GetSprite("needle","hd"),
            src.Resources.GetSprite("minute","hd"),src.Resources.GetSprite("leaf","hd"),
            src.Resources.GetSprite("gear24","hd"),src.Resources.GetSprite("gear16","hd"),
            src.Resources.GetSprite("gear12","hd"),src.Resources.GetSprite("rail","hd"),
            src.Resources.GetSprite("plate","hd"),src.Resources.GetSprite("jewel","hd"),src.Resources.GetSprite("north","hd"),
            src.Resources.GetSprite("watch","hd"),src.Resources.GetImage("assets/flare.png"),
            src.Resources.GetImage("assets/streak.png"),q,p.GetNumber("size"),p.GetNumber("strength"),
            p.GetNumber("motion"),p.GetNumber("bpm"),p.GetNumber("pulse"),p.GetNumber("speed"))
        {
            VisualOutputs=[
                new VisualOutputDeclaration(Wheels,VisualPrimitiveKind.Sprites,OverlayLayer.BehindText,VisualResourceKind.SvgAtlas),
                new VisualOutputDeclaration(Hands,VisualPrimitiveKind.Sprites,OverlayLayer.AboveText,VisualResourceKind.SvgAtlas),
                new VisualOutputDeclaration(Gilt,VisualPrimitiveKind.Sprites,OverlayLayer.AboveText)]
        };
    }

    public void Evaluate(in TextFrame f,Clockwork g,TextOutput dst){
        var loads=f.LineLoads;var words=f.Presentations.TokensInBinding;
        for(int j=0;j<loads.Length;j++){
            var load=loads[j];var id=load.Line.BindingId;
            dst.BindGraph(load.Target,g.Graph);
            var info=f.Indexes.Presentations.Get(id);
            double age=(f.TimeUs-(info?.RevealTimeUs??0))/1000000.0;
            double u=load.Phase==TextLinePhase.ExitReplica?load.ExitProgress:0;
            int rank=0;
            for(int i=0;i<words.Length;i++){
                var w=words[i];if(w.BindingId!=id)continue;
                double delay=Math.Min(rank,10)*.014;
                for(int z=0;z<f.Geometry.Length;z++){
                    var item=f.Geometry[z];if(w.WithRuby!=item.WithRuby)continue;
                    var geo=item.BaseGeometry;if(!geo.CanTransformIndependently)break;
                    var box=geo.AdvanceBounds;
                    double turn=1-Ease((age-delay)/.237);
                    double off=Ease((u-.7*delay)/.26);
                    double lift=0;
                    if(w.Performance.IsCurrent && w.Performance.Progress is {} p)
                        lift=Ease(p*4)*Ease((1-p)*3.4);
                    double pivotX=box.Center.X,pivotY=box.Center.Y;
                    double tilt=(turn-off)*1.50*g.Motion;
                    double a=1+.052*lift,b=.038*turn*g.Motion,c=.16*Math.Sin(tilt),d=Math.Cos(tilt)*(1+.058*lift);
                    double y=box.Height*(.47*turn-.79*off-.095*lift)*g.Motion;
                    dst.AppendTransform(w.WithRuby,new Affine2(a,b,c,d,pivotX-a*pivotX-c*pivotY,pivotY+y-b*pivotX-d*pivotY));
                    dst.MultiplyOpacity(w.WithRuby,Sat((1-turn*turn)*(1-off)));
                    break;
                }
                rank++;
            }
        }
    }

    public void EvaluateVisuals(in VisualFrame f,Clockwork g,VisualOutput dst){
        if(g.Light<=0)return;
        var works=ImmutableArray.CreateBuilder<AtlasSprite>();
        var hands=ImmutableArray.CreateBuilder<AtlasSprite>();
        var light=ImmutableArray.CreateBuilder<Sprite>();
        var scene=f.FinalGeometry;
        double t=f.TimeUs/1000000.0;
        double sc=Math.Clamp(f.CanvasSize.Y/720.0,.3,4);
        var sound=f.Audio.GetAt(f.TimeUs).Values;
        double phase=sound is {} sv && sv.BeatPhase is {} b && sv.BeatConfidence>.32?b:Fract(t*g.Bpm/60);
        double beat=g.Pulse*(sound is {} val ? .78*val.Pulse+.22*val.BassLevel:Math.Pow(1-phase,3));
        int count=Math.Min(4,scene.Lines.Length);
        for(int j=0;j<count;j++){
            var line=scene.Lines[j];var id=line.Target.BindingId;
            var src=f.Indexes.Presentations.Get(id);
            double age=(f.TimeUs-(src?.RevealTimeUs??0))/1000000.0;
            double u=src?.HideTimeUs is {} hide?Sat((f.TimeUs-hide)/970000.0):0;
            double fade=Ease(age/.25)*(1-Ease(u*1.36));
            double a=g.Light*fade;
            if(a<.001)continue;
            long stageTime=u>0 && src?.HideTimeUs is {} end?end:f.TimeUs;
            double stage=0;
            for(int n=0;n<g.Changes.Length;n++)stage+=Ease((stageTime-g.Changes[n])/460000.0);
            double wind=Ease(age/.46);
            double reverse=Ease(u*1.27);
            double tick=(t-3.45*u)*g.Speed;
            double gear=tick*.39+1.36*(1-wind)-reverse*1.8;
            double scale=sc*g.Size*(.72+.28*wind)*(1-.80*reverse);
            var path=line.ProgressPath;
            var p0=line.BaseGeometry.MapPoint(path.At(0,CursorAnchorMode.AdvanceCenter));
            var p1=line.BaseGeometry.MapPoint(path.At(1,CursorAnchorMode.AdvanceCenter));
            double width=Math.Sqrt((p1.X-p0.X)*(p1.X-p0.X)+(p1.Y-p0.Y)*(p1.Y-p0.Y));
            double x=(p0.X+p1.X)*.5,y=(p0.Y+p1.Y)*.5-178*sc*reverse;
            double radius=scale*(207+4*stage+2*beat);
            double arm=width*.5*(1-.86*reverse)+83*scale;
            bool ruby=false;
            for(int z=0;z<scene.Tokens.Length;z++){
                var glyph=scene.Tokens[z];
                if(glyph.WithRuby.BindingId==id && glyph.Ruby.Length>0){ruby=true;break;}
            }
            double pad=Math.Max(69*scale,62*sc*(1-.8*reverse)),extra=ruby?56*sc:0;
            double slide=(1-wind)*scale*108;
            double railTop=y-pad-extra-slide, railBottom=y+pad+slide;
            double display=a*(1-.84*Ease(u*4));
            // Stately central movement. The dial is upright once its latch settles.
            works.Add(Wheel(g.Dial,x,y,2*radius,(1-wind)*.77-reverse*1.71,display));
            works.Add(Wheel(g.Rose,x,y,radius*1.32,-tick*.081,display*.74));
            works.Add(Wheel(g.Calendar,x,y,2.30*radius,tick*.065+1.67*(1-wind)-1.52*reverse,display));
            works.Add(Wheel(g.Bezel,x,y,radius*1.52,-tick*.137,display*.89));
            if(g.Quality>0){
                works.Add(Wheel(g.Orbit,x,y,2.46*radius,.029*tick,display*.82));
                for(int k=0;k<12;k++){
                    double ang=k*Tau/12+.029*tick;
                    works.Add(Wheel(k%3==0?g.Star:g.Jewel,x+radius*1.15*Math.Sin(ang),
                        y-radius*1.15*Math.Cos(ang),scale*(k%3==0?34:12),ang,display));
                }
            }
            for(int k=0;k<4;k++){
                double opened=Sat(stage-1-k);if(opened<=0)continue;
                double h=(.16+.53*opened)*Math.Cos(.61*tick+k);
                double r=radius*(2.64+.195*k);
                works.Add(new AtlasSprite(g.Orbit,At(x,y,r,r*Math.Max(.09,Math.Abs(h)),.81*k+.27*tick),White(display*.8*opened)));
                double phi=tick*(.72+k*.19),ax=.47*r*Math.Cos(phi),ay=.47*r*h*Math.Sin(phi),z=.81*k+.27*tick;
                works.Add(Wheel(g.Jewel,x+ax*Math.Cos(z)-ay*Math.Sin(z),y+ay*Math.Cos(z)+ax*Math.Sin(z),22*scale,phi,display*opened));
            }
            for(int side=-1;side<=1;side+=2){
                double endX=x+side*arm;
                for(int sign=-1;sign<=1;sign+=2){
                    double by=sign<0?railTop:railBottom;
                    works.Add(new AtlasSprite(g.Wing,At(endX+side*120*scale,by+sign*23*scale,side*132*scale,-sign*114*scale,0),White(display)));
                }
            }
            // Telescoping top and bottom supports.
            for(int side=-1;side<=1;side+=2){
                for(int sign=-1;sign<=1;sign+=2){
                    double by=sign<0?railTop:railBottom;
                    works.Add(new AtlasSprite(g.Rail,At(x+side*arm*.53,by,side*arm,38*scale,0),White(display*.94)));

                    if(g.Quality>0){
                        for(int k=0;k<4;k++){
                            double cx=x+side*arm*(.17+.166*k);
                            works.Add(Wheel(g.Jewel,cx,by,10*scale,0,display));
                        }
                    }
                }
            }
            double sweep=(u>0?-reverse*Tau:tick*.51),progress=0;
            double hx=x;
            bool active=false;
            if(scene.Playback.IsAvailable){
                var cursors=scene.Playback.Cursors;
                for(int z=0;z<cursors.Length;z++){
                    if(cursors[z].Identity.BindingId!=id)continue;
                    var cur=cursors[z].At(CursorAnchorMode.AdvanceCenter);
                    hx=cur.Position.X;
                    progress=cur.Progress;
                    sweep=Tau*(hx-p0.X)/Math.Max(1,width);
                    active=true;break;
                }
            }
            works.Add(Wheel(g.Minute,x,y,1.44*radius,tick*.172-reverse*4,display));
            works.Add(Wheel(g.Needle,x,y,1.84*radius,sweep-4*reverse,display));
            // Pendulum and the per-token escapements.
            double pend=.33*Math.Sin(tick*Math.PI)*(.85+.15*beat);
            double dxP=Math.Sin(pend)*1.09*radius,dyP=Math.Cos(pend)*1.09*radius;
            works.Add(new AtlasSprite(g.Minute,At(x+dxP*.62,y+dyP*.62,radius*.43,radius,Math.PI-pend),White(display)));
            works.Add(Wheel(g.Watch,x+dxP,y+dyP,56*scale,-gear,display));
            works.Add(Wheel(g.Star,x+dxP,y+dyP,36*scale,gear,display));
            works.Add(new AtlasSprite(g.Plate,At(x,y-extra*.5,arm*1.91,(2*pad+extra)*1.14,0),White(display*.95)));
            // Counter-rotating 24:16:12 trains.
            for(int side=-1;side<=1;side+=2){
                double axleX=x+side*(arm+58*scale*(1-wind));
                works.Add(Wheel(g.Big,axleX,y,141*scale,side*gear,display));
                for(int sign=-1;sign<=1;sign+=2){
                    double mx=axleX+side*76*scale,my=y+sign*74*scale;
                    works.Add(Wheel(g.Medium,mx,my,94*scale,-side*gear*1.5+Math.PI/16,display));
                    works.Add(Wheel(g.Small,mx+side*62*scale,my-sign*37*scale,70.5*scale,side*gear*2,display));
                    if(g.Quality>0)works.Add(Wheel(g.Jewel,mx,my,23*scale,0,display));
                    if(g.Quality>1)works.Add(Wheel(g.Small,mx-side*70*scale,my+sign*27*scale,70.5*scale,side*gear*2,display));
                }
                works.Add(Wheel(g.Watch,axleX,y,87*scale,-side*gear*.5,display));
                works.Add(Wheel(g.Needle,axleX,y,79*scale,side*(tick*2.7+beat*.2),display));
                works.Add(Wheel(g.Jewel,axleX,y,18*scale,0,display));
            }
            var glyphs=scene.Tokens;
            int used=0;
            for(int i=0;i<glyphs.Length && used<24;i++){
                var glyph=glyphs[i];
                if(glyph.WithRuby.BindingId!=id || glyph.BaseGeometry.InkBounds is null)continue;
                var box=glyph.BaseGeometry.AdvanceBounds;
                var mid=glyph.MapPoint(box.Center);
                double tx=x+(mid.X-x)*(1-reverse);
                double ty=railBottom;
                double sz=Math.Clamp(box.Width/sc*.47,18,46)*scale;
                double angle=(used%2==0?1:-1)*gear*2.8;
                double alpha=display*(1-Ease(u*3.7));
                works.Add(Wheel(g.Small,tx,ty,sz,angle,alpha));
                works.Add(Wheel(g.Jewel,tx,ty,sz*.35,0,alpha));
                if(g.Quality>0)works.Add(Wheel(g.Star,tx,railTop,17*scale,angle*.68,alpha));
                used++;
            }
            if(active){
                for(int side=-1;side<=1;side+=2){
                    double gx=x+side*arm;
                    double power=.12+.45*beat;
                    light.Add(new Sprite(g.Flare,At(gx,y,scale*87,scale*68,gear),White(power*a)));
                }
                double sy=railBottom;
                hands.Add(Wheel(g.Watch,hx,sy,46*scale,0,a));
                hands.Add(Wheel(g.Needle,hx,sy,43*scale,progress*Tau,a));
                hands.Add(Wheel(g.Jewel,hx,sy,11*scale,0,a));
                hands.Add(Wheel(g.Star,hx,railTop,35*scale,tick*1.6,a));
                light.Add(new Sprite(g.Flare,At(hx,railTop,(93+31*beat)*scale,64*scale,0),White(a)));
                light.Add(new Sprite(g.Flare,At(hx,sy,164*scale,40*scale,0),White(a*.7)));
            }
            for(int i=j;i<g.Dust.Length;i+=count){
                var d=g.Dust[i];
                double part=Fract(t*(.23+.42*d.Speed)+d.Phase);
                double theta=d.Axis*Tau+part*(.12+d.Radius*.38)-u*1.52;
                double dist=radius*(.78+part*(.68+.53*d.Speed)+.24*d.Radius);
                double px=x+Math.Cos(theta)*dist*1.43,py=y+Math.Sin(theta)*dist*.83;
                double length=scale*(3+5*d.Radius)*(1+2*beat);
                double alpha=Sat(a*Math.Sin(Math.PI*part)*(.54+.46*Math.Cos(t*4+d.Axis*28)));
                if(i%9==0)light.Add(new Sprite(g.Flare,At(px,py,30*scale,30*scale,theta),White(alpha)));
                else light.Add(new Sprite(g.Speck,At(px,py,length,scale*4,theta),new ColorRgba(1,.78,.34,alpha)));
            }
        }
        dst.DrawAtlasSprites(Wheels,works.ToImmutable(),OverlayLayer.BehindText);
        dst.DrawAtlasSprites(Hands,hands.ToImmutable(),OverlayLayer.AboveText);
        dst.DrawSprites(Gilt,light.ToImmutable(),OverlayLayer.AboveText);
    }
}
