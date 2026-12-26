#if PUBLIC_EDITION
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using static AnimeDesk.Ui;

namespace AnimeDesk;

internal static class PlaybackSetup
{
    // The installer can call this before the library and its exclusive lock exist.
    internal static bool Ensure(Window? owner, Settings? settings=null)
    {
        if(LocalPlayerCore.TryLoad(out var error))return true;
        settings??=new Settings();
        bool offline=settings.Offline;
        var dlg=new Window {
            Title="准备内置播放器", Width=502, Background=B("Raised"),
            SizeToContent=SizeToContent.Height, ResizeMode=ResizeMode.NoResize,
            ShowInTaskbar=owner==null,WindowStartupLocation=WindowStartupLocation.CenterScreen
        };
        if(owner?.IsVisible==true) {
            dlg.Owner=owner;
            dlg.WindowStartupLocation=WindowStartupLocation.CenterOwner;
        }
        DialogFrame.Apply(dlg);
        using var stop=new CancellationTokenSource();
        var status=Txt(LocalPlayerCore.IsReady?error:"只需配置一次，以后断网也能播放。",14,"Muted",false,true);
        bool busy=false;
        Button download=null!,browse=null!;
        browse=Btn("从本机导入",Browse,"\uE8E5");
        download=Btn("下载并启用",()=>_ = Prepare(null),"\uE896","primary");
        var actions=new WrapPanel { HorizontalAlignment=HorizontalAlignment.Right };
        actions.Children.Add(Btn("取消",dlg.Close,"","plain").Pad(0,4,8,0));
        actions.Children.Add(browse.Pad(0,4,8,0));
        if(!offline)actions.Children.Add(download.Pad(0,4,0,0));
        var info=Btn("查看下载来源",()=>{
            try{ Process.Start(new ProcessStartInfo("https://github.com/shinchiro/mpv-winbuild-cmake/releases/tag/20261210"){UseShellExecute=true}); }
            catch {status.Text="浏览器未能打开，可在程序目录的 THIRD-PARTY.md 中查看下载地址。";}
        },"","plain");
        info.HorizontalAlignment=HorizontalAlignment.Left;
        if(offline)info.Visibility=Visibility.Collapsed;
        info.Padding=new(0,3,10,3);
        var content=Stack(
            Txt(offline?"当前为完全离线模式。可导入本机的播放组件压缩包或已支持的自编内核。":
                "从 GitHub 获取 shinchiro 提供的 Windows 版 libmpv，约 31 MB。确认下载后，会在本机校验并启用这个第三方组件。",15,"Text",false,true),
            info, status.Pad(0,6,0,18),actions);
        dlg.Content=new ScrollViewer {Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Margin=new(24,0,24,22)};
        dlg.Closing+=(_,e)=>{
            if(!busy)return;
            e.Cancel=true;
            stop.Cancel();
            status.Text="正在取消…";
        };
        return dlg.ShowDialog()==true;

        void Browse()
        {
            var chooser=new OpenFileDialog {
                Title="选择已下载的播放组件或自编内核目录中的 libmpv-2.dll",
                Filter="已支持的播放组件|*.7z;libmpv-2.dll",CheckFileExists=true,Multiselect=false
            };
            if(chooser.ShowDialog(dlg)==true)_=Prepare(chooser.FileName);
        }
        async Task Prepare(string? file)
        {
            if(busy)return;
            busy=true;
            var token=stop.Token;
            download.IsEnabled=browse.IsEnabled=false;
            status.Text=file==null?"正在连接 GitHub…":"正在校验本机文件…";
            var progress=new Progress<int>(n=>{
                if(!token.IsCancellationRequested && !download.IsEnabled)
                    status.Text=n>=100?"正在校验播放组件…":$"正在下载  {n}%";
            });
            try {
                if(file==null){
                    if(offline||settings.Offline)return;
                    if(settings.ProxyMode is not ("系统" or "自定义" or "直连") ||
                       settings.ProxyMode=="自定义"&&!BangumiClient.ValidProxy(settings.ProxyEndpoint)){
                        status.Text="请先检查「网络与资料」中的代理设置。";
                        return;
                    }
                    var route=settings.ProxyMode=="自定义"?new WebProxy(new Uri(settings.ProxyEndpoint),false):null;
                    await LocalPlayerCore.DownloadAsync(progress,token,settings.ProxyMode!="直连",route);
                }
                else await LocalPlayerCore.ImportAsync(file,token);
                if(token.IsCancellationRequested)return;
                if(LocalPlayerCore.TryLoad(out var reason)){
                    busy=false;
                    dlg.DialogResult=true;
                }
                else status.Text=reason;
            } catch(Exception ex) when(ex is OperationCanceledException or TimeoutException) {
                if(!token.IsCancellationRequested)status.Text="连接超时。可以稍后再试，或从本机导入。";
            } catch(InvalidDataException) {
                status.Text="文件与支持的版本不符。请用上方来源的原版文件或本项目已核验的自编内核。";
            } catch(Exception) {
                status.Text=file==null?"下载或校验未完成。请检查网络，也可从本机导入。":"未能导入，请检查文件版本、读取权限和可用空间。";
            } finally {
                busy=false;
                download.IsEnabled=browse.IsEnabled=true;
                if(token.IsCancellationRequested)dlg.Close();
            }
        }
    }
}
#endif
