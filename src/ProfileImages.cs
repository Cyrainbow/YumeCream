using System.IO;
using System.Windows.Media.Imaging;

namespace AnimeDesk;

// Instance-scoped cache. Never resolve a library path against another profile.
internal sealed class ProfileImages(string root)
{
    readonly string directory=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

    internal string Local(string path)
    {
        var full=Path.GetFullPath(path,directory);
        var relative=Path.GetRelativePath(directory,full);
        if(Path.IsPathRooted(path)||Path.IsPathRooted(relative)||relative==".."||
            relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal))
            throw new InvalidDataException("图片路径超出资料目录。");
        return full;
    }

    readonly Dictionary<string,(long Size,long Stamp,WeakReference<BitmapImage> Image)> bitmaps = new();
    internal BitmapImage? Picture(string? path,int width=480)
    {
        if(string.IsNullOrWhiteSpace(path))return null;
        var k=path+":"+width;
        try
        {
            var real=Local(path);
            var file=new FileInfo(real);
            if(!file.Exists){bitmaps.Remove(k);return null;}
            // A restored relative path must not escape through a directory link.
            for(var part=real;part!=null&&!part.Equals(directory,StringComparison.OrdinalIgnoreCase);part=Path.GetDirectoryName(part))
                if(File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint))return null;
            var stamp=file.LastWriteTimeUtc.Ticks;
            if(bitmaps.TryGetValue(k,out var entry)&&entry.Size==file.Length&&entry.Stamp==stamp
                &&entry.Image.TryGetTarget(out var pic))return pic;
            var img=new BitmapImage();
            img.BeginInit();img.CacheOption=BitmapCacheOption.OnLoad;img.DecodePixelWidth=width;
            using var stream=new FileStream(real,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            img.StreamSource=stream;img.EndInit();
            img.Freeze();
            if(bitmaps.Count>=320){
                foreach(var key in bitmaps.Keys.Where(n=>!bitmaps[n].Image.TryGetTarget(out _)).ToArray())bitmaps.Remove(key);
                if(bitmaps.Count>=320)bitmaps.Remove(bitmaps.Keys.First());
            }
            bitmaps[k]=(file.Length,stamp,new(img));return img;
        }catch{bitmaps.Remove(k);return null;}
    }
}
