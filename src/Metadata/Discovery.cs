using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static AnimeDesk.MetadataVisuals;
using static AnimeDesk.Ui;

namespace AnimeDesk;

internal sealed class DiscoveryPage(LibraryState state,MetadataJobs jobs,BangumiCatalog catalog,
    ProfileImages images,Action<BangumiSnapshot> showSubject,Action openNetwork)
{
    internal FrameworkElement Build(string query)
    {
        var session=new DiscoverySession(jobs,catalog,()=>state.Prefs,()=>state.Seasons,
            item=>images.Picture(item.CachedImage,308)!=null);
        var search=Field(query);search.MaxLength=120;
        search.ToolTip="输入片名，按回车联网搜索";
        var tabs=new WrapPanel();
        var filters=Stack();
        var tiles=new WrapPanel();
        var label=Hint("");
        var count=Hint("");
        var pager=new WrapPanel();
        var results=Stack(label.Pad(0,2,0,12),tiles,pager);
        var browseYear=Field(session.Year,80);browseYear.MaxLength=4;browseYear.ToolTip="年份，如 2023。留空查全部年份";
        var genre=Field("",154);genre.MaxLength=16;genre.ToolTip="输入标签，例如 日常、科幻";
        browseYear.TextChanged+=(_,_)=>session.EditFilter(browseYear.Text,genre.Text);
        genre.TextChanged+=(_,_)=>session.EditFilter(browseYear.Text,genre.Text);
        var cards=new Dictionary<Border,BangumiSnapshot>();
        var load=Btn("联网刷新",()=>_=session.RefreshAsync(),"\uE72C","primary");
        var cancel=Btn("取消",session.Cancel);
        var searchButton=Btn("联网搜索",Search,"\uE721").Pad(8,0,0,0);
        void Status()
        {
            label.Text=session.Message;
            cancel.Visibility=session.Active?Visibility.Visible:Visibility.Collapsed;
            load.IsEnabled=searchButton.IsEnabled=pager.IsEnabled=session.CanLoad;
        }
        void Selection(bool changed)
        {
            tabs.Children.Clear();
            foreach(string option in new[]{"当季新番","放送日历","排行榜","高评分","分类"})
                tabs.Children.Add(Btn(option,()=>session.Select(option),"",session.Selected==option?"selected":"plain").Pad(0,0,6,0));
            if(browseYear.Parent is WrapPanel fields)fields.Children.Clear();
            filters.Children.Clear();
            if(session.Selected=="分类")
            {
                var periods=new WrapPanel();
                string[] names=["全年","冬","春","夏","秋"];
                for(int i=0;i<names.Length;i++)
                {
                    int ix=i;
                    periods.Children.Add(Btn(names[ix],()=>session.Select("分类",period:ix),"",ix==session.Period?"selected":"plain"));
                }
                filters.Children.Add(Options(Txt("年份",14),browseYear,periods,Txt("标签",14),genre));
            }
            if(session.Selected=="放送日历")
            {
                var daysPanel=new WrapPanel();
                for(int i=0;i<7;i++)
                {
                    int ix=i;
                    daysPanel.Children.Add(Btn("周"+"一二三四五六日"[ix],()=>session.Select("放送日历",weekday:ix),"",ix==session.Weekday?"selected":"plain"));
                }
                daysPanel.Children.Add(Btn(session.Following?"仅看在看":"全部放送",
                    ()=>session.Select("放送日历",following:!session.Following),"\uE71C").Pad(10,0,0,0));
                filters.Children.Add(daysPanel);
            }
            if(changed)Design.RevealContent(results,section:true);
        }
        void Draw()
        {
            count.Text=session.UpdatedUtc is {} updated?$"上次更新  {updated.ToLocalTime():MM-dd HH:mm}":"";
            tiles.Children.Clear();pager.Children.Clear();cards.Clear();
            if(session.UpdatedUtc==null)return;
            foreach(var (x,status) in session.Cards)
            {
                string caption=string.Join("   ",new[]{x.Year>0?x.Year.ToString():"",x.Score>0?$"{x.Score:0.0} 分":"",status}.Where(y=>y!=""));
                var art=Poster(images,x,154);
                cards.Add(art,x);
                var b=Btn("",()=>showSubject(x),"","plain",x.Name);
                b.Resources["ControlRadius"]=new CornerRadius(Design.Sheet);
                b.Padding=new(5);b.Margin=new(0,0,6,10);
                var text=Stack(art,Txt(x.Name,15,"Text").Pad(3,9,3,2),Txt(caption,13,"Muted").Pad(3,0,0,3));
                text.Width=154;b.Content=text;
                tiles.Children.Add(b);
            }
            if(tiles.Children.Count==0)tiles.Children.Add(Hint(session.Selected=="放送日历"?"当天没有符合条件的放送。":"未找到符合条件的番剧。"));
            if(session.HasPrevious)pager.Children.Add(Btn("上一页",()=>_=session.RefreshAsync(-1)).Pad(0,2,12,4));
            if(session.HasNext)pager.Children.Add(Btn("下一页",()=>_=session.RefreshAsync(1)));
        }
        void DrawCovers()
        {
            foreach(var pair in cards.Where(x=>x.Key.Child!=null))
            {
                var art=images.Picture(pair.Value.CachedImage,308);
                if(art==null)continue;
                pair.Key.Child=null;pair.Key.Background=Fill(art);
            }
        }
        void Search()
        {
            if(session.CanLoad&&search.Text.Trim()=="")search.Focus();
            _=session.SearchAsync();
        }
        search.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;Search();}};
        var hint=Txt("搜索 Bangumi",14,"Muted").Pad(14,0,0,0);
        hint.IsHitTestVisible=false;hint.Visibility=search.Text==""?Visibility.Visible:Visibility.Hidden;
        search.TextChanged+=(_,_)=>{
            hint.Visibility=search.Text==""?Visibility.Visible:Visibility.Hidden;
            session.EditSearch(search.Text);
        };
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
            Options(load,cancel,Btn("网络设置",openNetwork,"","plain"),count).Pad(0,6,0,0),
            results);
        session.SelectionChanged+=Selection;
        session.BoardChanged+=Draw;
        session.CoversChanged+=DrawCovers;
        session.MessageChanged+=Status;
        session.EditSearch(search.Text);
        session.Select(query==""?"当季新番":"搜索");
        body.Loaded+=(_,_)=>{
            jobs.StatusChanged-=Status;jobs.StatusChanged+=Status;Status();
            if(query!=""){query="";Search();}
        };
        body.Unloaded+=(_,_)=>{
            jobs.StatusChanged-=Status;
            session.Cancel();
        };
        return body;
    }
}
