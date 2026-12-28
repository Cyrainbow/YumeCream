using System.Windows;
using System.Windows.Controls;
using static AnimeDesk.Ui;
using static AnimeDesk.MetadataVisuals;

namespace AnimeDesk;

internal sealed class LibraryMetadata(Window owner,NetworkSettingsViewModel network,MetadataJobs jobs,
    MetadataBatchDialog batch,Action<Season> open,Action<Season> match,Action openNetwork)
{
    internal FrameworkElement LibraryNotice(double width)
    {
        var host=new ContentControl{HorizontalContentAlignment=HorizontalAlignment.Stretch};
        void Update()
        {
            if(jobs.OfferImport){
                var intro=Stack(Txt("导入后，自动补全番剧资料？",16,"Text",true,true),
                    Hint("向 Bangumi 发送片名或条目编号，获取封面、简介和剧集。连接失败就暂停。"));
                var buttons=Row(Btn("仅手动",()=>jobs.ChooseImportMode(0),"","plain").Pad(0,0,8,0),
                    Btn("开启自动补全",()=>jobs.ChooseImportMode(1),"","primary"));
                FrameworkElement content=width<740?Stack(intro,buttons.Pad(0,7,0,0)):Pair(intro,buttons.Pad(16,0,0,0));
                host.Content=Panel(content).Pad(0,0,0,18);
            }else if(jobs.Busy && jobs.Publishing){
                host.Content=Pair(Txt(jobs.Activity,13,"Muted",false,true),Btn("停止",jobs.Cancel,"","plain")).Pad(0,0,0,12);
            }else host.Content=null;
        }
        host.Loaded+=(_,_)=>{jobs.StatusChanged-=Update;jobs.StatusChanged+=Update;Update();};
        host.Unloaded+=(_,_)=>jobs.StatusChanged-=Update;
        Update();
        return host;
    }

    internal void LibraryTools()
    {
        var body=Stack();
        var win=Dialog(owner,"Bangumi 资料",395,compact:true);
        win.Content=Scroll(body.Pad(18,0,18,18));
        void RowAction(string label,string icon,Action action,bool enabled=true,string? badge=null)
        {
            var b=Btn(label,()=>{win.Close();action();},icon,"plain");
            b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            b.Content=Pair(Row(Glyph(icon,16),Txt(label,15).Pad(12,0,0,0)),
                badge==null?Glyph("\uE76C",12,"Muted"):Txt(badge,14,"Muted"));
            b.Padding=new(12,11,12,11);
            b.IsEnabled=enabled;
            body.Children.Add(b.Pad(0,1,0,1));
        }
        void Update()
        {
            body.Children.Clear();
            if(jobs.Busy){
                body.Children.Add(Hint(jobs.Activity).Pad(12,4,12,10));
                RowAction("停止更新","\uE71A",jobs.Cancel);
                return;
            }
            int waiting=network.Pending().Count();
            if(network.Offline)body.Children.Add(Hint("当前为完全离线，仅显示本地资料。").Pad(12,4,12,10));
            else if(jobs.RateLimited)body.Children.Add(Hint($"请求已暂停，请在 {jobs.RetryAfterUtc.ToLocalTime():MM-dd HH:mm} 后再试。").Pad(12,4,12,10));
            else if(jobs.CoolingDown)body.Children.Add(Hint("自动补全已暂停。网络恢复后可手动补全。").Pad(12,4,12,10));
            bool canSend=!network.Offline&&!jobs.RateLimited;
            RowAction("补全缺失资料","\uE896",()=>batch.Show(false,true),canSend);
            RowAction("刷新已有资料","\uE72C",()=>batch.Show(true,true),canSend);
            RowAction("资料待确认","\uE8A1",ReviewMatches,waiting>0,waiting.ToString());
            RowAction("测试连接","\uE774",()=>_=jobs.TestConnectionAsync(true),canSend);
            if(network.Offline)RowAction("网络设置","\uE713",()=>openNetwork());
        }
        Update();
        jobs.StatusChanged+=Update;
        win.Closed+=(_,_)=>jobs.StatusChanged-=Update;
        DialogFrame.ShowFlyout(win);
    }

    void ReviewMatches()
    {
        var pending=network.Pending().ToList();
        var list=Stack(Hint("选择一部番剧，核对后再关联 Bangumi 资料。"));
        var win=Dialog(owner,"资料待确认",490,465);
        int shown=0;
        void More(){
            if(shown>0)list.Children.RemoveAt(list.Children.Count-1);
            foreach(var season in pending.Skip(shown).Take(40)){
                var b=Btn(season.Name,()=>{
                    win.Close();
                    if(network.Offline)open(season);else match(season);
                },"","plain");
                b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                b.Content=Pair(Txt(season.Name,15,"Text",false,true),Txt(network.Offline?"查看":"匹配",14,"Muted").Pad(10,0,0,0));
                list.Children.Add(b.Pad(0,4,0,0));
            }
            shown+=40;
            if(shown<pending.Count)list.Children.Add(Btn("查看更多",More));
        }
        More();
        win.Content=Scroll(list.Pad(20,0,20,20));
        DialogFrame.ShowFlyout(win);
    }
}
