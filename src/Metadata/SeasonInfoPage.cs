using System.Windows;
using System.Windows.Controls;
using static AnimeDesk.Ui;
using static AnimeDesk.MetadataVisuals;

namespace AnimeDesk;

internal sealed class SeasonInfoPage(ProfileImages images,Action<Season> open,
    Action<BangumiSnapshot> showSubject,Action<Season> restoreFields)
{
    internal FrameworkElement Build(Season s,string tab,SeasonInfoSession session)
    {
        var m=s.Metadata;
        var body=Stack();
        body.Unloaded+=(_,_)=>session.Cancel();
        if(tab=="角色与声优")
        {
            var actors=new List<(Border,BgmActor)>();
            void DrawPortrait(Border target,BgmActor a)
            {
                try
                {
                    var art=images.Picture(SeasonInfoSession.Portrait(a),120);
                    if(art!=null)target.Background=Fill(art);
                }catch(System.IO.InvalidDataException){}
            }
            if(session.Online)body.Children.Add(Btn("加载角色图片",()=>_=session.PortraitsAsync(index=>{
                var (frame,actor)=actors[index];
                DrawPortrait(frame,actor);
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
            foreach(var link in session.Related)
            {
                var existing=session.Local(link.Id);
                var item=Stack(Txt(link.Name,16,"Text",true,true),Hint(link.Type+"   ·   #"+link.Id));
                FrameworkElement action=existing!=null?Btn("查看本地档案",()=>open(existing)):
                    session.Online?Btn("获取资料",()=>_=session.RelatedAsync(link,showSubject)):Hint("");
                body.Children.Add(Panel(Pair(item,action)).Pad(0,2,0,8));
            }
            return body;
        }
        var links=new WrapPanel();
        if(s.BangumiId>0)links.Children.Add(Btn("更新本季资料",()=>_=session.UpdateAsync(),"\uE72C").Pad(0,0,8,0));
        if(s.Locked.Count>0)links.Children.Add(Btn("管理手动修改",()=>restoreFields(s),"\uE8AB","plain"));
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
            var (aired,playable,watched,remaining,missing)=session.Progress();
            body.Children.Add(Title("放送与进度"));
            body.Children.Add(Hint($"已过放送日期 {aired} 集　·　本地可用 {playable} 集　·　已看 {watched} 集　·　可看未看 {remaining} 集"));
            if(missing!="")Add("本地缺集",missing);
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
