using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using System.IO;

namespace AnimeDesk;
partial class PlayerWindow
{
 [DllImport("user32.dll")] static extern nint WindowFromPoint(System.Drawing.Point pt);
 [DllImport("user32.dll")] static extern nint GetAncestor(nint w,int flags);
 [DllImport("user32.dll",EntryPoint="GetWindow")] static extern nint WindowInOrder(nint window,uint command);
 [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd,out uint process);
 [DllImport("user32.dll")] static extern int GetWindowRgn(nint hwnd,nint region);
 [DllImport("gdi32.dll")] static extern nint CreateRectRgn(int left,int top,int right,int bottom);
 [DllImport("gdi32.dll")] static extern bool DeleteObject(nint obj);
 [DllImport("gdi32.dll")] static extern bool PtInRegion(nint region,int x,int y);
 void CheckShape(bool inset,string mode)
 {
    Check((_ui.Scene.Clip!=null)==inset,mode+" overlay corners");
    var hwnd=new WindowInteropHelper(this).Handle;
    Check(GetClientRect(hwnd,out var rect),mode+" client bounds");
    Check(GetWindowRect(new WindowInteropHelper(_ui).Handle,out var controls),mode+" overlay bounds");
    var origin=PointToScreen(new Point());
    var pad=inset?Math.Round(5*VisualTreeHelper.GetDpi(this).DpiScaleX):0;
    Check(controls.Left==origin.X+pad && controls.Top==origin.Y+pad &&
          controls.Right==origin.X+rect.Right-pad && controls.Bottom==origin.Y+rect.Bottom-pad,
          mode+" overlay follows client on all four sides");
    if(!inset){
        var monitor=new MonitorInfo{cbSize=Marshal.SizeOf<MonitorInfo>()};
        Check(GetMonitorInfo(MonitorFromWindow(hwnd,2),ref monitor),mode+" display bounds");
        var area=_full?monitor.Monitor:monitor.Work;
        Check(controls.Left==area.Left && controls.Top==area.Top &&
              controls.Right==area.Right && controls.Bottom==area.Bottom,mode+" visible edge to edge");
    }
    // DWM owns the outer edge. WPF can install a full rectangle without glass support.
    nint region=CreateRectRgn(0,0,1,1);
    Check(region!=0,mode+" region probe");
    try {
        var code=GetWindowRgn(hwnd,region);
        Check(code==0 || (code==2 && PtInRegion(region,0,0) && PtInRegion(region,rect.Right-1,rect.Bottom-1)),
              mode+" no second clipping region over system frame");
    }
    finally { DeleteObject(region); }
 }
 static void Log(string msg){Console.WriteLine(msg);File.AppendAllText("verify.txt",msg+"\n");}
 static void Check(bool condition,string msg){ if(!condition)throw new Exception(msg);Log("OK: "+msg); }
 void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
 void Snap(string name, double scale=1)
 {
    var bitmap=new RenderTargetBitmap((int)Math.Ceiling(_ui.ActualWidth*scale),(int)Math.Ceiling(_ui.ActualHeight*scale),96*scale,96*scale,PixelFormats.Pbgra32);
    bitmap.Render(_ui);
    if(scale==1)Log(name+" "+GlyphAudit.Check(_ui,name));
    var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
    using var fs=File.Create(name+".png");encoder.Save(fs);
 }
 static async Task WaitFor(Func<bool> cond,string msg)
 {
    for(int i=0;i<60&&!cond();i++)await Task.Delay(125);
    Check(cond(),msg);
 }
 async Task CheckControlZoom()
 {
    var original=Design.Zoom;
    var size=RenderSize;
    var subScale=Core.Number("sub-scale");
    Rect Bounds(FrameworkElement view)=>view.TransformToAncestor(_ui).TransformBounds(new Rect(view.RenderSize));
    try
    {
        Menu("字幕",true);
        foreach(var zoom in new[]{.8,1.5})
        {
            Design.Zoom=zoom;
            await Task.Delay(155);
            Check(RenderSize==size && Core.Number("sub-scale")==subScale,"zoom preserves video bounds and subtitle size");
            Check(Math.Abs(Bounds(_ui.PlayButton).Width-40*zoom)<2 &&
                  Math.Abs(_ui.Caption.RenderedScale-VisualTreeHelper.GetDpi(_ui).DpiScaleX*zoom)<.001,
                  $"control and glyph scale {zoom}");
            var target=Bounds(_ui.SubButton);
            var hit=_ui.InputHitTest(new Point(target.X+target.Width/2,target.Y+target.Height/2)) as DependencyObject;
            while(hit!=null && hit is not Button)hit=VisualTreeHelper.GetParent(hit);
            Check(hit==_ui.SubButton,"zoomed subtitle hit testing");
            Check(Bounds(_ui.Panel).Bottom<Bounds(_ui.Bar).Top,"zoomed menu clears control bar");
            Snap($"zoom-{zoom*100:0}");
        }
        Width=MinWidth;Height=MinHeight;
        await Task.Delay(180);
        Menu("播放设置",true);
        await Task.Delay(140);
        Snap("zoom-150-small");
        var panel=Bounds(_ui.Panel);
        Check(panel.Left>=0 && panel.Top>=0 && panel.Right<=_ui.ActualWidth+1 &&
              panel.Bottom<Bounds(_ui.Bar).Top && _ui.PanelScroll.ViewportHeight>=76 &&
              _ui.PanelScroll.ScrollableHeight>0,"smallest window enlarged menu fits and scrolls");
        Check(Bounds(_ui.PlayButton).Left>=0 && Bounds(_ui.FullButton).Right<=_ui.ActualWidth+1 &&
              Bounds(_ui.PlayButton).Bottom<=_ui.ActualHeight+1,"smallest window enlarged controls fit");
        ClosePanel();await Task.Delay(100);
        Check(_ui.Header.IsVisible && _ui.Seek.IsVisible && Bounds(_ui.CloseButton).Right<=_ui.ActualWidth+1,
              "window controls restored on menu close");
        Check(Math.Abs(_ui.Played.ActualWidth/_ui.Seek.ActualWidth-Position/_duration)<.02,
              "paused progress restored on menu close");
        Snap("zoom-150-small-bar");
    }
    finally
    {
        ClosePanel();
        Design.Zoom=original;Width=size.Width;Height=size.Height;
    }
    await Task.Delay(180);
 }
 async Task Exercise()
 {
    Directory.CreateDirectory("sidecars/Subs");
    var preferred=Path.GetFullPath("sidecars/Subs/01.CHS.ass");
    File.WriteAllText(preferred,"");
    File.WriteAllText("sidecars/Subs/02.CHS.ass","");
    var files=SubtitleFiles.For(Path.GetFullPath("sidecars/[组] 样片 [01][720p][10bit].mkv"),CancellationToken.None);
    Check(files.SequenceEqual(new[]{preferred}),"subtitle matching excludes 720p and 10bit");
    foreach(var name in new[]{"信笺故事 S02E01.chs.ass","信笺故事 S01E01.chs.ass","信笺故事 S02E01.5.chs.ass",
        "信笺故事 S02E01 - 02.chs.ass","另一部信笺故事 S02E01.chs.ass","01.chs.srt"})
        File.WriteAllText(Path.Combine("sidecars",name),"");
    var seasonFiles=SubtitleFiles.For(Path.GetFullPath("sidecars/[组] 信笺故事 S02E01 [1080p].mkv"),CancellationToken.None);
    Check(seasonFiles.Select(Path.GetFileName).SequenceEqual(new[]{"信笺故事 S02E01.chs.ass"}),"subtitle matching distinguishes seasons, decimal episodes, series and episode ranges");
    File.WriteAllText("sidecars/信笺故事 S02E01 [1080p].zh-cn.srt","");
    Check(SubtitleFiles.For(Path.GetFullPath("sidecars/信笺故事 S02E01 [1080p].mkv"),CancellationToken.None)
        .Select(Path.GetFileName).SequenceEqual(new[]{"信笺故事 S02E01 [1080p].zh-cn.srt"}),"exact language sidecar wins across directories");
    var cancel=new CancellationToken(true);
    Check(!SubtitleFiles.For(Path.GetFullPath("sidecars/信笺故事 S02E01 [1080p].mkv"),cancel).Any(),"cancelled scan returns no sidecars");
    var equalTracks=new List<MpvTrack>{new(1,"ja","","aac",""),new(2,"ja","","aac","")};
    Check(MpvTrack.Pick(equalTracks,equalTracks[1].Identity,true)?.Id==2,"same-language track preference");
    var movedAudio=new List<MpvTrack>{new(1,"ja","原声","aac",""),new(2,"ja","评论","aac","")};
    Check(MpvTrack.Pick(movedAudio,new MpvTrack(1,"ja","评论","aac","").Identity,true)?.Id==2,"named audio preference survives track reordering");
    var allSubs=new List<MpvTrack>{new(1,"chi","","ass","",true),new(2,"chi","","ass","")};
    Check(MpvTrack.Pick(allSubs,"",false)?.Id==2,"default subtitle favors the full track over forced signs");
    Directory.CreateDirectory("legacy");
    File.WriteAllText("legacy/player.json","{\"Seasons\":{\"samples\":{\"Subtitle\":\"off\"}}}");
    Check(PlayerPrefs.Read("legacy").Seasons["samples"] is {SubtitleHidden:true,Subtitle:""},"legacy subtitle-off preference survives update");
    Check(ReadableKey(PlayerPrefs.DefaultKeys()["提高倍速"])=="]","shortcut display");
    var count=0; var flush=0; var end=0; string? path=null;
    Progress+=p=>{count++;if(p.Flush)flush++;if(p.Ended)end++;Log($"sample item={p.Item.Id} {p.Item.Title} pos={p.Position:F2}/{p.Duration:F2} real={p.Elapsed:F2} range={p.From:F2}..{p.To:F2} flush={p.Flush} end={p.Ended}");};
    Captured+=p=>path=p.Path;
    await WaitFor(()=>_loaded&&Core.Number("time-pos")>.5,"window playing");
    CheckShape(true,"normal");
    Log($"actor={Core.Get("current-tracks/audio/lang")} sub={Core.Get("current-tracks/sub/lang")} decoder={Core.Get("hwdec-current")} width={_ui.ActualWidth} state={WindowState}");
    Check(Core.Get("current-tracks/audio/lang")=="jpn","jpn");
    Check(Core.Get("current-tracks/sub/lang")=="chi" && Core.Flag("sub-visibility"),"zh");
    var pt=_ui.SubButton.PointToScreen(new Point(20,20));
    // Check native order even when the test point is covered. Never move
    // the mouse, change focus, or deliver input outside the private player.
    nint host=new WindowInteropHelper(this).Handle, controls=new WindowInteropHelper(_ui).Handle;
    var above=new HashSet<nint>();
    for(nint w=WindowInOrder(host,3 /* GW_HWNDPREV */);w!=0 && above.Add(w) && w!=controls;w=WindowInOrder(w,3)){}
    Check(above.Contains(controls),"native control layer above player");
    // Preserve negative screen coordinates on monitors left of the primary.
    var target=GetAncestor(WindowFromPoint(new((int)pt.X,(int)pt.Y)),2);
    GetWindowThreadProcessId(target,out uint owner);
    if(owner!=Environment.ProcessId && !Topmost && !_ui.Topmost){
        const uint noMoveSizeOrFocus=0x13;
        try{
            SetWindowPos(host,-1,0,0,0,0,noMoveSizeOrFocus);
            SetWindowPos(controls,-1,0,0,0,0,noMoveSizeOrFocus);
            await Task.Delay(120);
            pt=_ui.SubButton.PointToScreen(new Point(20,20));
            target=GetAncestor(WindowFromPoint(new((int)pt.X,(int)pt.Y)),2);
            GetWindowThreadProcessId(target,out owner);
            if(owner==Environment.ProcessId)Log("Native hit checked with isolated player pair");
        }finally{
            SetWindowPos(host,-2,0,0,0,0,noMoveSizeOrFocus);
            SetWindowPos(controls,-2,0,0,0,0,noMoveSizeOrFocus);
        }
    }
    if(owner==Environment.ProcessId)Check(target==controls,"native overlay above video");
    else Log("OS-level hit check skipped while another application is foreground");
    var hit=_ui.InputHitTest(_ui.PointFromScreen(pt)) as DependencyObject;
    while(hit!=null && hit is not Button) hit=VisualTreeHelper.GetParent(hit);
    Check(hit==_ui.SubButton,"subtitle button receives pointer");
    TogglePause();Check(Core.Flag("pause"),"pause");
    using(var preview = new SeekPreview(Current.Path,(s,img)=>Dispatcher.InvokeAsync(()=>_ui.Frame.Source=img)))
    {
        preview.At(2);
        await WaitFor(()=>_ui.Frame.Source!=null,"preview frame");
    }
    Jump(7.25);
    await Task.Delay(520);
    Check(Math.Abs(Core.Number("time-pos")-7.25)<.10,"seek");
    Click(_ui.SubButton);await Task.Delay(250);Snap("overlay");
    Snap("overlay150",1.5);
    var first=_ui.Options.Children.OfType<Button>().First();
    var textEdge=(Border)VisualTreeHelper.GetChild(VisualTreeHelper.GetChild(first,0),0);
    var playEdge=(Border)VisualTreeHelper.GetChild(VisualTreeHelper.GetChild(_ui.PlayButton,0),0);
    Check(textEdge is SoftBorder && textEdge.CornerRadius.TopLeft==Design.Standard && textEdge.CornerRadius.TopLeft*2<first.ActualHeight,"continuous menu corners");
    Check(playEdge is SoftBorder && playEdge.CornerRadius.TopLeft==Design.Action && playEdge.ActualHeight==playEdge.ActualWidth,"continuous play control");
    Check(TextElement.GetFontFamily(_ui.Caption)==Design.Font && _ui.SubButton.FontFamily==Design.Font &&
        TextElement.GetFontFamily(_ui.Elapsed)==Design.Font,"shared text font");
    Check(_ui.PlayButton.FontFamily==Design.Icons,"system symbol font");
    var actual=new Typeface(_ui.SubButton.FontFamily,FontStyles.Normal,Design.Regular,FontStretches.Normal);
    var run=new System.Windows.Media.FormattedText("字幕",System.Globalization.CultureInfo.GetCultureInfo("zh-CN"),FlowDirection.LeftToRight,actual,14,Brushes.White,1);
    Check(run.Width>25,"font includes Chinese text");
    Click(first);await Task.Delay(100);Check(!Core.Flag("sub-visibility"),"disable subtitle");
    ToggleSub();
    Check(Core.Flag("sub-visibility"),"enable subtitle");
    AddSubtitle(Path.Combine(Path.GetDirectoryName(Current.Path)!,"外部 字幕.srt"));
    await Task.Delay(500);
    Check(Core.Get("sub-text").Contains("外挂字幕") || Core.Get("sub-text").Contains("外掛字幕"),"external subtitles");
    Capture(false);Check(path!=null&&File.Exists(path),"screenshot");
    Menu("字幕",true);await Task.Delay(100);Snap("external-subtitle");
    foreach(var (title,name) in new[]{("音量","volume"),("音轨","audio"),("选集","episodes"),("字幕同步","sync"),
                                      ("大小与位置","size"),("操作偏好","options"),("截图选项","capture")}){
        Menu(title,true);await Task.Delay(95);Snap(name);
        Check(_ui.Panel.IsVisible&&_ui.Panel.TranslatePoint(new Point(),_ui).Y>=60,"menu layout "+title);
    }
    Menu("倍速");await Task.Delay(200);Snap("speed");
    var slider=_ui.Options.Children.OfType<DockPanel>().SelectMany(p=>p.Children.OfType<Slider>()).Single();
    var tr=(System.Windows.Controls.Primitives.Track)slider.Template.FindName("PART_Track",slider);
    Check(tr.ActualWidth>0 && tr.Minimum==slider.Minimum && tr.Maximum==slider.Maximum && tr.Value==slider.Value,"slider track");
    slider.Value=1.25;
    Check(Math.Abs(_speed-1.25)<.01,"speed slider");
    Menu("键盘快捷键");await Task.Delay(120);Snap("keys");
    Check(_ui.Panel.TranslatePoint(new Point(),_ui).Y>=60,"menu clears window controls");
    Check(_ui.PanelScroll.ScrollableHeight>0,"long menu overflows");
    _ui.PanelScroll.ScrollToBottom();await Task.Delay(120);
    Check(_ui.PanelScroll.VerticalOffset>0,"long menu scrolls");
    ClosePanel();
    await CheckControlZoom();
    SetSpeed(1.5);TogglePause();await Task.Delay(650);
    Click(_ui.AudioButton);await Task.Delay(100);
    Click(_ui.Options.Children.OfType<Button>().First());
    await Task.Delay(300);Check(Core.Get("current-tracks/audio/lang")=="chi","switch audio");
    OpenSettings();await Task.Delay(160);Snap("settings");
    var requested=false;
    MiniRequested+=()=>requested=true;
    Click(_ui.MiniButton);
    Check(requested && _ui.MiniButton.IsVisible,"separate silent mini player entry");
    var monitor=new MonitorInfo{cbSize=Marshal.SizeOf<MonitorInfo>()};
    var probeHwnd=new WindowInteropHelper(this).Handle;
    Check(GetMonitorInfo(MonitorFromWindow(probeHwnd,2),ref monitor),"player monitor");
    Fullscreen();await Task.Delay(320);
    Check(_full&&GetClientRect(probeHwnd,out var bounds)&&bounds.Right==monitor.Monitor.Right-monitor.Monitor.Left&&
        bounds.Bottom==monitor.Monitor.Bottom-monitor.Monitor.Top,"fullscreen on current monitor");
    CheckShape(false,"fullscreen");Fullscreen();
    WindowState=WindowState.Maximized;await Task.Delay(200);CheckShape(false,"maximized");
    Fullscreen();await Task.Delay(250);CheckShape(false,"fullscreen from maximized");
    Fullscreen();await Task.Delay(250);CheckShape(false,"return to maximized");
    WindowState=WindowState.Normal;await Task.Delay(200);CheckShape(true,"restored");
    WindowState=WindowState.Minimized;await Task.Delay(200);Check(Core.Flag("pause"),"minimize pauses");WindowState=WindowState.Normal;
    Jump(13.5);await Task.Delay(400);TogglePause();
    await WaitFor(()=>_index==1&&_loaded,"automatic next");
    await Task.Delay(1200);
    Log($"decoder={Core.Get("hwdec-current")} resolution={Core.Get("width")}");
    Check(Core.Get("width")=="3840","4k hevc");
    Click(_ui.NextButton);await WaitFor(()=>_loaded && Core.Number("time-pos")>.6,"av1");
    Log($"decoder={Core.Get("hwdec-current")} resolution={Core.Get("width")}");
    Click(_ui.NextButton);await WaitFor(()=>_loaded && Core.Number("time-pos")>.6,"hi10p");
    Log($"decoder={Core.Get("hwdec-current")} resolution={Core.Get("width")}");
    Check(end==1 && count>0 && flush>0,"progress notifications");
    await WaitFor(()=>_ended,"end with keep-open");
    Check(end==2,"one natural end event per completed item");
    await Stress();
 }
 async Task Stress()
 {
    var progress=new List<PlayerProgress>();
    Progress+=progress.Add;
    Play(0);
    await WaitFor(()=>_loaded && Core.Number("time-pos")>.5,"stress initial item");
    _dragSeek=true;
    Log($"stress seek capture={_ui.Seek.CaptureMouse()}");
    _ui.Preview.Visibility=Visibility.Visible;
    var oldEntry=_events.Requested;
    for(int i=0;i<20;i++)
    {
        // The duplicate item shares a path with the first item. The missing
        // item can also leave a late END_FILE error while the duplicate opens.
        Play(i%2==0?5:4,2);
        await Task.Delay(24);
    }
    Check(!_ui.Seek.IsMouseCaptured && !_dragSeek && _ui.Preview.Visibility==Visibility.Collapsed,"episode change clears seek capture and preview");
    await WaitFor(()=>_loaded && _index==4 && _events.Active==_events.Requested && Core.Number("time-pos")>=2,"rapid replacement ends on the latest same-path item");
    Check(_events.Requested!=oldEntry && _ui.Notice.Text.Contains("无法播放")==false,"late missing-file error did not replace active item");
    TogglePause();
    for(int i=0;i<12;i++) Jump(i%2==0?11:3.25);
    await WaitFor(()=>_seekTarget is null && Math.Abs(Core.Number("time-pos")-3.25)<.1,"rapid paused seeks settle on last target");
    Check(progress.All(p=>p.Elapsed<4 && p.To-p.From<4),"seek jumps never enter watched coverage");
    var session=_session;
    Play(5);
    await WaitFor(()=>!_opening&&!_loaded,"missing file reports failure");
    Check(_ui.Elapsed.Text=="无法播放" && progress.Last().Item.Id=="4" && progress.Last().SessionId==session &&
        progress.Last().Flush && Math.Abs(progress.Last().Position-3.25)<.1,"failed transition flushed the previous episode and session");
    Snap("missing");
    TogglePause();
    await WaitFor(()=>!_opening&&!_loaded,"missing file retries without hanging");
    Play(6);
    await WaitFor(()=>!_opening&&!_loaded,"unrecognized file reports failure");
    Check(!progress.Any(p=>p.Item.Id is "5" or "6"),"failed files never receive progress");
    Play(7);
    await WaitFor(()=>_loaded && Core.Number("time-pos")>1.4,"audio-only media plays");
    Check(!_recovery && Core.Get("vid")=="no","audio-only media does not trigger video recovery");
    Play(0,2);
    await WaitFor(()=>_loaded && Core.Number("time-pos")>2,"valid video opens after errors");
    TogglePause();
    Jump(4);
    await WaitFor(()=>_seekTarget is null,"close on paused seek");
 }
 static string AudioFixture()
 {
    string path=Path.GetFullPath("silent-audio.wav");
    const int sampleRate=8000, bytes=sampleRate*2*5;
    using var writer=new BinaryWriter(File.Create(path));
    writer.Write("RIFF"u8); writer.Write(36+bytes); writer.Write("WAVEfmt "u8); writer.Write(16);
    writer.Write((short)1); writer.Write((short)1); writer.Write(sampleRate); writer.Write(sampleRate*2);
    writer.Write((short)2); writer.Write((short)16); writer.Write("data"u8); writer.Write(bytes);
    writer.Write(new byte[bytes]);
    return path;
 }
 [STAThread] public static void Main(string[] argv)
 {
    if(argv is ["--subtitles"]){ Environment.ExitCode=SubtitleChecks.Run();return; }
    var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
    if(argv.Length==4 && argv[0] is "--av" or "--av-device")
    {
        Environment.ExitCode=RunAv(app,argv[1],argv[2],int.Parse(argv[3]),argv[0]=="--av-device");
        return;
    }
    if(argv.Length==3 && argv[0]=="--capture")
    {
        Environment.ExitCode=RunCapture(app,argv[1],argv[2]);
        return;
    }
    if(argv.Length==3 && argv[0]=="--long")
    {
        Environment.ExitCode=RunLong(app,argv[1],argv[2]);
        return;
    }
    if(argv.Length is <1 or >2 || !Directory.Exists(argv[0])) {Console.Error.WriteLine("Pass the folder produced by samples.ps1 and optionally an evidence parent directory.");Environment.ExitCode=2;return;}
    var root=Path.GetFullPath(argv[0]);
    var evidence=Directory.CreateDirectory(Path.Combine(argv.Length==2?Path.GetFullPath(argv[1]):Path.GetTempPath(),"AnimeDesk-Probe-"+Guid.NewGuid().ToString("N")));
    Directory.SetCurrentDirectory(evidence.FullName);
    Console.WriteLine(evidence.FullName);
    var corrupt=Path.GetFullPath("corrupt.mkv");
    File.WriteAllText(corrupt,"not media");
    var items=new[]{"片源 测试 01.mkv","hevc10-4k.mkv","av1-main10.mp4","hi10p.mkv","片源 测试 01.mkv",
        Path.GetFullPath("missing.mkv"),corrupt,AudioFixture()}
        .Select((f,i)=>new PlayerItem(i.ToString(),Path.Combine(root,f),Path.GetFileName(f),"第 "+(i+1)+" 集",0,i==0)).ToArray();
    var w=new PlayerWindow(new PlayerRequest(items,0,Path.GetFullPath("pr"+Guid.NewGuid()),Path.GetFullPath("captures"),Silent:true));
    static void PositionProbe(Window target)
    {
        target.WindowStartupLocation=WindowStartupLocation.Manual;
        target.Left=SystemParameters.VirtualScreenLeft+30;
        target.Top=SystemParameters.VirtualScreenTop+30;
    }
    PositionProbe(w);
    PlayerProgress? finalProgress=null;
    w.Progress+=data=>finalProgress=data;
    w.Loaded+=async (_,_)=>{int result=0;
        try{await w.Exercise();}catch(Exception e){Log("FAIL "+e);result=1;}
        finally { w.Close(); await w.ClosedTask; Log("closed"); }
        if(result==0)
        {
            var privacy=new PlayerWindow(new PlayerRequest(items,0,Path.GetFullPath("privacy"),Path.GetFullPath("captures"),Private:true,StartSeconds:4,Silent:true));
            PositionProbe(privacy);
            int reports=0;
            privacy.Progress+=_=>reports++;
            try {
                Check(finalProgress is {Flush:true,Item.Id:"0"} && Math.Abs(finalProgress.Position-4)<.1,
                    "closing after a paused seek flushes settled progress");
                privacy.Show();
                await WaitFor(()=>privacy._loaded && privacy.Core.Number("time-pos")>=4,"resume with override");
                await Task.Delay(1500);
                privacy.TogglePause();
                privacy.Close();
                await privacy.ClosedTask;
                Check(reports==0&&!File.Exists(Path.GetFullPath("privacy/player.json")),"private session no progress/preferences");
            }catch(Exception ex){ Log("FAIL "+ex); result=1; }
        }
        app.Shutdown(result);
    };
    Environment.ExitCode=app.Run(w);
 }
}
