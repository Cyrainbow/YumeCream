using System.Windows;
using System.Windows.Controls;
using static AnimeDesk.Ui;

namespace AnimeDesk;

public sealed partial class MetadataHub
{
    FrameworkElement ImportModes()
    {
        var row=new WrapPanel();
        var help=Hint("");
        void Draw()
        {
            int mode=P.AutoMetadata?2:P.ImportMetadata==true?1:0;
            row.Children.Clear();
            string[] choices=["仅手动","导入时补全","定期更新"];
            for(int i=0;i<choices.Length;i++){
                int selected=i;
                row.Children.Add(Btn(choices[i],()=>{
                    if(ChooseImportMode(selected))Draw();
                },"",mode==i?"selected":"").Pad(0,4,7,2));
            }
            help.Text=mode switch{
                1=>"只补全本次导入缺少的资料。连接失败后暂停，不定时重试。",
                2=>"导入时补全，启动后还会定期检查片库里的旧资料。",
                _=>P.ImportMetadata==null?"首次导入时会询问是否开启自动补全。":"在番剧库点「补全资料」时才会更新。"
            };
        }
        Draw();
        return Stack(row,help).Pad(0,4,0,6);
    }

    internal FrameworkElement LibraryNotice(double width)
    {
        var host=new ContentControl{HorizontalContentAlignment=HorizontalAlignment.Stretch};
        void Update()
        {
            if(OfferImport){
                var intro=Stack(Txt("导入后，自动补全番剧资料？",16,"Text",true,true),
                    Hint("向 Bangumi 发送片名或条目编号，获取封面、简介和剧集。连接失败就暂停。"));
                var buttons=Row(Btn("仅手动",()=>ChooseImportMode(0),"","plain").Pad(0,0,8,0),
                    Btn("开启自动补全",()=>ChooseImportMode(1),"","primary"));
                FrameworkElement content=width<740?Stack(intro,buttons.Pad(0,7,0,0)):Pair(intro,buttons.Pad(16,0,0,0));
                host.Content=Panel(content).Pad(0,0,0,18);
            }else if(Busy && (importJob || processing.Count>0)){
                host.Content=Pair(Txt(statusText,13,"Muted",false,true),Btn("停止",Cancel,"","plain")).Pad(0,0,0,12);
            }else host.Content=null;
        }
        host.Loaded+=(_,_)=>{StatusChanged-=Update;StatusChanged+=Update;Update();};
        host.Unloaded+=(_,_)=>StatusChanged-=Update;
        Update();
        return host;
    }

    void TestConnection(bool fromLibrary)
    {
        if(fromLibrary)toast("正在测试 Bangumi 连接…");
        _=RunAsync(async ct=>{
            var data=await api.ProbeAsync(false,ct);
            if(api.NetworkFailed || RateLimited)return data+"　·　已暂停后续请求";
            var image=await api.ProbeAsync(true,ct);
            return data+"　·　"+image;
        },message:fromLibrary?toast:_=>{});
    }

    internal void LibraryTools()
    {
        var body=Stack();
        var win=Dialog("Bangumi 资料",395,compact:true);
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
            if(Busy){
                body.Children.Add(Hint(statusText).Pad(12,4,12,10));
                RowAction("停止更新","\uE71A",Cancel);
                return;
            }
            int waiting=state.Seasons.Count(s=>s.NeedsMatch && BgmMerge.BatchEligible(s));
            if(P.Offline)body.Children.Add(Hint("当前为完全离线，仅显示本地资料。").Pad(12,4,12,10));
            else if(RateLimited)body.Children.Add(Hint($"请求已暂停，请在 {api.RetryAfterUtc.ToLocalTime():MM-dd HH:mm} 后再试。").Pad(12,4,12,10));
            else if(CoolingDown)body.Children.Add(Hint("自动补全已暂停。网络恢复后可手动补全。").Pad(12,4,12,10));
            bool canSend=!P.Offline&&!RateLimited;
            RowAction("补全缺失资料","\uE896",()=>Bulk(false,true),canSend);
            RowAction("刷新已有资料","\uE72C",()=>Bulk(true,true),canSend);
            RowAction("资料待确认","\uE8A1",ReviewMatches,waiting>0,waiting.ToString());
            RowAction("测试连接","\uE774",()=>TestConnection(true),canSend);
            if(P.Offline)RowAction("网络设置","\uE713",()=>OpenNetworkSettings?.Invoke());
        }
        Update();
        StatusChanged+=Update;
        win.Closed+=(_,_)=>StatusChanged-=Update;
        DialogFrame.ShowFlyout(win);
    }

    void ReviewMatches()
    {
        var pending=state.Seasons.Where(s=>s.NeedsMatch && BgmMerge.BatchEligible(s)).ToList();
        var list=Stack(Hint("选择一部番剧，核对后再关联 Bangumi 资料。"));
        var win=Dialog("资料待确认",490,465);
        int shown=0;
        void More(){
            if(shown>0)list.Children.RemoveAt(list.Children.Count-1);
            foreach(var season in pending.Skip(shown).Take(40)){
                var b=Btn(season.Name,()=>{
                    win.Close();
                    if(P.Offline)open(season);else Match(season);
                },"","plain");
                b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                b.Content=Pair(Txt(season.Name,15,"Text",false,true),Txt(P.Offline?"查看":"匹配",14,"Muted").Pad(10,0,0,0));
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
