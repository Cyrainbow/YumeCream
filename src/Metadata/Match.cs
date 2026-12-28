using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static AnimeDesk.Ui;

namespace AnimeDesk;

public sealed partial class MetadataHub
{
    public void Match(Season season)
    {
        if(season.IsReviewOwner){toast("请先确认视频归属，再匹配番剧资料。");return;}
        if(P.Offline){toast("当前为完全离线。请先在网络与资料中切换连接方式。");return;}
        var win=Dialog($"匹配资料    ·    第 {season.Number} 季",690,620);
        var input=Field(BgmMerge.Query(season));input.MaxLength=128;
        var message=Hint("输入片名或 #条目编号。使用默认片名时也会核对前作关联。");
        var results=Stack();
        var back=Stack();
        CancellationToken? active=null;
        bool finished=false;
        void Show(BangumiSnapshot candidate)
        {
            var conflict=state.Seasons.FirstOrDefault(x=>x!=season && x.BangumiId==candidate.Id&&!x.IsReviewOwner);
            if(conflict!=null)
            {
                message.Text="这一条目已关联「"+conflict.Name+"」，请先核对季度。";
                return;
            }
            results.Visibility=Visibility.Collapsed;
            back.Children.Clear();
            var yes=Btn("确认并获取资料",()=>{
                if(active!=null)return;
                if(Busy){message.Text="其他资料仍在加载，稍后再试。";return;}
                message.Text="正在获取封面、剧集和角色资料…";
                _=jobs.RunAsync(async ct=>{
                    active=ct;
                    var target=MetadataTarget.Capture(season);
                    var full=await catalog.LoadAsync(candidate.Id,ct,candidate.FetchedUtc==default||candidate.Incomplete);
                    ct.ThrowIfCancellationRequested();
                    if(!target.Current(state)||full.Id!=candidate.Id)return "资料已发生变化，请重新核对。";
                    if(state.Seasons.Any(x=>x!=season && x.BangumiId==full.Id&&!x.IsReviewOwner))return "这个条目已关联其他季度，请重新核对。";
                    writer.Merge(season,full,true,false);
                    finished=true;
                    win.Close();refresh();
                    toast(full.Incomplete?"已匹配，部分资料可稍后补全。":"已匹配 "+full.Name);
                    return "";
                },message:m=>{active=null;message.Text=m;});
            },"","primary");
            var row=Stack(Title(candidate.Name),Hint($"#{candidate.Id}   ·   "+Caption(candidate)),
                Hint($"将关联「{season.Name}」第 {season.Number} 季。保留个人状态、进度、评价与锁定字段。"),
                Hint($"当前集数 {season.Total}    →    网络集数 {(candidate.Total>0?candidate.Total:"未知")}"),
                Options(yes,Btn("返回候选",()=>{
                    if(active!=null)return;
                    back.Children.Clear();results.Visibility=Visibility.Visible;
                })),Txt(candidate.Summary,14,"Text",false,true).Pad(0,14,0,0));
            back.Children.Add(Panel(row));
        }

        async Task Search()
        {
            var term=input.Text.Trim();
            if(term==""){message.Text="请输入片名。";return;}
            if(BgmMerge.LocalReference(term)){message.Text="请只输入片名或 #条目编号，不要输入路径或文件名。";return;}
            if(active!=null||Busy){message.Text="正在加载，请稍候。";return;}
            back.Children.Clear();results.Visibility=Visibility.Visible;
            results.Children.Clear();message.Text="正在搜索…";
            try
            {
                await jobs.RunAsync(async ct=>{
                    active=ct;
                    var matches=await jobs.SearchMatches(season,term,ct);
                    ct.ThrowIfCancellationRequested();
                    if(input.Text.Trim()!=term){message.Text="片名已改变，请重新搜索。";return "";}
                    var found=matches.Items;
                    var exact=matches.Selected?.Id;
                    string note=matches.Selected?.Relation!=null?"前作关联":"片名一致";
                    foreach(var choice in found.OrderByDescending(x=>x.Id==exact))
                    {
                        var art=Poster(choice,68).Pad(0,0,18,0);
                        var item=Stack(Txt(choice.Name,16,"Text",true,true),Hint(Caption(choice)),
                            Txt($"#{choice.Id}   "+(choice.Id==exact?note:"")+(choice.Original==choice.Name?"":"   "+choice.Original),13,"Muted"));
                        var card=new DockPanel();
                        DockPanel.SetDock(art,Dock.Left);card.Children.Add(art);card.Children.Add(item);
                        var btn=Btn("",()=>Show(choice),"","",choice.Name);
                        btn.Resources["ControlRadius"]=new CornerRadius(Design.Card);
                        btn.Padding=new(10);
                        btn.Content=card;btn.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                        results.Children.Add(btn.Pad(0,2,0,6));
                    }
                    message.Text=found.Count>0?"请选择正确的季度，确认后才会写入资料。":"没找到合适条目。换一个片名或输入 #编号 试试。";
                    return "";
                },message:m=>message.Text=m);
            }
            finally{active=null;}
        }
        if(season.BangumiId>0)input.ToolTip="现有 Bangumi 编号 #"+season.BangumiId;
        input.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;_=Search();}};
        var heading=Stack(
            Pair(input,Btn("联网搜索",()=>_=Search(),"\uE721","primary").Pad(10,0,0,0)),message.Pad(0,12,0,14));
        if(SeasonLinks.LookupHint(state,season) is {} hint){
            var original=input.Text;
            var shortcut=Btn("查看前作关联的续集 · "+hint.Name,()=>{
                if(active!=null||Busy)return;
                input.Text="#"+hint.Id;
                _=Search();
            },"\uE71B","plain").LeftAlign().Pad(0,0,0,10);
            input.TextChanged+=(_,_)=>shortcut.Visibility=input.Text.Trim()==original?Visibility.Visible:Visibility.Collapsed;
            heading.Children.Add(shortcut);
        }
        var layout=new DockPanel{Margin=new(24,3,24,18)};
        DockPanel.SetDock(heading,Dock.Top);layout.Children.Add(heading);
        var foot=Options(Btn("取消并关闭",()=>win.Close()),Btn("网络设置",()=>{win.Close();OpenNetworkSettings?.Invoke();},"","plain"));
        DockPanel.SetDock(foot,Dock.Bottom);layout.Children.Add(foot);
        layout.Children.Add(Scroll(Stack(results,back)));
        win.Content=layout;
        win.Closed+=(_,_)=>{if(!finished && active is {} token && jobs.Owns(token))Cancel();};
        win.Loaded+=(_,_)=>{input.Focus();input.SelectAll();};
        win.ShowDialog();
    }

    public FrameworkElement Info(Season s,string tab="资料")
    {
        var m=s.Metadata;
        var body=Stack();
        if(tab=="角色与声优")
        {
            var actors=new List<(Border,BgmActor)>();
            void DrawPortrait(Border target,BgmActor a)
            {
                try
                {
                    var art=images.Picture(BangumiImageCache.PathFor(a.Picture),120);
                    if(art!=null)target.Background=Fill(art);
                }catch(System.IO.InvalidDataException){}
            }
            if(!P.Offline)body.Children.Add(Btn("加载角色图片",()=>_=jobs.RunAsync(async ct=>{
                int got=0;
                foreach(var (frame,actor) in actors.Where(x=>x.Item2.Picture!=""))
                {
                    await api.PictureAsync(actor.Picture,ct);
                    DrawPortrait(frame,actor);got++;
                }
                return $"已保存 {got} 张角色图片。";
            }),"\uE91B").LeftAlign().Pad(0,0,0,12));
            foreach(var a in m.Cast)
            {
                var pic=Panel(null!,Design.Standard,0,"Hover");pic.Width=56;pic.Height=62;
                actors.Add((pic,a));DrawPortrait(pic,a);
                var text=Stack(Txt(a.Name,16,"Text",true),Hint(a.Role+(a.Actors==""?"":"    ·    "+a.Actors)));
                if(a.Summary!="")
                {
                    var story=Hint(a.Summary);
                    story.Visibility=Visibility.Collapsed;
                    text.Children.Add(Btn("角色介绍",()=>story.Visibility=story.IsVisible?Visibility.Collapsed:Visibility.Visible,"","plain").LeftAlign());
                    text.Children.Add(story);
                }
                var row=new DockPanel();
                DockPanel.SetDock(pic,Dock.Left);pic.VerticalAlignment=VerticalAlignment.Top;row.Children.Add(pic.Pad(0,0,16,0));row.Children.Add(text);
                body.Children.Add(Panel(row).Pad(0,2,0,8));
            }
            return body;
        }
        if(tab=="关联作品")
        {
            // Older snapshots also contain albums, books and games. Preserve
            // that cache but only offer related animation here, even offline.
            foreach(var link in m.Related.Where(x=>x.Animation))
            {
                var existing=state.Seasons.FirstOrDefault(x=>x.BangumiId==link.Id&&!x.IsReviewOwner);
                var item=Stack(Txt(link.Name,16,"Text",true,true),Hint(link.Type+"   ·   #"+link.Id));
                FrameworkElement action=existing!=null?Btn("查看本地档案",()=>open(existing)):
                    !P.Offline?Btn("获取资料",()=>_=jobs.RunAsync(async ct=>{
                        var entry=await catalog.LoadAsync(link.Id,ct);ct.ThrowIfCancellationRequested();ShowSubject(entry);return "";
                    })):Hint("");
                body.Children.Add(Panel(Pair(item,action)).Pad(0,2,0,8));
            }
            return body;
        }
        var links=new WrapPanel();
        if(s.BangumiId>0)links.Children.Add(Btn("更新本季资料",()=>_=jobs.RunAsync(ct=>jobs.BatchAsync([s],true,false,ct)),"\uE72C").Pad(0,0,8,0));
        if(s.Locked.Count>0)links.Children.Add(Btn("管理手动修改",()=>RestoreFields(s),"\uE8AB","plain"));
        body.Children.Add(links);
        if(m.Id>0)body.Children.Add(Hint($"Bangumi  #{m.Id}"+
            (m.FetchedUtc!=default?$"　·　{m.FetchedUtc.ToLocalTime():yyyy-MM-dd HH:mm}":"")+
            (m.Incomplete?"　·　可补全详细资料":"")));
        if(s.Summary!="")body.Children.Add(Txt(s.Summary,15,"Text",false,true).Pad(0,12,0,16));
        void Add(string name,string value)
        {
            if(string.IsNullOrWhiteSpace(value))return;
            var desc=Txt(value,14,"Text",false,true);
            var key=Txt(name,14,"Muted");key.Width=92;key.VerticalAlignment=VerticalAlignment.Top;
            var row=new DockPanel();
            DockPanel.SetDock(key,Dock.Left);row.Children.Add(key);row.Children.Add(desc);
            body.Children.Add(row.Pad(0,5,0,5));
        }
        Add("原名",m.Original);Add("别名",string.Join("  /  ",s.Aliases.Where(x=>x!=s.Name&&x!=m.Original)));
        Add("首播",string.Join("   ·   ",new[]{m.Date,m.Platform,m.Weekday}.Where(x=>x!="")));
        Add("播放结束",m.End);Add("制作公司",m.Studio);Add("导演",m.Director);Add("原作",m.OriginalWork);Add("制作人员",m.Staff);
        Add("类型",string.Join("  ",s.Genres));
        if(m.Score>0)Add("公共评分",$"{m.Score:0.0}   ·   {m.Votes} 人评分"+(m.Rank>0?$"   ·   排名 {m.Rank}":""));
        if(s.Rating>0)Add("我的评分",$"{s.Rating} / 10");
        if(m.Chapters.Count>0)
        {
            var local=s.Episodes.Where(BgmMerge.MainEpisode).ToList();
            var aired=m.Chapters.Where(x=>BgmMerge.Past(x.Date)).ToList();
            var playable=local.Where(e=>e.Files.Any(f=>f.Problem=="" && BgmMerge.MainFile(f))).ToList();
            var available=playable.Select(e=>BgmMerge.Chapter(s,e)).ToHashSet();
            var missing=aired.Where(c=>!available.Contains(c)).ToList();
            body.Children.Add(Title("放送与进度"));
            body.Children.Add(Hint($"已过放送日期 {aired.Count} 集　·　本地可用 {playable.Count} 集　·　已看 {local.Count(x=>x.Watched)} 集　·　可看未看 {playable.Count(x=>!x.Watched)} 集"));
            if(missing.Count>0)Add("本地缺集",string.Join("、",missing.Select(x=>x.Episode)));
            body.Children.Add(Hint("按已记录的放送日期计算，不包含今天、日期未知和未来的剧集。临时延期以官方为准。"));
            var chapters=Stack();chapters.Visibility=Visibility.Collapsed;
            body.Children.Add(Btn("每集标题与简介",()=>{
                if(chapters.Children.Count==0)
                foreach(var c in m.Chapters)
                {
                    chapters.Children.Add(Txt($"{c.Episode:00.##}    {c.Name}    {c.Date}",14,"Text",true,true).Pad(0,8,0,0));
                    if(c.Summary!="")chapters.Children.Add(Hint(c.Summary));
                }
                chapters.Visibility=chapters.IsVisible?Visibility.Collapsed:Visibility.Visible;
            }).LeftAlign());
            body.Children.Add(chapters);
        }
        return body;
    }
}
