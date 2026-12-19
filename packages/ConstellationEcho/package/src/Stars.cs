using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record Settings(bool Intro,bool Outro,bool Accent,bool Decor,
    double Enter,double Exit,double Delay,int Density,double Strength,double Alpha,
    ColorRgba A,ColorRgba B,SpriteHandle Star,SpriteHandle Glow,int Style,double Radius,double Link,double Beat
    ) : PreparedEffect;

public sealed class Stars : IPureVisualEffect<Settings>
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
        int style=p.GetEnum("orbit") switch {"one"=>1,"two"=>2,"links"=>4,"tail"=>5,_=>3};
        return new Settings(p.GetBoolean("intro"),p.GetBoolean("outro"),p.GetBoolean("accent"),p.GetBoolean("decor"),
            p.GetInteger("enterMs")*1000.0,p.GetInteger("exitMs")*1000.0,p.GetInteger("stagger")*1000.0,
            (int)p.GetInteger("density"),strength,Sat(strength*p.GetNumber("opacity")),p.GetColor("first"),p.GetColor("second"),
            src.Resources.GetSprite("glint","hd"),src.Resources.GetSprite("glow","hd"),style,p.GetNumber("radius"),p.GetNumber("link"),p.GetNumber("beat")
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
    static Point2 Orbit(double x,double y,double a,double rx,double ry,double tilt){
        double u=Math.Cos(a),v=Math.Sin(a);
        return new Point2(x+rx*u,y+ry*(v*Math.Cos(tilt)+u*Math.Sin(tilt)));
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
                    sx=1-.068*d*g.Strength;sy=sx;
                    dy=(exit?.028:-.032)*offset;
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
        var arcs=ImmutableArray.CreateBuilder<Segment>();
        var stars=ImmutableArray.CreateBuilder<AtlasSprite>();
        var sound=f.Audio.GetAt(f.TimeUs).Values;
        double pulse=g.Beat*(sound is {} s?Sat(.8*s.Pulse+.2*s.BassLevel):0);
        int budget=Math.Min(320,36+g.Density*5);
        for(int l=0;l<scene.Lines.Length;l++){
            var line=scene.Lines[l];var id=line.Target.BindingId;
            var info=f.Indexes.Presentations.Get(id);
            long reveal=info?.RevealTimeUs??0,hide=info?.HideTimeUs??long.MaxValue;
            bool exit=f.TimeUs>=hide;
            if(exit && (!g.Outro || f.TimeUs-hide>=g.Exit || Reused(scene.Lines,f.Indexes.Presentations,id,f.TimeUs)))continue;
            double clock=f.TimeUs/1000000.0;
            int rank=0;
            int last=-2;Point2 anchor=new Point2(0,0);double fade=0;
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
                    bool tail=g.Style==5,link=g.Style==4;
                    int count=accent>0 || tail || link?1:g.Style;
                    double power=Sat((Soft(energy*1.44)+accent*.61)*(1+pulse));
                    double center=accent>0?cx:x;
                    double rx=accent>0?.29*h:.62*width*(.62+.38*energy);
                    double ry=h*g.Radius*(.7+.3*energy);
                    double q=accent>0?Sat(w.Performance.Progress??.5):p;
                    double spin=exit?-1:1;
                    for(int a=0;a<count && stars.Count+2<=budget;a++){
                        double tilt=.62*Math.Sin(j*1.31+2.4*a);
                        double angle=Tau*(.157*j+spin*q*(accent>0?.53:.76)+a/(double)count);
                        double mix=Frac(j*.35+.619*a);
                        double size=a==0?.29:.193;
                        double gain=(a==0?1:.78)*power;
                        var point=Orbit(center,y,angle,rx,ry,tilt);
                        double w0=h*size*(.45+.55*gain);
                        stars.Add(new AtlasSprite(g.Glow,At(point.X,point.Y,w0,w0,0),Tint(g,mix,.8*gain)));
                        stars.Add(new AtlasSprite(g.Star,At(point.X,point.Y,w0,w0,0),Tint(g,mix,1.55*gain)));
                        if(link && last==j-1 && Math.Abs(anchor.X-point.X)<2.55*width && Math.Abs(anchor.Y-point.Y)<h)
                            arcs.Add(new Segment(anchor,point,Math.Max(.6,h*.012),Tint(g,mix,g.Link*Math.Min(gain,fade))));
                        anchor=point;last=j;fade=gain;
                        int steps=7+g.Density/5;
                        double trail=tail?3.62:link?.86:1.86;
                        for(int b=1;b<=steps;b++){
                            double u=b/(double)steps;
                            var prev=Orbit(center,y,angle-spin*u*trail,rx,ry,tilt);
                            arcs.Add(new Segment(point,prev,Math.Max(.46,h*(tail?.03:.017)*(1-.85*u)),Tint(g,mix+(1-mix)*u,.89*gain*(1-u*u))));
                            if(tail && b%3==1 && stars.Count<budget){
                                double v=w0*(.53-.4*u);
                                stars.Add(new AtlasSprite(g.Star,At(prev.X,prev.Y,v,v,0),Tint(g,mix+u,gain*(1-u))));
                            }
                            point=prev;
                        }
                    }
                    break;
                }
            }
        }
        output.DrawSegments(Lines,arcs.ToImmutable(),OverlayLayer.BehindText);
        output.DrawAtlasSprites(Motifs,stars.ToImmutable(),OverlayLayer.BehindText);
    }
}
