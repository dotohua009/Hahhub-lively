using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

// Playful cartoon onomatopoeia bubbles, jelly shockwave rings & comic stickers
// zoned Left / Center / Right to pair with dynamic character wallpapers (e.g. Chiikawa Trio) and audio packs.
internal sealed class MemePop : SkillScene, IDisposable {
    public const string Id = "hahhub-memepop";

    struct PopBubble {
        public float x, y, vx, vy, angle, spin, scale;
        public double birth, life;
        public int zone;
        public string word;
        public bool crazy;
    }

    struct RingWave {
        public float x, y, maxR;
        public double birth, life;
        public int rgb;
        public bool doubled;
    }

    struct Sticker {
        public float x, y, vx, vy, size, angle, spin;
        public double birth, life;
        public int kind; // 0=star, 1=note, 2=sparkle, 3=bang
        public int zone;
    }

    const int MaxBubbles = 28;
    const int MaxRings = 24;
    const int MaxStickers = 220;

    readonly List<PopBubble> bubbles = new List<PopBubble>(MaxBubbles);
    readonly List<RingWave> rings = new List<RingWave>(MaxRings);
    readonly List<Sticker> stickers = new List<Sticker>(MaxStickers);
    readonly Dictionary<string, ParticleSprite> wordCache = new Dictionary<string, ParticleSprite>(StringComparer.Ordinal);
    readonly Random rng;

    ParticleSurface layer;
    ParticleSprite[,] stickerSprites; // [zone, kind]
    ParticleSprite[] ringGlows;
    string loadedPackId;
    int[] zoneRgb = { 0xff9ec7, 0x6ec6ff, 0xffd94a };
    int[] zoneStroke = { 0xd94b8a, 0x2a7ec9, 0xd97a16 };
    string[][] zoneWords = {
        new[] { "哇!", "咿呀~", "唔唔!", "呜呜..." },
        new[] { "Oi!", "哈?!", "好耶!", "会顺利的!" },
        new[] { "呀哈!!", "乌拉!!", "哈?!", "噗噜噜!" }
    };
    double lastStrikeMs = -1e9;
    int combo;
    double lastStepMs = -1;
    string packId = "chiikawa";

    public string PackId {
        get { return packId; }
        set {
            string next = string.IsNullOrEmpty(value) || value == "effect" ? "chiikawa" : value;
            if (!string.Equals(packId, next, StringComparison.OrdinalIgnoreCase)) {
                packId = next;
                loadedPackId = null;
            }
        }
    }

    public MemePop(GlassData data, Func<double> time = null) : base(data, time) {
        rng = new Random(time == null ? Guid.NewGuid().GetHashCode() : 73913);
    }

    public override bool Active {
        get { return bubbles.Count > 0 || rings.Count > 0 || stickers.Count > 0 || base.Active; }
    }

    public override bool SupportsDesktopDirect { get { return true; } }

    void EnsurePackVisuals() {
        if (loadedPackId == packId && stickerSprites != null) return;
        loadedPackId = packId;
        var meta = SoundEngine.ReadPackMeta(packId);
        if (meta != null && meta.zones != null && meta.zones.Length >= 3) {
            for (int z = 0; z < 3; z++) {
                var zm = meta.zones[z];
                if (zm == null) continue;
                int c = ParseHex(zm.color, zoneRgb[z]);
                zoneRgb[z] = c;
                zoneStroke[z] = Mix(c, 0x261a2e, .48f);
                if (zm.words != null && zm.words.Length > 0) zoneWords[z] = zm.words;
            }
        }
        ClearSpriteCache();
        BuildStickers();
    }

    static int ParseHex(string hex, int fallback) {
        if (string.IsNullOrEmpty(hex)) return fallback;
        hex = hex.Trim().TrimStart('#');
        int v;
        if (hex.Length == 6 && int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out v))
            return v & 0xffffff;
        return fallback;
    }

    void ClearSpriteCache() {
        foreach (var sp in wordCache.Values) sp.Dispose();
        wordCache.Clear();
        if (stickerSprites != null) {
            foreach (var sp in stickerSprites) if (sp != null) sp.Dispose();
            stickerSprites = null;
        }
        if (ringGlows != null) {
            foreach (var sp in ringGlows) if (sp != null) sp.Dispose();
            ringGlows = null;
        }
    }

    void BuildStickers() {
        stickerSprites = new ParticleSprite[3, 4];
        ringGlows = new ParticleSprite[3];
        for (int z = 0; z < 3; z++) {
            int fillRgb = zoneRgb[z], edgeRgb = zoneStroke[z];
            // Soft ring/blob glow
            var rg = new ParticleSprite(64, 64);
            for (int y = 0; y < 64; y++) for (int x = 0; x < 64; x++) {
                float u = (x - 31.5f) / 31.5f, v = (y - 31.5f) / 31.5f;
                float r = (float)Math.Sqrt(u * u + v * v);
                if (r >= 1f) continue;
                float ring = (float)Math.Exp(-Math.Pow((r - .76f) * 11f, 2));
                float fill = Math.Max(0f, 1f - r * 1.15f) * .22f;
                float a = Unit(ring * .95f + fill);
                int col = Mix(fillRgb, 0xffffff, ring * .55f);
                int ai = (int)(a * 255);
                rg.data[y * 64 + x] = (uint)((ai << 24) | (((col >> 16 & 255) * ai / 255) << 16) | (((col >> 8 & 255) * ai / 255) << 8) | ((col & 255) * ai / 255));
            }
            ringGlows[z] = rg;

            for (int k = 0; k < 4; k++) {
                using (var bmp = new Bitmap(36, 36, PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bmp)) {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.Transparent);
                    if (k == 0) {
                        // 5-point puffy comic star
                        var pts = new PointF[10];
                        for (int i = 0; i < 10; i++) {
                            float rad = (i % 2 == 0) ? 14f : 6.4f;
                            double a = i * Math.PI / 5.0 - Math.PI / 2.0;
                            pts[i] = new PointF(18f + (float)Math.Cos(a) * rad, 18f + (float)Math.Sin(a) * rad);
                        }
                        using (var p = new Pen(Ink(edgeRgb, 1f), 3.4f) { LineJoin = LineJoin.Round })
                        using (var b = new SolidBrush(Ink(Mix(fillRgb, 0xffffff, .35f), 1f))) {
                            g.DrawPolygon(p, pts); g.FillPolygon(b, pts);
                        }
                    } else if (k == 1) {
                        // Musical note
                        using (var p = new Pen(Ink(edgeRgb, 1f), 4.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        using (var b = new SolidBrush(Ink(fillRgb, 1f))) {
                            g.DrawLine(p, 21, 25, 21, 8); g.DrawLine(p, 21, 8, 29, 12);
                            g.FillEllipse(b, 9, 20, 13, 10);
                            using (var bp = new Pen(Ink(edgeRgb, 1f), 2.2f)) g.DrawEllipse(bp, 9, 20, 13, 10);
                        }
                    } else if (k == 2) {
                        // 4-point sparkle
                        var pts = new PointF[] {
                            new PointF(18, 3), new PointF(21.5f, 14.5f), new PointF(33, 18), new PointF(21.5f, 21.5f),
                            new PointF(18, 33), new PointF(14.5f, 21.5f), new PointF(3, 18), new PointF(14.5f, 14.5f)
                        };
                        using (var p = new Pen(Ink(edgeRgb, .92f), 2.4f) { LineJoin = LineJoin.Round })
                        using (var b = new SolidBrush(Color.White)) {
                            g.DrawPolygon(p, pts); g.FillPolygon(b, pts);
                        }
                    } else {
                        // Comic "!?" or heart accent
                        string sym = z == 0 ? "♥" : z == 1 ? "?!" : "!!";
                        using (var font = new Font("Microsoft YaHei UI", 13.5f, FontStyle.Bold, GraphicsUnit.Pixel))
                        using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        using (var path = new GraphicsPath()) {
                            path.AddString(sym, font.FontFamily, (int)FontStyle.Bold, 19f, new RectangleF(0, 0, 36, 36), sf);
                            using (var pen = new Pen(Ink(edgeRgb, 1f), 4.2f) { LineJoin = LineJoin.Round })
                            using (var brush = new SolidBrush(Ink(Mix(fillRgb, 0xffffff, .45f), 1f))) {
                                g.DrawPath(pen, path); g.FillPath(brush, path);
                            }
                        }
                    }
                    stickerSprites[z, k] = new ParticleSprite(bmp, new Rectangle(0, 0, 36, 36));
                }
            }
        }
    }

    ParticleSprite GetWordBubble(int zone, string word) {
        string key = zone + "|" + word;
        ParticleSprite sp;
        if (wordCache.TryGetValue(key, out sp)) return sp;

        int fillRgb = zoneRgb[zone];
        int edgeRgb = zoneStroke[zone];
        int paleRgb = Mix(fillRgb, 0xffffff, .76f);

        using (var font = new Font("Microsoft YaHei UI", 22f, FontStyle.Bold, GraphicsUnit.Pixel)) {
            int bw, bh;
            using (var tmp = new Bitmap(8, 8))
            using (var mg = Graphics.FromImage(tmp)) {
                var sz = mg.MeasureString(word, font);
                bw = Math.Max(68, Math.Min(210, (int)Math.Ceiling(sz.Width) + 34));
                bh = Math.Max(48, (int)Math.Ceiling(sz.Height) + 28);
            }
            using (var bmp = new Bitmap(bw, bh, PixelFormat.Format32bppPArgb))
            using (var g = Graphics.FromImage(bmp)) {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                // Rounded comic speech pill with little bottom tail
                var pill = new RectangleF(5, 4, bw - 10, bh - 15);
                float rad = Math.Min(18f, pill.Height * .48f);
                using (var gp = RoundedPill(pill, rad)) {
                    // Drop shadow
                    using (var sb = new SolidBrush(Color.FromArgb(62, 18, 12, 28))) {
                        var st = g.Save(); g.TranslateTransform(2.5f, 3.2f); g.FillPath(sb, gp); g.Restore(st);
                    }
                    // Comic tail
                    var tail = new[] {
                        new PointF(bw * .44f, pill.Bottom - 2),
                        new PointF(bw * .50f, bh - 3),
                        new PointF(bw * .56f, pill.Bottom - 2)
                    };
                    using (var bg = new LinearGradientBrush(pill, Ink(0xffffff, 1f), Ink(paleRgb, 1f), 90f))
                    using (var border = new Pen(Ink(edgeRgb, 1f), 3.2f) { LineJoin = LineJoin.Round }) {
                        g.FillPolygon(bg, tail);
                        g.DrawLines(border, tail);
                        g.FillPath(bg, gp);
                        g.DrawPath(border, gp);
                    }
                }
                // Crisp outlined comic text
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                using (var tp = new GraphicsPath()) {
                    tp.AddString(word, font.FontFamily, (int)FontStyle.Bold, 23f, pill, sf);
                    using (var outline = new Pen(Color.White, 3.4f) { LineJoin = LineJoin.Round })
                    using (var fill = new SolidBrush(Ink(Mix(edgeRgb, 0x1e1326, .35f), 1f))) {
                        g.DrawPath(outline, tp);
                        g.FillPath(fill, tp);
                    }
                }
                sp = new ParticleSprite(bmp, new Rectangle(0, 0, bw, bh));
                wordCache[key] = sp;
                return sp;
            }
        }
    }

    static GraphicsPath RoundedPill(RectangleF r, float rad) {
        float d = rad * 2f;
        var p = new GraphicsPath();
        p.AddArc(r.Left, r.Top, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    int ZoneOf(LayoutKey k) {
        if (k == null) return 1;
        if (k.x < .34f) return 0;
        if (k.x < .66f) return 1;
        return 2;
    }

    public override void Strike(LayoutKey key) {
        if (key == null) return;
        EnsurePackVisuals();
        double t = clock();
        if (!BeginContact(key)) return;
        if (t - lastStrikeMs < 360) combo = Math.Min(16, combo + 1);
        else combo = 0;
        lastStrikeMs = t;

        var c = Center(key.cap);
        int z = ZoneOf(key);
        bool crazy = combo >= 4 || z == 2; // Usagi zone gets extra bouncy energy!

        // 1. Jelly shockwave ring
        if (rings.Count >= MaxRings) rings.RemoveAt(0);
        rings.Add(new RingWave {
            x = c.X, y = c.Y,
            maxR = Math.Max(key.cap.Width, key.cap.Height) * (crazy ? 1.55f : 1.25f) + 28f,
            birth = t, life = crazy ? 460 : 520,
            rgb = zoneRgb[z], doubled = crazy
        });

        // 2. Comic voice bubble
        var words = zoneWords[z];
        string w = words[rng.Next(words.Length)];
        if (bubbles.Count >= MaxBubbles) bubbles.RemoveAt(0);
        float vx = (float)(rng.NextDouble() - .5) * (crazy ? 78f : 44f);
        float vy = -(crazy ? 76f : 56f) - (float)rng.NextDouble() * 34f;
        bubbles.Add(new PopBubble {
            x = c.X + (float)(rng.NextDouble() - .5) * 24f,
            y = c.Y - key.cap.Height * .32f,
            vx = vx, vy = vy,
            angle = (float)(rng.NextDouble() - .5) * (crazy ? .38f : .22f),
            spin = (float)(rng.NextDouble() - .5) * (crazy ? 1.1f : .45f),
            scale = crazy ? (1.06f + Math.Min(.28f, combo * .025f)) : (.92f + (float)rng.NextDouble() * .16f),
            birth = t, life = crazy ? 820 : 940,
            zone = z, word = w, crazy = crazy
        });

        // 3. Burst of cartoon stickers
        int count = Budget.Count(crazy ? 14 : 9);
        int cap = Budget.Count(MaxStickers);
        for (int i = 0; i < count; i++) {
            if (stickers.Count >= cap) stickers.RemoveAt(0);
            float a = (float)(i * Math.PI * 2.0 / count + (rng.NextDouble() - .5) * .45);
            float spd = (95f + (float)rng.NextDouble() * 165f) * (crazy ? 1.22f : 1f);
            stickers.Add(new Sticker {
                x = c.X + Cos(a) * 14f, y = c.Y + Sin(a) * 10f,
                vx = Cos(a) * spd, vy = Sin(a) * spd - 45f,
                size = 14f + (float)rng.NextDouble() * 14f,
                angle = (float)(rng.NextDouble() * 6.28),
                spin = (float)((rng.NextDouble() - .5) * 9.0),
                birth = t, life = 480 + rng.NextDouble() * 360,
                kind = (i + rng.Next(4)) & 3, zone = z
            });
        }
    }

    public override void Clear() {
        base.Clear();
        bubbles.Clear(); rings.Clear(); stickers.Clear();
        lastStepMs = -1; combo = 0;
    }

    protected override double Tail { get { return 350; } }

    protected override void Step() {
        base.Step();
        double prev = lastStepMs < 0 ? now : lastStepMs;
        lastStepMs = now;
        float dt = (float)Math.Max(0, Math.Min(.08, (now - prev) * .001));

        for (int i = rings.Count - 1; i >= 0; i--) {
            if (now - rings[i].birth >= rings[i].life) rings.RemoveAt(i);
        }
        for (int i = bubbles.Count - 1; i >= 0; i--) {
            var b = bubbles[i];
            if (now - b.birth >= b.life) { bubbles.RemoveAt(i); continue; }
            b.x += b.vx * dt; b.y += b.vy * dt;
            b.vx *= 1f - Math.Min(.9f, dt * 2.2f);
            b.vy *= 1f - Math.Min(.9f, dt * 1.9f);
            b.angle += b.spin * dt;
            bubbles[i] = b;
        }
        for (int i = stickers.Count - 1; i >= 0; i--) {
            var s = stickers[i];
            if (now - s.birth >= s.life) { stickers.RemoveAt(i); continue; }
            s.x += s.vx * dt; s.y += s.vy * dt;
            s.vx *= 1f - Math.Min(.9f, dt * 2.6f);
            s.vy = s.vy * (1f - Math.Min(.9f, dt * 2.2f)) + 290f * dt;
            s.angle += s.spin * dt;
            stickers[i] = s;
        }
    }

    protected override RectangleF SceneBounds() {
        var r = RectangleF.Empty;
        foreach (var c in contacts) r = Union(r, RectangleF.Inflate(c.key.cap, 36, 36));
        foreach (var w in rings) r = Union(r, Around(new PointF(w.x, w.y), w.maxR + 16f, w.maxR + 16f));
        foreach (var b in bubbles) r = Union(r, Around(new PointF(b.x, b.y), 140f * b.scale, 80f * b.scale));
        foreach (var s in stickers) r = Union(r, Around(new PointF(s.x, s.y), s.size + 8f, s.size + 8f));
        return r;
    }

    void RenderLayer() {
        EnsurePackVisuals();
        BeginLayer(ref layer, .90f);

        // 1. Expanding jelly shockwave rings
        for (int i = 0; i < rings.Count; i++) {
            var w = rings[i];
            float u = Unit((now - w.birth) / w.life);
            float ease = 1f - (1f - u) * (1f - u) * (1f - u);
            float d = (24f + w.maxR * 2f * ease);
            int op = (int)(225f * (1f - u * u));
            int z = w.rgb == zoneRgb[0] ? 0 : w.rgb == zoneRgb[1] ? 1 : 2;
            if (op > 4) layer.Stamp(ringGlows[z], w.x, w.y, d, d * .88f, 0f, op);
            if (w.doubled && u > .10f) {
                float u2 = Unit((u - .10f) / .90f);
                float d2 = 18f + w.maxR * 1.45f * (1f - (1f - u2) * (1f - u2));
                int op2 = (int)(175f * (1f - u2));
                if (op2 > 4) layer.Stamp(ringGlows[z], w.x, w.y, d2, d2 * .88f, 0f, op2);
            }
        }

        // 2. Bursting comic stickers
        for (int i = 0; i < stickers.Count; i++) {
            var s = stickers[i];
            float u = Unit((now - s.birth) / s.life);
            float pop = Smooth(u / .14f);
            float fade = 1f - Smooth((u - .62f) / .38f);
            float sz = s.size * (.4f + .75f * pop) * (.75f + .25f * fade);
            int op = (int)(250f * fade);
            if (op > 4) layer.Stamp(stickerSprites[s.zone, s.kind], s.x, s.y, sz, sz, s.angle, op);
        }

        // 3. Comic speech bubbles with elastic overshoot bounce + chaotic wobble!
        for (int i = 0; i < bubbles.Count; i++) {
            var b = bubbles[i];
            float u = Unit((now - b.birth) / b.life);
            float ageSec = (float)((now - b.birth) * .001);
            // Elastic spring bounce on pop-in
            float spring = 1f - (float)(Math.Exp(-ageSec * 14.0) * Math.Cos(ageSec * 28.0));
            float bounce = Math.Max(.18f, spring * b.scale);
            float fade = 1f - Smooth((u - .68f) / .32f);
            int op = (int)(255f * fade);
            if (op <= 4) continue;
            var sp = GetWordBubble(b.zone, b.word);
            float jitterX = b.crazy ? Sin(ageSec * 52f + i) * 3.8f * (1f - u) : 0f;
            float jitterY = b.crazy ? Cos(ageSec * 46f + i * 2) * 3.0f * (1f - u) : 0f;
            float rot = b.angle + (b.crazy ? Sin(ageSec * 36f + i) * .13f * (1f - u) : 0f);
            // Comic speed-lines around high-energy / Usagi-zone pops during initial pop-in
            if (b.crazy && u < .36f) {
                float rayFade = (1f - u / .36f) * .88f;
                float rIn = sp.w * .46f * bounce + 6f;
                float rOut = rIn + 14f + 16f * (u / .36f);
                int accent = Mix(zoneRgb[b.zone], 0xffffff, .32f);
                for (int r = 0; r < 6; r++) {
                    float a = r * 1.0472f + (i & 3) * .35f;
                    float ca = Cos(a), sa = Sin(a);
                    layer.Stroke(
                        new PointF(b.x + ca * rIn, b.y + sa * rIn * .68f),
                        new PointF(b.x + ca * rOut, b.y + sa * rOut * .68f),
                        r % 2 == 0 ? zoneStroke[b.zone] : accent, rayFade, 2.2f);
                }
            }
            layer.Stamp(sp, b.x + jitterX, b.y + jitterY, sp.w * bounce, sp.h * bounce, rot, op);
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
        ClearSpriteCache();
        if (layer != null) { layer.Dispose(); layer = null; }
    }
}
