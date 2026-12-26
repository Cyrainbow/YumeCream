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
    async Task Verify()
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        EnsureTray();
        if (tray?.Icon == null || !tray.Visible || tray.Text != App.ProductName)
            throw new InvalidOperationException("NotifyIcon was not configured");
        // Capture the HICON passed to Shell_NotifyIcon, avoiding any alternate
        // image selection or scaling by System.Drawing.Icon.ToBitmap().
        var snapshot = Imaging.CreateBitmapSourceFromHIcon(tray.Icon.Handle,
            Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        int expected = GetSystemMetricsForDpi(49, GetDpiForWindow(new WindowInteropHelper(this).Handle));
        if (snapshot.PixelWidth != expected || snapshot.PixelHeight != expected)
            throw new InvalidOperationException("NotifyIcon did not use a native small resolution");
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(snapshot));
        using (var stream = File.Create(Path.Combine(App.Root, "notify-instance.png"))) png.Save(stream);
        Close();
    }
}
