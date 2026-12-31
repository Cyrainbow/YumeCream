using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using static AnimeDesk.Ui;

namespace AnimeDesk;

// One navigation visit. File, catalog and player operations stay behind their
// own boundaries. Only the visible result set and selection belong to this page.
internal sealed class GalleryPage : Grid, IDisposable
{
    readonly GalleryArchive archive;
    readonly Func<GalleryFilter,IReadOnlyList<GalleryGroup>> query;
    readonly Func<GalleryItem,string> resolve;
    readonly GalleryDialogs dialogs;
    readonly GalleryCommands actions;
    readonly GalleryWall wall;
    readonly ContentControl header=new(), batch=new(), empty=new();
    readonly TextBox search=Field();
    readonly Slider size;
    readonly DispatcherTimer resize=new(){Interval=TimeSpan.FromMilliseconds(320)};
    readonly DispatcherTimer typing=new(){Interval=TimeSpan.FromMilliseconds(175)};
    readonly CancellationTokenSource lifetime=new();
    GalleryFilter filter=new();
    IReadOnlyList<GalleryGroup> groups=[];
    IReadOnlyList<GalleryTile> tiles=[];
    Dictionary<string,GalleryGroup> owners=new();
    GalleryPreview? preview;
    bool disposed,resetting;
    internal event Action<GalleryPreview?>? Present;
    internal event Action<bool>? FullScreen;
    internal bool Viewing=>preview!=null;
    internal bool Busy=>actions.Busy;

    internal GalleryPage(GalleryArchive archive,Func<GalleryFilter,IReadOnlyList<GalleryGroup>> query,
        GalleryDialogs dialogs,GalleryCommands actions,Func<GalleryItem,string> resolve,string cache)
    {
        this.archive=archive;this.query=query;this.resolve=resolve;this.dialogs=dialogs;this.actions=actions;
        wall=new(cache);
        size=new Slider{Width=104,Minimum=88,Maximum=320,Value=archive.TileHeight,
            SmallChange=8,LargeChange=32,VerticalAlignment=VerticalAlignment.Center,Foreground=B("Text")};
        AutomationProperties.SetName(size,"缩略图大小");
        AutomationProperties.SetName(search,"搜索截图中的番剧");
        search.Visibility=Visibility.Collapsed;
        search.Margin=new(0,0,0,12);
        header.HorizontalContentAlignment=batch.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        empty.HorizontalAlignment=HorizontalAlignment.Center;
        empty.VerticalAlignment=VerticalAlignment.Center;
        var body=new Grid();
        body.Children.Add(wall);body.Children.Add(empty);
        RowDefinitions.Add(new(){Height=GridLength.Auto});RowDefinitions.Add(new());
        RowDefinitions.Add(new(){Height=GridLength.Auto});
        SetRow(body,1);SetRow(batch,2);
        Children.Add(Stack(header,search));Children.Add(body);Children.Add(batch);
        wall.Open+=Open;
        wall.More+=tile=>Menu(tile.Versions[0].Id);
        wall.SelectionChanged+=Selection;
        size.ValueChanged+=(_,_)=>{
            if(resetting||disposed)return;
            wall.TileHeight=size.Value;
            resize.Stop();resize.Start();
        };
        resize.Tick+=(_,_)=>CommitSize();
        search.TextChanged+=(_,_)=>{if(!resetting){typing.Stop();typing.Start();}};
        typing.Tick+=(_,_)=>{typing.Stop();Apply(filter with{Text=search.Text.Trim()});};
        actions.Changed+=Refresh;
        actions.Imported+=Reset;
        actions.Activity+=Activity;
        Refresh();
    }

    internal static bool ImagePath(string path)=>Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp";
    internal void Import(string[] paths)=>actions.Import(paths.Where(ImagePath).ToArray(),lifetime.Token);
    internal void Cancel()=>actions.Cancel();
    internal void PickImages()=>actions.PickImages(lifetime.Token);

    internal void CommitSize()
    {
        if(!resize.IsEnabled)return;
        resize.Stop();
        if(!actions.Save(()=>archive.SetDisplay(tileHeight:size.Value))){
            resetting=true;size.Value=archive.TileHeight;resetting=false;wall.TileHeight=size.Value;
        }
    }

    internal void Search()
    {
        search.Visibility=Visibility.Visible;search.Focus();search.SelectAll();
    }
    internal bool Escape()
    {
        if(wall.Selected.Count>0){wall.ClearSelection();return true;}
        if(search.IsVisible){Reset();return true;}
        return false;
    }
    void Reset()
    {
        if(disposed)return;
        typing.Stop();resetting=true;search.Clear();resetting=false;
        search.Visibility=Visibility.Collapsed;Apply(new());
    }
    void Apply(GalleryFilter value)
    {
        filter=value;wall.ClearSelection();Refresh(true);
    }

    Button Tab(string title,bool selected,Action click)=>Btn(title,click,"",selected?"selected":"plain").Pad(0,0,3,0);

    void Header()
    {
        // Don't rebuild a slider during a drag or a focused search box during typing.
        if(size.Parent is System.Windows.Controls.Panel old)old.Children.Remove(size);
        var tools=Row(Btn("",()=>{if(search.IsVisible){search.Text="";search.Visibility=Visibility.Collapsed;}else Search();},
                "\uE721","plain","搜索番剧"),
            Btn("",Filter,"\uE71C","plain","筛选"),
            Btn("",()=>{if(actions.Save(()=>archive.SetDisplay(blur:!archive.Blur)))Refresh();},
                archive.Blur?"\uED1A":"\uE7B3",archive.Blur?"selected":"plain",archive.Blur?"显示缩略图":"模糊缩略图"),
            Btn("",PickImages,"\uE8B5","plain","导入图片"),Btn("",Options,"\uE712","plain","图库选项"));
        var top=Pair(Txt("截图库",Design.PageTitle,"Text",true),tools);
        var album=archive.Albums.FirstOrDefault(a=>a.Id==filter.AlbumId);
        var tabs=new WrapPanel();
        tabs.Children.Add(Tab("全部",filter.Favorite==null&&album==null,Reset));
        tabs.Children.Add(Tab("收藏",filter.Favorite==true&&album==null,()=>Apply(filter with{AlbumId="",Favorite=true})));
        var albums=Tab(album?.Name??"相册",album!=null,Albums);
        albums.MaxWidth=144;tabs.Children.Add(albums);
        var mode=Btn(archive.BySeries?"时间流":"按番剧",()=>{
            if(actions.Save(()=>archive.SetDisplay(bySeries:!archive.BySeries)))Refresh(true);
        },archive.BySeries?"\uE823":"\uE8B3","plain");
        if((filter with{Favorite=null,AlbumId=""})!=new GalleryFilter()||filter.Favorite==false)
            tabs.Children.Add(Btn("重置",Reset,"\uE711","plain"));
        var bar=Pair(tabs,Row(mode,size.Pad(10,0,7,0)));
        header.Content=Stack(top,bar.Pad(0,13,0,12));
    }

    void Filter()
    {
        var formats=archive.All().Select(i=>Path.GetExtension(i.Path).TrimStart('.').ToUpperInvariant());
        if(dialogs.Filters(filter,formats) is {} next)Apply(next);
    }
    void Options()
    {
        List<(string,Action)> list=[
            ("导入图片",PickImages),("新建相册",CreateAlbum),
            ("截图存储位置",()=>actions.Storage(lifetime.Token)),
            ("清理缩略图缓存",()=>actions.ClearCache(wall.ClearCacheAsync,lifetime.Token))
        ];
        if(actions.RecoveryPending)list.Add(("重试恢复上次删除",()=>actions.Recover(lifetime.Token)));
        dialogs.Menu("截图库",list);
    }

    void Albums()
    {
        var list=new List<(string,Action)>();
        foreach(var a in archive.Albums){
            list.Add((a.Name,()=>Apply(filter with{Favorite=null,AlbumId=a.Id})));
            if(a.Id!=filter.AlbumId)continue;
            list.Add(("重命名当前相册",()=>{
                if(dialogs.AlbumName(a.Name) is {} name&&actions.Save(()=>archive.RenameAlbum(a.Id,name)))Refresh();
            }));
            list.Add(("删除当前相册",()=>{
                if(DialogFrame.Confirm(Window.GetWindow(this),"删除相册「"+a.Name+"」？所有图片和其他相册都会保留。")&&
                    actions.Save(()=>archive.DeleteAlbum(a.Id)))Reset();
            }));
        }
        list.Add(("新建相册",CreateAlbum));dialogs.Menu("我的相册",list);
    }
    void CreateAlbum()
    {
        if(dialogs.AlbumName() is not {} name)return;
        var id="";
        if(actions.Save(()=>id=archive.CreateAlbum(name)))Apply(new(AlbumId:id));
    }

    GalleryTile Project(GalleryGroup group)
    {
        var title=group.Title+(group.SeasonNumber is {} season?" · 第 "+season+" 季":"");
        var label=group.EpisodeNumber is {} ep?(group.EpisodeKind=="正片"?$"第 {ep:0.##} 集":$"{group.EpisodeKind} {ep:0.##}"):"";
        var lookup=resolve;
        GalleryPhoto Photo(GalleryItem item){
            var local=item.CreatedUtc.ToLocalTime();
            string position=item.Imported?"":Time(item.Position);
            var caption=string.Join("  ·  ",new[]{title,label,position}.Where(t=>t!=""));
            var details=caption+"\n"+local.ToString("yyyy-MM-dd  HH:mm:ss")+"\n"+
                (item.Imported?"导入图片":item.Subtitles?"带字幕":"无字幕")+
                (group.SourceFile!=""?"\n"+group.SourceFile:"")+"\n"+Path.GetFileName(item.Path);
            return new(item.Id,()=>lookup(item),caption,details,item.Subtitles,group.CanReplay){
                ReplayLabel=item.ReplayLabel,VideoPath=group.VideoPath,Inspect=()=>actions.Inspect(item)};
        }
        string day=group.CreatedUtc.ToLocalTime().ToString("yyyy 年 M 月 d 日");
        return new(group.Id,archive.BySeries?title:day,group.Items.Select(Photo).ToArray(),group.Favorite){
            SectionKey=archive.BySeries?"season/"+group.SeasonId:"date/"+day
        };
    }

    internal void Refresh()=>Refresh(false);
    void Refresh(bool reset)
    {
        if(disposed)return;
        groups=query(filter);
        if(archive.BySeries)groups=groups.GroupBy(g=>g.SeasonId).SelectMany(s=>s).ToArray();
        tiles=groups.Select(Project).ToArray();
        owners=groups.SelectMany(g=>g.Items.Select(i=>(i.Id,g))).ToDictionary(x=>x.Id,x=>x.g);
        Header();
        wall.Show(tiles,archive.Blur,size.Value,reset);
        empty.Content=groups.Count!=0?null:Empty();
        preview?.Refresh(tiles);
        Selection();
    }
    FrameworkElement Empty()
    {
        bool blank=archive.All().Count==0;
        return Stack(Glyph("\uEB9F",38,"Muted").Pad(0,0,0,15),
            Txt(blank?"保存喜欢的画面":filter.AlbumId!=""?"相册里还没有匹配的图片":"没有匹配的图片",20,"Text",true).Center(),
            Txt(blank?"在播放器中点击截图，或把本地图片拖到这里。":"试试其他筛选条件，或回到全部截图。",14,"Muted",false,true).Center().Pad(0,8,0,19),
            Btn(blank?"导入图片":"查看全部",blank?PickImages:Reset,blank?"\uE8B5":"","primary").Center());
    }

    void Activity(bool busy)
    {
        if(disposed)return;
        if(preview!=null)preview.IsEnabled=!busy;
        header.IsEnabled=wall.IsEnabled=empty.IsEnabled=search.IsEnabled=!busy;
        Selection();
    }
    void Selection()
    {
        if(disposed)return;
        if(Busy){batch.Content=Pair(Txt("正在处理图片…",14,"Muted"),Btn("取消",actions.Cancel,"","plain"));return;}
        var ids=wall.Selected;
        if(ids.Count==0){batch.Content=null;return;}
        var chosen=groups.Where(g=>ids.Contains(g.Id)).ToArray();
        if(chosen.Length==0){batch.Content=null;return;}
        var selection=chosen.Select(g=>g.Primary).ToArray();
        bool favorite=!chosen.All(g=>g.Favorite);
        var bar=new WrapPanel();
        bar.Children.Add(Btn(favorite?"收藏":"取消收藏",()=>actions.Star(selection,favorite),"\uEB51","plain"));
        bar.Children.Add(Btn("加入相册",()=>actions.AddToAlbum(selection),"\uE710","plain"));
        if(filter.AlbumId!="")bar.Children.Add(Btn("从相册移除",()=>actions.RemoveFromAlbum(selection,filter.AlbumId),"","plain"));
        var matching=chosen.SelectMany(g=>g.MatchingItems).ToArray();
        bar.Children.Add(Btn($"导出 {matching.Length} 张",()=>actions.Export(matching,lifetime.Token),"\uE896","plain"));
        bar.Children.Add(Btn("删除",()=>actions.Delete(chosen.SelectMany(g=>g.Items).ToArray(),lifetime.Token),"\uE74D","plain"));
        batch.Content=Pair(bar,Btn($"取消选择  {selection.Length}",wall.ClearSelection,"","plain")).Pad(0,9,0,0);
    }
    void Menu(string id)
    {
        var prior=preview;
        if(owners.TryGetValue(id,out var group))
            actions.More(group,group.Items.First(i=>i.Id==id),filter.AlbumId,lifetime.Token,
                ()=>preview==prior&&(prior==null||prior.IsShowing(id))&&owners.GetValueOrDefault(id)==group);
    }
    void Open(GalleryTile tile)
    {
        if(Viewing||Busy||disposed)return;
        var view=preview=new GalleryPreview(tiles,tile.Id,archive.Blur,wall.Thumbnail);
        view.FullScreen+=on=>FullScreen?.Invoke(on);
        view.Closed+=()=>{if(preview==view)Dismiss();};
        view.More+=photo=>Menu(photo.Id);
        view.Replay+=photo=>{
            if(!owners.TryGetValue(photo.Id,out var group))return;
            var item=group.Items.First(i=>i.Id==photo.Id);
            Dismiss();actions.Replay(item);
        };
        view.Favorite+=photo=>{
            if(owners.TryGetValue(photo.Id,out var group))actions.Star([group.Primary],!group.Favorite);
        };
        Present?.Invoke(view);
    }
    void Dismiss()
    {
        if(preview is not {} current)return;
        preview=null;
        current.ExitFullScreen();
        Present?.Invoke(null);
        current.Dispose();
        wall.Focus();
    }
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        typing.Stop();resize.Stop();
        lifetime.Cancel();lifetime.Dispose();
        actions.Changed-=Refresh;actions.Imported-=Reset;actions.Activity-=Activity;
        Dismiss();wall.Dispose();
    }
}
