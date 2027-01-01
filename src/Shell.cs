using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using static AnimeDesk.Ui;

using System.Windows.Shell;
using Forms=System.Windows.Forms;
namespace AnimeDesk;
internal sealed partial class Shell : Window
{

    readonly Store db;
    readonly LibraryState state;
    Settings pref => state.Prefs;
    readonly MetadataHub hub;
    readonly FontRetry fontRetry;
    readonly Grid stage=new(), surface=new(), foreground=new();
    readonly Grid railLayer=new(),captionLayer=new();
    Button? collapseButton;
    StackPanel? captionTools;
    readonly Dictionary<string,(Button button,SharpText label,SoftBorder selection)> railItems=new();
    (bool dark,bool shortRail)? railStyle;
    (bool dark,bool detail,bool search,bool privacy)? captionStyle;
    string? selectedRail;
    readonly ContentControl pageHost=new(){HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};
    readonly Border message=new SoftBorder{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Bottom,Margin=new(0,0,0,35),Padding=new(20,13,20,13),CornerRadius=new(14),Background=Ink("#EF16191E"),Visibility=Visibility.Collapsed,MaxWidth=690};
    readonly DispatcherTimer toastTimer=new(){Interval=TimeSpan.FromMilliseconds(3600)};
    readonly DispatcherTimer delayedSave=new(){Interval=TimeSpan.FromMilliseconds(650)};
    readonly DispatcherTimer resizer=new(){Interval=TimeSpan.FromMilliseconds(165)};
    static readonly string[] Pages=["首页","番剧库","收藏",GalleryRoute,"发现","历史","统计","设置"];
    static readonly string[] Icons=["\uE80F","\uE714","\uEB51","\uEB9F","\uE774","\uE81C","\uE9D9","\uE713"];
    const string Library="番剧库";
    readonly NavigationState navigation=new();
    readonly SeasonEdits edits;
    readonly ArchiveEdits archive;
    readonly GalleryArchive gallery;
    readonly MediaEdits mediaEdits;
    readonly ProfilePreferences preferences;
    string page=>navigation.Page;
    Season? detail=>navigation.Detail;
    string tab {get=>navigation.Tab;set=>navigation.Tab=value;}
    string kind {get=>navigation.Kind;set=>navigation.Kind=value;}
    string query {get=>navigation.Query;set=>navigation.Query=value;}
    string settingsTab="常规",collection="";
    bool ending,initialized,forceQuit,draining;
    readonly BackupCoordinator backups;
    readonly ProfileWrites writes;
    bool restore=>backups.Restored;
    double viewWidth=>ActualWidth/Design.Zoom;
    double viewHeight=>ActualHeight/Design.Zoom;
    bool shortRail=>viewHeight<475;
    double railWidth=>pref.Collapsed||viewWidth<820?ClosedRail:OpenRail;
    double bodyWidth=>Math.Max(320,viewWidth-railWidth-86);
    int columnCount=>Math.Clamp((int)((bodyWidth+14)/182),bodyWidth<500?2:3,10);
    PlayerWindow? player;
    Task closingPlayer=Task.CompletedTask;
    readonly TrayIcon trayIcon;
    Forms.NotifyIcon? tray=>trayIcon.Icon;
    readonly AppProfile profile;
    readonly ProfileImages images;
    string Local(string path)=>images.Local(path);
    System.Windows.Media.Imaging.BitmapImage? Picture(string? path,int width=480)=>images.Picture(path,width);

    public Shell(AppProfile profile)
    {
        this.profile=profile;
        trayIcon=new(this,RestoreWindow,()=>{forceQuit=true;Close();},
            ()=>{if(!pref.ToTray&&IsVisible)RemoveTray();},()=>mini!=null,()=>bossHidden,cmd=>mini?.Send(new(cmd)));
        edits=new(FlushEdits);
        images=new(profile.Root);
        db=new Store(profile.Root,interactive:true,decodePicture:GalleryBitmap.CheckBackup);state=db.LoadForStartup(out bool deferred);
        writes=new(db,state);
        backups=new(db,BackupDirectory,Save,()=>FlushEdits());
        gallery=new(state.Captures,Save,state.Gallery);
        archive=new(state,Save,id=>GalleryFiles.RequireRelease(profile.Root,gallery,id));
        mediaEdits=new(state,Save);
        preferences=new(pref,()=>FlushEdits());
        imports=new(state,Save,()=>!ending&&!restore&&player==null&&mini==null&&!switchingPlayer,SaveManualImport);
        folders=new(pref,()=>state.Roots,()=>scanning||preparingChange||GalleryBusy,()=>IsVisible,
            paths=>_=Import(paths,true),()=>_=RunAutoBackup());
        if(deferred)Loaded+=(_,_)=>Toast("这次未能安全整理附加内容，已保留原有片单，下次启动再试。");
        miniPreferences=new(profile.Root);
        miniOptions=miniPreferences.Read();
        Palette(pref.Theme);
        Title=AppProfile.ProductName;
        Width=pref.Width>=800?pref.Width:Math.Min(1370,SystemParameters.WorkArea.Width*.87);
        Height=pref.Height>=540?pref.Height:Math.Min(900,SystemParameters.WorkArea.Height*.86);
        MinWidth=790; MinHeight=540;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        if(pref.RememberScreen&&pref.Width>0 && pref.Left+100<SystemParameters.VirtualScreenLeft+SystemParameters.VirtualScreenWidth && pref.Left+pref.Width-100>SystemParameters.VirtualScreenLeft && pref.Top>=SystemParameters.VirtualScreenTop && pref.Top<SystemParameters.VirtualScreenTop+SystemParameters.VirtualScreenHeight-90){
           WindowStartupLocation=WindowStartupLocation.Manual;Left=pref.Left;Top=pref.Top;
        }
        if(pref.Maximized)WindowState=WindowState.Maximized;
        Design.Apply(this);Foreground=B("Text");
        stage.SetResourceReference(Grid.BackgroundProperty,"Base");
        stage.Children.Add(surface);
        surface.Children.Add(pageHost);surface.Children.Add(foreground);surface.Children.Add(message);
        foreground.Children.Add(railLayer);foreground.Children.Add(captionLayer);
        ConfigureFrame();
        ApplyZoom(pref.UiZoomPercent);
        StateChanged+=(_,_)=>{if(maximizeIcon!=null)maximizeIcon.Text=WindowState==WindowState.Maximized?"\uE923":"\uE922";};
        Content=stage;
        hub=new(this,state,profile.Root,Save,()=>{if(initialized&&!ending)Render(true);},OpenDetail,Toast);
        fontRetry=new(LocalMiSans.Current,pref,()=>{
            if(ending||restore)return;
            if(LocalMiSans.Current.Selected)Design.ReloadFont();
            if(page=="设置"&&settingsTab=="关于")Render(true);
        });
        hub.ConnectionChanged=fontRetry.ConnectionChanged;
        hub.OpenNetworkSettings=()=>{settingsTab="网络与资料";Navigate("设置");};
        hub.DesktopNotify=Notify;
        hub.BackupBeforeChanges=PrepareBatchBackupAsync;
        hub.SaveSeason=FlushEdits;
        hub.SavePreferences=()=>FlushEdits();
        hub.RefreshLibrary=()=>{
            if(initialized && !ending && (detail==null ? page is "首页" or Library or "收藏" : tab!="我的评价"))Render(true);
        };
        hub.CoverChanged=s=>incomingCovers.Add(s.Id);
        hub.ImportRetry=(text,again)=>{
            if(ending||preparingChange||!IsVisible)return;
            Toast(text,5800);
            message.Child=Pair(Txt(text,14,"#FFFFFF",false,true),
                Btn("重试",()=>{toastTimer.Stop();message.Visibility=Visibility.Collapsed;again();},"","ghost").Pad(8,0,0,0));
        };
        toastTimer.Tick+=(_,_)=>{message.Visibility=Visibility.Collapsed;toastTimer.Stop();};
        delayedSave.Tick+=(_,_)=>SaveDelayedEdits();
        checkpointRetry.Tick+=RetryPlayback;
        resizer.Tick+=(_,_)=>{
            resizer.Stop();
            if(ending||!initialized||!IsVisible)return;
            // Reflow the frame without discarding discovery results or a settings edit.
            if(detail==null&&page is "发现" or "设置" or GalleryRoute)RenderChrome();
            else Render(true);
        };
        SizeChanged+=(_,_)=>{if(!ending&&initialized&&WindowState!=WindowState.Minimized){resizer.Stop();resizer.Start();}};
        Loaded+=OnReady;
        PreviewKeyDown+=(_,e)=>{navigation.NextIntent();OnKey(this,e);};
        PreviewMouseDown+=(_,_)=>navigation.NextIntent();
        PreviewMouseWheel+=(_,e)=>{
            if(ActiveFlyout!=null){e.Handled=true;return;}
            if(galleryOverlay!=null||Keyboard.Modifiers!=ModifierKeys.Control || e.Delta==0)return;
            e.Handled=true;
            if(Math.Sign(wheelRemainder)!=Math.Sign(e.Delta))wheelRemainder=0;
            wheelRemainder+=e.Delta;
            int ticks=wheelRemainder/120;
            wheelRemainder%=120;
            if(ticks!=0)ChangeZoom(pref.UiZoomPercent+ticks*ZoomStep,true);
        };
        AllowDrop=true;
        DragOver+=(_,e)=>{if(ActiveFlyout!=null){e.Effects=DragDropEffects.None;e.Handled=true;return;}if(e.Data.GetDataPresent(DataFormats.FileDrop)){e.Effects=DragDropEffects.Copy;e.Handled=true;}};
        Drop+=async(_,e)=>{
            try{
                if(ActiveFlyout!=null||GalleryBusy||galleryOverlay!=null||e.Data.GetDataPresent("YumeCream.Gallery.Export"))return;
                if(e.Data.GetData(DataFormats.FileDrop) is not string[] paths)return;
                if(galleryPage!=null){
                    if(paths.Any(GalleryPage.ImagePath))galleryPage.Import(paths);
                    if(paths.Any(p=>!GalleryPage.ImagePath(p)))Toast("截图库只接收图片，请从番剧库添加视频。");
                }else await Import(paths);
            }catch(Exception){if(!ending)Toast("无法读取拖入的文件。");}
        };
        Closing+=OnClosing;
        Closed+=(_,_)=>{galleryPage?.Dispose();RemoveMiniKeys();RemoveTray();db.Dispose();};
        DpiChanged+=(_,_)=>RefreshTrayIcon();
    }
    void OnClosing(object? sender,System.ComponentModel.CancelEventArgs e)
    {
        if(ending){e.Cancel=draining;return;}
        if(GalleryBusy){galleryPage?.Cancel();e.Cancel=true;Toast("正在结束图片操作，请稍后再关闭。");return;}
        if(!forceQuit&&!profile.Test&&pref.ToTray){EnsureTray();Hide();e.Cancel=true;return;}
        if(galleryFullScreen)SetGalleryFullScreen(false);
        if(!restore)galleryPage?.CommitSize();
        ending=true;
        try{
            mini?.Dispose();
            // The shell owns the last save on exit. The retiring renderer
            // must not retry it or show the library from its Closed callback.
            bossReturn=null;
            player?.Close();
            pref.Maximized=WindowState==WindowState.Maximized;
            var r=RestoreBounds;
            if(!r.IsEmpty){pref.Left=r.Left;pref.Top=r.Top;pref.Width=r.Width;pref.Height=r.Height;}
            if(!restore)Save();
        }catch(Exception ex){
            e.Cancel=true;ending=false;forceQuit=false;
            if(quietExit||bossHidden){EnsureTray();return;}
            // WPF forbids Show inside Closing, even after cancellation.
            var reason=ex.GetBaseException().Message;
            _=Dispatcher.InvokeAsync(()=>{
                if(ending||quietExit||bossHidden||Dispatcher.HasShutdownStarted||player!=null)return;
                if(!IsVisible)Show();
                if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;
                Activate();
                folders.Resume();
                Toast("本次更改未能保存，窗口已保留。请检查磁盘空间和权限后重试。"+reason);
            });
            return;
        }
        // Keep the profile usable if the last save failed. Stop subscriptions
        // only after a successful save, before waiting for the last disk task.
        ContentRendered-=Reveal;
        pendingChange?.Cancel();
        imports.Cancel();folders.Dispose();warmup.Dispose();
        fontRetry.Dispose();hub.Dispose();
        resizer.Stop();delayedSave.Stop();toastTimer.Stop();checkpointRetry.Stop();
        checkpointRetry.Tick-=RetryPlayback;
        var stop=Task.WhenAll(backups.StopAsync(),closingPlayer);
        if(stop.IsCompletedSuccessfully)return;
        e.Cancel=draining=true;
        IsEnabled=false;
        _=FinishClose(stop);
    }

    async Task FinishClose(Task stop)
    {
        try{
            await stop;
            // Never recursively close inside the first Closing notification.
            await Dispatcher.Yield(DispatcherPriority.Normal);
        }finally{draining=false;}
        if(!Dispatcher.HasShutdownStarted)Close();
    }

    async void OnReady(object sender,RoutedEventArgs args)
    {
        if(initialized)return;
        var target=pref.StartupPage=="上次页面"?pref.LastPage:pref.StartupPage;
        if(Pages.Contains(target))navigation.Initialize(target);
        initialized=true;
        try{Render();}catch{stage.Opacity=1;throw;}
        if(SystemParameters.ClientAreaAnimation){
            // Let WPF measure templates and draw glyphs before starting the clock.
            // No timer, extra layout, activation or additional window is needed.
            stage.Opacity=.01;
            ContentRendered+=Reveal;
        }else stage.Opacity=1;
        await RecoverGallery();
#if VERIFY
        if(profile.Test){await Verify();return;}
#endif
        SetupMiniKeys();
        folders.Start();
        if(pref.ToTray)EnsureTray();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        if(ending)return;
        fontRetry.Refresh();
        _=warmup.Prepare(state.Seasons.Count,state.Seasons);
        _=RunAutoBackup();
        _=RefreshPaths();
        if(pref.Resume&&!pref.Private&&!File.Exists(GuardFile))_=ResumeOnStartup();
        if(pref.WatchFolders&&state.Roots.Count>0) _=Import(state.Roots.ToArray(),true);
        else ResetWatchers();
        await hub.OnStartupAsync();
    }
    void Reveal(object? sender,EventArgs args)
    {
        ContentRendered-=Reveal;
        stage.Opacity=1;
        if(IsVisible&&!ending)Design.RevealWindow(stage,245,.01,WindowState==WindowState.Normal?6:0);
    }
    readonly SearchWarmup warmup=new();
    async Task RefreshPaths()
    {
        try {
            if(await mediaEdits.RefreshAsync(()=>ending||restore)==0||ending)return;
            if(player==null && page!="发现" && page!="设置" && tab!="我的评价" && Keyboard.FocusedElement is not TextBox)Render(true);
        } catch(Exception) { Toast("暂时无法检查部分本地文件，片单和进度已保留。"); }
    }
    // The command owns rollback. Navigation and other UI side effects are
    // deliberately outside this failure boundary.
    bool TryCommit(Action command,bool dialog=false)
    {
        if(ending||restore)return false;
        try{command();return true;}
        catch(Exception error){
            var hint=error is InvalidOperationException or ArgumentException?error.Message:
                "未能保存，本次修改未生效。请检查存储空间和权限后重试。";
            if(dialog)Warn(hint);else Toast(hint);
            return false;
        }
    }
    void Save()=>WriteChanges(null,full:true);
    void FlushEdits(Season? season=null)=>WriteChanges(season,full:false);
    void WriteChanges(Season? season,bool full)
    {
        if(restore)return;
        var draft=currentReview is {} view&&view.Season.DraftActive&&writes.Owns(view.Season)&&
            (view.Season==season||writes.Pending(view.Season))?view.Status:null;
        if(full){writes.Save();checkpointRetry.Stop();}
        else writes.Flush(season);
        delayedSave.Stop();
        if(draft!=null)draft.Text="草稿已保存到本机";
    }
    void SaveDelayedEdits(){
        delayedSave.Stop();
        try{FlushEdits();}
        catch(Exception){
            if(currentReview is {} view && writes.Pending(view.Season))
                view.Status.Text="草稿尚未写入，请重试";
            Toast("暂时未能保存，修改仍在窗口中。请检查磁盘空间和权限。");
        }
    }
    void SaveSoon(Season? season=null){
        if(ending||restore)return;
        writes.Queue(season);
        delayedSave.Stop();delayedSave.Start();
    }
    CancellationTokenSource? pendingChange;
    bool preparingChange=>pendingChange!=null;
    string BackupDirectory()=>string.IsNullOrWhiteSpace(pref.BackupFolder)?Local("backups"):pref.BackupFolder;
    async Task RunAutoBackup()
    {
        if(GalleryBusy)return;
        try{await backups.Automatic(state.Seasons.Count!=0||gallery.HasAny);}
        catch(Exception ex){Toast("自动备份未完成，原档案仍在。"+ex.Message);}
    }
    Task PrepareBatchBackupAsync(bool automatic,CancellationToken token)
    {
        if(preparingChange||GalleryBusy)throw new IOException("正在保护当前资料。");
        return backups.Protect(automatic,token);
    }
    async void WithSnapshot(Action change,Panel? form=null)
    {
        if(ending||restore||preparingChange)return;
        if(scanning){Toast("请等本轮扫描结束。");return;}
        using var stop=new CancellationTokenSource();
        pendingChange=stop;
        navigation.NextIntent();
        hub.Cancel();
        var dialog=form==null?null:Window.GetWindow(form);
        void CancelOnClose(object? sender,EventArgs e)=>stop.Cancel();
        if(dialog!=null)dialog.Closed+=CancelOnClose;
        var fields=form?.Children.OfType<UIElement>().Where(x=>x.IsEnabled).ToArray()??[];
        foreach(var field in fields)field.IsEnabled=false;
        pageHost.IsEnabled=railLayer.IsEnabled=false;
        if(captionTools!=null)captionTools.IsEnabled=false;
        StackPanel? progress=null;
        bool failed=false;
        try{
            var work=backups.Protect(false,stop.Token);
            if(await Task.WhenAny(work,Task.Delay(300))!=work && !ending && !stop.IsCancellationRequested){
                progress=Row(Txt("正在保存修改前的备份…",14,form==null?"#FFFFFF":"Text"),
                    Btn("取消",stop.Cancel,"",form==null?"ghost":"plain").Pad(8,0,0,0));
                if(form!=null){form.Children.Add(progress);progress.BringIntoView();}
                else{toastTimer.Stop();message.Child=progress;message.Visibility=Visibility.Visible;}
            }
            // The coordinator retains the writer even if this dialog stops waiting.
            await work.WaitAsync(stop.Token);
        }catch(OperationCanceledException)when(stop.IsCancellationRequested||ending||restore){
            return;
        }catch(Exception){
            failed=true;
        }finally{
            pendingChange=null;
            if(dialog!=null)dialog.Closed-=CancelOnClose;
            if(progress!=null){
                form?.Children.Remove(progress);
                if(message.Child==progress){message.Child=null;message.Visibility=Visibility.Collapsed;}
            }
            foreach(var field in fields)field.IsEnabled=true;
            pageHost.IsEnabled=railLayer.IsEnabled=true;
            if(captionTools!=null)captionTools.IsEnabled=true;
        }
        if(ending||restore||stop.IsCancellationRequested||dialog is {IsVisible:false})return;
        if(failed){Warn("未能创建备份，本次修改没有执行。请检查备份目录和剩余空间。");return;}
        change();
    }
    void Toast(string note)=>Toast(note,3600);
    void Toast(string note,int duration)
    {
        if(!Dispatcher.CheckAccess()){Dispatcher.InvokeAsync(()=>Toast(note,duration));return;}
        if(ending||preparingChange)return;toastTimer.Stop();
        message.Child=Txt(note,14,"#FFFFFF",false,true);message.Visibility=Visibility.Visible;
        toastTimer.Interval=TimeSpan.FromMilliseconds(duration);
        toastTimer.Start();
    }
    void EnsureTray()=>trayIcon.Show();
    void RemoveTray()=>trayIcon.Dispose();
    void RefreshTrayIcon()=>trayIcon.RefreshTrayIcon();
    void RestoreWindow(){if(ending)return;if(mini!=null||bossHidden||resumeWindow!=null){RestorePrivacy();return;}Show();if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;Activate();folders.Resume();}
    void Notify(string note){if(ending||pref.Private||profile.Test||bossHidden||mini!=null)return;EnsureTray();tray!.ShowBalloonTip(4200,Title,note,Forms.ToolTipIcon.None);}
    const int ZoomStep=5;
    int wheelRemainder;
    TextBox? pageSearch;
    void ApplyZoom(int percent)
    {
        pref.UiZoomPercent=percent is >=80 and <=150 ? percent : 100;
        Design.Zoom=pref.UiZoomPercent/100d;
        Design.ApplyZoom(surface);
        WindowChrome.GetWindowChrome(this).CaptionHeight=44*Design.Zoom;
    }

    void ChangeZoom(int percent,bool shortcut=false)
    {
        percent=Math.Clamp(percent,80,150);
        if(pref.UiZoomPercent==percent)return;
        ApplyZoom(percent);
        SaveSoon();
        // Keep unsaved network fields, search results and the zoom stepper alive.
        if(detail==null && page is "发现" or "设置" or GalleryRoute)RenderChrome();
        else Render(true);
        if(page=="设置"&&settingsTab=="外观与首页"&&detail==null)RefreshZoomControl();
        else if(shortcut)Toast($"界面缩放  {percent}%",950);
    }

    void OnKey(object sender,KeyEventArgs e)
    {
        if(preparingChange){if(e.Key==Key.Escape)pendingChange?.Cancel();e.Handled=true;return;}
        if(ActiveFlyout is {} flyout){
            e.Handled=true;
            if(e.Key==Key.Escape)flyout.Close();
            else if(!flyout.IsActive)flyout.Activate();
            return;
        }
        if(GalleryBusy){if(e.Key==Key.Escape)galleryPage?.Cancel();e.Handled=true;return;}
        if(galleryOverlay!=null)return;
        if(galleryPage!=null){
            if(e.Key==Key.Escape&&galleryPage.Escape()){e.Handled=true;return;}
            if(Keyboard.Modifiers==ModifierKeys.Control&&e.Key is Key.K or Key.O){
                e.Handled=true;
                if(e.Key==Key.K)galleryPage.Search();else galleryPage.PickImages();
                return;
            }
        }
        if(Keyboard.Modifiers==ModifierKeys.Control||
            (Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Shift)&&e.Key==Key.OemPlus)){
            int target=e.Key switch {
                Key.OemPlus or Key.Add=>pref.UiZoomPercent+ZoomStep,
                Key.OemMinus or Key.Subtract=>pref.UiZoomPercent-ZoomStep,
                Key.D0 or Key.NumPad0=>100,
                _=>0
            };
            if(target!=0){e.Handled=true;ChangeZoom(target,true);return;}
        }
        if(Keyboard.Modifiers==ModifierKeys.Control && e.Key==Key.K){e.Handled=true;QuickFind();}
        else if(Keyboard.Modifiers==ModifierKeys.Control && e.Key==Key.O){e.Handled=true;SelectFiles();}
        else if(e.Key==Key.Escape && detail!=null){e.Handled=true;Back();}
    }
    void Navigate(string name)
    {
        if(GalleryBusy){Toast("正在处理图片，请稍候");return;}
        navigation.Navigate(name);
        pref.LastPage=page;
        Render();
    }
    void OpenDetail(Season s)=>OpenDetail(s,"剧集");
    void OpenDetail(Season s,string selectedTab)
    {
        navigation.Open(s,selectedTab,(pageHost.Content as ScrollViewer)?.VerticalOffset??0);
        Render();
    }
    void Back()
    {
        var offset=navigation.Back();
        Render();
        (pageHost.Content as ScrollViewer)?.ScrollToVerticalOffset(offset);
    }
    (string page,string? id,string section)? displayed;
    void Render(bool keep=false)
    {
        if(ending)return;
        var previous=(pageHost.Content as ScrollViewer)?.VerticalOffset??0;
        var oldSearch=keep && pageSearch?.IsKeyboardFocusWithin==true?pageSearch:null;
        if(oldSearch!=null){
            if(page=="历史")historyQuery=oldSearch.Text;
            else if(page is Library or "收藏")query=oldSearch.Text;
        }
        pageSearch=null;
        var oldReview=currentReview;
        bool editing=keep && oldReview is {} old && old.Editor.IsKeyboardFocusWithin;
        currentReview=null;
        zoomControls=null;
        collapseOption=null;
        Foreground=B("Text");
        if((detail!=null||page!=GalleryRoute)&&galleryPage!=null){galleryPage.CommitSize();galleryPage.Dispose();galleryPage=null;}
        UIElement? section=null;
        var inner=detail!=null?Detail(detail,out section):page switch{
            "首页"=>Home(),"番剧库" or "收藏"=>Shelf(),"发现"=>hub.Discovery(discoveryQuery),"历史"=>History(),
            GalleryRoute=>OpenGallery(),"统计"=>Statistics(),"设置"=>Preferences(out section),_=>Home()};
        if(page=="发现")discoveryQuery="";
        RenderChrome();
        var scroll=inner is GalleryPage?null:inner as ScrollViewer??Scroll(inner);
        var route=(page,detail?.Id,detail!=null?tab:page=="设置"?settingsTab:"");
        bool changed=displayed!=null && displayed!=route;
        bool tabChanged=changed && section!=null && displayed is {} oldRoute &&
            oldRoute.page==page && oldRoute.id==detail?.Id;
        displayed=route;
        pageHost.Content=scroll??inner;
        if(keep||tabChanged)scroll?.ScrollToVerticalOffset(previous);
        if(changed&&!keep&&IsLoaded&&IsVisible&&pageHost.Opacity>=1){
            if(tabChanged)Design.RevealContent(section!,section:true);
            else Design.RevealContent(pageHost);
        }
        if(oldSearch!=null && pageSearch is {} search){
            int start=oldSearch.SelectionStart,length=oldSearch.SelectionLength;
            search.Loaded+=(_,_)=>{
                if(ending||!IsActive||pageSearch!=search)return;
                search.Focus();
                search.Select(start,length);
            };
        }
        if(editing && oldReview is {} prior && currentReview is {} fresh && prior.Season==fresh.Season){
            int start=prior.Editor.SelectionStart,length=prior.Editor.SelectionLength;
            double offset=prior.Editor.VerticalOffset;
            fresh.Editor.Loaded+=(_,_)=>{
                if(ending||currentReview?.Editor!=fresh.Editor || !IsActive)return;
                fresh.Editor.Focus();
                fresh.Editor.Select(start,length);
                fresh.Editor.ScrollToVerticalOffset(offset);
            };
        }

    }
    const double ClosedRail=62,OpenRail=166;
    static readonly DependencyProperty RailExtentProperty=DependencyProperty.Register(
        "RailExtent",typeof(double),typeof(Shell),new PropertyMetadata(OpenRail,
            (d,e)=>((Shell)d).PositionRail((double)e.NewValue)));
    double RailExtent=>(double)GetValue(RailExtentProperty);
    SoftBorder? railPanel;
    CheckBox? collapseOption;
    int railTransition;

    // The icon centres are identical in both layouts. Fade the labels only
    // while the full text fits, with one clock for the rail, page and search.
    void PositionRail(double width)
    {
        if(railPanel==null)return;
        railPanel.Width=width;
        pageHost.Margin=new(width+48,60,32,14);
        if(captionTools!=null)captionTools.Margin=new(width+44,14,0,0);
        double t=Math.Clamp((width-109)/(OpenRail-109),0,1);
        double opacity=t*t*(3-2*t);
        foreach(var (_,label,_) in railItems.Values){
            label.Opacity=opacity;
            label.Visibility=t==0?Visibility.Collapsed:Visibility.Visible;
        }
    }

    void SetRailCollapsed(bool collapsed)
    {
        if(pref.Collapsed==collapsed)return;
        pref.Collapsed=collapsed;
        if(collapseOption!=null)collapseOption.IsChecked=collapsed;
        SaveSoon();
        double from=RailExtent,to=railWidth;
        int transition=++railTransition;
        if(collapseButton!=null)AutomationProperties.SetName(collapseButton,to==ClosedRail?"展开导航":"收起导航");

        var originalPage=pageHost.Content;
        void Settle()
        {
            if(transition!=railTransition || ending)return;
            BeginAnimation(RailExtentProperty,null);
            // Recalculate fixed poster and episode columns just once. Keep
            // live settings, search results and the review editor untouched.
            if(pageHost.Content==originalPage && (detail!=null ? tab!="我的评价" :
                page is Library or "收藏" || (page=="首页"&&state.Seasons.Count>0)))Render(true);
        }

        if(!SystemParameters.ClientAreaAnimation||!IsVisible||Math.Abs(to-from)<.5){
            SetValue(RailExtentProperty,to);
            Settle();
            return;
        }
        double distance=Math.Abs(to-from)/(OpenRail-ClosedRail);
        var slide=new DoubleAnimation(from,to,TimeSpan.FromMilliseconds(215*Math.Sqrt(distance))){
            AccelerationRatio=.16,DecelerationRatio=.78,FillBehavior=FillBehavior.Stop
        };
        slide.Completed+=(_,_)=>Settle();
        BeginAnimation(RailExtentProperty,slide,HandoffBehavior.SnapshotAndReplace);
        SetValue(RailExtentProperty,to);
    }

    void RenderChrome()
    {
        // A resize or a UI zoom breakpoint can override a manual slide.
        if((double)GetAnimationBaseValue(RailExtentProperty)!=railWidth){
            railTransition++;
            BeginAnimation(RailExtentProperty,null);
            SetValue(RailExtentProperty,railWidth);
        }
        var railKey=(Dark,shortRail);
        if(railStyle!=railKey){
            var focused=railItems.FirstOrDefault(x=>x.Value.button.IsKeyboardFocused).Key;
            var focusMenu=collapseButton?.IsKeyboardFocused==true;
            railLayer.Children.Clear();railItems.Clear();selectedRail=null;
            DrawRail();railStyle=railKey;
            if(focused!=null)railItems[focused].button.Focus();
            else if(focusMenu)collapseButton?.Focus();
        }
        var selected=detail!=null?Library:page;
        if(selectedRail!=selected){
            void ChooseRail(string key,bool on){
                var (button,label,selection)=railItems[key];
                if(selectedRail==null||!IsVisible)selection.Opacity=on?1:0;
                else Fade(selection,on?1:0,on?125:105);
                button.Resources["Hover"]=on?B("Press"):B("Hover");
                Design.ApplyWeight(label,15,on);
            }
            if(selectedRail!=null)ChooseRail(selectedRail,false);
            ChooseRail(selected,true);selectedRail=selected;
        }
        var captionKey=(Dark,detail!=null,page!=Library&&page!="收藏"&&page!=GalleryRoute,pref.Private);
        if(captionStyle!=captionKey){
            captionLayer.Children.Clear();DrawCaption();captionStyle=captionKey;
        }
        if(collapseButton!=null)AutomationProperties.SetName(collapseButton,railWidth==ClosedRail?"展开导航":"收起导航");
        PositionRail(RailExtent);
    }
    void DrawRail()
    {
        var panel=new DockPanel{LastChildFill=false};
        var menu=Btn("",()=>SetRailCollapsed(!pref.Collapsed),"\uE700","plain");
        menu.HorizontalAlignment=HorizontalAlignment.Left;
        menu.Margin=new(5,shortRail?0:4,0,shortRail?4:20);
        collapseButton=menu;
        DockPanel.SetDock(menu,Dock.Top);panel.Children.Add(menu);
        for(int i=0;i<Pages.Length;i++){
            var name=Pages[i];
            var b=Btn("",()=>{if(detail!=null||page!=name)Navigate(name);},"","plain");
            AutomationProperties.SetName(b,name);
            var icon=Glyph(Icons[i],18);
            var label=Txt(name,15).Pad(14,0,0,0);
            b.Content=Row(icon,label);
            b.HorizontalContentAlignment=HorizontalAlignment.Left;
            b.Padding=new(14,0,0,0);b.MinHeight=b.Height=shortRail?34:40;
            b.Resources["ControlRadius"]=new CornerRadius(Design.Field);
            var cell=new Grid{Margin=new Thickness(0,shortRail?1:2,0,shortRail?1:2)};
            var selection=new SoftBorder{Background=B("Selected"),CornerRadius=new(Design.Field),Opacity=0,IsHitTestVisible=false};
            cell.Children.Add(selection);cell.Children.Add(b);
            railItems.Add(name,(b,label,selection));
            DockPanel.SetDock(cell,i==Pages.Length-1?Dock.Bottom:Dock.Top);panel.Children.Add(cell);
        }
        var rail=railPanel=new SoftBorder{Child=panel,Background=B("Rail"),CornerRadius=new(Design.Rail),Padding=new(8),
            Width=railWidth,HorizontalAlignment=HorizontalAlignment.Left,Margin=new(14,14,0,14)};
        WindowChrome.SetIsHitTestVisibleInChrome(rail,true);railLayer.Children.Add(rail);
    }
    TextBlock? maximizeIcon;
    void DrawCaption()
    {
        const string look="plain";
        var row=Row();
        if(detail!=null)row.Children.Add(Btn("",Back,"\uE72B",look,"返回"));
        else if(page!="番剧库"&&page!="收藏"&&page!=GalleryRoute)row.Children.Add(Btn("",QuickFind,"\uE721",look,"搜索   Ctrl+K"));
        if(pref.Private)row.Children.Add(Btn("隐私模式",()=>SetPrivacy(false),"","","退出隐私模式").Pad(8,0,0,0));
        captionTools=row;row.IsEnabled=!preparingChange;row.VerticalAlignment=VerticalAlignment.Top;row.HorizontalAlignment=HorizontalAlignment.Left;
        WindowChrome.SetIsHitTestVisibleInChrome(row,true);captionLayer.Children.Add(row);
        var buttons=Row();
        foreach(var (code,title,fn) in new (string,string,Action)[]{("\uE921","最小化",()=>WindowState=WindowState.Minimized),("\uE922","最大化或还原",()=>WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized),("\uE8BB","关闭",Close)}){
            var b=Btn("",fn,"",look,title);
            if(code=="\uE922"){
                maximizeIcon=Glyph(WindowState==WindowState.Maximized?"\uE923":code,12,"Text");
                b.Content=maximizeIcon;
            }else b.Content=Glyph(code,12,"Text");
            b.Width=40;b.MinHeight=b.Height=30;b.Padding=new(0);buttons.Children.Add(b);
        }
        var system=new SoftBorder{CornerRadius=new(14),Child=buttons,Padding=new(3),Margin=new(0,14,14,0),VerticalAlignment=VerticalAlignment.Top,HorizontalAlignment=HorizontalAlignment.Right};
        WindowChrome.SetIsHitTestVisibleInChrome(system,true);captionLayer.Children.Add(system);
    }
}
