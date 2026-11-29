using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal struct WormholeTarget {
    public int Id;
    public Rectangle ScreenBounds;
    public Rectangle Viewport;
    public float Angle, Swept, Fade, RunesScale, SparksScale;
    public int Color, Seed;
    public int BudgetLevel;
    public ParticleSprite ContentSprite;
    public Rectangle ContentBounds;
    public float ContentOpacity;
}

// Click-through, topmost layered overlay drawn at the matching viewport on the other display(s)
// so a portal opened on the keyboard screen visibly tears open a live wormhole on the target monitor.
// Uses WDA_EXCLUDEFROMCAPTURE to prevent recursive picture-in-picture capture feedback.
internal sealed class WormholeOverlay : NativeWindow, IDisposable {
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct Blend { public byte op, flags, opacity, alpha; }
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref Point p, ref Size size, IntPtr dc, ref Point origin, uint key, ref Blend blend, uint flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int command);
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);

    const float Tau = 6.2831853f;
    const int MaxSparksCap = 540;

    struct WormSpark {
        public float x, y, px, py, vx, vy;
        public float age, life, width, flicker, heat;
        public int baseRgb, hotRgb, brightRgb, emberRgb;
        public bool isCore;
    }

    readonly List<WormSpark> sparks = new List<WormSpark>(MaxSparksCap);
    readonly Dictionary<int, float> emitCarryById = new Dictionary<int, float>();
    readonly List<int> staleIds = new List<int>();
    Surface.Dib buffer;
    Size bufSize;
    ParticleSurface layer;
    float layerScale;
    ParticleSprite haloSprite, hotSprite;
    int bakedColor = -1;
    uint rngState = 0x9e3779b9u;
    double lastRenderMs = -1;
    bool shown, affinitySet;
    internal bool Headless { get; set; }

    public void Hide() {
        if (shown && Handle != IntPtr.Zero) { ShowWindow(Handle, 0); shown = false; }
        sparks.Clear();
        emitCarryById.Clear();
        lastRenderMs = -1;
        ReleaseBuffer();
    }

    void ReleaseBuffer() {
        if (buffer != null) { buffer.Dispose(); buffer = null; }
        if (layer != null) { layer.Dispose(); layer = null; }
        bufSize = Size.Empty;
        layerScale = 0f;
    }

    float NextF() {
        uint x = rngState;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        rngState = x;
        return (x & 0xffffffu) * (1f / 16777216f);
    }

    static int Mix(int a, int b, float t) {
        float s = 1f - t;
        return ((int)(((a >> 16) & 255) * s + ((b >> 16) & 255) * t) << 16)
             | ((int)(((a >> 8) & 255) * s + ((b >> 8) & 255) * t) << 8)
             | (int)((a & 255) * s + (b & 255) * t);
    }

    void EnsureSprites(int rgb) {
        rgb &= 0xffffff;
        if (haloSprite != null && bakedColor == rgb) return;
        bakedColor = rgb;
        int hot = Mix(rgb, 0xfff8dc, .76f);
        int deep = Mix(rgb, 0x6b1404, .48f);
        haloSprite = BakeRadial(36, rgb, deep, 1.85f, .92f);
        hotSprite = BakeRadial(24, 0xffffff, hot, 2.50f, 1f);
    }

    static ParticleSprite BakeRadial(int size, int innerRgb, int outerRgb, float falloff, float maxAlpha) {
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
                int a = Math.Min(255, Math.Max(0, (int)(f * maxAlpha * 255f)));
                int cr = ((rgb >> 16) & 255) * a / 255;
                int cg = ((rgb >> 8) & 255) * a / 255;
                int cb = (rgb & 255) * a / 255;
                sp.data[y * size + x] = (uint)((a << 24) | (cr << 16) | (cg << 8) | cb);
            }
        }
        return sp;
    }

    static float Noise(int seed, int i) {
        unchecked { uint v = (uint)(seed * 73856093 + i * 19349663); v ^= v >> 16; v *= 0x7feb352d; v ^= v >> 15; return (v & 65535) / 65535f; }
    }

    static PointF RingPoint(PointF center, float radius, float theta, float seedPhase, float time, float wobble) {
        float w = (float)(Math.Sin(theta * 5f + time * 7.5f + seedPhase) * .55
                        + Math.Sin(theta * 11f - time * 11f + seedPhase * 1.7f) * .30
                        + Math.Sin(theta * 19f + time * 15f) * .15);
        float r = radius + w * wobble;
        return new PointF(center.X + (float)Math.Cos(theta) * r, center.Y + (float)Math.Sin(theta) * r);
    }

    static bool NearRect(Rectangle r, float x, float y, float pad) {
        return x >= r.Left - pad && x <= r.Right + pad && y >= r.Top - pad && y <= r.Bottom + pad;
    }

    void EmitWormSpark(Rectangle world, PointF center, float radius, float theta, float speedBoost, bool leadHot,
                       int baseRgb, int hotRgb, int brightRgb, int emberRgb, int sparkCap) {
        if (sparks.Count >= sparkCap) {
            if (sparks.Count == 0) return;
            sparks.RemoveAt(0);
        }
        float cos = (float)Math.Cos(theta), sin = (float)Math.Sin(theta);
        float radialJitter = (NextF() - .5f) * (leadHot ? 8f : 14f);
        float px = center.X + cos * (radius + radialJitter);
        float py = center.Y + sin * (radius + radialJitter);
        if (!NearRect(world, px, py, 120f)) return;
        float outward = .15f + NextF() * .42f;
        float tx = -sin + cos * outward;
        float ty = cos + sin * outward;
        float inv = 1f / (float)Math.Sqrt(tx * tx + ty * ty);
        tx *= inv; ty *= inv;

        float speed = (leadHot ? (320f + NextF() * 480f) : (190f + NextF() * 380f)) * speedBoost;
        bool longFlyer = NextF() < .26f;
        if (longFlyer) speed *= 1.38f;
        float life = longFlyer ? (.30f + NextF() * .38f) : (leadHot ? (.22f + NextF() * .34f) : (.18f + NextF() * .36f));
        float w = leadHot ? (1.85f + NextF() * 1.55f) : (1.25f + NextF() * 1.35f);
        sparks.Add(new WormSpark {
            x = px, y = py, px = px, py = py,
            vx = tx * speed, vy = ty * speed,
            age = 0f, life = life, width = w,
            flicker = NextF() * Tau,
            heat = leadHot ? 1f : (.82f + NextF() * .18f),
            baseRgb = baseRgb, hotRgb = hotRgb, brightRgb = brightRgb, emberRgb = emberRgb,
            isCore = (leadHot && NextF() < .64f) || longFlyer
        });
    }

    static uint Dim(uint c, uint k) {
        return (((c & 0xff00ff) * k >> 8) & 0xff00ff) | ((((c >> 8) & 0xff00ff) * k) & 0xff00ff00);
    }

    static unsafe void BlitSprite1to1(ParticleSprite sprite, Rectangle bounds, Rectangle world, uint* dstPixels, int dstW, int dstH, bool overwrite) {
        if (sprite == null || bounds.IsEmpty) return;
        int validW = Math.Min(sprite.w, bounds.Width);
        int validH = Math.Min(sprite.h, bounds.Height);
        int ox = bounds.X - world.X, oy = bounds.Y - world.Y;
        int sx0 = Math.Max(0, -ox), sy0 = Math.Max(0, -oy);
        int sx1 = Math.Min(validW, dstW - ox), sy1 = Math.Min(validH, dstH - oy);
        if (sx0 >= sx1 || sy0 >= sy1) return;
        int sw = sprite.w;
        int copyCols = sx1 - sx0;
        long copyBytes = (long)copyCols * 4L;
        fixed (uint* src = sprite.data) {
            if (overwrite) {
                for (int sy = sy0; sy < sy1; sy++) {
                    Buffer.MemoryCopy(src + sy * sw + sx0, dstPixels + (oy + sy) * dstW + ox + sx0, copyBytes, copyBytes);
                }
                return;
            }
            for (int sy = sy0; sy < sy1; sy++) {
                uint* sRow = src + sy * sw;
                uint* dRow = dstPixels + (oy + sy) * dstW + ox;
                for (int sx = sx0; sx < sx1; sx++) {
                    uint pix = sRow[sx];
                    if (pix == 0) continue;
                    uint a = pix >> 24;
                    dRow[sx] = a == 255 || dRow[sx] == 0 ? pix : pix + Dim(dRow[sx], 256 - a);
                }
            }
        }
    }

    public void Render(IList<WormholeTarget> targets, double nowMs) {
        if (targets == null || targets.Count == 0) { Hide(); return; }

        double dtMs = lastRenderMs < 0 || nowMs < lastRenderMs ? 16.0 : Math.Min(48.0, Math.Max(0.0, nowMs - lastRenderMs));
        lastRenderMs = nowMs;
        float dt = (float)(dtMs * .001);
        if (dt <= 0f) dt = 1f / 60f;

        // Compute tight bounding box across all active wormholes (clamped per screen, padded for flying sparks).
        Rectangle union = Rectangle.Empty;
        int minBudget = 3;
        for (int i = 0; i < targets.Count; i++) {
            var t = targets[i];
            if (t.Viewport.IsEmpty || t.Fade <= .02f) continue;
            if (t.BudgetLevel < minBudget) minBudget = t.BudgetLevel;
            int radiusEst = Math.Min(t.Viewport.Width, t.Viewport.Height) / 2;
            int pad = Math.Min(112, 72 + radiusEst / 10);
            var padded = Rectangle.Inflate(t.Viewport, pad, pad);
            padded = Rectangle.Intersect(t.ScreenBounds, padded);
            if (padded.IsEmpty) continue;
            union = union.IsEmpty ? padded : Rectangle.Union(union, padded);
        }
        if (union.IsEmpty || union.Width < 16 || union.Height < 16) { Hide(); return; }

        // Quantize window box slightly (32 px) to avoid resizing the DIB on every single frame.
        int qx = union.Left & ~31, qy = union.Top & ~31;
        int qw = ((union.Right - qx + 63) & ~63);
        int qh = ((union.Bottom - qy + 63) & ~63);
        var world = new Rectangle(qx, qy, qw, qh);

        if (!Headless && Handle == IntPtr.Zero) {
            // WS_POPUP | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST
            CreateHandle(new CreateParams {
                Caption = "HAHHAN Wormhole",
                Style = unchecked((int)0x80000000),
                ExStyle = 0x080800a8
            });
            affinitySet = SetWindowDisplayAffinity(Handle, 0x11); // WDA_EXCLUDEFROMCAPTURE
        }

        if (bufSize != world.Size || buffer == null) {
            ReleaseBuffer();
            bufSize = world.Size;
            buffer = new Surface.Dib(bufSize, PixelFormat.Format32bppPArgb);
        }

        // Dynamic rasterization scale keeps CPU cost bounded even for huge 350% portals at 60 FPS.
        float areaPixels = (float)world.Width * world.Height;
        float targetBudgetPixels = minBudget >= 3 ? 420000f : minBudget == 2 ? 320000f : 220000f;
        float scale = (float)Math.Sqrt(targetBudgetPixels / Math.Max(1f, areaPixels));
        scale = Math.Max(.36f, Math.Min(.76f, scale));
        // Quantize scale to avoid rebuilding ParticleSurface on tiny window jitter.
        scale = (float)Math.Round(scale * 20f) / 20f;
        if (layer == null || layer.World != world || Math.Abs(layerScale - scale) > .06f) {
            if (layer != null) layer.Dispose();
            layer = new ParticleSurface(scale, world);
            layerScale = scale;
        }
        layer.Begin();

        // Advance physical tangential flying sparks with air drag and micro-gravity.
        float drag = (float)Math.Pow(.14, dt);
        float gravity = 185f;
        for (int i = sparks.Count - 1; i >= 0; i--) {
            var s = sparks[i];
            s.age += dt;
            if (s.age >= s.life) { sparks.RemoveAt(i); continue; }
            s.px = s.x; s.py = s.y;
            s.x += s.vx * dt;
            s.y += s.vy * dt;
            s.vx *= drag;
            s.vy = s.vy * drag + gravity * dt;
            sparks[i] = s;
        }

        int sparkCap = minBudget >= 3 ? MaxSparksCap : minBudget == 2 ? 380 : minBudget == 1 ? 240 : 130;
        float budgetRate = minBudget >= 3 ? 1f : minBudget == 2 ? .76f : minBudget == 1 ? .54f : .34f;
        if (targets.Count > 2) budgetRate *= 2.1f / targets.Count;
        float timeSec = (float)(nowMs * .001);

        bool hasNativeContent = false;
        for (int idx = 0; idx < targets.Count; idx++) {
            var t = targets[idx];
            if (!t.Viewport.IsEmpty && t.Fade > .02f && t.ContentSprite != null && !t.ContentBounds.IsEmpty && t.ContentOpacity > .03f) {
                hasNativeContent = true;
                break;
            }
        }

        // Pass 2: High-intensity welding-arc wormhole rings, intense spikes, and physical spark emission.
        for (int idx = 0; idx < targets.Count; idx++) {
            var t = targets[idx];
            if (t.Viewport.IsEmpty || t.Fade <= .02f) continue;

            int baseRgb = t.Color & 0xffffff;
            EnsureSprites(baseRgb);
            int hotRgb = Mix(baseRgb, 0xfff8dc, .82f);
            int brightRgb = Mix(baseRgb, 0xffd27a, .45f);
            int emberRgb = Mix(baseRgb, 0x7c1504, .62f);

            var center = new PointF(t.Viewport.X + t.Viewport.Width * .5f, t.Viewport.Y + t.Viewport.Height * .5f);
            float radius = Math.Max(22f, Math.Min(t.Viewport.Width, t.Viewport.Height) * .5f);
            float fade = t.Fade;
            float span = Math.Min(Tau, Math.Max(.25f, t.Swept));
            float seedPhase = Noise(t.Seed, 19) * Tau;
            bool drawing = t.Swept < Tau * .98f;
            float sparksScale = t.SparksScale > .05f ? t.SparksScale : 1f;
            float rimScale = Math.Min(1.95f, 1.0f + radius / 200f);

            // Emit real physical sparks racing off the wormhole circumference.
            float fullRing = Math.Min(1f, t.Swept / Tau);
            float circBoost = Math.Min(2.3f, .88f + radius / 130f);
            float desired = (240f + 220f * fullRing) * sparksScale * budgetRate * circBoost * fade * dt;
            int idKey = t.Id != 0 ? t.Id : t.Seed;
            float carry;
            emitCarryById.TryGetValue(idKey, out carry);
            carry += desired;
            int emitN = Math.Min(36, (int)carry);
            carry -= emitN;
            emitCarryById[idKey] = carry;
            float speedBoost = Math.Min(1.9f, .95f + radius / 240f);
            for (int e = 0; e < emitN; e++) {
                bool atTip = fullRing < .95f || NextF() < .38f;
                float theta = atTip
                    ? t.Angle - NextF() * Math.Min(span, 1.25f)
                    : t.Angle - NextF() * span;
                EmitWormSpark(world, center, radius, theta, speedBoost, atTip, baseRgb, hotRgb, brightRgb, emberRgb, sparkCap);
            }

            int rawSteps = Math.Max(18, Math.Min(76, (int)(span * radius / 12f)));
            int arcSteps = Math.Max(14, (int)(rawSteps * (.55f + .45f * budgetRate)));

            // 1. Tight, crackling rim halo seated closely to the accretion-blurred disc edge.
            int haloCount = Math.Max(10, arcSteps / 2);
            float haloSize = Math.Min(48f, 20f + radius * .09f);
            for (int i = 0; i <= haloCount; i++) {
                float u = i / (float)haloCount;
                float theta = t.Angle - (1f - u) * span;
                float pulse = drawing ? (.28f + .72f * u * u) : (.72f + .28f * (float)Math.Sin(u * Tau * 2f + timeSec * 14f));
                var pt = RingPoint(center, radius, theta, seedPhase, timeSec, 2.4f);
                if (!NearRect(world, pt.X, pt.Y, haloSize)) continue;
                int op = (int)(92 * fade * pulse);
                if (op > 4) layer.StampAdd(haloSprite, pt.X, pt.Y, haloSize, haloSize, 0f, op);
            }

            // 2. Three braided incandescent spark-strands + 4th crackling white-hot welding arc filament.
            for (int strand = 0; strand < 3; strand++) {
                float rOff = (strand - 1) * Math.Min(12f, 3.4f + radius * .018f);
                float wob = (3.0f + strand * 1.6f) * Math.Min(1.65f, rimScale);
                float sPhase = seedPhase + strand * 2.13f;
                int sColor = strand == 1 ? hotRgb : (strand == 0 ? brightRgb : baseRgb);
                float sWidth = (strand == 1 ? 2.6f : 1.75f) * Math.Min(1.45f, rimScale);
                float sBaseAlpha = strand == 1 ? .96f : .74f;

                var prevPt = RingPoint(center, radius + rOff, t.Angle - span, sPhase, timeSec, wob);
                for (int i = 1; i <= arcSteps; i++) {
                    float u = i / (float)arcSteps;
                    float theta = t.Angle - (1f - u) * span;
                    var curPt = RingPoint(center, radius + rOff, theta, sPhase, timeSec, wob);
                    if (NearRect(world, prevPt.X, prevPt.Y, 90f) || NearRect(world, curPt.X, curPt.Y, 90f)) {
                        float crackle = .62f + .38f * (float)Math.Sin(theta * 15f - timeSec * 26f + strand * 1.9f);
                        float tail = drawing ? (.22f + .78f * u) : 1f;
                        layer.StrokeAdd(prevPt, curPt, sColor, fade * sBaseAlpha * crackle * tail, sWidth);
                        // Intermittent white-hot electric welding filament jump along the main hot strand.
                        if (strand == 1 && crackle > .88f) {
                            layer.StrokeAdd(prevPt, curPt, 0xffffff, fade * .88f * tail, sWidth * .62f);
                        }
                    }
                    prevPt = curPt;
                }
            }

            // 3. Subtle inner arcane rim ticks (keeping center clean and readable).
            if (t.RunesScale > .05f && !drawing) {
                float rTick = radius * .90f;
                float rot = -timeSec * 1.1f + Noise(t.Seed, 9) * Tau;
                float tickA = Math.Min(.68f, fade * .44f * t.RunesScale);
                for (int i = 0; i < 24; i++) {
                    float a0 = rot + i * Tau / 24f;
                    float a1 = a0 + Tau / 24f * .48f;
                    var q0 = new PointF(center.X + (float)Math.Cos(a0) * rTick, center.Y + (float)Math.Sin(a0) * rTick);
                    var q1 = new PointF(center.X + (float)Math.Cos(a1) * rTick, center.Y + (float)Math.Sin(a1) * rTick);
                    if (NearRect(world, q0.X, q0.Y, 40f) || NearRect(world, q1.X, q1.Y, 40f))
                        layer.StrokeAdd(q0, q1, brightRgb, tickA, 1.15f);
                }
            }

            // 4. High-intensity crackling welding-arc flashes, starburst needles & arc-flare halos around the rim.
            int rawWeld = Math.Min(56, Math.Max(20, (int)(span * radius / 18f)));
            int weldNodes = Math.Max(14, (int)(rawWeld * (.52f + .48f * budgetRate)));
            float sparkBoost = Math.Min(1.50f, .80f + .40f * sparksScale);
            for (int wi = 0; wi < weldNodes; wi++) {
                float u = (wi + Noise(t.Seed + wi, 51) * .72f) / weldNodes;
                if (u > 1f) u -= 1f;
                float theta = t.Angle - (1f - u) * span;
                float freq = 16f + Noise(t.Seed + wi, 53) * 28f;
                float phase = Noise(t.Seed + wi, 59) * Tau;
                float wave = Math.Max(0f, (float)Math.Sin(timeSec * freq + phase));
                float burst = wave * wave * wave;
                float spike = burst * burst * wave;
                float tail = drawing ? (.25f + .75f * u) : 1f;
                float intensity = fade * tail * sparkBoost * (.24f + .76f * burst);
                if (intensity < .15f) continue;

                float rJitter = (Noise(t.Seed + wi, 61) - .5f) * Math.Min(22f, 8f + radius * .035f);
                var pt = RingPoint(center, radius + rJitter, theta, seedPhase, timeSec, 3.0f);
                if (!NearRect(world, pt.X, pt.Y, 90f)) continue;
                float coreSz = (11f + 22f * spike) * Math.Min(1.55f, rimScale);
                layer.StampAdd(hotSprite, pt.X, pt.Y, coreSz, coreSz, 0f, Math.Min(255, (int)(255 * intensity)));

                if (burst > .34f) {
                    float bloomSz = (24f + 34f * spike) * Math.Min(1.55f, rimScale);
                    layer.StampAdd(haloSprite, pt.X, pt.Y, bloomSz, bloomSz, 0f, Math.Min(255, (int)(195 * intensity)));
                    // Sharp welding needle rays bursting outward & tangentially from the hot arc point.
                    int rays = spike > .52f ? 5 : (spike > .28f ? 4 : 2);
                    for (int rIdx = 0; rIdx < rays; rIdx++) {
                        float rayAngle = theta + (Noise(t.Seed + wi * 11 + rIdx, 67) - .5f) * 2.9f + (rIdx % 2 == 0 ? 1.57f : -1.57f) * .42f;
                        float rayLen = (11f + 28f * spike + (rIdx == 0 ? 8f : 0f)) * Math.Min(1.5f, rimScale);
                        var q1 = new PointF(pt.X + (float)Math.Cos(rayAngle) * rayLen, pt.Y + (float)Math.Sin(rayAngle) * rayLen);
                        int rayCol = rIdx < 2 ? 0xffffff : hotRgb;
                        layer.StrokeAdd(pt, q1, rayCol, Math.Min(1f, intensity * 1.25f), (rIdx == 0 ? 1.75f : 1.30f) + spike * .9f);
                    }
                    // Super-bright welding cross-star flare on peak discharge.
                    if (spike > .58f) {
                        float crossLen = (18f + 24f * spike) * Math.Min(1.45f, rimScale);
                        float crossA = theta + .785f;
                        for (int cIdx = 0; cIdx < 2; cIdx++) {
                            float a = crossA + cIdx * 1.570796f;
                            float dx = (float)Math.Cos(a) * crossLen, dy = (float)Math.Sin(a) * crossLen;
                            layer.StrokeAdd(new PointF(pt.X - dx, pt.Y - dy), new PointF(pt.X + dx, pt.Y + dy), 0xffffff, Math.Min(1f, fade * .95f), 1.45f);
                        }
                    }
                }
            }

            // 5. Incandescent lead drawing sparks racing along the wormhole ring with starburst tips.
            int leads = t.Swept > Tau * .85f ? (radius > 190f ? 3 : 2) : 1;
            for (int l = 0; l < leads; l++) {
                float theta = t.Angle - l * (Tau / leads);
                var tip = RingPoint(center, radius, theta, seedPhase, timeSec, 1.8f);
                if (!NearRect(world, tip.X, tip.Y, 90f)) continue;
                float tipSize = (l == 0 ? 40f : 28f) * Math.Min(1.55f, rimScale);
                layer.StampAdd(haloSprite, tip.X, tip.Y, tipSize * 1.6f, tipSize * 1.6f, 0f, (int)(200 * fade));
                layer.StampAdd(hotSprite, tip.X, tip.Y, tipSize, tipSize, 0f, (int)(255 * fade));
                if (l == 0) {
                    float starR = (16f + 10f * (float)Math.Sin(timeSec * 38f)) * Math.Min(1.4f, rimScale);
                    for (int k = 0; k < 2; k++) {
                        float a = theta + k * 1.570796f;
                        float dx = (float)Math.Cos(a) * starR, dy = (float)Math.Sin(a) * starR;
                        layer.StrokeAdd(new PointF(tip.X - dx, tip.Y - dy), new PointF(tip.X + dx, tip.Y + dy), 0xffffff, fade * .92f, 1.5f);
                    }
                }
            }
        }

        // Prune stale emission counters if many portals opened over time.
        if (emitCarryById.Count > targets.Count + 8) {
            staleIds.Clear();
            foreach (var k in emitCarryById.Keys) {
                bool alive = false;
                for (int i = 0; i < targets.Count; i++) if ((targets[i].Id != 0 ? targets[i].Id : targets[i].Seed) == k) { alive = true; break; }
                if (!alive) staleIds.Add(k);
            }
            for (int i = 0; i < staleIds.Count; i++) emitCarryById.Remove(staleIds[i]);
        }

        // Pass 3: Render physical velocity-stretched flying sparks with hot-white heads & ember cooling tails.
        for (int i = 0; i < sparks.Count; i++) {
            var s = sparks[i];
            float u = s.age / s.life;
            if (u >= 1f) continue;
            float alive = 1f - u;
            float flicker = .74f + .26f * (float)Math.Sin(s.age * 52f + s.flicker);
            float alpha = alive * alive * s.heat * flicker;
            if (alpha <= .02f) continue;

            int rgb;
            if (u < .24f) rgb = Mix(s.isCore ? 0xffffff : s.hotRgb, s.brightRgb, u / .24f);
            else if (u < .64f) rgb = Mix(s.brightRgb, s.baseRgb, (u - .24f) / .40f);
            else rgb = Mix(s.baseRgb, s.emberRgb, (u - .64f) / .36f);

            float dx = s.x - s.px, dy = s.y - s.py;
            float streak = s.isCore ? 2.85f : 2.30f;
            var tail = new PointF(s.x - dx * streak, s.y - dy * streak);
            var head = new PointF(s.x, s.y);
            layer.StrokeAdd(tail, head, rgb, Math.Min(1f, alpha * 1.22f), s.width);

            if (s.isCore && u < .48f) {
                float glow = (6.5f + s.width * 2.4f) * (1f - u);
                layer.StampAdd(hotSprite, s.x, s.y, glow, glow, 0f, Math.Min(255, (int)(195 * alpha)));
            }
        }

        unsafe {
            uint* dst = (uint*)buffer.pixels;
            if (hasNativeContent) {
                int total = bufSize.Width * bufSize.Height;
                ulong* p64 = (ulong*)dst;
                int pairs = total >> 1;
                for (int i = 0; i < pairs; i++) p64[i] = 0;
                if ((total & 1) != 0) dst[total - 1] = 0;
                bool firstContent = true;
                for (int idx = 0; idx < targets.Count; idx++) {
                    var t = targets[idx];
                    if (t.Viewport.IsEmpty || t.Fade <= .02f || t.ContentSprite == null || t.ContentBounds.IsEmpty || t.ContentOpacity <= .03f) continue;
                    BlitSprite1to1(t.ContentSprite, t.ContentBounds, world, dst, bufSize.Width, bufSize.Height, firstContent);
                    firstContent = false;
                }
                layer.BlitOverTo(dst, bufSize.Width, bufSize.Height);
            } else {
                layer.BlitTo(dst, bufSize.Width, bufSize.Height);
            }
        }

        if (!Headless) {
            var pos = world.Location;
            var display = world.Size;
            var origin = Point.Empty;
            var blend = new Blend { opacity = 255, alpha = 1 };
            UpdateLayeredWindow(Handle, IntPtr.Zero, ref pos, ref display, buffer.dc, ref origin, 0, ref blend, 2);
            if (!shown) {
                ShowWindow(Handle, 4); // SW_SHOWNOACTIVATE
                shown = true;
                if (!affinitySet) affinitySet = SetWindowDisplayAffinity(Handle, 0x11);
            }
        }
    }

    public void Dispose() {
        Hide();
        if (Handle != IntPtr.Zero) DestroyHandle();
    }
}
