using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record Settings(bool Intro,bool Outro,bool Accent,bool Decor,
    double Enter,double Exit,double Delay,int Density,double Strength,double Alpha,
    ColorRgba A,ColorRgba B,ImmutableArray<GraphBindingValue> Reveal,ImmutableArray<GraphBindingValue> Erase,int Mode
    ) : PreparedEffect;

public sealed class Ink : IPureVisualEffect<Settings>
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
        int mode=p.GetEnum("direction") switch {"vertical"=>1,"center"=>2,"bloom"=>3,_=>0};
        return new Settings(p.GetBoolean("intro"),p.GetBoolean("outro"),p.GetBoolean("accent"),p.GetBoolean("decor"),
            p.GetInteger("enterMs")*1000.0,p.GetInteger("exitMs")*1000.0,p.GetInteger("stagger")*1000.0,
            (int)p.GetInteger("density"),strength,Sat(strength*p.GetNumber("opacity")),p.GetColor("first"),p.GetColor("second"),
            Table(src,mode,0),Table(src,mode,1),mode
            ){VisualOutputs=[new VisualOutputDeclaration(Specks,VisualPrimitiveKind.Dots,OverlayLayer.BehindText)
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
    const int Steps=480;
    static ImmutableArray<GraphBindingValue> Table(DeclareContext src,int mode,int erase){
        var graph=src.Resources.GetGraph("wash");
        var rows=ImmutableArray.CreateBuilder<GraphBindingValue>(Steps+1);
        var fit=new GraphTransformValues([new("fit",new GraphTransformValue(Affine2.Identity,new Rect2(0,0,src.CanvasSize.X,src.CanvasSize.Y)))]);
        var grain=new ParameterValue.Number(src.Parameters.GetNumber("rough"));
        var thread=new ParameterValue.Number(src.Parameters.GetNumber("fiber"));
        var reverse=new ParameterValue.Number(erase);
        var rule=new ParameterValue.Number(mode);
        for(int i=0;i<=Steps;i++){
            var args=new ParameterValues([new("front",new ParameterValue.Number(i*1.5/Steps-.25)),new("mode",rule),new("reverse",reverse),new("rough",grain),new("fiber",thread)]);
            rows.Add(new GraphBindingValue(graph,args,GraphUniformValues.Empty,fit));
        }
        return rows.MoveToImmutable();
    }
    static int Order(int j,int total,int mode){
        if(mode==2)return Math.Abs(2*j-total+1);
        if(mode==3)return (j*5+3)%Math.Max(1,total);
        return mode==1?j/3:j;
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
            if(!exit && (!g.Intro || f.TimeUs-reveal>=g.Enter*1.43))continue;
            int rank=0,total=0,live=0;
            for(int i=0;i<words.Length;i++)if(words[i].BindingId==id)total++;
            for(int i=0;i<words.Length;i++){
                var w=words[i];if(w.BindingId!=id)continue;
                int j=Order(rank++,total,g.Mode);
                double p=exit?Out(g,f.TimeUs,hide,j):In(w,g,f.TimeUs,reveal,j);
                double a=exit?1-p:p;
                if(a>=1)continue;
                if(a<=0 || live>=10 || g.Strength<.6){
                    output.MultiplyOpacity(w.WithRuby,Soft(a));continue;
                }
                for(int z=0;z<f.Geometry.Length;z++){
                    var item=f.Geometry[z];if(item.WithRuby!=w.WithRuby)continue;
                    var geo=item.FamilyGeometry;var box=geo.InkBounds??geo.AdvanceBounds;
                    if(!geo.CanTransformIndependently)break;
                    var lo=geo.MapPoint(new Point2(box.Left,box.Top));
                    var hi=geo.MapPoint(new Point2(box.Right,box.Bottom));
                    double front=p;
                    if(g.Mode<2){
                        bool vertical=g.Mode==1;
                        double start=vertical?lo.Y/f.CanvasSize.Y:lo.X/f.CanvasSize.X;
                        double end=vertical?hi.Y/f.CanvasSize.Y:hi.X/f.CanvasSize.X;
                        double rim=.027+.18*Math.Abs(end-start);
                        front=Math.Min(start,end)-rim+(Math.Abs(end-start)+rim*2)*p;
                    }
                    int idx=(int)Math.Round(Sat((front+.25)/1.5)*Steps);
                    output.BindGraph(w.WithRuby,(exit?g.Erase:g.Reveal)[idx]);
                    output.MultiplyOpacity(w.WithRuby,Soft(a*5));
                    live++;
                    break;
                }
            }
        }
    }

    public void EvaluateVisuals(in VisualFrame f,Settings g,VisualOutput output){
        if(!g.Decor || g.Density==0 || g.Alpha<=0)return;
        var scene=f.FinalGeometry;var words=scene.Presentations.TokensInBinding;
        var drops=ImmutableArray.CreateBuilder<Dot>();
        int budget=Math.Min(300,10+4*g.Density);
        for(int l=0;l<scene.Lines.Length;l++){
            var line=scene.Lines[l];var id=line.Target.BindingId;
            var info=f.Indexes.Presentations.Get(id);
            long reveal=info?.RevealTimeUs??0,hide=info?.HideTimeUs??long.MaxValue;
            bool exit=f.TimeUs>=hide;
            if(exit && (!g.Outro || f.TimeUs-hide>=g.Exit || Reused(scene.Lines,f.Indexes.Presentations,id,f.TimeUs)))continue;
            double clock=f.TimeUs/1000000.0;
            int rank=0;
            int total=0;
            for(int i=0;i<words.Length;i++)if(words[i].BindingId==id)total++;
            for(int i=0;i<words.Length;i++){
                var w=words[i];if(w.BindingId!=id)continue;
                int j=Order(rank++,total,g.Mode);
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
                    int count=accent>0?2:2+g.Density/5;
                    for(int a=0;a<count && drops.Count<budget;a++){
                        double m=Frac(.687*j+.387*a+.2);
                        double v=Frac(.312*j+.754*a+.71);
                        double speed=(1-p)*.12*Math.Cos(m*Tau);
                        double px=g.Mode==0?p-.5+speed:.95*(m-.5);
                        double py=g.Mode==1?p-.5+speed:.94*(v-.5);
                        double r=h*(.009+.045*m*m)*(1-.44*p);
                        var pt=new Point2(accent>0?cx+px*h*.45:x+px*width,y+h*Math.Clamp(py,-.47,.47));
                        drops.Add(new Dot(pt,r,Tint(g,m>.84?1:0,energy+accent*.53)));
                    }
                    break;
                }
            }
        }
        output.DrawDots(Specks,drops.ToImmutable(),OverlayLayer.BehindText);
    }
}
