using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

internal interface IPortalScreenSource : IDisposable {
    IList<Output> ConnectedScreens();
    // 1:1 pixel copy of sourceRect (clipped to screenBounds without shifting origin) into destPixels (stride = sourceRect.Width).
    unsafe bool CaptureExact(Rectangle screenBounds, Rectangle sourceRect, uint* destPixels);
}

internal interface IScaledPortalScreenSource : IPortalScreenSource {
    // Capture sourceRect (clipped to screenBounds without shifting origin) directly into a destSize x destSize square buffer.
    unsafe bool CaptureSquare(Rectangle screenBounds, Rectangle sourceRect, uint* destPixels, int destSize);
}

internal sealed class DesktopPortalSource : IScaledPortalScreenSource {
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

    public unsafe bool CaptureSquare(Rectangle screenBounds, Rectangle sourceRect, uint* destPixels, int destSize) {
        int sw = sourceRect.Width, sh = sourceRect.Height;
        if (sw <= 0 || sh <= 0 || destSize <= 0 || destPixels == null) return false;
        if (sw == destSize && sh == destSize) return CaptureExact(screenBounds, sourceRect, destPixels);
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

            int ox = valid.X - sourceRect.X;
            int oy = valid.Y - sourceRect.Y;
            int vRight = ox + valid.Width;
            int vBottom = oy + valid.Height;
            long stepXFp = ((long)sw << 16) / destSize;
            long stepYFp = ((long)sh << 16) / destSize;
            uint* src = (uint*)scratch.pixels;
            for (int dy = 0; dy < destSize; dy++) {
                int sy = (int)((dy * stepYFp + (stepYFp >> 1)) >> 16);
                uint* dRow = destPixels + dy * destSize;
                if (sy < oy || sy >= vBottom) {
                    for (int dx = 0; dx < destSize; dx++) dRow[dx] = 0;
                    continue;
                }
                uint* sRow = src + (sy - oy) * scratchW;
                long sxFp = stepXFp >> 1;
                for (int dx = 0; dx < destSize; dx++, sxFp += stepXFp) {
                    int sx = (int)(sxFp >> 16);
                    dRow[dx] = (sx >= ox && sx < vRight) ? (sRow[sx - ox] | 0xff000000u) : 0u;
                }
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

    static unsafe bool FindValidBounds(uint* srcPixels, int srcSize, out int vl, out int vt, out int vr, out int vb) {
        vl = srcSize; vt = srcSize; vr = 0; vb = 0;
        // Sample a sparse grid of rows/cols first to locate any valid pixel quickly, then refine exact edges in O(srcSize).
        int sampleX = -1, sampleY = -1;
        int step = Math.Max(1, srcSize / 16);
        for (int y = step / 2; y < srcSize && sampleX < 0; y += step) {
            uint* row = srcPixels + y * srcSize;
            for (int x = step / 2; x < srcSize; x += step) {
                if ((row[x] >> 24) != 0) { sampleX = x; sampleY = y; break; }
            }
        }
        if (sampleX < 0) return false;

        uint* hRow = srcPixels + sampleY * srcSize;
        int l = 0; while (l < srcSize && (hRow[l] >> 24) == 0) l++;
        int r = srcSize; while (r > l && (hRow[r - 1] >> 24) == 0) r--;
        int t = 0; while (t < srcSize && (srcPixels[t * srcSize + sampleX] >> 24) == 0) t++;
        int b = srcSize; while (b > t && (srcPixels[(b - 1) * srcSize + sampleX] >> 24) == 0) b--;
        vl = l; vr = r; vt = t; vb = b;
        return vr > vl && vb > vt;
    }

    static unsafe void SampleSoftBlur(uint* srcPixels, int srcSize, int vl, int vt, int vr, int vb,
                                      int sx, int sy, int rad, out int sr, out int sg, out int sb) {
        int maxX = vr - 1, maxY = vb - 1;
        int cx = sx < vl ? vl : (sx > maxX ? maxX : sx);
        int cy = sy < vt ? vt : (sy > maxY ? maxY : sy);
        uint c0 = srcPixels[cy * srcSize + cx];
        if (rad <= 0) {
            sr = (int)((c0 >> 16) & 255); sg = (int)((c0 >> 8) & 255); sb = (int)(c0 & 255);
            return;
        }
        int xL = cx - rad; if (xL < vl) xL = vl;
        int xR = cx + rad; if (xR > maxX) xR = maxX;
        int yT = cy - rad; if (yT < vt) yT = vt;
        int yB = cy + rad; if (yB > maxY) yB = maxY;

        int rSum = (int)((c0 >> 16) & 255) * 2;
        int gSum = (int)((c0 >> 8) & 255) * 2;
        int bSum = (int)(c0 & 255) * 2;
        int wSum = 2;

        uint p1 = srcPixels[cy * srcSize + xL];
        uint p2 = srcPixels[cy * srcSize + xR];
        uint p3 = srcPixels[yT * srcSize + cx];
        uint p4 = srcPixels[yB * srcSize + cx];
        rSum += (int)(((p1 >> 16) & 255) + ((p2 >> 16) & 255) + ((p3 >> 16) & 255) + ((p4 >> 16) & 255));
        gSum += (int)(((p1 >> 8) & 255) + ((p2 >> 8) & 255) + ((p3 >> 8) & 255) + ((p4 >> 8) & 255));
        bSum += (int)((p1 & 255) + (p2 & 255) + (p3 & 255) + (p4 & 255));
        wSum += 4;

        if (rad >= 5) {
            int rad2 = (rad * 7) >> 2;
            int dxL = cx - rad2; if (dxL < vl) dxL = vl;
            int dxR = cx + rad2; if (dxR > maxX) dxR = maxX;
            int dyT = cy - rad2; if (dyT < vt) dyT = vt;
            int dyB = cy + rad2; if (dyB > maxY) dyB = maxY;
            uint d1 = srcPixels[dyT * srcSize + dxL];
            uint d2 = srcPixels[dyT * srcSize + dxR];
            uint d3 = srcPixels[dyB * srcSize + dxL];
            uint d4 = srcPixels[dyB * srcSize + dxR];
            rSum += (int)(((d1 >> 16) & 255) + ((d2 >> 16) & 255) + ((d3 >> 16) & 255) + ((d4 >> 16) & 255));
            gSum += (int)(((d1 >> 8) & 255) + ((d2 >> 8) & 255) + ((d3 >> 8) & 255) + ((d4 >> 8) & 255));
            bSum += (int)((d1 & 255) + (d2 & 255) + (d3 & 255) + (d4 & 255));
            wSum += 4;
        }

        sr = rSum / wSum;
        sg = gSum / wSum;
        sb = bSum / wSum;
    }

    // Fast LUT-driven circular disc compositing with accretion-disk rotational motion blur around the rim:
    // - Zero colored gap ring between content and fire sparks (content extends right into the spark band).
    // - Outer 24% transitions smoothly into clockwise tangential rotational pull + motion blur (accretion disk feel).
    // - Exposed source-monitor cut edges (top/bottom/left/right) are smoothly blurred and feathered with no hard seams.
    public static unsafe void ComposeDisc(uint* srcPixels, int srcSize, ParticleSprite dest, int rimRgb) {
        int size = dest.w;
        if (size <= 0 || srcSize <= 0) return;
        float c = (size - 1) * .5f, inv = 1f / (size * .5f);
        bool exact = srcSize == size;
        int stepFp = exact ? 65536 : (int)((srcSize * 65536L) / size);
        int maxLut = LutSize - 1;

        int vl, vt, vr, vb;
        bool hasValid = FindValidBounds(srcPixels, srcSize, out vl, out vt, out vr, out vb);
        int dl = 0, dt = 0, dr = size, db = size;
        if (hasValid) {
            if (exact) { dl = vl; dt = vt; dr = vr; db = vb; }
            else {
                float toDest = size / (float)srcSize;
                dl = (int)Math.Round(vl * toDest);
                dt = (int)Math.Round(vt * toDest);
                dr = (int)Math.Round(vr * toDest);
                db = (int)Math.Round(vb * toDest);
            }
        }
        bool cutL = hasValid && dl > 0;
        bool cutR = hasValid && dr < size;
        bool cutT = hasValid && dt > 0;
        bool cutB = hasValid && db < size;
        bool hasCut = cutL || cutR || cutT || cutB;
        int feather = Math.Max(16, Math.Min(64, size / 6));
        float outMargin = feather * .65f;
        float invFadeSpan = 1f / (feather + outMargin);
        int maxBlurRad = Math.Max(4, Math.Min(22, (int)(srcSize * .045f)));
        // Accretion-disk tangential streak & inward pull scale in source-pixel space.
        float swirlArcPx = Math.Max(3.5f, Math.Min(22f, srcSize * .048f));
        float pullInPx = Math.Max(1.5f, Math.Min(9f, srcSize * .018f));
        int maxVx = vr - 1, maxVy = vb - 1;

        fixed (uint* dst = dest.data)
        fixed (int* shadeLut = ShadeLut, alphaLut = AlphaLut)
        fixed (float* swirlLut = SwirlLut, invRLut = InvRLut) {
            for (int y = 0; y < size; y++) {
                float dy = (y - c) * inv, dy2 = dy * dy;
                uint* dRow = dst + y * size;
                if (dy2 >= 1f) {
                    for (int x = 0; x < size; x++) dRow[x] = 0;
                    continue;
                }
                int sy = exact ? y : Math.Min(srcSize - 1, (y * stepFp + (stepFp >> 1)) >> 16);
                uint* sRow = srcPixels + sy * srcSize;
                int sxFp = exact ? 0 : (stepFp >> 1);

                int distY = 100000;
                if (cutT) { int d = y - dt; if (d < distY) distY = d; }
                if (cutB) { int d = (db - 1) - y; if (d < distY) distY = d; }

                for (int x = 0; x < size; x++, sxFp += stepFp) {
                    float dx = (x - c) * inv;
                    float r2 = dx * dx + dy2;
                    if (r2 >= 1f) { dRow[x] = 0; continue; }
                    int lut = (int)(r2 * maxLut);
                    if (lut > maxLut) lut = maxLut;

                    int sx = exact ? x : Math.Min(srcSize - 1, sxFp >> 16);
                    int sh = shadeLut[lut], a = alphaLut[lut];

                    if (!hasValid) {
                        dRow[x] = 0;
                        continue;
                    }

                    int minDist = distY;
                    if (hasCut) {
                        if (cutL) { int d = x - dl; if (d < minDist) minDist = d; }
                        if (cutR) { int d = (dr - 1) - x; if (d < minDist) minDist = d; }
                    }

                    int sr, sg, sb;
                    float sw = swirlLut[lut];
                    if (hasCut && minDist < feather) {
                        float u = (minDist + outMargin) * invFadeSpan;
                        if (u <= 0f) {
                            dRow[x] = 0;
                            continue;
                        }
                        if (u > 1f) u = 1f;
                        float cutFade = u * u * (3f - 2f * u);
                        float blurStrength = minDist <= 0 ? 1f : (1f - minDist / (float)feather);
                        int rad = (int)Math.Round(blurStrength * maxBlurRad);
                        // Also apply slight accretion swirl when cut edge meets outer ring so both effects blend seamlessly.
                        int sampleX = sx, sampleY = sy;
                        if (sw > .01f) {
                            float invR = invRLut[lut];
                            float tx = -dy * invR, ty = dx * invR;
                            float rx = dx * invR, ry = dy * invR;
                            sampleX = sx - (int)(tx * sw * swirlArcPx * .5f + rx * sw * pullInPx);
                            sampleY = sy - (int)(ty * sw * swirlArcPx * .5f + ry * sw * pullInPx);
                        }
                        SampleSoftBlur(srcPixels, srcSize, vl, vt, vr, vb, sampleX, sampleY, rad, out sr, out sg, out sb);
                        a = (int)(a * cutFade);
                    } else if (sw > .005f) {
                        // Accretion-disk clockwise rotational absorption blur: 3 weighted taps (4, 2, 2 -> >> 3)
                        // trailing along the tangent arc with gentle inward spiral pull into the spinning sparks.
                        float invR = invRLut[lut];
                        float tx = -dy * invR, ty = dx * invR;
                        float rx = dx * invR, ry = dy * invR;
                        float arcStep = sw * swirlArcPx;
                        float pull = sw * pullInPx;

                        int x0 = sx - (int)(rx * pull * .45f);
                        int y0 = sy - (int)(ry * pull * .45f);
                        if (x0 < vl) x0 = vl; else if (x0 > maxVx) x0 = maxVx;
                        if (y0 < vt) y0 = vt; else if (y0 > maxVy) y0 = maxVy;
                        uint p0 = srcPixels[y0 * srcSize + x0];

                        int x1 = sx - (int)(tx * arcStep * .52f + rx * pull * .75f);
                        int y1 = sy - (int)(ty * arcStep * .52f + ry * pull * .75f);
                        if (x1 < vl) x1 = vl; else if (x1 > maxVx) x1 = maxVx;
                        if (y1 < vt) y1 = vt; else if (y1 > maxVy) y1 = maxVy;
                        uint p1 = srcPixels[y1 * srcSize + x1];

                        int x2 = sx - (int)(tx * arcStep + rx * pull);
                        int y2 = sy - (int)(ty * arcStep + ry * pull);
                        if (x2 < vl) x2 = vl; else if (x2 > maxVx) x2 = maxVx;
                        if (y2 < vt) y2 = vt; else if (y2 > maxVy) y2 = maxVy;
                        uint p2 = srcPixels[y2 * srcSize + x2];

                        sr = (int)((((p0 >> 16) & 255) << 2) + (((p1 >> 16) & 255) << 1) + (((p2 >> 16) & 255) << 1)) >> 3;
                        sg = (int)((((p0 >> 8) & 255) << 2) + (((p1 >> 8) & 255) << 1) + (((p2 >> 8) & 255) << 1)) >> 3;
                        sb = (int)(((p0 & 255) << 2) + ((p1 & 255) << 1) + ((p2 & 255) << 1)) >> 3;
                    } else {
                        uint p = sRow[sx];
                        if ((p >> 24) == 0) {
                            dRow[x] = 0;
                            continue;
                        }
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
    }
}
