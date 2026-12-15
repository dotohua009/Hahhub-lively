using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

internal interface IPortalScreenSource : IDisposable {
    IList<Output> ConnectedScreens();
    // 1:1 pixel copy of sourceRect (clipped to screenBounds without shifting origin) into destPixels (stride = sourceRect.Width).
    unsafe bool CaptureExact(Rectangle screenBounds, Rectangle sourceRect, uint* destPixels);
}

internal sealed class DesktopPortalSource : IPortalScreenSource {
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dst, int dx, int dy, int dw, int dh, IntPtr src, int sx, int sy, uint rop);
    [DllImport("gdi32.dll")] static extern bool GdiFlush();

    readonly Stopwatch topoClock = Stopwatch.StartNew();
    List<Output> cachedScreens;
    double lastTopoMs = -1e9;
    Surface.Dib scratch;
    int scratchW, scratchH;

    public IList<Output> ConnectedScreens() {
        double now = topoClock.Elapsed.TotalMilliseconds;
        if (cachedScreens == null || now - lastTopoMs > 2000) {
            cachedScreens = Displays.Connected();
            lastTopoMs = now;
        }
        return cachedScreens;
    }

    public unsafe bool CaptureExact(Rectangle screenBounds, Rectangle sourceRect, uint* destPixels) {
        int w = sourceRect.Width, h = sourceRect.Height;
        if (w <= 0 || h <= 0 || destPixels == null) return false;
        var valid = Rectangle.Intersect(screenBounds, sourceRect);
        if (valid.IsEmpty) return false;

        if (scratch == null || scratchW < valid.Width || scratchH < valid.Height) {
            int nw = Math.Max(scratchW, (valid.Width + 63) & ~63);
            int nh = Math.Max(scratchH, (valid.Height + 63) & ~63);
            if (scratch != null) scratch.Dispose();
            scratch = new Surface.Dib(new Size(nw, nh), PixelFormat.Format32bppRgb);
            scratchW = nw; scratchH = nh;
        }

        IntPtr screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return false;
        try {
            bool ok = BitBlt(scratch.dc, 0, 0, valid.Width, valid.Height, screenDc, valid.X, valid.Y, 0x00CC0020);
            if (!ok || !GdiFlush()) return false;

            // Fast clear destination only when sourceRect overhangs monitor border.
            bool fullCover = valid.Width == w && valid.Height == h;
            if (!fullCover) {
                int total = w * h;
                ulong* dst64 = (ulong*)destPixels;
                int pairs = total >> 1;
                for (int i = 0; i < pairs; i++) dst64[i] = 0;
                if ((total & 1) != 0) destPixels[total - 1] = 0;
            }

            int ox = valid.X - sourceRect.X;
            int oy = valid.Y - sourceRect.Y;
            uint* src = (uint*)scratch.pixels;
            for (int y = 0; y < valid.Height; y++) {
                uint* sRow = src + y * scratchW;
                uint* dRow = destPixels + (oy + y) * w + ox;
                int x = 0, vw = valid.Width;
                for (; x + 3 < vw; x += 4) {
                    dRow[x] = sRow[x] | 0xff000000u;
                    dRow[x + 1] = sRow[x + 1] | 0xff000000u;
                    dRow[x + 2] = sRow[x + 2] | 0xff000000u;
                    dRow[x + 3] = sRow[x + 3] | 0xff000000u;
                }
                for (; x < vw; x++)
                    dRow[x] = sRow[x] | 0xff000000u;
            }
            return true;
        } finally {
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    public void Dispose() {
        if (scratch != null) { scratch.Dispose(); scratch = null; }
        scratchW = scratchH = 0;
    }
}

internal static class WormholeFocusGuard {
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int left, top, right, bottom; }
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hWnd);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out Rect pvAttribute, int cbAttribute);

    internal static Func<Rectangle, bool> OverrideTargetBusy { get; set; }

    static readonly Stopwatch clock = Stopwatch.StartNew();
    static double lastCheckMs = -1e9;
    static IntPtr cachedFg, cachedRoot;
    static bool cachedIsDesktop;
    static Rectangle cachedBounds;
    static readonly StringBuilder classBuf = new StringBuilder(64);

    static bool IsDesktopClass(IntPtr hWnd) {
        if (hWnd == IntPtr.Zero) return true;
        classBuf.Length = 0;
        int len = GetClassName(hWnd, classBuf, classBuf.Capacity);
        if (len <= 0) return false;
        string cls = classBuf.ToString();
        return cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd"
            || cls == "NotifyIconOverflowWindow" || cls == "Windows.UI.Core.CoreWindow";
    }

    static void RefreshIfNeeded() {
        double now = clock.Elapsed.TotalMilliseconds;
        if (now - lastCheckMs < 90.0 && now >= lastCheckMs) return;
        lastCheckMs = now;
        cachedFg = GetForegroundWindow();
        if (cachedFg == IntPtr.Zero || IsIconic(cachedFg)) {
            cachedRoot = IntPtr.Zero;
            cachedIsDesktop = true;
            cachedBounds = Rectangle.Empty;
            return;
        }
        cachedRoot = GetAncestor(cachedFg, 2); // GA_ROOT
        if (cachedRoot == IntPtr.Zero) cachedRoot = cachedFg;
        if (IsDesktopClass(cachedFg) || IsDesktopClass(cachedRoot)) {
            cachedIsDesktop = true;
            cachedBounds = Rectangle.Empty;
            return;
        }
        cachedIsDesktop = false;
        Rect r;
        if (DwmGetWindowAttribute(cachedRoot, 9, out r, Marshal.SizeOf(typeof(Rect))) != 0 && !GetWindowRect(cachedRoot, out r)) {
            cachedBounds = Rectangle.Empty;
            return;
        }
        cachedBounds = Rectangle.FromLTRB(r.left, r.top, r.right, r.bottom);
    }

    // Returns true when the foreground focused window is a non-wallpaper desktop app occupying targetScreen.
    public static bool IsScreenBusyWithApp(Rectangle targetScreen, IntPtr ignoreWindow) {
        if (targetScreen.IsEmpty) return false;
        var over = OverrideTargetBusy;
        if (over != null) return over(targetScreen);
        RefreshIfNeeded();
        if (cachedIsDesktop || cachedBounds.IsEmpty) return false;
        if (ignoreWindow != IntPtr.Zero && (cachedFg == ignoreWindow || cachedRoot == ignoreWindow)) return false;
        var inter = Rectangle.Intersect(targetScreen, cachedBounds);
        if (inter.IsEmpty) return false;
        int cx = cachedBounds.Left + cachedBounds.Width / 2;
        int cy = cachedBounds.Top + cachedBounds.Height / 2;
        if (targetScreen.Contains(cx, cy)) return true;
        return inter.Width >= 96 && inter.Height >= 96;
    }
}

internal static class PortalLens {
    const int LutSize = 512;
    static readonly int[] ShadeLut = new int[LutSize];
    static readonly int[] AlphaLut = new int[LutSize];
    static readonly float[] SwirlLut = new float[LutSize];
    static readonly float[] InvRLut = new float[LutSize];

    static PortalLens() {
        for (int i = 0; i < LutSize; i++) {
            float r2 = i / (float)(LutSize - 1);
            float r = (float)Math.Sqrt(r2);
            // Tight outer alpha taper (0.91 -> 1.00) so the portal image sits right up against the spinning sparks
            // with no ugly colored gap between image and fire ring.
            float edge = r > .91f ? (1f - (r - .91f) / .09f) : 1f;
            edge = edge * edge * (3f - 2f * edge);
            // Subtle natural vignette only, zero artificial orange rim tinting.
            float shade = 1f - r2 * .08f;
            // Accretion-disk swirl intensity ramps smoothly across the outer 24% band (0.76 -> 1.00).
            float sw = r > .76f ? (r - .76f) / .24f : 0f;
            SwirlLut[i] = sw * sw;
            InvRLut[i] = r > .001f ? (1f / r) : 0f;
            ShadeLut[i] = (int)Math.Round(shade * 256f);
            AlphaLut[i] = Math.Min(255, Math.Max(0, (int)Math.Round(edge * 255f)));
        }
    }

    public static List<Output> PickOtherScreens(IList<Output> screens, string excludeId) {
        var result = new List<Output>();
        if (screens == null) return result;
        foreach (var s in screens) {
            if (s == null || !s.Usable || s.Bounds.IsEmpty) continue;
            if (!string.IsNullOrEmpty(excludeId) && string.Equals(s.Id, excludeId, StringComparison.OrdinalIgnoreCase)) continue;
            if (KeyboardScreen.Recognized(s.Id)) continue;
            result.Add(s);
        }
        return result;
    }

    public static Output PickMappedScreen(IList<Output> candidates) {
        if (candidates == null || candidates.Count == 0) return null;
        for (int i = 0; i < candidates.Count; i++) {
            if (candidates[i].Primary) return candidates[i];
        }
        Output best = candidates[0];
        long bestArea = (long)best.Bounds.Width * best.Bounds.Height;
        for (int i = 1; i < candidates.Count; i++) {
            long area = (long)candidates[i].Bounds.Width * candidates[i].Bounds.Height;
            if (area > bestArea) { best = candidates[i]; bestArea = area; }
        }
        return best;
    }

    public static Output FindKeyboardScreen(IList<Output> screens, string excludeId) {
        if (screens == null) return null;
        if (!string.IsNullOrEmpty(excludeId)) {
            foreach (var s in screens) {
                if (s != null && s.Usable && !s.Bounds.IsEmpty && string.Equals(s.Id, excludeId, StringComparison.OrdinalIgnoreCase))
                    return s;
            }
        }
        foreach (var s in screens) {
            if (s != null && s.Usable && !s.Bounds.IsEmpty && KeyboardScreen.Recognized(s.Id))
                return s;
        }
        return null;
    }

    // Map keyboard calibrated space (1920 x 720) to normalized coordinates on the target display.
    public static void MapKeyboardToNorm(PointF keyboardCenter, out float normX, out float normY) {
        normX = Math.Max(.05f, Math.Min(.95f, keyboardCenter.X / 1920f));
        normY = Math.Max(.06f, Math.Min(.94f, keyboardCenter.Y / 720f));
    }

    // Strict 1:1 viewport anchored at the fixed screen pixel (cx, cy): zero zoom, zero scaling jitter, zero edge clamping shift.
    public static Rectangle PickViewport(Rectangle screenBounds, float normX, float normY, float portalRadius) {
        if (screenBounds.Width <= 0 || screenBounds.Height <= 0) return Rectangle.Empty;
        int cx = screenBounds.Left + (int)Math.Round(normX * screenBounds.Width);
        int cy = screenBounds.Top + (int)Math.Round(normY * screenBounds.Height);
        int r = Math.Max(16, (int)Math.Ceiling(portalRadius));
        return new Rectangle(cx - r, cy - r, r * 2, r * 2);
    }

    // Map a keyboard-space portal circle to its matching pixel rectangle on the physical keyboard display.
    public static Rectangle PickKeyboardViewport(Rectangle keyboardBounds, PointF keyboardCenter, float portalRadius) {
        if (keyboardBounds.Width <= 0 || keyboardBounds.Height <= 0) return Rectangle.Empty;
        float sx = keyboardBounds.Width / 1920f;
        float sy = keyboardBounds.Height / 720f;
        int cx = keyboardBounds.Left + (int)Math.Round(keyboardCenter.X * sx);
        int cy = keyboardBounds.Top + (int)Math.Round(keyboardCenter.Y * sy);
        int r = Math.Max(16, (int)Math.Ceiling(portalRadius * Math.Min(sx, sy)));
        return new Rectangle(cx - r, cy - r, r * 2, r * 2);
    }

    public static unsafe void ComposeDisc(uint* srcPixels, ParticleSprite dest, int rimRgb) {
        ComposeDisc(srcPixels, dest.w, dest, rimRgb);
    }

    static unsafe bool FindValidBounds(uint* srcPixels, int srcW, int srcH, out int vl, out int vt, out int vr, out int vb) {
        vl = srcW; vt = srcH; vr = 0; vb = 0;
        int sampleX = -1, sampleY = -1;
        int stepX = Math.Max(1, srcW / 16), stepY = Math.Max(1, srcH / 16);
        for (int y = stepY / 2; y < srcH && sampleX < 0; y += stepY) {
            uint* row = srcPixels + y * srcW;
            for (int x = stepX / 2; x < srcW; x += stepX) {
                if ((row[x] >> 24) != 0) { sampleX = x; sampleY = y; break; }
            }
        }
        if (sampleX < 0) return false;

        uint* hRow = srcPixels + sampleY * srcW;
        int l = 0; while (l < srcW && (hRow[l] >> 24) == 0) l++;
        int r = srcW; while (r > l && (hRow[r - 1] >> 24) == 0) r--;
        int t = 0; while (t < srcH && (srcPixels[t * srcW + sampleX] >> 24) == 0) t++;
        int b = srcH; while (b > t && (srcPixels[(b - 1) * srcW + sampleX] >> 24) == 0) b--;
        vl = l; vr = r; vt = t; vb = b;
        return vr > vl && vb > vt;
    }

    // Ultra-fast 4-tap diagonal box-blur (weight sum = 4 -> >> 2, zero integer division).
    static unsafe void SampleSoftBlur(uint* srcPixels, int srcW, int vl, int vt, int vr, int vb,
                                      int sx, int sy, int rad, out int sr, out int sg, out int sb) {
        int maxX = vr - 1, maxY = vb - 1;
        int cx = sx < vl ? vl : (sx > maxX ? maxX : sx);
        int cy = sy < vt ? vt : (sy > maxY ? maxY : sy);
        if (rad <= 0) {
            uint c0 = srcPixels[cy * srcW + cx];
            sr = (int)((c0 >> 16) & 255); sg = (int)((c0 >> 8) & 255); sb = (int)(c0 & 255);
            return;
        }
        int xL = cx - rad; if (xL < vl) xL = vl;
        int xR = cx + rad; if (xR > maxX) xR = maxX;
        int yT = cy - rad; if (yT < vt) yT = vt;
        int yB = cy + rad; if (yB > maxY) yB = maxY;

        uint p1 = srcPixels[yT * srcW + xL];
        uint p2 = srcPixels[yT * srcW + xR];
        uint p3 = srcPixels[yB * srcW + xL];
        uint p4 = srcPixels[yB * srcW + xR];
        sr = (int)(((p1 >> 16) & 255) + ((p2 >> 16) & 255) + ((p3 >> 16) & 255) + ((p4 >> 16) & 255)) >> 2;
        sg = (int)(((p1 >> 8) & 255) + ((p2 >> 8) & 255) + ((p3 >> 8) & 255) + ((p4 >> 8) & 255)) >> 2;
        sb = (int)((p1 & 255) + (p2 & 255) + (p3 & 255) + (p4 & 255)) >> 2;
    }

    // Strict 1:1 native-pixel visible-rect portal disc compositing (zero downscaling, zero image zoom/blur):
    // - srcPixels has dimensions visW x visH (stride = visW); dest has stride = dest.w (>= visW) and height >= visH.
    // - Core interior uses row-level Buffer.MemoryCopy for true native 1:1 sharpness and ultra-low CPU cost.
    // - Outer 24% applies clockwise accretion-disk rotational motion blur; exposed monitor cut edges blur & feather smoothly.
    public static unsafe void ComposeVisibleDisc(uint* srcPixels, int visW, int visH,
                                                 float discCenterX, float discCenterY, float discRadius,
                                                 Rectangle validSrc, ParticleSprite dest, int opacity = 255) {
        if (visW <= 0 || visH <= 0 || discRadius < 2f || dest == null || dest.w < visW || dest.h < visH) return;
        int dstStride = dest.w;
        float invR = 1f / discRadius;
        int maxLut = LutSize - 1;

        int vl = Math.Max(0, validSrc.Left), vt = Math.Max(0, validSrc.Top);
        int vr = Math.Min(visW, validSrc.Right), vb = Math.Min(visH, validSrc.Bottom);
        bool hasValid = vr > vl && vb > vt;
        bool cutL = hasValid && vl > 0;
        bool cutR = hasValid && vr < visW;
        bool cutT = hasValid && vt > 0;
        bool cutB = hasValid && vb < visH;
        bool hasCut = cutL || cutR || cutT || cutB;

        int feather = Math.Max(16, Math.Min(44, (int)(discRadius * .18f)));
        float outMargin = feather * .60f;
        float invFadeSpan = 1f / (feather + outMargin);
        int maxBlurRad = Math.Max(4, Math.Min(16, feather / 3));
        float swirlArcPx = Math.Max(4f, Math.Min(26f, discRadius * .10f));
        float pullInPx = Math.Max(1.5f, Math.Min(10f, discRadius * .038f));
        int maxVx = vr - 1, maxVy = vb - 1;
        int opScale = Math.Max(0, Math.Min(255, opacity));
        const float CoreR = 0.755f;
        const float CoreR2 = CoreR * CoreR;
        int safeCoreLeft = cutL ? (vl + feather) : 0;
        int safeCoreRight = cutR ? (vr - feather) : visW;

        fixed (uint* dst = dest.data)
        fixed (int* shadeLut = ShadeLut, alphaLut = AlphaLut)
        fixed (float* swirlLut = SwirlLut, invRLut = InvRLut) {
            IntPtr srcBase = (IntPtr)srcPixels, dstBase = (IntPtr)dst;
            IntPtr shBase = (IntPtr)shadeLut, alBase = (IntPtr)alphaLut;
            IntPtr swBase = (IntPtr)swirlLut, irBase = (IntPtr)invRLut;
            int bands = (visH >= 100 && (long)visW * visH >= 50000) ? Math.Min(6, Environment.ProcessorCount) : 1;
            Action<int> runBand = band => {
                int yStart = visH * band / bands, yEnd = visH * (band + 1) / bands;
                uint* sPtr = (uint*)srcBase, dPtr = (uint*)dstBase;
                int* shPtr = (int*)shBase, alPtr = (int*)alBase;
                float* swPtr = (float*)swBase, irPtr = (float*)irBase;
                for (int y = yStart; y < yEnd; y++) {
                    float dy = (y - discCenterY) * invR;
                    float dy2 = dy * dy;
                    uint* dRow = dPtr + y * dstStride;
                    if (dy2 >= 1f || !hasValid) {
                        ulong* d64 = (ulong*)dRow; int pairs = visW >> 1;
                        for (int i = 0; i < pairs; i++) d64[i] = 0;
                        if ((visW & 1) != 0) dRow[visW - 1] = 0;
                        continue;
                    }
                    uint* sRow = sPtr + y * visW;
                    int distY = 100000;
                    if (cutT) { int d = y - vt; if (d < distY) distY = d; }
                    if (cutB) { int d = (vb - 1) - y; if (d < distY) distY = d; }

                    float spanX = (float)Math.Sqrt(1f - dy2) * discRadius;
                    int x0 = Math.Max(0, (int)Math.Ceiling(discCenterX - spanX));
                    int x1 = Math.Min(visW, (int)Math.Floor(discCenterX + spanX) + 1);
                    for (int x = 0; x < x0; x++) dRow[x] = 0;
                    for (int x = x1; x < visW; x++) dRow[x] = 0;

                    int coreX0 = x1, coreX1 = x1;
                    if (opScale >= 255 && distY >= feather && dy2 < CoreR2 && safeCoreLeft < safeCoreRight) {
                        float coreSpan = (float)Math.Sqrt(CoreR2 - dy2) * discRadius;
                        coreX0 = Math.Max(x0, Math.Max(safeCoreLeft, (int)Math.Ceiling(discCenterX - coreSpan)));
                        coreX1 = Math.Min(x1, Math.Min(safeCoreRight, (int)Math.Floor(discCenterX + coreSpan)));
                        if (coreX1 > coreX0) {
                            long bytes = (long)(coreX1 - coreX0) * 4L;
                            Buffer.MemoryCopy(sRow + coreX0, dRow + coreX0, bytes, bytes);
                        } else {
                            coreX0 = coreX1 = x1;
                        }
                    }

                    for (int pass = 0; pass < 2; pass++) {
                        int segStart = pass == 0 ? x0 : coreX1;
                        int segEnd = pass == 0 ? coreX0 : x1;
                        for (int x = segStart; x < segEnd; x++) {
                            float dx = (x - discCenterX) * invR;
                            float r2 = dx * dx + dy2;
                            if (r2 >= 1f) { dRow[x] = 0; continue; }
                            int lut = (int)(r2 * maxLut);
                            if (lut > maxLut) lut = maxLut;

                            int sh = shPtr[lut];
                            int a = alPtr[lut];
                            if (opScale < 255) a = (a * (opScale + 1)) >> 8;

                            int minDist = distY;
                            if (hasCut) {
                                if (cutL) { int d = x - vl; if (d < minDist) minDist = d; }
                                if (cutR) { int d = (vr - 1) - x; if (d < minDist) minDist = d; }
                            }

                            int sr, sg, sb;
                            float sw = swPtr[lut];
                            if (hasCut && minDist < feather) {
                                float u = (minDist + outMargin) * invFadeSpan;
                                if (u <= 0f) { dRow[x] = 0; continue; }
                                if (u > 1f) u = 1f;
                                float cutFade = u * u * (3f - 2f * u);
                                float blurStrength = minDist <= 0 ? 1f : (1f - minDist / (float)feather);
                                int rad = (int)Math.Round(blurStrength * maxBlurRad);
                                int sampleX = x, sampleY = y;
                                if (sw > .01f) {
                                    float invLen = irPtr[lut];
                                    float tx = -dy * invLen, ty = dx * invLen;
                                    float rx = dx * invLen, ry = dy * invLen;
                                    sampleX = x - (int)(tx * sw * swirlArcPx * .5f + rx * sw * pullInPx);
                                    sampleY = y - (int)(ty * sw * swirlArcPx * .5f + ry * sw * pullInPx);
                                }
                                SampleSoftBlur(sPtr, visW, vl, vt, vr, vb, sampleX, sampleY, rad, out sr, out sg, out sb);
                                a = (int)(a * cutFade);
                            } else if (sw > .005f) {
                                float invLen = irPtr[lut];
                                float tx = -dy * invLen, ty = dx * invLen;
                                float rx = dx * invLen, ry = dy * invLen;
                                float arcStep = sw * swirlArcPx;
                                float pull = sw * pullInPx;

                                int px0 = x - (int)(rx * pull * .45f);
                                int py0 = y - (int)(ry * pull * .45f);
                                if (px0 < vl) px0 = vl; else if (px0 > maxVx) px0 = maxVx;
                                if (py0 < vt) py0 = vt; else if (py0 > maxVy) py0 = maxVy;
                                uint p0 = sPtr[py0 * visW + px0];

                                int px1 = x - (int)(tx * arcStep * .52f + rx * pull * .75f);
                                int py1 = y - (int)(ty * arcStep * .52f + ry * pull * .75f);
                                if (px1 < vl) px1 = vl; else if (px1 > maxVx) px1 = maxVx;
                                if (py1 < vt) py1 = vt; else if (py1 > maxVy) py1 = maxVy;
                                uint p1 = sPtr[py1 * visW + px1];

                                int px2 = x - (int)(tx * arcStep + rx * pull);
                                int py2 = y - (int)(ty * arcStep + ry * pull);
                                if (px2 < vl) px2 = vl; else if (px2 > maxVx) px2 = maxVx;
                                if (py2 < vt) py2 = vt; else if (py2 > maxVy) py2 = maxVy;
                                uint p2 = sPtr[py2 * visW + px2];

                                sr = (int)((((p0 >> 16) & 255) << 2) + (((p1 >> 16) & 255) << 1) + (((p2 >> 16) & 255) << 1)) >> 3;
                                sg = (int)((((p0 >> 8) & 255) << 2) + (((p1 >> 8) & 255) << 1) + (((p2 >> 8) & 255) << 1)) >> 3;
                                sb = (int)(((p0 & 255) << 2) + ((p1 & 255) << 1) + ((p2 & 255) << 1)) >> 3;
                            } else {
                                uint p = sRow[x];
                                if ((p >> 24) == 0) { dRow[x] = 0; continue; }
                                if (a >= 255 && sh >= 254) { dRow[x] = p | 0xff000000u; continue; }
                                sr = (int)((p >> 16) & 255);
                                sg = (int)((p >> 8) & 255);
                                sb = (int)(p & 255);
                            }

                            int cr = (sr * sh) >> 8; if (cr > 255) cr = 255;
                            int cg = (sg * sh) >> 8; if (cg > 255) cg = 255;
                            int cb = (sb * sh) >> 8; if (cb > 255) cb = 255;
                            if (a >= 255) {
                                dRow[x] = (uint)(0xff000000u | ((uint)cr << 16) | ((uint)cg << 8) | (uint)cb);
                            } else if (a <= 0) {
                                dRow[x] = 0;
                            } else {
                                int a1 = a + 1;
                                dRow[x] = (uint)((a << 24) | (((cr * a1) >> 8) << 16) | (((cg * a1) >> 8) << 8) | ((cb * a1) >> 8));
                            }
                        }
                    }
                }
            };
            if (bands == 1) runBand(0); else Parallel.For(0, bands, runBand);
        }
    }

    // Backwards-compatible square-disc entrypoint used by tests.
    public static unsafe void ComposeDisc(uint* srcPixels, int srcSize, ParticleSprite dest, int rimRgb) {
        if (srcSize <= 0 || dest == null || dest.w <= 0) return;
        int vl, vt, vr, vb;
        bool hasValid = FindValidBounds(srcPixels, srcSize, srcSize, out vl, out vt, out vr, out vb);
        var valid = hasValid ? Rectangle.FromLTRB(vl, vt, vr, vb) : Rectangle.Empty;
        float c = (srcSize - 1) * .5f;
        ComposeVisibleDisc(srcPixels, srcSize, srcSize, c, c, srcSize * .5f, valid, dest, 255);
    }
}
