using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

// Zero-dependency Win32 WASAPI Loopback audio capture + 512-point Radix-2 FFT analyzer.
// Captures real-time system playback audio (music, video, games) and maps it to 15 logarithmic
// frequency bands aligned horizontally with the 15 key columns of the IPI 84 keyboard display.
internal sealed class AudioSpectrum : IDisposable {
    public const int BandCount = 15;
    const int FftSize = 512;

    // --- Minimal WASAPI COM interop definitions ---
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumeratorCom { }

    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator {
        int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice {
        int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient {
        int Initialize(int shareMode, int streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr format, IntPtr audioSessionGuid);
        int GetBufferSize(out uint numBufferFrames);
        int GetStreamLatency(out long latency);
        int GetCurrentPadding(out uint numPaddingFrames);
        int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closestMatch);
        int GetMixFormat(out IntPtr format);
        int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        int Start();
        int Stop();
        int Reset();
        int SetEventHandle(IntPtr eventHandle);
        int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioCaptureClient {
        int GetBuffer(out IntPtr data, out uint numFramesToRead, out uint flags, out ulong devicePosition, out ulong qpcPosition);
        int ReleaseBuffer(uint numFramesRead);
        int GetNextPacketSize(out uint numFramesInNextPacket);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    struct WaveFormatEx {
        public ushort wFormatTag, nChannels;
        public uint nSamplesPerSec, nAvgBytesPerSec;
        public ushort nBlockAlign, wBitsPerSample, cbSize;
    }

    static readonly Guid IID_IAudioClient = new Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    static readonly Guid IID_IAudioCaptureClient = new Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
    static readonly Guid KSDATAFORMAT_SUBTYPE_IEEE_FLOAT = new Guid("00000003-0000-0010-8000-00aa00389b71");
    const int AUDCLNT_SHAREMODE_SHARED = 0;
    const int AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
    const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x2;

    // Shared snapshot state read lock-free / fast-locked by renderer at 60 FPS
    readonly object gate = new object();
    readonly float[] bands = new float[BandCount];
    readonly float[] peaks = new float[BandCount];
    readonly float[] waveform = new float[64];
    float bass, mid, high, beat, level;
    long lastSoundTick;
    float agcPeak = 0.25f;
    float bassAvg = 0.08f;

    // Capture thread management
    Thread thread;
    volatile bool running;
    volatile bool disposed;
    readonly Stopwatch watch = Stopwatch.StartNew();

    // Precomputed Hann window + FFT scratch buffers
    static readonly float[] Hann = BuildHann();
    readonly float[] ring = new float[FftSize];
    int ringPos;
    readonly float[] fftRe = new float[FftSize];
    readonly float[] fftIm = new float[FftSize];

    static float[] BuildHann() {
        var w = new float[FftSize];
        for (int i = 0; i < FftSize; i++) w[i] = 0.5f * (1f - (float)Math.Cos(2.0 * Math.PI * i / (FftSize - 1)));
        return w;
    }

    public bool IsRunning { get { return running; } }

    public void Start() {
        lock (gate) {
            if (running || disposed) return;
            running = true;
            thread = new Thread(CaptureLoop) { IsBackground = true, Name = "HAHHAN.AudioSpectrum", Priority = ThreadPriority.BelowNormal };
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
        }
    }

    public void Stop() {
        Thread t;
        lock (gate) {
            running = false;
            t = thread;
            thread = null;
        }
        if (t != null && t.IsAlive && t != Thread.CurrentThread) t.Join(300);
        ClearLevels();
    }

    void ClearLevels() {
        lock (gate) {
            Array.Clear(bands, 0, BandCount);
            Array.Clear(peaks, 0, BandCount);
            Array.Clear(waveform, 0, waveform.Length);
            bass = mid = high = beat = level = 0f;
            lastSoundTick = 0;
        }
    }

    public bool HasRecentAudio(int holdMs = 1500) {
        long t = Interlocked.Read(ref lastSoundTick);
        return t > 0 && (watch.ElapsedMilliseconds - t) < holdMs;
    }

    public void CopySnapshot(float[] dstBands, float[] dstPeaks, float[] dstWave, out float outBass, out float outMid, out float outHigh, out float outBeat, out float outLevel) {
        lock (gate) {
            if (dstBands != null) Array.Copy(bands, dstBands, Math.Min(BandCount, dstBands.Length));
            if (dstPeaks != null) Array.Copy(peaks, dstPeaks, Math.Min(BandCount, dstPeaks.Length));
            if (dstWave != null) Array.Copy(waveform, dstWave, Math.Min(waveform.Length, dstWave.Length));
            outBass = bass; outMid = mid; outHigh = high; outBeat = beat; outLevel = level;
        }
    }

    // Allows deterministic testing or offline demo rendering to feed PCM directly into the exact same FFT pipeline.
    internal void AnalyzeSamples(float[] monoSamples, int count, int sampleRate) {
        if (monoSamples == null || count <= 0) return;
        float frameRms = 0f;
        for (int i = 0; i < count; i++) {
            float s = monoSamples[i];
            ring[ringPos] = s;
            ringPos = (ringPos + 1) & (FftSize - 1);
            frameRms += s * s;
        }
        frameRms = (float)Math.Sqrt(frameRms / count);
        RunFftAndPublish(sampleRate, frameRms);
    }

    void DecaySilence() {
        lock (gate) {
            for (int i = 0; i < BandCount; i++) {
                bands[i] *= 0.84f;
                if (bands[i] < 0.004f) bands[i] = 0f;
                peaks[i] = Math.Max(bands[i], peaks[i] - 0.018f);
                if (peaks[i] < 0.004f) peaks[i] = 0f;
            }
            for (int i = 0; i < waveform.Length; i++) waveform[i] *= 0.80f;
            bass *= 0.82f; mid *= 0.84f; high *= 0.84f; beat *= 0.72f; level *= 0.82f;
        }
    }

    void RunFftAndPublish(int sampleRate, float rms) {
        for (int i = 0; i < FftSize; i++) {
            int idx = (ringPos + i) & (FftSize - 1);
            fftRe[i] = ring[idx] * Hann[i];
            fftIm[i] = 0f;
        }
        FftInPlace(fftRe, fftIm);

        // Map FFT bins [1 .. FftSize/2] to 15 logarithmic bands spanning 48 Hz .. 13.5 kHz
        double sr = Math.Max(8000, sampleRate);
        double minF = 48.0, maxF = Math.Min(13500.0, sr * 0.46);
        double ratio = Math.Pow(maxF / minF, 1.0 / BandCount);
        float[] rawBands = new float[BandCount];
        float maxBand = 0.0001f;

        for (int b = 0; b < BandCount; b++) {
            double f0 = minF * Math.Pow(ratio, b);
            double f1 = f0 * ratio;
            int k0 = Math.Max(1, (int)Math.Floor(f0 * FftSize / sr));
            int k1 = Math.Min(FftSize / 2 - 1, Math.Max(k0, (int)Math.Ceiling(f1 * FftSize / sr)));
            float acc = 0f;
            int n = 0;
            for (int k = k0; k <= k1; k++) {
                float mag = (float)Math.Sqrt(fftRe[k] * fftRe[k] + fftIm[k] * fftIm[k]) * (2f / FftSize);
                if (mag > acc) acc = mag; // peak-hold within band keeps highs crisp & punchy
                n++;
            }
            // Gentle psychoacoustic high-frequency tilt compensation so treble keys dance brightly too
            float tilt = 1f + b * 0.16f;
            float v = (float)Math.Pow(acc * tilt * 3.8f, 0.72);
            rawBands[b] = v;
            if (v > maxBand) maxBand = v;
        }

        // Fast-attack, slow-release Automatic Gain Control so quiet background music & loud bass both look lush
        if (maxBand > agcPeak) agcPeak = agcPeak * 0.72f + maxBand * 0.28f;
        else agcPeak = Math.Max(0.14f, agcPeak * 0.994f);
        float invAgc = 1f / Math.Max(0.16f, agcPeak);

        bool activeSound = rms > 0.0022f || maxBand > 0.025f;
        if (activeSound) Interlocked.Exchange(ref lastSoundTick, watch.ElapsedMilliseconds);

        float bSum = 0f, mSum = 0f, hSum = 0f;
        lock (gate) {
            for (int b = 0; b < BandCount; b++) {
                float norm = Math.Max(0f, Math.Min(1f, rawBands[b] * invAgc));
                if (!activeSound) norm *= 0.25f;
                float prev = bands[b];
                bands[b] = norm > prev ? prev + (norm - prev) * 0.58f : prev * 0.80f + norm * 0.20f;
                if (bands[b] < 0.005f) bands[b] = 0f;
                if (bands[b] >= peaks[b]) peaks[b] = bands[b];
                else peaks[b] = Math.Max(bands[b], peaks[b] - 0.015f);

                if (b < 4) bSum += bands[b];
                else if (b < 10) mSum += bands[b];
                else hSum += bands[b];
            }
            // Copy 64-point time-domain waveform snapshot for fluid wave mode
            int step = FftSize / waveform.Length;
            float wGain = Math.Min(4.5f, 0.55f / Math.Max(0.04f, rms + 0.06f));
            for (int i = 0; i < waveform.Length; i++) {
                int idx = (ringPos + i * step) & (FftSize - 1);
                float sample = Math.Max(-1f, Math.Min(1f, ring[idx] * wGain));
                waveform[i] = waveform[i] * 0.45f + sample * 0.55f;
            }

            bass = bSum / 4f;
            mid = mSum / 6f;
            high = hSum / 5f;
            level = Math.Max(bass, Math.Max(mid, high));

            // Punchy onset/beat detector on bass energy spike
            float delta = bass - bassAvg;
            bassAvg = bassAvg * 0.90f + bass * 0.10f;
            if (activeSound && delta > 0.11f && bass > 0.34f) beat = Math.Min(1f, Math.Max(beat, delta * 3.4f));
            else beat *= 0.78f;
            if (beat < 0.01f) beat = 0f;
        }
    }

    internal static void FftInPlace(float[] re, float[] im) {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++) {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) {
                float tr = re[i]; re[i] = re[j]; re[j] = tr;
                float ti = im[i]; im[i] = im[j]; im[j] = ti;
            }
        }
        for (int len = 2; len <= n; len <<= 1) {
            double ang = -2.0 * Math.PI / len;
            float wRe = (float)Math.Cos(ang), wIm = (float)Math.Sin(ang);
            int half = len >> 1;
            for (int i = 0; i < n; i += len) {
                float uRe = 1f, uIm = 0f;
                for (int j = 0; j < half; j++) {
                    int a = i + j, b = a + half;
                    float tRe = re[b] * uRe - im[b] * uIm;
                    float tIm = re[b] * uIm + im[b] * uRe;
                    re[b] = re[a] - tRe; im[b] = im[a] - tIm;
                    re[a] += tRe; im[a] += tIm;
                    float nuRe = uRe * wRe - uIm * wIm;
                    uIm = uRe * wIm + uIm * wRe;
                    uRe = nuRe;
                }
            }
        }
    }

    unsafe void CaptureLoop() {
        float[] scratch = new float[2048];
        while (running && !disposed) {
            IMMDeviceEnumerator enumerator = null;
            IMMDevice device = null;
            IAudioClient client = null;
            IAudioCaptureClient capture = null;
            IntPtr fmtPtr = IntPtr.Zero;
            bool started = false;
            try {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                // eRender (0) + eConsole (0) -> default speaker playback loopback
                if (enumerator.GetDefaultAudioEndpoint(0, 0, out device) != 0 || device == null) {
                    DecaySilence();
                    Thread.Sleep(500);
                    continue;
                }
                object objClient;
                Guid gClient = IID_IAudioClient;
                if (device.Activate(ref gClient, 23, IntPtr.Zero, out objClient) != 0 || objClient == null) {
                    DecaySilence();
                    Thread.Sleep(500);
                    continue;
                }
                client = (IAudioClient)objClient;
                if (client.GetMixFormat(out fmtPtr) != 0 || fmtPtr == IntPtr.Zero) {
                    Thread.Sleep(500);
                    continue;
                }
                var fmt = (WaveFormatEx)Marshal.PtrToStructure(fmtPtr, typeof(WaveFormatEx));
                int channels = Math.Max(1, (int)fmt.nChannels);
                int sampleRate = Math.Max(8000, (int)fmt.nSamplesPerSec);
                int bits = fmt.wBitsPerSample;
                bool isFloat = fmt.wFormatTag == 3;
                if (fmt.wFormatTag == 0xFFFE && fmt.cbSize >= 22) {
                    // WAVEFORMATEXTENSIBLE subformat GUID sits at offset 24
                    Guid sub = (Guid)Marshal.PtrToStructure(IntPtr.Add(fmtPtr, 24), typeof(Guid));
                    isFloat = (sub == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT);
                }

                // 50ms shared loopback buffer
                if (client.Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_LOOPBACK, 500000, 0, fmtPtr, IntPtr.Zero) != 0) {
                    Thread.Sleep(500);
                    continue;
                }
                object objCap;
                Guid gCap = IID_IAudioCaptureClient;
                if (client.GetService(ref gCap, out objCap) != 0 || objCap == null) {
                    Thread.Sleep(500);
                    continue;
                }
                capture = (IAudioCaptureClient)objCap;
                if (client.Start() != 0) {
                    Thread.Sleep(500);
                    continue;
                }
                started = true;

                int idlePolls = 0;
                while (running && !disposed) {
                    uint packetLen;
                    int hr = capture.GetNextPacketSize(out packetLen);
                    if (hr != 0) break; // Device invalidated / switched -> reopen cleanly
                    if (packetLen == 0) {
                        idlePolls++;
                        if (idlePolls >= 2) DecaySilence();
                        Thread.Sleep(12);
                        continue;
                    }
                    idlePolls = 0;
                    while (packetLen > 0 && running && !disposed) {
                        IntPtr dataPtr;
                        uint numFrames, flags;
                        ulong devPos, qpcPos;
                        hr = capture.GetBuffer(out dataPtr, out numFrames, out flags, out devPos, out qpcPos);
                        if (hr != 0) { packetLen = 0; break; }
                        try {
                            int n = (int)numFrames;
                            if (n > 0) {
                                if (scratch.Length < n) scratch = new float[Math.Max(n, scratch.Length * 2)];
                                if ((flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0 || dataPtr == IntPtr.Zero) {
                                    Array.Clear(scratch, 0, n);
                                } else if (isFloat && bits == 32) {
                                    float* src = (float*)dataPtr;
                                    float invCh = 1f / channels;
                                    for (int i = 0; i < n; i++) {
                                        float sum = 0f;
                                        int off = i * channels;
                                        for (int c = 0; c < channels; c++) sum += src[off + c];
                                        scratch[i] = sum * invCh;
                                    }
                                } else if (bits == 16) {
                                    short* src = (short*)dataPtr;
                                    float invCh = 1f / (32768f * channels);
                                    for (int i = 0; i < n; i++) {
                                        float sum = 0f;
                                        int off = i * channels;
                                        for (int c = 0; c < channels; c++) sum += src[off + c];
                                        scratch[i] = sum * invCh;
                                    }
                                } else {
                                    Array.Clear(scratch, 0, n);
                                }
                                AnalyzeSamples(scratch, n, sampleRate);
                            }
                        } finally {
                            capture.ReleaseBuffer(numFrames);
                        }
                        if (capture.GetNextPacketSize(out packetLen) != 0) break;
                    }
                }
            } catch {
                DecaySilence();
                Thread.Sleep(400);
            } finally {
                if (fmtPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(fmtPtr);
                if (started && client != null) try { client.Stop(); } catch { }
                if (capture != null) try { Marshal.ReleaseComObject(capture); } catch { }
                if (client != null) try { Marshal.ReleaseComObject(client); } catch { }
                if (device != null) try { Marshal.ReleaseComObject(device); } catch { }
                if (enumerator != null) try { Marshal.ReleaseComObject(enumerator); } catch { }
            }
        }
    }

    public void Dispose() {
        if (disposed) return;
        disposed = true;
        Stop();
    }
}
