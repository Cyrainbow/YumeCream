using System.Windows;
using System.Windows.Controls;
using static AnimeDesk.Ui;
using static AnimeDesk.MetadataVisuals;

namespace AnimeDesk;

internal sealed class NetworkSettingsPage(NetworkSettingsViewModel network,MetadataJobs jobs,
    MetadataBatchDialog batch,Action<Season> match)
{
    FrameworkElement Switch(string label,MetadataOption setting)
    {
        var box=Ui.SwitchControl(label,network.Enabled(setting));
        box.Click+=(_,_)=>{
            if(!network.SetOption(setting,box.IsChecked==true,jobs.Automatic))
                box.IsChecked=network.Enabled(setting);
        };
        return box;
    }

    FrameworkElement ImportModes()
    {
        var row=new WrapPanel();
        var help=Hint("");
        void Draw()
        {
            int mode=network.ImportMode;
            row.Children.Clear();
            string[] choices=["仅手动","导入时补全","定期更新"];
            for(int i=0;i<choices.Length;i++){
                int selected=i;
                row.Children.Add(Btn(choices[i],()=>{
                    if(jobs.ChooseImportMode(selected))Draw();
                },"",mode==i?"selected":"").Pad(0,4,7,2));
            }
            help.Text=network.ImportDescription;
        }
        Draw();
        return Stack(row,help).Pad(0,4,0,6);
    }

    public FrameworkElement Build()
    {
        var mode=new WrapPanel();
        var address=Field(network.ProxyAddress);
        address.MaxLength=255;
        address.ToolTip="HTTP、HTTPS 或 SOCKS5，地址中不含用户名或密码";
        var message=Hint(jobs.Activity);
        var cancel=Btn("停止",jobs.Cancel);
        var actions=new StackPanel();
        var switches=Stack(
            ImportModes(),
            Switch("自动更新放送日历",MetadataOption.Calendar),
            Switch("自动更新当季发现",MetadataOption.Discovery));
        var notices=Stack(
            Switch("本地发现新视频",MetadataOption.NewFile),
            Switch("今日有放送安排",MetadataOption.Airing),
            Switch("即将完结",MetadataOption.Finale));
        var pending=new StackPanel();
        var count=Hint("");
        var apply=Btn("保存代理",()=>{
            if(!ApplyAddress())return;
            jobs.SetStatus("代理仅对本应用生效。");
        });
        var proxy=Stack(Hint("输入代理地址，例如 http://127.0.0.1:7890 或 socks5://127.0.0.1:1080"),
            Pair(address,apply.Pad(10,0,0,0)));
        bool ApplyAddress()
        {
            if(!network.ApplyProxy(address.Text))return false;
            if(network.ShowProxy)address.Text=network.ProxyAddress;
            return true;
        }

        void DrawMode()
        {
            mode.Children.Clear();
            foreach(var kind in new[]{"系统","直连","自定义","完全离线"})
            {
                var label=kind switch{"系统"=>"跟随系统","直连"=>"直接连接","自定义"=>"自定义代理",_=>kind};
                var active=network.Mode==kind;
                mode.Children.Add(Btn(label,()=>{
                    if(active)return;
                    network.ChooseMode(kind);
                    DrawMode();
                },"",active?"selected":"").Pad(0,3,7,4));
            }
            proxy.Visibility=network.ShowProxy?Visibility.Visible:Visibility.Collapsed;
            switches.IsEnabled=!network.Offline;
            notices.Children[1].IsEnabled=notices.Children[2].IsEnabled=!network.Offline;
        }
        var test=Btn("测试 Bangumi 连接",()=>{if(ApplyAddress())_=jobs.TestConnectionAsync(false);},"\uE774");
        actions.Children.Add(Options(test,Btn("补全缺失资料",()=>{if(ApplyAddress())batch.Show(false);},"","primary"),
            Btn("刷新已有资料",()=>{if(ApplyAddress())batch.Show(true);})));
        var body=Stack(
            Panel(Stack(Txt("连接方式",17,"Text",true),Hint("适用于 Bangumi 和已同意的小米字体下载，不影响系统或其他软件。"),mode,proxy,
                actions.Pad(0,10,0,0),Pair(message,cancel),count,pending),Design.Sheet,18),
            Panel(Stack(Txt("自动联网",17,"Text",true),
                Hint("只发送整理后的片名或条目编号。完全离线或隐私观看时暂停自动请求。"),switches),Design.Sheet,18).Pad(0,14,0,0),
            Panel(Stack(Txt("桌面通知",17,"Text",true),Hint("只在应用运行期间生效。放送与完结提醒依赖放送日历，不代表本地已有视频。"),notices),Design.Sheet,18).Pad(0,14,0,0));
        int visible=20;
        void Status()
        {
            message.Text=jobs.Activity;
            message.Visibility=string.IsNullOrWhiteSpace(jobs.Activity)?Visibility.Collapsed:Visibility.Visible;
            cancel.Visibility=jobs.Busy?Visibility.Visible:Visibility.Collapsed;
            actions.IsEnabled=!network.Offline && !jobs.Busy;
            if(jobs.Busy)return;
            var page=network.PendingPage(visible);
            count.Text=page.Summary;
            pending.Children.Clear();
            foreach(var s in page.Pending)
                pending.Children.Add(Pair(Txt(s.Name,14),Btn("手动匹配",()=>match(s),"","plain")));
            if(page.More)pending.Children.Add(Btn("查看更多",()=>{visible+=20;Status();},"","plain"));
        }
        body.Loaded+=(_,_)=>{jobs.StatusChanged-=Status;jobs.StatusChanged+=Status;Status();};
        body.Unloaded+=(_,_)=>jobs.StatusChanged-=Status;
        DrawMode();Status();
        return body.Pad(0,0,12,10);
    }
}
