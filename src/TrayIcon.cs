using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace AnimeDesk;

internal sealed partial class Shell
{
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    static extern nint FindWindow(string className,string? windowName);
    [DllImport("user32.dll")]
    static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")]
    static extern int GetSystemMetricsForDpi(int index,uint dpi);

    // The notification area can be on a different monitor than the player.
    // Import the native small icon for its actual pixel size, independent of UI zoom.
    void RefreshTrayIcon()
    {
        if(tray==null)return;
        var taskbar=FindWindow("Shell_TrayWnd",null);
        uint dpi=taskbar!=0?GetDpiForWindow(taskbar):0;
        if(dpi==0)dpi=(uint)Math.Round(VisualTreeHelper.GetDpi(this).PixelsPerInchX);
        const int SM_CXSMICON=49;
        int pixels=Math.Max(16,GetSystemMetricsForDpi(SM_CXSMICON,dpi));
        var old=tray.Icon;
        if(old?.Width==pixels)return;
        using var source=Application.GetResourceStream(App.IconUri).Stream;
        tray.Icon=new System.Drawing.Icon(source,pixels,pixels);
        old?.Dispose();
    }

    void RemoveTray()
    {
        if(tray==null)return;
        var icon=tray.Icon;
        tray.Dispose();
        tray=null;
        icon?.Dispose();
    }
}
