using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record RecordData(
    SpriteHandle Veil, SpriteHandle Cap, SpriteHandle Halo, SpriteHandle Vinyl,
    ColorRgba Mint, ColorRgba Sun, ColorRgba Base,
    double Panel, double Opacity, double Gain, double Bass, double Beat,
    double Amp, double Scale, double Glow, long History, long Release,
    int Density, int Mode, int Side, bool Hide) : PreparedEffect;

public sealed class Tide : IPureVisualEffect<RecordData>
{
    const double Tau = 2*Math.PI;
    static readonly OutputId Back = new("aBackdrop"), Trace = new("bTrace"), Details = new("cDetails");
    public RecordData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        var a = source.Resources;
        return new RecordData(
            a.GetSprite("veil","main"), a.GetSprite("cap","main"),
            a.GetSprite("halo","main"), a.GetSprite("vinyl","main"),
            p.GetColor("mint"), p.GetColor("sun"), p.GetColor("base"),
            p.GetNumber("panel"), p.GetNumber("opacity"), p.GetNumber("gain"),
            p.GetNumber("bass"), p.GetNumber("beat"), p.GetNumber("amplitude"),
            p.GetNumber("scale"), p.GetNumber("glow"), p.GetInteger("history")*1000,
            p.GetInteger("release")*1000, (int)p.GetInteger("density"),
            p.GetEnum("trace") switch {"tide"=>1,"dots"=>2,_=>0},
            p.GetEnum("position") switch {"right"=>1,"off"=>2,_=>0},
            p.GetEnum("absent")=="hide")
        {
            VisualOutputs = [
                new VisualOutputDeclaration(Back,VisualPrimitiveKind.Sprites,OverlayLayer.BehindText,VisualResourceKind.SvgAtlas),
                new VisualOutputDeclaration(Trace,VisualPrimitiveKind.Segments,OverlayLayer.BehindText),
                new VisualOutputDeclaration(Details,VisualPrimitiveKind.Dots,OverlayLayer.BehindText)]
        };
    }

    // No lyric clock, cursor, material or transform writes. Works on untimed metadata.
    public void Evaluate(in TextFrame f, RecordData g, TextOutput output) { }

    static double Sat(double v) => Math.Clamp(v,0.0,1.0);
    static ColorRgba Paint(ColorRgba c,double opacity)
        => new ColorRgba(c.Red,c.Green,c.Blue,Sat(c.Alpha*opacity));
    static ColorRgba Blend(RecordData g,double mix,double opacity)
    {
        double b=Sat(mix),a=1-b;
        return new ColorRgba(Sat(g.Mint.Red*a+g.Sun.Red*b), Sat(g.Mint.Green*a+g.Sun.Green*b),
            Sat(g.Mint.Blue*a+g.Sun.Blue*b), Sat((g.Mint.Alpha*a+g.Sun.Alpha*b)*opacity*g.Opacity));
    }
    static Affine2 Rect(double x,double y,double w,double h) => new Affine2(w,0,0,h,x,y);
    static Affine2 Spin(double x,double y,double r,double angle)
    {
        double a=r*Math.Cos(angle),b=r*Math.Sin(angle);
        return new Affine2(2*a,2*b,-2*b,2*a,x-a+b,y-a-b);
    }
    static bool Bound(FramePresentations present, BindingId id)
    {
        var visible=present.LinesInBinding;
        for(int i=0;i<visible.Length;i++)if(visible[i].BindingId==id)return true;
        return false;
    }
    static Point2 Polar(double x,double y,double radius,double theta)
        => new Point2(x+radius*Math.Cos(theta),y+radius*Math.Sin(theta));

    // Sample absolute project time. The same frame remains identical after seeking.
    static double Raw(AudioFeatures audio,long t,RecordData g)
    {
        if(t<0 || audio.GetAt(t).Values is not {} v)return 0;
        double env=v.Pulse+(v.BassLevel-v.Pulse)*g.Bass;
        double beat=v.BeatPhase is {} phase ? v.BeatConfidence*Math.Exp(-phase*9) : 0;
        return Sat(g.Gain*env*(1+g.Beat*beat));
    }
    static double Envelope(AudioFeatures audio,long t,RecordData g)
    {
        double now=Raw(audio,t,g);
        if(g.Release==0 || t<=0)return now;
        double early=Raw(audio,t-g.Release/3,g);
        double tail=Raw(audio,t-g.Release,g);
        return Sat(.66*now+.24*early+.1*tail);
    }

    public void EvaluateVisuals(in VisualFrame f,RecordData g,VisualOutput output)
    {
        var scene=f.FinalGeometry;
        var lines=scene.Lines;
        if(lines.Length==0)return;
        double w=f.CanvasSize.X,h=f.CanvasSize.Y;
        // Choose the uppermost bound block, never join unrelated branches or distant rows.
        int root=-1;double first=double.MaxValue;
        for(int i=0;i<lines.Length;i++){
            if(!Bound(scene.Presentations,lines[i].Target.BindingId))continue;
            var geo=lines[i].BaseGeometry;
            if(geo.InkBounds is not {} box)continue;
            var pt=geo.MapPoint(new Point2(box.Left,box.Top));
            if(pt.Y+.04*pt.X<first){root=i;first=pt.Y+.04*pt.X;}
        }
        if(root<0)return;
        double l=w,t=h,r=0,b=0,unit=0;
        for(int pass=0;pass<2;pass++){
            for(int i=0;i<lines.Length;i++){
                if((i==root)!=(pass==0) || lines[i].BranchId!=lines[root].BranchId || !Bound(scene.Presentations,lines[i].Target.BindingId))continue;
                var geo=lines[i].BaseGeometry;
                if(geo.InkBounds is not {} box)continue;
                var lt=geo.MapPoint(new Point2(box.Left,box.Top));
                var rb=geo.MapPoint(new Point2(box.Right,box.Bottom));
                double x0=Math.Min(lt.X,rb.X), x1=Math.Max(lt.X,rb.X);
                double y0=Math.Min(lt.Y,rb.Y), y1=Math.Max(lt.Y,rb.Y);
                double em=y1-y0;
                if(em<2 || x1<=x0)continue;
                if(pass==1 && (y0>b+unit*1.6 || y1<t-unit || x0>r+unit || x1<l-unit))continue;
                l=Math.Min(l,x0);t=Math.Min(t,y0);r=Math.Max(r,x1);b=Math.Max(b,y1);
                unit=Math.Max(unit,em);
            }
        }
        if(unit<3 || r<=l || b<=t || r<0 || l>w || t>h || b<0)return;
        var audio=f.Audio;
        var current=audio.GetAt(f.TimeUs).Values;
        if(g.Hide && current is null)return;
        double power=current is {} ? Envelope(audio,f.TimeUs,g) : 0;
        double bass=current is {} av ? Sat(av.BassLevel*g.Gain) : 0;
        double pulse=current is {} pv ? Sat(pv.Pulse*g.Gain) : 0;
        double phase=power>.001 && current is {} cv && cv.BeatPhase is {} ph && cv.BeatConfidence>.42 ? ph : 0;
        double opacity=g.Opacity;
        var sprites=ImmutableArray.CreateBuilder<AtlasSprite>();
        var seg=ImmutableArray.CreateBuilder<Segment>();
        var dots=ImmutableArray.CreateBuilder<Dot>();
        double space=Math.Min(h-b,t);
        double rail=unit*.41;
        bool inside=space<.45*unit && h-b<rail;
        bool showTrace=g.Density!=0;
        double yLine=inside?b-.17*unit:b+rail;
        double top=Math.Max(0,t-unit*.31);
        double bottom=Math.Min(h,b+unit*(showTrace && !inside?.80:.31));
        if(bottom<=top)return;
        double mid=.5*(top+bottom), bh=bottom-top;
        double radius=Math.Min(bh*.423,unit*.82*g.Scale);
        bool right=g.Side==1 || l<2*radius+.56*unit;
        bool disc=g.Side!=2;
        if(right && w-r<2*radius+.56*unit){
            if(l>2*radius+.56*unit)right=false;
            else disc=false;
        }
        double cx=right?r+radius+.29*unit:l-radius-.29*unit;
        double left=Math.Max(0,disc&&!right?cx-radius-.22*unit:l-unit*.34);
        double end=Math.Min(w,disc&&right?cx+radius+.73*unit:r+.96*unit);
        double cap=Math.Min((end-left)*.28,.29*bh);
        if(end-left<3)return;
        if(g.Panel>0){
            var shade=Paint(g.Base,g.Panel);
            sprites.Add(new AtlasSprite(g.Cap,Rect(left,top,cap,bh),shade));
            sprites.Add(new AtlasSprite(g.Veil,Rect(left+cap-.12,top,end-left-cap+.12,bh),shade));
        }
        // Two soft washes, kept behind the lettering. Brightness is entirely signal driven.
        if(g.Glow>0 && power>0 && opacity>0){
            double length=r-l;
            double wide=.82*length;
            double near=right && disc?r-.55*wide:l-.45*wide;
            sprites.Add(new AtlasSprite(g.Halo,Rect(near,top,wide,bh),Blend(g,.02,g.Glow*(.12*bass+.32*power))));
            double focus=l+(.3+.38*power)*length;
            sprites.Add(new AtlasSprite(g.Halo,Rect(focus-.31*length,top,.62*length,bh),Blend(g,1,g.Glow*pulse*pulse*.3)));
        }
        if(disc && opacity>0){
            double halo=radius*(1.15+.35*bass);
            if(g.Glow>0)sprites.Add(new AtlasSprite(g.Halo,Spin(cx,mid,halo,0),Blend(g,.05,g.Glow*(.36+.46*bass))));
            double angle=power<=0?0:Tau*(phase*.5+.035*power);
            sprites.Add(new AtlasSprite(g.Vinyl,Spin(cx,mid,radius*.82,angle),Blend(g,.13,.82)));
            double ring=radius*(.89+.08*bass);
            const int ticks=40;
            for(int k=0;k<ticks;k++){
                double a=Tau*k/ticks-Math.PI*.5;
                double strength=Sat(power*ticks-k);
                double inner=ring-.067*radius;
                double outer=ring+strength*(k%5==0?.106:.046)*radius;
                seg.Add(new Segment(Polar(cx,mid,inner,a),Polar(cx,mid,outer,a),Math.Max(.67,.083*radius),
                    Blend(g,.06+.94*Math.Pow(k/(double)ticks,3),.22+.74*strength)));
            }
            var hub=new Point2(cx,mid);
            dots.Add(new Dot(hub,radius*(.27+.058*pulse),Blend(g,.98,.99)));
            dots.Add(new Dot(hub,radius*.094,Paint(g.Base,.95*opacity)));
            dots.Add(new Dot(Polar(cx,mid,.724*radius,-Math.PI*.5+Tau*phase),radius*.071,Blend(g,1,.35+.65*power)));
        }
        if(showTrace && opacity>0){
            double length=r-l;
            double amplitude=Math.Min(.278*unit,inside?.14*unit:Math.Max(.1*unit,h-yLine-.4))*g.Amp;
            double alpha=inside?.24:1;
            int count=Math.Max(4,Math.Min(12+g.Density,(int)(length/1.95)));
            double step=length/(count-1);
            double thick=Math.Clamp(step*.52,.67,unit*.113);
            double toward=right && disc?-1:1;
            double start=toward<0?r:l;
            if(g.Glow>0 && power>0){
                double haloWidth=length*(.3+.24*power);
                var patch=Rect(start+(toward*.15*length)-haloWidth*.5,yLine-.61*unit,haloWidth,1.02*unit);
                sprites.Add(new AtlasSprite(g.Halo,patch,Blend(g,.06,alpha*g.Glow*power*.76)));
            }
            Point2 prevUp=new Point2(0,0),prevDown=new Point2(0,0);
            for(int i=0;i<count;i++){
                double u=i/(double)(count-1);
                long at=f.TimeUs-(long)(u*g.History);
                double level=current is null ? 0:Envelope(audio,at,g);
                double amount=Sat((level-.035)*1.04);
                double x=start+toward*i*step;
                double dist=amplitude*amount;
                double fade=(1-.65*u*u)*alpha*(.42+.58*level);
                double color=Sat((level-.54)*2.15);
                Point2 hi=new Point2(x,yLine-dist),lo=new Point2(x,yLine+dist);
                if(g.Mode==0){
                    seg.Add(new Segment(new Point2(x,hi.Y-.45),new Point2(x,lo.Y+.45),thick,Blend(g,color,fade)));
                }else if(g.Mode==1){
                    if(i>0){
                        double width=Math.Max(.83,unit*.044);
                        seg.Add(new Segment(prevUp,hi,width,Blend(g,color,fade)));
                        seg.Add(new Segment(prevDown,lo,width*.81,Blend(g,.25+.75*color,fade*.71)));
                    }
                    prevUp=hi;prevDown=lo;
                }else{
                    int n=(int)Math.Round(2*amount);
                    double dot=Math.Min(.054*unit,step*.32);
                    for(int m=-n;m<=n;m++)
                        dots.Add(new Dot(new Point2(x,yLine+m*amplitude*.5),dot,Blend(g,color,fade)));
                }
            }
        }
        output.DrawAtlasSprites(Back,sprites.ToImmutable(),OverlayLayer.BehindText);
        output.DrawSegments(Trace,seg.ToImmutable(),OverlayLayer.BehindText);
        output.DrawDots(Details,dots.ToImmutable(),OverlayLayer.BehindText);
    }
}
