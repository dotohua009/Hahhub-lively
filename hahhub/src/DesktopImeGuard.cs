using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

// Suppresses printable / IME-triggering keystrokes when the Windows wallpaper desktop itself
// holds focus (Progman / WorkerW, outside any inline file-rename Edit box), while forwarding
// the raw scan code down/up events directly to Host so desktop effects still respond smoothly.
internal sealed class DesktopImeGuard : IDisposable {
    const int EnableMessage = 0x8000 + 161;
    const int StopMessage = EnableMessage + 1;

    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);

    readonly IntPtr hostHandle;
    readonly uint keyMessage;
    readonly Thread worker;
    volatile bool closing;
    volatile bool desiredEnabled;
    IntPtr windowHandle;

    public DesktopImeGuard(IntPtr hostHandle, uint keyMessage) {
        this.hostHandle = hostHandle;
        this.keyMessage = keyMessage;
        worker = new Thread(Run) { IsBackground = true, Name = "hahhub desktop ime guard" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
    }

    public void SetEnabled(bool enabled) {
        desiredEnabled = enabled;
        var h = Interlocked.CompareExchange(ref windowHandle, IntPtr.Zero, IntPtr.Zero);
        if (h != IntPtr.Zero) PostMessage(h, EnableMessage, enabled ? (IntPtr)1 : IntPtr.Zero, IntPtr.Zero);
    }

    public void Dispose() {
        closing = true;
        desiredEnabled = false;
        var h = Interlocked.CompareExchange(ref windowHandle, IntPtr.Zero, IntPtr.Zero);
        if (h != IntPtr.Zero) PostMessage(h, StopMessage, IntPtr.Zero, IntPtr.Zero);
        worker.Join(2000);
    }

    // Pure decision rule exposed for unit tests.
    internal static bool ShouldSuppress(bool isDesktopWallpaper, bool isTextEdit, uint vk, bool hasModifier) {
        if (!isDesktopWallpaper || isTextEdit || hasModifier) return false;
        // Letters A-Z, top-row digits 0-9, numpad digits/operators, OEM punctuation, Space, IME process key.
        if (vk >= 0x41 && vk <= 0x5A) return true;
        if (vk >= 0x30 && vk <= 0x39) return true;
        if (vk >= 0x60 && vk <= 0x6F) return true;
        if (vk >= 0xBA && vk <= 0xC0) return true;
        if (vk >= 0xDB && vk <= 0xDF) return true;
        if (vk == 0xE2 || vk == 0x20 || vk == 0xE5) return true;
        return false;
    }

    void Run() {
        try {
            using (var win = new HookWindow(hostHandle, keyMessage)) {
                Interlocked.Exchange(ref windowHandle, win.Handle);
                if (!closing) {
                    win.SetActive(desiredEnabled);
                    Application.Run();
                }
            }
        } catch (Exception error) {
            Trace.TraceWarning(error.Message);
        } finally {
            Interlocked.Exchange(ref windowHandle, IntPtr.Zero);
        }
    }

    sealed class HookWindow : NativeWindow, IDisposable {
        delegate IntPtr KeyboardProc(int code, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        struct KbdLlHook {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr extraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct GuiThreadInfo {
            public uint cbSize;
            public uint flags;
            public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
            public int rcLeft, rcTop, rcRight, rcBottom;
        }

        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int kind, KeyboardProc callback, IntPtr module, uint thread);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string module);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint idThread, ref GuiThreadInfo lpgui);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);

        const int WH_KEYBOARD_LL = 13;
        const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;
        const uint LLKHF_EXTENDED = 0x01, LLKHF_INJECTED = 0x10;

        readonly IntPtr hostHandle;
        readonly uint keyMessage;
        readonly KeyboardProc proc;
        readonly HashSet<int> suppressedScans = new HashSet<int>();
        readonly StringBuilder classBuf = new StringBuilder(64);
        IntPtr hook;

        public HookWindow(IntPtr hostHandle, uint keyMessage) {
            this.hostHandle = hostHandle;
            this.keyMessage = keyMessage;
            proc = OnKeyboard;
            CreateHandle(new CreateParams {
                Caption = "hahhub desktop ime guard",
                Style = unchecked((int)0x80000000),
                ExStyle = 0x08000080
            });
        }

        public void SetActive(bool active) {
            if (active) {
                if (hook == IntPtr.Zero) hook = SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(null), 0);
            } else {
                ReleaseHook();
            }
        }

        void ReleaseHook() {
            if (hook != IntPtr.Zero) { UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
            if (suppressedScans.Count > 0) {
                foreach (int scan in suppressedScans)
                    PostMessage(hostHandle, keyMessage, (IntPtr)scan, (IntPtr)1);
                suppressedScans.Clear();
            }
        }

        string ReadClass(IntPtr hWnd) {
            if (hWnd == IntPtr.Zero) return "";
            classBuf.Length = 0;
            int len = GetClassName(hWnd, classBuf, classBuf.Capacity);
            return len > 0 ? classBuf.ToString() : "";
        }

        bool IsDesktopWallpaperFocus(out bool isTextEdit) {
            isTextEdit = false;
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            IntPtr root = GetAncestor(fg, 2); // GA_ROOT
            if (root == IntPtr.Zero) root = fg;
            string fgCls = ReadClass(fg);
            string rootCls = root == fg ? fgCls : ReadClass(root);
            bool isDesktop = fgCls == "Progman" || fgCls == "WorkerW" || rootCls == "Progman" || rootCls == "WorkerW";
            if (!isDesktop) return false;

            uint pid;
            uint tid = GetWindowThreadProcessId(fg, out pid);
            if (tid != 0) {
                var gti = new GuiThreadInfo { cbSize = (uint)Marshal.SizeOf(typeof(GuiThreadInfo)) };
                if (GetGUIThreadInfo(tid, ref gti) && gti.hwndFocus != IntPtr.Zero) {
                    string focusCls = ReadClass(gti.hwndFocus);
                    if (focusCls.IndexOf("Edit", StringComparison.OrdinalIgnoreCase) >= 0
                        || focusCls.IndexOf("Text", StringComparison.OrdinalIgnoreCase) >= 0) {
                        isTextEdit = true;
                    }
                }
            }
            return true;
        }

        static bool HasControlAltOrWin() {
            return (GetAsyncKeyState(0x11) & 0x8000) != 0 // VK_CONTROL
                || (GetAsyncKeyState(0x12) & 0x8000) != 0 // VK_MENU (Alt)
                || (GetAsyncKeyState(0x5B) & 0x8000) != 0 // VK_LWIN
                || (GetAsyncKeyState(0x5C) & 0x8000) != 0; // VK_RWIN
        }

        IntPtr OnKeyboard(int code, IntPtr wParam, IntPtr lParam) {
            if (code == 0 && lParam != IntPtr.Zero) {
                int msg = wParam.ToInt32();
                var info = (KbdLlHook)Marshal.PtrToStructure(lParam, typeof(KbdLlHook));
                if ((info.flags & LLKHF_INJECTED) == 0) {
                    int scan = (int)info.scanCode + ((info.flags & LLKHF_EXTENDED) != 0 ? 256 : 0);
                    if (msg == WM_KEYUP || msg == WM_SYSKEYUP) {
                        if (suppressedScans.Remove(scan)) {
                            PostMessage(hostHandle, keyMessage, (IntPtr)scan, (IntPtr)1);
                            return (IntPtr)1;
                        }
                    } else if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN) {
                        bool isEdit;
                        bool isDesktop = IsDesktopWallpaperFocus(out isEdit);
                        if (ShouldSuppress(isDesktop, isEdit, info.vkCode, HasControlAltOrWin())) {
                            if (suppressedScans.Add(scan)) {
                                PostMessage(hostHandle, keyMessage, (IntPtr)scan, IntPtr.Zero);
                            }
                            return (IntPtr)1;
                        }
                    }
                }
            }
            return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        }

        protected override void WndProc(ref Message m) {
            if (m.Msg == StopMessage) { ReleaseHook(); Application.ExitThread(); return; }
            if (m.Msg == EnableMessage) { SetActive(m.WParam != IntPtr.Zero); return; }
            base.WndProc(ref m);
        }

        public void Dispose() {
            ReleaseHook();
            if (Handle != IntPtr.Zero) DestroyHandle();
        }
    }
}
