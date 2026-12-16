using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

internal sealed class SoundOptions {
    public bool enabled = true;
    public int volume = 80;
    public string pack = "effect"; // "effect", "chiikawa", "abstract", or custom folder name
    public bool pitchChaos = true;
    public bool spatialPan = true;

    public void Clamp() {
        volume = Math.Max(0, Math.Min(100, volume));
        if (string.IsNullOrEmpty(pack)) pack = "effect";
    }

    static string FilePath { get { return Path.Combine(Project.Data, "sound.json"); } }

    public static SoundOptions Read() {
        try {
            if (!File.Exists(FilePath)) return new SoundOptions();
            var o = Project.Json.Deserialize<SoundOptions>(File.ReadAllText(FilePath)) ?? new SoundOptions();
            o.Clamp();
            return o;
        } catch {
            return new SoundOptions();
        }
    }

    public void Save() {
        Clamp();
        Project.Atomic(FilePath, Project.Json.Serialize(this));
    }
}

internal sealed class SoundZoneMeta {
    public string name { get; set; }
    public string color { get; set; }
    public string[] words { get; set; }
    public float minX { get; set; }
    public float maxX { get; set; }
}

internal sealed class SoundPackMeta {
    public string id { get; set; }
    public string title { get; set; }
    public string titleZh { get; set; }
    public bool zoned { get; set; }
    public SoundZoneMeta[] zones { get; set; }
}

// Ultra-low-latency Win32 waveOut 44.1kHz stereo software mixer (24 voices, zero external dependencies).
internal sealed class SoundEngine : IDisposable {
    const int SampleRate = 44100;
    const int Channels = 2;
    const int BufferFrames = 512; // ~11.6 ms per block
    const int BufferCount = 4;
    const int MaxVoices = 24;

    [StructLayout(LayoutKind.Sequential)]
    struct WaveFormatEx {
        public ushort wFormatTag, nChannels;
        public uint nSamplesPerSec, nAvgBytesPerSec;
        public ushort nBlockAlign, wBitsPerSample, cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WaveHdr {
        public IntPtr lpData;
        public uint dwBufferLength, dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags, dwLoops;
        public IntPtr lpNext, reserved;
    }

    [DllImport("winmm.dll")] static extern uint waveOutOpen(out IntPtr hwo, uint deviceId, ref WaveFormatEx fmt, IntPtr callback, IntPtr instance, uint flags);
    [DllImport("winmm.dll")] static extern uint waveOutPrepareHeader(IntPtr hwo, IntPtr hdr, uint size);
    [DllImport("winmm.dll")] static extern uint waveOutUnprepareHeader(IntPtr hwo, IntPtr hdr, uint size);
    [DllImport("winmm.dll")] static extern uint waveOutWrite(IntPtr hwo, IntPtr hdr, uint size);
    [DllImport("winmm.dll")] static extern uint waveOutReset(IntPtr hwo);
    [DllImport("winmm.dll")] static extern uint waveOutClose(IntPtr hwo);

    const uint WAVE_MAPPER = 0xFFFFFFFFu;
    const uint CALLBACK_EVENT = 0x00050000u;
    const uint WHDR_DONE = 0x00000001u;
    const uint WHDR_PREPARED = 0x00000002u;

    struct Voice {
        public float[] data;
        public double pos;
        public double rate;
        public float gainL;
        public float gainR;
        public bool active;
        public int age;
    }

    sealed class LoadedPack {
        public SoundPackMeta meta;
        public List<float[]>[] zoneClips; // 0=left, 1=center, 2=right (or 0=all)
        public List<float[]> allClips = new List<float[]>();
        public int[] nextIdx = new int[4];
    }

    readonly object gate = new object();
    readonly Voice[] voices = new Voice[MaxVoices];
    readonly Random rng = new Random();
    readonly AutoResetEvent wakeEvent = new AutoResetEvent(false);
    readonly AutoResetEvent waveEvent = new AutoResetEvent(false);
    readonly Dictionary<string, float[][]> synthCache = new Dictionary<string, float[][]>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, LoadedPack> loadedPacks = new Dictionary<string, LoadedPack>(StringComparer.OrdinalIgnoreCase);
    readonly Stopwatch comboClock = Stopwatch.StartNew();

    SoundOptions options = new SoundOptions();
    IntPtr waveHandle = IntPtr.Zero;
    Thread mixThread;
    volatile bool running;
    volatile bool disposed;
    int voiceSeq;
    double lastStrikeMs = -1e9;
    int comboCount;
    int lastZone = -1;

    static readonly string[] BuiltinPackIds = { "effect", "doom-voice", "doomsday", "chiikawa", "abstract" };

    public SoundEngine() {
        InitSynthesizedBank();
    }

    public SoundOptions Options {
        get { lock (gate) return options; }
    }

    internal int LastCombo {
        get { return comboCount; }
    }

    public void Configure(SoundOptions next) {
        if (next == null) return;
        next.Clamp();
        lock (gate) {
            options = next;
        }
        if (next.enabled && next.volume > 0) EnsurePackLoaded(next.pack);
    }

    public static string UserSoundsRoot {
        get { return Path.Combine(Project.Data, "sounds"); }
    }

    public static string BundledSoundsRoot {
        get { return Path.Combine(Project.Base, "effects", "hahhub-sounds"); }
    }

    public static List<string> ListPacks() {
        var result = new List<string>(BuiltinPackIds);
        foreach (var root in new[] { BundledSoundsRoot, UserSoundsRoot }) {
            if (!Directory.Exists(root)) continue;
            try {
                foreach (var dir in Directory.GetDirectories(root)) {
                    string name = Path.GetFileName(dir);
                    if (string.IsNullOrEmpty(name)) continue;
                    if (!result.Any(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase)))
                        result.Add(name);
                }
            } catch { }
        }
        return result;
    }

    public static SoundPackMeta ReadPackMeta(string packId) {
        if (string.Equals(packId, "chiikawa", StringComparison.OrdinalIgnoreCase)) {
            var disk = TryReadMetaFromDisk("chiikawa");
            if (disk != null) return disk;
            return DefaultChiikawaMeta();
        }
        if (string.Equals(packId, "doom-voice", StringComparison.OrdinalIgnoreCase)) {
            var disk = TryReadMetaFromDisk("doom-voice");
            if (disk != null) return disk;
            return new SoundPackMeta {
                id = "doom-voice", title = "DOOM! DOOM!! Voice Spam", titleZh = "DOOM! 魔性连喊", zoned = true,
                zones = new[] {
                    new SoundZoneMeta { name = "DOOM!", color = "#18FF6D", minX = 0f, maxX = .34f, words = new[] { "DOOM!", "DOOOM!!", "DOOM!" } },
                    new SoundZoneMeta { name = "DOOM!!", color = "#52F5FF", minX = .34f, maxX = .66f, words = new[] { "DOOM!!", "I AM DOOM!", "DOOM!" } },
                    new SoundZoneMeta { name = "DOOM!!!", color = "#FFD166", minX = .66f, maxX = 1.01f, words = new[] { "DOOM!!!", "DOOM!!", "DOOM!" } }
                }
            };
        }
        if (string.Equals(packId, "doomsday", StringComparison.OrdinalIgnoreCase)) {
            var disk = TryReadMetaFromDisk("doomsday");
            if (disk != null) return disk;
            return new SoundPackMeta {
                id = "doomsday", title = "Avengers Doomsday · Doom & Iron Man", titleZh = "复联5 毁灭博士 · 面具下钢铁侠", zoned = true,
                zones = new[] {
                    new SoundZoneMeta { name = "毁灭绿焰", color = "#18FF6D", minX = 0f, maxX = .34f, words = new[] { "DOOM!", "绿焰秘术", "ARCANE!" } },
                    new SoundZoneMeta { name = "面具揭开", color = "#4DF3FF", minX = .34f, maxX = .66f, words = new[] { "面具裂开!", "MARK V", "J.A.R.V.I.S." } },
                    new SoundZoneMeta { name = "钢铁侠觉醒", color = "#FF5E3A", minX = .66f, maxX = 1.01f, words = new[] { "I AM IRON MAN", "掌心炮!", "复联集结!" } }
                }
            };
        }
        if (string.Equals(packId, "abstract", StringComparison.OrdinalIgnoreCase)) {
            var disk = TryReadMetaFromDisk("abstract");
            if (disk != null) return disk;
            return new SoundPackMeta {
                id = "abstract", title = "Abstract Meme", titleZh = "抽象整活", zoned = true,
                zones = new[] {
                    new SoundZoneMeta { name = "左区", color = "#FF7EB6", minX = 0f, maxX = .34f, words = new[] { "嘎?!", "啊?!", "啵!", "呜哇~" } },
                    new SoundZoneMeta { name = "中区", color = "#7AD7FF", minX = .34f, maxX = .66f, words = new[] { "咚!", "功德+1", "Boing!", "哈?!" } },
                    new SoundZoneMeta { name = "右区", color = "#FFD859", minX = .66f, maxX = 1.01f, words = new[] { "呀哈!!", "芜湖!", "急停!", "喵嗷~" } }
                }
            };
        }
        var custom = TryReadMetaFromDisk(packId);
        if (custom != null) return custom;
        return DefaultChiikawaMeta();
    }

    static SoundPackMeta DefaultChiikawaMeta() {
        return new SoundPackMeta {
            id = "chiikawa", title = "Chiikawa Trio", titleZh = "吉伊卡哇三小只", zoned = true,
            zones = new[] {
                new SoundZoneMeta { name = "吉伊", color = "#FFB7D5", minX = 0f, maxX = .34f, words = new[] { "哇!", "咿呀~", "唔唔!", "呜呜..." } },
                new SoundZoneMeta { name = "小八", color = "#7CCBFF", minX = .34f, maxX = .66f, words = new[] { "Oi!", "哈?!", "好耶!", "会顺利的!" } },
                new SoundZoneMeta { name = "乌萨奇", color = "#FFE066", minX = .66f, maxX = 1.01f, words = new[] { "呀哈!!", "乌拉!!", "哈?!", "噗噜噜!" } }
            }
        };
    }

    static SoundPackMeta TryReadMetaFromDisk(string packId) {
        if (string.IsNullOrEmpty(packId)) return null;
        foreach (var root in new[] { UserSoundsRoot, BundledSoundsRoot }) {
            string p = Path.Combine(root, packId, "pack.json");
            if (!File.Exists(p)) continue;
            try {
                var m = Project.Json.Deserialize<SoundPackMeta>(File.ReadAllText(p));
                if (m != null) { if (string.IsNullOrEmpty(m.id)) m.id = packId; return m; }
            } catch { }
        }
        return null;
    }

    public void ReloadPacks() {
        lock (gate) loadedPacks.Clear();
    }

    public int ZoneForKey(LayoutKey key) {
        if (key == null) return 1;
        float x = key.x;
        if (x < .34f) return 0;
        if (x < .66f) return 1;
        return 2;
    }

    public void PlayStrike(string effectId, LayoutKey key) {
        SoundOptions cfg;
        lock (gate) cfg = options;
        if (disposed || !cfg.enabled || cfg.volume <= 0) return;

        double now = comboClock.Elapsed.TotalMilliseconds;
        int zone = ZoneForKey(key);
        if (now - lastStrikeMs < 360) comboCount = Math.Min(16, comboCount + 1);
        else comboCount = 0;
        lastStrikeMs = now;
        lastZone = zone;

        float pan = cfg.spatialPan && key != null ? Math.Max(-.72f, Math.Min(.72f, (key.x - .5f) * 1.44f)) : 0f;
        float vol = cfg.volume * .01f;

        // Auto-pair signature visual effects with their dedicated audio packs when set to "effect"
        string activePack = cfg.pack;
        if (string.Equals(activePack, "effect", StringComparison.OrdinalIgnoreCase)) {
            if (string.Equals(effectId, MemePop.Id, StringComparison.OrdinalIgnoreCase)) activePack = "chiikawa";
            else if (string.Equals(effectId, DoomSurge.Id, StringComparison.OrdinalIgnoreCase)) activePack = "doom-voice";
        }

        if (!string.Equals(activePack, "effect", StringComparison.OrdinalIgnoreCase)) {
            var clip = PickPackClip(activePack, zone);
            if (clip != null) {
                double rate = 1.0;
                if (cfg.pitchChaos) {
                    // Subtle natural variation normally; mischievous pitch bounce on rapid combo!
                    double jitter = (rng.NextDouble() - .5) * .08;
                    double chaos = comboCount >= 3 ? Math.Sin(comboCount * 1.15) * Math.Min(.24, (comboCount - 2) * .032) + Math.Min(.14, (comboCount - 2) * .015) : 0.0;
                    rate = Math.Max(.76, Math.Min(1.42, 1.0 + jitter + chaos));
                }
                Enqueue(clip, vol, pan, rate);
                return;
            }
        }

        // Synthesized physics / effect sound fallback
        PlayEffectSynth(effectId, key, vol, pan, cfg.pitchChaos);
    }

    public void PlayBurst(LayoutKey key, float strength = 1f) {
        SoundOptions cfg;
        lock (gate) cfg = options;
        if (disposed || !cfg.enabled || cfg.volume <= 0) return;
        float[] bank;
        float[][] arr;
        if (!synthCache.TryGetValue("burst", out arr) || arr.Length == 0) return;
        bank = arr[rng.Next(arr.Length)];
        float pan = cfg.spatialPan && key != null ? Math.Max(-.65f, Math.Min(.65f, (key.x - .5f) * 1.3f)) : 0f;
        double rate = .92 + rng.NextDouble() * .16;
        Enqueue(bank, cfg.volume * .01f * Math.Min(1.15f, strength), pan, rate);
    }

    void PlayEffectSynth(string effectId, LayoutKey key, float vol, float pan, bool pitchChaos) {
        string bankKey = "glass";
        double baseRate = 1.0;
        if (effectId == BlackHole.Id) bankKey = "hole";
        else if (effectId == InkSplash.Id) bankKey = "ink";
        else if (effectId == GlitterFlow.Id) bankKey = "glitter";
        else if (effectId == Prism.Id) {
            bankKey = "prism";
            // Pentatonic scale mapped across keyboard X!
            double[] pent = { 1.0, 1.122, 1.260, 1.498, 1.682, 2.0, 2.245 };
            int idx = key == null ? 0 : Math.Max(0, Math.Min(pent.Length - 1, (int)(key.x * pent.Length)));
            baseRate = pent[idx];
        }
        else if (effectId == WeatherScene.FogId) bankKey = "fog";
        else if (effectId == WeatherScene.SnowId) bankKey = "snow";
        else if (effectId == FrostLance.Id) bankKey = "ice";
        else if (effectId == Tendrils.Id) bankKey = "tendrils";
        else if (effectId == SilkColony.Id) bankKey = "silk";
        else if (effectId == VoxelFuse.Id) bankKey = "fuse";
        else if (effectId == SlingPortal.Id) bankKey = "portal";
        else if (effectId == DoomSurge.Id) bankKey = "doom";
        else if (effectId == MemePop.Id) bankKey = "abstract";

        float[][] clips;
        if (!synthCache.TryGetValue(bankKey, out clips) || clips.Length == 0) return;
        float[] clip = clips[rng.Next(clips.Length)];
        double jitter = pitchChaos ? (rng.NextDouble() - .5) * .12 : (rng.NextDouble() - .5) * .04;
        Enqueue(clip, vol * .82f, pan, Math.Max(.7, Math.Min(2.4, baseRate * (1.0 + jitter))));
    }

    LoadedPack EnsurePackLoaded(string packId) {
        if (string.IsNullOrEmpty(packId) || string.Equals(packId, "effect", StringComparison.OrdinalIgnoreCase)) return null;
        lock (gate) {
            LoadedPack cached;
            if (loadedPacks.TryGetValue(packId, out cached)) return cached;
        }
        var pack = LoadPackFromDisk(packId);
        lock (gate) {
            loadedPacks[packId] = pack;
        }
        return pack;
    }

    LoadedPack LoadPackFromDisk(string packId) {
        var pack = new LoadedPack {
            meta = ReadPackMeta(packId),
            zoneClips = new[] { new List<float[]>(), new List<float[]>(), new List<float[]>() }
        };
        string dir = null;
        foreach (var root in new[] { UserSoundsRoot, BundledSoundsRoot }) {
            string cand = Path.Combine(root, packId);
            if (Directory.Exists(cand)) { dir = cand; break; }
        }
        if (dir != null) {
            string[][] zoneDirs = {
                new[] { "left", "1", "chiikawa", "0" },
                new[] { "center", "mid", "middle", "2", "hachiware" },
                new[] { "right", "3", "usagi" }
            };
            for (int z = 0; z < 3; z++) {
                foreach (var sub in zoneDirs[z]) {
                    string zd = Path.Combine(dir, sub);
                    if (!Directory.Exists(zd)) continue;
                    LoadWavFolder(zd, pack.zoneClips[z]);
                }
            }
            LoadWavFolder(dir, pack.allClips);
            for (int z = 0; z < 3; z++) pack.allClips.AddRange(pack.zoneClips[z]);
        }
        // Fallback synthesized clips if no wav files present for built-in packs
        if (pack.allClips.Count == 0 && (string.Equals(packId, "abstract", StringComparison.OrdinalIgnoreCase) || string.Equals(packId, "chiikawa", StringComparison.OrdinalIgnoreCase) || string.Equals(packId, "doomsday", StringComparison.OrdinalIgnoreCase))) {
            string fbKey = string.Equals(packId, "doomsday", StringComparison.OrdinalIgnoreCase) ? "doom" : "abstract";
            float[][] synth;
            if (synthCache.TryGetValue(fbKey, out synth) && synth.Length >= 3) {
                for (int i = 0; i < synth.Length; i++) {
                    pack.zoneClips[i % 3].Add(synth[i]);
                    pack.allClips.Add(synth[i]);
                }
            }
        }
        return pack;
    }

    static void LoadWavFolder(string folder, List<float[]> target) {
        try {
            var files = Directory.GetFiles(folder, "*.wav").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
            foreach (var f in files) {
                var pcm = ReadWavMono44k(f);
                if (pcm != null && pcm.Length > 200) target.Add(pcm);
            }
        } catch { }
    }

    float[] PickPackClip(string packId, int zone) {
        var pack = EnsurePackLoaded(packId);
        if (pack == null) return null;
        List<float[]> pool = null;
        if (zone >= 0 && zone < 3 && pack.zoneClips[zone].Count > 0) pool = pack.zoneClips[zone];
        else if (pack.allClips.Count > 0) pool = pack.allClips;
        if (pool == null || pool.Count == 0) return null;
        if (pool.Count == 1) return pool[0];
        // Pick random clip distinct from previous when possible
        int idx = rng.Next(pool.Count);
        int zSlot = (zone >= 0 && zone < 3) ? zone : 3;
        if (idx == pack.nextIdx[zSlot]) idx = (idx + 1) % pool.Count;
        pack.nextIdx[zSlot] = idx;
        return pool[idx];
    }

    void EnsureAudioThread() {
        lock (gate) {
            if (running || disposed) return;
            running = true;
            mixThread = new Thread(MixLoop) { IsBackground = true, Name = "HAHHAN.AudioMixer", Priority = ThreadPriority.AboveNormal };
            mixThread.Start();
        }
    }

    void Enqueue(float[] pcm, float volume, float pan, double rate) {
        if (pcm == null || pcm.Length == 0 || volume <= .001f || disposed) return;
        EnsureAudioThread();
        // Equal-power stereo panning
        float angle = (pan + 1f) * .25f * (float)Math.PI;
        float gL = volume * (float)Math.Cos(angle) * 1.18f;
        float gR = volume * (float)Math.Sin(angle) * 1.18f;
        lock (gate) {
            int slot = -1, oldest = int.MaxValue;
            for (int i = 0; i < MaxVoices; i++) {
                if (!voices[i].active) { slot = i; break; }
                if (voices[i].age < oldest) { oldest = voices[i].age; slot = i; }
            }
            voices[slot] = new Voice { data = pcm, pos = 0, rate = rate, gainL = gL, gainR = gR, active = true, age = ++voiceSeq };
        }
        wakeEvent.Set();
    }

    // Diagnostic counters for automated stress verification
    internal long CompletedBlocks { get { return Interlocked.Read(ref completedBlocks); } }
    internal int ReopenCount { get { return reopenCount; } }
    long completedBlocks;
    volatile int reopenCount;

    unsafe void MixLoop() {
        var fmt = new WaveFormatEx {
            wFormatTag = 1, nChannels = Channels, nSamplesPerSec = SampleRate,
            wBitsPerSample = 16, nBlockAlign = Channels * 2, nAvgBytesPerSec = SampleRate * Channels * 2, cbSize = 0
        };
        int hdrStride = Marshal.SizeOf(typeof(WaveHdr));
        int pcmBytes = BufferFrames * Channels * 2;
        uint hdrSize = (uint)hdrStride;

        // Allocate WAVEHDR structs & PCM sample buffers in immovable unmanaged memory.
        // Managed arrays passed by ref to async waveOutWrite can be moved by GC, causing
        // Windows winmm.dll to write WHDR_DONE to stale addresses and permanently stall audio!
        IntPtr hdrMem = Marshal.AllocHGlobal(hdrStride * BufferCount);
        IntPtr pcmMem = Marshal.AllocHGlobal(pcmBytes * BufferCount);
        var mixL = new float[BufferFrames];
        var mixR = new float[BufferFrames];
        var waits = new WaitHandle[] { waveEvent, wakeEvent };
        var watch = Stopwatch.StartNew();

        try {
            while (running && !disposed) {
                IntPtr hwo;
                uint openRes = waveOutOpen(out hwo, WAVE_MAPPER, ref fmt, waveEvent.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, CALLBACK_EVENT);
                if (openRes != 0) {
                    wakeEvent.WaitOne(250);
                    continue;
                }
                waveHandle = hwo;
                bool[] inFlight = new bool[BufferCount];
                long[] sentAtMs = new long[BufferCount];
                bool deviceError = false;

                try {
                    for (int i = 0; i < BufferCount; i++) {
                        IntPtr hp = IntPtr.Add(hdrMem, i * hdrStride);
                        IntPtr dp = IntPtr.Add(pcmMem, i * pcmBytes);
                        var h = (WaveHdr*)hp;
                        *h = new WaveHdr { lpData = dp, dwBufferLength = (uint)pcmBytes, dwFlags = 0 };
                        uint prep = waveOutPrepareHeader(hwo, hp, hdrSize);
                        if (prep != 0) { deviceError = true; break; }
                        h->dwFlags |= WHDR_DONE;
                    }

                    // Keep stream warm with silent blocks for ~2.1s after last voice so USB/HDMI speakers
                    // never sleep-clip short voice lines, then sleep at 0% CPU.
                    const int WarmTailBlocks = 180;
                    int silentBlocks = WarmTailBlocks;

                    while (running && !disposed && !deviceError) {
                        bool anyQueued = false;
                        bool hasVoices = false;
                        long nowMs = watch.ElapsedMilliseconds;

                        for (int b = 0; b < BufferCount; b++) {
                            IntPtr hp = IntPtr.Add(hdrMem, b * hdrStride);
                            var h = (WaveHdr*)hp;
                            Thread.MemoryBarrier();
                            uint flags = h->dwFlags;
                            if ((flags & WHDR_DONE) == 0) {
                                // Watchdog: if a single 11.6ms buffer has not returned in >600ms, audio device stalled/switched.
                                if (inFlight[b] && nowMs - sentAtMs[b] > 600) { deviceError = true; break; }
                                continue;
                            }
                            if (inFlight[b]) {
                                inFlight[b] = false;
                                Interlocked.Increment(ref completedBlocks);
                            }

                            Array.Clear(mixL, 0, BufferFrames);
                            Array.Clear(mixR, 0, BufferFrames);

                            bool blockActive = false;
                            lock (gate) {
                                for (int v = 0; v < MaxVoices; v++) {
                                    if (!voices[v].active) continue;
                                    var vc = voices[v];
                                    float[] src = vc.data;
                                    int len = src.Length;
                                    double pos = vc.pos, rate = vc.rate;
                                    float gL = vc.gainL, gR = vc.gainR;
                                    blockActive = true;
                                    for (int i = 0; i < BufferFrames; i++) {
                                        int i0 = (int)pos;
                                        if (i0 >= len) { vc.active = false; break; }
                                        float s0 = src[i0];
                                        float s1 = (i0 + 1 < len) ? src[i0 + 1] : 0f;
                                        float frac = (float)(pos - i0);
                                        float sample = s0 + (s1 - s0) * frac;
                                        mixL[i] += sample * gL;
                                        mixR[i] += sample * gR;
                                        pos += rate;
                                    }
                                    vc.pos = pos;
                                    if ((int)pos >= len) vc.active = false;
                                    voices[v] = vc;
                                    if (vc.active) hasVoices = true;
                                }
                            }

                            if (!blockActive && silentBlocks >= WarmTailBlocks) continue;
                            silentBlocks = blockActive ? 0 : silentBlocks + 1;

                            short* dst = (short*)IntPtr.Add(pcmMem, b * pcmBytes);
                            if (blockActive) {
                                for (int i = 0; i < BufferFrames; i++) {
                                    // Soft clip limiter prevents distortion during rapid 10-finger chords
                                    float l = mixL[i]; l = l / (1f + .38f * Math.Abs(l));
                                    float r = mixR[i]; r = r / (1f + .38f * Math.Abs(r));
                                    int il = (int)(l * 31000f); if (il > 32767) il = 32767; else if (il < -32768) il = -32768;
                                    int ir = (int)(r * 31000f); if (ir > 32767) ir = 32767; else if (ir < -32768) ir = -32768;
                                    dst[i * 2] = (short)il;
                                    dst[i * 2 + 1] = (short)ir;
                                }
                            } else {
                                // Fast zero-fill for warm-tail silent block
                                long* z = (long*)dst;
                                int longs = pcmBytes >> 3;
                                for (int i = 0; i < longs; i++) z[i] = 0;
                            }

                            h->dwFlags &= ~WHDR_DONE;
                            Thread.MemoryBarrier();
                            uint wr = waveOutWrite(hwo, hp, hdrSize);
                            if (wr != 0) {
                                deviceError = true;
                                break;
                            }
                            inFlight[b] = true;
                            sentAtMs[b] = nowMs;
                            anyQueued = true;
                        }

                        if (deviceError) break;
                        bool anyInFlight = false;
                        for (int b = 0; b < BufferCount; b++) if (inFlight[b]) { anyInFlight = true; break; }

                        if (!hasVoices && !anyQueued && !anyInFlight && silentBlocks >= WarmTailBlocks) {
                            wakeEvent.WaitOne(200);
                        } else {
                            WaitHandle.WaitAny(waits, 15);
                        }
                    }
                } finally {
                    waveOutReset(hwo);
                    for (int i = 0; i < BufferCount; i++) {
                        IntPtr hp = IntPtr.Add(hdrMem, i * hdrStride);
                        var h = (WaveHdr*)hp;
                        if ((h->dwFlags & WHDR_PREPARED) != 0) waveOutUnprepareHeader(hwo, hp, hdrSize);
                    }
                    waveOutClose(hwo);
                    waveHandle = IntPtr.Zero;
                }

                if (deviceError && running && !disposed) {
                    reopenCount++;
                    Thread.Sleep(60);
                }
            }
        } finally {
            Marshal.FreeHGlobal(hdrMem);
            Marshal.FreeHGlobal(pcmMem);
            lock (gate) { running = false; }
        }
    }

    // Read PCM / IEEE float WAV (8/16/24/32-bit), convert to 44.1kHz mono float[], trim leading silence, peak-normalize.
    public static float[] ReadWavMono44k(string path) {
        byte[] raw = File.ReadAllBytes(path);
        if (raw.Length < 44 || raw[0] != 'R' || raw[1] != 'I' || raw[2] != 'F' || raw[3] != 'F') return null;
        int pos = 12;
        int formatTag = 0, channels = 0, srcRate = 0, bits = 0;
        int dataStart = -1, dataLen = 0;
        while (pos + 8 <= raw.Length) {
            string id = "" + (char)raw[pos] + (char)raw[pos + 1] + (char)raw[pos + 2] + (char)raw[pos + 3];
            int size = BitConverter.ToInt32(raw, pos + 4);
            pos += 8;
            if (size < 0 || pos + size > raw.Length) break;
            if (id == "fmt " && size >= 16) {
                formatTag = BitConverter.ToUInt16(raw, pos);
                channels = BitConverter.ToUInt16(raw, pos + 2);
                srcRate = BitConverter.ToInt32(raw, pos + 4);
                bits = BitConverter.ToUInt16(raw, pos + 14);
            } else if (id == "data") {
                dataStart = pos; dataLen = size;
            }
            pos += size + (size & 1);
        }
        if (dataStart < 0 || channels <= 0 || srcRate < 4000 || (formatTag != 1 && formatTag != 3)) return null;
        int bytesPerSample = bits / 8;
        if (bytesPerSample <= 0) return null;
        int frameBytes = bytesPerSample * channels;
        int srcFrames = dataLen / frameBytes;
        if (srcFrames <= 0) return null;

        // Cap clip duration to 4.5s to keep memory tiny and snappy
        int maxSrcFrames = Math.Min(srcFrames, srcRate * 45 / 10);
        var mono = new float[maxSrcFrames];
        for (int i = 0; i < maxSrcFrames; i++) {
            float sum = 0f;
            int frameOff = dataStart + i * frameBytes;
            for (int ch = 0; ch < channels; ch++) {
                int off = frameOff + ch * bytesPerSample;
                float s = 0f;
                if (formatTag == 3 && bits == 32) s = BitConverter.ToSingle(raw, off);
                else if (bits == 16) s = BitConverter.ToInt16(raw, off) / 32768f;
                else if (bits == 8) s = (raw[off] - 128) / 128f;
                else if (bits == 24) {
                    int v = raw[off] | (raw[off + 1] << 8) | ((sbyte)raw[off + 2] << 16);
                    s = v / 8388608f;
                } else if (bits == 32) s = BitConverter.ToInt32(raw, off) / 2147483648f;
                sum += s;
            }
            mono[i] = sum / channels;
        }

        // Resample to 44100 Hz if needed
        float[] resampled;
        if (srcRate == SampleRate) {
            resampled = mono;
        } else {
            int outLen = Math.Max(1, (int)((long)mono.Length * SampleRate / srcRate));
            resampled = new float[outLen];
            double step = (double)srcRate / SampleRate;
            for (int i = 0; i < outLen; i++) {
                double p = i * step;
                int i0 = (int)p;
                int i1 = Math.Min(mono.Length - 1, i0 + 1);
                float frac = (float)(p - i0);
                resampled[i] = mono[i0] + (mono[i1] - mono[i0]) * frac;
            }
        }

        // Trim leading silence so keypress audio hits instantly (<1ms onset)
        int start = 0;
        while (start < resampled.Length - 400 && Math.Abs(resampled[start]) < .018f) start++;
        int end = resampled.Length;
        while (end > start + 400 && Math.Abs(resampled[end - 1]) < .008f) end--;
        int len = end - start;
        var trimmed = new float[len];
        float peak = .001f;
        for (int i = 0; i < len; i++) {
            float v = resampled[start + i];
            trimmed[i] = v;
            float av = Math.Abs(v);
            if (av > peak) peak = av;
        }
        float norm = .88f / peak;
        int fadeIn = Math.Min(88, len / 6);
        int fadeOut = Math.Min(220, len / 5);
        for (int i = 0; i < len; i++) {
            float env = 1f;
            if (i < fadeIn) env = i / (float)fadeIn;
            else if (i > len - fadeOut) env = (len - i) / (float)fadeOut;
            trimmed[i] *= norm * env;
        }
        return trimmed;
    }

    // Procedural lightweight DSP sound bank for all 12 visual effects + abstract comedy fallback.
    void InitSynthesizedBank() {
        var r = new Random(20261215);
        synthCache["glass"] = new[] { SynthGlass(r, 1.0f), SynthGlass(r, 1.14f), SynthGlass(r, .90f) };
        synthCache["hole"] = new[] { SynthHole(1.0f), SynthHole(.88f) };
        synthCache["ink"] = new[] { SynthInk(r, 1.0f), SynthInk(r, 1.22f), SynthInk(r, .86f) };
        synthCache["glitter"] = new[] { SynthGlitter(r, 1.0f), SynthGlitter(r, 1.18f) };
        synthCache["prism"] = new[] { SynthPrism(587.3f), SynthPrism(659.3f) };
        synthCache["fog"] = new[] { SynthWind(r, .28f, 420f, 1.0f) };
        synthCache["snow"] = new[] { SynthWind(r, .18f, 1200f, .75f) };
        synthCache["ice"] = new[] { SynthIce(r, 1.0f), SynthIce(r, 1.16f) };
        synthCache["tendrils"] = new[] { SynthTendril(1.0f), SynthTendril(.86f) };
        synthCache["silk"] = new[] { SynthSilk(740f), SynthSilk(880f) };
        synthCache["fuse"] = new[] { SynthFuse(r) };
        synthCache["burst"] = new[] { SynthBurst(r, 1.0f), SynthBurst(r, .86f) };
        synthCache["portal"] = new[] { SynthPortal(r, 1.0f), SynthPortal(r, 1.12f) };
        synthCache["doom"] = new[] { SynthDoom(r, 1.0f), SynthDoom(r, .88f), SynthDoom(r, 1.15f) };
        synthCache["abstract"] = new[] { SynthBoing(340f, 680f), SynthQuack(), SynthWoodfish(), SynthSqueak(780f, 1420f), SynthSlide(920f, 310f), SynthYahaMock() };
    }

    static float[] SynthGlass(Random r, float pitch) {
        int n = (int)(SampleRate * .24f);
        var b = new float[n];
        float[] freqs = { 2180f * pitch, 3420f * pitch, 4860f * pitch, 6240f * pitch };
        for (int i = 0; i < n; i++) {
            float t = i / (float)SampleRate;
            float crack = (float)((r.NextDouble() * 2 - 1) * Math.Exp(-t * 95));
            float ring = 0f;
            for (int k = 0; k < freqs.Length; k++)
                ring += (float)(Math.Sin(2 * Math.PI * freqs[k] * t) * Math.Exp(-t * (18 + k * 9))) * (.24f - k * .04f);
            float tinkle = t > .028f ? (float)(Math.Sin(2 * Math.PI * 5200f * pitch * t) * Math.Exp(-(t - .028f) * 34) * .22f) : 0f;
            b[i] = (crack * .58f + ring + tinkle) * .85f;
        }
        return b;
    }

    static float[] SynthHole(float pitch) {
        int n = (int)(SampleRate * .42f);
        var b = new float[n];
        double ph = 0, ph2 = 0;
        for (int i = 0; i < n; i++) {
            float t = i / (float)SampleRate;
            float f = (128f - 78f * Math.Min(1f, t * 2.6f)) * pitch;
            ph += 2 * Math.PI * f / SampleRate;
            ph2 += 2 * Math.PI * (f * 1.505f) / SampleRate;
            float env = Math.Min(1f, t * 28f) * (float)Math.Exp(-t * 5.8f);
            b[i] = (float)(Math.Sin(ph) * .68 + Math.Sin(ph2) * .26) * env * .9f;
        }
        return b;
    }

    static float[] SynthInk(Random r, float pitch) {
        int n = (int)(SampleRate * .19f);
        var b = new float[n];
        double ph = 0;
        for (int i = 0; i < n; i++) {
            float t = i / (float)SampleRate;
            float f = (260f + 540f * (1f - (float)Math.Exp(-t * 28f))) * pitch;
            ph += 2 * Math.PI * f / SampleRate;
            float drop = (float)Math.Sin(ph) * (float)Math.Exp(-t * 24f);
            float splash = (float)((r.NextDouble() * 2 - 1) * Math.Exp(-t * 48f)) * .28f;
            b[i] = (drop * .72f + splash) * .9f;
        }
        return b;
    }

    static float[] SynthGlitter(Random r, float pitch) {
        int n = (int)(SampleRate * .22f);
        var b = new float[n];
        float lp = 0f;
        for (int i = 0; i < n; i++) {
            float t = i / (float)SampleRate;
            float w = (float)(r.NextDouble() * 2 - 1);
            lp += (w - lp) * .18f;
            float sand = (w - lp) * (float)Math.Exp(-t * 22f) * .35f;
            float chime = (float)(Math.Sin(2 * Math.PI * 2960f * pitch * t) * Math.Exp(-t * 17f) * .26f
                + Math.Sin(2 * Math.PI * 4430f * pitch * t) * Math.Exp(-t * 23f) * .18f);
            b[i] = (sand + chime) * .85f;
        }
        return b;
    }

    static float[] SynthPrism(float freq) {
        int n = (int)(SampleRate * .34f);
        var b = new float[n];
        for (int i = 0; i < n; i++) {
            float t = i / (float)SampleRate;
            float env = Math.Min(1f, t * 240f) * (float)Math.Exp(-t * 9.5f);
            float s = (float)(Math.Sin(2 * Math.PI * freq * t) * .55
                + Math.Sin(2 * Math.PI * freq * 2.002f * t) * .28 * Math.Exp(-t * 6)
                + Math.Sin(2 * Math.PI * freq * 3.01f * t) * .15 * Math.Exp(-t * 14));
            b[i] = s * env * .85f;
        }
        return b;
    }

    static float[] SynthWind(Random r, float dur, float cutoff, float gain) {
        int n = (int)(SampleRate * dur);
        var b = new float[n];
        float lp = 0f, alpha = Math.Min(.6f, cutoff / SampleRate * 4f);
        for (int i = 0; i < n; i++) {
            float t = i / (float)SampleRate;
            float w = (float)(r.NextDouble() * 2 - 1);
            lp += (w - lp) * alpha;
            float env = (float)Math.Sin(Math.PI * i / n) * (float)Math.Exp(-t * 4.5f);
            b[i] = lp * env * gain * 1.4f;
        }
        return b;
    }

    static float[] SynthIce(Random r, float pitch) {
        int n = (int)(SampleRate * .21f);
        var b = new float[n];
        for (int i = 0; i < n; i++) {
            float t = i / (float)SampleRate;
            float snap = (float)((r.NextDouble() * 2 - 1) * Math.Exp(-t * 110f)) * .45f;
            float crystal = (float)(Math.Sin(2 * Math.PI * 3100f * pitch * t) * Math.Exp(-t * 26f) * .35
                + Math.Sin(2 * Math.PI * 5700f * pitch * t) * Math.Exp(-t * 36f) * .22);
            b[i] = (snap + crystal) * .85f;
        }
        return b;
    }

    static float[] SynthTendril(float pitch) {
        int n = (int)(SampleRate * .20f);
        var b = new float[n];
        double ph = 0;
        for (int i = 0; i < n; i++) {
            float t = i / (float)SampleRate;
            float f = (165f + 220f * (float)Math.Sin(t * 26f)) * pitch;
            ph += 2 * Math.PI * Math.Max(60f, f) / SampleRate;
            float env = Math.Min(1f, t * 70f) * (float)Math.Exp(-t * 16f);
            b[i] = (float)Math.Sin(ph) * env * .72f;
        }
        return b;
    }

    static float[] SynthSilk(float freq) {
        int n = (int)(SampleRate * .14f);
        var b = new float[n];
        for (int i = 0; i < n; i++) {
            float t = i / (float)SampleRate;
            float env = Math.Min(1f, t * 320f) * (float)Math.Exp(-t * 28f);
            b[i] = (float)(Math.Sin(2 * Math.PI * freq * t) * .6 + Math.Sin(2 * Math.PI * freq * 2.75f * t) * .25) * env * .68f;
        }
        return b;
    }

    static float[] SynthFuse(Random r) {
        int n = (int)(SampleRate * .16f);
        var b = new float[n];
        float prev = 0f;
        for (int i = 0; i < n; i++) {
            float t = i / (float)SampleRate;
            float w = (float)(r.NextDouble() * 2 - 1);
            float hp = w - prev * .82f; prev = w;
            float env = (float)Math.Exp(-t * 20f);
            b[i] = hp * env * .55f;
        }
        return b;
    }

    static float[] SynthBurst(Random r, float pitch) {
        int n = (int)(SampleRate * .46f);
        var b = new float[n];
        double ph = 0; float lp = 0f;
        for (int i = 0; i < n; i++) {
            float t = i / (float)SampleRate;
            float f = (115f * (float)Math.Exp(-t * 10f) + 34f) * pitch;
            ph += 2 * Math.PI * f / SampleRate;
            float boom = (float)Math.Sin(ph) * (float)Math.Exp(-t * 6.5f);
            float w = (float)(r.NextDouble() * 2 - 1);
            lp += (w - lp) * .24f;
            float blast = lp * (float)Math.Exp(-t * 11f) * 1.15f;
            b[i] = (boom * .75f + blast * .65f) * .92f;
        }
        return b;
    }

    static float[] SynthPortal(Random r, float pitch) {
        int n = (int)(SampleRate * .24f);
        var b = new float[n];
        float prev = 0f;
        for (int i = 0; i < n; i++) {
            float t = i / (float)SampleRate;
            float w = (float)(r.NextDouble() * 2 - 1);
            float crackle = (w - prev * .7f) * (r.NextDouble() > .82 ? 1.4f : .35f); prev = w;
            float hum = (float)Math.Sin(2 * Math.PI * 240f * pitch * t) * .28f;
            float env = Math.Min(1f, t * 90f) * (float)Math.Exp(-t * 15f);
            b[i] = (crackle * .55f + hum) * env * .88f;
        }
        return b;
    }

    static float[] SynthDoom(Random r, float pitch) {
        int n = (int)(SampleRate * .30f);
        var b = new float[n];
        double ph = 0; float prev = 0f;
        for (int i = 0; i < n; i++) {
            float t = i / (float)SampleRate;
            float f = (86f + 42f * (float)Math.Exp(-t * 14f)) * pitch;
            ph += 2 * Math.PI * f / SampleRate;
            float brass = (float)(Math.Sin(ph) * .55 + Math.Sin(ph * 2.01) * .28 + Math.Sin(ph * 3.0) * .16);
            float w = (float)(r.NextDouble() * 2 - 1);
            float arc = (w - prev * .78f) * (r.NextDouble() > .80 ? 1.35f : .25f); prev = w;
            float env = Math.Min(1f, t * 110f) * (float)Math.Exp(-t * 9.5f);
            b[i] = (brass * .66f + arc * .42f) * env * .92f;
        }
        return b;
    }

    static float[] SynthBoing(float f0, float f1) {
        int n = (int)(SampleRate * .28f);
        var b = new float[n];
        double ph = 0;
        for (int i = 0; i < n; i++) {
            float t = i / (float)SampleRate;
            float f = f0 + (f1 - f0) * Math.Min(1f, t * 6f) + 65f * (float)Math.Sin(t * 72f);
            ph += 2 * Math.PI * f / SampleRate;
            b[i] = (float)Math.Sin(ph) * (float)Math.Exp(-t * 9.5f) * .82f;
        }
        return b;
    }

    static float[] SynthQuack() {
        int n = (int)(SampleRate * .18f);
        var b = new float[n];
        double ph = 0;
        for (int i = 0; i < n; i++) {
            float t = i / (float)SampleRate;
            float f = 410f + 130f * (float)Math.Sin(t * 32f);
            ph += 2 * Math.PI * f / SampleRate;
            float saw = (float)(Math.Sin(ph) * .55 + Math.Sin(ph * 2) * .3 + Math.Sin(ph * 3) * .2);
            float env = Math.Min(1f, t * 80f) * (float)Math.Exp(-t * 16f);
            b[i] = saw * env * .8f;
        }
        return b;
    }

    static float[] SynthWoodfish() {
        int n = (int)(SampleRate * .22f);
        var b = new float[n];
        for (int i = 0; i < n; i++) {
            float t = i / (float)SampleRate;
            float f = 520f + 90f * (float)Math.Exp(-t * 120f);
            float s = (float)(Math.Sin(2 * Math.PI * f * t) * .72 + Math.Sin(2 * Math.PI * f * 2.42f * t) * .25 * Math.Exp(-t * 45f));
            b[i] = s * (float)Math.Exp(-t * 24f) * .9f;
        }
        return b;
    }

    static float[] SynthSqueak(float f0, float f1) {
        int n = (int)(SampleRate * .16f);
        var b = new float[n];
        double ph = 0;
        for (int i = 0; i < n; i++) {
            float t = i / (float)SampleRate;
            float f = f0 + (f1 - f0) * (float)Math.Sin(Math.PI * Math.Min(1f, t / .14f));
            ph += 2 * Math.PI * f / SampleRate;
            b[i] = (float)(Math.Sin(ph) * .75 + Math.Sin(ph * 2) * .2) * (float)Math.Exp(-t * 14f) * .8f;
        }
        return b;
    }

    static float[] SynthSlide(float f0, float f1) {
        int n = (int)(SampleRate * .24f);
        var b = new float[n];
        double ph = 0;
        for (int i = 0; i < n; i++) {
            float t = i / (float)SampleRate;
            float f = f0 + (f1 - f0) * (t / .24f);
            ph += 2 * Math.PI * f / SampleRate;
            b[i] = (float)Math.Sin(ph) * Math.Min(1f, t * 90f) * (float)Math.Exp(-t * 8f) * .8f;
        }
        return b;
    }

    static float[] SynthYahaMock() {
        int n = (int)(SampleRate * .26f);
        var b = new float[n];
        double ph = 0;
        for (int i = 0; i < n; i++) {
            float t = i / (float)SampleRate;
            float f = t < .10f ? (620f + 560f * (t / .10f)) : (1180f - 220f * ((t - .10f) / .16f) + 45f * (float)Math.Sin(t * 90f));
            ph += 2 * Math.PI * f / SampleRate;
            float env = t < .10f ? (float)Math.Sin(Math.PI * t / .10f) * .8f + .2f : (float)Math.Exp(-(t - .10f) * 14f);
            b[i] = (float)(Math.Sin(ph) * .68 + Math.Sin(ph * 2) * .25) * env * .85f;
        }
        return b;
    }

    public void Dispose() {
        if (disposed) return;
        disposed = true;
        running = false;
        wakeEvent.Set();
        waveEvent.Set();
        if (mixThread != null && mixThread.IsAlive) mixThread.Join(500);
        wakeEvent.Dispose();
        waveEvent.Dispose();
    }
}
