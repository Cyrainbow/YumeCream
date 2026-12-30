using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace AnimeDesk;

/// <summary>The video lives in a native child of this HWND. Controls use an owned, non-taskbar window.</summary>
public sealed partial class PlayerWindow : Window
{
    public event Action<PlayerProgress>? Progress;
    public event Action<PlayerCapture>? Captured;
    readonly PlayerCaptureUi _capture;
    readonly FrameCapture _frames=new();
    internal Func<PlayerCapture,bool>? ToggleCaptureFavorite { set=>_capture.ToggleFavorite=value; }
    internal event Action? MediaReady;
    readonly PlayerRequest _request;
    readonly PlayerPrefs _prefs;
    readonly SeasonTrack _track;
    readonly PlaybackOverlay _ui = new();
    readonly DispatcherTimer _tick = new() { Interval=TimeSpan.FromMilliseconds(160) };
    readonly Stopwatch _time = Stopwatch.StartNew();
    readonly Dictionary<int,double> _resume = new();
    MpvClient? _mpv;
    MpvClient Core => _mpv!;
    CancellationTokenSource _load = new();
    int _index;
    PlayerItem Current => _request.Items[_index];
    string _session = "";
    readonly PlaybackEvents _events=new();
    readonly PlaybackTimeline _timeline=new();
    bool _opening, _loaded, _closed, _ended, _shortEnd, _recovery, _paused=true, _hasVideo;
    double? _seekTarget=>_timeline.SeekTarget;
    double _current=>_timeline.Current;
    double _duration, _start, _speed=1, _readyAt;
    double Now => _time.Elapsed.TotalSeconds;

    readonly Func<PlayerItem,CancellationToken,Task<IDisposable>>? _acquire;
    IDisposable? _mediaLease;
    Task? _retiringPreview;
    bool _draining;
    readonly TaskCompletionSource _closedSource=new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task ClosedTask=>_closedSource.Task;

    public PlayerWindow(PlayerRequest request):this(request,null){}
    internal PlayerWindow(PlayerRequest request,Func<PlayerItem,CancellationToken,Task<IDisposable>>? acquire)
    {
        _acquire=acquire;
        if(request.Index<0 || request.Index>=request.Items.Count) throw new ArgumentException("无可播放剧集");
        _request=request;
        _holdForReturn=request.Hold;
        _speed=Math.Clamp(request.Rate,.25,4);
        _prefs=PlayerPrefs.Read(request.DataRoot);
        _index=request.Index;
        string key=string.IsNullOrEmpty(request.SeasonKey)?Current.Title:request.SeasonKey;
        if(!_prefs.Seasons.TryGetValue(key,out var track) || track is null)
            _prefs.Seasons[key]=track=new SeasonTrack();
        _track=track;
        Title=_request.Private?"隐私播放":Current.Title;
        Width=Math.Clamp(_prefs.Width,480,Math.Max(480,SystemParameters.VirtualScreenWidth));
        Height=Math.Clamp(_prefs.Height,285,Math.Max(285,SystemParameters.VirtualScreenHeight));
        MinWidth=480;
        MinHeight=285;
        if(_prefs is {Left:double x, Top:double y} && InView(x,y))
        { Left=x; Top=y; WindowStartupLocation=WindowStartupLocation.Manual; }
        else WindowStartupLocation=WindowStartupLocation.CenterScreen;
        Background=Brushes.Black;
        WindowStyle=WindowStyle.None;
        ResizeMode=ResizeMode.CanResize;
        Design.Apply(this);
        _ui.Title="播放控制";
        Loaded+=Start;
        Closing+=Shutdown;
        LocationChanged+=(_,_)=>Align();
        SizeChanged+=(_,_)=>Align();
        StateChanged+=(_,_)=>{
            if(WindowState==WindowState.Minimized&&_prefs.PauseMin)PauseForMinimize();
            _ui.MaxButton.Content=WindowState==WindowState.Maximized?"\uE923":"\uE922";
            Align();
        };
        DpiChanged+=(_,_)=>Dispatcher.InvokeAsync(Align,DispatcherPriority.Loaded);
        _tick.Tick+=(_,_)=>Tick();
        void Message(string text)=>Notify(text);
        var captures=new CaptureSession(request.ScreenshotDirectory,request.Private,shot=>Captured?.Invoke(shot),Message);
        _capture=new(_ui,captures,Message,PauseForPreview,ReturnFromPreview);
        _capture.BindTools(StepFrame,()=>{ClosePanel();Capture(false);},()=>Menu("截取画面"));
        CaptureHints();
        Wire();
    }

    bool CanCaptureSubtitles=>_loaded&&!_closed&&_mpv!=null&&FrameCapture.HasSubtitles(Core);
    bool PlaybackPaused=>_frames.Holding?_paused:Core.Flag("pause");
    string CaptureFolder=>CaptureFiles.Folder(_request.ScreenshotDirectory,Current);
    void Capture(bool clipboard,CaptureMode? mode=null)
    {
        if(_closed||!_loaded||_mpv==null||_load.IsCancellationRequested)return;
        if(!_hasVideo){Notify("这段媒体没有可截取的画面");return;}
        var lifetime=_load.Token;
        var source=new CaptureSource(Current,lifetime,()=>!FramePositionPending,Write);
        _=_capture.TakeAsync(source,mode??(_prefs.ScreenshotSubs?CaptureMode.Subtitles:CaptureMode.Clean),clipboard);

        async Task<(double,bool,bool)> Write(CaptureMode choice,string plain,string captioned)
        {
            try{return await _frames.WriteAsync(Core,choice,_current,_track.Position,plain,captioned,lifetime);}
            finally{if(!lifetime.IsCancellationRequested)FitSubtitles();}
        }
    }

    // A seek, step or track change may otherwise overtake one of the two
    // decoder workers. Never queue pause, privacy, switch or close behind PNGs.
    bool AfterSnapshot(Action change)
    {
        if(!_frames.Holding||_capture.Drained.IsCompleted)return false;
        var lifetime=_load.Token;
        _=ApplyAsync();
        return true;
        async Task ApplyAsync()
        {
            await _capture.Drained;
            if(!_closed&&!lifetime.IsCancellationRequested&&_loaded&&!_capture.Viewing)change();
        }
    }

    void RefreshCaptureUi()=>_capture.Refresh(_loaded&&_hasVideo&&!_closed,_paused,_prefs.AlwaysShowCapture);
    void CaptureHints()=>_capture.Hints(_prefs.ScreenshotSubs,action=>ReadableKey(_prefs.Keys.GetValueOrDefault(action,"")));

    bool PauseForPreview()
    {
        _mouseTimer.Stop();
        StopBoost();
        ClosePanel();
        if(_paused||_ended||_inspection.Active||PlaybackPaused)return false;
        _frames.SetPaused(Core,true);
        _timeline.BeginPreview(Now);
        _paused=true;
        PaintProgress();
        return true;
    }

    void ReturnFromPreview(bool resume)
    {
        if(_closed||!_loaded||_mpv==null||_load.IsCancellationRequested)return;
        _timeline.EndPreview(Now);
        if(resume&&_paused&&!_ended&&WindowState!=WindowState.Minimized){
            _frames.SetPaused(Core,false);
            _paused=false;
            PaintProgress();
        }
        ShowControls();
    }

    internal bool StartFailed {get;private set;}
    void Start(object sender,RoutedEventArgs e)
    {
        if(_mpv!=null || _closed || StartFailed) return;
        try
        {
            _=Dispatcher.InvokeAsync(RestoreScreenPosition,DispatcherPriority.Loaded);
            _ui.Owner=this;
            Design.ZoomChanged+=ZoomControls;
            _ui.Show();
            if(_closed)return;
            Align();
            _mpv=new MpvClient(new WindowInteropHelper(this).Handle,_prefs.Software,_request.Silent);
            Core.Set("volume",_prefs.Volume);
            Core.Set("mute",_request.StartMuted||_prefs.Muted);
            if(_request.StartMuted&&!Core.Flag("mute"))
                throw new InvalidOperationException("未能确认静音，已停止播放。");
            _tick.Start();
            Play(_index,_request.StartSeconds);
        }
        catch(Exception ex)
        {
            StartFailed=true;
            _tick.Stop();
            // Let WPF finish attaching the native frame before closing it.
            _=Dispatcher.InvokeAsync(()=>{
                if(_closed)return;
                try{DialogFrame.Alert(this,"无法启动内置播放器。\n"+ex.Message,"无法播放");}
                finally{if(!_closed)Close();}
            });
        }
    }

    void ZoomControls()
    {
        Design.ApplyZoom(_ui.Scene);
        CancelSeekDrag();
    }

    protected override void OnClosed(EventArgs e)
    {
        try{base.OnClosed(e);}
        finally{_closedSource.TrySetResult();}
    }
    void Shutdown(object? sender,System.ComponentModel.CancelEventArgs e)
    {
        if(_draining){e.Cancel=true;return;}
        if(_closed || e.Cancel) return;
        _closed=true;
        Design.ZoomChanged-=ZoomControls;
        try{
            _tick.Stop();_mouseTimer.Stop();_holdTimer.Stop();_load.Cancel();_load.Dispose();
            _capture.Dispose();
            if(_loaded && !_ended) Sample(true);
            if(_mpv!=null&&!StartFailed){
                if(_loaded&&!_paused&&!_ended)Core.Set("pause",true);
                SaveBounds();SavePreferences();
            }
        }
        finally{
            var oldMpv=_mpv;_mpv=null;
            var oldPreview=_preview;_preview=null;
            var retiring=_retiringPreview;_retiringPreview=null;
            var oldLease=_mediaLease;_mediaLease=null;
            try{_ui.Close();Hide();}
            finally{
                if((oldMpv!=null||oldPreview!=null||retiring!=null)&&!Dispatcher.HasShutdownStarted){
                    e.Cancel=_draining=true;
                    _=FinishShutdownAsync(oldMpv,oldPreview,retiring,oldLease);
                }else{
                    try{oldPreview?.Dispose();}
                    finally{try{oldMpv?.Dispose();}finally{oldLease?.Dispose();}}
                }
            }
        }
    }
    async Task FinishShutdownAsync(MpvClient? oldMpv,SeekPreview? oldPreview,Task? retiring,IDisposable? oldLease)
    {
        var preview=oldPreview?.DisposeAsync()??Task.CompletedTask;
        // Keep the HWND pumping messages and never reenter Close from Closing.
        await Dispatcher.Yield(DispatcherPriority.Normal);
        try{
            if(!preview.IsCompleted||retiring!=null)
                await Task.WhenAny(Task.WhenAll(preview,retiring??Task.CompletedTask),Task.Delay(1500));
            if(oldMpv!=null)await Task.Run(oldMpv.Dispose);
            await _capture.Drained;
        }finally{
            try{oldLease?.Dispose();}
            finally{
                _draining=false;
                if(!Dispatcher.HasShutdownStarted)Close();
                else _closedSource.TrySetResult();
            }
        }
    }
    void SavePreferences()
    {
        if(_request.Private) return;
        try {_prefs.Save(_request.DataRoot);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        { if(!_closed) Notify("播放设置未保存，请检查目录权限"); }
    }
    void Play(int index,double? start = null)
    {
        if(_closed || _mpv==null) return;
        if(index<0 || index>=_request.Items.Count){ Notify(index<0?"已是第一集":"已是最后一集");return; }
        _capture.Reset();
        ClosePanel();
        StopBoost();
        _mouseTimer.Stop();
        CancelSeekDrag();
        if(_loaded && !_ended)
        {
            Sample(true);
            if(_timeline.ResumePoint is double resume) _resume[_index]=resume;
        }
        _load.Cancel();_load.Dispose();_load=new();
        RetirePreview();
        _index=index;
        if(_handoff?.FileId!=Current.Id)_handoff=null;
        _session=_handoff?.SessionId??Guid.NewGuid().ToString("N");
        _start=Math.Max(0,start??_resume.GetValueOrDefault(index,Current.ResumeSeconds));
        _duration=0;
        _timeline.Reset();
        _loaded=_ended=_shortEnd=_recovery=false;_paused=true;
        Title=_request.Private?"隐私播放":Current.Title+"  "+Current.EpisodeLabel;
        _ui.Caption.Text=(_request.Private?"隐私播放     ":"")+Current.Title+"    "+Current.EpisodeLabel;
        _ui.Notice.Text="";_ui.Toast.Visibility=Visibility.Collapsed;
        _ui.NextButton.IsEnabled=index+1<_request.Items.Count;
        _ui.Elapsed.Text="正在打开…";
        _ui.Seek.IsEnabled=false;
        _ui.PlayButton.Content="\uE768";
        DrawLine(0);
        _ui.Frame.Source=null;
        _manualSubtitle=false;
        RefreshCaptureUi();
        ShowControls();
        BeginLoad();
    }
    void RetirePreview()
    {
        var retiring=_preview?.DisposeAsync();_preview=null;
        if(retiring!=null)_retiringPreview=_retiringPreview is {} prior?Task.WhenAll(prior,retiring):retiring;
    }
    async void BeginLoad()
    {
        _subGeneration++;
        _pendingSubs.Clear();
        _pendingManual=null;
        _subReplies=0;
        _events.Expect(null);
        _opening=true;
        var token=_load.Token;
        try
        {
            Core.Set("pause",true);
            if(_retiringPreview is {} prior){
                // A superseding load or close must still see the same worker.
                await Task.WhenAny(prior,Task.Delay(1500));
                if(_closed||token.IsCancellationRequested)return;
                _retiringPreview=null;
            }
            if(_mediaLease!=null){
                Core.Command("stop");
                _mediaLease.Dispose();_mediaLease=null;
            }
            if(_acquire!=null){
                var lease=await _acquire(Current,token);
                if(_closed||token.IsCancellationRequested){lease.Dispose();return;}
                _mediaLease=lease;
            }
            Core.Set("hwdec",_prefs.Software || _recovery?"no":"auto");
            Core.Set("sub-codepage","auto");
            Core.Set("sid","auto");Core.Set("aid",_holdForReturn?"no":"auto");
            if(_holdForReturn&&(!Core.Flag("pause")||Core.Get("aid")!="no"))
                throw new InvalidOperationException("无法安全恢复暂停状态。");
            Core.Set("sub-visibility",!(_handoff?.SubHidden??_track.SubtitleHidden));
            Core.Set("speed",_speed);
            Core.Set("sub-scale",_track.Scale);
            Core.Set("sub-delay",_track.Delay);
            Core.Set("sub-pos",_track.Position);
            _events.Expect(Core.Load(Current.Path));
        }
        catch(Exception ex){if(!_closed&&!token.IsCancellationRequested)Failed(ex.Message);}
    }
    async void Failed(string message)
    {
        if(_loaded) Sample(true);
        _opening=_loaded=false;
        _inspection.Reset();
        _capture.Reset();
        _load.Cancel();
        RetirePreview();
        CancelSeekDrag();
        _ui.Seek.IsEnabled=false;
        _ui.Elapsed.Text="无法播放";
        _paused=true;
        RefreshCaptureUi();
        _ui.PlayButton.Content="\uE768";
        ShowControls();
        Notify(message,12);
        if(_retiringPreview is {} prior){
            var load=_load;
            await Task.WhenAny(prior,Task.Delay(1500));
            if(_closed||load!=_load)return;
            _retiringPreview=null;
        }
        _mediaLease?.Dispose();_mediaLease=null;
    }
    void Ready()
    {
        _opening=false;
        _loaded=true;
        _duration=Core.Number("duration");
        _hasVideo=Enumerable.Range(0,(int)Core.Number("track-list/count"))
            .Any(i=>Core.Get($"track-list/{i}/type")=="video");
        if(!_holdForReturn)SelectPreferred(true);
        SelectPreferred(false);
        _readyAt=Now;
        _paused=_holdForReturn || (WindowState==WindowState.Minimized && _prefs.PauseMin);
        _timeline.Reset(_readyAt,_paused);
        if(_start>0 && (_duration<=0 || _start<_duration)) Seek(_start);
        Core.Set("pause",_paused);
        _ui.Seek.IsEnabled=_duration>0;
        PaintProgress();
        if(_menu is "字幕" or "音轨") Menu(_menu,true);
        _=LoadSubtitles(Current.Path,_load.Token);
        if(!_paused)MediaReady?.Invoke();
    }

    void DispatchEvents()
    {
        for(int i=0;i<64;i++)
        {
            var evt=Core.Next();
            if(evt.Id==MpvClient.Event.None)return;
            if(evt.Id==MpvClient.Event.Reply){
                if(evt.Token==_subGeneration && _loaded && !_load.IsCancellationRequested &&
                    _subReplies>0 && --_subReplies==0)ContinueSubtitles();
                continue;
            }
            switch(_events.Route(evt,_opening,_loaded,!_recovery&&!_prefs.Software))
            {
                case PlaybackEvents.Step.Ready: Ready();break;
                case PlaybackEvents.Step.RetrySoftware:
                    _recovery=true;
                    BeginLoad();
                    if(_opening)Notify("正在尝试软件解码");
                    return;
                case PlaybackEvents.Step.Failed:
                    Failed("无法播放此视频。"+(evt.Error switch
                    {
                        -13 => "请确认文件仍在原处且可以访问",
                        -14 => "无法初始化音频输出",
                        -15 => "无法初始化视频输出",
                        -16 => "没有可播放的音频或视频轨道",
                        -17 => "无法识别文件格式",
                        _ => MpvClient.ErrorText(evt.Error)
                    }));
                    return;
                case PlaybackEvents.Step.Seek: _timeline.MarkSeek();break;
                case PlaybackEvents.Step.Restart when !Core.Flag("seeking"):
                    _timeline.Restart(Now,Core.Number("time-pos",-1));
                    break;
            }
        }
    }
    void Tick()
    {
        if(_closed || _mpv==null) return;
        DispatchEvents();
        if(_loaded)
        {
            double pos=Core.Number("time-pos",-1);
            _timeline.SettleSeek(Now,pos,Core.Flag("seeking"));
            if(_duration<=0)
            {
                _duration=Core.Number("duration");
                _ui.Seek.IsEnabled=_duration>0;
            }
            bool eof=_seekTarget is null && Core.Flag("eof-reached") && !_dragSeek;
            // A frozen double capture is not a user pause.
            bool paused=PlaybackPaused;
            if(_inspection.Active) UpdateFrameChoice(paused);
            else if(_capture.Viewing){if(!paused)Core.Set("pause",true);}
            else if(eof && !_ended && AtEndPosition(Math.Max(pos,_current)))
            {
                Sample(true,true);
                _ended=_paused=true;
                _resume[_index]=0;
                if(_prefs.AutoNext && Current.CanAutoNext && _index+1<_request.Items.Count)
                { Play(_index+1);return; }
                if(_full && _prefs.ExitAtEnd) Fullscreen();
                ShowControls();
                Notify(_prefs.AutoNext && !Current.CanAutoNext && _index+1<_request.Items.Count?
                    "下一集不连续，已暂停连播":"本集已播完");
            }
            else if(eof&&!_ended)
            {
                // keep-open also pauses at truncated input. Preserve the last
                // readable position without completing or advancing the episode.
                if(!_shortEnd){
                    _shortEnd=true;
                    _paused=true;
                    Sample(true);
                    ExplainShortEnd();
                }
            }
            else if(!_ended)
            {
                _shortEnd=false;
                if(TryVideoRecovery()) return;
                _paused=paused;
                if(!_paused && _timeline.Due(Now))Sample(_timeline.FlushDue(Now));
            }
            PaintProgress();
        }
        if(Now>_hideNotice) _ui.Toast.Visibility=Visibility.Collapsed;
        if(_loaded && _visible && !_capture.Viewing && Now-_moved>3 && !_dragSeek && _menu=="" && !_ui.Bar.IsMouseOver && !_ui.Header.IsMouseOver && _ui.Preview.Visibility!=Visibility.Visible)
            HideControls();

        bool TryVideoRecovery()
        {
            if(!_hasVideo || _recovery || _prefs.Software || Now-_readyAt<1 || Core.Get("vid")!="no") return false;
            _recovery=true;
            Core.Set("hwdec","no");
            Core.Set("vid","auto");
            Notify("已尝试使用软件解码");
            return true;
        }
    }
    const string ShortEndNotice="视频提前结束，文件可能不完整。可回退到前面继续播放。";
    void ExplainShortEnd()
    {
        ShowControls();
        Notify(ShortEndNotice,6);
    }
    bool AtEndPosition(double position)
    {
        var remaining=_duration-position;
        if(remaining<=.7 || _duration<=0) return true;
        if(!_hasVideo) return false;
        // At EOF mpv may report the final frame's start instead of its end.
        var fps=Core.Number("container-fps");
        return fps>0 && remaining<=Math.Max(.7,1/fps+.05);
    }
    void Sample(bool flush,bool ended=false)
    {
        if(_mpv==null || !_loaded || _ended) return;
        var pos=Core.Number("time-pos",-1);
        if(_timeline.Sample(Now,pos,Core.Number("speed",1),_duration,Core.Flag("seeking"),flush,ended,_paused) is not {} sample)return;
        if(_request.Private || (sample.Position==0 && _start>0 && !ended)) return;
        try { Progress?.Invoke(new(Current,sample.Position,_duration,sample.Elapsed,sample.From,sample.Position,flush,ended,_session)); }
        catch(Exception) { Notify("没有保存本次进度，请检查存储空间"); }
    }
    public void TogglePause()
    {
        if(_closed || _mpv==null || _capture.Viewing)return;
        if(_opening)return;
        if(!_loaded){Play(_index);return;}
        if(_inspection.Active){ResumeFrameChoice();return;}
        if(_shortEnd&&Core.Flag("eof-reached")){ExplainShortEnd();return;}
        ResumeSoundIfRequested();
        if(_ended){Play(_index,0);return;}
        _paused=!PlaybackPaused;
        _frames.SetPaused(Core,_paused);
        Sample(_paused);
        PaintProgress();
        ShowControls();
    }
    string ProgressText(double position)
    {
        return _ui.TimeLabel(PlaybackTime.Clock(position),PlaybackTime.Clock(_duration));
    }
    void PaintProgress()
    {
        RefreshCaptureUi();
        if(_loaded && !_dragSeek)
        {
            var t=_ended?_duration:Position;
            DrawLine(_duration>0?t/_duration:0);
            _ui.Elapsed.Text=ProgressText(t);
        }
        _ui.PlayButton.Content=_paused?"\uE768":"\uE769";
        _ui.VolumeButton.Content=Core.Flag("mute")||_prefs.Volume==0?"\uE74F":"\uE767";
        _ui.SpeedButton.Content=_speed==1?"倍速":$"{_speed:0.##}×";
    }
    void DrawLine(double ratio)
    {
        var x=Math.Clamp(ratio,0,1)*_ui.Seek.ActualWidth;
        _ui.Played.Width=x;
        _ui.Knob.Margin=new Thickness(x-7,0,0,0);
    }
    double Position => _seekTarget ?? Core.Number("time-pos",_current);
    void Jump(double pos)
    {
        if(!_loaded || _duration<=0)return;
        if(AfterSnapshot(()=>Jump(pos)))return;
        if(!_ended)Sample(true);
        if(_inspection.Active)Core.Set("pause",true);
        if(Seek(Math.Clamp(pos,0,Math.Max(0,_duration-.05)))) _ended=false;
        ShowControls();
    }
    bool Seek(double pos)
    {
        if(Core.Command("seek",MpvClient.F(pos),"absolute+exact")<0)
        {
            Notify("无法跳转到选定时间");
            return false;
        }
        if(_shortEnd&&_ui.Notice.Text==ShortEndNotice)_ui.Toast.Visibility=Visibility.Collapsed;
        _shortEnd=false;
        _timeline.Seek(pos,Now);
        return true;
    }
    void SetSpeed(double rate)
    {
        if(_loaded) Sample(false);
        _speed=Math.Round(Math.Clamp(rate,.25,4),2);
        Core.Set("speed",_speed);
        if(_menu!="倍速")Notify($"{_speed:0.##} 倍速");
        PaintProgress();
    }
    void Volume(double amount)
    {
        _prefs.Muted=false;
        _prefs.Volume=Math.Clamp(amount,0,100);
        Core.Set("mute",false);
        Core.Set("volume",_prefs.Volume);
        if(_menu!="音量")Notify($"音量   {_prefs.Volume:0}%");
        PaintProgress();
    }
}
