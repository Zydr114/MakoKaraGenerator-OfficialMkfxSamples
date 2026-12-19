using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record Settings(bool Intro,bool Outro,bool Accent,bool Decor,
    double Enter,double Exit,double Delay,int Density,double Strength,double Alpha,
    ColorRgba A,ColorRgba B,SpriteHandle Shine,SpriteHandle Haze,int Strands,double Twist
    ) : PreparedEffect;

public sealed class Silk : IPureVisualEffect<Settings>
{
    const double Tau=2*Math.PI;
    static double Sat(double v)=>Math.Clamp(v,0.0,1.0);
    static double Soft(double v){v=Sat(v);return v*v*(3-2*v);}
    static double Arch(double v)=>Math.Sin(Math.PI*Sat(v));
    static double Frac(double v)=>v-Math.Floor(v);
    static ColorRgba Tint(Settings g,double mix,double alpha){
        double b=Sat(mix),a=1-b;
        return new ColorRgba(Sat(g.A.Red*a+g.B.Red*b),Sat(g.A.Green*a+g.B.Green*b),
            Sat(g.A.Blue*a+g.B.Blue*b),Sat(g.Alpha*alpha*(g.A.Alpha*a+g.B.Alpha*b)));
    }
    static Affine2 At(double x,double y,double w,double h,double angle){
        double a=w*Math.Cos(angle),b=w*Math.Sin(angle),c=-h*Math.Sin(angle),d=h*Math.Cos(angle);
        return new Affine2(a,b,c,d,x-(a+c)*.5,y-(b+d)*.5);
    }
    static readonly OutputId Lines=new("lines"),Motifs=new("motifs"),Specks=new("specks");
    public Settings Declare(DeclareContext src){
        var p=src.Parameters;
        double strength=p.GetEnum("intensity") switch {"quiet"=>.58,"rich"=>1.24,_=>1};
        
        return new Settings(p.GetBoolean("intro"),p.GetBoolean("outro"),p.GetBoolean("accent"),p.GetBoolean("decor"),
            p.GetInteger("enterMs")*1000.0,p.GetInteger("exitMs")*1000.0,p.GetInteger("stagger")*1000.0,
            (int)p.GetInteger("density"),strength,Sat(strength*p.GetNumber("opacity")),p.GetColor("first"),p.GetColor("second"),
            src.Resources.GetSprite("glint","hd"),src.Resources.GetSprite("glow","hd"),(int)p.GetInteger("strands"),p.GetNumber("weave")
            ){VisualOutputs=[new VisualOutputDeclaration(Lines,VisualPrimitiveKind.Segments,OverlayLayer.BehindText),
             new VisualOutputDeclaration(Motifs,VisualPrimitiveKind.Sprites,OverlayLayer.BehindText,VisualResourceKind.SvgAtlas)
            ]};
    }
    // Only treat simultaneous, overlapping text as a replacement. Opposite slots can dissolve independently.
    static bool Reused(ImmutableArray<LineGeometrySample> lines,SourcePresentationIndex index,BindingId owner,long now){
        if(lines.Length<2)return false;
        for(int i=0;i<lines.Length;i++){
            var line=lines[i];if(line.Target.BindingId!=owner)continue;
            var a=line.BaseGeometry;var rect=a.AdvanceBounds;
            var mid=a.MapPoint(rect.Center);
            var l=a.MapPoint(line.ProgressPath.At(0,CursorAnchorMode.AdvanceCenter));
            var r=a.MapPoint(line.ProgressPath.At(1,CursorAnchorMode.AdvanceCenter));
            for(int j=0;j<lines.Length;j++){
                if(i==j)continue;
                var other=lines[j];
                if(index.Get(other.Target.BindingId)?.HideTimeUs is {} h && h<=(index.Get(owner)?.HideTimeUs??now))continue;
                var b=other.BaseGeometry;var m=b.MapPoint(b.AdvanceBounds.Center);
                double height=Math.Max(1,(Math.Abs(a.BaseWorldMatrix.D)*rect.Height+Math.Abs(b.BaseWorldMatrix.D)*b.AdvanceBounds.Height)*.5);
                if(Math.Abs(m.Y-mid.Y)>height*.84)continue;
                var ll=b.MapPoint(other.ProgressPath.At(0,CursorAnchorMode.AdvanceCenter));
                var rr=b.MapPoint(other.ProgressPath.At(1,CursorAnchorMode.AdvanceCenter));
                if(Math.Max(Math.Min(l.X,r.X),Math.Min(ll.X,rr.X))<=Math.Min(Math.Max(l.X,r.X),Math.Max(ll.X,rr.X))+.03*height)return true;
            }
            break;
        }
        return false;
    }
    static double In(FrameToken tok,Settings g,long now,long reveal,int rank){
        if(!g.Intro || tok.Performance.IsCurrent || tok.Performance.IsSung)return 1;
        if(tok.Performance.TimeRange is not {} rng)return 1;
        double budget=rng.StartUs-reveal-145000.0;
        if(budget<95000)return 1;
        double delay=Math.Min(Math.Min(rank,9)*g.Delay,Math.Min(budget*.26,g.Enter*.43));
        double duration=Math.Min(g.Enter,budget-delay);
        return Sat((now-reveal-delay)/Math.Max(1,duration));
    }
    static double Out(Settings g,long now,long hide,int rank){
        double lag=Math.Min(g.Exit*.32,g.Delay*.69*Math.Min(rank,9));
        return Sat((now-hide-lag)/Math.Max(1,g.Exit-lag));
    }
    static double Cue(FrameToken w,Settings g){
        if(!g.Accent || !w.Performance.IsCurrent || w.Performance.Progress is not {} p)return 0;
        return Arch(p)*Soft(((w.Performance.DurationUs??0)-90000)/210000.0);
    }
    
    public void Evaluate(in TextFrame f,Settings g,TextOutput output){
        var loads=f.LineLoads;var words=f.Presentations.TokensInBinding;
        for(int l=0;l<loads.Length;l++){
            var load=loads[l];var id=load.Line.BindingId;
            var info=f.Indexes.Presentations.Get(id);
            long reveal=info?.RevealTimeUs??0,hide=load.HideTimeUs??info?.HideTimeUs??f.TimeUs;
            bool exit=load.Phase==TextLinePhase.ExitReplica;
            if(exit && (!g.Outro || f.TimeUs-hide>=g.Exit || Reused(f.LineGeometry,f.Indexes.Presentations,id,f.TimeUs))){
                // Remove retained replicas as a whole, including ligatures and their effects.
                output.AppendTransform(load.Target,Affine2.Translation(0,-16*f.CanvasSize.Y-4096));
                continue;
            }
            int rank=0;
            for(int i=0;i<words.Length;i++){
                var w=words[i];if(w.BindingId!=id)continue;
                int j=rank++;
                double p=exit?Out(g,f.TimeUs,hide,j):In(w,g,f.TimeUs,reveal,j);
                if(!exit && p>=1)continue;
                for(int z=0;z<f.Geometry.Length;z++){
                    var geom=f.Geometry[z];if(geom.WithRuby!=w.WithRuby)continue;
                    var geo=geom.BaseGeometry;
                    if(!geo.CanTransformIndependently)break;
                    var box=geo.InkBounds??geo.AdvanceBounds;
                    var center=box.Center;
                    double d=exit?Soft(p):1-Soft(p);
                    double offset=box.Height*g.Strength*d;
                    double sx=1,sy=1,dy=0;
                    sx=1+(exit ? .073:-.058)*d*g.Strength;sy=1-.034*d*g.Strength;
                    dy=(exit?-.038:.045)*offset;
                    output.AppendTransform(w.WithRuby,new Affine2(sx,0,0,sy,(1-sx)*center.X,(1-sy)*center.Y+dy));
                    output.MultiplyOpacity(w.WithRuby,Sat(1-d));
                    break;
                }
            }
        }
    }

    public void EvaluateVisuals(in VisualFrame f,Settings g,VisualOutput output){
        if(!g.Decor || g.Density==0 || g.Alpha<=0)return;
        var scene=f.FinalGeometry;var words=scene.Presentations.TokensInBinding;
        var threads=ImmutableArray.CreateBuilder<Segment>();
        var dust=ImmutableArray.CreateBuilder<AtlasSprite>();
        int budget=Math.Min(192,2*g.Density+14);
        for(int l=0;l<scene.Lines.Length;l++){
            var line=scene.Lines[l];var id=line.Target.BindingId;
            var info=f.Indexes.Presentations.Get(id);
            long reveal=info?.RevealTimeUs??0,hide=info?.HideTimeUs??long.MaxValue;
            bool exit=f.TimeUs>=hide;
            if(exit && (!g.Outro || f.TimeUs-hide>=g.Exit || Reused(scene.Lines,f.Indexes.Presentations,id,f.TimeUs)))continue;
            double clock=f.TimeUs/1000000.0;
            int rank=0;
            
            for(int i=0;i<words.Length;i++){
                var w=words[i];if(w.BindingId!=id)continue;
                int j=rank++;
                double p=exit?Out(g,f.TimeUs,hide,j):In(w,g,f.TimeUs,reveal,j);
                double intro=!exit && g.Intro?Arch(p):0;
                double outro=exit?Arch(p):0;
                double accent=exit?0:Cue(w,g);
                double energy=Math.Max(intro,outro);
                if(energy+accent<.0001)continue;
                for(int z=0;z<scene.Tokens.Length;z++){
                    var item=scene.Tokens[z];
                    if(item.WithRuby!=w.WithRuby)continue;
                    var geo=item.BaseGeometry;var box=geo.AdvanceBounds;
                    if(geo.InkBounds is not {} ink || box.Width<=0 || ink.Height<=0)break;
                    var c=geo.MapPoint(ink.Center);
                    var y0=geo.MapPoint(new Point2(ink.Center.X,ink.Top));
                    var y1=geo.MapPoint(new Point2(ink.Center.X,ink.Bottom));
                    var x0=geo.MapPoint(new Point2(box.Left,ink.Center.Y));
                    var x1=geo.MapPoint(new Point2(box.Right,ink.Center.Y));
                    double h=Math.Abs(y1.Y-y0.Y),width=Math.Abs(x1.X-x0.X);
                    if(h<3 || width<2)break;
                    bool ruby=item.Ruby.Length!=0;
                    // Reserve the upper edge for ruby. Anchor to the mapped ink, never the whole screen.
                    double x=c.X,y=c.Y+(ruby ? .048:0)*h;
                    double cx=x+(Sat(w.Performance.Progress??.5)-.5)*width;
                    if(accent>0 && item.ProgressPath is {} path)
                        cx=item.MapPoint(path.At(Sat(w.Performance.Progress??.5),CursorAnchorMode.AdvanceCenter)).X;
                    double power=Sat(energy+.32*accent);
                    double centerX=accent>0?cx:x;
                    double span=accent>0 ? .72*h:width*1.22;
                    double take=exit?1-p:p;
                    double space=span*(.64+.48*Arch(p));
                    int num=accent>0?Math.Min(3,g.Strands):g.Strands;
                    const int cuts=19;
                    if(threads.Count+num*cuts>8500)break;
                    for(int a=0;a<num;a++){
                        double seed=Tau*a/num;
                        double phase=seed+1.36*j+take*3.9;
                        double gain=g.Twist*(.18+.26*energy);
                        Point2 prev=new Point2(0,0);
                        for(int b=0;b<=cuts;b++){
                            double u=b/(double)cuts;
                            double px=centerX+space*(u-.5)+(exit?1:-1)*(1-take)*.18*width;
                            double curve=Math.Sin(phase+u*3.97);
                            double h1=Math.Sin(seed+take*4.8)*.62;
                            double py=y+h*gain*(curve*(.69+.24*Arch(u))+.18*h1);
                            var next=new Point2(px,py);
                            if(b!=0){
                                double bell=Arch((b-.5)/cuts);
                                double w0=Math.Max(.42,h*(.004+.013*bell));
                                threads.Add(new Segment(prev,next,w0,Tint(g,.5+.5*Math.Sin(seed+u*2),power*bell)));
                            }
                            prev=next;
                        }
                    }
                    if(dust.Count<budget){
                        double d0=.32*h;
                        dust.Add(new AtlasSprite(g.Haze,At(centerX,y,.9*span,h*.62,0),Tint(g,.5,.53*power)));
                        int n=Math.Min(budget-dust.Count,(int)Math.Ceiling(g.Density*.08));
                        for(int k=0;k<n;k++){
                            double u=Frac(.393*k+.31*j+take*.84);
                            double q=y+h*.34*Math.Sin(1.36*j+take*3.9+u*3.97);
                            double size=d0*(.32+.68*Arch(u));
                            dust.Add(new AtlasSprite(g.Shine,At(centerX+(u-.5)*space,q,size*1.32,size,0),Tint(g,u,Sat(1.55*power*Arch(u)))));
                        }
                    }
                    break;
                }
            }
        }
        output.DrawSegments(Lines,threads.ToImmutable(),OverlayLayer.BehindText);
        output.DrawAtlasSprites(Motifs,dust.ToImmutable(),OverlayLayer.BehindText);
    }
}
