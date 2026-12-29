using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using static AnimeDesk.Ui;

namespace AnimeDesk;

internal static class MiSansSetup
{
    // Optional installer entry. Never create a profile or change its settings.
    internal static int Run(string root)
    {
        try{
            Palette("跟随系统");
            if(Design.UsesMiSans)return 0;
            if(LocalMiSans.Current.Rejected){
                DialogFrame.Alert(null,"本机字体校验未通过。安装后可在「设置 → 关于」恢复默认字体，再重新下载。","小米 MiSans");
                return 1;
            }
            var settings=Store.SetupNetwork(root);
            using var transfer=new FontRetry(LocalMiSans.Current,settings);
            return Show(null,settings,transfer,null)==false?1:0;
        }catch(Exception ex) when(LocalMiSans.Recoverable(ex)||ex is IOException){return 1;}
    }

    internal static void Open(string link,Window owner)
    {
        try{Process.Start(new ProcessStartInfo(link){UseShellExecute=true});}
        catch(Exception ex) when(ex is System.ComponentModel.Win32Exception||LocalMiSans.Recoverable(ex)){
            DialogFrame.Alert(owner,"未能打开页面。可在小米 MiSans 官网的下载页查看字体和协议。","小米 MiSans");
        }
    }

    // True on success, false after a failed attempt, null when skipped.
    internal static bool? Show(Window? owner,Settings settings,FontRetry transfer,string? archive)
    {
        string? license=null;
        try{if(archive!=null)license=LocalMiSans.FindAgreement(archive);}
        catch(Exception ex) when(LocalMiSans.Recoverable(ex)){
            DialogFrame.Alert(owner,"无法读取该目录，请将压缩包和许可协议放到可读取的本机目录。");return false;
        }
        bool online=archive==null||license==null;
        if(online&&settings.Offline){
            DialogFrame.Alert(owner,archive==null?"当前为完全离线模式。可以导入本机的 MiSans.zip 和原版许可协议。":
                "完全离线时，请将小米官网的《MiSans字体知识产权许可协议.pdf》与 MiSans.zip 放在同一目录，再导入。");
            return false;
        }

        var dialog=new Window{
            Title="小米 MiSans",Owner=owner,Width=474,Background=B("Raised"),ResizeMode=ResizeMode.NoResize,
            WindowStartupLocation=owner==null?WindowStartupLocation.CenterScreen:WindowStartupLocation.CenterOwner,
            SizeToContent=SizeToContent.Height,ShowInTaskbar=owner==null
        };
        DialogFrame.Apply(dialog);
        string description=archive==null?
            "从小米官网下载三个原版字重和许可协议，通常约 16 MB，最多约 98 MB。网络不通时先用思源黑体，稍后自动重试并切换。可在「设置 → 关于」取消。":
            license==null?"从本机 ZIP 导入三个原版字重，并从小米官网下载许可协议（约 80 KB）。":
                "从本机 ZIP 导入三个原版字重和同目录的许可协议，全程离线。";
        var status=Txt("仅供 YumeCream 在本机使用，不安装到 Windows。",14,"Muted",false,true).Pad(0,10,0,4);
        bool? result=null;
        CancellationTokenSource? pending=null;
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
        Button accept=null!;
        accept=Btn(archive==null?"同意并下载":"同意并导入",Start,"","primary");
        var cancel=Btn("取消",dialog.Close).Pad(0,0,8,0);
        var link=Btn("查看许可协议",()=>Open(license??LocalMiSans.AgreementUrl,dialog),"","plain");
        actions.Children.Add(cancel);actions.Children.Add(accept);
        var body=Stack(Txt(description,15,"Text",false,true),status,
            Pair(link.LeftAlign(),actions).Pad(0,16,0,0)).Pad(24,0,24,20);
        dialog.Content=new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        dialog.Loaded+=(_,_)=>cancel.Focus();
        dialog.Closing+=(_,e)=>{
            if(pending==null)return;
            e.Cancel=true;
            status.Text="正在取消…";
            pending.Cancel();
        };
        async void Start()
        {
            if(pending!=null)return;
            using var request=new CancellationTokenSource();
            pending=request;
            accept.IsEnabled=false;
            status.Text=online?"正在连接小米官网…":"正在校验字体…";
            var progress=new Progress<int>(value=>{
                if(pending==request&&!request.IsCancellationRequested)
                    status.Text=value==100?"正在校验字体…":$"正在下载  {value}%";
            });
            try{
                var outcome=await transfer.AcquireAsync(archive,license,progress,request.Token);
                if(outcome==FontAttempt.Saved)result=true;
                else if(outcome==FontAttempt.Deferred)result=null;
                else throw new IOException();
            }catch(Exception ex) when(ex is OperationCanceledException or HttpRequestException||LocalMiSans.Recoverable(ex)){
                result=false;
                status.Text=ex switch{
                    InvalidDataException=>"文件与 MiSans 4.009 原版不符，已保留原来的字体。",
                    HttpRequestException or OperationCanceledException or EndOfStreamException=>"未能从小米官网下载。可稍后在「设置 → 关于」重试。",
                    InvalidOperationException=>"请在「网络与资料」检查代理地址，然后重试。",
                    _=>"未能保存字体，请检查本机文件和目录权限。"
                };
            }finally{
                pending=null;
                accept.IsEnabled=true;
            }
            if(request.IsCancellationRequested&&result!=true)result=null;
            if(result!=false)dialog.Close();
        }
        DialogFrame.ShowDecision(dialog);
        return result;
    }
}
