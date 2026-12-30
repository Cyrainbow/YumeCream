using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AnimeDesk;

partial class PlayerWindow
{
    static int RunCapture(Application app,string source,string output)
    {
        var media=Path.GetFullPath(source);
        var root=Directory.CreateDirectory(Path.Combine(Path.GetFullPath(output),"capture-"+Guid.NewGuid().ToString("N")));
        Directory.SetCurrentDirectory(root.FullName);
        var video=Path.Combine(media,"frame-check.mkv");
        var items=new[]{new PlayerItem("1",video,"逐帧测试","第 1 集",0,true),new PlayerItem("2",video,"逐帧测试","第 2 集")};
        var player=new PlayerWindow(new(items,0,Path.GetFullPath("profile"),Path.GetFullPath("shots"),Silent:true));
        player.WindowStartupLocation=WindowStartupLocation.Manual;
        player.Left=SystemParameters.VirtualScreenLeft+30;
        player.Top=SystemParameters.VirtualScreenTop+30;
        player.Loaded+=async (_,_)=>{
            int result=0;
            try{
                await player.CheckCaptures(media);
                if(!player._closed)player.Close();
                Check(!PlayerPrefs.Read("profile").ScreenshotSubs,"one-time choices did not change the saved default");
                await CheckPrivateCapture(items);
                await CheckHoverFrames(video);
                await CheckIncompleteVideo(video);
                await CheckWindowReopen(video);
                Log("PASS CAPTURE");
            }
            catch(Exception ex){Log("FAIL "+ex);result=1;}
            finally{if(!player._closed)player.Close();await player.ClosedTask;app.Shutdown(result);}
        };
        return app.Run(player);
    }

    static async Task CheckHoverFrames(string video)
    {
        var answers=new Dictionary<int,TaskCompletionSource<BitmapImage>>();
        foreach(int second in new[]{1,3})answers[second]=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var preview=new SeekPreview(video,(second,img)=>answers[second].TrySetResult(img));
        try{
            foreach(var (second,result) in answers){
                preview.At(second);
                var image=await result.Task.WaitAsync(TimeSpan.FromSeconds(8));
                // Read the actual frame number from the same blocks as CheckPng.
                var pixels=new byte[image.PixelWidth*image.PixelHeight];
                new FormatConvertedBitmap(image,PixelFormats.Gray8,null,0).CopyPixels(pixels,image.PixelWidth,0);
                int frame=0;
                for(int bit=0;bit<8;bit++)
                    if(pixels[(188*image.PixelHeight/1080)*image.PixelWidth+(166+bit*100)*image.PixelWidth/1920]>155)
                        frame|=1<<bit;
                Check(frame==second*24,$"hover at {second}s shows frame {frame}, not the preceding keyframe");
            }
        }finally{await preview.DisposeAsync();}
    }

    static async Task CheckIncompleteVideo(string video)
    {
        var bad=Path.GetFullPath("incomplete.mkv");
        File.Copy(video,bad);
        using(var output=File.OpenWrite(bad))output.SetLength(output.Length/2);
        var queue=new[]{new PlayerItem("cut",bad,"片尾测试","1",0,true),new PlayerItem("full",video,"片尾测试","2")};
        var player=new PlayerWindow(new(queue,0,Path.GetFullPath("fault-profile"),Path.GetFullPath("shots"),Silent:true));
        var ended=false;
        player.Progress+=sample=>ended|=sample.Ended;
        try{
            player.Show();
            await WaitFor(()=>player._loaded&&player.Core.Flag("eof-reached")&&player._paused,"incomplete video stopped early");
            Check(!ended&&!player._ended&&player._index==0&&player.Position<player._duration-.7,
                "premature EOF cannot complete or advance an episode");
            Check(player._ui.Toast.IsVisible&&player._ui.Notice.Text.Contains("提前结束"),"explain premature EOF");
            player._ui.Toast.Visibility=Visibility.Collapsed;
            player.TogglePause();
            Check(player._ui.Toast.IsVisible&&player._ui.Notice.Text.Contains("提前结束")&&player.Core.Flag("pause"),
                "explicit retry repeats the warning and keeps a readable seek range");
            player.Jump(.25);
            await WaitFor(()=>player._seekTarget==null&&player.Position<1&&!player.Core.Flag("eof-reached"),"return from damaged tail");
            player.TogglePause();
            await WaitFor(()=>player.Position>1&&!player._paused,"readable part still plays");
        }finally{player.Close();await player.ClosedTask;}
    }

    static async Task CheckWindowReopen(string video)
    {
        var displays=new List<MonitorRect>();
        EnumDisplayMonitors(0,0,(handle,_,_,_)=>{
            var info=new MonitorInfo{cbSize=System.Runtime.InteropServices.Marshal.SizeOf<MonitorInfo>()};
            if(GetMonitorInfo(handle,ref info))displays.Add(info.Work);
            return true;
        },0);
        Check(displays.Count>0,"desktop has an active monitor");
        foreach(var area in displays){
            var profile=Path.GetFullPath($"bounds-{area.Left}-{area.Top}");
            var request=new PlayerRequest([new PlayerItem("1",video,"定位","1")],0,profile,Path.GetFullPath("shots"),Silent:true,Hold:true);
            new PlayerPrefs{Width=520,Height=310}.Save(profile);
            var x=area.Left+55;
            var y=area.Top+60;
            for(int cycle=0;cycle<3;cycle++){
                var player=new PlayerWindow(request);
                try{
                    if(cycle==1){
                        // Deterministically simulate WPF placing the HWND using
                        // the initial monitor's scale before Loaded.
                        player.SourceInitialized+=(_,_)=>SetWindowPos(new System.Windows.Interop.WindowInteropHelper(player).Handle,
                            0,x+97,y+31,0,0,0x15);
                    }
                    player.Show();
                    var handle=new System.Windows.Interop.WindowInteropHelper(player).Handle;
                    if(cycle==0)SetWindowPos(handle,0,x,y,0,0,0x15);
                    await WaitFor(()=>player._loaded,"window placement fixture ready");
                    await Task.Delay(180);
                    Check(GetWindowRect(handle,out var rect)&&rect.Left==x&&rect.Top==y,
                        $"physical position survives reopen {cycle}, scale {VisualTreeHelper.GetDpi(player).DpiScaleX}");
                }finally{player.Close();await player.ClosedTask;}
            }
        }
    }

    static async Task CheckPrivateCapture(PlayerItem[] items)
    {
        var folder=Path.GetFullPath("private-shots");
        var profile=Path.GetFullPath("private-profile");
        var player=new PlayerWindow(new(items,0,profile,folder,Private:true,Silent:true)){
            WindowStartupLocation=WindowStartupLocation.Manual,
            Left=SystemParameters.VirtualScreenLeft+30,Top=SystemParameters.VirtualScreenTop+30
        };
        var shots=new List<PlayerCapture>();
        int progress=0;
        player.Captured+=shots.Add;
        player.Progress+=_=>progress++;
        try{
            player.Show();
            await WaitFor(()=>player._loaded&&player.Position>.15,"private fixture ready");
            player.TogglePause();
            async Task Answer(string caption)
            {
                // The modal dialog pumps the owning dispatcher. Only interact
                // with a confirmation owned by this isolated playback overlay.
                var answer=player.Dispatcher.InvokeAsync(()=>{
                    var dialog=player._ui.OwnedWindows.OfType<Window>().Single(w=>w.Title=="隐私播放");
                    try{
                        static IEnumerable<Button> Actions(DependencyObject node)
                        {
                            if(node is Button button){yield return button;yield break;}
                            for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                                foreach(var action in Actions(VisualTreeHelper.GetChild(node,i)))yield return action;
                        }
                        player.Click(Actions(dialog).Single(b=>AutomationProperties.GetName(b)==caption));
                    }finally{if(dialog.IsVisible)dialog.Close();}
                },System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                player.Click(player._ui.CaptureButton);
                await answer;
            }
            await Answer("取消");
            Check(shots.Count==0&&!Directory.Exists(folder),"private cancel writes neither image nor registration");
            await Answer("确认");
            await WaitFor(()=>player._ui.CaptureThumb.IsVisible,"private save explicitly confirmed");
            Check(shots is [{Subtitles:false}]&&File.Exists(shots[0].Path),"one confirmed private original");
            await WaitFor(()=>player._ui.CaptureThumb.Visibility==Visibility.Collapsed &&
                player._ui.ThumbImage.Source==null,"thumbnail expires and releases bitmap");
        }finally{player.Close();await player.ClosedTask;}
        Check(progress==0&&!File.Exists(Path.Combine(profile,"player.json")),"private capture emits no progress or preferences");
    }

    // Compare real decoded PNGs. This fixture has eight frame-number blocks,
    // 20 one-pixel calibration lines and a blank lower half for the subtitles.
    static byte[] CheckPng(PlayerCapture capture,int expected,bool subtitles,int minY=900,int maxY=1079)
    {
        using var file=File.OpenRead(capture.Path);
        var frame=new PngBitmapDecoder(file,BitmapCreateOptions.None,BitmapCacheOption.OnLoad).Frames[0];
        Check(frame.PixelWidth==1920 && frame.PixelHeight==1080,"source resolution 1920 × 1080");
        var pixels=new byte[1920*1080];
        new FormatConvertedBitmap(frame,PixelFormats.Gray8,null,0).CopyPixels(pixels,1920,0);
        int number=0;
        for(int bit=0;bit<8;bit++)
            if(pixels[188*1920+166+bit*100]>155)number|=1<<bit;
        Check(number==expected && capture.Item.Id=="1" && Math.Abs(capture.Position-number/24d)<.021,
            $"embedded frame {number} at {capture.Position:F4}s, expected {expected}");
        Check(Enumerable.Range(0,20).All(i=>pixels[188*1920+1344+2*i]-pixels[188*1920+1345+2*i]>125),
            "distinct one-pixel lines at original resolution");
        int count=0,first=1080,last=0;
        for(int i=600*1920;i<pixels.Length;i++)
        {
            if(pixels[i]<150)continue;
            count++;first=Math.Min(first,i/1920);last=i/1920;
        }
        Check(capture.Subtitles==subtitles && (subtitles?count>500&&first>=minY&&last<=maxY:count==0),
            $"subtitle flag={capture.Subtitles}, bright pixels={count}, rows={first}..{last}");
        return pixels;
    }

    async Task CheckCaptures(string source)
    {
        Directory.CreateDirectory("legacy");
        File.WriteAllText("legacy/player.json","{\"Volume\":62,\"ScreenshotSubs\":true,\"Keys\":{\"截图\":\"F8\"}}");
        var old=PlayerPrefs.Read("legacy");
        Check(!old.ScreenshotSubs && old.Volume==62 && old.Keys["截图"]=="F8","legacy defaults migrated without losing volume or shortcut");
        old.ScreenshotSubs=true;
        old.Save("legacy");
        Check(PlayerPrefs.Read("legacy").ScreenshotSubs,"explicit new subtitle preference persists");
        Check(!_prefs.ScreenshotSubs&&!_prefs.AlwaysShowCapture&&_prefs.Keys["截图"]=="Ctrl+S","clean, unobtrusive defaults");
        var shots=new List<PlayerCapture>();
        Captured+=shots.Add;
        Button Option(string name)=>_ui.Options.Children.OfType<Button>()
            .Single(b=>AutomationProperties.GetName(b)==name);
        void CheckHit(Button button)
        {
            var r=button.TransformToAncestor(_ui).TransformBounds(new Rect(button.RenderSize));
            var hit=_ui.InputHitTest(new Point(r.X+r.Width/2,r.Y+r.Height/2)) as DependencyObject;
            while(hit!=null && hit is not Button)hit=VisualTreeHelper.GetParent(hit);
            Check(button.IsVisible && button.IsEnabled && hit==button && r.Left>=0 && r.Top>=0 &&
                  r.Right<=_ui.ActualWidth && r.Bottom<=_ui.ActualHeight,
                  $"visible and clickable {button.Name} {AutomationProperties.GetName(button)}");
        }
        async Task<PlayerCapture[]> Save(Action action,int count)
        {
            var before=shots.Count;
            action();
            await WaitFor(()=>shots.Count>=before+count,"capture events received");
            var saved=shots.Skip(before).ToArray();
            Check(saved.Length==count && saved.All(c=>File.Exists(c.Path)) &&
                  shots.Select(c=>c.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()==shots.Count,
                  "durable separate files without name collisions");
            return saved;
        }
        await WaitFor(()=>_loaded&&Position>.25,"fixture playing");
        Width=1110;Height=660;ShowControls();
        await Task.Delay(220);
        Log($"overlay {_ui.ActualWidth} × {_ui.ActualHeight}, decoder {Core.Get("hwdec-current")}");
        Snap("capture-playing");
        var controls=new[]{_ui.PrevFrameButton,_ui.NextFrameButton,_ui.CaptureButton,_ui.CaptureOptionsButton};
        Check(controls.All(b=>!b.IsVisible),"capture controls hidden during ordinary playback");
        TogglePause();
        Jump(2);
        await WaitFor(()=>_seekTarget==null && Core.Flag("pause") && Math.Abs(Position-2)<.005,"paused on frame 48");
        ShowControls();
        await Task.Delay(220);
        Snap("capture-paused");
        foreach(var b in controls)CheckHit(b);
        Check(Tracks(false).Count==0,"fixture initially has no subtitle track");
        Click(_ui.CaptureOptionsButton);
        await Task.Delay(160);
        Snap("capture-no-subtitle");
        Check(!CanCaptureSubtitles && !Option("带字幕").IsEnabled && !Option("两种都保存").IsEnabled &&
              Option("无字幕").IsEnabled,"subtitle choices disabled on video without tracks");
        Press(Key.Escape);
        var subtitle=Path.GetFullPath("reload.srt");
        var original=File.ReadAllText(Path.Combine(source,"字幕 样例.srt"));
        File.WriteAllText(subtitle,original);
        var stamp=File.GetLastWriteTimeUtc(subtitle);
        AddSubtitle(subtitle);
        await WaitFor(()=>Core.Get("sub-text").Contains("SRT") && Core.Flag("sub-visibility"),"external SRT selected");
        File.WriteAllText(subtitle,original.Replace("SRT","NEW"));
        File.SetLastWriteTimeUtc(subtitle,stamp);
        AddSubtitle(subtitle);
        await WaitFor(()=>Core.Get("sub-text").Contains("NEW"),"same-size same-time manual subtitle refresh");
        File.Delete(subtitle);
        AddSubtitle(subtitle);
        Check(_ui.Notice.Text.Contains("无法读取")&&Core.Get("sub-text").Contains("NEW"),
            "failed manual reload leaves the last working subtitle selected");
        File.WriteAllText(subtitle,original);
        AddSubtitle(subtitle);
        await WaitFor(()=>Core.Get("sub-text").Contains("SRT"),"subtitle refresh can be retried");
        Check(Tracks(false).Count==1&&Core.Flag("pause")&&Math.Abs(Position-2)<.005,
            "reload keeps a single track without seeking or resuming");
        ShowControls();
        await Task.Delay(160);
        var clean=(await Save(()=>Click(_ui.CaptureButton),1)).Single();
        var cleanPixels=CheckPng(clean,48,false);
        await WaitFor(()=>_ui.CaptureThumb.IsVisible,"saved thumbnail appeared");
        await Task.Delay(280);
        Snap("capture-thumbnail");
        CheckHit(_ui.CaptureThumb);
        Check(Core.Flag("pause")&&Core.Flag("sub-visibility"),"default capture preserved pause and visible subtitles");
        void SamePicture(byte[] other)
        {
            int mismatch=0;
            for(int i=0;i<1920*600;i++)if(Math.Abs(cleanPixels[i]-other[i])>4)mismatch++;
            Check(mismatch==0,$"same picture outside subtitle region, {mismatch} unexpected pixels");
        }
        var watchingY=Core.Number("sub-pos");
        Click(_ui.CaptureOptionsButton);
        await Task.Delay(180);
        Snap("capture-options");
        Check(_menu=="截取画面" && _ui.Panel.IsVisible && !_ui.CaptureThumb.IsVisible,"screenshot options opened");
        foreach(var name in new[]{"无字幕","带字幕","两种都保存","复制到剪贴板","打开截图文件夹"})CheckHit(Option(name));
        var pair=await Save(()=>Click(Option("两种都保存")),2);
        SamePicture(CheckPng(pair[0],48,false));
        SamePicture(CheckPng(pair[1],48,true));
        Check(watchingY<100 && Core.Number("sub-pos")==watchingY && pair[0].Position==pair[1].Position,
            "screen-only subtitle lift restored, exact same timestamp for pair");
        await WaitFor(()=>_ui.CaptureThumb.IsVisible && _ui.ThumbLabel.Text.Contains('2'),"one thumbnail for both screenshots");
        PlayerCapture? favorite=null;
        ToggleCaptureFavorite=shot=>{favorite=shot;return true;};
        Click(_ui.CaptureThumb);
        await Task.Delay(250);
        Snap("capture-preview");
        string active=Core.Get("sid"),preferred=_track.Subtitle;
        AddSubtitle(Path.Combine(source,"字幕 样例.ass"));
        Check(Tracks(false).Count==1&&Core.Get("sid")==active&&_track.Subtitle==preferred,
            "a late subtitle choice cannot change the selected track during preview");
        foreach(var b in new[]{_ui.ShotVariant,_ui.ShotFavorite,_ui.ShotSave,_ui.ShotCopy,_ui.ShotClose})CheckHit(b);
        Check(_ui.ShotViewer.IsVisible && _ui.ShotImage.Source is BitmapSource{PixelWidth:1920,PixelHeight:1080} &&
              _ui.ShotVariant.Content.ToString()=="看字幕版","preview opens full original image first");
        Click(_ui.ShotVariant);
        await Task.Delay(100);
        Check(_ui.ShotVariant.Content.ToString()=="看原画","captioned variant offers original");
        Snap("capture-preview-subtitles");
        Click(_ui.ShotFavorite);
        Check(favorite==pair[1] && _ui.ShotFavorite.Content.ToString()=="已收藏","favorite callback targets captioned variant");
        Press(Key.Left);
        Check(_ui.ShotFavorite.Content.ToString()=="收藏","independent favorite state on clean variant");
        Press(Key.Right);
        Check(_ui.ShotFavorite.Content.ToString()=="已收藏","favorite persists when switching back");
        Press(Key.Escape);
        Check(!_ui.ShotViewer.IsVisible && _ui.ShotImage.Source==null && _ui.Bar.IsEnabled && Core.Flag("pause"),
            "closing preview releases the picture and preserves pause");

        // Publish both PNGs. Simulate a failed second library write, then retry
        // through the same preview button without capturing another frame.
        int attempts=0;
        PlayerCapture? rejected=null;
        void WritePair(PlayerCapture shot){
            if(shot.Subtitles&&++attempts==1){rejected=shot;throw new IOException("test write");}
            shots.Add(shot);
        }
        Captured-=shots.Add;
        Captured+=WritePair;
        var previousCount=shots.Count;
        Capture(false,CaptureMode.Both);
        await WaitFor(()=>rejected!=null&&_ui.CaptureThumb.IsVisible,"failed second registration shows preview");
        Click(_ui.CaptureThumb);
        await Task.Delay(200);
        Check(_ui.ShotFavorite.Content.ToString()=="重试登记"&&shots.Count==previousCount+1&&
            File.Exists(rejected!.Path),"failed registration keeps both files and first row");
        Click(_ui.ShotFavorite);
        Check(ReferenceEquals(shots.Last(),rejected)&&attempts==2&&shots.Count==previousCount+2&&
            _ui.ShotFavorite.Content.ToString()=="收藏","retry reuses published image");
        Click(_ui.ShotFavorite);
        Check(favorite==rejected&&Core.Flag("pause"),"favorite recovered screenshot without resuming");
        Press(Key.Escape);
        attempts=0;
        rejected=null;
        Capture(false,CaptureMode.Both);
        await WaitFor(()=>rejected!=null&&_ui.CaptureThumb.IsVisible,"retry menu fixture");
        await Save(()=>Capture(false),1);
        ShowControls();
        Click(_ui.CaptureOptionsButton);
        await Task.Delay(160);
        Click(Option("重试登记截图"));
        Check(attempts==2&&shots.Last()==rejected&&_capture.PendingCount==0,"menu retries earlier failure after another capture");
        Captured-=WritePair;
        Captured+=shots.Add;
        ToggleSub();
        Check(!Core.Flag("sub-visibility") && CanCaptureSubtitles,"hidden track remains selectable");
        var withText=(await Save(()=>Capture(false,CaptureMode.Subtitles),1)).Single();
        SamePicture(CheckPng(withText,48,true));
        Check(!Core.Flag("sub-visibility") && _track.SubtitleHidden && !_prefs.ScreenshotSubs,
            "explicit captioned capture preserved hidden track and default");
        var minimized=await Save(()=>{
            Capture(false,CaptureMode.Both);
            Check(_frames.Holding,"input can run during a pending pair");
            PauseForMinimize();
        },2);
        SamePicture(CheckPng(minimized[1],48,true));
        Check(_paused && Core.Flag("pause") && !Core.Flag("sub-visibility") && !_frames.Holding,
            "a minimize during encoding keeps pause and restores the hidden subtitle track");
        var beforeJump=await Save(()=>{
            Capture(false,CaptureMode.Both);
            Jump(4);
        },2);
        SamePicture(CheckPng(beforeJump[0],48,false));
        SamePicture(CheckPng(beforeJump[1],48,true));
        await WaitFor(()=>!FramePositionPending&&Math.Abs(Position-4)<.005,"a seek after capture still takes effect");
        Jump(2);
        await WaitFor(()=>!FramePositionPending&&Math.Abs(Position-2)<.005,"return to the numbered source frame");
        var beforeStep=await Save(()=>{
            Capture(false,CaptureMode.Both);
            StepFrame(1);
        },2);
        SamePicture(CheckPng(beforeStep[0],48,false));
        SamePicture(CheckPng(beforeStep[1],48,true));
        await WaitFor(()=>!FrameStepPending&&Math.Abs(Position-49d/24)<.005,"frame advance follows both snapshots");
        StepFrame(-1);
        await WaitFor(()=>!FrameStepPending&&Math.Abs(Position-2)<.005,"step back to the numbered source frame");
        var beforeVisibility=await Save(()=>{
            Capture(false,CaptureMode.Both);
            ToggleSub();
        },2);
        SamePicture(CheckPng(beforeVisibility[1],48,true));
        await WaitFor(()=>Core.Flag("sub-visibility")&&!_track.SubtitleHidden,"explicit visibility takes precedence after capture");
        ToggleSub();
        await CheckInterruptedPair();
        var countBeforePreview=shots.Count;
        var thumbnail=new TaskCompletionSource<BitmapImage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using(var preview=new SeekPreview(Current.Path,(_,image)=>thumbnail.TrySetResult(image))){
            preview.At(4);
            var image=await thumbnail.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Check(image.IsFrozen&&image.PixelWidth==240,"preview image independent of the worker and temporary file");
        }
        Check(Core.Flag("pause")&&!Core.Flag("sub-visibility")&&_track.SubtitleHidden&&
            Math.Abs(Position-2)<.005&&shots.Count==countBeforePreview,
            "preview leaves paused position, subtitle choice and captures untouched");
        ToggleSub();
        var progress=new List<PlayerProgress>();
        Progress+=progress.Add;
        async Task Step(Action step,int expected)
        {
            step();
            await WaitFor(()=>!FrameStepPending && Core.Flag("pause") && !Core.Flag("seeking")
                && Math.Abs(Core.Number("time-pos")-expected/24d)<.005,$"step settled at {expected}");
            CheckPng((await Save(()=>Capture(false),1)).Single(),expected,false);
        }
        void Press(Key key)
        {
            var e=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(_ui),Environment.TickCount,key)
                {RoutedEvent=Keyboard.PreviewKeyDownEvent};
            HandleKey(_ui,e);
            Check(e.Handled,$"shortcut {key}");
        }
        await Step(()=>Press(Key.OemPeriod),49);
        await Step(()=>Press(Key.OemComma),48);
        await Step(()=>Click(_ui.PrevFrameButton),47);
        await Step(()=>Click(_ui.NextFrameButton),48);
        Check(progress.All(p=>!p.Ended&&p.Elapsed==0&&p.To==p.From),"no watch credit or end event during frame inspection");
        var immediate=await Save(()=>{StepFrame(1);Capture(false);},1);
        CheckPng(immediate[0],49,false);
        // Two commands before the seek settles must still publish just one image.
        var afterSeek=await Save(()=>{Jump(2);Capture(false);Capture(false);},1);
        CheckPng(afterSeek[0],48,false);
        await Task.Delay(90);
        Check(shots.Last()==afterSeek[0],"one in-flight request per seek");

        AddSubtitle(Path.Combine(source,"字幕 样例.ass"));
        await WaitFor(()=>Core.Get("sub-text").Contains("ASS"),"external ASS selected");
        var ass=(await Save(()=>Capture(false,CaptureMode.Subtitles),1)).Single();
        SamePicture(CheckPng(ass,48,true,640,810));
        Jump(5);
        await WaitFor(()=>_seekTarget==null && !Core.Flag("seeking") && Math.Abs(Position-5)<.005,"paused between cues");
        CheckPng((await Save(()=>Capture(false,CaptureMode.Both),1)).Single(),120,false);
        Jump(0);
        await WaitFor(()=>_seekTarget==null && Position==0,"seek to start");
        await Step(()=>StepFrame(-1),0);
        Check(Seek(143d/24),"seek to final frame");
        await WaitFor(()=>_seekTarget==null && Math.Abs(Position-143d/24)<.005,"final frame loaded");
        StepFrame(1);
        await Task.Delay(550);
        Check(_index==0 && Core.Flag("pause") && !progress.Any(p=>p.Ended),"last frame never autoplays next episode");
        CheckPng((await Save(()=>Capture(false),1)).Single(),143,false);
        Jump(2);
        await WaitFor(()=>_seekTarget==null && !Core.Flag("seeking") && Math.Abs(Position-2)<.005,"seek back from last frame");
        TogglePause();
        await WaitFor(()=>!Core.Flag("pause") && Position>2.1,"resumed playback");
        var live=await Save(()=>Capture(false,CaptureMode.Both),2);
        int expected=(int)Math.Round(live[0].Position*24);
        CheckPng(live[0],expected,false);
        CheckPng(live[1],expected,true,640,810);
        Check(!Core.Flag("pause") && live[0].Position==live[1].Position,"live pair has same timestamp and playback continues");
        await CheckInterruptedPair();
        await WaitFor(()=>_ui.CaptureThumb.IsVisible,"thumbnail during playback");
        int beforePreview=progress.Count;
        Click(_ui.CaptureThumb);
        await WaitFor(()=>Core.Flag("pause") && _ui.ShotViewer.IsVisible,"preview pauses live playback");
        await Task.Delay(350);
        Check(_ui.ShotClose.IsKeyboardFocused && _ui.ThumbImage.Source==null,"preview has focus and drops the thumbnail");
        Click(_ui.ShotClose);
        Check(_ui.PlayButton.IsKeyboardFocused && progress.Count==beforePreview,
            "preview restores focus without synthetic pause or resume progress");
        await WaitFor(()=>!Core.Flag("pause") && !_ui.ShotViewer.IsVisible,"closing preview continues live playback");
        Check(Directory.EnumerateFiles(CaptureFolder).Count()==shots.Count,"no stray temporary images");
        OpenSettings();
        Click(Option("截图"));
        Click(Option("播放时也显示截图按钮"));
        ClosePanel();
        await Task.Delay(160);
        CheckHit(_ui.CaptureButton);
        Check(!_ui.PrevFrameButton.IsVisible && !_ui.NextFrameButton.IsVisible,
              "always-on capture option keeps frame controls out of playback");
        var livePause=await Save(()=>{
            Capture(false,CaptureMode.Both);
            TogglePause();
        },2);
        Check(_paused && Core.Flag("pause") && livePause[0].Position==livePause[1].Position,
            "a user pause wins over a live pair's earlier resume intent");
        var beforeSwitch=shots.Count;
        Jump(.5);
        Capture(false);
        Play(1);
        await WaitFor(()=>_loaded && _index==1 && Position>.25,"second episode started");
        Check(shots.Count==beforeSwitch && !_ui.CaptureThumb.IsVisible && !_ui.ShotViewer.IsVisible,
            "episode change discards pending capture and any stale previews");
        TogglePause();
        Capture(false);
        Check(_frames.Holding,"real encoder started before source retirement");
        Play(0);
        await WaitFor(()=>_loaded&&_index==0&&_capture.Drained.IsCompleted,"old encoder drained after episode change");
        Check(shots.Count==beforeSwitch && !Directory.EnumerateFiles(CaptureFolder,".capture-*").Any(),
            "an old native reply cannot publish to either episode");
        Play(1);
        await WaitFor(()=>_loaded&&_index==1&&Position>.25&&!FramePositionPending,"new episode ready after cancelled encode");
        TogglePause();
        await Save(()=>Capture(false),1);
        await WaitFor(()=>_ui.CaptureThumb.IsVisible,"new episode thumbnail is visible");
        int beforeClose=shots.Count;
        Jump(1);
        Capture(false);
        Close();
        Close();
        Check(_closed&&!IsVisible&&!ClosedTask.IsCompleted,"repeat close keeps the hidden player draining");
        await Task.Delay(250);
        await ClosedTask;
        Check(shots.Count==beforeClose && _ui.ThumbImage.Source==null && _ui.ShotImage.Source==null &&
              _ui.CaptureThumb.Visibility==Visibility.Collapsed,"closing cancels seek capture and retires thumbnail");
    }

    async Task CheckInterruptedPair()
    {
        // The first PNG is a file, so Windows must reject the second write underneath it.
        var plain=Path.GetFullPath("interrupted.png");
        var pause=Core.Flag("pause");
        var visible=Core.Flag("sub-visibility");
        var position=Core.Number("sub-pos");
        var selected=Core.Get("sid");
        try{
            await _frames.WriteAsync(Core,CaptureMode.Both,Position,_track.Position,plain,Path.Combine(plain,"second.png"),_load.Token);
            throw new InvalidOperationException("expected the second screenshot to fail");
        }
        catch(CaptionWriteFailed failure){
            Check(double.IsFinite(failure.Position)&&File.Exists(plain)&&Core.Flag("pause")==pause&&Core.Flag("sub-visibility")==visible&&
                Core.Number("sub-pos")==position&&Core.Get("sid")==selected,
                $"failed second write restores playback (paused={pause}), subtitle visibility and position");
        }
        finally {File.Delete(plain);}
    }
}
