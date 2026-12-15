using System;
using System.Collections.Generic;
using System.Drawing;

internal sealed class AudioMatrixTuning {
    public int style = 0;       // 0 = Keycap Spectrum Matrix, 1 = Fluid Wave Aurora, 2 = Beat Particle Storm
    public int sensitivity = 125; // 50 - 250 (%)
    public int trail = 100;       // 40 - 180 (%)
    public bool spectrumColor = true;

    public void Clamp() {
        style = Math.Max(0, Math.Min(2, style));
        sensitivity = Math.Max(50, Math.Min(250, sensitivity));
        trail = Math.Max(40, Math.Min(180, trail));
    }

    public AudioMatrixTuning Copy() {
        return new AudioMatrixTuning { style = style, sensitivity = sensitivity, trail = trail, spectrumColor = spectrumColor };
    }
}

// Real-time system audio & keystroke visualizer mapped 1:1 to the calibrated IPI 84 physical key matrix.
// Renders at 60 FPS directly to the desktop compositor DIB surface, automatically waking on music playback
// and sleeping at 0% CPU when silent and idle.
internal sealed class AudioMatrix : SkillScene, IDisposable {
    public const string Id = "hahhub-audiomatrix";
    public const int DefaultColor = 0x18ff6d;
    public int color = DefaultColor;
    public AudioMatrixTuning tuning = new AudioMatrixTuning();

    const int Cols = AudioSpectrum.BandCount; // 15 columns aligned horizontally with IPI 84
    const int Rows = 6;                       // 6 physical rows (0=F-row top, 5=Spacebar bottom)
    const int MaxSparks = 340;
    const int MaxRings = 16;

    struct KeyCell {
        public LayoutKey key;
        public int col;
        public int row; // 0 = bottom (Spacebar), 5 = top (F-row) for bottom-up spectrum bars!
        public float xNorm;
    }

    struct Spark {
        public float x, y, vx, vy, size, age, life, phase;
        public int rgb;
    }

    struct BeatRing {
        public PointF pos;
        public float maxR;
        public double birth, life;
        public int rgb;
    }

    readonly KeyCell[] cells;
    readonly float[] liveBands = new float[Cols];
    readonly float[] livePeaks = new float[Cols];
    readonly float[] liveWave = new float[64];
    readonly float[] keyPulse = new float[Cols];
    readonly float[] keyPulseVel = new float[Cols];
    readonly float[] dispBands = new float[Cols];
    readonly float[] dispPeaks = new float[Cols];
    readonly List<Spark> sparks = new List<Spark>(MaxSparks);
    readonly List<BeatRing> rings = new List<BeatRing>(MaxRings);
    readonly Random rng;

    AudioSpectrum source;
    ParticleSurface layer;
    ParticleSprite softGlow, hotDot;
    double lastStepMs = -1;
    double lastBeatRingMs = -1e9;
    float curBass, curMid, curHigh, curBeat, curLevel;
    bool audioActive;

    // 6-stop cyber aurora palette across the 15 columns: emerald -> cyan -> ice blue -> violet -> magenta -> warm gold
    static readonly int[] AuroraStops = { 0x18ff6d, 0x00f0ff, 0x38a8ff, 0x9b5cff, 0xff4fd8, 0xffd166 };

    public AudioMatrix(GlassData data, Func<double> time = null) : base(data, time) {
        rng = new Random(time == null ? Guid.NewGuid().GetHashCode() : 20261216);
        cells = BuildKeyMatrix(data);
    }

    static KeyCell[] BuildKeyMatrix(GlassData data) {
        if (data == null || data.keys == null) return new KeyCell[0];
        var list = new KeyCell[data.keys.Length];
        float minX = float.MaxValue, maxX = float.MinValue;
        float minY = float.MaxValue, maxY = float.MinValue;
        for (int i = 0; i < data.keys.Length; i++) {
            var c = Center(data.keys[i].cap);
            if (c.X < minX) minX = c.X; if (c.X > maxX) maxX = c.X;
            if (c.Y < minY) minY = c.Y; if (c.Y > maxY) maxY = c.Y;
        }
        float spanX = Math.Max(1f, maxX - minX);
        float spanY = Math.Max(1f, maxY - minY);
        for (int i = 0; i < data.keys.Length; i++) {
            var k = data.keys[i];
            var c = Center(k.cap);
            float nx = Math.Max(0f, Math.Min(1f, (c.X - minX) / spanX));
            float ny = Math.Max(0f, Math.Min(1f, (c.Y - minY) / spanY));
            int col = Math.Max(0, Math.Min(Cols - 1, (int)Math.Round(nx * (Cols - 1))));
            // Flip Y so row 0 = bottom (Spacebar), row 5 = top (Esc/F-row)
            int rowFromTop = Math.Max(0, Math.Min(Rows - 1, (int)Math.Round(ny * (Rows - 1))));
            int row = (Rows - 1) - rowFromTop;
            list[i] = new KeyCell { key = k, col = col, row = row, xNorm = nx };
        }
        return list;
    }

    public void SetSource(AudioSpectrum spectrum) {
        source = spectrum;
    }

    public bool HasLiveAudio {
        get { return source != null && source.HasRecentAudio(1500); }
    }

    public override bool Active {
        get {
            if (audioActive || HasLiveAudio) return true;
            if (sparks.Count > 0 || rings.Count > 0 || base.Active) return true;
            for (int i = 0; i < Cols; i++) if (dispBands[i] > 0.012f || dispPeaks[i] > 0.015f || keyPulse[i] > 0.012f) return true;
            return false;
        }
    }

    public override bool SupportsDesktopDirect { get { return true; } }

    protected override double Tail { get { return 480; } }

    void EnsureSprites() {
        if (softGlow != null) return;
        softGlow = BakeGlow(40, 0xffffff, 0x80c8ff, 2.0f, 0.85f);
        hotDot = BakeGlow(24, 0xffffff, 0xffffff, 2.6f, 1.0f);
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
                int rgb = Mix(innerRgb, outerRgb, Math.Min(1f, r * 1.1f));
                int a = Math.Min(255, Math.Max(0, (int)(f * maxA * 255f)));
                int cr = ((rgb >> 16) & 255) * a / 255;
                int cg = ((rgb >> 8) & 255) * a / 255;
                int cb = (rgb & 255) * a / 255;
                sp.data[y * size + x] = (uint)((a << 24) | (cr << 16) | (cg << 8) | cb);
            }
        }
        return sp;
    }

    int ColumnColor(float u, float boost = 0f) {
        int baseCol;
        if (tuning.spectrumColor) {
            float s = Math.Max(0f, Math.Min(1f, u)) * (AuroraStops.Length - 1);
            int idx = Math.Min(AuroraStops.Length - 2, (int)s);
            baseCol = Mix(AuroraStops[idx], AuroraStops[idx + 1], s - idx);
        } else {
            int main = color & 0xffffff;
            int hi = Mix(main, 0x62f4ff, .42f);
            baseCol = Mix(main, hi, Math.Max(0f, Math.Min(1f, u)));
        }
        return boost > 0.01f ? Mix(baseCol, 0xffffff, Math.Min(0.75f, boost)) : baseCol;
    }

    public override void Strike(LayoutKey key) {
        if (key == null) return;
        double t = clock();
        if (!BeginContact(key)) return;
        var c = Center(key.cap);
        int col = Math.Max(0, Math.Min(Cols - 1, (int)Math.Round(key.x * (Cols - 1))));

        // Inject crisp local spectrum wave + neighbor ripple so typing interacts directly with the music!
        keyPulse[col] = Math.Min(1.25f, keyPulse[col] + 0.92f);
        if (col > 0) keyPulseVel[col - 1] += 2.6f;
        if (col < Cols - 1) keyPulseVel[col + 1] += 2.6f;

        int colRgb = ColumnColor(col / (float)(Cols - 1), 0.15f);
        if (rings.Count >= MaxRings) rings.RemoveAt(0);
        rings.Add(new BeatRing { pos = c, maxR = 230f, birth = t, life = 520, rgb = colRgb });

        int cnt = Budget.Count(16);
        int cap = Budget.Count(MaxSparks);
        for (int i = 0; i < cnt; i++) {
            if (sparks.Count >= cap) sparks.RemoveAt(0);
            float a = (float)(rng.NextDouble() * Math.PI * 2.0);
            float spd = 80f + (float)rng.NextDouble() * 260f;
            sparks.Add(new Spark {
                x = c.X + (float)(rng.NextDouble() - .5) * key.cap.Width * .9f,
                y = c.Y + (float)(rng.NextDouble() - .5) * key.cap.Height * .7f,
                vx = Cos(a) * spd,
                vy = Sin(a) * spd * .65f - 110f - (float)rng.NextDouble() * 90f,
                size = 1.6f + (float)rng.NextDouble() * 2.6f,
                age = 0f,
                life = .40f + (float)rng.NextDouble() * .45f,
                phase = (float)(rng.NextDouble() * 6.28318f),
                rgb = (i % 3 == 0) ? Mix(colRgb, 0xffffff, .65f) : colRgb
            });
        }
    }

    public override void Clear() {
        base.Clear();
        Array.Clear(liveBands, 0, Cols);
        Array.Clear(livePeaks, 0, Cols);
        Array.Clear(liveWave, 0, liveWave.Length);
        Array.Clear(keyPulse, 0, Cols);
        Array.Clear(keyPulseVel, 0, Cols);
        Array.Clear(dispBands, 0, Cols);
        Array.Clear(dispPeaks, 0, Cols);
        sparks.Clear();
        rings.Clear();
        lastStepMs = -1;
        curBass = curMid = curHigh = curBeat = curLevel = 0f;
        audioActive = false;
    }

    protected override void Step() {
        base.Step();
        double prev = lastStepMs < 0 ? now : lastStepMs;
        lastStepMs = now;
        float dt = (float)Math.Max(0, Math.Min(.08, (now - prev) * .001));
        float sens = tuning.sensitivity * 0.01f;
        float trailFactor = tuning.trail * 0.01f;

        if (source != null) {
            source.CopySnapshot(liveBands, livePeaks, liveWave, out curBass, out curMid, out curHigh, out curBeat, out curLevel);
            audioActive = source.HasRecentAudio(1500) && (curLevel > 0.012f || curBass > 0.012f);
        } else {
            audioActive = false;
            curBass = curMid = curHigh = curBeat = curLevel = 0f;
        }

        // Propagate keystroke virtual ripples across columns and decay smoothly
        float decay = (float)Math.Pow(0.08 / Math.Max(0.4, trailFactor), dt);
        float peakFall = (0.72f / Math.Max(0.4f, trailFactor)) * dt;
        float[] nextVel = new float[Cols];
        for (int i = 0; i < Cols; i++) {
            keyPulse[i] = Math.Max(0f, Math.Min(1.2f, keyPulse[i] + keyPulseVel[i] * dt));
            keyPulse[i] *= decay;
            if (keyPulse[i] < 0.008f) keyPulse[i] = 0f;
            float spread = keyPulseVel[i] * (float)Math.Pow(0.04, dt);
            if (i > 0) nextVel[i - 1] += spread * 0.14f;
            if (i < Cols - 1) nextVel[i + 1] += spread * 0.14f;
            nextVel[i] += spread * 0.52f;
        }
        Array.Copy(nextVel, keyPulseVel, Cols);

        // Combine system audio bands + keystroke ripple pulses into display bands
        for (int i = 0; i < Cols; i++) {
            float target = Math.Min(1f, liveBands[i] * sens + keyPulse[i] * 0.85f);
            if (target > dispBands[i]) dispBands[i] += (target - dispBands[i]) * Math.Min(1f, dt * 24f);
            else dispBands[i] = Math.Max(0f, dispBands[i] - (dispBands[i] - target) * Math.Min(1f, dt * (9.5f / Math.Max(0.45f, trailFactor))));
            if (dispBands[i] < 0.006f) dispBands[i] = 0f;

            if (dispBands[i] >= dispPeaks[i]) dispPeaks[i] = dispBands[i];
            else dispPeaks[i] = Math.Max(dispBands[i], dispPeaks[i] - peakFall);
            if (dispPeaks[i] < 0.006f) dispPeaks[i] = 0f;
        }

        // Spawn rising audio particles on strong bass beats or in Particle Storm style!
        int sCap = Budget.Count(MaxSparks);
        if (audioActive && curBeat > 0.35f && now - lastBeatRingMs > 180) {
            lastBeatRingMs = now;
            if (rings.Count >= MaxRings) rings.RemoveAt(0);
            rings.Add(new BeatRing { pos = new PointF(960f, 380f), maxR = 620f, birth = now, life = 680, rgb = ColumnColor(0.15f, 0.2f) });
            int burst = Budget.Count(tuning.style == 2 ? 22 : 10);
            for (int k = 0; k < burst; k++) {
                if (sparks.Count >= sCap) sparks.RemoveAt(0);
                int col = rng.Next(Cols);
                float bx = 90f + (col / (float)(Cols - 1)) * 1740f;
                sparks.Add(new Spark {
                    x = bx + (float)(rng.NextDouble() - .5) * 90f,
                    y = 660f - (float)rng.NextDouble() * 140f,
                    vx = (float)(rng.NextDouble() - .5) * 140f,
                    vy = -(160f + (float)rng.NextDouble() * 260f) * (0.7f + curBass * 0.8f),
                    size = 1.8f + (float)rng.NextDouble() * 2.8f,
                    age = 0f,
                    life = .55f + (float)rng.NextDouble() * .65f,
                    phase = (float)(rng.NextDouble() * 6.28318f),
                    rgb = ColumnColor(col / (float)(Cols - 1), 0.22f)
                });
            }
        }
        if (audioActive && tuning.style == 2 && curLevel > 0.14f) {
            int emit = Budget.Count(Math.Min(10, (int)(curLevel * 12)));
            for (int k = 0; k < emit; k++) {
                if (sparks.Count >= sCap) sparks.RemoveAt(0);
                int col = rng.Next(Cols);
                float bv = dispBands[col];
                if (bv < 0.15f) continue;
                float bx = 90f + (col / (float)(Cols - 1)) * 1740f;
                sparks.Add(new Spark {
                    x = bx + (float)(rng.NextDouble() - .5) * 80f,
                    y = 670f - bv * 420f,
                    vx = (float)(rng.NextDouble() - .5) * 90f,
                    vy = -(95f + bv * 240f),
                    size = 1.6f + bv * 2.4f,
                    age = 0f,
                    life = .48f + (float)rng.NextDouble() * .55f,
                    phase = (float)(rng.NextDouble() * 6.28318f),
                    rgb = ColumnColor(col / (float)(Cols - 1), bv * 0.35f)
                });
            }
        }

        for (int i = rings.Count - 1; i >= 0; i--) {
            if (now - rings[i].birth >= rings[i].life) rings.RemoveAt(i);
        }
        for (int i = sparks.Count - 1; i >= 0; i--) {
            var s = sparks[i];
            s.age += dt;
            if (s.age >= s.life) { sparks[i] = sparks[sparks.Count - 1]; sparks.RemoveAt(sparks.Count - 1); continue; }
            s.x += (s.vx + Sin(s.phase + s.age * 10f) * 42f) * dt;
            s.y += s.vy * dt;
            s.vx *= 1f - Math.Min(.9f, dt * 1.9f);
            s.vy = s.vy * (1f - Math.Min(.9f, dt * 1.3f)) - 45f * dt;
            sparks[i] = s;
        }
    }

    protected override RectangleF SceneBounds() {
        if (!Active) return RectangleF.Empty;
        // Audio Matrix spans the calibrated keyboard grid cleanly
        if (audioActive || rings.Count > 0) return new RectangleF(0, 0, 1920, 720);
        var r = RectangleF.Empty;
        for (int i = 0; i < cells.Length; i++) {
            var cell = cells[i];
            if (dispBands[cell.col] > 0.015f || dispPeaks[cell.col] > 0.018f)
                r = Union(r, RectangleF.Inflate(cell.key.cap, 34, 34));
        }
        foreach (var c in contacts) r = Union(r, RectangleF.Inflate(c.key.cap, 50, 50));
        foreach (var s in sparks) r = Union(r, Around(new PointF(s.x, s.y), s.size * 4f + 16f, s.size * 4f + 16f));
        return r;
    }

    void DrawKeyOutline(RectangleF cap, int rgb, float alpha, float thickness) {
        if (alpha <= .02f) return;
        var tl = new PointF(cap.Left + 2, cap.Top + 2);
        var tr = new PointF(cap.Right - 2, cap.Top + 2);
        var br = new PointF(cap.Right - 2, cap.Bottom - 2);
        var bl = new PointF(cap.Left + 2, cap.Bottom - 2);
        layer.StrokeAdd(tl, tr, rgb, alpha, thickness);
        layer.StrokeAdd(tr, br, rgb, alpha, thickness);
        layer.StrokeAdd(br, bl, rgb, alpha, thickness);
        layer.StrokeAdd(bl, tl, rgb, alpha, thickness);
    }

    void DrawKeyFill(RectangleF cap, float fillRatio, int rgb, float alpha) {
        if (alpha <= .02f || fillRatio <= .02f) return;
        float topY = cap.Bottom - cap.Height * Math.Min(1f, fillRatio);
        int lines = Math.Max(2, Math.Min(6, (int)(cap.Height * fillRatio / 14f) + 2));
        float step = (cap.Bottom - topY) / lines;
        for (int i = 0; i < lines; i++) {
            float y = cap.Bottom - (i + 0.5f) * step;
            layer.StrokeAdd(new PointF(cap.Left + 5, y), new PointF(cap.Right - 5, y), rgb, alpha * 0.42f, step * 0.92f);
        }
    }

    void RenderSpectrumMatrix() {
        // Style 0: 1:1 Physical 84-keycap LED EQ Matrix with gravity peak-hold bars!
        for (int i = 0; i < cells.Length; i++) {
            var cell = cells[i];
            float val = dispBands[cell.col];
            float peak = dispPeaks[cell.col];
            float rowPos = val * Rows;   // 0..6 rows high
            float peakRow = peak * Rows; // 0..6

            int colRgb = ColumnColor(cell.xNorm, Math.Max(0f, (cell.row - 3) * 0.14f));
            var cap = cell.key.cap;

            // Lit keycap inside the frequency bar
            float fill = Math.Max(0f, Math.Min(1f, rowPos - cell.row));
            if (fill > 0.02f) {
                float energyAlpha = 0.28f + 0.68f * fill;
                DrawKeyFill(cap, fill, colRgb, energyAlpha);
                DrawKeyOutline(cap, Mix(colRgb, 0xffffff, 0.35f), energyAlpha * 0.92f, 2.2f);
                var ctr = Center(cap);
                float gsz = Math.Max(cap.Width, cap.Height) * (0.95f + 0.35f * fill);
                layer.StampAdd(softGlow, ctr.X, ctr.Y, gsz, gsz * 0.85f, 0f, (int)(75 * fill));
            } else if (audioActive && curLevel > 0.04f) {
                // Subtle unlit keycap grid trace so keyboard silhouette breathes gently with the beat
                DrawKeyOutline(cap, colRgb, 0.10f + curBass * 0.12f, 1.1f);
            }

            // Floating Peak-Hold white-hot bar riding on the peak row keycap!
            int pRowIdx = Math.Max(0, Math.Min(Rows - 1, (int)Math.Floor(peakRow)));
            if (peak > 0.08f && cell.row == pRowIdx) {
                float frac = Math.Max(0f, Math.Min(1f, peakRow - pRowIdx));
                float py = cap.Bottom - 4f - frac * (cap.Height - 8f);
                int hot = Mix(colRgb, 0xffffff, 0.78f);
                layer.StrokeAdd(new PointF(cap.Left + 6, py), new PointF(cap.Right - 6, py), colRgb, 0.80f, 5.2f);
                layer.StrokeAdd(new PointF(cap.Left + 8, py), new PointF(cap.Right - 8, py), hot, 0.98f, 2.1f);
            }
        }
    }

    void RenderFluidWaveAurora(float tSec) {
        // Style 1: Full-screen dual-ribbon fluid oscilloscope & aurora + reactive keycap halos!
        for (int i = 0; i < cells.Length; i++) {
            var cell = cells[i];
            float v = dispBands[cell.col];
            if (v < 0.06f) continue;
            int colRgb = ColumnColor(cell.xNorm, v * 0.25f);
            DrawKeyOutline(cell.key.cap, colRgb, v * 0.65f, 1.8f);
        }

        int pts = 60;
        float baseY = 365f;
        PointF prevA = PointF.Empty, prevB = PointF.Empty;
        for (int i = 0; i < pts; i++) {
            float u = i / (float)(pts - 1);
            float x = 32f + u * 1856f;
            float fCol = u * (Cols - 1);
            int c0 = Math.Min(Cols - 2, (int)fCol);
            float bAmp = dispBands[c0] * (1f - (fCol - c0)) + dispBands[c0 + 1] * (fCol - c0);
            float wSample = liveWave[Math.Min(liveWave.Length - 1, (int)(u * (liveWave.Length - 1)))];

            float waveA = (wSample * 160f + Sin(u * 14f - tSec * 6.5f) * (24f + bAmp * 145f)) * (0.45f + bAmp * 0.85f);
            float waveB = (-wSample * 115f + Cos(u * 11f + tSec * 5.2f) * (18f + bAmp * 120f)) * (0.42f + bAmp * 0.78f);
            var ptA = new PointF(x, baseY + waveA);
            var ptB = new PointF(x, baseY + waveB);

            if (i > 0) {
                int colA = ColumnColor(u, bAmp * 0.35f);
                int colB = ColumnColor(1f - u * 0.6f, 0.15f);
                float a = Math.Min(1f, 0.25f + bAmp * 0.85f + curLevel * 0.3f);
                layer.StrokeAdd(prevA, ptA, colA, a * 0.52f, 9.5f);
                layer.StrokeAdd(prevA, ptA, Mix(colA, 0xffffff, 0.72f), a * 0.96f, 2.6f);
                layer.StrokeAdd(prevB, ptB, colB, a * 0.42f, 6.5f);
                layer.StrokeAdd(prevB, ptB, Mix(colB, 0xffffff, 0.55f), a * 0.82f, 1.8f);
            }
            prevA = ptA;
            prevB = ptB;
        }
    }

    void RenderBeatParticles() {
        // Style 2: Luminous keycap energy crystals + rising vertical light beams + particle storm!
        for (int i = 0; i < cells.Length; i++) {
            var cell = cells[i];
            float v = dispBands[cell.col];
            float thresh = cell.row / (float)Rows;
            if (v <= thresh * 0.82f) continue;
            float intensity = Math.Min(1f, (v - thresh * 0.7f) * 2.2f);
            int colRgb = ColumnColor(cell.xNorm, intensity * 0.45f);
            var ctr = Center(cell.key.cap);
            float sz = Math.Max(cell.key.cap.Width, cell.key.cap.Height) * (1.15f + intensity * 0.9f);
            layer.StampAdd(softGlow, ctr.X, ctr.Y, sz, sz, 0f, (int)(110 * intensity));
            DrawKeyOutline(cell.key.cap, Mix(colRgb, 0xffffff, 0.45f), intensity * 0.88f, 2.0f);
        }
        // Subtle vertical spectrum pillars at each column center
        for (int c = 0; c < Cols; c++) {
            float v = dispBands[c];
            if (v < 0.08f) continue;
            float x = 90f + (c / (float)(Cols - 1)) * 1740f;
            float topY = 690f - v * 580f;
            int colRgb = ColumnColor(c / (float)(Cols - 1), v * 0.3f);
            layer.StrokeAdd(new PointF(x, 695f), new PointF(x, topY), colRgb, v * 0.42f, 14f);
            layer.StampAdd(hotDot, x, topY, 22f + v * 28f, 22f + v * 28f, 0f, (int)(160 * v));
        }
    }

    void RenderLayer() {
        EnsureSprites();
        BeginLayer(ref layer, .82f);
        float tSec = (float)(now * .001);

        if (tuning.style == 1) RenderFluidWaveAurora(tSec);
        else if (tuning.style == 2) RenderBeatParticles();
        else RenderSpectrumMatrix();

        // Active pressed keys highlight cleanly above audio spectrum
        foreach (var c in contacts) {
            float fade = Fade(c);
            if (fade <= .02f) continue;
            int rgb = ColumnColor(c.key.x, 0.55f);
            DrawKeyOutline(c.key.cap, rgb, fade * 0.96f, 3.2f);
            var ctr = Center(c.key.cap);
            layer.StampAdd(hotDot, ctr.X, ctr.Y, 64f, 64f, 0f, (int)(145 * fade));
        }

        // Beat & keystroke shockwave rings
        for (int i = 0; i < rings.Count; i++) {
            var r = rings[i];
            float u = Unit((now - r.birth) / r.life);
            float ease = 1f - (1f - u) * (1f - u) * (1f - u);
            float fade = (1f - u) * (1f - u);
            if (fade <= .02f) continue;
            float rad = 16f + r.maxR * ease;
            int segs = 28;
            var prev = new PointF(r.pos.X + rad, r.pos.Y);
            for (int s = 1; s <= segs; s++) {
                float a = s * 6.2831853f / segs;
                var cur = new PointF(r.pos.X + Cos(a) * rad, r.pos.Y + Sin(a) * rad * 0.72f);
                layer.StrokeAdd(prev, cur, r.rgb, fade * 0.58f, 2.8f * (1f - u * 0.4f));
                prev = cur;
            }
        }

        // Rising beat sparks & keystroke embers
        for (int i = 0; i < sparks.Count; i++) {
            var s = sparks[i];
            float u = Unit(s.age / s.life);
            float alive = 1f - u;
            var head = new PointF(s.x, s.y);
            var tail = new PointF(s.x - s.vx * .038f, s.y - s.vy * .038f);
            layer.StrokeAdd(tail, head, s.rgb, alive * .92f, s.size * (.45f + .55f * alive));
            if (u < .42f) {
                float gsz = s.size * 3.6f * (1f - u);
                layer.StampAdd(hotDot, s.x, s.y, gsz, gsz, 0f, (int)(105 * alive));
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
        if (softGlow != null) { softGlow.Dispose(); softGlow = null; }
        if (hotDot != null) { hotDot.Dispose(); hotDot = null; }
    }
}
