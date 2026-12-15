using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

internal sealed class WallpaperModeInfo {
    public string id { get; set; }
    public string label { get; set; }
    public string labelZh { get; set; }
}

internal sealed class WallpaperMeta {
    public string id { get; set; }
    public string title { get; set; }
    public string titleZh { get; set; }
    public string soundPack { get; set; }
    public string effectId { get; set; }
    public string entry { get; set; }
    public WallpaperModeInfo[] modes { get; set; }
}

internal sealed class WallpaperEntry {
    public string Id;
    public string Title;
    public string TitleZh;
    public string Folder;
    public string FileName;
    public string PreviewPath;
    public string SoundPack;
    public string EffectId;
    public bool IsHtml;
    public bool IsMediaFile;
    public WallpaperModeInfo[] Modes;

    public string DisplayTitle {
        get { return UiText.Chinese && !string.IsNullOrEmpty(TitleZh) ? TitleZh : (Title ?? Id); }
    }
}

internal static class WallpaperCatalog {
    public static string BundledRoot { get { return Path.Combine(Project.Base, "effects", "hahhub-wallpapers"); } }
    public static string UserRoot { get { return Path.Combine(Project.Data, "wallpapers"); } }

    public static List<WallpaperEntry> List() {
        var list = new List<WallpaperEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in new[] { BundledRoot, UserRoot }) {
            if (!Directory.Exists(root)) continue;
            try {
                foreach (var dir in Directory.GetDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase)) {
                    var entry = TryLoadFolder(dir);
                    if (entry != null && seen.Add(entry.Id)) list.Add(entry);
                }
                foreach (var file in Directory.GetFiles(root).OrderBy(f => f, StringComparer.OrdinalIgnoreCase)) {
                    var entry = TryLoadMediaFile(file);
                    if (entry != null && seen.Add(entry.Id)) list.Add(entry);
                }
            } catch { }
        }
        return list;
    }

    static WallpaperEntry TryLoadFolder(string dir) {
        string id = Path.GetFileName(dir);
        if (string.IsNullOrEmpty(id)) return null;
        WallpaperMeta meta = null;
        string metaPath = Path.Combine(dir, "wallpaper.json");
        if (File.Exists(metaPath)) {
            try { meta = Project.Json.Deserialize<WallpaperMeta>(File.ReadAllText(metaPath)); } catch { }
        }
        string entryFile = (meta != null && !string.IsNullOrEmpty(meta.entry)) ? meta.entry : "index.html";
        string entryFull = Path.GetFullPath(Path.Combine(dir, entryFile));
        if (!entryFull.StartsWith(Path.GetFullPath(dir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(entryFull))
            return null;
        string preview = Path.Combine(dir, "preview.jpg");
        if (!File.Exists(preview)) preview = Path.Combine(dir, "preview.png");
        return new WallpaperEntry {
            Id = (meta != null && !string.IsNullOrEmpty(meta.id)) ? meta.id : id,
            Title = (meta != null && !string.IsNullOrEmpty(meta.title)) ? meta.title : id,
            TitleZh = meta != null ? meta.titleZh : null,
            Folder = dir,
            FileName = entryFile,
            PreviewPath = File.Exists(preview) ? preview : null,
            SoundPack = meta != null ? meta.soundPack : null,
            EffectId = meta != null ? meta.effectId : null,
            IsHtml = true,
            Modes = meta != null ? meta.modes : null
        };
    }

    static WallpaperEntry TryLoadMediaFile(string file) {
        string ext = (Path.GetExtension(file) ?? "").ToLowerInvariant();
        if (ext != ".mp4" && ext != ".webm" && ext != ".m4v" && ext != ".gif" && ext != ".webp") return null;
        string name = Path.GetFileNameWithoutExtension(file);
        return new WallpaperEntry {
            Id = "file:" + Path.GetFileName(file),
            Title = name,
            TitleZh = name,
            Folder = Path.GetDirectoryName(file),
            FileName = Path.GetFileName(file),
            IsHtml = false,
            IsMediaFile = true
        };
    }
}

internal sealed class VideoLink
{
    public readonly Uri Address;
    public readonly bool Bilibili;
    public readonly string LocalFolder;
    public readonly string LocalFile;
    public readonly bool IsHtmlWallpaper;
    public readonly bool IsImageMedia;
    public readonly string Mode;
    public readonly string Title;

    VideoLink(Uri address, bool bili, string localFolder = null, string localFile = null, bool isHtml = false, bool isImage = false, string mode = null, string title = null) {
        Address = address; Bilibili = bili;
        LocalFolder = localFolder; LocalFile = localFile;
        IsHtmlWallpaper = isHtml; IsImageMedia = isImage;
        Mode = mode; Title = title;
    }

    public bool IsLocal { get { return !string.IsNullOrEmpty(LocalFolder); } }

    public static VideoLink Parse(string text) {
        Uri uri;
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out uri) ||
           (uri.Scheme != "https" && uri.Scheme != "http") || uri.UserInfo.Length != 0)
            throw new ArgumentException(UiText.T("Enter a complete HTTP or HTTPS video URL."));
        if (uri.Host == "www.bilibili.com" || uri.Host == "bilibili.com" || uri.Host == "m.bilibili.com") {
            var id = Regex.Match(uri.AbsolutePath, @"^/video/(BV[0-9a-zA-Z]{10}|av[0-9]{1,18})/?$");
            if (!id.Success) throw new ArgumentException(UiText.T("Paste a Bilibili video page with a BV or av ID."));
            var value = id.Groups[1].Value;
            string query = value.StartsWith("BV") ? "bvid=" + value : "aid=" + value.Substring(2);
            foreach (var key in new[] { "p", "t" }) {
                var arg = Regex.Match(uri.Query, @"[?&]" + key + @"=([0-9]{1,8})(?:&|$)");
                if (arg.Success) query += "&" + key + "=" + arg.Groups[1].Value;
            }
            return new VideoLink(new Uri("https://player.bilibili.com/player.html?" + query + "&autoplay=1&muted=0&danmaku=0"), true);
        }
        if (Regex.IsMatch(uri.AbsolutePath, @"\.(mp4|webm|m4v)$", RegexOptions.IgnoreCase)) return new VideoLink(uri, false);
        throw new ArgumentException(UiText.T("Use a Bilibili video page or a direct MP4, WebM or M4V link."));
    }

    public static VideoLink FromWallpaper(WallpaperEntry entry, string mode = null) {
        if (entry == null || string.IsNullOrEmpty(entry.Folder) || !Directory.Exists(entry.Folder))
            throw new ArgumentException(UiText.T("Wallpaper files could not be found."));
        if (entry.IsHtml) {
            return new VideoLink(null, false, entry.Folder, entry.FileName, true, false, mode, entry.DisplayTitle);
        }
        return FromLocalMedia(Path.Combine(entry.Folder, entry.FileName), entry.DisplayTitle);
    }

    public static VideoLink FromLocalMedia(string filePath, string title = null) {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            throw new ArgumentException(UiText.T("Selected wallpaper file does not exist."));
        string full = Path.GetFullPath(filePath);
        string ext = (Path.GetExtension(full) ?? "").ToLowerInvariant();
        string dir = Path.GetDirectoryName(full);
        string file = Path.GetFileName(full);
        string label = string.IsNullOrEmpty(title) ? Path.GetFileNameWithoutExtension(full) : title;
        if (ext == ".html" || ext == ".htm")
            return new VideoLink(null, false, dir, file, true, false, null, label);
        if (ext == ".gif" || ext == ".webp" || ext == ".png" || ext == ".jpg" || ext == ".jpeg")
            return new VideoLink(null, false, dir, file, false, true, null, label);
        if (ext == ".mp4" || ext == ".webm" || ext == ".m4v")
            return new VideoLink(null, false, dir, file, false, false, null, label);
        throw new ArgumentException(UiText.T("Select an MP4, WebM, M4V, GIF, WebP or HTML wallpaper file."));
    }
}

internal sealed class VideoWindow : Form
{
    public const int PulseMessage = 0x8000 + 91;
    public const int AudioMessage = 0x8000 + 92;
    const string VirtualHost = "wallpaper.hahhub.local";

    [StructLayout(LayoutKind.Sequential)] struct Rect { public int left, top, right, bottom; }
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
    readonly Output output;
    readonly Action<string> report;
    CoreWebView2Controller controller;
    readonly Timer pulse = new Timer { Interval = 1000 };
    readonly Stopwatch loading = new Stopwatch();
    readonly Stopwatch pulseThrottle = Stopwatch.StartNew();
    long lastPulseMs = -1000;
    long lastAudioMs = -1000;
    VideoLease lease;
    VideoLink currentLink;
    bool probing, hasPlayed, domReady;
    string result;
    public string Result { get { return result ?? UiText.T("Casting stopped."); } }
    public bool FillScreen = true;
    bool muted = true;
    public bool Muted { get { return muted; } set { muted = value; if (controller != null) controller.CoreWebView2.IsMuted = value; } }
    public bool CanPause { get { return hasPlayed && currentLink != null && !currentLink.IsHtmlWallpaper && !currentLink.IsImageMedia; } }
    public bool Paused { get; private set; }
    public bool IsWallpaperMode { get { return currentLink != null && currentLink.IsLocal; } }
    const string ProjectionCss = "video,img.hahhan-media{object-fit:var(--hahhan-fit,cover)!important}" +
        "video::-webkit-media-controls{display:none!important}" +
        ".bpx-player-control-wrap,.bpx-player-top-wrap,.bpx-player-state-wrap,.bpx-player-toast-wrap," +
        ".bpx-player-tooltip-area,.bpx-player-context-area,.bpx-player-sending-area,.bpx-player-shadow-progress-area{display:none!important}" +
        "video,.bpx-player-video-area{cursor:none!important}";

    public VideoWindow(Output target, Action<string> report) {
        output = target; this.report = report;
        Text = VideoLease.Caption; FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None; ShowInTaskbar = false; BackColor = Color.Black; Bounds = target.Bounds;
        pulse.Tick += async delegate { await UpdatePlayback(); };
    }
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams {
        get {
            var p = base.CreateParams;
            p.ExStyle = (p.ExStyle & ~0x40000) | 0x80 | 0x08000000; // Tool window, never activate the projection.
            return p;
        }
    }
    public void CheckOutput() {
        if (IsDisposed || Disposing) return;
        var prior = SetThreadDpiAwarenessContext(new IntPtr(-4));
        try {
            var live = Displays.Connected().FirstOrDefault(o => o.Usable && String.Equals(o.Id, output.Id, StringComparison.OrdinalIgnoreCase));
            if (live == null) { Finish(UiText.T("Casting stopped. The display is disconnected or mirrored.")); return; }
            var box = live.Bounds; Rect rect;
            if (!GetWindowRect(Handle, out rect) || Rectangle.FromLTRB(rect.left, rect.top, rect.right, rect.bottom) != box)
                if (!SetWindowPos(Handle, IntPtr.Zero, box.X, box.Y, box.Width, box.Height, 0x0014)) { Finish(UiText.T("Could not locate the display. Start casting again.")); return; }
            if (controller != null) {
                var viewport = new Rectangle(Point.Empty, box.Size);
                if (controller.Bounds != viewport) controller.Bounds = viewport;
                controller.NotifyParentWindowPositionChanged();
            }
        } finally { if (prior != IntPtr.Zero) SetThreadDpiAwarenessContext(prior); }
    }
    protected override void WndProc(ref Message m) {
        if (m.Msg == PulseMessage) {
            if (!IsDisposed && domReady && controller != null && currentLink != null && currentLink.IsHtmlWallpaper) {
                long now = pulseThrottle.ElapsedMilliseconds;
                if (now - lastPulseMs >= 42) {
                    lastPulseMs = now;
                    int z = m.WParam.ToInt32();
                    int c = m.LParam.ToInt32();
                    try { controller.CoreWebView2.ExecuteScriptAsync("window.hahhubPulse&&window.hahhubPulse(" + z + "," + c + ")"); }
                    catch { }
                }
            }
            return;
        }
        if (m.Msg == AudioMessage) {
            if (!IsDisposed && domReady && controller != null && currentLink != null && currentLink.IsHtmlWallpaper) {
                long now = pulseThrottle.ElapsedMilliseconds;
                if (now - lastAudioMs >= 33) {
                    lastAudioMs = now;
                    int p = m.WParam.ToInt32();
                    string b = ((p & 255) / 255.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
                    string mid = (((p >> 8) & 255) / 255.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
                    string h = (((p >> 16) & 255) / 255.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
                    string bt = (((p >> 24) & 255) / 255.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
                    try { controller.CoreWebView2.ExecuteScriptAsync("window.hahhubAudio&&window.hahhubAudio(" + b + "," + mid + "," + h + "," + bt + ")"); }
                    catch { }
                }
            }
            return;
        }
        base.WndProc(ref m);
        if ((m.Msg == 0x007e || m.Msg == 0x02e0) && IsHandleCreated && !IsDisposed) BeginInvoke((Action)CheckOutput);
    }
    void Finish(string message) { if (IsDisposed || Disposing) return; result = message; Close(); }
    public async Task SetWallpaperMode(string mode) {
        if (IsDisposed || controller == null || currentLink == null || !currentLink.IsHtmlWallpaper || string.IsNullOrEmpty(mode)) return;
        try {
            await controller.CoreWebView2.ExecuteScriptAsync("window.hahhubSetMode&&window.hahhubSetMode(" + Project.Json.Serialize(mode) + ")");
        } catch { }
    }
    public async Task Play(VideoLink link) {
        currentLink = link;
        try {
            CheckOutput(); if (IsDisposed) return;
            lease = new VideoLease(output.Id, Handle); Show(); CheckOutput(); Host.NotifySettings();
            if (IsDisposed) return;
            var options = new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required");
            var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Project.Data, "VideoPlayer"), options);
            if (IsDisposed) return;
            var created = await environment.CreateCoreWebView2ControllerAsync(Handle);
            if (IsDisposed) { created.Close(); return; }
            controller = created; controller.BoundsMode = CoreWebView2BoundsMode.UseRawPixels;
            controller.DefaultBackgroundColor = Color.Black; CheckOutput();
            if (IsDisposed) return;
            controller.IsVisible = true;
            controller.AcceleratorKeyPressed += delegate (object sender, CoreWebView2AcceleratorKeyPressedEventArgs e) {
                if (e.VirtualKey == (uint)Keys.Escape && e.KeyEventKind == CoreWebView2KeyEventKind.KeyDown) { e.Handled = true; BeginInvoke((Action)Close); }
            };
            var core = controller.CoreWebView2;
            core.IsMuted = muted;
            core.Settings.AreHostObjectsAllowed = false; core.Settings.IsWebMessageEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false; core.Settings.IsStatusBarEnabled = false;
            Uri document = link.Address;
            if (link.IsLocal) {
                core.SetVirtualHostNameToFolderMapping(VirtualHost, link.LocalFolder, CoreWebView2HostResourceAccessKind.Allow);
                string encodedFile = string.Join("/", link.LocalFile.Replace('\\', '/').Split('/').Select(Uri.EscapeDataString));
                if (link.IsHtmlWallpaper) {
                    string q = string.IsNullOrEmpty(link.Mode) ? "" : "?mode=" + Uri.EscapeDataString(link.Mode);
                    document = new Uri("https://" + VirtualHost + "/" + encodedFile + q);
                } else {
                    document = new Uri("https://" + VirtualHost + "/.hahhan/local-" + Guid.NewGuid().ToString("N"));
                    string mediaUrl = "https://" + VirtualHost + "/" + encodedFile;
                    string tag = link.IsImageMedia
                        ? "<img class='hahhan-media' src=\"" + WebUtility.HtmlEncode(mediaUrl) + "\">"
                        : "<video autoplay loop playsinline src=\"" + WebUtility.HtmlEncode(mediaUrl) + "\"></video>";
                    string html = "<!doctype html><meta name='viewport' content='width=device-width,initial-scale=1'><style>html,body,video,img{width:100%;height:100%;margin:0;background:black;overflow:hidden;display:block}" + ProjectionCss + "</style>" + tag;
                    core.AddWebResourceRequestedFilter(document.AbsoluteUri, CoreWebView2WebResourceContext.Document);
                    core.WebResourceRequested += delegate (object sender, CoreWebView2WebResourceRequestedEventArgs e) {
                        if (e.Request.Uri == document.AbsoluteUri) e.Response = environment.CreateWebResourceResponse(
                            new MemoryStream(Encoding.UTF8.GetBytes(html)), 200, "OK", "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nContent-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; img-src https: data:; media-src https:");
                    };
                }
            } else if (!link.Bilibili) {
                // Handle just the local player document. The media URL streams normally, including range requests and redirects.
                document = new Uri(link.Address.GetLeftPart(UriPartial.Authority) + "/.hahhan/player-" + Guid.NewGuid().ToString("N"));
                string html = "<!doctype html><meta name='viewport' content='width=device-width,initial-scale=1'><style>html,body,video{width:100%;height:100%;margin:0;background:black;overflow:hidden;display:block}" + ProjectionCss + "</style><video autoplay playsinline src=\"" + WebUtility.HtmlEncode(link.Address.AbsoluteUri) + "\"></video>";
                core.AddWebResourceRequestedFilter(document.AbsoluteUri, CoreWebView2WebResourceContext.Document);
                core.WebResourceRequested += delegate (object sender, CoreWebView2WebResourceRequestedEventArgs e) {
                    if (e.Request.Uri == document.AbsoluteUri) e.Response = environment.CreateWebResourceResponse(
                        new MemoryStream(Encoding.UTF8.GetBytes(html)), 200, "OK", "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nContent-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; media-src http: https:");
                };
            }
            core.NewWindowRequested += delegate (object sender, CoreWebView2NewWindowRequestedEventArgs e) { e.Handled = true; };
            core.PermissionRequested += delegate (object sender, CoreWebView2PermissionRequestedEventArgs e) { e.State = CoreWebView2PermissionState.Deny; };
            core.DownloadStarting += delegate (object sender, CoreWebView2DownloadStartingEventArgs e) { e.Cancel = true; };
            core.NavigationStarting += delegate (object sender, CoreWebView2NavigationStartingEventArgs e) {
                Uri u; if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out u)) { e.Cancel = true; return; }
                if (link.IsLocal) { e.Cancel = !(u.Scheme == "https" && string.Equals(u.Host, VirtualHost, StringComparison.OrdinalIgnoreCase)); return; }
                e.Cancel = link.Bilibili ? !(u.Scheme == "https" && u.Host == "player.bilibili.com") :
                    u != document;
            };
            core.NavigationCompleted += delegate (object sender, CoreWebView2NavigationCompletedEventArgs e) {
                if (e.HttpStatusCode >= 400 || (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)) {
                    string reason = e.HttpStatusCode >= 400 ? "HTTP " + e.HttpStatusCode : e.WebErrorStatus.ToString();
                    BeginInvoke((Action)(() => Finish(string.Format(UiText.T("The player could not load ({0})."), reason))));
                }
            };
            core.DOMContentLoaded += async delegate {
                domReady = true;
                await ApplyFit();
                if (!IsDisposed && (link.IsHtmlWallpaper || link.IsImageMedia)) {
                    hasPlayed = true;
                    string label = string.IsNullOrEmpty(link.Title) ? UiText.T("Live wallpaper active") : link.Title;
                    report(output.DisplayName + " · " + label);
                } else if (!IsDisposed && !link.Bilibili) try {
                    await core.ExecuteScriptAsync("(()=>{const v=document.querySelector('video');if(v){v.controls=false;v.autoplay=true;v.play().catch(()=>{})}})()");
                } catch (InvalidOperationException) { } catch (COMException) { }
            };
            core.ProcessFailed += delegate { Finish(UiText.T("The player stopped unexpectedly. Start casting again.")); };
            // Install the presentation style before the first paint, including hover and pause.
            if (!link.IsHtmlWallpaper) {
                string layout = link.Bilibili ? "" : "html,body,video,img{width:100%;height:100%;margin:0;background:black;overflow:hidden}";
                string css = Project.Json.Serialize(ProjectionCss + layout + (FillScreen ? "" : ":root{--hahhan-fit:contain}"));
                await core.AddScriptToExecuteOnDocumentCreatedAsync("(()=>{if(window!==top)return;const add=()=>{if(!document.documentElement)return false;const s=document.createElement('style');s.textContent=" + css + ";document.documentElement.appendChild(s);return true};if(!add()){const o=new MutationObserver(()=>{if(add())o.disconnect()});o.observe(document,{childList:true,subtree:true})}})()");
            }
            if (IsDisposed) return;
            loading.Start(); pulse.Start();
            core.Navigate(document.AbsoluteUri);
        } catch (WebView2RuntimeNotFoundException) { Finish(UiText.T("Install Microsoft Edge WebView2 Runtime and try again.")); }
        catch (Exception e) { Finish(string.Format(UiText.T("Casting failed ({0})."), e.Message)); }
    }
    sealed class MediaState {
        public double time { get; set; } public double duration { get; set; } public int width { get; set; }
        public bool paused { get; set; } public bool ended { get; set; } public bool error { get; set; } public int ready { get; set; }
    }
    public async Task ApplyFit() {
        if (IsDisposed || controller == null || (currentLink != null && currentLink.IsHtmlWallpaper)) return;
        string mode = FillScreen ? "cover" : "contain";
        try { await controller.CoreWebView2.ExecuteScriptAsync("document.documentElement.style.setProperty('--hahhan-fit','" + mode + "')"); }
        catch (InvalidOperationException) { /* The player may have been closed during navigation. */ }
        catch (COMException) { if (!IsDisposed) report(UiText.T("Screen fit is unavailable. Start casting again.")); }
    }
    public async Task TogglePause() {
        if (IsDisposed || controller == null || !CanPause) return;
        try { await controller.CoreWebView2.ExecuteScriptAsync("(()=>{const v=document.querySelector('video');if(v){if(v.paused)v.play().catch(()=>{});else v.pause()}})()"); await UpdatePlayback(); }
        catch (InvalidOperationException) { /* Window closed during playback. */ }
        catch (COMException) { if (!IsDisposed) report(UiText.T("Could not change playback. Try again.")); }
    }
    static string Timestamp(double seconds) { var n = (long)Math.Max(0, seconds); return (n / 60) + ":" + (n % 60).ToString("00"); }
    async Task UpdatePlayback() {
        if (probing || IsDisposed || controller == null) return;
        if (currentLink != null && (currentLink.IsHtmlWallpaper || currentLink.IsImageMedia)) {
            if (!hasPlayed && loading.Elapsed.TotalSeconds > 20)
                Finish(UiText.T("The wallpaper could not load. Try again."));
            return;
        }
        probing = true;
        try {
            const string probe = "(()=>{const v=document.querySelector('video');return v?{time:v.currentTime||0,duration:Number.isFinite(v.duration)?v.duration:0,width:v.videoWidth,paused:v.paused,ended:v.ended,error:!!v.error,ready:v.readyState}:null})()";
            string json = await controller.CoreWebView2.ExecuteScriptAsync(probe);
            if (IsDisposed) return;
            var state = json == "null" ? null : Project.Json.Deserialize<MediaState>(json);
            if (state != null && state.error) { Finish(UiText.T("Cannot play this video. Check the link and embedding permissions.")); return; }
            if (state != null && state.ended) { Finish(UiText.T("Playback finished. Desktop restored.")); return; }
            if (state != null && state.width > 0 && state.time > 0) {
                hasPlayed = true; Paused = state.paused; string action = state.paused ? UiText.T("Paused") : state.ready < 3 ? UiText.T("Buffering") : UiText.T("Playing");
                report(output.DisplayName + " · " + action + "  " + Timestamp(state.time) + (state.duration > 0 ? " / " + Timestamp(state.duration) : ""));
            } else if (!hasPlayed && loading.Elapsed.TotalSeconds > 35) Finish(UiText.T("No video frames received. Check that the video allows embedding, then try again."));
        } catch (Exception) { if (!IsDisposed && loading.Elapsed.TotalSeconds > 35) Finish(UiText.T("Could not read playback status. Start casting again.")); }
        finally { probing = false; }
    }
    protected override void Dispose(bool disposing) {
        if (disposing) { pulse.Dispose(); if (controller != null) { controller.Close(); controller = null; } }
        try { base.Dispose(disposing); } finally { if (disposing && lease != null) { lease.Dispose(); lease = null; } }
    }
}
