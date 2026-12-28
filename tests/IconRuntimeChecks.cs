using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace AnimeDesk;

// Compiled only into a temporary verification build. The unmodified portable
// release is independently launched and queried by IconRuntimeChecks.py.
internal sealed partial class Shell
{
    [System.Runtime.InteropServices.DllImport("user32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    static extern nint FindWindow(string className,string? windowName);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern uint GetDpiForWindow(nint window);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern int GetSystemMetricsForDpi(int index,uint dpi);

    async Task Verify()
    {
        if (!profile.Test || !profile.Portable || !pref.Offline || pref.WatchFolders)
            throw new InvalidOperationException("An isolated, offline tray profile is required");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        EnsureTray();
        if (tray?.Icon == null || !tray.Visible || tray.Text != AppProfile.ProductName)
            throw new InvalidOperationException("NotifyIcon was not configured");
        // Capture the HICON passed to Shell_NotifyIcon, avoiding any alternate
        // image selection or scaling by System.Drawing.Icon.ToBitmap().
        var snapshot = Imaging.CreateBitmapSourceFromHIcon(tray.Icon.Handle,
            Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        // Explorer may live on a different screen, or be absent on a test desktop.
        var taskbar = FindWindow("Shell_TrayWnd", null);
        uint dpi = taskbar != 0 ? GetDpiForWindow(taskbar) : 0;
        if (dpi == 0) dpi = GetDpiForWindow(new WindowInteropHelper(this).Handle);
        int expected = Math.Max(16, GetSystemMetricsForDpi(49, dpi));
        if (snapshot.PixelWidth != expected || snapshot.PixelHeight != expected)
            throw new InvalidOperationException("NotifyIcon did not use a native small resolution");
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(snapshot));
        using (var stream = File.Create(Path.Combine(profile.Root, "notify-instance.png"))) png.Save(stream);
        Close();
    }
}
