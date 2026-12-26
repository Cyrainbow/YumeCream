using System.IO;
using System.Windows;
using System.Diagnostics;
using System.Globalization;

namespace AnimeDesk;
public partial class App : Application
{
    internal const string ProductName="YumeCream";
    internal static Uri IconUri=>new("pack://application:,,,/Art/YumeCream.ico");
    static readonly Lazy<System.Windows.Media.Imaging.BitmapFrame> mark=new(()=>
        new System.Windows.Media.Imaging.IconBitmapDecoder(IconUri,
            System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation,
            System.Windows.Media.Imaging.BitmapCacheOption.OnDemand).Frames.MaxBy(frame=>frame.PixelWidth)!);
    internal static System.Windows.Media.Imaging.BitmapFrame Mark=>mark.Value;
    internal static string Root = "";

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
    internal static bool Portable, Test=false;
    FileStream? instance;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
#if !EMBED_MISANS
        if(e.Args is ["--setup-misans"]){
            ShutdownMode=ShutdownMode.OnExplicitShutdown;
            Shutdown(MiSansSetup.Run());
            return;
        }
#endif
        // Keep the multi-resolution ICO decoder so WPF can select both HICON sizes.
        Design.ApplicationMark=Mark;
        Ui.Palette("跟随系统");
#if PUBLIC_EDITION
        if(e.Args is ["--setup-playback"]){
            ShutdownMode=ShutdownMode.OnExplicitShutdown;
            Shutdown(PlaybackSetup.Ensure(null) ? 0 : 1);
            return;
        }
#endif
        Portable=File.Exists(Path.Combine(AppContext.BaseDirectory,"portable.flag"));
#if VERIFY
        Test=e.Args.Contains("--verify") && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ANIME_TEST_ROOT"));
#endif
        Root=Test ? Path.GetFullPath(Environment.GetEnvironmentVariable("ANIME_TEST_ROOT")!) :
             Portable ? Path.Combine(AppContext.BaseDirectory,"Data") :
             InstalledRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        try
        {
            if(new Uri(Path.GetFullPath(Root)).IsUnc || new DriveInfo(Path.GetPathRoot(Root)!).DriveType==DriveType.Network)
                throw new IOException("请将程序与活动数据库放在本地磁盘。媒体文件可以放在共享盘。");
            Directory.CreateDirectory(Root);
            instance=new FileStream(Path.Combine(Root,"running.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            DispatcherUnhandledException+=(_,args)=>{
                args.Handled=true;
                Failure("操作未完成",args.Exception);
                if(Test)Shutdown(2);
            };
            var window=new Shell();
            MainWindow=window;
            if(e.Args.Contains("--quiet-left"))window.PrepareQuietLaunch();
            window.Show();
        }
        catch(Exception ex){Failure("无法打开个人番剧库，请检查是否已在运行、目录可写且磁盘空间足够。",ex);Shutdown(1);}
    }
    internal static void Failure(string message,Exception e)
    {
        if(Test){File.AppendAllText(Path.Combine(Root,"verify.log"),message+" "+e+"\n");return;}
        DialogFrame.Alert(Current.Windows.OfType<Window>().FirstOrDefault(w=>w.IsActive),message+"\n\n"+e.GetBaseException().Message,ProductName);
    }
    protected override void OnExit(ExitEventArgs e){instance?.Dispose();base.OnExit(e);}
}
