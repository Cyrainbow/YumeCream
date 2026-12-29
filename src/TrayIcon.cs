using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Forms=System.Windows.Forms;

namespace AnimeDesk;

internal sealed class TrayIcon(Visual owner,Action restore,Action quitApp,Action onBalloonClosed,
    Func<bool> hasMini,Func<bool> hidden,Action<string> send) : IDisposable
{
    ContextMenu? trayMenu;
    internal Forms.NotifyIcon? Icon=>tray;
    Forms.NotifyIcon? tray;

    internal void CloseMenu(){if(trayMenu!=null)trayMenu.IsOpen=false;}
    public void Show()
    {
        if(tray!=null)return;
        tray=new Forms.NotifyIcon{Text=AppProfile.ProductName};
        RefreshTrayIcon();
        tray.Visible=true;
        var menu=trayMenu=new ContextMenu{Placement=PlacementMode.MousePoint};
        var show=new MenuItem{Header=new SharpText{Text="打开 "+AppProfile.ProductName}};
        var quit=new MenuItem{Header=new SharpText{Text="退出"}};
        AutomationProperties.SetName(show,"打开番剧库");
        AutomationProperties.SetName(quit,"退出");
        show.Click+=(_,_)=>restore();
        quit.Click+=(_,_)=>quitApp();
        var unlock=new MenuItem{Header=new SharpText{Text="关闭鼠标穿透"}};
        var normal=new MenuItem{Header=new SharpText{Text="返回普通播放器"}};
        normal.Click+=(_,_)=>{if(!hidden())send("return");};
        unlock.Click+=(_,_)=>send("release");
        menu.Opened+=(_,_)=>{
            if(PresentationSource.FromVisual(menu) is HwndSource popup)SetForegroundWindow(popup.Handle);
            normal.Visibility=hasMini()&&!hidden()?Visibility.Visible:Visibility.Collapsed;
            unlock.Visibility=hasMini()?Visibility.Visible:Visibility.Collapsed;
            if(show.Header is SharpText text)text.Text=hasMini()||hidden()?"恢复窗口":"打开 "+AppProfile.ProductName;
        };
        menu.Items.Add(show);menu.Items.Add(normal);menu.Items.Add(unlock);menu.Items.Add(quit);
        tray.MouseUp+=(_,e)=>{if(e.Button==Forms.MouseButtons.Right)menu.IsOpen=true;};
        tray.DoubleClick+=(_,_)=>restore();
        tray.BalloonTipClosed+=(_,_)=>{onBalloonClosed();};
    }

    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    static extern nint FindWindow(string className,string? windowName);
    [DllImport("user32.dll")]
    static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")]
    static extern int GetSystemMetricsForDpi(int index,uint dpi);

    // The notification area can be on a different monitor than the player.
    // Import the native small icon for its actual pixel size, independent of UI zoom.
    internal void RefreshTrayIcon()
    {
        if(tray==null)return;
        var taskbar=FindWindow("Shell_TrayWnd",null);
        uint dpi=taskbar!=0?GetDpiForWindow(taskbar):0;
        if(dpi==0)dpi=(uint)Math.Round(VisualTreeHelper.GetDpi(owner).PixelsPerInchX);
        const int SM_CXSMICON=49;
        int pixels=Math.Max(16,GetSystemMetricsForDpi(SM_CXSMICON,dpi));
        var old=tray.Icon;
        if(old?.Width==pixels)return;
        using var source=Application.GetResourceStream(AppProfile.IconUri).Stream;
        tray.Icon=new System.Drawing.Icon(source,pixels,pixels);
        old?.Dispose();
    }

    public void Dispose()
    {
        if(tray==null)return;
        if(trayMenu!=null){trayMenu.IsOpen=false;trayMenu=null;}
        var icon=tray.Icon;
        tray.Dispose();
        tray=null;
        icon?.Dispose();
    }
}
