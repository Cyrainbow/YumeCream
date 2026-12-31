using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace AnimeDesk;

internal sealed partial class Shell
{
    const double FrameRadius = Design.Window;

    // Opt-in maintenance relaunch. Normal launches still honour the user's saved screen.
    internal void PrepareQuietLaunch()
    {
        ShowActivated=false;
        var screens=System.Windows.Forms.Screen.AllScreens;
        if(screens.Length<2)return;
        var area=screens.MinBy(s=>s.WorkingArea.Left)!.WorkingArea;
        WindowStartupLocation=WindowStartupLocation.Manual;
        if(WindowState==WindowState.Maximized)WindowState=WindowState.Normal;
        SourceInitialized+=(_,_)=>PlaceOnScreen(area);
    }

    void PlaceOnScreen(System.Drawing.Rectangle area)
    {
        var hwnd=new WindowInteropHelper(this).Handle;
        Bounds rect;
        // The saved WPF position is in logical units and drifts on mixed-DPI relaunch.
        // Always centre this explicit maintenance launch in physical pixels.
        // Move before Show. WM_DPICHANGED can resize the frame when crossing monitors.
        const uint noSizeZOrderOrActivate=0x15;
        SetWindowPos(hwnd,0,area.Left,area.Top,0,0,noSizeZOrderOrActivate);
        if(GetWindowRect(hwnd,out rect)){
            int w=Math.Min(area.Width,rect.Right-rect.Left),h=Math.Min(area.Height,rect.Bottom-rect.Top);
            SetWindowPos(hwnd,0,area.Left+(area.Width-w)/2,area.Top+(area.Height-h)/2,w,h,0x14);
        }
    }
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint hwnd,out Bounds rect);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int w,int h,uint flags);
    void ConfigureFrame()
    {
        // The transparent surface belongs to the library only. Video continues
        // to render into a separate native child window in the playback host.
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        WindowChrome.SetWindowChrome(this, new WindowChrome {
            CaptionHeight=44, ResizeBorderThickness=new(7), GlassFrameThickness=new(0),
            UseAeroCaptionButtons=false
        });
        var edge=new SoftBorder {
            BorderThickness=new(1), IsHitTestVisible=false
        };
        edge.SetResourceReference(SoftBorder.BorderBrushProperty,"WindowEdge");
        stage.Children.Add(edge);
        void ApplyShape() {
            if(WindowState==WindowState.Minimized)return;
            bool rounded=WindowState==WindowState.Normal;
            edge.Visibility=rounded?Visibility.Visible:Visibility.Collapsed;
            edge.CornerRadius=new(FrameRadius);
            stage.Clip=rounded ? SoftBorder.Outline(stage.RenderSize,FrameRadius) : null;
        }
        stage.SizeChanged+=(_,_)=>ApplyShape();
        StateChanged+=(_,_)=>ApplyShape();
        SourceInitialized+=(_,_)=>{
            if(SystemParameters.ClientAreaAnimation)stage.Opacity=0;
            var source=(HwndSource)PresentationSource.FromVisual(this)!;
            source.AddHook(RespectTaskbar);
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Bounds { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct DisplayInfo { public int Size;public Bounds Monitor,Work; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)]
    struct MinMaxInfo { public System.Drawing.Point Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize; }
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint hwnd,uint flags);
    [DllImport("user32.dll",EntryPoint="GetMonitorInfoW")] static extern bool GetMonitorInfo(nint monitor, ref DisplayInfo info);

    // Borderless windows have no standard frame to extend beyond the work area.
    // Win32 gives both rectangles in physical pixels even on a scaled monitor.
    nint RespectTaskbar(nint hwnd,int msg,nint wParam,nint lParam,ref bool handled)
    {
        const int WM_GETMINMAXINFO=0x24;
        if(msg is 0x007E or 0x001A && tray!=null)Dispatcher.InvokeAsync(RefreshTrayIcon); // Display or scale changed.
        if(msg!=WM_GETMINMAXINFO)return 0;
        var info=new DisplayInfo{Size=Marshal.SizeOf<DisplayInfo>()};
        if(!GetMonitorInfo(MonitorFromWindow(hwnd,2),ref info))return 0;
        var limits=Marshal.PtrToStructure<MinMaxInfo>(lParam);
        var area=galleryFullScreen?info.Monitor:info.Work;
        limits.MaxPosition=new(area.Left-info.Monitor.Left,area.Top-info.Monitor.Top);
        limits.MaxSize=new(area.Right-area.Left,area.Bottom-area.Top);
        var dpi=VisualTreeHelper.GetDpi(this);
        limits.MinTrackSize=new((int)Math.Ceiling(MinWidth*dpi.DpiScaleX),(int)Math.Ceiling(MinHeight*dpi.DpiScaleY));
        Marshal.StructureToPtr(limits,lParam,false);
        handled=true;
        return 0;
    }
}
