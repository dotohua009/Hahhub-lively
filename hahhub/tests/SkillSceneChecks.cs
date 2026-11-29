using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;

// Compile alongside src with /main:SkillSceneChecks. No physical input or display ownership required.
internal static class SkillSceneChecks {
    const int W=1920,H=720;
    static double time;
    static readonly List<object> records=new List<object>();
    static void Require(bool ok,string msg){if(!ok)throw new Exception(msg);}
    static HashSet<int> SilkPixels(SilkColony scene,LayoutKey key,double at){
        time=at;scene.Bounds(W,H);
        var crop=Rectangle.Ceiling(RectangleF.Inflate(key.cap,52,52));
        var pixels=new HashSet<int>();
        using(var image=new Bitmap(crop.Width,crop.Height,PixelFormat.Format32bppPArgb)){
            using(var g=Graphics.FromImage(image)){
                g.SmoothingMode=SmoothingMode.AntiAlias;g.TranslateTransform(-crop.X,-crop.Y);
                scene.DrawSilk(g);
            }
            for(int y=0;y<image.Height;y++)for(int x=0;x<image.Width;x++)
                if(image.GetPixel(x,y).A>16)pixels.Add(y*crop.Width+x);
        }
        return pixels;
    }
    static void CheckWebGrowth(Glass glass){
        var key=glass.data.keys.First(k=>k.code=="KeyA");
        var other=glass.data.keys.First(k=>k.code=="KeyL");
        using(var web=new SilkColony(glass.data,()=>time)){
            time=0;web.Strike(key);
            Require(SilkPixels(web,key,0).Count==0,"web visible on first frame");
            var start=SilkPixels(web,key,130);
            var supports=SilkPixels(web,key,720);
            var middle=SilkPixels(web,key,1700);
            var full=SilkPixels(web,key,6500);
            Require(start.Count>0 && start.Count*3<supports.Count && supports.Count<middle.Count && middle.Count<full.Count*.9,"silk growth stages");
            Require(start.Count(full.Contains)>=start.Count*.94 && middle.Count(full.Contains)>=middle.Count*.94,"new silk must preserve earlier thread paths");
            web.Strike(key);web.Strike(other);
            Require(SilkPixels(web,key,6500).SetEquals(full) && SilkPixels(web,other,6500).Count==0,"new and repeated key timing");
            var neighboring=SilkPixels(web,other,6660);
            Require(neighboring.Count>0 && neighboring.Count<supports.Count && SilkPixels(web,key,6660).SetEquals(full),"independent webs");
            web.Clear();time=0;web.Strike(key);time=45;web.Release(key);
            var tap=SilkPixels(web,key,205);
            Require(tap.Count>0 && tap.Count<supports.Count/2,"tap grew a complete web");
            Require(SilkPixels(web,key,460).IsSubsetOf(tap) && SilkPixels(web,key,900).Count==0,"tap kept weaving after release");
            Console.WriteLine("Silk pixels at 0/130/720/1700/6500 ms: 0/{0}/{1}/{2}/{3}; tap: {4}",start.Count,supports.Count,middle.Count,full.Count,tap.Count);
        }
    }
    // Read the production overlay in board coordinates, including the gaps between caps.
    static PointF PoolShape(GlitterFlow flow,RectangleF tank){
        var world=flow.RenderWorld;
        using(var frame=new Bitmap(world.Width,world.Height)){
            using(var g=Graphics.FromImage(frame))flow.Draw(g,W,H,world.X,world.Y,null,Rectangle.Empty);
            int wet=0;double sumX=0;
            for(int y=0;y<40;y++)for(int x=0;x<100;x++){
                var u=(x+.5f)/100;
                int px=(int)(tank.Left+u*tank.Width)-world.X,py=(int)(tank.Top+(y+.5f)*tank.Height/40)-world.Y;
                if(frame.GetPixel(px,py).A>27){wet++;sumX+=u;}
            }
            Require(frame.GetPixel(0,0).A==0,"liquid outside the keyboard");
            float coverage=wet/4000f;
            Require(Math.Abs(flow.FillFraction-.5)<.001,"conservation of liquid volume");
            Require(coverage>.43 && coverage<.60,"visible pool footprint "+coverage);
            return new PointF((float)(sumX/wet),coverage);
        }
    }
    static void CheckChannelForks(GlitterFlow flow,GlassData board,RectangleF tank){
        // A right-going current must separate before a switch and turn back together
        // behind it. Probe the actual stream field at the four shoulders of each housing.
        var type=typeof(GlitterFlow);var flags=BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance;
        int w=(int)type.GetField("W",flags).GetRawConstantValue(),h=(int)type.GetField("H",flags).GetRawConstantValue();
        var psi=(float[])type.GetField("horizontal",flags).GetValue(flow);
        int forks=0,interior=0;
        foreach(var k in board.keys){
            var b=k.housing;
            if(!tank.Contains(RectangleF.Inflate(b,b.Width*.44f,b.Height*.44f)))continue;
            int correct=0;
            for(int side=-1;side<=1;side+=2)for(int flank=-1;flank<=1;flank+=2){
                float px=b.X+b.Width*(.5f+.42f*side),py=b.Y+b.Height*(.5f+.50f*flank);
                int x=(int)((px-tank.X)*w/tank.Width),y=(int)Math.Round((py-tank.Y)*h/tank.Height);
                int j=y*(w+1)+x;float cross=psi[j]-psi[j+1];
                if(cross*side*flank<-.035f)correct++;
            }
            interior++;if(correct==4)forks++;
        }
        Require(interior>=30&&forks>=interior*.9,"split/rejoin at calibrated switch shoulders "+forks+"/"+interior);
        Console.WriteLine("Split and rejoin in both branches at {0}/{1} interior housings",forks,interior);
    }
    static void CheckGlitterReflection(Glass glass,RectangleF tank){
        using(var scene=new GlitterFlow(glass.data,()=>time))
        using(var source=new Bitmap(W,H,PixelFormat.Format32bppRgb))
        using(var frame=new Bitmap(W,H,PixelFormat.Format32bppPArgb))
        using(var sg=Graphics.FromImage(source))
        using(var g=Graphics.FromImage(frame)){
            time=0;scene.Strike(glass.scans[30]);scene.Bounds(W,H);
            int mid=(int)(tank.X+tank.Width*.5f);
            int[] times={0,16,110};double[] contrast=new double[3];
            for(int pass=0;pass<times.Length;pass++){
                time=times[pass];scene.Bounds(W,H);
                var sample=scene.SampleArea(W,H);
                Require(sample.IsEmpty==(pass==1),"reflection capture cadence");
                sg.Clear(pass==0?Color.Blue:Color.Red);
                sg.FillRectangle(pass==0?Brushes.Red:Brushes.Blue,0,0,mid,H);
                g.Clear(Color.Transparent);
                using(var crop=sample.IsEmpty?null:source.Clone(sample,source.PixelFormat))
                    scene.Draw(g,W,H,0,0,crop,sample);
                int hits=0;double difference=0;
                for(int y=(int)(tank.Top+tank.Height*.77f);y<Math.Min(H,tank.Bottom-5);y+=7)
                for(int x=W/6;x<5*W/6;x+=11){
                    var p=frame.GetPixel(x,y);if(p.A<44)continue;
                    difference+=(x<mid?1:-1)*(p.R-p.B);hits++;
                }
                Require(hits>500,"visible reflected liquid");contrast[pass]=difference/hits;
            }
            Require(contrast[0]>28 && contrast[1]>28 && contrast[2]<-28,"reflected source regions did not move with the input frame: "+string.Join(", ",contrast));
            Console.WriteLine("Reflection colour contrast at 0/16/110 ms: {0:F1}/{1:F1}/{2:F1}",contrast[0],contrast[1],contrast[2]);
        }
    }
    static void CheckGlitter(Glass glass){
        var left=glass.data.keys.First(k=>k.code=="KeyA");
        var right=glass.data.keys.First(k=>k.code=="Enter");
        var tank=glass.data.keys.Select(k=>k.cap).Aggregate(RectangleF.Union);
        using(var flow=new GlitterFlow(glass.data,()=>time)){
            flow.RenderWorld=KeyboardStage.World(glass.data);time=0;
            for(int i=0;i<=150;i++){
                time=i*1000.0/60;
                if(i%10==0)flow.Strike(left);
                if(i%10==4)flow.Release(left);
                if(i==143)flow.Strike(right);
                if(i==145)flow.Release(right);
                flow.Bounds(W,H);
            }
            CheckChannelForks(flow,glass.data,tank);
            var first=PoolShape(flow,tank);
            Require(first.X<.34,"repeated left taps should draw the shared pool left "+first);
            flow.Strike(right);flow.Strike(right);flow.Bounds(W,H);
            Require(Math.Abs(PoolShape(flow,tank).X-first.X)<.005,"direction jumped on right keydown");
            flow.Release(left);
            for(int i=151;i<=370;i++){
                time=i*1000.0/60;
                if(i%10==4)flow.Release(right);
                if(i%10==0)flow.Strike(right);
                flow.Bounds(W,H);
                if(i==195)PoolShape(flow,tank);
            }
            var second=PoolShape(flow,tank);
            Require(second.X>.64,"sustained right activity should carry the pool across the board "+second);
            flow.Release(right);
            time+=3300;Require(flow.Bounds(W,H).IsEmpty&&!flow.Active&&flow.SampleArea(W,H).IsEmpty,"idle liquid requested rendering or capture");
            Console.WriteLine("Shared glitter pool: fill {0:P1}/{1:P1}, centroid X {2:P1}/{3:P1}",first.Y,second.Y,first.X,second.X);
        }
        CheckGlitterReflection(glass,tank);
    }
    static void CheckNavigation(){
        var app=new Application();var studio=new Studio();
        var show=typeof(Studio).GetMethod("ShowEffect",BindingFlags.NonPublic|BindingFlags.Instance);
        foreach(var entry in SkillLibrary.Entries){
            show.Invoke(studio,new object[]{entry.id});
            Require(((RadioButton)studio.window.FindName(entry.tile)).IsChecked==true,entry.title+" selection");
            Require((((StackPanel)studio.window.FindName("FusePanel")).Visibility==Visibility.Visible)==(entry.id==VoxelFuse.Id),"fuse settings visibility");
            Require((((StackPanel)studio.window.FindName("PortalPanel")).Visibility==Visibility.Visible)==(entry.id==SlingPortal.Id),"portal settings visibility");
            Require(((TextBlock)studio.window.FindName("EffectTitle")).Text==UiText.T(entry.title),"page title");
            Require((((CheckBox)studio.window.FindName("Enhanced")).Visibility==Visibility.Visible)==(entry.id==BlackHole.Id||entry.id==InkSplash.Id),"preset visibility");
        }
        studio.window.Close();app.Shutdown();
    }
    static void Backdrop(Graphics g,Glass glass,LayoutKey key,int frame){
        float x=key.x*W,y=key.y*H;
        using(var fill=new LinearGradientBrush(new Rectangle(0,0,W,H),Color.FromArgb(16,27,49),Color.FromArgb(64,84,109),22f))g.FillRectangle(fill,0,0,W,H);
        for(int j=-4;j<=6;j++){
            float left=x-300+j*90+(frame%180)*1.5f;
            using(var pen=new Pen(Color.FromArgb(105,j%2==0?Color.FromArgb(102,195,214):Color.FromArgb(240,144,122)),j%2==0?12:5)){
                g.DrawBezier(pen,left-100,y+180,left+5,y+30,left-38,y-25,left+150,y-185);
            }
        }
        using(var pen=new Pen(Color.FromArgb(48,190,208,227),1))
        using(var font=new Font("Segoe UI",9))
        using(var caption=new SolidBrush(Color.FromArgb(140,211,224,239))){
            foreach(var k in glass.data.keys){
                var c=k.cap;g.DrawRectangle(pen,c.X,c.Y,c.Width,c.Height);
                if(k.code.StartsWith("Key"))g.DrawString(k.code.Substring(3),font,caption,c.X+6,c.Y+4);
            }
        }
    }
    static int Different(Bitmap a,Bitmap b,PointF center){
        int n=0,x=(int)(center.X*W),y=(int)(center.Y*H);
        for(int j=-16;j<16;j+=2)for(int i=-16;i<16;i+=2)if(a.GetPixel(x+i,y+j)!=b.GetPixel(x+i,y+j))n++;
        return n;
    }
    static void CheckPresets(Glass glass){
        var key=glass.scans[33];
        foreach(bool hole in new[]{false,true}){
            using(var first=new Bitmap(W,H))using(var second=new Bitmap(W,H)){
                for(int j=0;j<2;j++){
                    time=0;
                    IKeyEffect effect=hole?(IKeyEffect)new BlackHole(glass.data.pitch,()=>time){enhanced=j==1}:new InkSplash(glass.data,()=>time,new Random(7)){enhanced=j==1};
                    try{
                        effect.Strike(key);time=390;effect.Bounds(W,H);
                        using(var g=Graphics.FromImage(j==0?first:second))effect.Draw(g,W,H,0,0,null,Rectangle.Empty);
                    }finally{effect.Clear();}
                }
                int differences=0,cx=(int)(key.x*W),cy=(int)(key.y*H);
                for(int y=cy-80;y<cy+80;y+=2)for(int x=cx-80;x<cx+80;x+=2)if(first.GetPixel(x,y)!=second.GetPixel(x,y))differences++;
                Require(differences>25,"upgraded preset must render a distinct frame");
            }
        }
    }
    static void CheckPrism(Glass glass){
        var key=glass.scans[33];using(var scene=new Prism(glass.data,()=>time)){
        time=0;scene.Strike(key);time=410;scene.Bounds(W,H);var sample=scene.SampleArea(W,H);
        using(var a=new Bitmap(W,H))using(var b=new Bitmap(W,H))
        using(var crop=new Bitmap(sample.Width+31,sample.Height+17,PixelFormat.Format32bppRgb)){
            using(var c=Graphics.FromImage(crop))c.Clear(Color.Crimson);
            using(var g=Graphics.FromImage(a))scene.Draw(g,W,H,0,0,crop,sample);
            using(var c=Graphics.FromImage(crop))c.Clear(Color.Teal);
            using(var g=Graphics.FromImage(b))scene.Draw(g,W,H,0,0,crop,sample);
            Require(Different(a,b,new PointF(key.x,key.y))>130,"diamond must reflect a changed source frame");
            Require(b.GetPixel(0,0).A==0,"transparent surround");
        }}
    }
    static void CheckChain(Glass glass){
        using(var scene=new VoxelFuse(glass.data,()=>time)){
            time=0;scene.Strike(glass.scans[35]);time=600;scene.Strike(glass.scans[36]);
            time=1190;scene.Bounds(1920,720);Require(scene.BurstCount==0,"fuse timer");
            time=1201;var area=scene.Bounds(1920,720);Require(scene.BurstCount==1&&scene.ChainHits==1,"first wave must arm neighbor early");
            Require(area.Width>6*glass.scans[35].cap.Height && scene.ParticleCount>=390,"wide multilayer emission");
            time=1510;scene.Bounds(1920,720);Require(scene.BurstCount==2,"neighbor must detonate before its own fuse");
        }
    }
    sealed class FakePortalSource : IPortalScreenSource {
        public readonly List<Output> Screens;
        public readonly List<Rectangle> Captured = new List<Rectangle>();
        public FakePortalSource(List<Output> screens) { Screens = screens; }
        public IList<Output> ConnectedScreens() { return Screens; }
        public unsafe bool CaptureExact(Rectangle screenBounds, Rectangle sourceRect, uint* destPixels) {
            Captured.Add(sourceRect);
            var valid = Rectangle.Intersect(screenBounds, sourceRect);
            if (valid.IsEmpty) return false;
            int w = sourceRect.Width, h = sourceRect.Height;
            for (int i = 0, total = w * h; i < total; i++) destPixels[i] = 0;
            // Distinct color per screen so we can verify real 1:1 pixel compositing inside both portals & mirrored wormholes.
            uint color = screenBounds.Y >= 1400 ? 0xffff40a0u : (screenBounds.X < 0 ? 0xff20d050u : 0xff20a0ffu);
            int ox = valid.X - sourceRect.X, oy = valid.Y - sourceRect.Y;
            for (int y = 0; y < valid.Height; y++) {
                int row = (oy + y) * w + ox;
                for (int x = 0; x < valid.Width; x++) destPixels[row + x] = color;
            }
            return true;
        }
        public void Dispose() { }
    }
    static void CheckPortal(Glass glass){
        var key=glass.scans[35];
        using(var portal=new SlingPortal(glass.data,()=>time)){
            time=0;portal.Strike(key);
            time=90;var early=portal.Bounds(W,H);
            Require(portal.Active&&!early.IsEmpty&&portal.SparkCount>0,"portal must draw and emit sparks immediately");
            for(int i=6;i<=72;i++){time=i*1000.0/60;portal.Bounds(W,H);}
            var open=portal.Bounds(W,H);
            float hold1s=portal.LargestPortalRadius;
            for(int i=73;i<=230;i++){time=i*1000.0/60;portal.Bounds(W,H);}
            float hold4s=portal.LargestPortalRadius;
            for(int i=231;i<=420;i++){time=i*1000.0/60;portal.Bounds(W,H);}
            float holdFull=portal.LargestPortalRadius;
            var keyCenter=new PointF(key.stem.X+key.stem.Width*.5f,key.stem.Y+key.stem.Height*.5f);
            float farCorner=(float)Math.Sqrt(Math.Pow(Math.Max(keyCenter.X,W-keyCenter.X),2)+Math.Pow(Math.Max(keyCenter.Y,H-keyCenter.Y),2));
            Require(open.Width>early.Width*1.25&&hold4s>hold1s*1.5f&&holdFull>farCorner,"continuous hold must expand until engulfing the entire keyboard screen: "+hold1s+"->"+hold4s+"->"+holdFull+" (corner "+farCorner+")");
            portal.Release(key);
            for(int i=0;i<20;i++){time+=16.67;portal.Bounds(W,H);}
            Require(portal.LargestPortalRadius<holdFull*0.75f,"releasing key must shrink the portal back down");
            for(int i=0;i<160&&portal.Active;i++){time+=16.67;portal.Bounds(W,H);}
            Require(!portal.Active&&portal.Bounds(W,H).IsEmpty&&portal.SparkCount==0,"portal must collapse and idle after release");

            // Verify ComposeDisc softens exposed bottom cut edges (no hard discontinuity) and removes orange rim tinting.
            unsafe {
                int s=128;
                var rawBuf=new uint[s*s];
                int cutY=84; // Expose a bottom cut edge inside the circle.
                for(int y=0;y<cutY;y++) for(int x=0;x<s;x++) rawBuf[y*s+x]=0xff2090ffu;
                var disc=new ParticleSprite(s,s);
                fixed(uint* p=rawBuf) PortalLens.ComposeDisc(p,s,disc,0xff8a1e);
                int midX=s/2;
                int aInside=(int)(disc.data[(cutY-26)*s+midX]>>24);
                int aNearCut=(int)(disc.data[(cutY-2)*s+midX]>>24);
                int aJustOut=(int)(disc.data[(cutY+2)*s+midX]>>24);
                int aFarOut=(int)(disc.data[(cutY+24)*s+midX]>>24);
                Require(aInside>230&&aNearCut<aInside&&aNearCut>30&&aJustOut>10&&aJustOut<=aNearCut&&aFarOut<aJustOut,"exposed bottom cut edge must feather & blur smoothly across the border: "+aInside+","+aNearCut+","+aJustOut+","+aFarOut);
                // Verify outer accretion band (r ~ 0.85) stays color-pure (no artificial orange tint added to pure blue).
                uint rimPx=disc.data[(s/2)*s+(int)(s*0.91f)];
                int rimA=(int)(rimPx>>24);
                int rimR=(int)((rimPx>>16)&255), rimB=(int)(rimPx&255);
                Require(rimA>200&&rimB>rimR*3,"accretion rim must not add an artificial orange color band between content and sparks");
            }

            // Verify DesktopImeGuard suppresses printable/IME keys only on plain desktop wallpaper focus.
            Require(DesktopImeGuard.ShouldSuppress(true,false,0x41,false),"suppress letter A on desktop wallpaper");
            Require(DesktopImeGuard.ShouldSuppress(true,false,0x20,false),"suppress Space on desktop wallpaper");
            Require(DesktopImeGuard.ShouldSuppress(true,false,0xE5,false),"suppress IME process key on desktop wallpaper");
            Require(!DesktopImeGuard.ShouldSuppress(false,false,0x41,false),"never suppress in normal apps");
            Require(!DesktopImeGuard.ShouldSuppress(true,true,0x41,false),"never suppress while renaming desktop icon");
            Require(!DesktopImeGuard.ShouldSuppress(true,false,0x41,true),"never suppress Ctrl/Alt/Win shortcuts");
            Require(!DesktopImeGuard.ShouldSuppress(true,false,0x0D,false)&&!DesktopImeGuard.ShouldSuppress(true,false,0x74,false)&&!DesktopImeGuard.ShouldSuppress(true,false,0x2E,false),"keep Enter, F5 and Delete working on desktop");

            // Verify PortalTuning adjusts portal radius and footprint cleanly.
            portal.tuning=new PortalTuning{speed=150,size=65,sparks=70,runes=0};
            time+=5000;double t0=time;portal.Strike(key);
            for(int i=1;i<=60;i++){time=t0+i*1000.0/60;portal.Bounds(W,H);}
            var compact=portal.Bounds(W,H);float compactR=portal.LargestPortalRadius;
            portal.Clear();
            portal.tuning=new PortalTuning{speed=150,size=165,sparks=150,runes=140};
            time+=5000;t0=time;portal.Strike(key);
            for(int i=1;i<=60;i++){time=t0+i*1000.0/60;portal.Bounds(W,H);}
            var wide=portal.Bounds(W,H);float wideR=portal.LargestPortalRadius;
            Require(wideR>compactR*2.0f&&wide.Width>compact.Width,"portal size tuning must expand portal radius and bounds: "+compactR+"->"+wideR+", "+compact.Width+"->"+wide.Width);
            using(var canvas=new Bitmap(W,H,PixelFormat.Format32bppPArgb))
            using(var g=Graphics.FromImage(canvas))portal.Draw(g,W,H,0,0,null,Rectangle.Empty);

            // Verify Spacebar grows progressively much larger and stays strictly centered on Spacebar's stem center.
            portal.Clear();portal.tuning=new PortalTuning();
            var space=glass.data.keys.First(k=>k.code=="Space");
            var spaceStem=new PointF(space.stem.X+space.stem.Width*.5f,space.stem.Y+space.stem.Height*.5f);
            time+=5000;t0=time;portal.Strike(space);
            for(int i=1;i<=15;i++){time=t0+i*1000.0/60;portal.Bounds(W,H);}
            float spaceEarly=portal.LargestPortalRadius;
            for(int i=16;i<=75;i++){time=t0+i*1000.0/60;portal.Bounds(W,H);}
            float spaceMid=portal.LargestPortalRadius;
            for(int i=76;i<=180;i++){time=t0+i*1000.0/60;portal.Bounds(W,H);}
            float spaceHuge=portal.LargestPortalRadius;
            var spaceCenter=portal.PrimaryPortalCenter;
            Require(spaceEarly<spaceMid&&spaceMid<spaceHuge&&spaceHuge>220f,"spacebar must expand progressively into a giant portal");
            Require(Math.Abs(spaceCenter.X-spaceStem.X)<.5f&&Math.Abs(spaceCenter.Y-spaceStem.Y)<.5f,"spacebar portal must stay strictly centered on Spacebar stem center");

            // Verify expanded PortalSize range (up to 350%) breaks past the old 340px merge ceiling cleanly.
            portal.Clear();
            portal.tuning=new PortalTuning{speed=150,size=320,sparks=160,runes=120};
            time+=5000;t0=time;portal.Strike(space);
            for(int i=1;i<=180;i++){time=t0+i*1000.0/60;portal.Bounds(W,H);}
            Require(portal.LargestPortalRadius>450f,"expanded PortalSize tuning must grow well beyond the old 340px limit: "+portal.LargestPortalRadius);

            // Verify adjacent portals merge into one larger portal the moment their rims touch.
            portal.Clear();portal.tuning=new PortalTuning();
            var keyF=glass.data.keys.First(k=>k.code=="KeyF");
            var keyG=glass.data.keys.First(k=>k.code=="KeyG");
            var keyL=glass.data.keys.First(k=>k.code=="KeyL");
            time+=5000;t0=time;portal.Strike(keyF);portal.Strike(keyG);
            time=t0+16;portal.Bounds(W,H);
            Require(portal.ActivePortalCount==2,"adjacent keys start as two distinct portals before touching");
            for(int i=2;i<=48;i++){time=t0+i*1000.0/60;portal.Bounds(W,H);}
            Require(portal.ActivePortalCount==1&&portal.LargestPortalRadius>100f,"touching portals must merge into a single larger portal");
            portal.Strike(keyL);time+=16.67;portal.Bounds(W,H);
            Require(portal.ActivePortalCount==2&&portal.ArrayActive,"distant key remains independent and activates multi-key spell array");
            // Verify multi-key Eldritch spell array actually renders luminous pixels at the midpoint between distant keys.
            portal.Clear();
            var keyD=glass.data.keys.First(k=>k.code=="KeyD");
            time+=5000;t0=time;portal.Strike(keyD);portal.Strike(keyL);
            for(int i=1;i<=30;i++){time=t0+i*1000.0/60;portal.Bounds(W,H);}
            Require(portal.ArrayActive,"two distant portals activate the Eldritch spell array");
            using(var arrBmp=new Bitmap(W,H,PixelFormat.Format32bppPArgb))
            using(var g=Graphics.FromImage(arrBmp)){
                portal.Draw(g,W,H,0,0,null,Rectangle.Empty);
                int mx=(int)((keyD.cap.X+keyD.cap.Width*.5f+keyL.cap.X+keyL.cap.Width*.5f)*.5f);
                int my=(int)((keyD.cap.Y+keyD.cap.Height*.5f+keyL.cap.Y+keyL.cap.Height*.5f)*.5f);
                int lit=0;
                for(int dy=-24;dy<=24;dy+=2)for(int dx=-24;dx<=24;dx+=2)if(arrBmp.GetPixel(mx+dx,my+dy).A>40)lit++;
                Require(lit>20,"multi-key spell array must draw glowing core/links between distant keys");
            }
        }

        // Verify cross-screen mapped-by-default vs optional random peek, plus synchronized wormhole mirror content.
        var kbd = new Output{Id="kbd-screen",Label="Display 3",Bounds=new Rectangle(0,1440,1920,720)};
        var main = new Output{Id="main-screen",Label="Display 1",Bounds=new Rectangle(0,0,2560,1440),Primary=true};
        var side = new Output{Id="side-screen",Label="Display 2",Bounds=new Rectangle(-1920,0,1920,1080)};
        var others = PortalLens.PickOtherScreens(new[]{kbd,main,side},"kbd-screen");
        Require(others.Count==2&&!others.Any(o=>o.Id=="kbd-screen"),"must exclude keyboard display");
        var keyLeft=glass.data.keys.First(k=>k.code=="KeyA");
        var keyRight=glass.data.keys.First(k=>k.code=="KeyL");
        using(var fake=new FakePortalSource(new List<Output>{kbd,main,side}))
        using(var peekPortal=new SlingPortal(glass.data,()=>time,fake)){
            peekPortal.excludeDisplayId="kbd-screen";
            peekPortal.keyboardScreenBounds=kbd.Bounds;
            peekPortal.tuning.runes=0;
            Require(!peekPortal.tuning.randomLocation&&peekPortal.tuning.syncWormholeContent&&peekPortal.tuning.wormholeDesktopOnly,"portal defaults to keyboard-mapped location, synced wormhole content and desktop-only guard");
            WormholeFocusGuard.OverrideTargetBusy = _ => false;
            try {
            using(var canvas=new Bitmap(W,H,PixelFormat.Format32bppPArgb))
            using(var g=Graphics.FromImage(canvas)){
                // 1. Default mapped mode: left key maps to left half of primary screen, right key maps to right half, and stays stable.
                peekPortal.Clear();time=0;peekPortal.Strike(keyLeft);
                for(int f=1;f<=55;f++){time=f*1000.0/60;peekPortal.Bounds(W,H);}
                var whLeft=peekPortal.ActiveWormholes();
                Require(whLeft.Count==1&&whLeft[0].ScreenBounds==main.Bounds,"default mapped mode selects primary non-keyboard display");
                int leftCenterX=whLeft[0].Viewport.X+whLeft[0].Viewport.Width/2;
                Require(leftCenterX<main.Bounds.Left+main.Bounds.Width/2,"left keyboard key maps to left side of target screen");
                // Verify synced wormhole content carries keyboard-screen color (magenta 0xffff40a0) at exact 1:1 native pixels.
                Require(whLeft[0].ContentSprite!=null&&whLeft[0].ContentOpacity>0.5f,"syncWormholeContent populates keyboard mirror sprite");
                Require(whLeft[0].ContentSprite.w>=whLeft[0].ContentBounds.Width&&whLeft[0].ContentSprite.h>=whLeft[0].ContentBounds.Height,"wormhole content buffer covers exact 1:1 native bounds");
                uint mirrorCenter=whLeft[0].ContentSprite.data[(whLeft[0].ContentBounds.Height/2)*whLeft[0].ContentSprite.w+(whLeft[0].ContentBounds.Width/2)];
                Require(((mirrorCenter>>16)&255)>180&&((mirrorCenter)&255)>110&&((mirrorCenter>>8)&255)<120,"wormhole content disc must carry keyboard screen pixels");

                // Verify even when the ring expands huge (full-screen), captured content stays strictly 1:1 native pixel resolution (never magnified/downsampled).
                for(int f=56;f<=320;f++){time=f*1000.0/60;peekPortal.Bounds(W,H);}
                var whHuge=peekPortal.ActiveWormholes();
                Require(whHuge.Count==1&&whHuge[0].ContentSprite!=null&&whHuge[0].ContentBounds.Width>600&&whHuge[0].ContentSprite.w>=whHuge[0].ContentBounds.Width&&whHuge[0].ContentSprite.h>=whHuge[0].ContentBounds.Height,"giant expanded portal content must stay strictly 1:1 native pixels without scaling blur");

                // Repeat same key in mapped mode -> identical target center.
                peekPortal.Clear();time=3000;peekPortal.Strike(keyLeft);
                for(int f=1;f<=55;f++){time=3000+f*1000.0/60;peekPortal.Bounds(W,H);}
                var whLeftRepeat=peekPortal.ActiveWormholes();
                Require(whLeftRepeat.Count==1&&(whLeftRepeat[0].Viewport.X+whLeftRepeat[0].Viewport.Width/2)==leftCenterX,"mapped mode must keep consistent location for same key");

                // Right key maps to right half of primary screen.
                peekPortal.Clear();time=6000;peekPortal.Strike(keyRight);
                for(int f=1;f<=55;f++){time=6000+f*1000.0/60;peekPortal.Bounds(W,H);}
                var whRight=peekPortal.ActiveWormholes();
                Require(whRight.Count==1&&(whRight[0].Viewport.X+whRight[0].Viewport.Width/2)>main.Bounds.Left+main.Bounds.Width/2,"right keyboard key maps to right side of target screen");

                // Disabling syncWormholeContent keeps wormhole active but clears interior mirror disc (transparent hollow ring).
                peekPortal.tuning.syncWormholeContent=false;
                var whHollow=peekPortal.ActiveWormholes();
                Require(whHollow.Count==1&&whHollow[0].ContentSprite==null,"disabling syncWormholeContent leaves wormhole interior transparent");
                peekPortal.tuning.syncWormholeContent=true;

                // 2. Enabling randomLocation picks varied screens & positions across repeated openings and excludes keyboard display.
                fake.Captured.Clear();
                peekPortal.tuning.randomLocation=true;
                var positions=new HashSet<System.Drawing.Point>();
                int cx=(int)Math.Round(key.cap.X+key.cap.Width*.5f),cy=(int)Math.Round(key.cap.Y+key.cap.Height*.5f);
                for(int trial=0;trial<6;trial++){
                    peekPortal.Clear();time=10000+trial*3000;peekPortal.Strike(key);
                    for(int f=1;f<=55;f++){time=10000+trial*3000+f*1000.0/60;peekPortal.Bounds(W,H);}
                    g.Clear(Color.Transparent);
                    peekPortal.Draw(g,W,H,0,0,null,Rectangle.Empty);
                    var centerPx=canvas.GetPixel(cx,cy);
                    Require(centerPx.A>200&&(centerPx.G>130||centerPx.B>180),"portal interior must display captured other-screen color");
                }
                Require(fake.Captured.Count>=6,"must capture other-screen regions");
                foreach(var r in fake.Captured){
                    Require(!r.IntersectsWith(kbd.Bounds),"capture must never intersect keyboard screen");
                    Require(main.Bounds.IntersectsWith(r)||side.Bounds.IntersectsWith(r),"capture must overlap selected other screen");
                    positions.Add(new System.Drawing.Point(r.X+r.Width/2,r.Y+r.Height/2));
                }
                Require(positions.Count>=4,"enabling randomLocation must pick distinct random screen locations");

                // Verify 1:1 zero-scale, zero-edge-shift viewport invariant even right next to the monitor border.
                var vpSmall=PortalLens.PickViewport(main.Bounds,0.03f,0.04f,45f);
                var vpLarge=PortalLens.PickViewport(main.Bounds,0.03f,0.04f,240f);
                Require(vpSmall.X+vpSmall.Width/2==vpLarge.X+vpLarge.Width/2 && vpSmall.Y+vpSmall.Height/2==vpLarge.Y+vpLarge.Height/2,"portal viewport center must never shift near monitor edges");
                Require(vpSmall.Width==90&&vpLarge.Width==480,"portal viewport must stay strictly 1:1 with portal diameter");

                // Verify ActiveWormholes mirrors active cross-screen viewports and respects wormholeOverlay toggle.
                var wh=peekPortal.ActiveWormholes();
                Require(wh.Count==1&&(main.Bounds.IntersectsWith(wh[0].Viewport)||side.Bounds.IntersectsWith(wh[0].Viewport)),"active wormhole must mirror the exact other-screen viewport");
                peekPortal.tuning.wormholeOverlay=false;
                Require(peekPortal.ActiveWormholes().Count==0,"disabling wormholeOverlay must clear mirrored wormholes");
                peekPortal.tuning.wormholeOverlay=true;

                // Turning peekScreen off must stop keyboard-side capture while still allowing independent wormhole display.
                int beforeOff=fake.Captured.Count;
                peekPortal.Clear();peekPortal.tuning.peekScreen=false;
                time=40000;peekPortal.Strike(key);
                for(int f=1;f<=55;f++){time=40000+f*1000.0/60;peekPortal.Bounds(W,H);}
                g.Clear(Color.Transparent);
                peekPortal.Draw(g,W,H,0,0,null,Rectangle.Empty);
                Require(fake.Captured.Count==beforeOff,"disabling peekScreen must not capture other displays for keyboard disc");
                // Verify wormholeDesktopOnly suppresses wormhole when target screen is focused by a non-desktop app.
                WormholeFocusGuard.OverrideTargetBusy = r => r == main.Bounds;
                peekPortal.tuning.randomLocation=false;
                peekPortal.Clear();time=45000;peekPortal.Strike(keyLeft);
                for(int f=1;f<=55;f++){time=45000+f*1000.0/60;peekPortal.Bounds(W,H);}
                Require(peekPortal.ActiveWormholes().Count==0,"wormholeDesktopOnly must suppress wormhole when target screen has focused app");
                peekPortal.tuning.wormholeDesktopOnly=false;
                Require(peekPortal.ActiveWormholes().Count==1,"disabling wormholeDesktopOnly allows wormhole over focused app");
                peekPortal.tuning.wormholeDesktopOnly=true;
            }
            } finally { WormholeFocusGuard.OverrideTargetBusy = null; }
        }
    }
    static void CheckLibrarySettings(){
        // The test executable runs from a disposable stage. Keep synthetic choices away from the desktop host.
        string sandbox=Path.Combine(Project.Base,"test-user");
        Directory.CreateDirectory(sandbox);
        typeof(Project).GetField("Data",BindingFlags.Public|BindingFlags.Static).SetValue(null,sandbox);
        string testRunKey=@"Software\HAHHAN\hahhub-test-"+Guid.NewGuid().ToString("N");
        Startup.RegistrySubKey=testRunKey;
        try{
            Require(Startup.Enabled,"autostart must default to enabled");
            Startup.Sync();
            using(var rk=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(testRunKey)){
                Require(rk!=null&&((string)rk.GetValue("hahhub")??"").EndsWith("--tray"),"default autostart writes Run key");
            }
            File.WriteAllText(Path.Combine(sandbox,"skills.json"),"{\"rainbow\":true}");
            typeof(UiText).GetField("preference",BindingFlags.NonPublic|BindingFlags.Static).SetValue(null,Path.Combine(sandbox,"language.txt"));
            UiText.Save(true);
            Project.SaveChoice(new OutputChoice{Id="test-keyboard",Label="Test display",Enabled=false});
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            var first=new Studio();
            var startupBox=(CheckBox)first.window.FindName("LaunchAtStartup");
            typeof(Studio).GetMethod("Refresh",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(first,null);
            Require(startupBox.IsChecked==true,"startup checkbox defaults to checked");
            startupBox.IsChecked=false;
            Require(!Startup.Enabled,"unchecking disables autostart preference");
            using(var rk=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(testRunKey)){
                Require(rk==null||rk.GetValue("hahhub")==null,"disabling autostart removes Run key");
            }
            startupBox.IsChecked=true;
            Require(Startup.Enabled,"re-checking restores autostart preference");
            ((RadioButton)first.window.FindName("PortalTile")).IsChecked=true;
            Require(((TextBlock)first.window.FindName("EffectTitle")).Text=="悬戒传送门","localized portal");
            Require(((Grid)first.window.FindName("RimRow")).Visibility==Visibility.Visible,"portal exposes color picker");
            Require(((StackPanel)first.window.FindName("PortalPanel")).Visibility==Visibility.Visible,"portal exposes tuning sliders");
            var peekBox=(CheckBox)first.window.FindName("PortalPeekScreen");
            var wormBox=(CheckBox)first.window.FindName("PortalWormhole");
            var randBox=(CheckBox)first.window.FindName("PortalRandomLocation");
            var syncBox=(CheckBox)first.window.FindName("PortalSyncContent");
            var deskBox=(CheckBox)first.window.FindName("PortalDesktopOnly");
            var sizeSlider=(Slider)first.window.FindName("PortalSize");
            Require(sizeSlider.Minimum==50&&sizeSlider.Maximum==350,"portal size range expanded to 50%-350%");
            Require(peekBox.IsChecked==true&&wormBox.IsChecked==true&&wormBox.IsEnabled,"portal peek and wormhole default to enabled");
            Require(randBox.IsChecked==false&&randBox.IsEnabled&&syncBox.IsChecked==true&&syncBox.IsEnabled&&deskBox.IsChecked==true&&deskBox.IsEnabled,"portal toggles have expected defaults");
            ((Slider)first.window.FindName("PortalSpeed")).Value=145;
            sizeSlider.Value=260;
            ((Slider)first.window.FindName("PortalSparks")).Value=125;
            ((Slider)first.window.FindName("PortalRunes")).Value=40;
            randBox.IsChecked=true;
            randBox.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            syncBox.IsChecked=false;
            syncBox.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            deskBox.IsChecked=false;
            deskBox.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            wormBox.IsChecked=false;
            wormBox.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Require(!syncBox.IsEnabled&&!deskBox.IsEnabled,"disabling wormhole disables sync and desktop-only checkboxes");
            peekBox.IsChecked=false;
            peekBox.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Require(!randBox.IsEnabled,"disabling both peek and wormhole disables randomLocation checkbox");
            var portalSaved=SkillOptions.Read();
            Require(portalSaved.portal.speed==145&&portalSaved.portal.size==260&&portalSaved.portal.sparks==125&&portalSaved.portal.runes==40&&!portalSaved.portal.peekScreen&&!portalSaved.portal.wormholeOverlay&&portalSaved.portal.randomLocation&&!portalSaved.portal.syncWormholeContent&&!portalSaved.portal.wormholeDesktopOnly,"portal sliders and toggles auto-save");
            ((RadioButton)first.window.FindName("FuseTile")).IsChecked=true;
            var slider=(Slider)first.window.FindName("FuseDuration");
            Require(slider.Value==1200&&slider.Minimum==150&&slider.Maximum==5000,"legacy default and range");
            Require(((TextBlock)first.window.FindName("EffectTitle")).Text=="方块连爆","localized fuse");
            slider.Value=2750;
            var saved=SkillOptions.Read();
            Require(saved.fuseMs==2750&&saved.rainbow&&saved.portalColor==SlingPortal.DefaultColor,"auto-save and preserve unrelated preferences");
            first.window.Close();
            var reopened=new Studio();
            Require(((RadioButton)reopened.window.FindName("FuseTile")).IsChecked==true,"restore effect");
            Require(((Slider)reopened.window.FindName("FuseDuration")).Value==2750,"restore fuse");
            Require(((TextBlock)reopened.window.FindName("FuseDurationValue")).Text.Contains("2.75"),"seconds label");
            ((RadioButton)reopened.window.FindName("PortalTile")).IsChecked=true;
            Require(((Slider)reopened.window.FindName("PortalSpeed")).Value==145&&((Slider)reopened.window.FindName("PortalSize")).Value==260&&((Slider)reopened.window.FindName("PortalSparks")).Value==125&&((Slider)reopened.window.FindName("PortalRunes")).Value==40&&((CheckBox)reopened.window.FindName("PortalPeekScreen")).IsChecked==false&&((CheckBox)reopened.window.FindName("PortalWormhole")).IsChecked==false&&((CheckBox)reopened.window.FindName("PortalRandomLocation")).IsChecked==true&&((CheckBox)reopened.window.FindName("PortalSyncContent")).IsChecked==false&&((CheckBox)reopened.window.FindName("PortalDesktopOnly")).IsChecked==false,"restore portal sliders and toggles");
            Require(((TextBlock)reopened.window.FindName("PortalSpeedValue")).Text=="145%"&&((TextBlock)reopened.window.FindName("PortalSizeValue")).Text=="260%"&&((TextBlock)reopened.window.FindName("PortalRunesValue")).Text=="40%","portal slider value labels");
            ((RadioButton)reopened.window.FindName("PrismTile")).IsChecked=true;
            Require(((TextBlock)reopened.window.FindName("EffectTitle")).Text=="钻石切面","localized prism");
            Require(((StackPanel)reopened.window.FindName("FusePanel")).Visibility==Visibility.Collapsed,"fuse settings isolated");
            var choice=Project.ReadChoice();
            Require(choice.Effect==Prism.Id&&choice.Id=="test-keyboard"&&!choice.Enabled,"only effect changes");
            using(var glass=new Glass())using(var hole=new BlackHole(glass.data.pitch))
            using(var library=new SkillLibrary(glass,hole,new InkSplash(glass.data))){
                library.Configure(saved);
                Require(library.Select(choice.Effect) is Prism&&library.Select(VoxelFuse.Id)==library.Fuse&&library.Select(SlingPortal.Id)==library.Portal,"desktop library routing");
                Require(library.Portal.tuning.speed==145&&library.Portal.tuning.size==260&&library.Portal.tuning.sparks==125&&library.Portal.tuning.runes==40&&library.Portal.tuning.randomLocation&&!library.Portal.tuning.syncWormholeContent&&!library.Portal.tuning.wormholeDesktopOnly,"background host applies saved portal tuning");
                Require(library.Fuse.fuseMs==2750,"background host applies saved delay");
                using(var fuse=new VoxelFuse(glass.data,()=>time)){
                    foreach(int ms in new[]{150,2750,5000}){
                        fuse.Clear();time=0;fuse.fuseMs=ms;fuse.Strike(glass.scans[35]);fuse.Release(glass.scans[35]);
                        fuse.fuseMs=1200;time=ms-1;fuse.Bounds(W,H);Require(fuse.BurstCount==0,"armed fuse retains its delay");
                        time=ms;fuse.Bounds(W,H);Require(fuse.BurstCount==1,"detonate on selected delay");
                    }
                }
            }
            reopened.window.Close();app.Shutdown();
        }finally{
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(testRunKey,false);
        }
    }
    static void Run(string name,Glass glass,IKeyEffect scene,string framesFolder){
        time=0;scene.Clear();
        var targets=new[]{glass.scans[33],glass.scans[34],glass.scans[35],glass.scans[36]};
        if(name=="tendrils")((Tendrils)scene).rainbow=true;
        bool silk=scene is SilkColony;
        int hold=silk?930:132,end=hold+(silk?650:scene is GlitterFlow?210:120),peak=0;
        var times=new List<double>();
        int frameNumber=0;bool visible=false;
        string dir=framesFolder==null?null:Path.Combine(framesFolder,name);if(dir!=null)Directory.CreateDirectory(dir);
        using(var overlay=new Bitmap(W,H,PixelFormat.Format32bppPArgb))
        using(var source=new Bitmap(W,H,PixelFormat.Format32bppArgb))
        using(var g=Graphics.FromImage(overlay))
        using(var bg=Graphics.FromImage(source)){
            Rectangle prev=Rectangle.Empty;
            for(int i=0;i<=end;i++){
                time=i*1000.0/60;
                bool video=dir!=null && i%3==0 && i<=(silk?780:222);
                if(video||scene is Prism)Backdrop(bg,glass,targets[0],i);
                var watch=Stopwatch.StartNew();
                if(i==0||i==21||i==43||i==63)scene.Strike(targets[i==0?0:i==21?1:i==43?2:3]);
                if(i==hold)foreach(var key in targets)scene.Release(key);
                var area=scene.Bounds(W,H);var dirty=prev.IsEmpty?area:area.IsEmpty?prev:Rectangle.Union(prev,area);
                if(!dirty.IsEmpty){
                    g.CompositingMode=CompositingMode.SourceCopy;g.FillRectangle(Brushes.Transparent,dirty);
                    g.CompositingMode=CompositingMode.SourceOver;
                }
                var region=scene.SampleArea(W,H);
                if(region.IsEmpty)scene.Draw(g,W,H,0,0,null,Rectangle.Empty);
                else using(var crop=source.Clone(region,PixelFormat.Format32bppArgb))scene.Draw(g,W,H,0,0,crop,region);
                g.Flush(FlushIntention.Sync);watch.Stop();
                if(!area.IsEmpty&&i>2){times.Add(watch.Elapsed.TotalMilliseconds);visible=true;}
                prev=area;if(silk)peak=Math.Max(peak,((SilkColony)scene).Population);
                if(video && (!silk||i%6==0)){
                    var rect=new Rectangle((int)(targets[0].x*W)-210,(int)(targets[0].y*H)-118,640,270);
                    using(var display=source.Clone(rect,PixelFormat.Format32bppArgb))using(var painter=Graphics.FromImage(display)){
                        painter.DrawImage(overlay,new Rectangle(0,0,rect.Width,rect.Height),rect,GraphicsUnit.Pixel);
                        display.Save(Path.Combine(dir,(frameNumber++).ToString("D4")+".png"),ImageFormat.Png);
                    }
                }
                if(!scene.Active && i>hold+1)break;
            }
        }
        Require(visible && !scene.Active,name+" output or tail");
        Require(scene.Bounds(W,H).IsEmpty,name+" idle bounds");
        if(silk)Require(peak==scene.Budget.Spiders && peak<=420,"held swarm population must plateau at its budget");
        times.Sort();records.Add(new{name,frames=times.Count,p95Ms=Math.Round(times[(int)(times.Count*.95)],2),peakSpiders=peak,drained=!scene.Active});
        var disposable=scene as IDisposable;if(disposable!=null)disposable.Dispose();
    }
    [STAThread]public static int Main(string[] args){
        try{
            if(args.Length>2&&args[2]=="--keycaps"){KeycapChecks.Run(args[0]);return 0;}
            if(args.Length>2&&args[2]=="--weather"){WeatherChecks.Run(args[0],args[1]);return 0;}
            if(args.Length>2&&args[2]=="--boundary"){CursorBoundaryChecks.Run();return 0;}
            if(args.Length>2&&args[2]=="--library"){CheckLibrarySettings();Console.WriteLine("Library routing, settings persistence, defaults and fuse timing passed.");return 0;}
            using(var glass=new Glass()){
                if(args.Length>2&&args[2]=="--thumbnails"){FullKeyboardDemos.Thumbnails(glass,args[0]);return 0;}
                var choice=Project.ReadChoice();glass.geometry.Sync(choice.Id);
                if(args.Length>2 && args[2]=="--glitter"){CheckGlitter(glass);FullKeyboardDemos.GlitterVariants(glass,args[0],args[1]);return 0;}
                if(args.Length>2 && args[2]=="--budget"){BudgetChecks.Run(glass,args[1],args.Length>3?args[3]:null);return 0;}
                if(args.Length>2 && args[2]=="--diversity"){FullKeyboardDemos.ExportDiversity(glass,args[1]);return 0;}
                if(args.Length>2 && args[2]=="--profile"){FullKeyboardDemos.Profile(glass);return 0;}
                CheckGlitter(glass);CheckWebGrowth(glass);CheckPresets(glass);CheckPrism(glass);CheckNavigation();CheckChain(glass);CheckPortal(glass);
                if(args.Length>2 && args[2]=="--full"){FullKeyboardDemos.VerifyVariants(glass);FullKeyboardDemos.Export(glass,args[0],args.Length>3?args[3]:null);return 0;}
                if(args.Length>2&&args[2]=="--measure"){FullKeyboardDemos.VerifyVariants(glass);args[0]=null;}
                Run("glitter",glass,new GlitterFlow(glass.data,()=>time),args[0]);
                Run("frost",glass,new FrostLance(glass.data,()=>time),args[0]);
                Run("tendrils",glass,new Tendrils(glass.data,()=>time),args[0]);
                Run("silk",glass,new SilkColony(glass.data,()=>time),args[0]);
                Run("prism",glass,new Prism(glass.data,()=>time),args[0]);
                Run("fuse",glass,new VoxelFuse(glass.data,()=>time),args[0]);
                Run("portal",glass,new SlingPortal(glass.data,()=>time),args[0]);
            }
            File.WriteAllText(args[1],Project.Json.Serialize(records));Console.WriteLine(File.ReadAllText(args[1]));return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
