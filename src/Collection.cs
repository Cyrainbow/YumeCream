using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using static AnimeDesk.Ui;
using static AnimeDesk.YearStatistics;

namespace AnimeDesk;
internal sealed partial class Shell
{

    static SharpText TitleLine(string label)=>Txt(label,Design.PageTitle,"Text",true).Pad(0,0,0,12);
    string discoveryQuery="";
    Window? ActiveFlyout=>DialogFrame.GetFlyout(this);
    void QuickFind()
    {
        if(ActiveFlyout is {} current){current.Activate();return;}
        var field=Field();field.ToolTip="搜索片名、拼音、别名或标签";
        var results=Stack();
        var form=Stack(field,results.Pad(0,8,0,0));var box=Dialog("搜索本地番剧",form,570);
        var items=new List<Button>();
        Action? selection=null;
        bool dismissing=false,finished=false;
        // Animate the complete transparent frame, leaving the window bounds,
        // input focus and the size-to-content search results untouched.
        box.SourceInitialized+=(_,_)=>{
            if(!SystemParameters.ClientAreaAnimation||box.Content is not FrameworkElement frame)return;
            // DialogFrame installs this visual during SourceInitialized. Start
            // its fade on the first rendered frame, independently of keyboard focus.
            frame.Opacity=.01;
            void Reveal(object? sender,EventArgs e){
                box.ContentRendered-=Reveal;
                if(!dismissing && box.IsVisible)Design.Fade(frame,1,170);
            }
            box.ContentRendered+=Reveal;
        };
        box.Loaded+=(_,_)=>field.Focus();
        box.Closing+=(_,e)=>{
            if(finished||ending||bossHidden||box.Dispatcher.HasShutdownStarted||!box.IsVisible||
               !SystemParameters.ClientAreaAnimation||box.Content is not FrameworkElement frame)return;
            if(dismissing){e.Cancel=true;return;}
            if(frame.Opacity<=.01)return;
            dismissing=true;
            e.Cancel=true;
            frame.IsHitTestVisible=false;
            var fade=new DoubleAnimation(frame.Opacity,0,TimeSpan.FromMilliseconds(110)){AccelerationRatio=.4};
            fade.Completed+=(_,_)=>{
                finished=true;
                if(!box.Dispatcher.HasShutdownStarted&&box.IsLoaded)box.Close();
            };
            frame.BeginAnimation(UIElement.OpacityProperty,fade);
        };
        box.PreviewKeyDown+=(_,e)=>{if(dismissing)e.Handled=true;};
        void Select(Action action){
            if(dismissing||selection!=null)return;
            selection=action;
            box.Close();
        }
        int index=0;
        void Highlight(){for(int i=0;i<items.Count;i++)items[i].Background=i==index?B("Hover"):Brushes.Transparent;}
        void Update(){
            var key=field.Text.Trim();results.Children.Clear();items.Clear();index=0;
            foreach(var s in SeasonQuery.QuickFind(state.Seasons,key)){
                var b=Btn(SeasonLabel(s),()=>Select(()=>OpenDetail(s)),"\uE714","plain");
                b.HorizontalContentAlignment=HorizontalAlignment.Left;
                items.Add(b);results.Children.Add(b);
            }
            if(items.Count==0)results.Children.Add(Txt(key==""?"输入片名、拼音首字母或标签":"没有匹配的本地档案",14,"Muted").Pad(4,14,0,12));
            Highlight();
            if(key!=""&&!pref.Offline&&!pref.Private)results.Children.Add(Btn("在 Bangumi 中搜索",()=>Select(()=>{discoveryQuery=key;Navigate("发现");}),"\uE721").Pad(0,10,0,0));
        }
        field.TextChanged+=(_,_)=>Update();field.PreviewKeyDown+=(_,e)=>{
            if(items.Count==0)return;
            if(e.Key is Key.Down or Key.Up){index=(index+(e.Key==Key.Down?1:-1)+items.Count)%items.Count;Highlight();e.Handled=true;}
            if(e.Key==Key.Enter){items[index].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));e.Handled=true;}
        };
        Update();
        box.Owner=this;
        DialogFrame.ShowFlyout(box,()=>{
            if(!ending&&!Dispatcher.HasShutdownStarted)selection?.Invoke();
        });
    }
    void AddMenu()=>Choose("添加番剧",[("添加文件夹",SelectFolder),("导入视频",SelectFiles),("新建个人档案",()=>Edit()),("管理媒体目录",()=>{settingsTab="媒体库";Navigate("设置");})]);
    ShelfQuery CurrentShelf()=>new(page=="收藏",collection,BgmMerge.Aired);
    ShelfPreferences ShelfEdits=>new(pref,()=>SaveSoon());
    void ApplyFilters(Dictionary<string,string> filters){
        shelfLimit=0;
        ShelfEdits.SetFilters(filters);
    }
    FrameworkElement Shelf()
    {
        bool favorites=page=="收藏";
        var search=pageSearch=Field(query,bodyWidth<510?0:Math.Min(bodyWidth*.35,286));search.ToolTip="搜索番剧、别名、拼音、标签";
        var hint=Txt("搜索番剧",14,"Muted").Pad(14,0,0,0);hint.IsHitTestVisible=false;
        var shelf=CurrentShelf();
        var activeCount=shelf.ActiveCount(pref.Filters);
        var filter=Btn("筛选"+(activeCount>0?$" · {activeCount}":""),Filter,"\uE71C");
        var field=new Grid();field.Children.Add(search);field.Children.Add(hint);
        var actions=Row(filter.Pad(0,0,8,0));
        if(!favorites)actions.Children.Add(Btn("补全资料",hub.LibraryTools,"\uE72C").Pad(0,0,8,0));
        actions.Children.Add(Btn("添加",AddMenu,"\uE710","primary"));
        FrameworkElement control=bodyWidth<510?Stack(field,actions.Pad(0,9,0,0)):Row(field,actions.Pad(9,0,0,0));
        FrameworkElement title=bodyWidth<(favorites?530:690)?Stack(TitleLine(page),control):Pair(Txt(page,Design.PageTitle,"Text",true),control);
        var holder=new ContentControl{HorizontalContentAlignment=HorizontalAlignment.Stretch};
        var tools=new WrapPanel();
        int pending=SeasonQuery.PendingCount(state.Seasons);
        if(pending>0)tools.Children.Add(Btn($"待确认 · {pending}",()=>ManageFiles(null),"\uE946").Pad(0,0,8,0));
        if(!favorites && SeasonLinks.Find(state).Count is >0 and var count)
            tools.Children.Add(Btn($"季度待确认 · {count}",ReviewSeasons,"\uE8A9").Pad(0,0,8,0));
        tools.Children.Add(Btn(pref.Group?"按系列":"按季度",()=>{ShelfEdits.ToggleGroup();Render(true);},"\uE8A9","plain","切换系列与季度视图"));
        tools.Children.Add(Btn(pref.Sort,()=>Choose("排序方式",new[]{"最近添加","最近观看","名称","个人评分","Bangumi 评分","上映年份"}.Select(k=>(k,(Action)(()=>{ShelfEdits.Sort(k);Render(true);})))),"\uE8CB","plain"));
        if(favorites){
            var groups=ShelfQuery.Collections(state.Seasons).ToArray();
            var select=Btn(collection==""?"爱心收藏":collection,()=>Choose("选择收藏夹",groups.Prepend("").Select(k=>(k==""?"爱心收藏":k,(Action)(()=>{collection=k;shelfLimit=0;Render();})))),"\uE8B7","plain");
            tools.Children.Add(select);
            if(collection!="")tools.Children.Add(Btn("管理",EditCollection,"","plain"));
        }
        if(activeCount>0)tools.Children.Add(Btn("清除筛选",()=>{ApplyFilters(shelf.Cleared(pref.Filters));Render();},"\uE711","plain"));
        void Update(){
            if(query!=search.Text.Trim()){
                shelfLimit=0;
                (pageHost.Content as ScrollViewer)?.ScrollToTop();
            }
            query=search.Text.Trim();hint.Visibility=query==""?Visibility.Visible:Visibility.Hidden;
            var list=shelf.Select(state.Seasons,query,pref);
            holder.Content=list.Count==0?Stack(Txt(state.Seasons.Count==0?"从文件夹导入你的第一部番剧":favorites?"这个收藏夹里还没有匹配的番剧":"没有符合条件的番剧",19,"Muted",true),
                Btn(state.Seasons.Count==0?"添加文件夹":"查看全部番剧",()=>{if(state.Seasons.Count==0)SelectFolder();else{ApplyFilters([]);query="";Navigate(Library);}}).LeftAlign().Pad(0,16,0,0)).Pad(0,60,0,0):Cards(list);
        }
        var wait=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(130)};
        wait.Tick+=(_,_)=>{wait.Stop();if(!ending&&pageSearch==search&&search.IsLoaded)Update();};
        search.TextChanged+=(_,_)=>{wait.Stop();wait.Start();hint.Visibility=Visibility.Hidden;};
        search.Unloaded+=(_,_)=>wait.Stop();
        Update();
        var content=Stack(title.Pad(0,0,10,15),tools.Pad(0,0,0,16));
        if(!favorites)content.Children.Add(hub.LibraryNotice(bodyWidth));
        content.Children.Add(holder);
        return content;
    }
    void EditCollection()
    {
        var field=Field(collection);
        var panel=Stack(field);var dlg=Dialog("管理收藏夹",panel);
        void Change(string title){
            if(!TryCommit(()=>archive.RenameCollection(collection,title),dialog:true))return;
            collection=title;dlg.Close();Render();
        }
        panel.Children.Add(Row(Btn("重命名",()=>{if(field.Text.Trim()!="")Change(field.Text.Trim());},"","primary"),Btn("移除收藏夹",()=>{if(Confirm("只移除分组，保留全部番剧及评价？"))Change("");}).Pad(8,0,0,0)).Pad(0,12,0,0));dlg.ShowDialog();
    }
#if VERIFY
    bool Pass(Season s)=>CurrentShelf().Pass(s,pref.Filters);
#endif
    void Filter(){
        var shelf=CurrentShelf();
        var dict=ShelfQuery.Draft(pref.Filters);
        var p=Stack();var d=Dialog("筛选番剧",p);
        foreach(var (key,choices) in shelf.FilterOptions(state.Seasons,Statuses)){
            var select=Choice(choices.Where(x=>x!="").Prepend("不限"),dict.GetValueOrDefault(key,"不限"),v=>{if(v=="不限")dict.Remove(key);else dict[key]=v;});
            p.Children.Add(Line(key,select));
        }
        p.Children.Add(Txt("评分按所选分数及以上筛选。",13,"Muted").Pad(0,8,0,12));
        void Done(bool clear){ApplyFilters(clear?shelf.Cleared(pref.Filters):dict);d.Close();Render();}
        p.Children.Add(Row(Btn("应用筛选",()=>Done(false),"","primary"),Btn("全部清除",()=>Done(true)).Pad(8,0,0,0)));
        DialogFrame.ShowFlyout(d);
    }
    int historyLimit {get=>navigation.HistoryLimit;set=>navigation.HistoryLimit=value;}
    string historyQuery {get=>navigation.HistoryQuery;set=>navigation.HistoryQuery=value;}
    FrameworkElement History(){
        var grid=Stack();
        var text=pageSearch=Field(historyQuery,Math.Clamp(bodyWidth-255,110,196));text.ToolTip="输入番剧名搜索历史";
        int shown=0;
        DateTime? lastDay=null;
        var older=Btn("更早的记录",()=>{}).LeftAlign().Pad(0,6,0,10);
        older.Click+=(_,_)=>{historyLimit+=40;ShowHistory(true);};
        void ShowHistory(bool append=false){
            if(!append){grid.Children.Clear();lastDay=null;shown=0;}
            var key=text.Text.Trim();
            var recent=HistoryQuery.Read(state,key,historyLimit,shown);
            foreach(var group in recent.Rows.GroupBy(r=>r.Started.Date)){
                if(group.Key!=lastDay)grid.Children.Add(Txt(group.Key.ToString("yyyy 年 M 月 d 日"),15,"Muted",true).Pad(0,16,0,9));
                lastDay=group.Key;
                foreach(var row in group){
                    var h=row.Session;
                    var s=row.Season;
                    var e=row.Episode;
                    void Replay(){
                        if(s==null||e==null||row.CurrentFile(state) is not {} file){
                            Toast("这条历史的原视频已变化或不可用，请到番剧详情核对。");return;
                        }
                        Play(s,e,file,row.ResumePosition,sourceCurrent:()=>row.CurrentFile(state)==file);
                    }
                    var details=Btn("",()=>{if(s!=null)OpenDetail(s);},"\uE8A5","plain","番剧详情");
                    details.IsEnabled=s!=null;
                    var line=Pair(Stack(Txt(s?.Name??"无法确认番剧",16,"Text",true),Txt($"{row.Started:HH:mm}     ·     {(e==null?"已解除关联":Label(e))}     ·     看到 {Time(h.Position)}",13,"Muted").Pad(0,4,0,0)),
                        Row(details,Btn("",Replay,"\uE768","plain","继续播放"),
                        Btn("",()=>{if(Confirm("删除这条历史并重算统计？播放位置和状态会保留。")){if(TryCommit(()=>archive.RemoveHistory(h)))ShowHistory();}},"\uE74D","plain","删除记录")));
                    grid.Children.Add(Panel(line,Design.Group,14).Pad(0,0,0,8));
                }
            }
            shown=recent.Shown;
            older.Visibility=recent.More?Visibility.Visible:Visibility.Collapsed;
            if(grid.Children.Count==0)grid.Children.Add(Txt(key==""?"这里还没有观看记录":"没有找到这部番剧的观看记录",16,"Muted").Pad(0,25,0,0));
        }
        var debounce=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(130)};
        debounce.Tick+=(_,_)=>{debounce.Stop();if(!ending&&pageSearch==text&&text.IsLoaded)ShowHistory();};
        text.TextChanged+=(_,_)=>{historyQuery=text.Text;historyLimit=40;older.Visibility=Visibility.Collapsed;debounce.Stop();debounce.Start();};
        text.Unloaded+=(_,_)=>debounce.Stop();
        ShowHistory();
        return Stack(Pair(TitleLine("观看历史"),Row(Txt("搜索",14,"Muted").Pad(0,0,9,0),text,Btn("清空",()=>{
            if(Confirm("清空全部观看历史并重算统计？个人评价、观看进度和状态会保留。"))WithSnapshot(()=>{if(TryCommit(archive.ClearHistory))ShowHistory();});
        },"","plain"))),grid,older);
    }
    int year=DateTime.Now.Year;
    FrameworkElement Statistics()
    {
        var stats=new YearStatistics(state,year,DateTime.Now.Year);
        var select=Choice(stats.Years.Select(x=>x.ToString()),year.ToString(),x=>{year=int.Parse(x);Render();});
        var p=Stack(Pair(TitleLine("个人统计"),select),
            Txt($"累计观看 {Duration(stats.LifetimeSeconds)}，档案中有 {stats.Completed} 季标为看完。",15,"Muted").Pad(0,0,0,20));
        var lead=Txt($"{year} 年，你看了 {stats.Seasons} 季，共 {stats.Episodes} 集",22,"Text",true,true);
        p.Children.Add(Panel(Stack(lead,Txt($"播放 {Duration(stats.Seconds)}    ·    重看 {stats.Rewatches} 轮    ·    {stats.Days.Count} 天有观看记录",15,"Muted",false,true).Pad(0,8,0,6),
            Txt("常看类型    "+(stats.Genres.Length>0?string.Join("  /  ",stats.Genres):"暂无记录"),14,"Muted")),Design.Sheet,22));
        var heat=new UniformGrid{Rows=7,Columns=54};
        var start=new DateTime(year,1,1);int offset=((int)start.DayOfWeek+6)%7;
        for(int i=0;i<378;i++){
            var d=start.AddDays(i%54*7+i/54-offset);double v=stats.Days.GetValueOrDefault(d);
            heat.Children.Add(new SoftBorder{Margin=new(1),Height=12,CornerRadius=new(3),Background=B("Text"),Opacity=d.Year!=year?0:v==0?.08:Math.Min(1,.28+v/7200),
                IsHitTestVisible=d.Year==year,ToolTip=d.Year==year?$"{d:MM-dd}  {Duration(v)}":null});
        }
        p.Children.Add(Txt("观看日历",19,"Text",true).Pad(0,24,0,13));p.Children.Add(heat);
        var bars=new UniformGrid{Columns=12};var month=stats.MonthHours;
        double peak=Math.Max(.01,month.Max());
        for(int i=0;i<12;i++){
            var label=month[i] is >0 and <.1?"<0.1":$"{month[i]:0.#}";
            var column=Stack(Txt(label,12,"Muted").Center(),new SoftBorder{CornerRadius=new(6),Height=Math.Max(2,85*month[i]/peak),Background=B("Text")}.Pad(5,6,5,5),Txt($"{i+1} 月",12).Center()).AtBottom();
            column.ToolTip=$"{i+1} 月   {Duration(month[i]*3600)}";
            bars.Children.Add(column);
        }
        p.Children.Add(Txt("每月观看小时数",19,"Text",true).Pad(0,23,0,9));p.Children.Add(bars);
        var ratings=stats.Ratings.Select(x=>$"{x.Rating} 分 · {x.Count} 季");
        p.Children.Add(Txt("看过作品的个人评分",19,"Text",true).Pad(0,24,0,9));p.Children.Add(Txt(stats.Ratings.Length>0?string.Join("     ",ratings):"暂无评分",15,"Muted",false,true));
        return p;
    }
}
