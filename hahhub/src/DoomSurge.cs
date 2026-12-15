using System;
using System.Collections.Generic;
using System.Drawing;

// Avengers: Doomsday full-screen fluid emerald flame & nanotech particle surge:
// billowing curl-turbulence green fire plumes, luminous heat cores, sweeping shockwave embers,
// and seamless Iron Man crimson/gold/Arc-Reactor cyan nanotech particle bursts on rapid combos.
internal sealed class DoomSurge : SkillScene, IDisposable {
    public const string Id = "hahhub-doomsurge";
    public const int DefaultColor = 0x18ff6d;
    public int color = DefaultColor;

    const float Tau = 6.2831853f;
    const int MaxPlumes = 420;
    const int MaxSparks = 520;
    const int MaxWaves = 18;

    struct FlamePlume {
        public float x, y, vx, vy, r, age, life, phase, spin;
        public byte kind; // 0 = emerald fire, 1 = hot white-green core, 2 = iron crimson/gold, 3 = arc cyan
    }

    struct Spark {
        public float x, y, vx, vy, size, age, life, phase;
        public int rgb;
    }

    struct Wave {
        public PointF pos;
        public float maxR;
        public double birth, life;
        public bool iron;
    }

    readonly List<FlamePlume> plumes = new List<FlamePlume>(MaxPlumes);
    readonly List<Spark> sparks = new List<Spark>(MaxSparks);
    readonly List<Wave> waves = new List<Wave>(MaxWaves);
    readonly Random rng;

    ParticleSurface layer;
    ParticleSprite greenPlume, hotCore, goldPlume, cyanPlume;
    int bakedColor = -1;
    double lastStrikeMs = -1e9;
    double lastStepMs = -1;
    double emitCarry;
    int combo;

    public DoomSurge(GlassData data, Func<double> time = null) : base(data, time) {
        rng = new Random(time == null ? Guid.NewGuid().GetHashCode() : 5152026);
    }

    public override bool Active {
        get { return plumes.Count > 0 || sparks.Count > 0 || waves.Count > 0 || base.Active; }
    }

    public override bool SupportsDesktopDirect { get { return true; } }

    protected override double Tail { get { return 580; } }

    void EnsureSprites() {
        int rgb = color & 0xffffff;
        if (greenPlume != null && bakedColor == rgb) return;
        bakedColor = rgb;
        greenPlume = BakeSoftBlob(44, Mix(rgb, 0xbaffd4, .35f), Mix(rgb, 0x042e14, .75f), 2.15f, .88f);
        hotCore = BakeSoftBlob(32, 0xffffff, Mix(rgb, 0xd8ffea, .60f), 2.65f, .98f);
        goldPlume = BakeSoftBlob(44, 0xffd15c, 0xc8320e, 2.10f, .88f);
        cyanPlume = BakeSoftBlob(40, 0xb8fbff, 0x1680b8, 2.20f, .90f);
    }

    static ParticleSprite BakeSoftBlob(int size, int innerRgb, int outerRgb, float falloff, float maxA) {
        var sp = new ParticleSprite(size, size);
        float c = (size - 1) * .5f, inv = 1f / (size * .5f);
        for (int y = 0; y < size; y++) {
            float dy = (y - c) * inv;
            for (int x = 0; x < size; x++) {
                float dx = (x - c) * inv;
                float r = (float)Math.Sqrt(dx * dx + dy * dy);
                if (r >= 1f) continue;
                float f = (float)Math.Pow(1f - r, falloff);
                int rgb = Mix(innerRgb, outerRgb, Math.Min(1f, r * 1.18f));
                int a = Math.Min(255, Math.Max(0, (int)(f * maxA * 255f)));
                int cr = ((rgb >> 16) & 255) * a / 255;
                int cg = ((rgb >> 8) & 255) * a / 255;
                int cb = (rgb & 255) * a / 255;
                sp.data[y * size + x] = (uint)((a << 24) | (cr << 16) | (cg << 8) | cb);
            }
        }
        return sp;
    }

    public override void Strike(LayoutKey key) {
        if (key == null) return;
        double t = clock();
        if (!BeginContact(key)) return;
        if (t - lastStrikeMs < 460) combo = Math.Min(20, combo + 1);
        else combo = 0;
        lastStrikeMs = t;

        bool ironMode = combo >= 5; // Rapid combo ignites Iron Man nanotech gold/crimson/cyan storm!
        var c = Center(key.cap);
        int mainRgb = color & 0xffffff;

        // 1. Expanding full-screen particle shockwave ring
        if (waves.Count >= MaxWaves) waves.RemoveAt(0);
        waves.Add(new Wave {
            pos = c,
            maxR = ironMode ? 360f : 270f,
            birth = t,
            life = ironMode ? 620 : 520,
            iron = ironMode
        });

        // 2. Billowing fluid green flame (or nanotech fire) plumes surging upward & outward
        int pCount = Budget.Count(ironMode ? 18 : 14);
        int pCap = Budget.Count(MaxPlumes);
        for (int i = 0; i < pCount; i++) {
            if (plumes.Count >= pCap) plumes.RemoveAt(0);
            float a = (float)(rng.NextDouble() * Tau);
            float spd = 55f + (float)rng.NextDouble() * (ironMode ? 240f : 185f);
            byte kind;
            if (ironMode) kind = (byte)(i % 4 == 0 ? 3 : 2);
            else kind = (byte)(i % 4 == 0 ? 1 : 0);
            plumes.Add(new FlamePlume {
                x = c.X + (float)(rng.NextDouble() - .5) * key.cap.Width * 1.15f,
                y = c.Y + (float)(rng.NextDouble() - .5) * key.cap.Height * .95f,
                vx = Cos(a) * spd,
                vy = Sin(a) * spd * .68f - 85f - (float)rng.NextDouble() * 95f,
                r = 22f + (float)rng.NextDouble() * (ironMode ? 36f : 32f),
                age = 0f,
                life = .46f + (float)rng.NextDouble() * .56f,
                phase = (float)(rng.NextDouble() * Tau),
                spin = (float)(rng.NextDouble() - .5) * 4.5f,
                kind = kind
            });
        }

        // 3. Sweeping wide-field glowing embers & nanotech sparks racing across the screen
        int sCount = Budget.Count(ironMode ? 36 : 26);
        int sCap = Budget.Count(MaxSparks);
        for (int i = 0; i < sCount; i++) {
            if (sparks.Count >= sCap) sparks.RemoveAt(0);
            float a = (float)(rng.NextDouble() * Tau);
            float spd = 120f + (float)rng.NextDouble() * (ironMode ? 420f : 310f);
            int sCol;
            if (ironMode) {
                if (i % 4 == 0) sCol = 0x52f5ff;       // Arc cyan
                else if (i % 3 == 0) sCol = 0xffcf52;  // Mark gold
                else sCol = 0xff5a28;                  // Nanotech crimson
            } else {
                sCol = (i % 4 == 0) ? 0xd8ffea : ((i % 2 == 0) ? mainRgb : Mix(mainRgb, 0x80ffb0, .55f));
            }
            sparks.Add(new Spark {
                x = c.X + (float)(rng.NextDouble() - .5) * key.cap.Width,
                y = c.Y + (float)(rng.NextDouble() - .5) * key.cap.Height * .8f,
                vx = Cos(a) * spd,
                vy = Sin(a) * spd * .72f - 75f - (float)rng.NextDouble() * 110f,
                size = 1.6f + (float)rng.NextDouble() * 3.1f,
                age = 0f,
                life = .42f + (float)rng.NextDouble() * .66f,
                phase = (float)(rng.NextDouble() * Tau),
                rgb = sCol
            });
        }
    }

    public override void Clear() {
        base.Clear();
        plumes.Clear();
        sparks.Clear();
        waves.Clear();
        lastStepMs = -1;
        emitCarry = 0;
        combo = 0;
    }

    protected override void Step() {
        base.Step();
        double prev = lastStepMs < 0 ? now : lastStepMs;
        lastStepMs = now;
        float dt = (float)Math.Max(0, Math.Min(.08, (now - prev) * .001));
        float tSec = (float)(now * .001);

        // Held keys continuously breathe rising Latverian green fire plumes!
        emitCarry += dt * 36.0;
        if (emitCarry >= 1.0 && contacts.Count > 0) {
            int emitN = Math.Min(4, (int)emitCarry);
            emitCarry -= emitN;
            int pCap = Budget.Count(MaxPlumes);
            int sCap = Budget.Count(MaxSparks);
            int mainRgb = color & 0xffffff;
            for (int cIdx = 0; cIdx < contacts.Count; cIdx++) {
                var ct = contacts[cIdx];
                if (ct.released >= 0) continue;
                for (int e = 0; e < emitN; e++) {
                    if (plumes.Count < pCap) {
                        plumes.Add(new FlamePlume {
                            x = ct.origin.X + (float)(rng.NextDouble() - .5) * ct.key.cap.Width * 1.05f,
                            y = ct.origin.Y + (float)(rng.NextDouble() - .5) * ct.key.cap.Height * .75f,
                            vx = (float)(rng.NextDouble() - .5) * 90f,
                            vy = -125f - (float)rng.NextDouble() * 130f,
                            r = 20f + (float)rng.NextDouble() * 26f,
                            age = 0f,
                            life = .45f + (float)rng.NextDouble() * .42f,
                            phase = (float)(rng.NextDouble() * Tau),
                            spin = (float)(rng.NextDouble() - .5) * 3f,
                            kind = (byte)(rng.Next(4) == 0 ? 1 : 0)
                        });
                    }
                    if (sparks.Count < sCap && rng.Next(2) == 0) {
                        sparks.Add(new Spark {
                            x = ct.origin.X + (float)(rng.NextDouble() - .5) * ct.key.cap.Width,
                            y = ct.origin.Y,
                            vx = (float)(rng.NextDouble() - .5) * 160f,
                            vy = -160f - (float)rng.NextDouble() * 150f,
                            size = 1.6f + (float)rng.NextDouble() * 2.4f,
                            age = 0f,
                            life = .38f + (float)rng.NextDouble() * .45f,
                            phase = (float)(rng.NextDouble() * Tau),
                            rgb = rng.Next(3) == 0 ? 0xdcffec : mainRgb
                        });
                    }
                }
            }
        }

        for (int i = waves.Count - 1; i >= 0; i--) {
            if (now - waves[i].birth >= waves[i].life) waves.RemoveAt(i);
        }

        for (int i = plumes.Count - 1; i >= 0; i--) {
            var p = plumes[i];
            p.age += dt;
            if (p.age >= p.life) { plumes[i] = plumes[plumes.Count - 1]; plumes.RemoveAt(plumes.Count - 1); continue; }
            // Curl-like flame turbulence drifting upward & curling smoothly
            float curlX = Sin(p.y * .018f + tSec * 4.8f + p.phase) * 78f;
            float curlY = Cos(p.x * .014f - tSec * 3.6f + p.phase) * 28f;
            p.x += (p.vx + curlX) * dt;
            p.y += (p.vy + curlY) * dt;
            p.vx *= 1f - Math.Min(.9f, dt * 2.2f);
            p.vy = p.vy * (1f - Math.Min(.9f, dt * 1.4f)) - 85f * dt;
            plumes[i] = p;
        }

        for (int i = sparks.Count - 1; i >= 0; i--) {
            var s = sparks[i];
            s.age += dt;
            if (s.age >= s.life) { sparks[i] = sparks[sparks.Count - 1]; sparks.RemoveAt(sparks.Count - 1); continue; }
            float swirl = Sin(s.phase + s.age * 13f + s.y * .02f) * 65f;
            s.x += (s.vx + swirl) * dt;
            s.y += s.vy * dt;
            s.vx *= 1f - Math.Min(.9f, dt * 1.85f);
            s.vy = s.vy * (1f - Math.Min(.9f, dt * 1.35f)) - 70f * dt;
            sparks[i] = s;
        }
    }

    protected override RectangleF SceneBounds() {
        var r = RectangleF.Empty;
        foreach (var c in contacts) r = Union(r, RectangleF.Inflate(c.key.cap, 60, 60));
        foreach (var w in waves) {
            float u = Unit((now - w.birth) / w.life);
            float rad = w.maxR * (float)Math.Sqrt(u) + 28f;
            r = Union(r, Around(w.pos, rad, rad));
        }
        foreach (var p in plumes) r = Union(r, Around(new PointF(p.x, p.y), p.r * 1.9f + 12f, p.r * 1.9f + 12f));
        foreach (var s in sparks) r = Union(r, Around(new PointF(s.x, s.y), s.size * 4f + 18f, s.size * 4f + 18f));
        return r;
    }

    void RenderLayer() {
        EnsureSprites();
        BeginLayer(ref layer, .82f);
        int mainRgb = color & 0xffffff;
        float tSec = (float)(now * .001);

        // 1. Soft atmospheric aura around active keys (no harsh geometric boxes)
        foreach (var c in contacts) {
            float fade = Fade(c);
            if (fade <= .02f) continue;
            float pulse = .82f + .18f * Sin(tSec * 9f + c.seed);
            float sz = Math.Max(c.key.cap.Width, c.key.cap.Height) * 2.15f;
            layer.StampAdd(greenPlume, c.origin.X, c.origin.Y, sz, sz * .85f, 0f, (int)(130 * fade * pulse));
            layer.StampAdd(hotCore, c.origin.X, c.origin.Y, sz * .48f, sz * .44f, 0f, (int)(95 * fade * pulse));
        }

        // 2. Organic particle shockwaves radiating smoothly across the board
        for (int i = 0; i < waves.Count; i++) {
            var w = waves[i];
            float u = Unit((now - w.birth) / w.life);
            float ease = 1f - (1f - u) * (1f - u) * (1f - u);
            float fade = (1f - u) * (1f - u);
            if (fade <= .03f) continue;
            float rad = 18f + w.maxR * ease;
            int col = w.iron ? 0x52f5ff : mainRgb;
            int segs = 28;
            float rot = tSec * 1.8f + i;
            var prev = new PointF(w.pos.X + Cos(rot) * rad, w.pos.Y + Sin(rot) * rad * .86f);
            for (int s = 1; s <= segs; s++) {
                float a = rot + s * Tau / segs;
                float wob = 1f + .06f * Sin(a * 5f + tSec * 7f);
                var cur = new PointF(w.pos.X + Cos(a) * rad * wob, w.pos.Y + Sin(a) * rad * .86f * wob);
                layer.StrokeAdd(prev, cur, col, fade * .52f, 2.8f * (1f - u * .5f));
                prev = cur;
            }
        }

        // 3. Billowing fluid green flame / nanotech fire plumes
        for (int i = 0; i < plumes.Count; i++) {
            var p = plumes[i];
            float u = Unit(p.age / p.life);
            float grow = (float)Math.Sin(Math.Min(1f, u * 1.35f) * Math.PI * .5f);
            float fade = (1f - u) * (1f - u * .45f);
            float sz = p.r * (1.25f + 1.55f * grow);
            var sp = p.kind == 1 ? hotCore : (p.kind == 2 ? goldPlume : (p.kind == 3 ? cyanPlume : greenPlume));
            int alpha = (int)((p.kind == 1 ? 155 : 135) * fade);
            if (alpha > 3) layer.StampAdd(sp, p.x, p.y, sz, sz * 1.22f, p.phase + p.spin * p.age, alpha);
        }

        // 4. Incandescent sparks & sweeping flame streaks
        for (int i = 0; i < sparks.Count; i++) {
            var s = sparks[i];
            float u = Unit(s.age / s.life);
            float alive = 1f - u;
            var head = new PointF(s.x, s.y);
            var tail = new PointF(s.x - s.vx * .042f, s.y - s.vy * .042f);
            layer.StrokeAdd(tail, head, s.rgb, alive * .95f, s.size * (.42f + .58f * alive));
            if (u < .45f) {
                float gsz = s.size * 3.8f * (1f - u);
                layer.StampAdd(hotCore, s.x, s.y, gsz, gsz, 0f, (int)(110 * alive));
            }
        }
    }

    public override unsafe void DrawDesktop(Surface.Dib dib, int w, int h, Bitmap image, Rectangle sample) {
        if (!Active) return;
        if (w != 1920 || h != 720 || RenderWorld.X != 0 || RenderWorld.Y != 0 || RenderWorld.Width != 1920 || RenderWorld.Height != 720) {
            base.DrawDesktop(dib, w, h, image, sample);
            return;
        }
        RenderLayer();
        layer.BlitTo((uint*)dib.pixels, w, h);
    }

    protected override void Paint(Graphics g, int w, int h, Bitmap image, Rectangle sample) {
        RenderLayer();
        layer.Present(g);
    }

    public void Dispose() {
        Clear();
        if (layer != null) { layer.Dispose(); layer = null; }
        if (greenPlume != null) { greenPlume.Dispose(); greenPlume = null; }
        if (hotCore != null) { hotCore.Dispose(); hotCore = null; }
        if (goldPlume != null) { goldPlume.Dispose(); goldPlume = null; }
        if (cyanPlume != null) { cyanPlume.Dispose(); cyanPlume = null; }
    }
}
