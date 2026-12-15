using System;
using System.Collections.Generic;
using System.Drawing;

internal sealed class PortalTuning {
    public const int MinSpeed = 50, MaxSpeed = 200;
    public const int MinSize = 50, MaxSize = 350;
    public const int MinSparks = 40, MaxSparks = 180;
    public const int MinRunes = 0, MaxRunes = 150;
    public int speed = 100, size = 100, sparks = 100, runes = 100;
    public bool peekScreen = true;
    public bool wormholeOverlay = true;
    public bool randomLocation = false;
    public bool syncWormholeContent = true;
    public bool wormholeDesktopOnly = true;
    public void Clamp() {
        speed = Math.Max(MinSpeed, Math.Min(MaxSpeed, speed));
        size = Math.Max(MinSize, Math.Min(MaxSize, size));
        sparks = Math.Max(MinSparks, Math.Min(MaxSparks, sparks));
        runes = Math.Max(MinRunes, Math.Min(MaxRunes, runes));
    }
    public PortalTuning Copy() {
        return new PortalTuning {
            speed = speed, size = size, sparks = sparks, runes = runes,
            peekScreen = peekScreen, wormholeOverlay = wormholeOverlay,
            randomLocation = randomLocation, syncWormholeContent = syncWormholeContent,
            wormholeDesktopOnly = wormholeDesktopOnly
        };
    }
}

// Doctor Strange Sling Ring portal: circular sparks drawn clockwise, tangential ember shower,
// Spacebar giant progressive expansion, adjacent-ring merge on contact, and live cross-screen peek.
internal sealed class SlingPortal : SkillScene, IDisposable {
    public const string Id = "hahhub-portal";
    public const int DefaultColor = 0xff8a1e;
    public int color = DefaultColor;
    public PortalTuning tuning = new PortalTuning();
    public string excludeDisplayId;
    public Rectangle keyboardScreenBounds;
    public bool NeedsKeyboardCapture { get { return tuning.wormholeOverlay && tuning.syncWormholeContent; } }
    const float Tau = 6.2831853f;
    const int SparkLimit = 1400;
    const double PeekIntervalMs = 33.0;

    sealed class Member {
        public float startAngle;
        public float swept;
        public float angle;
        public float radius;
        public float peakRadius;
        public float releaseRadius;
        public float bridgeDone;
        public int clusterId;
    }

    sealed class Cluster {
        public int id;
        public Contact leader;
        public PointF center;
        public float radius;
        public float targetRadius;
        public float angle;
        public float swept;
        public float spinDir = 1f;
        public float fade;
        public float emitCarry;
        public int memberCount;
        public bool allReleased;
        public bool collapseBurst;
        public bool screenPicked;
        public bool pickedRandom;
        public Rectangle sourceScreen;
        public Rectangle keyboardScreen;
        public Rectangle lastViewport;
        public float peekNormX, peekNormY;
        public ParticleSprite peekSprite;
        public Rectangle peekBounds;
        public double lastPeekMs = -1e9;
        public int lastPeekOp = -1;
        public bool hasPeekFrame;
        public ParticleSprite mirrorSprite;
        public Rectangle mirrorBounds;
        public double lastMirrorMs = -1e9;
        public int lastMirrorOp = -1;
        public bool hasMirrorFrame;
        public int seed;
        public void DisposeSprites() {
            if (peekSprite != null) { peekSprite.Dispose(); peekSprite = null; }
            if (mirrorSprite != null) { mirrorSprite.Dispose(); mirrorSprite = null; }
            hasPeekFrame = hasMirrorFrame = false;
        }
    }

    struct Spark {
        public float x, y, px, py, vx, vy;
        public float age, life, width, flicker, heat;
        public bool isCore;
    }

    readonly Dictionary<Contact, Member> members = new Dictionary<Contact, Member>();
    readonly Dictionary<Contact, Cluster> clustersByLeader = new Dictionary<Contact, Cluster>();
    readonly List<Cluster> activeClusters = new List<Cluster>();
    readonly List<Spark> sparks = new List<Spark>(SparkLimit);
    readonly Random rng;
    readonly IPortalScreenSource screenSource;
    readonly bool ownsSource;
    uint[] peekRaw;
    ParticleSurface layer;
    ParticleSprite haloSprite, hotSprite, veilSprite;
    int bakedColor = -1;
    int nextClusterId = 1;
    double previous = -1;
    double lastFrameCaptureMs = -1e9;

    public SlingPortal(GlassData data, Func<double> time = null, IPortalScreenSource source = null) : base(data, time) {
        rng = new Random(time == null ? Guid.NewGuid().GetHashCode() : 91831);
        if (source != null) { screenSource = source; ownsSource = false; }
        else if (time == null) { screenSource = new DesktopPortalSource(); ownsSource = true; }
    }

    public int SparkCount { get { return sparks.Count; } }
    internal int ActivePortalCount { get { return activeClusters.Count; } }
    internal bool ArrayActive { get { return activeClusters.Count >= 2 && tuning.runes > 0; } }
    public double CurrentTimeMs { get { return now; } }
    internal PointF PrimaryPortalCenter {
        get { return activeClusters.Count > 0 ? activeClusters[0].center : PointF.Empty; }
    }
    internal float LargestPortalRadius {
        get {
            float m = 0f;
            for (int i = 0; i < activeClusters.Count; i++) if (activeClusters[i].radius > m) m = activeClusters[i].radius;
            return m;
        }
    }
    public List<WormholeTarget> ActiveWormholes(IntPtr ignoreForegroundWindow = default(IntPtr)) {
        var list = new List<WormholeTarget>();
        if (!tuning.wormholeOverlay || screenSource == null) return list;
        float rScale = tuning.runes * .01f;
        float sScale = tuning.sparks * .01f;
        int rimRgb = color & 0xffffff;
        int bLevel = Budget.Level;
        for (int i = 0; i < activeClusters.Count; i++) {
            var cl = activeClusters[i];
            if (cl.fade <= .02f || cl.radius < 16f) continue;
            EnsureScreenPicked(cl);
            if (cl.sourceScreen.IsEmpty) continue;
            if (tuning.wormholeDesktopOnly && WormholeFocusGuard.IsScreenBusyWithApp(cl.sourceScreen, ignoreForegroundWindow)) continue;
            cl.lastViewport = PortalLens.PickViewport(cl.sourceScreen, cl.peekNormX, cl.peekNormY, cl.radius);
            if (cl.lastViewport.IsEmpty) continue;

            ParticleSprite content = null;
            Rectangle contentBounds = Rectangle.Empty;
            float contentOp = 0f;
            if (tuning.syncWormholeContent) {
                float ringFull = Smooth(cl.swept / (Tau * .92f));
                float openFrac = Smooth((cl.radius - 42f) / 85f);
                float depth = ringFull * cl.fade * (.38f + .62f * openFrac);
                int opByte = Math.Min(255, Math.Max(0, (int)(255f * Math.Min(1f, ringFull * cl.fade * (.88f + .12f * openFrac)))));
                if (depth > .04f && opByte > 4 && TryUpdateMirror(cl, opByte)) {
                    content = cl.mirrorSprite;
                    contentBounds = cl.mirrorBounds;
                    contentOp = opByte / 255f;
                }
            }

            list.Add(new WormholeTarget {
                Id = cl.id,
                ScreenBounds = cl.sourceScreen,
                Viewport = cl.lastViewport,
                Angle = cl.angle,
                Swept = cl.swept,
                Fade = cl.fade,
                RunesScale = rScale,
                SparksScale = sScale,
                Color = rimRgb,
                Seed = cl.seed,
                BudgetLevel = bLevel,
                ContentSprite = content,
                ContentBounds = contentBounds,
                ContentOpacity = contentOp
            });
        }
        return list;
    }
    public override bool Active { get { return contacts.Count > 0 || sparks.Count > 0; } }
    protected override double Tail { get { return 580; } }

    void ClearClusters() {
        foreach (var cl in clustersByLeader.Values) cl.DisposeSprites();
        clustersByLeader.Clear();
        activeClusters.Clear();
    }

    public override void Clear() {
        base.Clear();
        members.Clear();
        ClearClusters();
        sparks.Clear();
        previous = -1;
    }

    protected override void Evicted(Contact p) {
        members.Remove(p);
        Cluster dead;
        if (clustersByLeader.TryGetValue(p, out dead)) {
            dead.DisposeSprites();
            clustersByLeader.Remove(p);
        }
    }

    public void Dispose() {
        if (layer != null) { layer.Dispose(); layer = null; }
        if (ownsSource && screenSource != null) screenSource.Dispose();
        members.Clear();
        ClearClusters();
        sparks.Clear();
    }

    float NextF() { return (float)rng.NextDouble(); }

    void EnsureSprites() {
        int rgb = color & 0xffffff;
        if (haloSprite != null && bakedColor == rgb) return;
        bakedColor = rgb;
        int hot = Mix(rgb, 0xfff8dc, .74f);
        int deep = Mix(rgb, 0x6b1404, .48f);
        haloSprite = BakeRadial(36, rgb, deep, 1.85f, .92f);
        hotSprite = BakeRadial(24, 0xffffff, hot, 2.6f, 1f);
        veilSprite = BakeVeil(64, Mix(rgb, 0x160b06, .88f));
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

    static ParticleSprite BakeVeil(int size, int tintRgb) {
        var sp = new ParticleSprite(size, size);
        float c = (size - 1) * .5f, inv = 1f / (size * .5f);
        int tr = (tintRgb >> 16) & 255, tg = (tintRgb >> 8) & 255, tb = tintRgb & 255;
        for (int y = 0; y < size; y++) {
            float dy = (y - c) * inv;
            for (int x = 0; x < size; x++) {
                float dx = (x - c) * inv;
                float r = (float)Math.Sqrt(dx * dx + dy * dy);
                if (r >= 1f) continue;
                float edge = r > .82f ? 1f - (r - .82f) / .18f : 1f;
                float rimGlow = r > .68f && r < .96f ? (float)Math.Sin((r - .68f) / .28f * Math.PI) * .35f : 0f;
                float alpha = (.52f * (1f - r * .22f) + rimGlow * .25f) * edge;
                int a = Math.Min(215, Math.Max(0, (int)(alpha * 255f)));
                int cr = Math.Min(255, (int)((tr + rimGlow * 145) * a / 255f));
                int cg = Math.Min(255, (int)((tg + rimGlow * 68) * a / 255f));
                int cb = Math.Min(255, (int)((tb + rimGlow * 18) * a / 255f));
                sp.data[y * size + x] = (uint)((a << 24) | (cr << 16) | (cg << 8) | cb);
            }
        }
        return sp;
    }

    static bool IsSpace(LayoutKey key) {
        return key != null && string.Equals(key.code, "Space", StringComparison.OrdinalIgnoreCase);
    }

    float BaseRadiusFor(LayoutKey key, float sizeScale) {
        if (IsSpace(key)) return Math.Min(245f, 58f * sizeScale);
        float capRef = Math.Max(key.cap.Height * .56f, Math.Min(key.cap.Width * .54f, 64f));
        return Math.Min(215f, Math.Max(35f, Math.Min(56f, capRef)) * sizeScale);
    }

    float MaxGrowthFor(LayoutKey key, float sizeScale) {
        if (IsSpace(key)) return Math.Min(480f, 310f * sizeScale); // Spacebar grows progressively into a giant doorway.
        if (key != null && key.cap.Width > 140f) return Math.Min(390f, 240f * sizeScale); // Wide modifiers (Shift/Enter/Backspace).
        return Math.Min(360f, 215f * sizeScale); // Normal keys also expand continuously while held.
    }

    // Strictly anchor every key (including Spacebar) to its calibrated physical switch stem center.
    static PointF StemCenter(LayoutKey key) {
        return key != null ? Center(key.stem) : PointF.Empty;
    }

    // Distance from origin to the farthest corner of the 1920 x 720 keyboard display (+ rim margin).
    static float FullScreenRadiusFor(PointF origin) {
        float dx = Math.Max(origin.X, 1920f - origin.X);
        float dy = Math.Max(origin.Y, 720f - origin.Y);
        return (float)Math.Sqrt(dx * dx + dy * dy) + 48f;
    }

    bool NearWorld(float x, float y, float pad) {
        return x >= RenderWorld.Left - pad && x <= RenderWorld.Right + pad
            && y >= RenderWorld.Top - pad && y <= RenderWorld.Bottom + pad;
    }

    Member MemberOf(Contact p) {
        Member m;
        if (!members.TryGetValue(p, out m)) {
            var stemOrigin = StemCenter(p.key);
            float start = Noise(p.seed, 1) * Tau;
            if (p.from != p.origin)
                start = (float)Math.Atan2(p.from.Y - stemOrigin.Y, p.from.X - stemOrigin.X);
            float baseR = BaseRadiusFor(p.key, tuning.size * .01f);
            m = new Member {
                startAngle = start,
                angle = start,
                radius = baseR * .72f,
                peakRadius = baseR
            };
            members[p] = m;
        }
        return m;
    }

    void EmitSpark(float x, float y, float vx, float vy, float life, float width, bool core, float heat = 1f) {
        int cap = Math.Min(SparkLimit, Budget.Count(SparkLimit));
        if (sparks.Count >= cap) {
            if (sparks.Count == 0) return;
            sparks.RemoveAt(0);
        }
        sparks.Add(new Spark {
            x = x, y = y, px = x, py = y,
            vx = vx, vy = vy,
            age = 0, life = life,
            width = width,
            flicker = NextF() * Tau,
            heat = heat,
            isCore = core
        });
    }

    void EmitRingSpark(PointF center, float radius, float theta, float dir, float speedBoost, bool leadHot) {
        float cos = Cos(theta), sin = Sin(theta);
        float radialJitter = (NextF() - .5f) * (leadHot ? 7f : 12f);
        float px = center.X + cos * (radius + radialJitter);
        float py = center.Y + sin * (radius + radialJitter);
        if (!NearWorld(px, py, 140f)) return;
        float outward = .12f + NextF() * .34f;
        float tx = -sin * dir + cos * outward;
        float ty = cos * dir + sin * outward;
        float mag = (float)Math.Sqrt(tx * tx + ty * ty);
        tx /= mag; ty /= mag;

        float speed = (leadHot ? (310f + NextF() * 440f) : (185f + NextF() * 355f)) * speedBoost;
        bool longFlyer = NextF() < .22f;
        if (longFlyer) speed *= 1.38f;
        float life = longFlyer ? (.34f + NextF() * .42f) : (leadHot ? (.25f + NextF() * .38f) : (.20f + NextF() * .44f));
        float w = leadHot ? (1.7f + NextF() * 1.5f) : (1.15f + NextF() * 1.35f);
        EmitSpark(px, py, tx * speed, ty * speed, life, w, (leadHot && NextF() < .58f) || longFlyer, leadHot ? 1f : .82f + NextF() * .18f);
    }

    void EmitMergeBurst(PointF center, float radius, float rateScale, float speedScale) {
        int burst = Math.Max(14, (int)(44 * rateScale));
        for (int i = 0; i < burst; i++) {
            float theta = (i / (float)burst) * Tau + NextF() * .15f;
            EmitRingSpark(center, radius * .92f, theta, 1f, 1.35f * (.7f + .3f * speedScale), true);
        }
    }

    protected override void Step() {
        base.Step();
        if (members.Count > contacts.Count) {
            var stale = new List<Contact>();
            foreach (var k in members.Keys) if (!contacts.Contains(k)) stale.Add(k);
            foreach (var k in stale) members.Remove(k);
        }

        double dtMs = previous < 0 || now < previous ? 16.0 : Math.Min(48.0, Math.Max(0.0, now - previous));
        previous = now;
        float dt = (float)(dtMs * .001);
        if (dt <= 0f && contacts.Count > 0) dt = 1f / 60f;

        // 1. Advance existing sparks with drag and subtle gravity.
        float drag = (float)Math.Pow(.16, dt);
        float gravity = 155f;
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

        float speedScale = tuning.speed * .01f;
        float sizeScale = tuning.size * .01f;
        float sparkScale = tuning.sparks * .01f;
        float baseRate = Budget.Count(100) / 100f;

        // 2. Advance each individual contact's growth (Spacebar expands progressively much larger).
        int n = contacts.Count;
        var memberList = new Member[n];
        var memberCenters = new PointF[n];
        for (int i = 0; i < n; i++) {
            var p = contacts[i];
            var m = MemberOf(p);
            memberList[i] = m;
            float age = (float)Math.Max(0, now - p.birth) * .001f;
            float baseR = BaseRadiusFor(p.key, sizeScale);
            float maxGrow = MaxGrowthFor(p.key, sizeScale);
            bool space = IsSpace(p.key);

            var stemOrigin = StemCenter(p.key);
            if (p.released < 0) {
                // Continuous hold-to-grow curve: grows rapidly at first (scaled by PortalSize),
                // then keeps expanding smoothly until it engulfs the entire 1920 x 720 keyboard display.
                float hold = Math.Max(0f, age - (space ? .05f : .08f));
                float earlyTarget = baseR + Smooth(hold / (space ? 1.55f : 1.35f)) * maxGrow;
                float fullR = FullScreenRadiusFor(stemOrigin);
                float rateFactor = Math.Max(.65f, Math.Min(1.55f, .75f + .25f * sizeScale));
                float fullDur = (space ? 3.8f : 5.0f) / rateFactor;
                float fullT = Unit((hold - .85f) / fullDur);
                float fullCurve = fullT * fullT * (2.2f - 1.2f * fullT);
                float target = earlyTarget + Math.Max(0f, fullR - earlyTarget) * fullCurve;
                m.radius += (target - m.radius) * Math.Min(1f, dt * (space ? 6.5f : 7.5f));
                if (m.radius > m.peakRadius) m.peakRadius = m.radius;
                m.releaseRadius = m.radius;

                float omega = (13.5f + Smooth(age / .85f) * 11.5f) * speedScale;
                float step = omega * dt;
                m.angle += step;
                m.swept = Math.Min(Tau * 4f, m.swept + step);

                // Neighbor combo spark bridge when striking near a recent key.
                if (p.from != p.origin && m.bridgeDone < 1f) {
                    float prevB = m.bridgeDone;
                    m.bridgeDone = Math.Min(1f, m.bridgeDone + dt / .18f);
                    int bridgeN = Math.Max(1, (int)(12 * baseRate * sparkScale * (m.bridgeDone - prevB) * 5f));
                    for (int k = 0; k < bridgeN; k++) {
                        float u = prevB + (m.bridgeDone - prevB) * NextF();
                        var entryPt = At(stemOrigin, Cos(m.startAngle) * m.radius, Sin(m.startAngle) * m.radius);
                        var mid = Lerp(p.from, entryPt, u);
                        float dx = entryPt.X - p.from.X, dy = entryPt.Y - p.from.Y;
                        float len = Math.Max(1f, (float)Math.Sqrt(dx * dx + dy * dy));
                        float vx = dx / len * (200f + NextF() * 140f) * speedScale + (NextF() - .5f) * 60f;
                        float vy = dy / len * (200f + NextF() * 140f) * speedScale + (NextF() - .5f) * 60f;
                        EmitSpark(mid.X, mid.Y, vx, vy, .18f + NextF() * .18f, 1.5f, true, .95f);
                    }
                }
            } else {
                float rel = (float)Math.Max(0, now - p.released) / (float)Tail;
                float ease = Smooth(rel);
                float startR = m.releaseRadius > 0f ? m.releaseRadius : m.peakRadius;
                m.angle += (16f * speedScale * (1f - ease * .55f)) * dt;
                m.radius = Math.Max(0f, startR * (1f - ease));
            }
            memberCenters[i] = stemOrigin;
        }

        // 3. Merge any two or more portals the moment their rims touch (connected components with merge hysteresis).
        var parent = new int[n];
        for (int i = 0; i < n; i++) parent[i] = i;
        Func<int, int> find = null;
        find = x => parent[x] == x ? x : (parent[x] = find(parent[x]));

        for (int i = 0; i < n; i++) {
            for (int j = i + 1; j < n; j++) {
                bool alreadyMerged = memberList[i].clusterId > 0 && memberList[i].clusterId == memberList[j].clusterId;
                float dist = Distance(memberCenters[i], memberCenters[j]);
                float touchDist = (memberList[i].radius + memberList[j].radius) * .96f;
                if (alreadyMerged || dist <= touchDist) {
                    int ri = find(i), rj = find(j);
                    if (ri != rj) parent[rj] = ri;
                }
            }
        }

        // Group indices by connected component root.
        var groups = new Dictionary<int, List<int>>();
        for (int i = 0; i < n; i++) {
            int r = find(i);
            List<int> list;
            if (!groups.TryGetValue(r, out list)) groups[r] = list = new List<int>();
            list.Add(i);
        }

        activeClusters.Clear();
        var usedLeaders = new HashSet<Contact>();
        float rateScale = baseRate * sparkScale;
        if (groups.Count > 2) rateScale *= 2.2f / groups.Count;

        foreach (var g in groups.Values) {
            // Pick earliest-born member as stable leader so cross-screen peek & motion stay continuous across merges.
            int leaderIdx = g[0];
            for (int k = 1; k < g.Count; k++) {
                if (contacts[g[k]].birth < contacts[leaderIdx].birth) leaderIdx = g[k];
            }
            var leaderContact = contacts[leaderIdx];
            usedLeaders.Add(leaderContact);

            Cluster cl;
            bool isNew = false;
            if (!clustersByLeader.TryGetValue(leaderContact, out cl)) {
                // If another member already owned a cluster (e.g. merged into an older leader), inherit its screen peek!
                for (int k = 0; k < g.Count && cl == null; k++) {
                    Cluster existing;
                    if (clustersByLeader.TryGetValue(contacts[g[k]], out existing) && !usedLeaders.Contains(contacts[g[k]])) {
                        cl = existing;
                        clustersByLeader.Remove(contacts[g[k]]);
                        cl.leader = leaderContact;
                        clustersByLeader[leaderContact] = cl;
                    }
                }
                if (cl == null) {
                    isNew = true;
                    cl = new Cluster {
                        id = nextClusterId++,
                        leader = leaderContact,
                        center = memberCenters[leaderIdx],
                        radius = memberList[leaderIdx].radius,
                        angle = memberList[leaderIdx].angle,
                        swept = memberList[leaderIdx].swept,
                        seed = leaderContact.seed,
                        memberCount = g.Count
                    };
                    clustersByLeader[leaderContact] = cl;
                }
            }

            // Compute merged centroid, combined radius, fade and release state.
            float sumW = 0f, cx = 0f, cy = 0f, sumR2 = 0f, maxSwept = 0f, maxFade = 0f, maxR = 0f;
            bool anyHeld = false;
            for (int k = 0; k < g.Count; k++) {
                int idx = g[k];
                var m = memberList[idx];
                var c = contacts[idx];
                m.clusterId = cl.id;
                float w = Math.Max(100f, m.radius * m.radius);
                sumW += w;
                cx += memberCenters[idx].X * w;
                cy += memberCenters[idx].Y * w;
                sumR2 += m.radius * m.radius;
                if (m.swept > maxSwept) maxSwept = m.swept;
                if (m.radius > maxR) maxR = m.radius;
                float f = Fade(c);
                if (f > maxFade) maxFade = f;
                if (c.released < 0) anyHeld = true;
            }

            var centroid = new PointF(cx / sumW, cy / sumW);
            float targetR;
            if (g.Count == 1) {
                targetR = memberList[g[0]].radius;
            } else {
                // Combine areas with an energetic boost + encompass all member centers into one unified giant portal.
                float areaR = (float)Math.Sqrt(sumR2) * 1.14f;
                float maxDist = 0f;
                for (int k = 0; k < g.Count; k++) {
                    float d = Distance(centroid, memberCenters[g[k]]);
                    if (d > maxDist) maxDist = d;
                }
                float coverR = maxDist + maxR * .54f;
                float maxCap = Math.Max(FullScreenRadiusFor(centroid), Math.Min(680f, 340f * sizeScale));
                targetR = Math.Min(maxCap, Math.Max(areaR, coverR));
            }

            // Detect the exact moment two or more portals collide and merge -> emit a dramatic fusion spark burst!
            if (!isNew && g.Count > cl.memberCount) {
                EmitMergeBurst(centroid, Math.Max(cl.radius, targetR * .85f), baseRate * sparkScale, speedScale);
            }
            cl.memberCount = g.Count;
            cl.targetRadius = targetR;
            cl.fade = maxFade;
            cl.allReleased = !anyHeld;
            cl.swept = Math.Max(cl.swept, maxSwept);

            if (isNew) {
                cl.center = centroid;
                cl.radius = targetR;
            } else {
                float blend = Math.Min(1f, dt * 11f);
                cl.center = Lerp(cl.center, centroid, blend);
                float rBlend = anyHeld ? Math.Min(1f, dt * 10f) : Math.Min(1f, dt * 18f);
                cl.radius += (targetR - cl.radius) * rBlend;
                if (!anyHeld) cl.radius = Math.Min(cl.radius, targetR + cl.radius * .12f);
            }
            if (cl.screenPicked && !cl.pickedRandom && !tuning.randomLocation) {
                PortalLens.MapKeyboardToNorm(cl.center, out cl.peekNormX, out cl.peekNormY);
            }

            // Spin and emit tangential sparks around the unified portal rim.
            if (anyHeld) {
                cl.collapseBurst = false;
                float omega = (13.5f + Smooth(Math.Min(1f, (cl.radius - 35f) / 140f)) * 11.5f) * speedScale;
                float step = omega * dt;
                cl.angle += step * cl.spinDir;
                cl.swept = Math.Min(Tau * 4f, cl.swept + step);

                float fullRing = Unit(cl.swept / Tau);
                float sizeBoost = Math.Min(1.75f, .92f + (cl.radius / 135f) * .55f);
                float speedBoost = sizeBoost * (.65f + .35f * speedScale);
                float circumferenceBoost = Math.Min(2.1f, .85f + cl.radius / 120f);
                float desired = (340f + 310f * fullRing) * rateScale * circumferenceBoost * dt;
                cl.emitCarry += desired;
                int count = (int)cl.emitCarry;
                cl.emitCarry -= count;
                for (int i = 0; i < count; i++) {
                    bool atTip = fullRing < .95f || NextF() < .36f;
                    float theta = atTip
                        ? cl.angle - NextF() * Math.Min(cl.swept, 1.15f) * cl.spinDir
                        : cl.angle - NextF() * Math.Min(cl.swept, Tau) * cl.spinDir;
                    EmitRingSpark(cl.center, cl.radius, theta, cl.spinDir, speedBoost, atTip);
                }
            } else {
                cl.angle += (16f * speedScale * (.45f + .55f * cl.fade)) * dt * cl.spinDir;
                if (!cl.collapseBurst) {
                    cl.collapseBurst = true;
                    int burst = Math.Max(8, (int)(40 * rateScale * Math.Min(1.8f, .8f + cl.radius / 110f)));
                    float span = Math.Min(Tau, Math.Max(.8f, cl.swept));
                    for (int i = 0; i < burst; i++) {
                        float theta = cl.angle - (i / (float)burst) * span * cl.spinDir;
                        EmitRingSpark(cl.center, cl.radius, theta, cl.spinDir, 1.05f * (.7f + .3f * speedScale), i % 3 == 0);
                    }
                } else if (cl.fade > .30f) {
                    cl.emitCarry += 110f * cl.fade * rateScale * dt;
                    int count = (int)cl.emitCarry;
                    cl.emitCarry -= count;
                    for (int i = 0; i < count; i++) {
                        float theta = cl.angle - NextF() * Math.Min(Tau, cl.swept) * cl.spinDir;
                        EmitRingSpark(cl.center, cl.radius, theta, cl.spinDir, .75f, false);
                    }
                }
            }

            activeClusters.Add(cl);
        }

        // Remove stale clusters whose leaders are no longer active.
        if (clustersByLeader.Count > usedLeaders.Count) {
            var dead = new List<Contact>();
            foreach (var k in clustersByLeader.Keys) if (!usedLeaders.Contains(k)) dead.Add(k);
            foreach (var k in dead) {
                clustersByLeader[k].DisposeSprites();
                clustersByLeader.Remove(k);
            }
        }
    }

    protected override RectangleF Extent(Contact p) {
        var m = MemberOf(p);
        float pad = Math.Max(m.radius, m.peakRadius) + 84f;
        var box = Around(StemCenter(p.key), pad, pad);
        if (p.from != p.origin && m.bridgeDone < 1f)
            box = Union(box, Around(p.from, 40f, 40f));
        return box;
    }

    protected override RectangleF SceneBounds() {
        var box = RectangleF.Empty;
        for (int i = 0; i < activeClusters.Count; i++) {
            var cl = activeClusters[i];
            float pad = Math.Max(cl.radius, cl.targetRadius) + 84f;
            box = Union(box, Around(cl.center, pad, pad));
        }
        if (activeClusters.Count >= 2 && tuning.runes > 0) {
            PointF arrCenter; float spanR, outerR;
            ComputeArrayGeometry(out arrCenter, out spanR, out outerR);
            box = Union(box, Around(arrCenter, outerR + 42f, outerR + 42f));
        }
        if (box.IsEmpty) box = base.SceneBounds();
        if (sparks.Count > 0) {
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            for (int i = 0; i < sparks.Count; i++) {
                var s = sparks[i];
                float x0 = Math.Min(s.x, s.px), x1 = Math.Max(s.x, s.px);
                float y0 = Math.Min(s.y, s.py), y1 = Math.Max(s.y, s.py);
                if (x0 < minX) minX = x0; if (x1 > maxX) maxX = x1;
                if (y0 < minY) minY = y0; if (y1 > maxY) maxY = y1;
            }
            box = Union(box, RectangleF.FromLTRB(minX - 18f, minY - 18f, maxX + 18f, maxY + 18f));
        }
        return box;
    }

    static PointF RingPoint(PointF center, float radius, float theta, float seedPhase, float time, float wobble) {
        float w = (float)(Math.Sin(theta * 5f + time * 7.5f + seedPhase) * .55
                        + Math.Sin(theta * 11f - time * 11f + seedPhase * 1.7f) * .30
                        + Math.Sin(theta * 19f + time * 15f) * .15);
        float r = radius + w * wobble;
        return new PointF(center.X + Cos(theta) * r, center.Y + Sin(theta) * r);
    }

    void EnsureScreenPicked(Cluster cl) {
        if (screenSource == null) return;
        if (cl.screenPicked && cl.pickedRandom == tuning.randomLocation) return;
        cl.screenPicked = true;
        cl.pickedRandom = tuning.randomLocation;
        var screens = screenSource.ConnectedScreens();
        if (!keyboardScreenBounds.IsEmpty) {
            cl.keyboardScreen = keyboardScreenBounds;
        } else {
            var kbd = PortalLens.FindKeyboardScreen(screens, excludeDisplayId);
            cl.keyboardScreen = kbd != null ? kbd.Bounds : Rectangle.Empty;
        }
        var candidates = PortalLens.PickOtherScreens(screens, excludeDisplayId);
        if (candidates.Count > 0) {
            if (tuning.randomLocation) {
                int idx = Math.Min(candidates.Count - 1, (int)(Noise(cl.seed, 29) * candidates.Count));
                cl.sourceScreen = candidates[idx].Bounds;
                cl.peekNormX = .16f + Noise(cl.seed, 31) * .68f;
                cl.peekNormY = .16f + Noise(cl.seed, 37) * .68f;
            } else {
                var mapped = PortalLens.PickMappedScreen(candidates);
                cl.sourceScreen = mapped.Bounds;
                PortalLens.MapKeyboardToNorm(cl.center, out cl.peekNormX, out cl.peekNormY);
            }
        } else {
            cl.sourceScreen = Rectangle.Empty;
        }
    }

    static void EnsureCapacitySprite(ref ParticleSprite sp, int w, int h) {
        if (sp != null && sp.w >= w && sp.h >= h) return;
        int nw = Math.Max(sp != null ? sp.w : 0, (w + 127) & ~127);
        int nh = Math.Max(sp != null ? sp.h : 0, (h + 127) & ~127);
        if (sp != null) sp.Dispose();
        sp = new ParticleSprite(nw, nh);
    }

    unsafe bool TryUpdatePeek(Cluster cl, int peekOp) {
        if (!tuning.peekScreen || screenSource == null) return false;
        EnsureScreenPicked(cl);
        if (cl.sourceScreen.IsEmpty) return false;

        int cx = (int)Math.Round(cl.center.X);
        int cy = (int)Math.Round(cl.center.Y);
        float drawR = Math.Max(16f, cl.radius * 1.01f);
        int r = (int)Math.Ceiling(drawR);
        var discBox = new Rectangle(cx - r, cy - r, r * 2, r * 2);
        var vis = Rectangle.Intersect(RenderWorld, discBox);
        if (vis.Width <= 0 || vis.Height <= 0) return false;

        int srcCx = cl.sourceScreen.Left + (int)Math.Round(cl.peekNormX * cl.sourceScreen.Width);
        int srcCy = cl.sourceScreen.Top + (int)Math.Round(cl.peekNormY * cl.sourceScreen.Height);
        cl.lastViewport = new Rectangle(srcCx - r, srcCy - r, r * 2, r * 2);
        var srcVis = new Rectangle(srcCx + (vis.X - cx), srcCy + (vis.Y - cy), vis.Width, vis.Height);
        var validAbs = Rectangle.Intersect(cl.sourceScreen, srcVis);
        if (validAbs.IsEmpty) return false;

        int area = vis.Width * vis.Height;
        double interval = Budget.Level >= 3 ? PeekIntervalMs : Budget.Level == 2 ? 50.0 : 75.0;
        if (area > 350000) interval = Math.Max(interval, 50.0);
        if (area > 750000) interval = Math.Max(interval, 68.0);
        bool smallGrow = area <= 350000 && (cl.peekBounds.IsEmpty || Math.Abs(vis.Width - cl.peekBounds.Width) >= 20 || Math.Abs(vis.Height - cl.peekBounds.Height) >= 20);
        bool due = !cl.hasPeekFrame || now - cl.lastPeekMs >= interval || now < cl.lastPeekMs
                || (smallGrow && now - cl.lastPeekMs >= 26.0);
        // Pace big captures across frames so multiple simultaneous giant portals never spike a single 60 FPS frame.
        bool frameSlotOpen = !cl.hasPeekFrame || area <= 220000 || now - lastFrameCaptureMs > 8.0 || now < lastFrameCaptureMs;

        if (due && frameSlotOpen) {
            EnsureCapacitySprite(ref cl.peekSprite, vis.Width, vis.Height);
            cl.peekBounds = vis;
            int needed = vis.Width * vis.Height;
            if (peekRaw == null || peekRaw.Length < needed) peekRaw = new uint[Math.Max(needed, 256 * 256)];
            fixed (uint* raw = peekRaw) {
                if (screenSource.CaptureExact(cl.sourceScreen, srcVis, raw)) {
                    var validLocal = new Rectangle(validAbs.X - srcVis.X, validAbs.Y - srcVis.Y, validAbs.Width, validAbs.Height);
                    PortalLens.ComposeVisibleDisc(raw, vis.Width, vis.Height, cl.center.X - vis.X, cl.center.Y - vis.Y, drawR, validLocal, cl.peekSprite, peekOp);
                    cl.hasPeekFrame = true;
                    cl.lastPeekMs = now;
                    cl.lastPeekOp = peekOp;
                    lastFrameCaptureMs = now;
                }
            }
        }
        return cl.hasPeekFrame && cl.peekSprite != null && !cl.peekBounds.IsEmpty;
    }

    unsafe bool TryUpdateMirror(Cluster cl, int mirrorOp) {
        if (!tuning.wormholeOverlay || !tuning.syncWormholeContent || screenSource == null) return false;
        EnsureScreenPicked(cl);
        if (cl.keyboardScreen.IsEmpty || cl.sourceScreen.IsEmpty || cl.lastViewport.IsEmpty) return false;

        float drawR = Math.Max(16f, cl.radius * 1.01f);
        int wCx = cl.lastViewport.X + cl.lastViewport.Width / 2;
        int wCy = cl.lastViewport.Y + cl.lastViewport.Height / 2;
        int r = (int)Math.Ceiling(drawR);
        var wormDisc = new Rectangle(wCx - r, wCy - r, r * 2, r * 2);
        var wormVis = Rectangle.Intersect(cl.sourceScreen, wormDisc);
        if (wormVis.Width <= 0 || wormVis.Height <= 0) return false;

        float sx = cl.keyboardScreen.Width / 1920f;
        float sy = cl.keyboardScreen.Height / 720f;
        int kCx = cl.keyboardScreen.Left + (int)Math.Round(cl.center.X * sx);
        int kCy = cl.keyboardScreen.Top + (int)Math.Round(cl.center.Y * sy);
        int featherPad = Math.Max(24, Math.Min(64, (int)(drawR * .18f)));
        var projectedKbd = new Rectangle(
            wCx + (cl.keyboardScreen.Left - kCx) - featherPad,
            wCy + (cl.keyboardScreen.Top - kCy) - featherPad,
            cl.keyboardScreen.Width + featherPad * 2,
            cl.keyboardScreen.Height + featherPad * 2);
        wormVis = Rectangle.Intersect(wormVis, projectedKbd);
        if (wormVis.Width <= 0 || wormVis.Height <= 0) return false;

        var kSrcVis = new Rectangle(kCx + (wormVis.X - wCx), kCy + (wormVis.Y - wCy), wormVis.Width, wormVis.Height);
        var validAbs = Rectangle.Intersect(cl.keyboardScreen, kSrcVis);
        if (validAbs.IsEmpty) return false;

        int area = wormVis.Width * wormVis.Height;
        double interval = Budget.Level >= 3 ? 44.0 : Budget.Level == 2 ? 64.0 : 92.0;
        if (area > 350000) interval = Math.Max(interval, 64.0);
        if (area > 750000) interval = Math.Max(interval, 86.0);
        bool smallGrow = area <= 350000 && (cl.mirrorBounds.IsEmpty || Math.Abs(wormVis.Width - cl.mirrorBounds.Width) >= 24 || Math.Abs(wormVis.Height - cl.mirrorBounds.Height) >= 24);
        bool frameSlotOpen = !cl.hasMirrorFrame || area <= 220000 || now - lastFrameCaptureMs > 8.0 || now < lastFrameCaptureMs;
        bool due = !cl.hasMirrorFrame || now - cl.lastMirrorMs >= interval || now < cl.lastMirrorMs
                || (smallGrow && now - cl.lastMirrorMs >= 32.0);

        if (frameSlotOpen && due) {
            EnsureCapacitySprite(ref cl.mirrorSprite, wormVis.Width, wormVis.Height);
            cl.mirrorBounds = wormVis;
            int needed = wormVis.Width * wormVis.Height;
            if (peekRaw == null || peekRaw.Length < needed) peekRaw = new uint[Math.Max(needed, 256 * 256)];
            fixed (uint* raw = peekRaw) {
                if (screenSource.CaptureExact(cl.keyboardScreen, kSrcVis, raw)) {
                    var validLocal = new Rectangle(validAbs.X - kSrcVis.X, validAbs.Y - kSrcVis.Y, validAbs.Width, validAbs.Height);
                    PortalLens.ComposeVisibleDisc(raw, wormVis.Width, wormVis.Height, wCx - wormVis.X, wCy - wormVis.Y, drawR, validLocal, cl.mirrorSprite, mirrorOp);
                    cl.hasMirrorFrame = true;
                    cl.lastMirrorMs = now;
                    cl.lastMirrorOp = mirrorOp;
                    lastFrameCaptureMs = now;
                }
            }
        }
        return cl.hasMirrorFrame && cl.mirrorSprite != null && !cl.mirrorBounds.IsEmpty;
    }

    void ComputeArrayGeometry(out PointF center, out float spanR, out float outerR) {
        float sx = 0f, sy = 0f, sumR = 0f;
        int cnt = activeClusters.Count;
        for (int i = 0; i < cnt; i++) {
            sx += activeClusters[i].center.X;
            sy += activeClusters[i].center.Y;
            sumR += activeClusters[i].radius;
        }
        center = new PointF(sx / cnt, sy / cnt);
        float maxD = 0f;
        for (int i = 0; i < cnt; i++) {
            float d = Distance(center, activeClusters[i].center);
            if (d > maxD) maxD = d;
        }
        float avgR = sumR / cnt;
        spanR = maxD;
        // Outer double-diamond mandala wraps around all active key portals like Doctor Strange's sanctum spell array.
        outerR = Math.Min(420f, Math.Max(124f, spanR + avgR * .85f));
    }

    // Draw the grand Eldritch Mandala spell array connecting 2+ simultaneous portals:
    // dual interlocking glowing diamond/square frames, node constellation beams, orbital ring, and central sanctum core.
    void DrawEldritchArray(int baseRgb, int brightRgb, int hotRgb, float timeSec) {
        int cnt = activeClusters.Count;
        if (cnt < 2 || tuning.runes <= 0) return;

        float runeScale = tuning.runes * .01f;
        float sumFade = 0f, sumSwept = 0f;
        for (int i = 0; i < cnt; i++) {
            sumFade += activeClusters[i].fade;
            sumSwept += Unit(activeClusters[i].swept / 2.2f);
        }
        float presence = (sumFade / cnt) * (sumSwept / cnt);
        float powerBoost = Math.Min(1.25f, .78f + (cnt - 2) * .16f);
        float alpha = Math.Min(1f, presence * runeScale * powerBoost);
        if (alpha <= .04f) return;

        PointF center; float spanR, outerR;
        ComputeArrayGeometry(out center, out spanR, out outerR);
        float spin = timeSec * .42f * (tuning.speed * .01f);

        // 1. Dual interlocking luminous squares (45 deg offset -> iconic 8-point Eldritch diamond frame).
        for (int sq = 0; sq < 2; sq++) {
            float rot = (sq == 0 ? spin : -spin * .72f) + sq * (float)(Math.PI * .25);
            float r = sq == 0 ? outerR : outerR * .94f;
            float sqA = Math.Min(1f, alpha * (sq == 0 ? .88f : .72f));
            var corners = new PointF[4];
            for (int k = 0; k < 4; k++) {
                float a = rot + k * (float)(Math.PI * .5);
                corners[k] = new PointF(center.X + Cos(a) * r, center.Y + Sin(a) * r);
            }
            for (int k = 0; k < 4; k++) {
                var p0 = corners[k];
                var p1 = corners[(k + 1) % 4];
                // Outer fiery aura stroke + incandescent core line.
                layer.StrokeAdd(p0, p1, baseRgb, sqA * .68f, 3.2f);
                layer.StrokeAdd(p0, p1, hotRgb, sqA * .92f, 1.35f);
                // Soft glow beads along the square edges + bright corner flares.
                var mid = Lerp(p0, p1, .5f);
                layer.StampAdd(haloSprite, mid.X, mid.Y, 34f, 34f, 0f, (int)(72 * sqA));
                layer.StampAdd(haloSprite, p0.X, p0.Y, 44f, 44f, 0f, (int)(120 * sqA));
                layer.StampAdd(hotSprite, p0.X, p0.Y, 20f, 20f, 0f, (int)(190 * sqA));
            }
        }

        // 2. Orbital spell ring threading through the active key nodes.
        float orbitR = Math.Max(68f, spanR);
        int ringSegs = Budget.Count(44);
        float ringA = Math.Min(1f, alpha * .64f);
        var prevOrb = new PointF(center.X + Cos(spin * 1.4f) * orbitR, center.Y + Sin(spin * 1.4f) * orbitR);
        for (int i = 1; i <= ringSegs; i++) {
            float a = spin * 1.4f + i * Tau / ringSegs;
            var curOrb = new PointF(center.X + Cos(a) * orbitR, center.Y + Sin(a) * orbitR);
            layer.StrokeAdd(prevOrb, curOrb, brightRgb, ringA, 1.55f);
            prevOrb = curOrb;
        }

        // 3. Constellation energy links connecting sorted key-portal nodes + spokes to central core.
        var order = new int[cnt];
        var angles = new float[cnt];
        for (int i = 0; i < cnt; i++) {
            order[i] = i;
            angles[i] = (float)Math.Atan2(activeClusters[i].center.Y - center.Y, activeClusters[i].center.X - center.X);
        }
        Array.Sort(angles, order);

        float linkA = Math.Min(1f, alpha * .74f);
        for (int i = 0; i < cnt; i++) {
            var aPt = activeClusters[order[i]].center;
            var bPt = activeClusters[order[(i + 1) % cnt]].center;
            if (cnt > 2 || i == 0) {
                layer.StrokeAdd(aPt, bPt, baseRgb, linkA * .62f, 2.4f);
                layer.StrokeAdd(aPt, bPt, hotRgb, linkA * .82f, 1.15f);
            }
            // Energy spoke into the central sanctum core.
            layer.StrokeAdd(aPt, center, brightRgb, linkA * .52f, 1.25f);
        }

        // 4. Central Sanctum Core: luminous inner circle + counter-rotating star sigil.
        float coreR = Math.Max(34f, Math.Min(78f, outerR * .34f));
        float coreA = Math.Min(1f, alpha * .86f);
        int coreSegs = Budget.Count(28);
        var pPrev = new PointF(center.X + Cos(-spin * 2f) * coreR, center.Y + Sin(-spin * 2f) * coreR);
        for (int i = 1; i <= coreSegs; i++) {
            float a = -spin * 2f + i * Tau / coreSegs;
            var pCur = new PointF(center.X + Cos(a) * coreR, center.Y + Sin(a) * coreR);
            layer.StrokeAdd(pPrev, pCur, baseRgb, coreA * .72f, 2.4f);
            layer.StrokeAdd(pPrev, pCur, hotRgb, coreA * .90f, 1.2f);
            pPrev = pCur;
        }
        // Inner counter-rotating hexagram / octagram star inside the central core.
        int polyN = cnt >= 3 ? 3 : 4;
        int layers = 2;
        for (int l = 0; l < layers; l++) {
            float rot = -spin * 1.9f + l * (float)(Math.PI / polyN);
            float sr = coreR * .86f;
            for (int k = 0; k < polyN; k++) {
                float a0 = rot + k * Tau / polyN;
                float a1 = rot + (k + 1) * Tau / polyN;
                var q0 = new PointF(center.X + Cos(a0) * sr, center.Y + Sin(a0) * sr);
                var q1 = new PointF(center.X + Cos(a1) * sr, center.Y + Sin(a1) * sr);
                layer.StrokeAdd(q0, q1, hotRgb, coreA * .72f, 1.1f);
            }
        }
        layer.StampAdd(haloSprite, center.X, center.Y, coreR * 1.35f, coreR * 1.35f, 0f, (int)(92 * coreA));
    }

    static uint Dim(uint c, uint k) {
        return (((c & 0xff00ff) * k >> 8) & 0xff00ff) | ((((c >> 8) & 0xff00ff) * k) & 0xff00ff00);
    }

    static unsafe void BlitPeek1to1(ParticleSprite sprite, Rectangle bounds, uint* dstPixels, int dstW, int dstH, bool overwrite) {
        if (sprite == null || bounds.IsEmpty) return;
        int validW = Math.Min(sprite.w, bounds.Width);
        int validH = Math.Min(sprite.h, bounds.Height);
        int ox = bounds.X, oy = bounds.Y;
        int sx0 = Math.Max(0, -ox), sy0 = Math.Max(0, -oy);
        int sx1 = Math.Min(validW, dstW - ox), sy1 = Math.Min(validH, dstH - oy);
        if (sx0 >= sx1 || sy0 >= sy1) return;
        int sw = sprite.w;
        long copyBytes = (long)(sx1 - sx0) * 4L;
        fixed (uint* src = sprite.data) {
            if (overwrite) {
                for (int sy = sy0; sy < sy1; sy++)
                    Buffer.MemoryCopy(src + sy * sw + sx0, dstPixels + (oy + sy) * dstW + ox + sx0, copyBytes, copyBytes);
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

    // Fast native-memory desktop compositor path (matches BlackHole/InkSplash):
    // bypasses GDI+ DrawImage scaling/blending so 1:1 native portal pixels blit via memcpy at full 60 FPS.
    public unsafe void DrawDesktop(Surface.Dib dib, int w, int h) {
        if (!Active) return;
        if (w != 1920 || h != 720 || RenderWorld.X != 0 || RenderWorld.Y != 0 || RenderWorld.Width != 1920 || RenderWorld.Height != 720) {
            using (var g = Graphics.FromImage(dib.bitmap)) Draw(g, w, h, 0, 0, null, Rectangle.Empty);
            return;
        }
        RenderCore(null, (uint*)dib.pixels, w, h);
    }

    protected override void Paint(Graphics g, int w, int h, Bitmap image, Rectangle sample) {
        unsafe { RenderCore(g, null, w, h); }
    }

    unsafe void RenderCore(Graphics g, uint* directPixels, int w, int h) {
        EnsureSprites();
        BeginLayer(ref layer, .86f);

        int baseRgb = color & 0xffffff;
        int hotRgb = Mix(baseRgb, 0xfff8dc, .78f);
        int brightRgb = Mix(baseRgb, 0xffd27a, .42f);
        int emberRgb = Mix(baseRgb, 0x7c1504, .62f);
        float timeSec = (float)(now * .001);

        // 1. Portal interior: live 1:1 native-pixel cross-screen peek or dark-warm veil + arcane inner mandala.
        bool firstPeek = true;
        for (int ci = 0; ci < activeClusters.Count; ci++) {
            var cl = activeClusters[ci];
            float fade = cl.fade;
            float ringFull = Smooth(cl.swept / (Tau * .92f));
            float openFrac = Smooth((cl.radius - 42f) / 85f);
            float portalDepth = ringFull * fade * (.38f + .62f * openFrac);

            if (portalDepth > .04f && cl.radius > 16f) {
                int peekOp = Math.Min(255, (int)(255 * Math.Min(1f, ringFull * fade * (.88f + .12f * openFrac))));
                if (peekOp > 4 && TryUpdatePeek(cl, peekOp)) {
                    if (directPixels != null) {
                        BlitPeek1to1(cl.peekSprite, cl.peekBounds, directPixels, w, h, firstPeek);
                    } else if (g != null) {
                        var prevInterp = g.InterpolationMode;
                        var prevSmooth = g.SmoothingMode;
                        var prevComp = g.CompositingMode;
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
                        if (firstPeek) g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                        var srcRect = new Rectangle(0, 0, cl.peekBounds.Width, cl.peekBounds.Height);
                        g.DrawImage(cl.peekSprite.AsBitmap(), cl.peekBounds, srcRect, GraphicsUnit.Pixel);
                        g.CompositingMode = prevComp;
                        g.InterpolationMode = prevInterp;
                        g.SmoothingMode = prevSmooth;
                    }
                    firstPeek = false;
                } else {
                    float d = cl.radius * 2.02f;
                    layer.Stamp(veilSprite, cl.center.X, cl.center.Y, d, d, 0f, (int)(220 * portalDepth));
                }
            }

            float runeScale = tuning.runes * .01f;
            float runeAlpha = ringFull * fade * (.28f + .52f * openFrac) * runeScale;
            if (runeAlpha > .04f && cl.radius > 24f) {
                float rInner = cl.radius * .78f;
                float rMid = cl.radius * .60f;
                float t = timeSec * (tuning.speed * .01f);
                float rot1 = t * .85f + Noise(cl.seed, 7) * Tau;
                float rot2 = -t * 1.15f + Noise(cl.seed, 9) * Tau;

                if (openFrac > .15f) {
                    float sqAlpha = Math.Min(1f, runeAlpha * Smooth((openFrac - .15f) / .45f) * .48f);
                    for (int q = 0; q < 2; q++) {
                        float baseA = (q == 0 ? rot1 : rot1 + (float)(Math.PI * .25));
                        for (int e = 0; e < 4; e++) {
                            float a0 = baseA + e * (float)(Math.PI * .5);
                            float a1 = a0 + (float)(Math.PI * .5);
                            var p0 = new PointF(cl.center.X + Cos(a0) * rInner, cl.center.Y + Sin(a0) * rInner);
                            var p1 = new PointF(cl.center.X + Cos(a1) * rInner, cl.center.Y + Sin(a1) * rInner);
                            layer.StrokeAdd(p0, p1, brightRgb, sqAlpha, 1.15f);
                        }
                    }
                }

                int segs = Budget.Count(cl.radius > 160f ? 32 : 24);
                float ringRuneA = Math.Min(1f, runeAlpha * .45f);
                float tickRuneA = Math.Min(1f, runeAlpha * .40f);
                for (int i = 0; i < segs; i++) {
                    float a0 = rot2 + i * Tau / segs;
                    float a1 = a0 + Tau / segs * .52f;
                    var q0 = new PointF(cl.center.X + Cos(a0) * rMid, cl.center.Y + Sin(a0) * rMid);
                    var q1 = new PointF(cl.center.X + Cos(a1) * rMid, cl.center.Y + Sin(a1) * rMid);
                    layer.StrokeAdd(q0, q1, baseRgb, ringRuneA, 1.0f);
                    if (i % 3 == 0) {
                        var t0 = new PointF(cl.center.X + Cos(a0) * (rMid - 4f), cl.center.Y + Sin(a0) * (rMid - 4f));
                        var t1 = new PointF(cl.center.X + Cos(a0) * (rMid + 4.5f), cl.center.Y + Sin(a0) * (rMid + 4.5f));
                        layer.StrokeAdd(t0, t1, hotRgb, tickRuneA, 1.0f);
                    }
                }
            }
        }

        // 2. Multi-key grand Eldritch spell array (dual interlocking diamond frames + constellation links + core).
        DrawEldritchArray(baseRgb, brightRgb, hotRgb, timeSec);

        // 3. Fiery sling-ring arcs: ambient halo + braided rough spark strands + incandescent drawing tip.
        for (int ci = 0; ci < activeClusters.Count; ci++) {
            var cl = activeClusters[ci];
            float fade = cl.fade;
            if (fade <= .01f || cl.radius < 2f) continue;

            float span = Math.Min(Tau, Math.Max(.18f, cl.swept));
            float seedPhase = Noise(cl.seed, 19) * Tau;
            bool drawing = cl.swept < Tau * .98f;
            int arcSteps = Math.Max(14, Math.Min(84, (int)(span * cl.radius / 10f)));
            arcSteps = Math.Max(12, Budget.Count(arcSteps));

            int haloCount = Math.Max(8, arcSteps / 2);
            float haloSize = Math.Min(42f, 18f + cl.radius * .08f);
            for (int i = 0; i <= haloCount; i++) {
                float u = i / (float)haloCount;
                float theta = cl.angle - (1f - u) * span * cl.spinDir;
                float trailIntensity = drawing ? (.25f + .75f * u * u) : (.72f + .28f * (float)Math.Sin(u * Math.PI * 2f + timeSec * 12f));
                var pt = RingPoint(cl.center, cl.radius, theta, seedPhase, timeSec, 2.0f);
                if (!NearWorld(pt.X, pt.Y, haloSize)) continue;
                int op = (int)(78 * fade * trailIntensity);
                if (op > 4) layer.StampAdd(haloSprite, pt.X, pt.Y, haloSize, haloSize, 0f, op);
            }

            float rimScale = Math.Min(1.6f, .95f + cl.radius / 220f);
            for (int strand = 0; strand < 3; strand++) {
                float rOff = (strand - 1) * Math.Min(11f, 2.6f + cl.radius * .016f);
                float wob = (2.4f + strand * 1.4f) * rimScale;
                float sPhase = seedPhase + strand * 2.13f;
                int sColor = strand == 1 ? hotRgb : (strand == 0 ? brightRgb : baseRgb);
                float sWidth = (strand == 1 ? 2.15f : 1.45f) * Math.Min(1.35f, rimScale);
                float sBaseAlpha = strand == 1 ? .92f : .68f;

                var prevPt = RingPoint(cl.center, cl.radius + rOff, cl.angle - span * cl.spinDir, sPhase, timeSec, wob);
                for (int i = 1; i <= arcSteps; i++) {
                    float u = i / (float)arcSteps;
                    float theta = cl.angle - (1f - u) * span * cl.spinDir;
                    var curPt = RingPoint(cl.center, cl.radius + rOff, theta, sPhase, timeSec, wob);
                    if (NearWorld(prevPt.X, prevPt.Y, 80f) || NearWorld(curPt.X, curPt.Y, 80f)) {
                        float crackle = .62f + .38f * (float)Math.Sin(theta * 13f - timeSec * 22f + strand * 1.9f);
                        float tail = drawing ? (.18f + .82f * u) : 1f;
                        float alpha = fade * sBaseAlpha * crackle * tail;
                        layer.StrokeAdd(prevPt, curPt, sColor, alpha, sWidth);
                    }
                    prevPt = curPt;
                }
            }

            // Dense crackling welding-arc flashes distributed around the ring rim (iconic Doctor Strange arc sparks).
            int weldNodes = Budget.Count(Math.Min(46, Math.Max(18, (int)(span * cl.radius / 20f))));
            float sparkDensityBoost = Math.Min(1.35f, .75f + .35f * (tuning.sparks * .01f));
            for (int wi = 0; wi < weldNodes; wi++) {
                float u = (wi + Noise(cl.seed + wi, 51) * .72f) / weldNodes;
                if (u > 1f) u -= 1f;
                float theta = cl.angle - (1f - u) * span * cl.spinDir;
                float freq = 14f + Noise(cl.seed + wi, 53) * 24f;
                float phase = Noise(cl.seed + wi, 59) * Tau;
                float wave = Math.Max(0f, (float)Math.Sin(timeSec * freq + phase));
                // Sharp welding flicker: bright bursts interspersed with steady glowing ember knots.
                float burst = wave * wave * wave;
                float spike = burst * burst * wave;
                float tail = drawing ? (.25f + .75f * u) : 1f;
                float intensity = fade * tail * sparkDensityBoost * (.22f + .78f * burst);
                if (intensity < .16f) continue;

                float rJitter = (Noise(cl.seed + wi, 61) - .5f) * Math.Min(20f, 6f + cl.radius * .03f);
                var pt = RingPoint(cl.center, cl.radius + rJitter, theta, seedPhase, timeSec, 2.5f);
                if (!NearWorld(pt.X, pt.Y, 80f)) continue;
                float coreSz = (7.5f + 13.5f * spike) * Math.Min(1.35f, rimScale);
                layer.StampAdd(hotSprite, pt.X, pt.Y, coreSz, coreSz, 0f, Math.Min(255, (int)(240 * intensity)));

                if (burst > .42f) {
                    float bloomSz = (18f + 22f * spike) * Math.Min(1.35f, rimScale);
                    layer.StampAdd(haloSprite, pt.X, pt.Y, bloomSz, bloomSz, 0f, Math.Min(255, (int)(165 * intensity)));
                    // Short razor-sharp welding crackle rays popping off the arc flash point.
                    int rays = spike > .45f ? 3 : 2;
                    for (int rIdx = 0; rIdx < rays; rIdx++) {
                        float rayAngle = theta + (Noise(cl.seed + wi * 7 + rIdx, 67) - .5f) * 2.6f + (rIdx == 0 ? 1.57f : -1.57f) * .45f;
                        float rayLen = (8f + 16f * spike) * Math.Min(1.3f, rimScale);
                        var q1 = new PointF(pt.X + Cos(rayAngle) * rayLen, pt.Y + Sin(rayAngle) * rayLen);
                        layer.StrokeAdd(pt, q1, rIdx == 0 ? 0xffffff : hotRgb, Math.Min(1f, intensity * 1.15f), 1.35f + spike * .8f);
                    }
                }
            }

            int leads = cl.swept > Tau * .85f ? (cl.radius > 160f ? 3 : 2) : 1;
            for (int l = 0; l < leads; l++) {
                float theta = cl.angle - l * (Tau / leads) * cl.spinDir;
                var tip = RingPoint(cl.center, cl.radius, theta, seedPhase, timeSec, 1.5f);
                if (!NearWorld(tip.X, tip.Y, 80f)) continue;
                float tipSize = (l == 0 ? 28f : 20f) * (drawing ? 1.20f : 1.0f) * Math.Min(1.35f, rimScale);
                layer.StampAdd(hotSprite, tip.X, tip.Y, tipSize, tipSize, 0f, (int)(255 * fade));
            }
        }

        // 3. Tangential flying sparks with velocity-stretched incandescent streaks & cooling embers.
        float streakBoost = .75f + .25f * (tuning.sparks * .01f);
        for (int i = 0; i < sparks.Count; i++) {
            var s = sparks[i];
            float u = Unit(s.age / s.life);
            float alive = 1f - u;
            float flicker = .74f + .26f * (float)Math.Sin(s.age * 46f + s.flicker);
            float alpha = alive * alive * s.heat * flicker;
            if (alpha <= .02f) continue;

            int rgb;
            if (u < .24f) rgb = Mix(s.isCore ? 0xffffff : hotRgb, brightRgb, u / .24f);
            else if (u < .64f) rgb = Mix(brightRgb, baseRgb, (u - .24f) / .40f);
            else rgb = Mix(baseRgb, emberRgb, (u - .64f) / .36f);

            float dx = s.x - s.px, dy = s.y - s.py;
            float streak = (s.isCore ? 2.65f : 2.15f) * streakBoost;
            var tail = new PointF(s.x - dx * streak, s.y - dy * streak);
            var head = new PointF(s.x, s.y);
            layer.StrokeAdd(tail, head, rgb, Math.Min(1f, alpha * 1.15f), s.width);

            if (s.isCore && u < .45f) {
                float glow = (6.0f + s.width * 2.4f) * (1f - u);
                layer.StampAdd(hotSprite, s.x, s.y, glow, glow, 0f, (int)(185 * alpha));
            } else if (u < .22f && alpha > .55f) {
                layer.StrokeAdd(head, head, 0xffffff, alpha * .92f, s.width * .85f);
            }
        }

        if (directPixels != null) {
            if (firstPeek) layer.BlitTo(directPixels, w, h);
            else layer.BlitOverTo(directPixels, w, h);
        } else if (g != null) {
            layer.Present(g);
        }
    }
}
