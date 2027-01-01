using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static AnimeDesk.Ui;

namespace AnimeDesk;
internal sealed partial class Shell
{

    static IReadOnlyList<string> Statuses=>ShelfQuery.Statuses;
    static IReadOnlyList<string> Kinds=>EpisodeQuery.Categories;
    static string Label(Episode e)=>EpisodeQuery.Label(e);
    static IEnumerable<MediaFile> Files(Season s)=>SeasonQuery.Files(s);
    static string SeasonKey(Season s)=>SeasonQuery.Series(s);
#if VERIFY
    static bool Available(Season s)=>SeasonQuery.Available(s);
    static int CountLocal(Season s)=>SeasonQuery.CountLocal(s);
#endif
    // Mask passive artwork before consulting the cache. Explicit gallery
    // previews have their own per-picture reveal control.
    BitmapImage? ArtworkImage(string? path,int width=480)
    {
        if(gallery.Blur&&GalleryView.ManagedArtwork(GalleryPaths.ArtworkName(profile.Root,path)))return null;
        return Picture(path,width);
    }

    // The window only paints its theme color. Artwork always belongs to the
    // current work and lives inside its own layout, moving with the page.
    BitmapImage? FeatureImage(Season s,bool home)
    {
        GalleryItem? favorite=null;
        string? Favorite(string id){
            if(gallery.Blur)return null;
            favorite=gallery.LatestFavoriteItem(id);
            return favorite?.Path;
        }
        foreach(var (path,width) in HomeQuery.Artwork(s,home,pref,Favorite)){
            if(favorite!=null&&path==favorite.Path){
                if(GalleryView.ImageAt(GalleryPath(favorite),width) is {} shot)return shot;
            }else if(ArtworkImage(path,width) is {} image)return image;
        }
        return null;
    }

    static Image ApplicationLogo(double size)
    {
        var mark=new Image{Source=AppProfile.Mark,Width=size,Height=size,IsHitTestVisible=false};
        RenderOptions.SetBitmapScalingMode(mark,BitmapScalingMode.HighQuality);
        AutomationProperties.SetName(mark,AppProfile.ProductName);
        return mark;
    }

    FrameworkElement Welcome()
    {
        var choose=Btn("添加文件夹",SelectFolder,"\uE8B7","primary");
        var video=Btn("导入视频",SelectFiles,"\uE8B5");
        foreach(var button in new[]{choose,video}){
            button.Padding=new(19,11,19,11);
            button.Resources["ControlRadius"]=new CornerRadius(Design.Action);
        }
        var restoreLink=Btn("从备份恢复",()=>{settingsTab="数据与备份";Navigate("设置");},"","plain");
        restoreLink.Content=Txt("从备份恢复",13,"Muted");
        var group=Stack(ApplicationLogo(76).Center().Pad(0,0,0,14),
            Txt("从第一部番剧开始",viewWidth<960?27:29,"Text",true).Center(),
            Txt("将视频或文件夹拖到这里，或从电脑中选择",15,"Muted").Center().Pad(0,9,0,0),
            Row(choose,video.Pad(12,0,0,0)).Center().Pad(0,26,0,0),
            restoreLink.Center().Pad(0,12,0,0));
        group.VerticalAlignment=VerticalAlignment.Center;
        var area=new Grid{MinHeight=Math.Max(0,viewHeight-136)};
        area.Children.Add(group);
        return area;
    }

    bool Compact => viewHeight<680;
    int HomeColumns=>bodyWidth<500?2:Compact?Math.Max(columnCount,(int)Math.Ceiling((bodyWidth-16)/162)):columnCount;
    int WideColumns=>Math.Max(2,columnCount*2/3);
    FrameworkElement Feature(Season s)
    {
        var playback=PlaybackSummary.For(s);
        var (ep,file)=playback;
        var image=FeatureImage(s,true);
        bool portrait=image!=null&&image.PixelWidth<image.PixelHeight*1.24;
        double height=Compact?viewHeight*.30:image==null?Math.Clamp(viewHeight*.32,204,292):Math.Clamp(viewHeight*.39,218,376);
        var zone=new Grid{MinHeight=height,Margin=new(0,Compact?2:6,16,Compact?10:18)};
        var info=Stack();
        if(image!=null){
            var imageHeight=portrait?height-10:Math.Min(height,(bodyWidth*.5)*image.PixelHeight/image.PixelWidth);
            var imageWidth=Math.Min(bodyWidth*(portrait?.33:.5),imageHeight*image.PixelWidth/image.PixelHeight);
            imageWidth=Math.Min(imageWidth,Math.Max(48,bodyWidth-286));
            imageHeight=imageWidth*image.PixelHeight/image.PixelWidth;
            var art=new SoftBorder{Width=imageWidth,Height=imageHeight,CornerRadius=new(Design.Sheet),Background=Fill(image),
                HorizontalAlignment=portrait?HorizontalAlignment.Left:HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center};
            RenderOptions.SetBitmapScalingMode(art,BitmapScalingMode.HighQuality);
            zone.Children.Add(art);
            info.Margin=portrait?new(imageWidth+24,0,0,0):new(0,0,imageWidth+24,0);
        }
        var heading=Txt(s.Name,Math.Clamp(bodyWidth*.038,26,40),"Text",true);
        heading.TextWrapping=TextWrapping.Wrap;
        heading.MaxHeight=heading.LineHeight*2+1;
        heading.ToolTip=s.Name;
        info.Children.Add(heading);
        var subtitle=new List<string>{$"第 {s.Number} 季"};
        if(ep!=null)subtitle.Add(Label(ep));
        else subtitle.Add(Files(s).Any(f=>f.Pending)?"视频归属待确认":Files(s).Any()?"本地视频不可用":"已加入个人档案");
        if(playback.Continuing&&file!=null)subtitle.Add(Time(file.Position)+(file.Duration>0&&(image==null||bodyWidth>=590)?" / "+Time(file.Duration):""));
        info.Children.Add(Txt(string.Join("   ·   ",subtitle),15,"Muted").Pad(0,8,0,0));
        double ratio=playback.Ratio;
        if(ratio>0&&ratio<1){
            var progress=new SoftBorder{Height=3,Width=224,CornerRadius=new(1.5),Background=B("Selected"),
                Child=new SoftBorder{Width=224*ratio,CornerRadius=new(1.5),Background=B("Accent")}.LeftAlign()};
            info.Children.Add(progress.LeftAlign().Pad(0,12,0,0));
        }
        var actions=Row();
        if(ep!=null)actions.Children.Add(Btn(playback.ActionText("开始播放"),()=>Play(s),"\uE768","primary").Pad(0,0,10,0));
        actions.Children.Add(Btn("查看详情",()=>OpenDetail(s),"",ep==null?"primary":""));
        foreach(Button c in actions.Children){c.Padding=new(18,11,18,11);c.Resources["ControlRadius"]=new CornerRadius(Design.Action);}
        info.Children.Add(actions.Pad(0,Compact?15:22,0,0));
        info.VerticalAlignment=VerticalAlignment.Center;
        zone.Children.Add(info);
        return zone;
    }

    FrameworkElement Home()
    {
        if(state.Seasons.Count==0)return Welcome();
        var list=Stack();
        var home=HomeQuery.Read(state.Seasons,pref,heroSeed,HomeColumns,WideColumns);
        if(home.Hero!=null)list.Children.Add(Feature(home.Hero));
        foreach(var (name,rows,wide) in home.Rows){
            list.Children.Add(Pair(Txt(name,Design.SectionTitle,"Text",true),Btn("",()=>Navigate(name switch{"我的收藏"=>"收藏","继续观看"=>"历史",_=>Library}),"\uE76C","plain","查看全部")).Pad(0,2,8,Compact?6:10));
            list.Children.Add(Cards(rows,wide));
        }
        if(list.Children.Count==0)list.Children.Add(Btn("打开番剧库",()=>Navigate(Library)).LeftAlign());
        return list;
    }
    readonly int heroSeed=Random.Shared.Next();
    int shelfLimit {get=>navigation.ShelfLimit;set=>navigation.ShelfLimit=value;}
    FrameworkElement Cards(IEnumerable<Season> items,bool wide=false)
    {
        int cols=wide?WideColumns:page=="首页"?HomeColumns:columnCount;
        double width=Math.Floor((bodyWidth-16)/cols)-14;
        var panel=new WrapPanel();
        var more=Btn("显示更多",()=>{}).LeftAlign();
        var queue=new Queue<Season>(items);
        bool shelf=page is Library or "收藏";
        void Add(int count)
        {
            for(int i=0;i<count && queue.TryDequeue(out var s);i++)
                panel.Children.Add(Card(s,width,wide));
            more.Visibility=queue.Count==0?Visibility.Collapsed:Visibility.Visible;
        }
        more.Click+=(_,_)=>{
            Add(cols*5);
            if(shelf)shelfLimit=panel.Children.Count;
        };
        Add(shelf?Math.Max(shelfLimit,cols*5):cols*5);
        return Stack(panel,more);
    }
    static SoftBorder Poster(Season s,BitmapImage? pic)
    {
        var tile=new SoftBorder{CornerRadius=new(Design.Poster),Background=pic!=null?Fill(pic):B("Cover")};
        if(pic==null){
            // A typographic placeholder stays legible offline and never
            // invents a scene or presents generic artwork as a real cover.
            var mark=Txt(SeasonDetail.Initials(s.Name),26,"CoverInk").Center();
            tile.Child=Stack(mark,Txt($"第 {s.Number} 季",12,"Muted").Center().Pad(0,4,0,0));
            ((FrameworkElement)tile.Child).VerticalAlignment=VerticalAlignment.Center;
        }else RenderOptions.SetBitmapScalingMode(tile,BitmapScalingMode.HighQuality);
        return tile;
    }
    readonly HashSet<string> incomingCovers=[];
    FrameworkElement Card(Season s,double w,bool wide)
    {
        double h=Math.Round(w*(wide?.56:1.47));
        var pic=(wide?ArtworkImage(s.Background,640):null)??ArtworkImage(s.Cover,420);
        var tile=new Grid{Height=h,Width=w};
        var face=Poster(s,pic);
        if(pic!=null && incomingCovers.Remove(s.Id)){
            face.Opacity=0;
            face.Loaded+=(_,_)=>Fade(face,1,210);
        }
        tile.Children.Add(face);
        var playback=PlaybackSummary.For(s);
        var ep=playback.Episode;
        var card=Btn("",()=>OpenDetail(s),"","plain",SeasonLabel(s));
        card.Padding=new(0);card.BorderThickness=new(0);card.Content=null;
        card.Height=h;tile.Children.Add(card);
        card.Resources["ControlRadius"]=face.CornerRadius;
        double ratio=playback.Ratio;
        if(ratio>0&&ratio<.999){
            var line=new SoftBorder{Height=3,Background=pic==null?B("Accent"):Brushes.White,CornerRadius=new(2),Width=(w-30)*ratio,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Bottom,IsHitTestVisible=false}.Pad(15,0,0,11);tile.Children.Add(line);
        }
        // Keep the whole poster keyboard reachable. Build the extra actions
        // only on first hover or keyboard focus, not for every offscreen item.
        Grid? over=null;
        Grid Actions(){
            var layer=new Grid{Opacity=0,IsHitTestVisible=false};
            layer.Children.Add(new SoftBorder{CornerRadius=face.CornerRadius,Background=Ink("#63081019"),IsHitTestVisible=false});
            if(ep!=null){
                var play=Btn("",()=>Play(s),"\uE768","glass","播放").LeftAlign();
                play.Width=play.Height=54;play.HorizontalAlignment=HorizontalAlignment.Center;play.VerticalAlignment=VerticalAlignment.Center;
                play.Resources["ControlRadius"]=new CornerRadius(Design.Group);
                layer.Children.Add(play);
            }
            var fav=Btn("",()=>Favorite(s),s.Favorite?"\uEB52":"\uEB51","ghost",s.Favorite?"取消收藏":"收藏");
            fav.HorizontalAlignment=HorizontalAlignment.Right;fav.VerticalAlignment=VerticalAlignment.Top;layer.Children.Add(fav.Pad(0,5,6,0));
            var more=Btn("",()=>Options(s),"\uE712","ghost","更多");more.VerticalAlignment=VerticalAlignment.Bottom;more.HorizontalAlignment=HorizontalAlignment.Right;
            layer.Children.Add(more.Pad(0,0,5,8));
            if(ep!=null)layer.Children.Add(Txt(Label(ep),12,"#FFFFFF").Pad(16,0,43,20).AtBottom());
            tile.Children.Add(layer);
            return layer;
        }
        void ShowActions(){
            bool show=tile.IsMouseOver||tile.IsKeyboardFocusWithin;
            if(show)over??=Actions();
            if(over!=null){over.IsHitTestVisible=show;Fade(over,show?1:0);}
            if(ep!=null&&face.Child!=null)Fade(face.Child,show?0:1,show?95:145);
        }
        tile.MouseEnter+=(_,_)=>ShowActions();tile.MouseLeave+=(_,_)=>ShowActions();tile.IsKeyboardFocusWithinChanged+=(_,_)=>ShowActions();
        tile.MouseRightButtonUp+=(_,e)=>{e.Handled=true;Options(s);};
        var caption=Txt(SeasonDetail.Caption(s,pref.Group),15,"Text");
        caption.ToolTip=s.Name;caption.TextAlignment=TextAlignment.Left;
        var item=Stack(tile,caption.Pad(2,8,2,0));item.Width=w;
        return item.Pad(0,0,14,page=="首页"&&Compact?12:20);
    }
    void Favorite(Season s){
        if(!TryCommit(()=>edits.Favorite(s)))return;
        Render(true);Toast(s.Favorite?"已加入收藏":"已取消收藏");
    }
    static string SeasonLabel(Season s)=>s.Name+"  ·  第 "+s.Number+" 季";
    FrameworkElement Detail(Season s,out UIElement section)
    {
        var cover=ArtworkImage(s.Cover);
        var scene=FeatureImage(s,false);
        var view=new SeasonDetail(s,s.Metadata.Cast.Count>0,s.Metadata.Related.Any(x=>x.Animation),
            gallery.HasCaptures(s.Id));
        var ep=view.Playback.Episode;
        var actions=Row();
        if(ep!=null)actions.Children.Add(Btn(view.Playback.ActionText("播放")+"  "+Label(ep),()=>Play(s),"\uE768","primary"));
        else if(Files(s).Any(f=>f.Pending))actions.Children.Add(Btn("确认视频归属",()=>ManageFiles(s),"\uE946","primary"));
        else actions.Children.Add(Btn("关联本地视频",()=>LinkFile(s),"\uE8B7","primary"));
        actions.Children.Add(Btn("",()=>Favorite(s),s.Favorite?"\uEB52":"\uEB51","",s.Favorite?"取消收藏":"收藏").Pad(10,0,10,0));
        actions.Children.Add(Btn("",()=>Options(s),"\uE712","","更多操作"));
        var intro=Txt(view.Summary,14,"Muted");
        if(string.IsNullOrWhiteSpace(intro.Text))intro.Visibility=Visibility.Collapsed;
        var heading=Txt(s.Name,bodyWidth<780?27:31,"Text",true);heading.ToolTip=s.Name;
        var info=Stack(heading,Txt(view.Metadata,14,"Muted").Pad(0,8,0,8),intro,actions.Pad(0,18,0,0));
        info.VerticalAlignment=VerticalAlignment.Center;
        var top=new DockPanel{MinHeight=Compact?140:166};
        if(cover!=null){
            var poster=Poster(s,cover);poster.Width=Math.Min(Compact?96:120,Math.Max(56,bodyWidth-312));poster.Height=poster.Width*1.5;
            top.Children.Add(poster.Pad(0,0,22,0));
        }
        if(scene!=null&&bodyWidth>=500&&(cover==null||bodyWidth>=880)){
            double width=Math.Min(Compact?246:312,bodyWidth*.34);
            var picture=new SoftBorder{Width=width,Height=Math.Min(180,width*scene.PixelHeight/scene.PixelWidth),
                Background=Fill(scene),CornerRadius=new(Design.Poster),VerticalAlignment=VerticalAlignment.Center};
            RenderOptions.SetBitmapScalingMode(picture,BitmapScalingMode.HighQuality);
            DockPanel.SetDock(picture,Dock.Right);top.Children.Add(picture.Pad(20,0,0,0));
        }
        top.Children.Add(info);
        var list=Stack(top.Pad(0,Compact?2:10,18,Compact?14:24));
        tab=view.SelectTab(tab);
        var switches=new WrapPanel();
        foreach(var label in view.Tabs)switches.Children.Add(Btn(label,()=>{if(tab!=label){tab=label;Render();}},"",tab==label?"selected":"plain"));
        list.Children.Add(switches.Pad(0,0,12,Compact?12:18));
        section=tab switch{
            "我的截图"=>Gallery(s),
            "我的评价"=>Review(s),
            "剧集"=>Episodes(s,ep),
            _=>Panel(Stack(Row(Btn(s.BangumiId>0?"重新匹配":"匹配 Bangumi",()=>hub.Match(s)),Btn("编辑资料",()=>Edit(s)).Pad(8,0,0,0)).Pad(0,0,0,12),hub.Info(s,tab)),Design.Sheet,18,"Raised")
        };
        list.Children.Add(section);
        return list;
    }
    FrameworkElement Episodes(Season s,Episode? next)
    {
        var episodes=new EpisodeQuery(state.Seasons,s,kind,BgmMerge.Aired);
        var seasons=episodes.Seasons;
        var tabs=new WrapPanel();
        Button DropButton(string label,Action open,string? tip=null){
            var b=Btn(label,open,tip:tip);
            ((StackPanel)b.Content).Children.Add(Glyph("\uE70D",11).Pad(10,0,0,0));
            return b;
        }
        if(seasons.Length>1)tabs.Children.Add(DropButton($"第 {s.Number} 季",()=>Choose("切换季度",seasons.Select(x=>(SeasonLabel(x),(Action)(()=>OpenDetail(x)))))).Pad(0,0,9,5));
        tabs.Children.Add(DropButton(s.Status,()=>Status(s),s.Manual?"手动指定，点击可恢复自动管理":"观看状态").Pad(0,0,12,5));
        kind=episodes.Kind;
        if(episodes.Kinds.Length>1)foreach(var k in episodes.Kinds)tabs.Children.Add(Btn(k,()=>{kind=k;Render(true);},"",k==kind?"selected":"plain"));
        var list=Stack(Pair(tabs,Btn("文件与版本",()=>ManageFiles(s),"\uE8B7","plain")).Pad(0,0,10,10));
        if(episodes.Items.Length==0){list.Children.Add(Txt("还没有本地剧集，可以先收藏或关联视频。",15,"Muted"));return list;}
        var grid=new WrapPanel();
        if(episodes.HasPending)list.Children.Add(Btn("有待确认的文件，查看识别结果",()=>ManageFiles(s),"\uE946").LeftAlign().Pad(0,0,0,12));
        var missing=episodes.Missing;
        if(missing.Length>0)list.Children.Add(Txt("本地缺少   "+string.Join("、",missing.Take(16))+(missing.Length>16?" …":"")+"  集",14,"Muted").Pad(2,0,0,12));
        foreach(var (e,f,heading,subtitle) in episodes.Items){
            if(heading!=null){
                if(grid.Children.Count>0){list.Children.Add(grid);grid=new WrapPanel();}
                list.Children.Add(Txt(heading,14,"Muted").Pad(2,4,0,9));
            }
            var pct=PlaybackSummary.RatioOf(f);
            var btn=Btn("",()=>{if(f==null||f.Problem!="")ManageFiles(s,e);else Play(s,e);},"","",e.Name!=""?e.Name:Label(e));
            btn.HorizontalContentAlignment=HorizontalAlignment.Stretch;btn.Padding=new(16,12,16,12);
            btn.Resources["ControlRadius"]=new CornerRadius(Design.Tile);
            btn.Width=Math.Max(125,Math.Floor((bodyWidth-18)/Math.Max(2,columnCount))-10);btn.Margin=new(0,0,10,12);
            if(e==next)btn.BorderBrush=B("Focus");
            var icon=e.Watched?"\uE73E":e==next?"\uE768":"";
            var box=Stack(Pair(Txt(e.Number.ToString("00.##"),17,"Text",true),Glyph(icon,15)),Txt(subtitle,12,"Muted").Pad(0,5,0,0));
            box.Children.Add(new SoftBorder{CornerRadius=new(2),Background=B("Text"),Width=pct>0&&pct<1?(btn.Width-36)*pct:0,Height=3}.LeftAlign().Pad(0,4,0,0));
            btn.Content=box;
            btn.MouseRightButtonUp+=(_,a)=>{a.Handled=true;Choose(Label(e),[(e.Watched?"标为未看":"标为已看",()=>{if(TryCommit(()=>edits.ToggleWatched(s,e)))Render(true);}),("从头播放",()=>Play(s,e,null,0)),("用静音小窗播放",()=>Play(s,e,miniOnly:true)),("文件与版本",()=>ManageFiles(s,e))]);};
            grid.Children.Add(btn);
        }
        list.Children.Add(grid);return list;
    }
}
