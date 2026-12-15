using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;

// Exercise the same effect objects and desktop compositor paths as Host, without taking a monitor.
internal static class BudgetChecks {
    const int W=1920,H=720;
    static double now;
    static void Check(bool value,string message){if(!value)throw new Exception(message);}
    static object Stress(string name,IKeyEffect effect,Glass glass){
        now=0;effect.Clear();effect.Budget.SetRate(60);
        var times=new List<double>();var work=new Stopwatch();var keys=glass.data.keys;
        var swarm=effect as SilkColony;var fuse=effect as VoxelFuse;var portal=effect as SlingPortal;var hole=effect as BlackHole;var ink=effect as InkSplash;
        int frames=swarm!=null?1800:480,peak=0;
        // Use a real 84-key chord and fast re-strikes, then leave four held so delayed work peaks.
        var chord=new[]{glass.scans[30],glass.scans[33],glass.scans[34],glass.scans[38]};
        using(var buffer=new Surface.Dib(new Size(W,H),PixelFormat.Format32bppPArgb))
        using(var wallpaper=new Bitmap(W,H,PixelFormat.Format32bppRgb))
        using(var background=Graphics.FromImage(wallpaper))
        using(var g=Graphics.FromImage(buffer.bitmap)){
            background.Clear(Color.SlateGray);
            var prev=Rectangle.Empty;
            for(int i=0;i<frames;i++){
                now=i*1000.0/60;
                if(i>=335&&effect is Glass)now+=55000; // Fully grown fractures on all held keys.
                work.Restart();
                if(i==0||i==36){foreach(var k in keys)effect.Strike(k);}
                if(i==14||i==42){foreach(var k in keys)effect.Release(k);}
                if(i>46&&i<140&&i%4==0){var k=keys[(i*13)%keys.Length];effect.Strike(k);effect.Release(k);}
                if(i==148)foreach(var k in chord)effect.Strike(k);
                if(i>=148&&i%11==0&&swarm!=null)effect.Strike(chord[0]);
                var area=effect.Bounds(W,H);
                var dirty=prev.IsEmpty?area:area.IsEmpty?prev:Rectangle.Union(prev,area);prev=area;
                if(!dirty.IsEmpty){
                    g.CompositingMode=CompositingMode.SourceCopy;g.FillRectangle(Brushes.Transparent,dirty);
                    g.CompositingMode=CompositingMode.SourceOver;
                }
                var sample=effect.SampleArea(W,H);
                using(var source=sample.IsEmpty?null:wallpaper.Clone(sample,PixelFormat.Format32bppRgb)){
                    var skill=effect as SkillScene;
                    var fracture=effect as Glass;
                    if(hole!=null){g.Flush();hole.DrawDesktop(buffer,W,H,source,sample);}
                    else if(ink!=null){g.Flush();ink.DrawDesktop(buffer,W,H);}
                    else if(portal!=null){g.Flush();portal.DrawDesktop(buffer,W,H);}
                    else if(skill!=null&&skill.SupportsDesktopDirect){g.Flush();skill.DrawDesktop(buffer,W,H,source,sample);}
                    else if(fracture!=null){g.Flush();fracture.DrawDesktop(buffer,g,W,H,source,sample);}
                    else effect.Draw(g,W,H,0,0,source,sample);
                }
                g.Flush(FlushIntention.Sync);work.Stop();
                if(!area.IsEmpty){double ms=work.Elapsed.TotalMilliseconds;effect.Budget.Observe(ms);if(i>=24)times.Add(ms);}
                if(swarm!=null){peak=Math.Max(peak,swarm.Population);Check(swarm.Population<=420,"swarm exceeds capacity");}
                if(fuse!=null){peak=Math.Max(peak,fuse.ParticleCount);Check(fuse.ParticleCount<=1500,"fuse exceeds capacity");}
                if(portal!=null){peak=Math.Max(peak,portal.SparkCount);Check(portal.SparkCount<=1400,"portal exceeds capacity");}
            }
            foreach(var k in keys)effect.Release(k);
            for(int i=0;i<1100&&effect.Active;i++){now+=1000.0/60;effect.Bounds(W,H);}
            Check(!effect.Active&&effect.Bounds(W,H).IsEmpty,name+" did not idle");
        }
        times.Sort();Check(times.Count>0,name+" missing frames");
        double p95=times[(int)(times.Count*.95)];
        Console.WriteLine("{0}  P95 {1:F2} ms  peak {2}  idle",name,p95,peak);
        Check(p95<=1000.0/60,name+" exceeded the 60 FPS render budget at P95");
        return new{name,p95Ms=Math.Round(p95,2),p99Ms=Math.Round(times[(int)(times.Count*.99)],2),overFrame=times.Count(ms=>ms>1000.0/60),samples=times.Count,peak,drained=true};
    }
    sealed class BenchmarkPortalSource : IPortalScreenSource {
        readonly List<Output> screens;
        public BenchmarkPortalSource(List<Output> screens) { this.screens = screens; }
        public IList<Output> ConnectedScreens() { return screens; }
        public unsafe bool CaptureExact(Rectangle screenBounds, Rectangle sourceRect, uint* destPixels) {
            var valid = Rectangle.Intersect(screenBounds, sourceRect);
            if (valid.IsEmpty) return false;
            int w = sourceRect.Width, h = sourceRect.Height;
            int total = w * h;
            ulong* p64 = (ulong*)destPixels;
            int pairs = total >> 1;
            ulong fill = screenBounds.Y >= 1400 ? 0xffff40a0ffff40a0ul : 0xff20a0ffff20a0fful;
            for (int i = 0; i < pairs; i++) p64[i] = fill;
            if ((total & 1) != 0) destPixels[total - 1] = (uint)fill;
            // Zero out regions outside screenBounds so exposed cut edges are genuinely exercised at 1:1 native pixels.
            if (valid.Width != w || valid.Height != h) {
                int ox = valid.X - sourceRect.X, oy = valid.Y - sourceRect.Y;
                int vr = ox + valid.Width, vb = oy + valid.Height;
                for (int y = 0; y < h; y++) {
                    uint* row = destPixels + y * w;
                    if (y < oy || y >= vb) { for (int x = 0; x < w; x++) row[x] = 0; continue; }
                    for (int x = 0; x < ox; x++) row[x] = 0;
                    for (int x = vr; x < w; x++) row[x] = 0;
                }
            }
            return true;
        }
        public void Dispose() { }
    }
    static object StressPortalExtreme(Glass glass) {
        var kbd = new Output { Id = "kbd-screen", Label = "Display 2", Bounds = new Rectangle(0, 1440, 1920, 720) };
        var main = new Output { Id = "main-screen", Label = "Display 1", Bounds = new Rectangle(0, 0, 2560, 1440), Primary = true };
        using (var src = new BenchmarkPortalSource(new List<Output> { kbd, main }))
        using (var portal = new SlingPortal(glass.data, () => now, src))
        using (var wormhole = new WormholeOverlay { Headless = true })
        using (var buffer = new Surface.Dib(new Size(W, H), PixelFormat.Format32bppPArgb))
        using (var g = Graphics.FromImage(buffer.bitmap)) {
            portal.excludeDisplayId = kbd.Id;
            portal.keyboardScreenBounds = kbd.Bounds;
            portal.tuning = new PortalTuning {
                speed = 200, size = 350, sparks = 180, runes = 150,
                peekScreen = true, wormholeOverlay = true, randomLocation = false, syncWormholeContent = true, wormholeDesktopOnly = false
            };
            portal.Budget.SetRate(60);
            var times = new List<double>();
            var work = new Stopwatch();
            var space = glass.data.keys.First(k => k.code == "Space");
            var chord = new[] { glass.scans[30], glass.scans[33], glass.scans[34], glass.scans[38] };
            var prev = Rectangle.Empty;
            int peak = 0;
            for (int i = 0; i < 420; i++) {
                now = i * 1000.0 / 60;
                work.Restart();
                if (i == 0) portal.Strike(space);
                if (i == 160) portal.Release(space);
                if (i == 190) foreach (var k in chord) portal.Strike(k);
                if (i == 350) foreach (var k in chord) portal.Release(k);
                var area = portal.Bounds(W, H);
                var dirty = prev.IsEmpty ? area : area.IsEmpty ? prev : Rectangle.Union(prev, area);
                prev = area;
                if (!dirty.IsEmpty) {
                    g.CompositingMode = CompositingMode.SourceCopy; g.FillRectangle(Brushes.Transparent, dirty);
                    g.CompositingMode = CompositingMode.SourceOver;
                }
                g.Flush(FlushIntention.Sync);
                portal.DrawDesktop(buffer, W, H);
                wormhole.Render(portal.ActiveWormholes(), portal.CurrentTimeMs);
                work.Stop();
                if (!area.IsEmpty) { double ms = work.Elapsed.TotalMilliseconds; portal.Budget.Observe(ms); if (i >= 24) times.Add(ms); }
                peak = Math.Max(peak, portal.SparkCount);
                Check(portal.SparkCount <= 1400, "portal-max exceeds capacity");
            }
            for (int i = 0; i < 400 && portal.Active; i++) { now += 1000.0 / 60; portal.Bounds(W, H); }
            wormhole.Hide();
            Check(!portal.Active && portal.Bounds(W, H).IsEmpty, "portal-max did not idle");
            times.Sort();
            double p95 = times[(int)(times.Count * .95)];
            double p99 = times[(int)(times.Count * .99)];
            Console.WriteLine("portal-max  P95 {0:F2} ms  P99 {1:F2} ms  peak {2}  idle", p95, p99, peak);
            Check(p95 <= 1000.0 / 60, "portal-max (350% + wormhole + sync) exceeded the 60 FPS render budget at P95: " + p95.ToString("F2") + " ms");
            return new { name = "portal-max", p95Ms = Math.Round(p95, 2), p99Ms = Math.Round(p99, 2), overFrame = times.Count(ms => ms > 1000.0 / 60), samples = times.Count, peak, drained = true };
        }
    }
    public static void Run(Glass layout,string report,string only=null){
        var budget=new EffectBudget();budget.SetRate(60);
        for(int i=0;i<9;i++)budget.Observe(25);Check(budget.Spiders==96&&budget.RestAfter(25)>1,"overload response");
        for(int i=0;i<1200;i++)budget.Observe(1);Check(budget.Spiders==420,"quality recovery");
        budget.SetRate(16);Check(budget.Spiders==96,"eco ceiling");
        var t=new Func<double>(()=>now);var data=layout.data;
        var effects=new IKeyEffect[]{new Glass(t),new BlackHole(data.pitch,t),new InkSplash(data,t,new Random(42)),new GlitterFlow(data,t),
            new Prism(data,t),new FrostLance(data,t),new WeatherScene(data,false,t),new WeatherScene(data,true,t),new Tendrils(data,t),new SilkColony(data,t),new MemePop(data,t),new VoxelFuse(data,t),new SlingPortal(data,t),new DoomSurge(data,t),new AudioMatrix(data,t)};
        var names=new[]{"fracture","black-hole","ink","glitter","prism","ice","fog","snow","tendrils","silk","memepop","fuse","portal","doomsurge","audiomatrix"};
        var records=new List<object>();
        for(int i=0;i<effects.Length;i++)try{if(only==null||names[i]==only)records.Add(Stress(names[i],effects[i],layout));}
        finally{effects[i].Clear();var disposable=effects[i] as IDisposable;if(disposable!=null)disposable.Dispose();}
        if(only==null||only=="portal")records.Add(StressPortalExtreme(layout));
        File.WriteAllText(report,Project.Json.Serialize(records));
    }
}
