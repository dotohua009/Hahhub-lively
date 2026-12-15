using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ImageView=System.Windows.Controls.Image;
using Forms=System.Windows.Forms;

internal sealed partial class Studio
{
    public readonly Window window;
    readonly Glass glass=new Glass();
    readonly SkillLibrary library;SkillOptions options;
    readonly SoundEngine previewSound=new SoundEngine();SoundOptions soundOptions=new SoundOptions();bool updatingSound;
    readonly AudioSpectrum previewSpectrum=new AudioSpectrum();
    readonly DispatcherTimer audioPreviewPoll=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(45)};
    readonly WormholeOverlay previewWormhole=new WormholeOverlay();
    readonly BlackHole hole;readonly InkSplash ink;string selectedId=Project.Id;IKeyEffect effect;bool selecting,holeDirty,inkDirty;
    readonly DispatcherTimer preview=new DispatcherTimer(),status=new DispatcherTimer();
    int fps;
    bool dirty;
    Bitmap previewCover,boardBackdrop,previewPixels;
    WriteableBitmap previewImage;
    readonly Stopwatch previewClock=Stopwatch.StartNew();
    Rectangle boardWorld;
    string pendingId;
    string videoTargetId;
    VideoWindow video;
    List<WallpaperEntry> wallpapers=new List<WallpaperEntry>();
    readonly Dictionary<string,string> wallpaperModes=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    string runningWallpaperId;
    bool updatingSupport,updatingStartup,hostActive;
    WindowState restoreState=WindowState.Normal;
    bool exiting,checking,installing;
    Updates available;
    DateTime lastCheck;
    string updateMessage="Check for a new version.";
    CursorBoundary cursorBoundary;
    string boundaryId;
    readonly Button targetButton;
    readonly Button applyButton;
    [DllImport("user32.dll")] static extern uint MapVirtualKey(uint key,uint type);
    T Get<T>(string id) where T:FrameworkElement{return (T)window.FindName(id);}
    static BitmapImage ImageFile(string path){var b=new BitmapImage();b.BeginInit();b.CacheOption=BitmapCacheOption.OnLoad;b.UriSource=new Uri(path);b.EndInit();b.Freeze();return b;}
    void Note(string msg){Get<TextBlock>("Feedback").Text=msg;}
    public Studio(){
        hole=new BlackHole(glass.data.pitch);ink=new InkSplash(glass.data);library=new SkillLibrary(glass,hole,ink);options=SkillOptions.Read();library.Configure(options);effect=glass;
        using(var f=File.OpenRead(Path.Combine(Project.Base,"Studio.xaml")))window=(Window)XamlReader.Load(f);
        UiText.Load();
        UiText.Apply(window);
        window.ShowInTaskbar=true;
        window.Icon=BitmapFrame.Create(new Uri(Path.Combine(Project.Base,"studio.ico")));
        new StudioFrame(window);
        SetBoardBackdrop();
        Get<ImageView>("Tile").Source=ImageFile(Path.Combine(Project.Pack(),"thumbnail.jpg"));
        Get<ImageView>("HoleImage").Source=ImageFile(Path.Combine(Project.Base,"effects",BlackHole.Id,"thumbnail.jpg"));
        Get<ImageView>("InkImage").Source=ImageFile(Path.Combine(Project.Base,"effects",InkSplash.Id,"thumbnail.jpg"));
        foreach(var item in new[]{new[]{"FrostImage","frost"},new[]{"TendrilImage","tendrils"},new[]{"SilkImage","silk"},new[]{"MemePopImage","memepop"},new[]{"FuseImage","fuse"},new[]{"PortalImage","portal"},new[]{"DoomSurgeImage","doomsurge"},new[]{"AudioMatrixImage","audiomatrix"},new[]{"PrismImage","prism"},new[]{"FogImage","fog"},new[]{"SnowImage","snow"},new[]{"GlitterImage","glitter"}}){
            string thumb=Path.Combine(Project.Base,"effects","hahhub-materials","thumbnails",item[1]+".jpg");
            if(File.Exists(thumb))Get<ImageView>(item[0]).Source=ImageFile(thumb);
        }
        glass.rimColor=Project.RimColor(false);hole.rimColor=Project.RimColor(true);
        InitPalette();InitAlignment();
        ink.tuning=InkTuning.Read();Get<Slider>("Spray").Value=ink.tuning.spread;Get<Slider>("Dry").Value=ink.tuning.recovery;
        UpdateInkLabels();foreach(var n in new[]{"Spray","Dry"})Get<Slider>(n).ValueChanged+=delegate{
            ink.tuning.spread=(int)Get<Slider>("Spray").Value;ink.tuning.recovery=(int)Get<Slider>("Dry").Value;
            UpdateInkLabels();inkDirty=true;Note(UiText.T("Preview updated."));
        };
        Get<Button>("ChooseRim").Click+=delegate{ChooseRim();};
        try{glass.tuning=Project.ReadTuning();}catch(IOException){}
        Get<Slider>("Density").Value=glass.tuning.density;Get<Slider>("Spread").Value=glass.tuning.spread;Get<Slider>("Heal").Value=glass.tuning.heal;
        Get<Slider>("Delay").Value=glass.tuning.delay;
        Get<RadioButton>(glass.tuning.crackSize==0?"LargeCracks":"SmallCracks").IsChecked=true;
        foreach(var n in new[]{"LargeCracks","SmallCracks"})Get<RadioButton>(n).Checked+=delegate{
            UpdateTuning();dirty=true;glass.Clear();TestHit(glass.scans[33]);glass.Release(glass.scans[33]);Note(UiText.T("Crack style updated in preview."));};
        foreach(var n in new[]{"Density","Spread","Heal","Delay"})Get<Slider>(n).ValueChanged+=delegate{UpdateTuning();dirty=true;Note(UiText.T("Preview updated."));};
        hole.power=Project.HolePower();Get<Slider>("Pull").Value=hole.power;
        Get<TextBlock>("PullNum").Text=hole.power+"%";
        Get<Slider>("Pull").ValueChanged+=delegate{hole.power=(int)Get<Slider>("Pull").Value;Get<TextBlock>("PullNum").Text=hole.power+"%";holeDirty=true;Note(UiText.T("Pull strength updated in preview."));};
        var fuseDelay=Get<Slider>("FuseDuration");
        fuseDelay.Value=options.fuseMs;
        UpdateFuseLabel();
        fuseDelay.ValueChanged+=delegate{
            library.Fuse.fuseMs=(int)Math.Round(fuseDelay.Value);
            UpdateFuseLabel();
            if(!fuseDelay.IsMouseCaptureWithin)SaveFuseDelay();
        };
        fuseDelay.AddHandler(Mouse.LostMouseCaptureEvent,new MouseEventHandler(delegate{SaveFuseDelay();}),true);
        InitCategories();InitWeather();InitPortal();InitAudioMatrix();InitSound();InitWallpapers();
        ShowEffect(Project.ReadChoice().Effect);
        foreach(var entry in SkillLibrary.Entries)Get<RadioButton>(entry.tile).Checked+=delegate{
            if(selecting)return;
            var id=entry.id;
            try{var choice=Project.ReadChoice();choice.Effect=id;Project.SaveChoice(choice);Host.NotifySettings();ShowEffect(id);
                if(!Get<Grid>("EffectView").IsVisible)ShowPage("EffectView");
                if(choice.Enabled)Program.EnsureHost();
                Note(choice.Enabled?UiText.T("Effect applied to the selected display."):UiText.T("Effect ready to preview."));}
            catch(Exception e){ShowEffect(selectedId);Note(e.Message);}
        };
        foreach(var name in new[]{"Enhanced","Spectrum"}){
            var box=Get<CheckBox>(name);
            box.Click+=delegate{
                try{
                    var next=SkillOptions.Read();
                    if(name=="Spectrum")next.rainbow=box.IsChecked==true;
                    else if(effect==hole)next.holeEnhanced=box.IsChecked==true;
                    else if(effect==ink)next.inkEnhanced=box.IsChecked==true;
                    next.Save();options=next;library.Configure(next);Host.NotifySettings();
                    effect.Clear();var key=glass.scans[33];TestHit(key);ReleasePreview(key);Note(UiText.T("Settings saved."));
                }catch(Exception error){ShowEffect(selectedId);Note(error.Message);}
            };
        }
        fps=Project.Fps();Get<RadioButton>(fps==16?"Low":fps==24?"Mid":fps==60?"Ultra":"High").IsChecked=true;
        foreach(var n in new[]{"Low","Mid","High","Ultra"}){var r=Get<RadioButton>(n);r.Checked+=delegate{try{int cap=r.Name=="Low"?16:r.Name=="Mid"?24:r.Name=="Ultra"?60:30;Project.Atomic(Project.ProfilePath,cap.ToString());fps=cap;Host.NotifySettings();UpdateRate();Note(UiText.T("Frame rate saved."));}catch(Exception e){Note(e.Message);}};}
        targetButton=Get<Button>("Target");applyButton=Get<Button>("Apply");
        targetButton.Click+=delegate{ChooseOutput(targetButton,false);};
        Get<System.Windows.Controls.Primitives.ToggleButton>("CursorBoundary").Click+=delegate{
            try{
                var saved=Project.ReadChoice();var screens=Choices(saved);
            hostActive=saved.Enabled&&Program.HostRunning();
            if(hostActive)previewWormhole.Hide();
                var pick=screens.FirstOrDefault(d=>Same(d.Id,pendingId??saved.Id));
                if(pick!=null&&Same(pick.Id,boundaryId)&&KeyboardScreen.Eligible(pick,screens)){
                    bool block=Get<System.Windows.Controls.Primitives.ToggleButton>("CursorBoundary").IsChecked==true;
                    KeyboardScreen.SetBlocked(pick.Id,block);
                    if(cursorBoundary!=null)cursorBoundary.Refresh();
                }
            }catch(Exception error){Note(error.Message);}
            Refresh();
        };
        var videoTarget=Get<Button>("VideoTarget");
        videoTarget.Click+=delegate{ChooseOutput(videoTarget,true);};
        var videoTile=Get<RadioButton>("VideoTile");
        videoTile.Checked+=delegate{ShowPage("VideoView");};
        videoTile.Click+=delegate{if(!Get<Grid>("VideoView").IsVisible)ShowPage("VideoView");};
        Get<Button>("StartVideo").Click+=delegate{StartVideo();};
        Get<Button>("StopVideo").Click+=delegate{if(video!=null)video.Close();};
        Get<Button>("PauseVideo").Click+=async delegate{if(video!=null)await video.TogglePause();};
        var mute=Get<CheckBox>("MuteVideo");
        RoutedEventHandler muteChanged=delegate{if(video!=null)video.Muted=mute.IsChecked==true;};
        mute.Checked+=muteChanged;mute.Unchecked+=muteChanged;
        var fill=Get<CheckBox>("FillVideo");
        RoutedEventHandler fitChanged=async delegate{var session=video;if(session!=null){session.FillScreen=fill.IsChecked==true;await session.ApplyFit();}};
        fill.Checked+=fitChanged;fill.Unchecked+=fitChanged;
        Get<TextBox>("VideoUrl").KeyDown+=delegate(object sender,KeyEventArgs e){if(e.Key==Key.Enter){e.Handled=true;StartVideo();}};
        Get<Button>("Save").Click+=delegate{try{SaveSettings();Note(UiText.T("Settings saved."));}catch(Exception e){Note(e.Message);}};
        applyButton.Click+=delegate{Apply();};
        var projectLink=(System.Windows.Documents.Hyperlink)window.FindName("ProjectLink");
        projectLink.RequestNavigate+=delegate(object sender,System.Windows.Navigation.RequestNavigateEventArgs e){
            e.Handled=true;
            try{Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri){UseShellExecute=true});}catch(Exception ex){Note(ex.Message);}
        };
        Get<Button>("Settings").Click+=delegate{ShowPage("SettingsView");};
        Get<TextBlock>("VersionLabel").Text="v"+Updates.Current;
        Get<Button>("CheckUpdate").Click+=delegate{CheckUpdates(true);};
        Get<Button>("InstallUpdate").Click+=delegate{InstallAvailable();};
        var english=Get<RadioButton>("LangEnglish");
        var chinese=Get<RadioButton>("LangChinese");
        (UiText.Chinese?chinese:english).IsChecked=true;
        RoutedEventHandler chooseLanguage=delegate(object sender,RoutedEventArgs e){
            bool useChinese=sender==chinese;
            if(useChinese==UiText.Chinese)return;
            try{UiText.Save(useChinese);}
            catch(Exception error){(UiText.Chinese?chinese:english).IsChecked=true;MessageBox.Show(window,error.Message,window.Title);return;}
            UiText.Apply(window);
            UpdateSkillLabels();
            UpdateSoundLabels();
            UpdateWallpaperLabels();
            Get<Button>("BackToEffect").Content=UiText.T(videoTile.IsChecked==true?"Back to wallpapers":"Back to effects");
            Get<Button>("PauseVideo").Content=UiText.T(video!=null&&video.Paused?"Resume":"Pause");
            var feedback=Get<TextBlock>("Feedback");feedback.Text=UiText.Retranslate(feedback.Text);
            var playback=Get<TextBlock>("VideoStatus");playback.Text=UiText.Retranslate(playback.Text);
            UpdateControls();
            Refresh();
        };
        chinese.Checked+=chooseLanguage;english.Checked+=chooseLanguage;
        var support=Get<CheckBox>("WallpaperSupport");
        RoutedEventHandler saveSupport=delegate{
            if(updatingSupport||!support.IsEnabled)return;
            try{Project.WallpaperIntegration=support.IsChecked==true;Host.NotifySettings();Refresh();}
            catch(Exception e){Refresh();Get<TextBlock>("WallpaperSupportState").Text=e.Message;}
        };
        support.Checked+=saveSupport;support.Unchecked+=saveSupport;
        var startupBox=Get<CheckBox>("LaunchAtStartup");
        RoutedEventHandler saveStartup=delegate{
            if(updatingStartup)return;
            try{Startup.SetEnabled(startupBox.IsChecked==true);Refresh();}
            catch(Exception e){Refresh();Get<TextBlock>("StartupState").Text=e.Message;}
        };
        startupBox.Checked+=saveStartup;startupBox.Unchecked+=saveStartup;
        Get<Button>("BackToEffect").Click+=delegate{ShowPage(videoTile.IsChecked==true?"VideoView":"EffectView");};
        foreach(var entry in SkillLibrary.Entries)Get<RadioButton>(entry.tile).Click+=delegate{
            if(!Get<Grid>("EffectView").IsVisible)ShowPage("EffectView");
        };
        window.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
            if(Get<Grid>("EditorShade").Visibility==Visibility.Visible){EditorKey(e);return;}
            if(e.Key==Key.Escape&&Get<Grid>("SettingsView").IsVisible){ShowPage(videoTile.IsChecked==true?"VideoView":"EffectView");e.Handled=true;}
        };
        Get<Button>("Community").Click+=delegate{try{Process.Start(new ProcessStartInfo("https://github.com/lively-community/lively/discussions"){UseShellExecute=true});}catch(Exception e){Note(e.Message);}};
        var hero=Get<Grid>("Hero");LayoutKey mouseKey=null;
        hero.SizeChanged+=delegate{hero.Clip=new RectangleGeometry(new Rect(hero.RenderSize),11,11);};
        hero.MouseLeftButtonDown+=delegate(object sender,MouseButtonEventArgs e){
            hero.Focus();var pt=e.GetPosition(Get<Canvas>("BoardPlane"));
            mouseKey=glass.data.keys.FirstOrDefault(k=>k.cap.Contains((float)pt.X+boardWorld.X,(float)pt.Y+boardWorld.Y));
            if(mouseKey!=null){hero.CaptureMouse();TestHitMouse(mouseKey);}};
        hero.MouseLeftButtonUp+=delegate{if(mouseKey!=null){ReleasePreview(mouseKey);mouseKey=null;}hero.ReleaseMouseCapture();};
        hero.LostMouseCapture+=delegate{if(mouseKey!=null){ReleasePreview(mouseKey);mouseKey=null;}};
        hero.KeyDown+=delegate(object sender,KeyEventArgs e){if(e.IsRepeat||e.Key==Key.Tab)return;var k=PreviewKey(e);if(k!=null){TestHit(k);e.Handled=true;}};
        hero.KeyUp+=delegate(object sender,KeyEventArgs e){var k=PreviewKey(e);if(k!=null){ReleasePreview(k);e.Handled=true;}};
        hero.LostKeyboardFocus+=delegate{effect.Clear();previewWormhole.Hide();};
        preview.Tick+=delegate{PreviewFrame();};status.Interval=TimeSpan.FromSeconds(2);status.Tick+=delegate{Refresh();};
        window.Loaded+=delegate{Refresh();status.Start();SyncAudioPreview();};window.Closed+=delegate{preview.Stop();status.Stop();audioPreviewPoll.Stop();previewSpectrum.Dispose();previewWormhole.Dispose();previewSound.Dispose();if(video!=null)video.Close();library.Dispose();glass.Dispose();hole.Dispose();ink.Clear();if(previewCover!=null)previewCover.Dispose();if(boardBackdrop!=null)boardBackdrop.Dispose();if(previewPixels!=null)previewPixels.Dispose();};
        UpdateTuning();UpdateRate();Note(UiText.T("Effects appear on the selected display."));
    }
    public void OpenPanel(){
        window.Show();
        if(window.WindowState==WindowState.Minimized)window.WindowState=restoreState;
        window.Activate();
    }
    public int Run(Application app,bool background,string updated){
        using(cursorBoundary=new CursorBoundary())
        using(var icon=new Icon(Path.Combine(Project.Base,"studio.ico")))
        using(var menu=new Forms.ContextMenu())
        using(var tray=new Forms.NotifyIcon{Text=window.Title,Icon=icon,ContextMenu=menu}){
            var open=menu.MenuItems.Add(UiText.T("Open hahhub"),delegate{OpenPanel();});
            var quit=menu.MenuItems.Add(UiText.T("Quit hahhub"),delegate{exiting=true;Program.StopHost();app.Shutdown();});
            menu.Popup+=delegate{open.Text=UiText.T("Open hahhub");quit.Text=UiText.T("Quit hahhub");};
            tray.MouseDoubleClick+=delegate(object sender,Forms.MouseEventArgs e){if(e.Button==Forms.MouseButtons.Left)OpenPanel();};
            app.SessionEnding+=delegate{exiting=true;};
            app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
            window.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){
                if(!exiting){e.Cancel=true;window.Dispatcher.BeginInvoke((Action)window.Hide);}
            };
            window.StateChanged+=delegate{
                if(window.WindowState!=WindowState.Minimized)restoreState=window.WindowState;
            };
            window.IsVisibleChanged+=delegate{
                if(window.IsVisible){Refresh();status.Start();SyncAudioPreview();}
                else{status.Stop();audioPreviewPoll.Stop();previewSpectrum.Stop();preview.Stop();previewWormhole.Hide();effect.Clear();Get<ImageView>("LivePreview").Source=null;}
            };
            tray.Visible=true;
            try{Startup.Sync();}catch(Exception){}
            if(Project.ReadChoice().Enabled)Program.EnsureHost();
            if(!background)OpenPanel();
            Guid token;
            if(Guid.TryParseExact(updated,"N",out token)){
                System.Threading.EventWaitHandle ready;
                if(System.Threading.EventWaitHandle.TryOpenExisting(@"Local\hahhub.Updated."+token.ToString("N"),out ready))
                    using(ready)ready.Set();
            }
            return app.Run();
        }
    }
    void ShowPage(string page){
        if(page=="SettingsView"){
            var qr=Get<ImageView>("DonationCode");
            if(qr.Source==null)qr.Source=ImageFile(Path.Combine(Project.Base,"donation.png"));
            Get<Button>("BackToEffect").Content=Get<RadioButton>("VideoTile").IsChecked==true?UiText.T("Back to wallpapers"):UiText.T("Back to effects");
        }
        foreach(var view in new[]{"EffectView","SettingsView","VideoView"})Get<Grid>(view).Visibility=view==page?Visibility.Visible:Visibility.Collapsed;
        if(page=="SettingsView"){Refresh();CheckUpdates(false);}
        if(page=="VideoView"){ReloadWallpapers();Refresh();}
        else Get<Button>(page=="SettingsView"?"BackToEffect":"Settings").Focus();
    }
    void UpdateControls(){
        string text=UiText.T(updateMessage);
        if(available!=null&&updateMessage=="Version {0} is available.")text=string.Format(text,available.Version);
        Get<TextBlock>("UpdateStatus").Text=text;
        Get<Button>("CheckUpdate").IsEnabled=!checking&&!installing;
        var apply=Get<Button>("InstallUpdate");
        apply.Visibility=available!=null&&available.Version>Updates.Current?Visibility.Visible:Visibility.Collapsed;
        apply.IsEnabled=!checking&&!installing;
    }
    async void CheckUpdates(bool manual){
        if(checking||installing||(!manual&&DateTime.UtcNow-lastCheck<TimeSpan.FromMinutes(15))){UpdateControls();return;}
        checking=true;updateMessage="Checking for updates…";UpdateControls();
        try{
            available=await Updates.Check();
            updateMessage=available==null?"No published version yet.":available.Version>Updates.Current?"Version {0} is available.":"You’re up to date.";
            var receipt=Path.Combine(Project.Data,"last-update.txt");
            if(File.Exists(receipt)&&File.ReadAllText(receipt)=="restored"){
                if(available==null||available.Version<=Updates.Current)updateMessage="Update failed. Your previous version was restored.";
                File.Delete(receipt);
            }
        }catch(Exception){available=null;updateMessage="Could not check for updates. Check your connection and retry.";}
        finally{checking=false;lastCheck=DateTime.UtcNow;if(!exiting)UpdateControls();}
    }
    async void InstallAvailable(){
        if(available==null||checking||installing)return;
        if(video!=null&&MessageBox.Show(window,UiText.T("Stop the current video and restart to update?"),window.Title,MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        installing=true;updateMessage="Downloading and verifying…";UpdateControls();
        try{await available.Start();exiting=true;Program.StopHost();Application.Current.Shutdown();}
        catch(Exception){installing=false;updateMessage="Update could not be installed. Retry when ready.";UpdateControls();}
    }
    void StartVideo(){
        var feedback=Get<TextBlock>("VideoStatus");
        try{
            var link=VideoLink.Parse(Get<TextBox>("VideoUrl").Text);
            StartVideoLink(link);
        }catch(Exception e){feedback.Text=e.Message;}
    }
    async void StartVideoLink(VideoLink link,string wallpaperId=null){
        var feedback=Get<TextBlock>("VideoStatus");
        try{
            string id=videoTargetId??Project.ReadChoice().Id;
            var screens=Displays.Connected();
            var target=screens.FirstOrDefault(x=>Same(x.Id,id)&&x.Usable);
            if(target==null&&link.IsLocal)target=screens.FirstOrDefault(x=>x.Usable&&!x.Primary)??screens.FirstOrDefault(x=>x.Usable);
            if(target==null)throw new InvalidOperationException(UiText.T("Select a connected, extended display."));
            if(Project.ReadChoice().Enabled)Program.EnsureHost();
            if(video!=null)video.Close();
            var pause=Get<Button>("PauseVideo");
            var session=new VideoWindow(target,s=>{feedback.Text=s;pause.IsEnabled=video!=null&&video.CanPause;pause.Content=video!=null&&video.Paused?UiText.T("Resume"):UiText.T("Pause");UpdateWallpaperButtons();}){
                FillScreen=Get<CheckBox>("FillVideo").IsChecked==true,Muted=Get<CheckBox>("MuteVideo").IsChecked==true};video=session;runningWallpaperId=wallpaperId;
            session.FormClosed+=delegate{if(video==session){video=null;runningWallpaperId=null;Get<Button>("StopVideo").IsEnabled=false;pause.IsEnabled=false;pause.Content=UiText.T("Pause");feedback.Text=session.Result;UpdateWallpaperButtons();}};
            Get<Button>("StopVideo").IsEnabled=true;UpdateWallpaperButtons();
            feedback.Text=target.DisplayName+UiText.T(" · Loading video…");
            await session.Play(link);
            if(session.IsDisposed&&video==session){video=null;runningWallpaperId=null;Get<Button>("StopVideo").IsEnabled=false;feedback.Text=session.Result;UpdateWallpaperButtons();}
        }catch(Exception e){feedback.Text=e.Message;Note(e.Message);UpdateWallpaperButtons();}
    }
    ContextMenu DarkMenu(FrameworkElement anchor){
        var menu=new ContextMenu{
            PlacementTarget=anchor,
            Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom,
            VerticalOffset=4,
            Style=(Style)window.Resources["DarkContextMenu"]
        };
        return menu;
    }
    Separator DarkSep(){return new Separator{Style=(Style)window.Resources["DarkMenuSeparator"]};}
    static SolidColorBrush HexBrush(byte a,byte r,byte g,byte b){var br=new SolidColorBrush(System.Windows.Media.Color.FromArgb(a,r,g,b));br.Freeze();return br;}
    string ModeFor(WallpaperEntry wp){
        if(wp==null||wp.Modes==null||wp.Modes.Length==0)return null;
        string saved;
        if(wallpaperModes.TryGetValue(wp.Id,out saved)&&wp.Modes.Any(m=>Same(m.id,saved)))return saved;
        wallpaperModes[wp.Id]=wp.Modes[0].id;
        return wp.Modes[0].id;
    }
    void LaunchPresetWallpaper(string id){
        if(video!=null&&video.IsWallpaperMode&&Same(runningWallpaperId,id)){video.Close();return;}
        ReloadWallpapers();
        var wp=wallpapers.FirstOrDefault(w=>Same(w.Id,id))??wallpapers.FirstOrDefault();
        if(wp==null){Note(UiText.T("No built-in wallpaper found."));return;}
        StartWallpaperEntry(wp,true);
    }
    void InitWallpapers(){
        ReloadWallpapers();
        Get<Button>("BrowseLocalMedia").Click+=delegate{BrowseLocalWallpaper();};
        Get<Button>("OpenWallpapersDir").Click+=delegate{
            Directory.CreateDirectory(WallpaperCatalog.UserRoot);
            Process.Start(new ProcessStartInfo(WallpaperCatalog.UserRoot){UseShellExecute=true});
        };
        Get<Button>("LaunchChiikawaWp").Click+=delegate{LaunchPresetWallpaper("chiikawa-trio");};
        Get<Button>("LaunchDoomWp").Click+=delegate{LaunchPresetWallpaper("doomsday-doom");};
    }
    void ReloadWallpapers(){
        var raw=WallpaperCatalog.List();
        // Order featured built-in wallpapers cleanly: Doomsday & Chiikawa side-by-side first, then custom entries
        wallpapers=raw.OrderBy(w=>Same(w.Id,"doomsday-doom")?0:Same(w.Id,"chiikawa-trio")?1:2).ThenBy(w=>w.Id,StringComparer.OrdinalIgnoreCase).ToList();
        foreach(var wp in wallpapers)ModeFor(wp);
        RebuildWallpaperCards();
        UpdateWallpaperButtons();
    }
    void UpdateWallpaperLabels(){
        RebuildWallpaperCards();
        UpdateWallpaperButtons();
    }
    void RebuildWallpaperCards(){
        var grid=Get<System.Windows.Controls.Primitives.UniformGrid>("WallpaperCards");
        if(grid==null)return;
        grid.Children.Clear();
        if(wallpapers.Count==0){
            grid.Columns=1;
            grid.Children.Add(new TextBlock{Text=UiText.T("No built-in wallpaper found."),Foreground=HexBrush(220,180,192,204),Margin=new Thickness(8,14,8,14)});
            return;
        }
        grid.Columns=wallpapers.Count==1?1:2;
        foreach(var entry in wallpapers){
            var wp=entry;
            bool isDoom=Same(wp.Id,"doomsday-doom");
            bool isChi=Same(wp.Id,"chiikawa-trio");
            bool isRunning=video!=null&&video.IsWallpaperMode&&Same(runningWallpaperId,wp.Id);
            string activeMode=ModeFor(wp);

            var accentFg=isDoom?HexBrush(255,116,255,176):(isChi?HexBrush(255,255,232,148):HexBrush(255,176,220,255));
            var btnBg=isDoom?HexBrush(255,66,246,140):(isChi?HexBrush(255,255,226,136):HexBrush(255,196,222,242));
            var btnFg=isDoom?HexBrush(255,8,28,16):HexBrush(255,34,30,22);
            var activeBorder=isDoom?HexBrush(255,66,246,140):(isChi?HexBrush(255,255,220,115):HexBrush(255,140,206,255));

            var card=new Border{
                Margin=new Thickness(5,0,5,10),
                Padding=new Thickness(11),
                CornerRadius=new CornerRadius(11),
                BorderThickness=new Thickness(isRunning?1.6:1),
                BorderBrush=isRunning?activeBorder:HexBrush(92,126,148,170),
                Background=isDoom?HexBrush(195,24,40,36):HexBrush(190,40,49,60)
            };
            var stack=new StackPanel();

            // 1. Rounded Preview Thumbnail
            var thumbBox=new Border{
                Height=116,CornerRadius=new CornerRadius(8),ClipToBounds=true,
                Background=HexBrush(255,10,16,20),
                BorderBrush=isRunning?activeBorder:HexBrush(90,110,132,152),
                BorderThickness=new Thickness(1)
            };
            if(!string.IsNullOrEmpty(wp.PreviewPath)&&File.Exists(wp.PreviewPath)){
                thumbBox.Child=new ImageView{Source=ImageFile(wp.PreviewPath),Stretch=Stretch.UniformToFill};
            }else{
                thumbBox.Child=new TextBlock{Text=wp.DisplayTitle,Foreground=HexBrush(180,190,204,218),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
            }
            stack.Children.Add(thumbBox);

            // 2. Title + concise tagline
            stack.Children.Add(new TextBlock{
                Text=wp.DisplayTitle,FontSize=14.5,FontWeight=FontWeights.SemiBold,Foreground=accentFg,
                Margin=new Thickness(2,9,2,2),TextTrimming=TextTrimming.CharacterEllipsis
            });
            string desc=isDoom?UiText.T("Full-screen emerald flame particles morphing I AM DOOM <-> I AM IRON MAN · 17 SFX"):
                isChi?UiText.T("Interactive Chiikawa / Hachiware / Usagi live stage · 22 voice clips"):
                UiText.T("Custom interactive wallpaper");
            stack.Children.Add(new TextBlock{
                Text=desc,FontSize=11.5,Foreground=HexBrush(215,186,198,210),
                Margin=new Thickness(2,0,2,7),TextTrimming=TextTrimming.CharacterEllipsis
            });

            // 3. Inline mode selector pills (visible directly on the card, zero dropdown needed!)
            if(wp.Modes!=null&&wp.Modes.Length>0){
                var modeBar=new WrapPanel{Margin=new Thickness(0,0,0,8)};
                foreach(var m in wp.Modes){
                    var cm=m;
                    bool sel=Same(activeMode,cm.id);
                    string lbl=UiText.Chinese&&!string.IsNullOrEmpty(cm.labelZh)?cm.labelZh:(cm.label??cm.id);
                    var pill=new Button{
                        Content=lbl,FontSize=11,Padding=new Thickness(8,3,8,3),Margin=new Thickness(0,0,5,4),
                        Background=sel?(isDoom?HexBrush(215,28,96,62):(isChi?HexBrush(215,102,84,42):HexBrush(215,52,88,120))):HexBrush(130,34,44,56),
                        BorderBrush=sel?activeBorder:HexBrush(85,112,130,148),
                        Foreground=sel?HexBrush(255,248,252,255):HexBrush(215,186,198,210),
                        FontWeight=sel?FontWeights.SemiBold:FontWeights.Normal
                    };
                    pill.Click+=async delegate{
                        wallpaperModes[wp.Id]=cm.id;
                        RebuildWallpaperCards();
                        if(video!=null&&video.IsWallpaperMode&&Same(runningWallpaperId,wp.Id))await video.SetWallpaperMode(cm.id);
                    };
                    modeBar.Children.Add(pill);
                }
                stack.Children.Add(modeBar);
            }

            // 4. Independent Apply / Stop action buttons
            var actions=new DockPanel{Margin=new Thickness(0,2,0,0)};
            var applyBtn=new Button{
                Content=UiText.T(isRunning?"Running · Click to stop":"Apply wallpaper"),
                Padding=new Thickness(13,6,13,6),FontSize=12.5,FontWeight=FontWeights.SemiBold,
                Background=isRunning?HexBrush(210,180,58,72):btnBg,
                BorderBrush=isRunning?HexBrush(255,240,120,136):btnBg,
                Foreground=isRunning?HexBrush(255,255,248,248):btnFg
            };
            applyBtn.Click+=delegate{
                if(video!=null&&video.IsWallpaperMode&&Same(runningWallpaperId,wp.Id))video.Close();
                else StartWallpaperEntry(wp,true);
            };
            actions.Children.Add(applyBtn);
            if(isRunning){
                var tag=new TextBlock{
                    Text="● "+UiText.T("Active"),Foreground=activeBorder,FontSize=11.5,FontWeight=FontWeights.SemiBold,
                    VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(8,0,2,0)
                };
                DockPanel.SetDock(tag,Dock.Right);
                actions.Children.Insert(0,tag);
            }
            stack.Children.Add(actions);

            card.Child=stack;
            grid.Children.Add(card);
        }
    }
    void UpdateWallpaperButtons(){
        bool chiActive=video!=null&&video.IsWallpaperMode&&Same(runningWallpaperId,"chiikawa-trio");
        bool doomActive=video!=null&&video.IsWallpaperMode&&Same(runningWallpaperId,"doomsday-doom");
        Get<Button>("LaunchChiikawaWp").Content=UiText.T(chiActive?"Stop wallpaper":"Launch Chiikawa Trio wallpaper");
        Get<Button>("LaunchDoomWp").Content=UiText.T(doomActive?"Stop wallpaper":"Launch Doomsday wallpaper");
        if(Get<Grid>("VideoView").IsVisible)RebuildWallpaperCards();
    }
    void StartWallpaperEntry(WallpaperEntry wp,bool syncSound){
        if(wp==null){Note(UiText.T("No built-in wallpaper found."));return;}
        if(syncSound&&!string.IsNullOrEmpty(wp.SoundPack)){
            soundOptions.enabled=true;
            soundOptions.pack=wp.SoundPack;
            if(soundOptions.volume<20)soundOptions.volume=80;
            updatingSound=true;
            try{Get<CheckBox>("SoundEnabled").IsChecked=true;Get<Slider>("SoundVolume").Value=soundOptions.volume;}
            finally{updatingSound=false;}
            previewSound.ReloadPacks();
            SaveSound(false);
        }
        var link=VideoLink.FromWallpaper(wp,ModeFor(wp));
        StartVideoLink(link,wp.Id);
    }
    void BrowseLocalWallpaper(){
        var dlg=new Microsoft.Win32.OpenFileDialog{
            Title=UiText.T("Local MP4 / GIF…"),
            Filter="Live Wallpapers (*.mp4;*.webm;*.m4v;*.gif;*.webp;*.html)|*.mp4;*.webm;*.m4v;*.gif;*.webp;*.html|All Files (*.*)|*.*"
        };
        if(dlg.ShowDialog(window)==true){
            try{StartVideoLink(VideoLink.FromLocalMedia(dlg.FileName));}
            catch(Exception e){Get<TextBlock>("VideoStatus").Text=e.Message;Note(e.Message);}
        }
    }
    void InitCategories(){
        var tabs=Get<Panel>("CategoryTabs");
        foreach(RadioButton tab in tabs.Children){
            tab.Checked+=delegate{
                foreach(RadioButton item in tabs.Children)
                    Get<StackPanel>((string)item.Tag).Visibility=item==tab?Visibility.Visible:Visibility.Collapsed;
            };
        }
    }
    string EffectName{get{return SkillLibrary.Find(selectedId).title;}}
    bool BodyColor{get{return selectedId==Tendrils.Id||selectedId==SilkColony.Id;}}
    int SelectedColor{get{return selectedId==Tendrils.Id?options.tendrilColor:selectedId==SilkColony.Id?options.spiderColor:selectedId==SlingPortal.Id?options.portalColor:selectedId==DoomSurge.Id?options.doomColor:selectedId==AudioMatrix.Id?options.audioColor:effect==hole?hole.rimColor:glass.rimColor;}}
    void UpdateSkillLabels(){
        var entry=SkillLibrary.Find(selectedId);Get<TextBlock>("EffectTitle").Text=UiText.T(entry.title);
        Get<TextBlock>("SkillHint").Text=entry.hint==""?"":UiText.T(entry.hint);
        string caption=UiText.T(BodyColor?"Body color":"Edge glow");
        Get<TextBlock>("PigmentCaption").Text=caption;Get<TextBlock>("PaletteTitle").Text=caption;
        System.Windows.Automation.AutomationProperties.SetName(Get<Button>("ChooseRim"),caption);
    }
    void PaintSwatch(){
        int rgb=SelectedColor;
        Get<Border>("RimSwatch").Background=new SolidColorBrush(System.Windows.Media.Color.FromRgb((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb));
        Get<TextBlock>("RimHex").Text="#"+rgb.ToString("X6");
    }
    void ShowEffect(string id){
        selecting=true;
        try{
            bool useHole=id==BlackHole.Id,useInk=id==InkSplash.Id;
            var entry=SkillLibrary.Find(id)??SkillLibrary.Entries[0];selectedId=entry.id;
            preview.Stop();previewWormhole.Hide();effect.Clear();effect=library.Select(selectedId);if(fps>0)effect.Budget.SetRate(fps);
            Get<ImageView>("LivePreview").Source=null;UpdateSkillLabels();
            var tile=Get<RadioButton>(entry.tile);tile.IsChecked=true;
            foreach(RadioButton tab in Get<Panel>("CategoryTabs").Children)
                if((string)tab.Tag==((Panel)tile.Parent).Name){tab.IsChecked=true;break;}
            Get<StackPanel>("GlassPanel").Visibility=effect==glass?Visibility.Visible:Visibility.Collapsed;
            Get<StackPanel>("HolePanel").Visibility=useHole?Visibility.Visible:Visibility.Collapsed;
            ShowWeatherControls();
            ShowPortalControls();
            ShowAudioControls();
            Get<StackPanel>("FusePanel").Visibility=selectedId==VoxelFuse.Id?Visibility.Visible:Visibility.Collapsed;
            Get<StackPanel>("InkPanel").Visibility=useInk?Visibility.Visible:Visibility.Collapsed;
            Get<Grid>("RimRow").Visibility=effect==glass||useHole||BodyColor||selectedId==SlingPortal.Id||selectedId==DoomSurge.Id||selectedId==AudioMatrix.Id?Visibility.Visible:Visibility.Collapsed;
            Get<StackPanel>("SkillPanel").Visibility=entry.hint==""||selectedId==SlingPortal.Id||selectedId==AudioMatrix.Id?Visibility.Collapsed:Visibility.Visible;
            Get<StackPanel>("PopWallpaperRow").Visibility=selectedId==MemePop.Id?Visibility.Visible:Visibility.Collapsed;
            Get<StackPanel>("DoomWallpaperRow").Visibility=selectedId==DoomSurge.Id?Visibility.Visible:Visibility.Collapsed;
            var toggle=Get<CheckBox>("Enhanced");toggle.Visibility=useInk||useHole?Visibility.Visible:Visibility.Collapsed;
            toggle.IsChecked=useHole?options.holeEnhanced:options.inkEnhanced;
            var spectrum=Get<CheckBox>("Spectrum");spectrum.Visibility=selectedId==Tendrils.Id?Visibility.Visible:Visibility.Collapsed;spectrum.IsChecked=options.rainbow;
            PaintSwatch();
            SyncAudioPreview();
        }finally{selecting=false;}
    }
    void SyncAudioPreview(){
        bool active=window.IsVisible&&window.Left>-10000&&selectedId==AudioMatrix.Id;
        if(active){
            library.Audio.SetSource(previewSpectrum);
            previewSpectrum.Start();
            if(!audioPreviewPoll.IsEnabled)audioPreviewPoll.Start();
        }else{
            if(audioPreviewPoll.IsEnabled)audioPreviewPoll.Stop();
            previewSpectrum.Stop();
            library.Audio.SetSource(null);
        }
    }
    void InitAudioMatrix(){
        audioPreviewPoll.Tick+=delegate{
            if(selectedId==AudioMatrix.Id&&library.Audio.HasLiveAudio&&!preview.IsEnabled){
                PreviewFrame();
                if(effect.Active)preview.Start();
            }
        };
        foreach(var item in new[]{Tuple.Create("AudioStyleSpectrum",0),Tuple.Create("AudioStyleWave",1),Tuple.Create("AudioStyleParticles",2)}){
            var rb=Get<RadioButton>(item.Item1);
            int st=item.Item2;
            rb.Checked+=delegate{
                if(selecting||effect!=library.Audio)return;
                library.Audio.tuning.style=st;
                SaveAudioMatrix();
                var k=glass.scans[33];TestHit(k);ReleasePreview(k);
            };
        }
        foreach(var name in new[]{"AudioSens","AudioTrail"}){
            var sl=Get<Slider>(name);
            sl.ValueChanged+=delegate{
                if(selecting||effect!=library.Audio)return;
                library.Audio.tuning.sensitivity=(int)Math.Round(Get<Slider>("AudioSens").Value);
                library.Audio.tuning.trail=(int)Math.Round(Get<Slider>("AudioTrail").Value);
                UpdateAudioLabels();
                Note(UiText.T("Preview updated."));
                if(!sl.IsMouseCaptureWithin)SaveAudioMatrix();
            };
            sl.AddHandler(Mouse.LostMouseCaptureEvent,new MouseEventHandler(delegate{if(!selecting&&effect==library.Audio)SaveAudioMatrix();}),true);
        }
        var rbBox=Get<CheckBox>("AudioRainbow");
        rbBox.Click+=delegate{
            if(selecting||effect!=library.Audio)return;
            library.Audio.tuning.spectrumColor=rbBox.IsChecked==true;
            SaveAudioMatrix();
            var k=glass.scans[33];TestHit(k);ReleasePreview(k);
        };
    }
    void ShowAudioControls(){
        bool active=selectedId==AudioMatrix.Id;
        Get<StackPanel>("AudioPanel").Visibility=active?Visibility.Visible:Visibility.Collapsed;
        if(!active)return;
        var a=library.Audio.tuning;
        Get<RadioButton>(a.style==1?"AudioStyleWave":a.style==2?"AudioStyleParticles":"AudioStyleSpectrum").IsChecked=true;
        Get<Slider>("AudioSens").Value=a.sensitivity;
        Get<Slider>("AudioTrail").Value=a.trail;
        Get<CheckBox>("AudioRainbow").IsChecked=a.spectrumColor;
        UpdateAudioLabels();
    }
    void UpdateAudioLabels(){
        Get<TextBlock>("AudioSensValue").Text=library.Audio.tuning.sensitivity+"%";
        Get<TextBlock>("AudioTrailValue").Text=library.Audio.tuning.trail+"%";
    }
    void SaveAudioMatrix(){
        if(effect!=library.Audio)return;
        try{
            var next=SkillOptions.Read();
            var a=library.Audio.tuning.Copy();a.Clamp();
            next.audio=a;next.Save();options=next;library.Configure(next);Host.NotifySettings();
            Note(UiText.T("Settings saved."));
        }catch(Exception error){library.Configure(options);ShowEffect(selectedId);Note(error.Message);}
    }
    void UpdateFuseLabel(){
        Get<TextBlock>("FuseDurationValue").Text=(library.Fuse.fuseMs/1000.0).ToString("0.00")+" s";
    }
    void SaveFuseDelay(){
        if(options.fuseMs==library.Fuse.fuseMs)return;
        try{
            var next=SkillOptions.Read();
            next.fuseMs=library.Fuse.fuseMs;
            next.Save();
            options=next;
            Host.NotifySettings();
            Note(UiText.T("Settings saved."));
        }catch(Exception error){
            Get<Slider>("FuseDuration").Value=options.fuseMs;
            Note(error.Message);
        }
    }
    void UpdateInkLabels(){
        Get<TextBlock>("SprayNum").Text=ink.tuning.spread+"%";Get<TextBlock>("DryNum").Text=(ink.tuning.recovery/1000.0).ToString("0.0")+" s";
    }
    readonly string[] portalSliders={"PortalSpeed","PortalSize","PortalSparks","PortalRunes"};
    void InitPortal(){
        foreach(var name in portalSliders){
            var slider=Get<Slider>(name);
            slider.ValueChanged+=delegate{
                if(selecting||effect!=library.Portal)return;
                library.Portal.tuning=ReadPortalControls();
                PortalLabels(library.Portal.tuning);
                Note(UiText.T("Preview updated."));
                if(!slider.IsMouseCaptureWithin)SavePortal();
            };
            slider.AddHandler(Mouse.LostMouseCaptureEvent,new MouseEventHandler(delegate{if(!selecting&&effect==library.Portal)SavePortal();}),true);
        }
        var peekBox=Get<CheckBox>("PortalPeekScreen");
        var wormBox=Get<CheckBox>("PortalWormhole");
        var randBox=Get<CheckBox>("PortalRandomLocation");
        var syncBox=Get<CheckBox>("PortalSyncContent");
        var deskBox=Get<CheckBox>("PortalDesktopOnly");
        RoutedEventHandler portalToggle=delegate{
            if(selecting||effect!=library.Portal)return;
            bool peek=peekBox.IsChecked==true;
            bool worm=wormBox.IsChecked==true;
            randBox.IsEnabled=peek||worm;
            syncBox.IsEnabled=worm;
            deskBox.IsEnabled=worm;
            library.Portal.tuning=ReadPortalControls();
            if(!library.Portal.tuning.wormholeOverlay)previewWormhole.Hide();
            SavePortal();
        };
        peekBox.Click+=portalToggle;wormBox.Click+=portalToggle;randBox.Click+=portalToggle;syncBox.Click+=portalToggle;deskBox.Click+=portalToggle;
    }
    void ShowPortalControls(){
        bool active=selectedId==SlingPortal.Id;
        Get<StackPanel>("PortalPanel").Visibility=active?Visibility.Visible:Visibility.Collapsed;
        if(!active)return;
        var s=library.Portal.tuning;
        Get<Slider>("PortalSpeed").Value=s.speed;Get<Slider>("PortalSize").Value=s.size;
        Get<Slider>("PortalSparks").Value=s.sparks;Get<Slider>("PortalRunes").Value=s.runes;
        Get<CheckBox>("PortalPeekScreen").IsChecked=s.peekScreen;
        var wormBox=Get<CheckBox>("PortalWormhole");
        wormBox.IsChecked=s.wormholeOverlay;wormBox.IsEnabled=true;
        var randBox=Get<CheckBox>("PortalRandomLocation");
        randBox.IsChecked=s.randomLocation;randBox.IsEnabled=s.peekScreen||s.wormholeOverlay;
        var syncBox=Get<CheckBox>("PortalSyncContent");
        syncBox.IsChecked=s.syncWormholeContent;syncBox.IsEnabled=s.wormholeOverlay;
        var deskBox=Get<CheckBox>("PortalDesktopOnly");
        deskBox.IsChecked=s.wormholeDesktopOnly;deskBox.IsEnabled=s.wormholeOverlay;
        PortalLabels(s);
    }
    void PortalLabels(PortalTuning s){
        Get<TextBlock>("PortalSpeedValue").Text=s.speed+"%";Get<TextBlock>("PortalSizeValue").Text=s.size+"%";
        Get<TextBlock>("PortalSparksValue").Text=s.sparks+"%";Get<TextBlock>("PortalRunesValue").Text=s.runes+"%";
    }
    PortalTuning ReadPortalControls(){
        return new PortalTuning{
            speed=(int)Math.Round(Get<Slider>("PortalSpeed").Value),
            size=(int)Math.Round(Get<Slider>("PortalSize").Value),
            sparks=(int)Math.Round(Get<Slider>("PortalSparks").Value),
            runes=(int)Math.Round(Get<Slider>("PortalRunes").Value),
            peekScreen=Get<CheckBox>("PortalPeekScreen").IsChecked==true,
            wormholeOverlay=Get<CheckBox>("PortalWormhole").IsChecked==true,
            randomLocation=Get<CheckBox>("PortalRandomLocation").IsChecked==true,
            syncWormholeContent=Get<CheckBox>("PortalSyncContent").IsChecked==true,
            wormholeDesktopOnly=Get<CheckBox>("PortalDesktopOnly").IsChecked==true
        };
    }
    void SavePortal(){
        if(effect!=library.Portal)return;
        try{
            var next=SkillOptions.Read();var s=ReadPortalControls();s.Clamp();
            var saved=next.portal;
            if(s.speed==saved.speed&&s.size==saved.size&&s.sparks==saved.sparks&&s.runes==saved.runes
               &&s.peekScreen==saved.peekScreen&&s.wormholeOverlay==saved.wormholeOverlay
               &&s.randomLocation==saved.randomLocation&&s.syncWormholeContent==saved.syncWormholeContent
               &&s.wormholeDesktopOnly==saved.wormholeDesktopOnly)return;
            next.portal=s;next.Save();options=next;library.Configure(next);Host.NotifySettings();
            Note(UiText.T("Settings saved."));
        }catch(Exception error){library.Configure(options);ShowEffect(selectedId);Note(error.Message);}
    }
    void SaveSettings(){
        if(effect is WeatherScene){SaveWeather();return;}
        if(effect==library.Portal){SavePortal();return;}
        if(effect==library.Audio){SaveAudioMatrix();return;}
        if(effect==library.Fuse){SaveFuseDelay();return;}
        if(effect==hole){Project.Atomic(Project.HolePowerPath,hole.power.ToString());holeDirty=false;}
        else if(effect==ink){ink.tuning.Save();inkDirty=false;}
        else if(effect==glass){Project.SaveTuning(glass.tuning);dirty=false;}
        Host.NotifySettings();
    }
    void UpdateTuning(){var t=glass.tuning;t.density=(int)Get<Slider>("Density").Value;t.spread=(int)Get<Slider>("Spread").Value;t.heal=(int)Get<Slider>("Heal").Value;
        t.delay=(int)Get<Slider>("Delay").Value;t.crackSize=Get<RadioButton>("SmallCracks").IsChecked==true?1:0;
        Get<TextBlock>("DelayNum").Text=(t.delay/1000.0).ToString("0.0")+" s";
        Get<TextBlock>("DensityNum").Text=t.density+"%";Get<TextBlock>("SpreadNum").Text=t.spread+"%";Get<TextBlock>("HealNum").Text=(t.heal/1000.0).ToString("0.00")+" s";}
    void UpdateRate(){effect.Budget.SetRate(fps);Get<TextBlock>("Rate").Text=fps+" FPS";preview.Interval=TimeSpan.FromMilliseconds(Math.Ceiling(1000.0/fps));}
    LayoutKey PreviewKey(KeyEventArgs e){
        var key=e.Key==Key.System?e.SystemKey:e.Key;uint vk=MapVirtualKey((uint)KeyInterop.VirtualKeyFromKey(key),4);
        int scan=(int)(vk&255)+((vk>>8)==0xe0?256:0);LayoutKey k;return glass.scans.TryGetValue(scan,out k)?k:null;
    }
    string SoundPackTitle(string id){
        if(string.IsNullOrEmpty(id)||string.Equals(id,"effect",StringComparison.OrdinalIgnoreCase))return UiText.T("Follow effect");
        var meta=SoundEngine.ReadPackMeta(id);
        if(meta!=null){
            string t=UiText.Chinese&&!string.IsNullOrEmpty(meta.titleZh)?meta.titleZh:meta.title;
            if(!string.IsNullOrEmpty(t))return t;
        }
        return id;
    }
    void UpdateSoundLabels(){
        Get<TextBlock>("SoundVolNum").Text=soundOptions.volume+"%";
        Get<Button>("SoundPackBtn").Content=SoundPackTitle(soundOptions.pack)+"  ▾";
    }
    void SaveSound(bool playSample){
        if(updatingSound)return;
        try{
            soundOptions.Clamp();
            soundOptions.Save();
            previewSound.Configure(soundOptions);
            library.Pop.PackId=soundOptions.pack;
            UpdateSoundLabels();
            Host.NotifySettings();
            if(playSample&&soundOptions.enabled&&soundOptions.volume>0)previewSound.PlayStrike(selectedId,glass.scans[33]);
            Note(UiText.T("Sound settings saved."));
        }catch(Exception e){Note(e.Message);}
    }
    void InitSound(){
        soundOptions=SoundOptions.Read();
        previewSound.Configure(soundOptions);
        library.Pop.PackId=soundOptions.pack;
        library.Fuse.OnBurst=k=>{if(!hostActive)previewSound.PlayBurst(k);};
        updatingSound=true;
        try{
            Get<CheckBox>("SoundEnabled").IsChecked=soundOptions.enabled;
            Get<Slider>("SoundVolume").Value=soundOptions.volume;
            Get<CheckBox>("SoundChaos").IsChecked=soundOptions.pitchChaos;
            UpdateSoundLabels();
        }finally{updatingSound=false;}
        Get<CheckBox>("SoundEnabled").Click+=delegate{soundOptions.enabled=Get<CheckBox>("SoundEnabled").IsChecked==true;SaveSound(soundOptions.enabled);};
        Get<CheckBox>("SoundChaos").Click+=delegate{soundOptions.pitchChaos=Get<CheckBox>("SoundChaos").IsChecked==true;SaveSound(false);};
        var vol=Get<Slider>("SoundVolume");
        vol.ValueChanged+=delegate{
            if(updatingSound)return;
            soundOptions.volume=(int)Math.Round(vol.Value);
            Get<TextBlock>("SoundVolNum").Text=soundOptions.volume+"%";
            previewSound.Configure(soundOptions);
            if(!vol.IsMouseCaptureWithin)SaveSound(false);
        };
        vol.AddHandler(Mouse.LostMouseCaptureEvent,new MouseEventHandler(delegate{SaveSound(true);}),true);
        var packBtn=Get<Button>("SoundPackBtn");
        packBtn.Click+=delegate{
            try{
                var menu=DarkMenu(packBtn);
                foreach(var pid in SoundEngine.ListPacks()){
                    string captureId=pid;
                    var item=new MenuItem{Header=SoundPackTitle(captureId),IsChecked=string.Equals(soundOptions.pack,captureId,StringComparison.OrdinalIgnoreCase)};
                    item.Click+=delegate{soundOptions.pack=captureId;previewSound.ReloadPacks();SaveSound(true);};
                    menu.Items.Add(item);
                }
                menu.Items.Add(DarkSep());
                var openDir=new MenuItem{Header=UiText.T("Open sound packs folder…")};
                openDir.Click+=delegate{
                    Directory.CreateDirectory(SoundEngine.UserSoundsRoot);
                    Process.Start(new ProcessStartInfo(SoundEngine.UserSoundsRoot){UseShellExecute=true});
                };
                menu.Items.Add(openDir);
                packBtn.ContextMenu=menu;menu.IsOpen=true;
            }catch(Exception e){Note(e.Message);}
        };
    }
    void TestHitMouse(LayoutKey k){effect.Strike(k);if(window.IsVisible&&window.Left>-10000)previewSound.PlayStrike(selectedId,k);if(!preview.IsEnabled){PreviewFrame();if(effect.Active)preview.Start();}}
    void TestHit(LayoutKey k){effect.Strike(k);if(!hostActive&&window.IsVisible&&window.Left>-10000)previewSound.PlayStrike(selectedId,k);if(!preview.IsEnabled){PreviewFrame();if(effect.Active)preview.Start();}}
    void ReleasePreview(LayoutKey key){effect.Release(key);if(effect.Active&&!preview.IsEnabled)preview.Start();}
    static BitmapSource FrozenBitmap(Bitmap bmp){
        var bits=bmp.LockBits(new Rectangle(0,0,bmp.Width,bmp.Height),ImageLockMode.ReadOnly,System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        try{var src=BitmapSource.Create(bmp.Width,bmp.Height,96,96,PixelFormats.Pbgra32,null,bits.Scan0,bits.Stride*bmp.Height,bits.Stride);src.Freeze();return src;}
        finally{bmp.UnlockBits(bits);}
    }
    void SetBoardBackdrop(){
        boardWorld=KeyboardStage.World(glass.data);
        if(boardBackdrop!=null)boardBackdrop.Dispose();
        if(previewCover!=null){previewCover.Dispose();previewCover=null;}
        boardBackdrop=KeyboardStage.Create(glass.data,boardWorld);
        var plane=Get<Canvas>("BoardPlane");plane.Width=boardWorld.Width;plane.Height=boardWorld.Height;
        var cover=Get<ImageView>("Cover");cover.Width=boardWorld.Width;cover.Height=boardWorld.Height;cover.Source=FrozenBitmap(boardBackdrop);
        var image=Get<ImageView>("LivePreview");image.Width=boardWorld.Width;image.Height=boardWorld.Height;
    }
    void PreviewFrame(){
        double started=previewClock.Elapsed.TotalMilliseconds;
        var target=Get<ImageView>("LivePreview");var hero=Get<Grid>("Hero");double fit=Math.Min(1,Math.Min(hero.ActualWidth/boardWorld.Width,hero.ActualHeight/boardWorld.Height));
        int w=Math.Max(1,(int)(1920*fit)),h=Math.Max(1,(int)(720*fit));
        var skill=effect as SkillScene;if(skill!=null)skill.RenderWorld=boardWorld;
        if(effect.Bounds(w,h).IsEmpty&&(skill==null||!skill.Active)){preview.Stop();previewWormhole.Hide();target.Source=null;return;}
        if(previewCover==null||previewCover.Width!=w||previewCover.Height!=h){
            if(previewCover!=null)previewCover.Dispose();
            using(var crop=boardBackdrop.Clone(new Rectangle(-boardWorld.X,-boardWorld.Y,1920,720),boardBackdrop.PixelFormat))previewCover=new Bitmap(crop,w,h);
        }
        float sx=w/1920f,sy=h/720f;
        int pw=Math.Max(1,(int)Math.Round(boardWorld.Width*sx)),ph=Math.Max(1,(int)Math.Round(boardWorld.Height*sy));
        if(previewPixels==null||previewPixels.Width!=pw||previewPixels.Height!=ph){
            if(previewPixels!=null)previewPixels.Dispose();
            previewPixels=new Bitmap(pw,ph,System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            previewImage=new WriteableBitmap(pw,ph,96,96,PixelFormats.Pbgra32,null);
        }
        using(var g=Graphics.FromImage(previewPixels)){
            g.Clear(System.Drawing.Color.Transparent);g.TranslateTransform(-boardWorld.X*sx,-boardWorld.Y*sy);
            effect.Draw(g,w,h,0,0,previewCover,new Rectangle(0,0,w,h));
        }
        var bits=previewPixels.LockBits(new Rectangle(0,0,pw,ph),ImageLockMode.ReadOnly,previewPixels.PixelFormat);
        try{previewImage.WritePixels(new Int32Rect(0,0,pw,ph),bits.Scan0,bits.Stride*ph,bits.Stride);}
        finally{previewPixels.UnlockBits(bits);}
        if(target.Source!=previewImage)target.Source=previewImage;
        if(effect==library.Portal&&window.IsVisible&&!hostActive)
            previewWormhole.Render(library.Portal.ActiveWormholes(new System.Windows.Interop.WindowInteropHelper(window).Handle),library.Portal.CurrentTimeMs);
        else previewWormhole.Hide();
        double workMs=previewClock.Elapsed.TotalMilliseconds-started;
        effect.Budget.Observe(workMs);
        var interval=TimeSpan.FromMilliseconds(Math.Max(1,Math.Floor(Math.Max(1000.0/Math.Max(1,fps),workMs+effect.Budget.RestAfter(workMs)))));
        if(preview.Interval!=interval)preview.Interval=interval;
        if(effect==hole&&hole.Parked)preview.Stop();
    }
    static List<Output> Choices(OutputChoice saved){
        var screens=Displays.Connected();
        if(!string.IsNullOrEmpty(saved.Id)&&!screens.Any(x=>Same(x.Id,saved.Id)))
            screens.Insert(0,new Output{Id=saved.Id,Label=(saved.Label??UiText.T("Previous display"))});
        return screens;
    }
    static bool Same(string a,string b){return string.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
    void ChooseOutput(Button anchor,bool forVideo){
        try{
            var saved=Project.ReadChoice();var menu=DarkMenu(anchor);
            foreach(var screen in Choices(saved)){
                var item=new MenuItem{Header=screen.ToString(),IsChecked=Same(screen.Id,(forVideo?videoTargetId:pendingId)??saved.Id),IsEnabled=forVideo?screen.Usable:!screen.Mirrored};
                item.Click+=delegate{if(forVideo)videoTargetId=screen.Id;else pendingId=screen.Id;Refresh();};menu.Items.Add(item);
            }
            if(menu.Items.Count==0)menu.Items.Add(new MenuItem{Header=UiText.T("No extended display available"),IsEnabled=false});
            anchor.ContextMenu=menu;menu.IsOpen=true;
        }catch(Exception e){if(forVideo)Get<TextBlock>("VideoStatus").Text=e.Message;else Note(e.Message);}
    }
    void UpdateBoundaryButton(Output pick,List<Output> outputs){
        var button=Get<System.Windows.Controls.Primitives.ToggleButton>("CursorBoundary");
        boundaryId=KeyboardScreen.Eligible(pick,outputs)?pick.Id:null;
        button.Visibility=boundaryId==null?Visibility.Collapsed:Visibility.Visible;
        if(boundaryId==null)return;
        bool block=KeyboardScreen.Blocked(boundaryId);
        button.IsChecked=block;
        string help=UiText.T(block?"Pointer entry blocked. Click to allow.":"Pointer entry allowed. Click to block.");
        button.ToolTip=help;
        System.Windows.Automation.AutomationProperties.SetHelpText(button,help);
    }
    void Refresh(){
        try{
            var saved=Project.ReadChoice();var screens=Choices(saved);
            hostActive=saved.Enabled&&Program.HostRunning();
            if(hostActive)previewWormhole.Hide();
            if(guide!=null&&!screens.Any(d=>d.Usable&&Same(d.Id,guide.target.Id)&&d.Bounds==guide.target.Bounds))CloseEditor();
            var videoTarget=screens.FirstOrDefault(x=>Same(x.Id,videoTargetId??saved.Id));
            Get<Button>("VideoTarget").Content=(videoTarget==null?UiText.T("Select display"):videoTarget.ToString())+"  ▾";
            if(video!=null)video.CheckOutput();
            var castingTarget=VideoLease.Target(screens,saved.Id);
            bool casting=castingTarget!=null;
            bool preferred=Project.WallpaperIntegration;
            var support=Get<CheckBox>("WallpaperSupport");
            updatingSupport=true;
            try{support.IsEnabled=!casting;support.IsChecked=preferred&&!casting;}finally{updatingSupport=false;}
            bool autostart=Startup.Enabled;
            var startupBox=Get<CheckBox>("LaunchAtStartup");
            updatingStartup=true;
            try{startupBox.IsChecked=autostart;}finally{updatingStartup=false;}
            Get<TextBlock>("StartupState").Text=UiText.T(autostart?"Start hahhub in the system tray when you sign in to Windows.":"Autostart is off. Open hahhub manually after signing in.");
            Get<TextBlock>("WallpaperSupportState").Text=casting?
                string.Format(preferred?UiText.T("Wallpaper sampling will resume when casting stops on {0}."):UiText.T("Wallpaper sampling will stay off after casting on {0}."),castingTarget.DisplayName):
                preferred?UiText.T("Effects sample the live wallpaper. Casting temporarily switches the source to video."):UiText.T("Wallpaper sampling is off.");
            var live=screens.FirstOrDefault(x=>Same(x.Id,saved.Id));
            var pick=screens.FirstOrDefault(x=>Same(x.Id,pendingId??saved.Id));
            library.Portal.excludeDisplayId=pick==null?saved.Id:pick.Id;
            library.Portal.keyboardScreenBounds=pick!=null&&pick.Usable?pick.Bounds:Rectangle.Empty;
            UpdateBoundaryButton(pick,screens);
            if(glass.geometry.Sync(castingTarget!=null?castingTarget.Id:pick==null?null:pick.Id)){effect.Clear();Get<ImageView>("LivePreview").Source=null;SetBoardBackdrop();}
            bool current=pick!=null&&Same(pick.Id,saved.Id);
            targetButton.Content=(pick==null?UiText.T("Select display"):pick.ToString())+"  ▾";
            targetButton.ToolTip=UiText.T("Choose a display for keyboard effects");
            string state=UiText.T("Effects paused");
            if(saved.Enabled&&live!=null)state=live.DisplayName+(live.Mirrored?UiText.T(" · Mirrored · paused"):live.Bounds.IsEmpty?UiText.T(" · Waiting for display"):UiText.T(" · Effects on"));
            if(casting&&saved.Enabled)state=castingTarget.DisplayName+UiText.T(" · Video effects on");
            Get<TextBlock>("DisplayState").Text=state;
            applyButton.Content=current&&saved.Enabled?UiText.T("Pause effects"):saved.Enabled?UiText.T("Use this display"):UiText.T("Enable effects");
            applyButton.IsEnabled=pick!=null&&((current&&saved.Enabled)||pick.Usable||(current&&!pick.Mirrored));
        }catch(Exception e){UpdateBoundaryButton(null,null);applyButton.IsEnabled=false;Note(e.Message);}
    }
    void Apply(){
        try{
            var saved=Project.ReadChoice();var pick=Choices(saved).FirstOrDefault(x=>Same(x.Id,pendingId??saved.Id));
            if(pick==null)throw new IOException(UiText.T("Select a connected display again."));
            bool enable=!(Same(pick.Id,saved.Id)&&saved.Enabled);
            if(enable&&!pick.Usable&&(!Same(pick.Id,saved.Id)||pick.Mirrored))throw new IOException(UiText.T("This display cannot show effects independently."));
            if(enable){
                if((effect==hole&&holeDirty)||(effect==glass&&dirty)||(effect==ink&&inkDirty))SaveSettings();
                Program.EnsureHost();
            }
            Project.SaveChoice(new OutputChoice{Id=pick.Id,Label=pick.Label,Enabled=enable,Effect=selectedId});Host.NotifySettings();pendingId=null;
            Note(!enable?UiText.T("Effects paused."):pick.Usable?UiText.T("Display saved."):UiText.T("Effects will start when the display connects."));
        }catch(Exception e){Note(e.Message);}finally{Refresh();}
    }
    public void Snapshot(string output){
        previewSound.Configure(new SoundOptions{enabled=false,volume=0});
        window.ShowInTaskbar=false;window.ShowActivated=false;window.WindowStartupLocation=WindowStartupLocation.Manual;window.Left=-12000;window.Top=-12000;
        window.Show();window.UpdateLayout();TestHit(glass.data.keys.First(k=>k.code=="KeyK"));System.Threading.Thread.Sleep(160);PreviewFrame();window.UpdateLayout();
        var b=new RenderTargetBitmap((int)window.ActualWidth,(int)window.ActualHeight,96,96,PixelFormats.Pbgra32);b.Render(window);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(b));using(var f=File.Create(output))png.Save(f);
        window.Close();
    }
}
