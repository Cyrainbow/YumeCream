using System.IO;

namespace AnimeDesk;

internal sealed record AppProfile(string Root,bool Portable,bool Test)
{
    internal const string ProductName="YumeCream";
    internal static Uri IconUri=>new("pack://application:,,,/Art/YumeCream.ico");
    static readonly Lazy<System.Windows.Media.Imaging.BitmapFrame> mark=new(()=>
        new System.Windows.Media.Imaging.IconBitmapDecoder(IconUri,
            System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation,
            System.Windows.Media.Imaging.BitmapCacheOption.OnDemand).Frames.MaxBy(frame=>frame.PixelWidth)!);
    internal static System.Windows.Media.Imaging.BitmapFrame Mark=>mark.Value;

    // Upgrades share the existing library and its exclusive lock. Never move
    // a database while a previous installation may still be using it.
    internal static string InstalledRoot(string local)
    {
        var current=Path.Combine(local,ProductName);
        var previous=Path.Combine(local,"AnimeDesk");
        static bool HasProfile(string path)=>File.Exists(Path.Combine(path,"library.sqlite3"))
            || File.Exists(Path.Combine(path,".restore-pending.json"));
        return !HasProfile(current)&&HasProfile(previous)?previous:current;
    }
}
