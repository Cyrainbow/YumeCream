using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static AnimeDesk.Ui;

namespace AnimeDesk;

public sealed partial class MetadataHub
{
    static string Caption(BangumiSnapshot row) => string.Join("  ·  ",new[]{
        row.Date,row.Platform,row.Score>0?$"{row.Score:0.0} 分":"",row.Rank>0?$"#{row.Rank}":""
    }.Where(x=>x!=""));
    Border Poster(BangumiSnapshot item, double width)
    {
        var b = new SoftBorder
        {
            Width=width,Height=width*1.48,Background=B("Cover"),CornerRadius=new(Math.Clamp(width/7,Design.Standard,Design.Poster)),
            BorderThickness=new(1),BorderBrush=B("Stroke")
        };
        var image=images.Picture(item.CachedImage,Math.Max(160,(int)(width*2)));
        if(image!=null)b.Background=Fill(image);
        else b.Child=Txt(item.Name,14,"Muted",false,true).Pad(14,10,14,10);
        return b;
    }

    public FrameworkElement Discovery(string query="")
    {
        string selected=query==""?"当季新番":"搜索";
        var today=DateTime.Today;
        int weekday=((int)today.DayOfWeek+6)%7;
        string[] days=["星期一","星期二","星期三","星期四","星期五","星期六","星期日"];
        bool following=false;
        BgmBoard? board=null;
        var (year,quarter)=MetadataJobs.Quarter;
        var search=Field(query);search.MaxLength=120;
        search.ToolTip="输入片名，按回车联网搜索";
        var tabs=new WrapPanel();
        var filters=Stack();
        var tiles=new WrapPanel();
        var label=Hint("");
        var count=Hint("");
        var pager=new WrapPanel();
        var results=Stack(label.Pad(0,2,0,12),tiles,pager);
        var browseYear=Field(year.ToString(),80);browseYear.MaxLength=4;browseYear.ToolTip="年份，如 2023。留空查全部年份";
        var genre=Field("",154);genre.MaxLength=16;genre.ToolTip="输入标签，例如 日常、科幻";
        int browseQ=0,offset=0;
        string key="";
        var cards=new Dictionary<Border,BangumiSnapshot>();
        var load=Btn("联网刷新",()=>Run(),"\uE72C","primary");
        var cancel=Btn("取消",Cancel);
        var searchButton=Btn("联网搜索",Search,"\uE721").Pad(8,0,0,0);
        void Status()
        {
            cancel.Visibility=!Busy?Visibility.Collapsed:Visibility.Visible;
            load.IsEnabled=searchButton.IsEnabled=pager.IsEnabled=!P.Offline && !Busy;
        }
        void Select(string name)
        {
            bool changed=selected!=name;
            if(changed)offset=0;
            selected=name;
            board=null;
            tabs.Children.Clear();
            foreach(string option in new[]{"当季新番","放送日历","排行榜","高评分","分类"})
                tabs.Children.Add(Btn(option,()=>Select(option),"",selected==option?"selected":"plain").Pad(0,0,6,0));
            if(browseYear.Parent is WrapPanel fields)fields.Children.Clear();
            filters.Children.Clear();
            if(selected=="分类")
            {
                var periods=new WrapPanel();
                string[] names=["全年","冬","春","夏","秋"];
                for(int i=0;i<5;i++)
                {
                    int ix=i;
                    periods.Children.Add(Btn(names[ix],()=>{browseQ=ix;offset=0;Select("分类");},"",ix==browseQ?"selected":"plain"));
                }
                filters.Children.Add(Options(Txt("年份",14),browseYear,periods,Txt("标签",14),genre));
            }
            if(selected=="放送日历")
            {
                var daysPanel=new WrapPanel();
                for(int i=0;i<7;i++)
                {
                    int ix=i;
                    daysPanel.Children.Add(Btn("周"+days[i][^1],()=>{weekday=ix;Select("放送日历");},"",ix==weekday?"selected":"plain"));
                }
                daysPanel.Children.Add(Btn(following?"仅看在看":"全部放送",()=>{following=!following;Select("放送日历");},"\uE71C").Pad(10,0,0,0));
                filters.Children.Add(daysPanel);
            }
            key=KeyFor();
            board=selected=="搜索"?null:catalog.Cached(key);
            label.Text=P.Offline?(board==null?"当前离线，这里还没有保存的资料。":"当前离线，正在显示已保存的资料。"):
                board==null?"目前没有缓存，可点击「联网刷新」加载 Bangumi 公开资料。":"";
            if(selected=="高评分")label.Text+=" 按评分排序，至少 100 人参与评分。";
            Draw();
            if(changed)Design.RevealContent(results,section:true);
        }
        string KeyFor()=> selected switch{
            "当季新番" when offset==0=>MetadataJobs.CurrentKey, "放送日历"=>"calendar",
            "分类"=>$"filter-{browseYear.Text.Trim()}-{browseQ}-{genre.Text.Trim()}-{offset}",
            "搜索"=>"search-"+search.Text.Trim()+"-"+offset,
            "当季新番"=>MetadataJobs.CurrentKey+"-"+offset,_=>selected+"-"+offset
        };
        void Draw()
        {
            count.Text=board==null?"":$"上次更新  {board.UpdatedUtc.ToLocalTime():MM-dd HH:mm}";
            tiles.Children.Clear();pager.Children.Clear();cards.Clear();
            if(board==null)return;
            var items=board.Items.AsEnumerable();
            bool calendar=selected=="放送日历";
            if(calendar)items=items.Where(x=>x.Weekday==days[weekday] &&
                (!following||state.Seasons.Any(s=>s.BangumiId==x.Id&&s.Status=="在看"&&!s.IsReviewOwner)));
            foreach(var x in items)
            {
                var local=state.Seasons.FirstOrDefault(s=>s.BangumiId==x.Id&&!s.IsReviewOwner);
                string caption=string.Join("   ",new[]{x.Year>0?x.Year.ToString():"",x.Score>0?$"{x.Score:0.0} 分":"",local?.Status??""}.Where(y=>y!=""));
                var art=Poster(x,154);
                cards.Add(art,x);
                var b=Btn("",()=>ShowSubject(x),"","plain",x.Name);
                b.Resources["ControlRadius"]=new CornerRadius(Design.Sheet);
                b.Padding=new(5);b.Margin=new(0,0,6,10);
                var text=Stack(art,Txt(x.Name,15,"Text").Pad(3,9,3,2),Txt(caption,13,"Muted").Pad(3,0,0,3));
                text.Width=154;b.Content=text;
                tiles.Children.Add(b);
            }
            if(tiles.Children.Count==0)tiles.Children.Add(Hint(calendar?"当天没有符合条件的放送。":"未找到符合条件的番剧。"));
            if(!calendar && !P.Offline)
            {
                if(offset>0)pager.Children.Add(Btn("上一页",()=>Run(-24)).Pad(0,2,12,4));
                if(board.Items.Count>=24)pager.Children.Add(Btn("下一页",()=>Run(24)));
            }
        }

        void Run(int delta=0)
        {
            if(Busy){label.Text="资料正在更新，请稍后再试。";return;}
            if(P.Offline){label.Text="当前为完全离线，可以在网络设置中切换。";return;}
            var title=search.Text.Trim();
            if(selected=="搜索" && title==""){label.Text="先输入想找的番剧名称。";return;}
            if((selected=="搜索" && BgmMerge.LocalReference(title)) ||
                (selected=="分类" && BgmMerge.LocalReference(genre.Text)))
            {label.Text="请只输入片名或标签，不要输入路径或文件名。";return;}
            int by=0;
            if(selected=="分类" && browseYear.Text.Trim()!="" &&
               (!int.TryParse(browseYear.Text,out by)||by<1900||by>today.Year+8))
            {label.Text="年份请填写四位数字，也可以留空。";return;}
            var previousOffset=offset;
            offset=Math.Max(0,offset+delta);
            key=KeyFor();
            var currentKey=key;
            bool received=false;
            var category=selected;
            label.Text="正在更新，已保存的资料仍可浏览。";
            _=jobs.RunAsync(async ct=>{
                var fresh=category switch{
                    "搜索"=>new BgmBoard(DateTime.UtcNow,await catalog.SearchAsync(title,ct,offset:offset)),
                    "排行榜"=>await catalog.BoardAsync(key,ct,"rank",offset:offset),
                    "高评分"=>await catalog.BoardAsync(key,ct,"score",offset:offset),
                    "放送日历"=>await catalog.BoardAsync("calendar",ct),
                    "分类"=>await catalog.BoardAsync(key,ct,"heat",by,browseQ,genre.Text.Trim(),offset),
                    _=>await catalog.BoardAsync(key,ct,"heat",year,quarter,offset:offset)
                };
                ct.ThrowIfCancellationRequested();
                if(category=="放送日历")jobs.NotifyCalendar(fresh);
                if(currentKey!=key)return "";
                received=true;
                board=fresh;Draw();
                label.Text=cards.Count>0?"正在缓存封面…":"";
                const int maxCovers=36;
                await jobs.LoadThumbs(cards.Values.Take(maxCovers).ToList(),ct,()=>{
                    foreach(var pair in cards.Where(x=>x.Key.Child!=null))
                    {
                        var art=images.Picture(pair.Value.CachedImage,308);
                        if(art==null)continue;
                        pair.Key.Child=null;pair.Key.Background=Fill(art);
                    }
                });
                if(currentKey==key)label.Text=cards.Values.Any(c=>c.Cover!=""&&images.Picture(c.CachedImage,308)==null)?
                    "部分封面暂未保存，番剧资料仍可浏览。":"";
                return "";
            },message:m=>{
                if(currentKey!=key)return;
                if(!received){offset=previousOffset;key=KeyFor();}
                label.Text=m+(board!=null?" 正在显示已保存的内容。":"");
            });
        }
        void Search()
        {
            if(P.Offline||Busy){label.Text=P.Offline?"当前离线，可在网络设置中切换。":"资料正在更新，请稍后再试。";return;}
            if(search.Text.Trim()==""){label.Text="请先输入片名。";search.Focus();return;}
            offset=0;Select("搜索");Run();
        }
        search.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;Search();}};
        var hint=Txt("搜索 Bangumi",14,"Muted").Pad(14,0,0,0);
        hint.IsHitTestVisible=false;hint.Visibility=search.Text==""?Visibility.Visible:Visibility.Hidden;
        search.TextChanged+=(_,_)=>hint.Visibility=search.Text==""?Visibility.Visible:Visibility.Hidden;
        var field=new Grid();field.Children.Add(search);field.Children.Add(hint);
        var head=new DockPanel();
        head.Children.Add(Txt("发现",Design.PageTitle,"Text",true).Pad(0,0,22,0));
        DockPanel.SetDock(searchButton,Dock.Right);
        head.Children.Add(searchButton);
        var searchArea=new Grid();
        searchArea.ColumnDefinitions.Add(new ColumnDefinition());
        searchArea.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(100,GridUnitType.Star),MaxWidth=217});
        Grid.SetColumn(field,1);
        searchArea.Children.Add(field);
        head.Children.Add(searchArea);
        var body=Stack(head.Pad(0,0,0,22),tabs,filters.Pad(0,12,0,0),
            Options(load,cancel,Btn("网络设置",()=>OpenNetworkSettings?.Invoke(),"","plain"),count).Pad(0,6,0,0),
            results);
        Select(selected);Status();
        body.Loaded+=(_,_)=>{
            jobs.StatusChanged-=Status;jobs.StatusChanged+=Status;Status();
            if(query!=""){query="";Search();}
        };
        body.Unloaded+=(_,_)=>jobs.StatusChanged-=Status;
        return body;
    }

    void ShowSubject(BangumiSnapshot data)
    {
        var local=state.Seasons.FirstOrDefault(s=>s.BangumiId==data.Id&&!s.IsReviewOwner);
        var win=Dialog("番剧资料",620,520);
        var message=Hint(P.Offline?"完全离线 · 使用本地已保存资料。":"");
        var actions=new WrapPanel();
        if(local!=null)actions.Children.Add(Btn("查看本地档案",()=>{win.Close();open(local);},"","primary"));
        else actions.Children.Add(Btn("加入想看",()=>{
            Season? added;
            try{added=writer.AddWish(data);}
            catch(Exception){message.Text="暂时无法保存想看，请检查磁盘空间和权限。";message.Visibility=Visibility.Visible;return;}
            win.Close();
            if(added!=null)open(added);
        },"\uE710","primary"));
        var info=Stack(Title(data.Name));
        if(Caption(data) is { Length:>0 } subtitle)info.Children.Add(Hint(subtitle));
        if(!string.IsNullOrWhiteSpace(data.Original)&&data.Original!=data.Name)info.Children.Add(Txt(data.Original,14,"Muted",false,true).Pad(0,0,0,8));
        info.Children.Add(actions);
        if(message.Text=="")message.Visibility=Visibility.Collapsed;
        var panel=new DockPanel();
        var poster=Poster(data,114).Pad(0,0,22,0);
        DockPanel.SetDock(poster,Dock.Left);panel.Children.Add(poster);panel.Children.Add(info);
        win.Content=Scroll(Stack(panel,message,Txt(data.Summary,15,"Text",false,true).Pad(0,16,0,6),
            Hint((data.Id>0?$"Bangumi  #{data.Id}    ·    ":"")+"加入想看后可在资料页补全详情。")).Pad(24,3,24,22));
        DialogFrame.ShowFlyout(win);
    }
}
