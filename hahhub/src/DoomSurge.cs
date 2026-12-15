using System;
using System.Collections.Generic;
using System.Drawing;

// Avengers: Doomsday emerald arcane lighting effect:
// glowing keycap rune halos, branching green lightning arcs across adjacent keys,
// rising Latverian embers, and Iron Man Arc-Reactor cyan/gold overload on rapid combo!
internal sealed class DoomSurge : SkillScene, IDisposable {
    public const string Id = "hahhub-doomsurge";
    public const int DefaultColor = 0x18ff6d;
    public int color = DefaultColor;

    const float Tau = 6.2831853f;
    const int MaxBolts = 48;
    const int MaxEmbers = 320;

    struct Pulse {
        public LayoutKey key;
        public PointF pos;
        public float baseR;
        public double birth, life;
        public int seed;
        public bool awakened; // true when combo triggers Iron Man reveal overload
    }

    struct Bolt {
        public PointF a, b;
        public double birth, life;
        public int seed;
        public int rgb;
        public float width;
    }

    struct Ember {
        public float x, y, vx, vy, size, age, life, phase;
        public int rgb;
    }

    readonly List<Pulse> pulses = new List<Pulse>(28);
    readonly List<Bolt> bolts = new List<Bolt>(MaxBolts);
    readonly List<Ember> embers = new List<Ember>(MaxEmbers);
    readonly Random rng;

    ParticleSurface layer;
    ParticleSprite greenHalo, cyanHalo, hotCore;
    int bakedColor = -1;
    double lastStrikeMs = -1e9;
    double lastStepMs = -1;
    int combo;
    PointF lastPos;
    bool hasLastPos;

    public DoomSurge(GlassData data, Func<double> time = null) : base(data, time) {
        rng = new Random(time == null ? Guid.NewGuid().GetHashCode() : 5152026);
    }

    public override bool Active {
        get { return pulses.Count > 0 || bolts.Count > 0 || embers.Count > 0 || base.Active; }
    }

    public override bool SupportsDesktopDirect { get { return true; } }

    protected override double Tail { get { return 520; } }

    void EnsureSprites() {
        int rgb = color & 0xffffff;
        if (greenHalo != null && bakedColor == rgb) return;
        bakedColor = rgb;
        greenHalo = BakeGlow(48, rgb, Mix(rgb, 0x043018, .65f), 1.9f, .92f);
        cyanHalo = BakeGlow(48, 0x4df3ff, 0x0b4c78, 2.0f, .92f);
        hotCore = BakeGlow(28, 0xffffff, Mix(rgb, 0xe8fff0, .55f), 2.5f, 1f);
    }

    static ParticleSprite BakeGlow(int size, int innerRgb, int outerRgb, float falloff, float maxA) {
        var sp = new ParticleSprite(size, size);
        float c = (size - 1) * .5f, inv = 1f / (size * .5f);
        for (int y = 0; y < size; y++) {
            float dy = (y - c) * inv;
            for (int x = 0; x < size; x++) {
                float dx = (x - c) * inv;
                float r = (float)Math.Sqrt(dx * dx + dy * dy);
                if (r >= 1f) continue;
                float f = (float)Math.Pow(1f - r, falloff);
                int rgb = Mix(innerRgb, outerRgb, Math.Min(1f, r * 1.15f));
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
        bool awakened = combo >= 5; // Rapid typing cracks Doom's mask -> Iron Man Arc-Reactor cyan & gold surge!
        var c = Center(key.cap);
        float baseR = Math.Max(key.cap.Width, key.cap.Height) * .58f + 16f;
        int seed = NextSeed();

        if (pulses.Count >= 24) pulses.RemoveAt(0);
        pulses.Add(new Pulse {
            key = key, pos = c, baseR = baseR,
            birth = t, life = awakened ? 760 : 680,
            seed = seed, awakened = awakened
        });

        int mainRgb = color & 0xffffff;
        // 1. Chain lightning bolt to previous struck key if nearby
        if (hasLastPos && t - lastStrikeMs < 720) {
            float d = Distance(lastPos, c);
            if (d > 24f && d < 560f) {
                AddBolt(lastPos, c, t, 280, seed + 17, awakened ? 0x4df3ff : mainRgb, 2.3f);
            }
        }
        // 2. Branching arcane lightning radiating from keycap
        int branches = Budget.Count(awakened ? 5 : 3);
        for (int i = 0; i < branches; i++) {
            float a = (float)(rng.NextDouble() * Tau);
            float len = baseR * (1.25f + (float)rng.NextDouble() * 1.15f);
            var end = new PointF(c.X + Cos(a) * len, c.Y + Sin(a) * len);
            int bCol = (awakened && i % 2 == 0) ? 0x4df3ff : mainRgb;
            AddBolt(c, end, t, 210 + rng.Next(130), seed + i * 31, bCol, 1.65f);
        }

        // 3. Rising emerald mystic flames + Iron Man gold/cyan overload sparks
        int emCount = Budget.Count(awakened ? 22 : 14);
        int emCap = Budget.Count(MaxEmbers);
        for (int i = 0; i < emCount; i++) {
            if (embers.Count >= emCap) embers.RemoveAt(0);
            float a = (float)(rng.NextDouble() * Tau);
            float spd = 55f + (float)rng.NextDouble() * (awakened ? 210f : 145f);
            int eCol;
            if (awakened && i % 3 == 0) eCol = 0x4df3ff;       // Arc Reactor cyan
            else if (awakened && i % 5 == 0) eCol = 0xffc857;  // Mark armor gold
            else eCol = (i % 2 == 0) ? mainRgb : Mix(mainRgb, 0xd4ffe4, .55f);
            embers.Add(new Ember {
                x = c.X + (float)(rng.NextDouble() - .5) * key.cap.Width * .9f,
                y = c.Y + (float)(rng.NextDouble() - .5) * key.cap.Height * .75f,
                vx = Cos(a) * spd,
                vy = Sin(a) * spd - 65f - (float)rng.NextDouble() * 55f,
                size = 2.0f + (float)rng.NextDouble() * 3.4f,
                age = 0f, life = .42f + (float)rng.NextDouble() * .48f,
                phase = (float)(rng.NextDouble() * Tau),
                rgb = eCol
            });
        }

        lastStrikeMs = t;
        lastPos = c;
        hasLastPos = true;
    }

    void AddBolt(PointF a, PointF b, double birth, double life, int seed, int rgb, float width) {
        if (bolts.Count >= MaxBolts) bolts.RemoveAt(0);
        bolts.Add(new Bolt { a = a, b = b, birth = birth, life = life, seed = seed, rgb = rgb, width = width });
    }

    public override void Clear() {
        base.Clear();
        pulses.Clear();
        bolts.Clear();
        embers.Clear();
        lastStepMs = -1;
        combo = 0;
        hasLastPos = false;
    }

    protected override void Step() {
        base.Step();
        double prev = lastStepMs < 0 ? now : lastStepMs;
        lastStepMs = now;
        float dt = (float)Math.Max(0, Math.Min(.08, (now - prev) * .001));

        for (int i = pulses.Count - 1; i >= 0; i--) {
            if (now - pulses[i].birth >= pulses[i].life) pulses.RemoveAt(i);
        }
        for (int i = bolts.Count - 1; i >= 0; i--) {
            if (now - bolts[i].birth >= bolts[i].life) bolts.RemoveAt(i);
        }
        for (int i = embers.Count - 1; i >= 0; i--) {
            var e = embers[i];
            e.age += dt;
            if (e.age >= e.life) { embers[i] = embers[embers.Count - 1]; embers.RemoveAt(embers.Count - 1); continue; }
            e.x += (e.vx + Sin(e.phase + e.age * 11f) * 34f) * dt;
            e.y += e.vy * dt;
            e.vx *= 1f - Math.Min(.9f, dt * 2.4f);
            e.vy = e.vy * (1f - Math.Min(.9f, dt * 1.6f)) - 42f * dt; // mystic flames drift upward
            embers[i] = e;
        }
    }

    protected override RectangleF SceneBounds() {
        var r = RectangleF.Empty;
        foreach (var c in contacts) r = Union(r, RectangleF.Inflate(c.key.cap, 52, 52));
        foreach (var p in pulses) r = Union(r, Around(p.pos, p.baseR * 2.1f + 24f, p.baseR * 2.1f + 24f));
        foreach (var b in bolts) {
            r = Union(r, RectangleF.FromLTRB(Math.Min(b.a.X, b.b.X) - 32, Math.Min(b.a.Y, b.b.Y) - 32, Math.Max(b.a.X, b.b.X) + 32, Math.Max(b.a.Y, b.b.Y) + 32));
        }
        foreach (var e in embers) r = Union(r, Around(new PointF(e.x, e.y), e.size * 3f + 12f, e.size * 3f + 12f));
        return r;
    }

    void DrawRunePolygon(PointF c, float r, int sides, float rot, int rgb, float alpha, float width) {
        if (alpha <= .02f || r < 4f) return;
        var prev = new PointF(c.X + Cos(rot) * r, c.Y + Sin(rot) * r);
        for (int i = 1; i <= sides; i++) {
            float a = rot + i * Tau / sides;
            var cur = new PointF(c.X + Cos(a) * r, c.Y + Sin(a) * r);
            layer.StrokeAdd(prev, cur, rgb, alpha, width);
            prev = cur;
        }
    }

    void DrawKeycapGlow(RectangleF cap, int rgb, float alpha) {
        if (alpha <= .02f) return;
        var tl = new PointF(cap.Left, cap.Top);
        var tr = new PointF(cap.Right, cap.Top);
        var br = new PointF(cap.Right, cap.Bottom);
        var bl = new PointF(cap.Left, cap.Bottom);
        int hot = Mix(rgb, 0xffffff, .68f);
        layer.StrokeAdd(tl, tr, rgb, alpha * .75f, 3.6f);
        layer.StrokeAdd(tr, br, rgb, alpha * .75f, 3.6f);
        layer.StrokeAdd(br, bl, rgb, alpha * .75f, 3.6f);
        layer.StrokeAdd(bl, tl, rgb, alpha * .75f, 3.6f);
        layer.StrokeAdd(tl, tr, hot, alpha * .92f, 1.3f);
        layer.StrokeAdd(tr, br, hot, alpha * .92f, 1.3f);
        layer.StrokeAdd(br, bl, hot, alpha * .92f, 1.3f);
        layer.StrokeAdd(bl, tl, hot, alpha * .92f, 1.3f);
    }

    void DrawJaggedBolt(Bolt b, float u) {
        float fade = (1f - u) * (1f - u);
        if (fade <= .03f) return;
        float dx = b.b.X - b.a.X, dy = b.b.Y - b.a.Y;
        float dist = (float)Math.Sqrt(dx * dx + dy * dy);
        if (dist < 4f) return;
        float nx = -dy / dist, ny = dx / dist;
        int segs = Math.Max(4, Math.Min(12, (int)(dist / 26f)));
        int tick = (int)(now / 38.0);
        var prev = b.a;
        int coreRgb = Mix(b.rgb, 0xffffff, .75f);
        for (int i = 1; i <= segs; i++) {
            float t = i / (float)segs;
            float env = Sin(t * Math.PI);
            float jag = i == segs ? 0f : (Noise(b.seed + tick * 7, i) - .5f) * Math.Min(36f, dist * .28f) * env;
            var cur = new PointF(b.a.X + dx * t + nx * jag, b.a.Y + dy * t + ny * jag);
            layer.StrokeAdd(prev, cur, b.rgb, fade * .72f, b.width * 2.2f);
            layer.StrokeAdd(prev, cur, coreRgb, fade, b.width * .95f);
            prev = cur;
        }
    }

    void RenderLayer() {
        EnsureSprites();
        BeginLayer(ref layer, .86f);
        int mainRgb = color & 0xffffff;
        int brightGreen = Mix(mainRgb, 0xdfffec, .55f);
        float tSec = (float)(now * .001);

        // 1. Held keycaps continuously pulse with emerald arcane border glow
        foreach (var c in contacts) {
            float fade = Fade(c);
            if (fade <= .02f) continue;
            float breath = .75f + .25f * Sin(tSec * 8f + c.seed);
            DrawKeycapGlow(c.key.cap, mainRgb, fade * breath * .82f);
        }

        // 2. Expanding Doom arcane hex-runes & Iron Man cyan reactor overload rings
        for (int i = 0; i < pulses.Count; i++) {
            var p = pulses[i];
            float u = Unit((now - p.birth) / p.life);
            float ease = 1f - (1f - u) * (1f - u) * (1f - u);
            float fade = (1f - u) * (1f - u * .45f);
            float rOuter = p.baseR * (.55f + 1.15f * ease);
            float rInner = rOuter * .74f;
            float spin = tSec * 2.4f + (p.seed & 15);
            int ringRgb = p.awakened ? 0x4df3ff : mainRgb;
            int coreRgb = p.awakened ? 0xfff0b8 : brightGreen;

            // Ambient bloom behind keycap
            float bloom = p.baseR * (1.5f + .9f * ease);
            layer.StampAdd(p.awakened ? cyanHalo : greenHalo, p.pos.X, p.pos.Y, bloom, bloom, 0f, (int)(145 * fade));

            // Dual counter-rotating mystical runes (triangle + hexagon / octagram)
            DrawRunePolygon(p.pos, rOuter, 6, spin, ringRgb, fade * .88f, 1.9f);
            DrawRunePolygon(p.pos, rInner, 3, -spin * 1.4f, coreRgb, fade * .78f, 1.4f);
            DrawRunePolygon(p.pos, rInner, 3, -spin * 1.4f + (float)(Math.PI / 3.0), ringRgb, fade * .68f, 1.25f);

            // Expanding crisp energy circle
            int circSegs = 20;
            var prev = new PointF(p.pos.X + Cos(spin) * rOuter * 1.12f, p.pos.Y + Sin(spin) * rOuter * 1.12f);
            for (int s = 1; s <= circSegs; s++) {
                float a = spin + s * Tau / circSegs;
                var cur = new PointF(p.pos.X + Cos(a) * rOuter * 1.12f, p.pos.Y + Sin(a) * rOuter * 1.12f);
                if ((s & 1) == 0) layer.StrokeAdd(prev, cur, coreRgb, fade * .75f, 1.4f);
                prev = cur;
            }
            if (p.awakened) DrawKeycapGlow(p.key.cap, 0x4df3ff, fade * .95f);
        }

        // 3. Jagged emerald / cyan lightning bolts
        for (int i = 0; i < bolts.Count; i++) {
            var b = bolts[i];
            DrawJaggedBolt(b, Unit((now - b.birth) / b.life));
        }

        // 4. Rising mystic flames & sparks
        for (int i = 0; i < embers.Count; i++) {
            var e = embers[i];
            float u = Unit(e.age / e.life);
            float alive = 1f - u;
            var head = new PointF(e.x, e.y);
            var tail = new PointF(e.x - e.vx * .036f, e.y - e.vy * .036f);
            layer.StrokeAdd(tail, head, e.rgb, alive * .95f, e.size * (.45f + .55f * alive));
            if (u < .45f) {
                float gsz = e.size * 4.2f * (1f - u);
                layer.StampAdd(hotCore, e.x, e.y, gsz, gsz, 0f, (int)(135 * alive));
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
        if (greenHalo != null) { greenHalo.Dispose(); greenHalo = null; }
        if (cyanHalo != null) { cyanHalo.Dispose(); cyanHalo = null; }
        if (hotCore != null) { hotCore.Dispose(); hotCore = null; }
    }
}
