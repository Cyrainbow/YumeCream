using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using System.Windows.Shell;

namespace AnimeDesk;

public sealed partial class PlayerWindow
{
    readonly DispatcherTimer _mouseTimer=new() { Interval=TimeSpan.FromMilliseconds(260) };
    readonly DispatcherTimer _holdTimer=new() {Interval=TimeSpan.FromMilliseconds(290)};
    SeekPreview? _preview;
    bool _visible=true,_dragSeek,_dragMoved,_full,_cinema,_boost,_wasMax;
    Point? _press;
    Rect _beforeFull;
    WindowState _beforeCinema;
    int _previewSecond=-1;
    int _subtitleRoom=-1;
    double _moved,_hideNotice;
    Key _held=Key.None;
    [StructLayout(LayoutKind.Sequential)]
    struct MonitorRect { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo { public int cbSize; public MonitorRect Monitor,Work; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)]
    struct MinMaxInfo { public System.Drawing.Point Reserved,MaxSize,MaxPosition,MinTrackSize,MaxTrackSize; }
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint h, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(nint h, ref MonitorInfo info);
    [DllImport("user32.dll")] static extern bool GetClientRect(nint hwnd, out MonitorRect rect);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint hwnd,out MonitorRect rect);
    [DllImport("user32.dll")] static extern nint MonitorFromRect(ref MonitorRect rect,uint flags);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint hwnd,nint other,int x,int y,int width,int height,uint flags);
    readonly WindowChrome _chrome = new() {
        CaptionHeight=0, UseAeroCaptionButtons=false, ResizeBorderThickness=new Thickness(10),
        // Let Windows own the frame and corners. A second region exposes the glass over mpv.
        GlassFrameThickness=new Thickness(1),CornerRadius=new CornerRadius(0)
    };

    static bool ReadMonitor(nint hwnd,out MonitorInfo info)
    {
        info=new MonitorInfo {cbSize=Marshal.SizeOf<MonitorInfo>()};
        return GetMonitorInfo(MonitorFromWindow(hwnd,2),ref info);
    }
    // The video and controls fill the client, including what would normally be
    // the non-client frame. Keep maximized playback inside the work area.
    nint MaximizeBounds(nint hwnd,int msg,nint wParam,nint lParam,ref bool handled)
    {
        const int WM_GETMINMAXINFO=0x24;
        if(msg!=WM_GETMINMAXINFO || _full || !ReadMonitor(hwnd,out var info))return 0;
        var limits=Marshal.PtrToStructure<MinMaxInfo>(lParam);
        var area=info.Work;
        limits.MaxPosition=new(area.Left-info.Monitor.Left,area.Top-info.Monitor.Top);
        limits.MaxSize=new(area.Right-area.Left,area.Bottom-area.Top);
        var dpi=VisualTreeHelper.GetDpi(this);
        limits.MinTrackSize=new((int)Math.Ceiling(MinWidth*dpi.DpiScaleX),(int)Math.Ceiling(MinHeight*dpi.DpiScaleY));
        Marshal.StructureToPtr(limits,lParam,false);
        handled=true;
        return 0;
    }

    static bool InView(double x,double y)=>x>=SystemParameters.VirtualScreenLeft-50 && y>=SystemParameters.VirtualScreenTop-25 &&
        x<SystemParameters.VirtualScreenLeft+SystemParameters.VirtualScreenWidth-180 &&
        y<SystemParameters.VirtualScreenTop+SystemParameters.VirtualScreenHeight-100;
    void SaveBounds()
    {
        if(_full || _cinema || WindowState!=WindowState.Normal)return;
        if(!GetWindowRect(new WindowInteropHelper(this).Handle,out var rect)||!HasVisibleHeader(rect))return;
        _prefs.ScreenX=rect.Left;_prefs.ScreenY=rect.Top;
        _prefs.Width=Width;_prefs.Height=Height;_prefs.Left=Left;_prefs.Top=Top;
    }
    static bool HasVisibleHeader(MonitorRect rect)
    {
        // A disconnected display must not strand the drag area offscreen.
        rect.Bottom=Math.Min(rect.Bottom,rect.Top+60);
        var info=new MonitorInfo{cbSize=Marshal.SizeOf<MonitorInfo>()};
        return GetMonitorInfo(MonitorFromRect(ref rect,0),ref info)&&
            Math.Min(rect.Right,info.Work.Right)-Math.Max(rect.Left,info.Work.Left)>=120&&
            Math.Min(rect.Bottom,info.Work.Bottom)-Math.Max(rect.Top,info.Work.Top)>=20;
    }
    void RestoreScreenPosition()
    {
        // WPF can interpret the initial Left/Top at the launching screen's
        // scale. Correct the HWND once its actual size and monitor are known.
        if(_closed||_full||_cinema||WindowState!=WindowState.Normal||
            _prefs.ScreenX is not int x||_prefs.ScreenY is not int y)return;
        var handle=new WindowInteropHelper(this).Handle;
        if(!GetWindowRect(handle,out var rect)||(rect.Left==x&&rect.Top==y))return;
        int w=rect.Right-rect.Left,h=rect.Bottom-rect.Top;
        if(x>int.MaxValue-w||y>int.MaxValue-h)return;
        var desired=new MonitorRect{Left=x,Top=y,Right=x+w,Bottom=y+h};
        if(HasVisibleHeader(desired))SetWindowPos(handle,0,x,y,0,0,0x15);
    }
    void Align()
    {
        if(_closed || !_ui.IsLoaded || WindowState==WindowState.Minimized)return;
        var handle=new WindowInteropHelper(this).Handle;
        if(!GetClientRect(handle,out var rect) || rect.Right<30 || rect.Bottom<30)return;
        var topLeft=PointToScreen(new Point(0,0));
        // Only the transparent controls are inset, leaving the resize edges accessible.
        bool inset=WindowState==WindowState.Normal && !_full;
        _ui.SetRadius(inset?Design.Tile:0);
        int pad=inset?(int)Math.Round(5*VisualTreeHelper.GetDpi(this).DpiScaleX):0;
        SetWindowPos(new WindowInteropHelper(_ui).Handle,0,(int)topLeft.X+pad,(int)topLeft.Y+pad,rect.Right-2*pad,rect.Bottom-2*pad,0x14);
        _ui.SetMode(_full);
        if(_loaded && !_dragSeek) Dispatcher.InvokeAsync(()=>{ if(!_closed) { PaintProgress(); FitSubtitles(); } });
    }
    void Fullscreen()
    {
        ClosePanel();
        if(_cinema)Cinema();
        if(!_full)
        {
            SaveBounds();_wasMax=WindowState==WindowState.Maximized;
            var hwnd=new WindowInteropHelper(this).Handle;
            if(!ReadMonitor(hwnd,out var info))return;
            WindowState=WindowState.Normal;
            _beforeFull=new(Left,Top,Width,Height);
            _full=true;
            var r=info.Monitor;
            ResizeMode=ResizeMode.NoResize;
            SetWindowPos(hwnd,0,r.Left,r.Top,r.Right-r.Left,r.Bottom-r.Top,0x14);
        }
        else
        {
            _full=false;
            ResizeMode=ResizeMode.CanResize;
            Apply(_beforeFull);
            if(_wasMax)WindowState=WindowState.Maximized;
        }
        Align();ShowControls();
    }
    void Apply(Rect r) {Left=r.Left;Top=r.Top;Width=r.Width;Height=r.Height;}
    void Cinema()
    {
        if(_full) Fullscreen();
        if(!_cinema)
        {
            SaveBounds();
            _beforeCinema=WindowState;
            _cinema=true;WindowState=WindowState.Maximized;
        }
        else {_cinema=false;WindowState=_beforeCinema;}
        ShowControls();
    }
    void PauseForMinimize()
    {
        // A single click is delayed to distinguish it from a double click.
        // Discard both halves of the gesture, including on a quick restore.
        _mouseTimer.Stop();
        _press=null;
        if(_ui.Scene.IsMouseCaptured)_ui.Scene.ReleaseMouseCapture();
        if(_closed||!_loaded||_mpv==null||_ended||_inspection.Active||_capture.Viewing)return;
        _frames.SetPaused(Core,true);
        if(_paused)return;
        _paused=true;
        Sample(true);
        PaintProgress();
    }
    void Wire()
    {
        WindowChrome.SetWindowChrome(this,_chrome);
        // EnsureHandle can initialize the HWND before the visual is connected.
        SourceInitialized+=(_,_)=>{
            if(HwndSource.FromHwnd(new WindowInteropHelper(this).Handle) is not {} source)return;
            // This HWND paints only the black backing. Avoid a redundant WPF GPU
            // surface on every open. mpv's child and the overlay render separately.
            source.CompositionTarget.RenderMode=RenderMode.SoftwareOnly;
            source.AddHook(MaximizeBounds);
        };
        _ui.Scene.SizeChanged+=(_,_)=>{
            if(_menu!="")PositionMenu();
            if(_loaded && !_dragSeek)FitSubtitles();
        };
        _ui.Seek.SizeChanged+=(_,_)=>{if(!_closed && _loaded && !_dragSeek)PaintProgress();};
        _ui.Seek.IsVisibleChanged+=(_,e)=>{
            // A collapsed seek bar has zero width. When it reappears at its
            // previous size WPF can omit SizeChanged, even while paused.
            if((bool)e.NewValue && _loaded)Dispatcher.InvokeAsync(()=>{
                if(!_closed && _ui.Seek.IsVisible)PaintProgress();
            },DispatcherPriority.Loaded);
        };
        _ui.BackButton.Click+=(_,_)=>Close();
        _ui.CloseButton.Click+=(_,_)=>Close();
        _ui.MinButton.Click+=(_,_)=>WindowState=WindowState.Minimized;
        _ui.MaxButton.Click+=(_,_)=>WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;
        _ui.PlayButton.Click+=(_,_)=>TogglePause();
        _ui.NextButton.Click+=(_,_)=>Play(_index+1);
        _ui.VolumeButton.Click+=(_,_)=>Menu("音量");
        _ui.SubButton.Click+=(_,_)=>Menu("字幕");
        _ui.AudioButton.Click+=(_,_)=>Menu("音轨");
        _ui.SpeedButton.Click+=(_,_)=>Menu("倍速");
        _ui.ListButton.Click+=(_,_)=>Menu("选集");
        _ui.OptionsButton.Click+=(_,_)=>Menu("播放设置");
        _ui.FullButton.Click+=(_,_)=>Fullscreen();
        _ui.MiniButton.Click+=(_,_)=>RequestMini();
        _ui.Seek.MouseLeftButtonDown+=(_,e)=>{
            if(!_loaded || _duration<=0)return;
            ClosePanel();_dragSeek=true;
            _ui.Seek.CaptureMouse();SeekAt(e);e.Handled=true;
        };
        _ui.Seek.MouseMove+=(_,e)=>{if(_loaded && _duration>0)SeekAt(e);};
        _ui.Seek.MouseLeftButtonUp+=(_,e)=>{
            if(!_dragSeek)return;
            var loc=SeekAt(e);
            _dragSeek=false;
            _ui.Seek.ReleaseMouseCapture();
            _ui.Preview.Visibility=Visibility.Collapsed;
            Jump(loc);
            e.Handled=true;
        };
        _ui.Seek.LostMouseCapture+=(_,_)=>{_dragSeek=false;_ui.Preview.Visibility=Visibility.Collapsed;};
        _ui.Seek.MouseLeave+=(_,_)=>{if(!_dragSeek)_ui.Preview.Visibility=Visibility.Collapsed;};
        _ui.PreviewMouseMove+=(_,e)=>{
            if(_closed)return;
            ShowControls();
            if(!_full && !_dragSeek && _press is Point pt && e.LeftButton==MouseButtonState.Pressed && WindowState==WindowState.Normal)
            {
                var cursor=_ui.PointToScreen(e.GetPosition(_ui));
                var dpi=VisualTreeHelper.GetDpi(this);
                if(_dragMoved || (cursor-pt).Length>5)
                {
                    _dragMoved=true;_press=cursor;
                    Left+=(cursor.X-pt.X)/dpi.DpiScaleX;Top+=(cursor.Y-pt.Y)/dpi.DpiScaleY;
                }
            }
        };
        _ui.MouseLeftButtonDown+=(_,e)=>{
            if(_capture.Hovering || _capture.Viewing)return;
            if(_ui.Bar.IsMouseOver||_ui.Panel.IsMouseOver)return;
            _ui.Activate();
            if(_menu!=""){ClosePanel();return;}
            if(e.ClickCount==2 && _prefs.MouseFull)
            {
                _mouseTimer.Stop();_press=null;
                Fullscreen();
                return;
            }
            _press=_ui.PointToScreen(e.GetPosition(_ui));_dragMoved=false;
            _ui.Scene.CaptureMouse();
        };
        _ui.MouseLeftButtonUp+=(_,_)=>{
            if(_press is null)return;
            _press=null;
            _ui.Scene.ReleaseMouseCapture();
            if(!_dragMoved && _prefs.MousePause){_mouseTimer.Stop();_mouseTimer.Start();}
        };
        _ui.Scene.LostMouseCapture+=(_,_)=>_press=null;
        _mouseTimer.Tick+=(_,_)=>{_mouseTimer.Stop();TogglePause();};
        _ui.MouseRightButtonUp+=(_,_)=>{if(_capture.Viewing)return;Menu("播放设置");};
        _ui.MouseWheel+=(_,e)=>{if(!_capture.Viewing && _prefs.WheelVolume && !_ui.Panel.IsMouseOver && _loaded)Volume(_prefs.Volume+Math.Sign(e.Delta)*5);};
        _ui.DragOver+=(_,e)=>e.Effects=!_capture.Viewing && e.Data.GetDataPresent(DataFormats.FileDrop)
            ?DragDropEffects.Copy:DragDropEffects.None;
        _ui.Drop+=(_,e)=>{
            if(_capture.Viewing){e.Effects=DragDropEffects.None;e.Handled=true;return;}
            if(e.Data.GetData(DataFormats.FileDrop) is string[] files && files.FirstOrDefault(SubtitleFiles.IsSub) is string path) AddSubtitle(path);
            else Notify("请拖入 SRT、ASS 或 SSA 字幕");
        };
        _holdTimer.Tick+=(_,_)=>{
            _holdTimer.Stop();
            if(_held==Key.None || _closed)return;
            _boost=true;SetBoostRate(_prefs.Boost);
            Notify($"临时 {_prefs.Boost:0.##} 倍速",60);
        };
        _ui.Deactivated+=(_,_)=>StopBoost();
        Deactivated+=(_,_)=>StopBoost();
        _ui.PreviewKeyDown+=HandleKey;PreviewKeyDown+=HandleKey;
        _ui.PreviewKeyUp+=ReleaseKey;PreviewKeyUp+=ReleaseKey;
        _ui.Closing+=(_,e)=>{if(!_closed){e.Cancel=true;Dispatcher.InvokeAsync(Close);}};
    }
    void CancelSeekDrag()
    {
        _dragSeek=false;
        if(_ui.Seek.IsMouseCaptured) _ui.Seek.ReleaseMouseCapture();
        _ui.Preview.Visibility=Visibility.Collapsed;
    }
    double SeekAt(MouseEventArgs e)
    {
        var point=e.GetPosition(_ui.Seek);
        double ratio=Math.Clamp(point.X/Math.Max(1,_ui.Seek.ActualWidth),0,1);
        var pos=ratio*_duration;
        if(_dragSeek){ DrawLine(ratio); _ui.Elapsed.Text=ProgressText(pos); }
        _ui.PreviewTime.Text=PlaybackTime.Clock(pos);
        _ui.Preview.Visibility=Visibility.Visible;
        _ui.Preview.Margin=new Thickness(Math.Clamp(e.GetPosition(_ui.Scene).X-94,8,Math.Max(8,_ui.Scene.ActualWidth-202)),0,0,_ui.MenuBottom-6);
        if(!_prefs.Preview || _request.Private || Current.Path.StartsWith(@"\\") || _ui.Scene.ActualHeight<340)
        { _ui.Frame.Visibility=Visibility.Collapsed; return pos; }
        int sec=(int)pos;
        if(sec!=_previewSecond || _preview is null)
        {
            var ct=_load.Token;
            _preview??=new SeekPreview(Current.Path,(n,img)=>{
                if(!ct.IsCancellationRequested)Dispatcher.InvokeAsync(()=>{
                    if(!ct.IsCancellationRequested && n==_previewSecond)
                    { _ui.Frame.Source=img; _ui.Frame.Visibility=Visibility.Visible; }
                });
            });
            _ui.Frame.Visibility=Visibility.Collapsed;
            _previewSecond=sec;_preview.At(sec);
        }
        return pos;
    }

    void SetBoostRate(double rate)
    {
        // Close the interval at its original rate, as for a menu speed change.
        if(!_paused&&!_load.IsCancellationRequested)Sample(false);
        Core.Set("speed",rate);
    }
    void StopBoost()
    {
        _holdTimer.Stop();_held=Key.None;
        if(_boost && !_closed){SetBoostRate(_speed);_hideNotice=0;}
        _boost=false;
    }
    void ReleaseKey(object sender,KeyEventArgs e)
    {
        if(e.Key!=_held || _held==Key.None || _closed)return;
        var boost=_boost;
        StopBoost();
        if(!boost)Jump(Position+_prefs.Seek);
        e.Handled=true;
    }
    void HandleKey(object sender,KeyEventArgs e)
    {
        if(_closed || _mpv==null)return;
        if(e.Key==Key.Escape)
        {
            if(_capture.Dismiss()){e.Handled=true;return;}
            if(_binding!="") { _binding=""; Notify("已取消快捷键修改"); }
            else if(_menu!="")ClosePanel();
            else if(_full)Fullscreen();
            else if(_cinema)Cinema();
            else Close();
            e.Handled=true;return;
        }
        if(_capture.HandleKey(e))return;
        if(_binding!=""){ BindKey(e);return; }
        if(Keyboard.FocusedElement is TextBox || (Keyboard.Modifiers&ModifierKeys.Alt)!=0)return;
        if(_menu!="" && _ui.Panel.IsKeyboardFocusWithin &&
            e.Key is Key.Space or Key.Enter or Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End)
            return;
        var shortcut=KeyText(e);
        var action=_prefs.Keys.FirstOrDefault(kv=>kv.Value==shortcut).Key;
        if(action is null)return;
        e.Handled=true;
        if(e.IsRepeat && action is not ("后退" or "提高音量" or "降低音量"))return;
        if(!_loaded && action is not ("播放或暂停" or "上一集" or "下一集" or "全屏" or "画中画"))return;
        switch(action)
        {
            case "播放或暂停":TogglePause(); break;
            case "后退":Jump(Position-_prefs.Seek); break;
            case "快进": _held=e.Key;_holdTimer.Start(); break;
            case "提高音量":Volume(_prefs.Volume+5);break;
            case "降低音量":Volume(_prefs.Volume-5);break;
            case "静音":Core.Set("mute",_prefs.Muted=!Core.Flag("mute"));Notify(_prefs.Muted?"已静音":"已取消静音");break;
            case "全屏":Fullscreen();break;
            case "字幕开关":ToggleSub();break;
            case "上一集":Play(_index-1);break;
            case "下一集":Play(_index+1);break;
            case "上一帧":StepFrame(-1);break;
            case "下一帧":StepFrame(1);break;
            case "截图":Capture(false);break;
            case "降低倍速":SetSpeed(_speed-.1);break;
            case "提高倍速":SetSpeed(_speed+.1);break;
            case "正常速度":SetSpeed(1);break;
            case "画中画":RequestMini();break;
        }
    }
    static string KeyText(KeyEventArgs e) =>
        (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)?"Ctrl+":"")+
        (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)?"Shift+":"")+e.Key;
    void ShowControls()
    {
        _moved=Now;
        if(_visible)return;
        _visible=true;
        _ui.Cursor=Cursors.Arrow;
        Fade(true);
    }
    void HideControls()
    {
        _visible=false;
        _ui.Cursor=Cursors.None;
        Fade(false);
    }
    void Fade(bool on)
    {
        FitSubtitles();
        foreach(var view in new UIElement[]{_ui.Bar,_ui.Header})
        {
            view.IsHitTestVisible=on;
            view.BeginAnimation(OpacityProperty,new DoubleAnimation(on?1:0,TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation?170:0)));
        }
    }
    // Only lift unpositioned text. Explicit ASS coordinates, image subtitles and custom positions are left intact.
    void FitSubtitles()
    {
        if(!_loaded || _closed || _mpv==null || _frames.Holding) return;
        var codec=Core.Get("current-tracks/sub/codec");
        var pos=(int)_track.Position;
        if(codec is "subrip" or "srt" or "webvtt" or "mov_text" or "text" && _track.Position==100 && _visible )
            pos-=Math.Min(48,(int)Math.Ceiling((_ui.MenuBottom-8)*100/Math.Max(1,_ui.Scene.ActualHeight)));
        if(_subtitleRoom==pos && (int)Core.Number("sub-pos")==pos)return;
        Core.Set("sub-pos",_subtitleRoom=pos);
    }
    void Notify(string value,double duration=2)
    {
        _hideNotice=Now+duration;
        _ui.Toast.Visibility=Visibility.Visible;
        _ui.Notice.Text=value;
    }
}
