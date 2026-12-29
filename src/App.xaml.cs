using System.IO;
using System.Windows;
using System.Diagnostics;
using System.Globalization;

namespace AnimeDesk;
public partial class App : Application
{
    bool Test=false;
    bool reportingError;
    string Root="";
    FileStream? instance;
    protected override void OnStartup(StartupEventArgs e)
    {
        ShutdownMode=ShutdownMode.OnExplicitShutdown;
        base.OnStartup(e);
        Design.ApplicationMark=AppProfile.Mark;
        if(e.Args is ["--setup-misans" or "--setup-font"]){
            Shutdown(MiSansSetup.Run(AppProfile.InstalledRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))));
            return;
        }
        // Keep the multi-resolution ICO decoder so WPF can select both HICON sizes.
        Ui.Palette("跟随系统");
        var Portable=File.Exists(Path.Combine(AppContext.BaseDirectory,"portable.flag"));
#if VERIFY
        Test=e.Args.Contains("--verify") && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ANIME_TEST_ROOT"));
#endif
        Root=Test ? Path.GetFullPath(Environment.GetEnvironmentVariable("ANIME_TEST_ROOT")!) :
             Portable ? Path.Combine(AppContext.BaseDirectory,"Data") :
             AppProfile.InstalledRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        try
        {
            if(new Uri(Path.GetFullPath(Root)).IsUnc || new DriveInfo(Path.GetPathRoot(Root)!).DriveType==DriveType.Network)
                throw new IOException("请将程序与活动数据库放在本地磁盘。媒体文件可以放在共享盘。");
            Directory.CreateDirectory(Root);
            instance=new FileStream(Path.Combine(Root,"running.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            DispatcherUnhandledException+=(_,args)=>{
                args.Handled=true;
                if(reportingError)return;
                reportingError=true;
                try{
                    Failure("操作未完成",args.Exception);
                    if(Test)Shutdown(2);
                }finally{reportingError=false;}
            };
            var window=new Shell(new AppProfile(Root,Portable,Test));
            MainWindow=window;
            ShutdownMode=ShutdownMode.OnMainWindowClose;
            if(e.Args.Contains("--quiet-left"))window.PrepareQuietLaunch();
            window.Show();
        }
        catch(Exception ex){Failure("无法打开个人番剧库，请检查是否已在运行、目录可写且磁盘空间足够。",ex);Shutdown(1);}
    }
    void Failure(string message,Exception e)
    {
        if(Test){File.AppendAllText(Path.Combine(Root,"verify.log"),message+" "+e+"\n");return;}
        DialogFrame.Alert(Current.Windows.OfType<Window>().FirstOrDefault(w=>w.IsActive),message+"\n\n"+e.GetBaseException().Message,AppProfile.ProductName);
    }
    protected override void OnExit(ExitEventArgs e){instance?.Dispose();base.OnExit(e);}
}
