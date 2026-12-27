using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static AnimeDesk.Ui;

namespace AnimeDesk;

public sealed partial class MetadataHub
{
    internal Action? ConnectionChanged {get;set;}
    static SharpText Hint(string text) => Txt(text,13,"Muted",false,true).Pad(0,5,0,6);
    static SharpText Title(string text) => Txt(text,19,"Text",true).Pad(0,10,0,12);

    static WrapPanel Options(params UIElement[] buttons)
    {
        var p=new WrapPanel();
        foreach(var b in buttons)
        {
            if(b is FrameworkElement f) f.Margin=new Thickness(0,4,8,4);
            p.Children.Add(b);
        }
        return p;
    }

    Window Dialog(string title,double width=670,double height=570,bool compact=false)
    {
        var win=new Window
        {
            Owner=owner,Title=title,ShowInTaskbar=false,Background=B("Base"),Foreground=B("Text"),
            Width=width,Height=height,
            MinWidth=380,MinHeight=280,WindowStartupLocation=WindowStartupLocation.CenterOwner
        };
        if(compact){
            win.MinHeight=0;
            win.SizeToContent=SizeToContent.Height;
            win.ResizeMode=ResizeMode.NoResize;
        }
        DialogFrame.Apply(win);
        return win;
    }

    FrameworkElement Switch(string label,bool value,Action<bool> set)
    {
        return Ui.SwitchControl(label,value,b=>{set(b);save();});
    }

    void Bulk(bool force,bool fromLibrary=false)
    {
        if(P.Offline){toast("当前为完全离线，可在网络设置中切换。");return;}
        var targets=state.Seasons.Where(BgmMerge.BatchEligible)
            .Where(x=>force?x.BangumiId>0:BgmMerge.Missing(x,root)).ToList();
        if(targets.Count==0){var note=force?"还没有匹配的季度。":"没有需要补全的番剧。";SetStatus(note);if(fromLibrary)toast(note);return;}
        var prompt=Dialog(force?"刷新已有资料":"补全缺失资料",535,450);
        var list=Stack();
        int shown=0;
        void ShowPage(){
            if(shown>0)list.Children.RemoveAt(list.Children.Count-1);
            foreach(var s in targets.Skip(shown).Take(50))
            {
                var title=s.BangumiId>0?"":BgmMerge.BatchQuery(s);
                var label=s.BangumiId>0?$"#{s.BangumiId}":title==""?"需手动匹配":"按片名";
                var item=Stack(Txt(s.Name,15,"Text",false,true));
                if(title!="" && title!=s.Name)item.Children.Add(Hint($"将搜索「{title}」"));
                list.Children.Add(Pair(item,Txt(label,13,"Muted").Pad(12,0,0,0)).Pad(0,7,0,7));
            }
            shown+=50;
            if(shown<targets.Count)list.Children.Add(Btn("查看更多",ShowPage,"","plain"));
        }
        ShowPage();
        var ok=Btn("开始更新",()=>prompt.DialogResult=true,"","primary");
        var top=Stack(Title($"将处理 {targets.Count} 季"),Hint("只向 Bangumi 发送片名或条目编号。"+
            (force?"刷新已有资料，保留手动锁定的内容。":"保留手动修改，无法确定的条目需手动匹配。")));
        var footer=Options(ok,Btn("取消",()=>prompt.Close()));
        var outer=new DockPanel{Margin=new Thickness(24,0,24,18)};
        DockPanel.SetDock(top,Dock.Top);DockPanel.SetDock(footer,Dock.Bottom);
        outer.Children.Add(top);outer.Children.Add(footer);outer.Children.Add(Scroll(list));
        prompt.Content=outer;
        if(prompt.ShowDialog()==true)
            _=RunAsync(ct=>BatchAsync(targets,force,false,ct));
    }

    public FrameworkElement NetworkSettings()
    {
        var mode=new WrapPanel();
        var address=Field(P.ProxyEndpoint);
        address.MaxLength=255;
        address.ToolTip="HTTP、HTTPS 或 SOCKS5，地址中不含用户名或密码";
        var message=Hint(statusText);
        var cancel=Btn("停止",Cancel);
        var actions=new StackPanel();
        FrameworkElement AutomaticSwitch(string title,bool enabled,Action<bool> set) =>
            Switch(title,enabled,b=>{set(b);if(!b && automaticJob)Cancel();});
        var switches=Stack(
            ImportModes(),
            AutomaticSwitch("自动更新放送日历",P.AutoCalendar,b=>P.AutoCalendar=b),
            AutomaticSwitch("自动更新当季发现",P.AutoDiscovery,b=>P.AutoDiscovery=b));
        var notices=Stack(
            Switch("本地发现新视频",P.NotifyLocal,b=>P.NotifyLocal=b),
            Switch("今日有放送安排",P.NotifyAiring,b=>P.NotifyAiring=b),
            Switch("即将完结",P.NotifyFinale,b=>P.NotifyFinale=b));
        var pending=new StackPanel();
        var count=Hint("");
        var apply=Btn("保存代理",()=>{
            if(!ApplyAddress())return;
            SetStatus("代理仅对本应用生效。");
        });
        var proxy=Stack(Hint("输入代理地址，例如 http://127.0.0.1:7890 或 socks5://127.0.0.1:1080"),
            Pair(address,apply.Pad(10,0,0,0)));
        bool ApplyAddress()
        {
            if(P.Offline || P.ProxyMode!="自定义")return true;
            string value=address.Text.Trim();
            if(!value.Contains("://"))value="http://"+value;
            if(!BangumiClient.ValidProxy(value))
            {
                SetStatus("请检查代理地址和端口，不要在地址中填写密码。");return false;
            }
            if(P.ProxyEndpoint!=value)
            {
                Cancel();
                P.ProxyEndpoint=value;
                ConnectionChanged?.Invoke();
                save();
            }
            address.Text=value;
            return true;
        }

        void DrawMode()
        {
            mode.Children.Clear();
            foreach(var kind in new[]{"系统","直连","自定义","完全离线"})
            {
                var label=kind switch{"系统"=>"跟随系统","直连"=>"直接连接","自定义"=>"自定义代理",_=>kind};
                var active=(P.Offline?"完全离线":P.ProxyMode)==kind;
                mode.Children.Add(Btn(label,()=>{
                    if(active)return;
                    P.Offline=kind=="完全离线";
                    if(!P.Offline)P.ProxyMode=kind;
                    Cancel();ConnectionChanged?.Invoke();save();DrawMode();
                    SetStatus(P.Offline?"已停止联网任务，仍可查看本地资料。":P.ProxyMode=="自定义"?"保存有效的代理地址后再连接。":"已切换连接方式。");
                },"",active?"selected":"").Pad(0,3,7,4));
            }
            proxy.Visibility=P.ProxyMode=="自定义"&&!P.Offline?Visibility.Visible:Visibility.Collapsed;
            switches.IsEnabled=!P.Offline;
            notices.Children[1].IsEnabled=notices.Children[2].IsEnabled=!P.Offline;
        }
        var test=Btn("测试 Bangumi 连接",()=>{if(ApplyAddress())TestConnection(false);},"\uE774");
        actions.Children.Add(Options(test,Btn("补全缺失资料",()=>{if(ApplyAddress())Bulk(false);},"","primary"),
            Btn("刷新已有资料",()=>{if(ApplyAddress())Bulk(true);})));
        var body=Stack(
            Panel(Stack(Txt("连接方式",17,"Text",true),Hint("适用于 Bangumi 和已同意的小米字体下载，不影响系统或其他软件。"),mode,proxy,
                actions.Pad(0,10,0,0),Pair(message,cancel),count,pending),Design.Sheet,18),
            Panel(Stack(Txt("自动联网",17,"Text",true),
                Hint("只发送整理后的片名或条目编号。完全离线或隐私观看时暂停自动请求。"),switches),Design.Sheet,18).Pad(0,14,0,0),
            Panel(Stack(Txt("桌面通知",17,"Text",true),Hint("只在应用运行期间生效。放送与完结提醒依赖放送日历，不代表本地已有视频。"),notices),Design.Sheet,18).Pad(0,14,0,0));
        int visible=20;
        void Status()
        {
            message.Text=statusText;
            message.Visibility=string.IsNullOrWhiteSpace(statusText)?Visibility.Collapsed:Visibility.Visible;
            cancel.Visibility=job!=null?Visibility.Visible:Visibility.Collapsed;
            actions.IsEnabled=!P.Offline && job==null;
            if(job!=null)return;
            var eligible=state.Seasons.Where(BgmMerge.BatchEligible).ToList();
            count.Text=$"已匹配 {eligible.Count(x=>x.BangumiId>0)} / {eligible.Count} 季　·　待确认 {eligible.Count(x=>x.NeedsMatch)} 季";
            pending.Children.Clear();
            var waiting=eligible.Where(x=>x.NeedsMatch).Take(visible+1).ToList();
            foreach(var s in waiting.Take(visible))
                pending.Children.Add(Pair(Txt(s.Name,14),Btn("手动匹配",()=>Match(s),"","plain")));
            if(waiting.Count>visible)pending.Children.Add(Btn("查看更多",()=>{visible+=20;Status();},"","plain"));
        }
        body.Loaded+=(_,_)=>{StatusChanged-=Status;StatusChanged+=Status;Status();};
        body.Unloaded+=(_,_)=>StatusChanged-=Status;
        DrawMode();Status();
        return body.Pad(0,0,12,10);
    }
}
