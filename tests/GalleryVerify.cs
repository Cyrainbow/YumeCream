using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static AnimeDesk.Ui;

namespace AnimeDesk;

// Real application on a disposable desktop profile. The drawings below are test
// fixtures, intentionally varied in aspect ratio. No media or network required.
internal sealed partial class Shell
{
    static IEnumerable<T> Visuals<T>(DependencyObject node) where T:DependencyObject
    {
        if(node is T value)yield return value;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
            foreach(var child in Visuals<T>(VisualTreeHelper.GetChild(node,i)))yield return child;
    }
    static void Snapshot(Visual view,string path,int width,int height,double dpi=96)
    {
        var bitmap=new RenderTargetBitmap((int)Math.Ceiling(width*dpi/96),(int)Math.Ceiling(height*dpi/96),dpi,dpi,PixelFormats.Pbgra32);
        bitmap.Render(view);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream=File.Create(path);
        png.Save(stream);
    }
    static void Fixture(string path,int i)
    {
        var drawing=new DrawingVisual();
        int w=i%6==1?440:840,h=i%7==2?360:488;
        string[] sky=["#5D8BA5","#D1897F","#9C94B3","#347272","#54567C","#8DA8A2"];
        string[] land=["#18384D","#572F50","#373653","#194144","#17213B","#214444"];
        using(var pen=drawing.RenderOpen()){
            var fill=new LinearGradientBrush(Ink(sky[i%6]).Color,Ink("#FFE1B3").Color,90);
            pen.DrawRectangle(fill,null,new(0,0,w,h));
            var random=new Random(42+i);
            int r=random.Next(24,57);
            pen.DrawEllipse(Ink("#FFFFE8"),null,new(w*random.Next(2,9)/10.0,h*.32),r,r);
            for(int layer=0;layer<4;layer++){
                var shape=new StreamGeometry();
                using(var g=shape.Open()){
                    g.BeginFigure(new(0,h),true,true);
                    int phase=random.Next(100);
                    for(int x=0;x<=w;x+=5){
                        var y=h*(.42+.14*layer+.10*Math.Sin((x+phase*31)*.011)+.018*Math.Sin(x*.041))+random.Next(6);
                        g.LineTo(new(x,y),true,true);
                    }
                    g.LineTo(new(w,h),true,true);
                }
                pen.PushOpacity(.32+.21*layer);
                pen.DrawGeometry(Ink(land[i%6]),null,shape);
                pen.Pop();
            }
        }
        Snapshot(drawing,path,w,h);
    }

    async Task Verify()
    {
        void Log(string line)=>File.AppendAllText(Local("verify.log"),line+"\n");
        void Require(bool yes,string label){if(!yes)throw new InvalidOperationException(label);Log("OK "+label);}
        void Click(DependencyObject view,string name){
            UpdateLayout();
            var button=Visuals<Button>(view).FirstOrDefault(b=>AutomationProperties.GetName(b)==name);
            if(button==null||!button.IsEnabled)throw new InvalidOperationException("Unavailable control "+name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        void Press(UIElement view,Key key)=>view.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(view),Environment.TickCount,key){RoutedEvent=Keyboard.PreviewKeyDownEvent});
        async Task Shot(string name){
            await Task.Delay(380);
            UpdateLayout();
            var dpi=VisualTreeHelper.GetDpi(this).PixelsPerInchX;
            Snapshot(stage,Local(name+".png"),(int)stage.ActualWidth,(int)stage.ActualHeight,dpi);
            Log($"VIEW {name} dpi={dpi} {stage.ActualWidth:F0}x{stage.ActualHeight:F0}");
        }
        try{
            Width=1170;Height=764;
            if(File.Exists(Local("done"))){
                Navigate(GalleryRoute);
                await Shot("reopened");
                Require(gallery.BySeries&&gallery.Blur&&gallery.Albums.Count==1&&gallery.All().Count==100,
                    "mode, mask, album and 100 files survived close and reopen");
                Require(gallery.Groups(state.Seasons,new(AlbumId:gallery.Albums[0].Id)).Count==8,"album membership");
                Require(state.History.Count==0,"no preview sessions after restart");
                Log("PASS GALLERY RESTART");Close();return;
            }
            if(Environment.GetCommandLineArgs().Contains("--gallery-stress"))
                Log(await GalleryVisualChecks.RunAsync(Local("gallery-stress"),true));
            await CheckGalleryEntry(Log);
            Click(railLayer,"首页");Click(railLayer,GalleryRoute);
            await Shot("empty");
            var folder=Directory.CreateDirectory(Local("fixture")).FullName;
            var inputs=Enumerable.Range(0,100).Select(i=>Path.Combine(folder,$"{i:D3}.png")).ToArray();
            for(int i=0;i<100;i++)Fixture(inputs[i],i);
            var data=new DataObject();data.SetData(DataFormats.FileDrop,inputs);
            galleryPage!.Import((string[])data.GetData(DataFormats.FileDrop));
            for(int i=0;i<800&&GalleryBusy;i++)await Task.Delay(40);
            Require(!GalleryBusy&&gallery.All().Count==100&&inputs.All(File.Exists),"imported 100 managed copies");
            var season=new Season{Name="海湾来信",Series="海湾来信",Number=1};
            var other=new Season{Name="山间邮局",Series="山间邮局",Number=2};
            state.Seasons.AddRange([season,other]);
            var first=gallery.All().Take(8).ToArray();
            var export=Directory.CreateDirectory(Local("exports")).FullName;
            var sharing=new GallerySharing(gallery,GalleryPath,()=>true,Log);
            await sharing.Export(first,export,CancellationToken.None);
            await sharing.Export(first,export,CancellationToken.None);
            try{
                await sharing.Export(first,export,new CancellationToken(true));
                throw new InvalidOperationException("Cancelled export");
            }catch(OperationCanceledException){}
            Require(Directory.GetFiles(export).Length==16&&first.All(i=>
                File.ReadAllBytes(GalleryPath(i)).SequenceEqual(File.ReadAllBytes(Path.Combine(export,Path.GetFileName(i.Path))))),
                "batch export originals, collision and cancellation");
            gallery.CreateAlbum("远山",first);
            for(int i=0;i<8;i++)gallery.Link(first[i],i<4?season.Id:other.Id,"","");
            message.Visibility=Visibility.Collapsed;
            var rows=gallery.Groups(state.Seasons);
            gallery.SetFavorite([rows[2].Primary,rows[4].Primary],true);
            foreach(var skin in new[]{"浅灰","深灰"}){
                Navigate("首页");pref.Theme=skin;Palette(skin);Navigate(GalleryRoute);
                string mode=Dark?"dark":"light";
                await Shot(mode);
                var wall=Visuals<GalleryWall>(pageHost).Single();
                Press(wall,Key.Home);Press(wall,Key.Space);
                Require(wall.Selected.Count==1,"keyboard selection");
                await Shot(mode+"-selected");Press(wall,Key.Escape);
                Press(wall,Key.Enter);
                await Shot(mode+"-preview");
                var preview=galleryOverlay??throw new Exception("missing preview");
                Require(preview.CurrentImage!=null&&!foreground.IsVisible,"immersive display");
                Click(preview,"图片信息");await Shot(mode+"-info");
                Click(preview,"全屏");await Task.Delay(200);
                Require(galleryFullScreen&&WindowState==WindowState.Maximized,"enter fullscreen");
                Press(preview,Key.Escape);
                Require(!galleryFullScreen&&galleryOverlay==preview,"leave fullscreen");
                Press(preview,Key.Escape);Press(preview,Key.Escape);
                await Task.Delay(420);
                Require(galleryOverlay==null&&foreground.IsVisible,"return to wall");
                Click(pageHost,"收藏");await Shot(mode+"-favorites");
                Click(pageHost,"全部");Click(pageHost,"搜索番剧");
                Visuals<TextBox>(pageHost).First().Text="海湾";
                await Shot(mode+"-search");
                Require(gallery.Groups(state.Seasons,new(Text:"海湾")).Count==4,"title search");
                Click(pageHost,"全部");
            }
            var checks=gallery.All().Take(32).ToArray();
            foreach(var picture in checks.Skip(8))gallery.Link(picture,season.Id,"","");
            OpenDetail(season);tab="我的截图";Render();await Shot("detail");
            Require(Visuals<Button>(pageHost).Count(b=>AutomationProperties.GetName(b)=="截图选项")==24,
                "large season bounds decoded thumbnails");
            Click(pageHost,"下一页");UpdateLayout();
            Require(Visuals<Button>(pageHost).Count(b=>AutomationProperties.GetName(b)=="截图选项")==4,
                "last page contains remaining pictures");
            Navigate(GalleryRoute);
            Width=794;Height=552;ApplyZoom(125);await Shot("compact");
            Click(pageHost,"按番剧");await Shot("series");
            Click(pageHost,"模糊缩略图");await Shot("masked");
            Require(gallery.Blur&&gallery.BySeries&&state.History.Count==0,"masked album and preview isolation");
            var background=CopyArt(inputs[0],false,fromGallery:true)??throw new Exception("gallery artwork copy");
            archive.SetArtwork(season,background,true,true);
            Require(GalleryView.ManagedArtwork(@"shots\old.png")&&FeatureImage(season,true)==null&&
                FeatureImage(season,false)==null,"mask covers derived gallery art on home and detail");
            gallery.SetDisplay(blur:false);
            Require(FeatureImage(season,true)!=null,"reveal gallery background");
            gallery.SetDisplay(blur:true);
            Save();
            File.WriteAllText(Local("done"),"ok");
            Log("PASS GALLERY");Close();
        }catch(Exception e){Log("FAIL "+e);Application.Current.Shutdown(4);}
    }
}
