using System.IO;
using System.Windows.Media.Imaging;

namespace AnimeDesk;

// The decoder's temporary file can be deleted as soon as this method returns.
// Freeze allows the preview worker to hand its image to the UI thread.
internal static class FrameImage
{
    internal static BitmapImage Read(string path,int width=0)
    {
        using var stream=File.OpenRead(path);
        var img=new BitmapImage();
        img.BeginInit();img.CacheOption=BitmapCacheOption.OnLoad;
        img.StreamSource=stream;
        if(width>0)img.DecodePixelWidth=width;
        img.EndInit();
        img.Freeze();
        return img;
    }
}
