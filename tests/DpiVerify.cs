using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static AnimeDesk.Ui;

namespace AnimeDesk;

// The runner selects this entry point only for its disposable build. No Window.Show,
// desktop DPI change, media decoder, native video surface or network fetch is involved.
internal static class DpiEntry
{
    static string Local(string name)=>Path.Combine(Environment.GetEnvironmentVariable("ANIME_TEST_ROOT")!,name);
    [STAThread]
    public static int Main(string[] args)
    {
        if(!args.Contains("--verify") || Environment.GetEnvironmentVariable("ANIME_TEST_ROOT") is not {Length:>0} path)return 2;
        var profile=new AppProfile(Path.GetFullPath(path),true,true);
        using var log=new StreamWriter(Local("dpi.log")){AutoFlush=true};
        try {
            var app=new App();
            app.InitializeComponent();
            Palette("浅灰");
            if(args[1]=="--font-checks"){
                VerifyFontImport(args.ElementAtOrDefault(2),args.ElementAtOrDefault(3));
                log.WriteLine("PASS invalid font archives, staging cleanup and existing file protection");
                if(args.Length>3)log.WriteLine("PASS Xiaomi replay, cancellation, malformed data, migration and live switch to MiSans");
                return 0;
            }
            if(args[1]=="--check-reset"){
                if(Design.UsesLocalMiSans||Directory.Exists(Path.Combine(AppContext.BaseDirectory,"verification-local","YumeCream","LocalFonts","4.009")))
                    throw new InvalidOperationException("Imported font still present after reset.");
                if(!Design.UsesSourceHanSans)throw new InvalidOperationException("Source Han Sans missing after reset.");
                log.WriteLine("PASS restored embedded Source Han Sans after restart");
                return 0;
            }
            bool expectLocal=args.Contains("--expect-local");
            if(Design.UsesLocalMiSans!=expectLocal||Design.UsesSourceHanSans==expectLocal)
                throw new InvalidOperationException("Unexpected font source.");
            double scale=args[1] switch {"100"=>1,"125"=>1.25,"150"=>1.50,_=>throw new ArgumentException("Invalid scale")};
            var shell=new Shell(profile);
            int zoom=int.Parse(args.Skip(2).FirstOrDefault(x=>int.TryParse(x,out _))??"100");
            shell.ApplyTestZoom(zoom);
            int count=shell.TestDpi(log,args.Contains("--images"),scale);
            if(count!=108)throw new InvalidOperationException($"Only {count}/108 frames passed.");
            if(args.Contains("--restore-fonts")){
                VerifyLiveChange(false,LocalMiSans.Current.RestoreSystem,scale);
                log.WriteLine("PASS live reset to embedded Source Han Sans");
            }
            log.WriteLine($"PASS {count} DPI views");
            return 0;
        } catch(Exception ex){ log.WriteLine("FAIL "+ex);return 1; }
    }
    static void VerifyFontImport(string? archive,string? license)
    {
        static void Reject(Action attempt)
        {
            try{attempt();}
            catch(Exception ex) when(ex is InvalidDataException or IOException){return;}
            throw new InvalidOperationException("Invalid or conflicting font import succeeded.");
        }
        string invalid=Local("bad-font.zip"),sandbox=Local("test-files");
        var test=new LocalMiSans(sandbox);
        using(var zip=System.IO.Compression.ZipFile.Open(invalid,System.IO.Compression.ZipArchiveMode.Create)){
            zip.CreateEntry("../unwanted.ttf");
            using var fake=zip.CreateEntry("MiSans/ttf/MiSans-Regular.ttf").Open();
            fake.Write(new byte[8122324]); // Correct length, wrong digest.
        }
        Reject(()=>test.Import(invalid,[]));
        if(Directory.EnumerateFiles(sandbox,"*",SearchOption.AllDirectories).Any()||File.Exists(Local("unwanted.ttf")))
            throw new InvalidOperationException("Unexpected file from an invalid archive.");
        var target=Directory.CreateDirectory(Path.Combine(sandbox,"YumeCream","LocalFonts","4.009"));
        var foreign=Path.Combine(target.FullName,"MiSans-Regular.ttf");
        File.WriteAllText(foreign,"keep");
        Reject(()=>test.Import(archive??invalid,[]));
        Reject(test.RestoreSystem);
        if(test.Load()!=null||File.ReadAllText(foreign)!="keep")throw new InvalidOperationException("Unowned file changed.");
        if(archive==null||license==null)return;
        if(Design.UsesLocalMiSans)throw new InvalidOperationException("Expected a fresh font cache.");
        VerifyAcquisition(archive,license);
        VerifyLiveChange(true,()=>LocalMiSans.Current.AcquireAsync(null,archive,license,null,default).GetAwaiter().GetResult());
    }

    // Keep the same live visual tree through the change. Rendering a new page
    // would miss stale WPF resource references, weights and rasterized labels.
    static void VerifyLiveChange(bool enableMiSans,Action updateFiles,double scale=1)
    {
        if(Design.UsesLocalMiSans==enableMiSans)throw new Exception("Wrong initial font.");
        var input=Field("尚未保存的长评");
        input.Select(1,3);
        var change=Btn("切换字体",()=>{
            updateFiles();
            if(Design.ReloadFont()!=enableMiSans)throw new Exception("Font switch failed.");
        },look:"primary");
        var scene=Stack(Txt("从第一部番剧开始",29,"Text",true),Txt("字幕、音轨与倍速",14),change,input);
        var host=new Window{Content=scene};
        Design.Apply(scene);
        VisualTreeHelper.SetRootDpi(scene,new DpiScale(scale,scale));
        byte[] Paint(){
            var size=new Size(400,200);
            scene.Measure(size);
            scene.Arrange(new Rect(size));
            scene.UpdateLayout();
            var frame=new RenderTargetBitmap((int)(size.Width*scale),(int)(size.Height*scale),96*scale,96*scale,PixelFormats.Pbgra32);
            frame.Render(scene);
            var runs=GlyphAudit.Check(scene,"live font change",scale);
            if(runs.Regular==0||runs.Emphasis==0||runs.Heading==0||runs.DoubleLabels<2||runs.QuadLabels==0)
                throw new Exception("Font switch lost a weight or a sampling tier.");
            if(input.Text!="尚未保存的长评"||input.SelectionStart!=1||input.SelectionLength!=3||
               input.FontFamily!=Design.Font||input.FontWeight!=Design.Regular)
                throw new Exception("Text box lost its font or selection during a font switch.");
            var pixels=new byte[frame.PixelWidth*frame.PixelHeight*4];
            frame.CopyPixels(pixels,frame.PixelWidth*4,0);
            return pixels;
        }
        try {
            var before=Paint();
            change.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(before.SequenceEqual(Paint()))throw new Exception("Font switch retained stale pixels.");
        } finally {host.Close();}
    }

    // Replay the user's original files without opening any network connection.
    sealed class Xiaomi(string archive,string license,string mode):HttpMessageHandler
    {
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message,CancellationToken token)
        {
            Calls++;
            if(message.Method!=HttpMethod.Get)throw new Exception("Unexpected method.");
            if(message.RequestUri==new Uri(LocalMiSans.AgreementUrl)){
                byte[] data=File.ReadAllBytes(license);
                if(mode=="bad PDF")data[0]^=1;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(data)});
            }
            if(message.RequestUri!=new Uri(LocalMiSans.ArchiveUrl))throw new Exception("Unexpected host.");
            if(mode=="whole")return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StreamContent(File.OpenRead(archive))});
            var range=message.Headers.Range!.Ranges.Single();
            long start=range.From!.Value,end=range.To!.Value;
            using var zip=File.OpenRead(archive);
            zip.Position=start;
            byte[] bytes=new byte[end-start+1];
            zip.ReadExactly(bytes);
            if(mode=="bad font"&&Calls==4)bytes[2]^=1;
            var content=new ByteArrayContent(bytes);
            content.Headers.ContentRange=new(mode=="bad range"?0:start,end,zip.Length);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent){Content=content});
        }
    }
    static void VerifyAcquisition(string archive,string license)
    {
        foreach(string mode in new[]{"ranges","whole","cancel","bad PDF","bad range","bad font"}){
            var root=Local("test-"+mode);
            var store=new LocalMiSans(root);
            var source=new Xiaomi(archive,license,mode);
            using var client=new HttpClient(source);
            bool accept=mode is "ranges" or "whole";
            try{
                store.AcquireAsync(client,null,null,null,new CancellationToken(mode=="cancel")).GetAwaiter().GetResult();
                if(!accept||!store.Selected)throw new Exception("Bad acceptance: "+mode);
            }catch(OperationCanceledException) when(mode=="cancel"){}
            catch(InvalidDataException) when(!accept&&mode!="cancel"){}
            int expected=mode switch{"cancel"=>0,"bad PDF"=>1,"whole" or "bad range"=>2,_=>4};
            if(source.Calls!=expected)throw new Exception("Unexpected request count: "+mode);
            if(accept){
                string dir=Path.Combine(root,"YumeCream","LocalFonts","4.009");
                string copy=Path.Combine(dir,LocalMiSans.Agreement);
                if(!File.ReadAllBytes(copy).SequenceEqual(File.ReadAllBytes(license)))throw new Exception("Agreement missing.");
                if(mode=="whole"){
                    // Simulate 0.2.11, which predates storing the PDF with user fonts.
                    File.Delete(copy);
                    File.WriteAllText(Path.Combine(dir,"YumeCream.active"),"YumeCream local MiSans 4.009 v1");
                }
                if(store.Load()==null)throw new Exception("Could not load verified fonts: "+mode);
                store.RestoreSystem();
                _=new LocalMiSans(root).Load();
            }
            if(Directory.Exists(root)&&Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories).Any())
                throw new Exception("Unexpected retained file: "+mode);
        }
    }
}

internal sealed partial class Shell
{
    // Without a native source Window.ActualWidth/Height are always zero. Make
    // Shell's responsive calculations use the actual arranged client area.
    new double ActualWidth=>stage.ActualWidth;
    new double ActualHeight=>stage.ActualHeight;
    Task Verify()=>throw new InvalidOperationException("Use DpiEntry for this test.");

    internal void ApplyTestZoom(int percent)=>ApplyZoom(percent);

    internal int TestDpi(TextWriter log,bool images,double scale)
    {
        pref.Offline=true;pref.WatchFolders=false;pref.BackupFolder=@"D:\番剧\备份";
        var file=new MediaFile{Path=@"D:\番剧\潮声来信 - 01.mkv",Duration=1440,Position=295,UpdatedUtc=DateTime.UtcNow};
        var ep=new Episode{Number=1,Files=[file]};
        var season=new Season{Name="潮声来信",Year=2026,Favorite=true,Status="在看",Collections=["夏日片单"],Total=12,
            Summary="收到一封来自海边的信。",Draft="一段中文长评。\n下一段。",Episodes=[ep],
            Metadata=new(){Cast=[new("小汐","主角","青山澄","海边的邮递员","")],Related=[new(2,"山间邮局","续集",true)]}};
        state.History.Add(new(){SeasonId=season.Id,EpisodeId=ep.Id,FileId=file.Id,Seconds=file.Position,Position=file.Position});
        state.Captures.Add(new(){SeasonId=season.Id,EpisodeId=ep.Id,FileId=file.Id,Position=file.Position,Path="shot.png"});
        GlyphAudit.Fixture(Local("shot.png"),960,540);
        GlyphAudit.Fixture(Local("cover.png"),360,540);
        var overlay=new PlaybackOverlay();
        // LayoutTransform acts inside the unscaled HWND client area.
        var viewport=new Grid{UseLayoutRounding=true,SnapsToDevicePixels=true};
        overlay.Content=null;
        viewport.Children.Add(overlay.Scene);
        overlay.Content=viewport;
        overlay.Caption.Text="潮声来信   ·   第 1 集";
        overlay.Elapsed.Text="04:55 / 24:00";
        overlay.SetCaptureState(true,true);
        overlay.Seek.SizeChanged+=(_,_)=>{
            var offset=overlay.Seek.ActualWidth*file.Position/file.Duration;
            overlay.Played.Width=offset;
            overlay.Knob.Margin=new Thickness(offset-7,0,0,0);
        };

        log.WriteLine($"UI zoom {pref.UiZoomPercent}%");
        int count=0;

        foreach(var size in new[]{new Size(1232,760),new Size(800,560)})
        foreach(string skin in new[]{"浅灰","深灰"}){
            pref.Theme=skin;Palette(skin);
            // Before Window.Show the stage is the root visual and keeps the real
            // logical Window parent, resource lookup and inherited text options.
            VisualTreeHelper.SetRootDpi(stage,new DpiScale(scale,scale));
            ArrangePage(stage,size);
            void Check(string name,FrameworkElement? root=null){
                root??=stage;
                string id=$"{skin}-{size.Width:0}-{scale*100:0}-{name}";
                ArrangePage(root,size);
                var frame=new RenderTargetBitmap((int)(size.Width*scale),(int)(size.Height*scale),96*scale,96*scale,PixelFormats.Pbgra32);
                frame.Render(root);
                if(images){
                    var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(frame));
                    using var stream=File.Create(Local(id+".png"));png.Save(stream);
                }
                try {
                    var audit=GlyphAudit.Check(root,id,scale);
                    if(root==stage && ((name==GalleryRoute ? pageHost.Content is not GalleryPage {ActualWidth:>0,ActualHeight:>0} :
                            pageHost.Content is not ScrollViewer {ViewportWidth:>0,ViewportHeight:>0})
                        || VisualTreeHelper.GetDescendantBounds(pageHost).IsEmpty))throw new InvalidOperationException("Empty page");
                    if(root==stage){
                        if(railItems.Any(item=>item.Value.button.ToolTip!=null||
                            System.Windows.Automation.AutomationProperties.GetName(item.Value.button)!=item.Key))
                            throw new InvalidOperationException("Navigation now duplicates its labels or lacks accessible names");
                        var sample=railItems["首页"].label.Visibility==Visibility.Visible?railItems["首页"].label:FindButtonText(pageHost);
                        if(sample==null || Math.Abs(sample.RenderedScale-scale*pref.UiZoomPercent/100d)>.001)
                            throw new InvalidOperationException($"Wrong effective text scale {sample?.RenderedScale}");
                    }
                    var shape=CheckLayout(root,id,size);
                    if(name=="欢迎" && (audit.Regular==0||audit.Emphasis==0||
                        (Design.Heading!=Design.Emphasis && audit.Heading==0)||audit.Icons==0))
                        throw new InvalidOperationException($"{id}: missing weight or icon coverage");
                    log.WriteLine($"OK {id} {frame.PixelWidth}x{frame.PixelHeight} labels={shape.labels} buttons={shape.buttons} {audit}");
                    count++;
                } catch(Exception ex) {log.WriteLine($"FAIL {id} {ex.Message}");}
            }
            state.Seasons.Clear();
            Navigate("首页");Check("欢迎");
            state.Seasons.Add(season);
            if(FeatureImage(season,true)!=null)throw new Exception("Unselected capture in header");
            season.Cover="cover.png";Navigate("首页");Check("竖封面");
            state.Captures[0].Favorite=true;Navigate("首页");Check("收藏画面");
            state.Captures[0].Favorite=false;
            pref.HeroImage="shot.png";pref.Hero="指定图片";Navigate("首页");Check("指定图片");
            if(FeatureImage(season,true)?.PixelWidth<=FeatureImage(season,true)?.PixelHeight)throw new Exception("Ignored landscape selection");
            pref.HeroImage="";pref.Hero="最近观看";
            season.Cover="";
            var unavailable=new Season{Name="只有资料的长片名番剧 第二季 · 特别篇 01 片名较长时仍要看得见详情入口"};
            state.Seasons.Add(unavailable);pref.Hero="指定作品";pref.HeroId=unavailable.Id;
            Navigate("首页");Check("无本地文件");
            state.Seasons.Remove(unavailable);pref.Hero="最近观看";pref.HeroId="";

            foreach(string name in new[]{"首页","番剧库","收藏",GalleryRoute,"发现","历史","统计"}){ Navigate(name);Check(name); }
            foreach(string name in new[]{"常规","外观与首页","媒体库","播放与字幕","摸鱼小窗","网络与资料","数据与备份","关于"}){
                settingsTab=name;Navigate("设置");Check(name);
            }
            OpenDetail(season);
            foreach(string name in new[]{"剧集","资料","我的评价","角色与声优","关联作品","我的截图"}){
                tab=name;Render();
                if(tab!=name)throw new InvalidOperationException($"Missing detail tab {name}");
                Check(name);
            }
            VisualTreeHelper.SetRootDpi(viewport,new DpiScale(scale,scale));
            Check("播放器",viewport);
        }
        // Exercise both sides of the player toolbar breakpoints with real
        // controls, including the smallest resizable window at 150% UI zoom.
        foreach(var width in new[]{470,480,530,560,680,700,730,770,815,850,940,1050,1160}){
            var size=new Size(Math.Ceiling(width*scale)/scale,Math.Ceiling(Math.Max(275,width*.56)*scale)/scale);
            foreach(var mode in new[]{"paused","playing-camera","preview"}){
                bool preview=mode=="preview";
                overlay.SetCaptureState(mode=="paused",true);
                overlay.ShotViewer.Visibility=preview?Visibility.Visible:Visibility.Collapsed;
                overlay.Bar.Opacity=overlay.Header.Opacity=preview?0:1;
                overlay.ShotVariant.Visibility=Visibility.Visible;
                overlay.ShotVariant.Content="看字幕版";
                overlay.ShotFavorite.Content="已收藏";
                var id=$"capture-{width}-{scale*100:0}-{mode}";
                ArrangePage(viewport,size);
                overlay.Elapsed.Text=overlay.TimeLabel("04:55","24:00");
                ArrangePage(viewport,size);
                var frame=new RenderTargetBitmap((int)Math.Ceiling(width*scale),(int)Math.Ceiling(size.Height*scale),96*scale,96*scale,PixelFormats.Pbgra32);
                frame.Render(viewport);
                if(images&&width==470){
                    var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(frame));
                    using var stream=File.Create(Local(id+".png"));png.Save(stream);
                }
                try{
                    CheckLayout(viewport,id,size);
                    GlyphAudit.Check(viewport,id,scale);
                    var group=preview?overlay.ShotActions:(FrameworkElement)overlay.CaptureTools;
                    var bounds=group.TransformToAncestor(viewport).TransformBounds(new Rect(group.RenderSize));
                    if(!preview){
                        var left=overlay.PlayButton.TransformToAncestor(viewport).TransformBounds(new Rect(overlay.PlayButton.RenderSize));
                        var right=overlay.SubButton.TransformToAncestor(viewport).TransformBounds(new Rect(overlay.SubButton.RenderSize));
                        if(bounds.Left<left.Right || bounds.Right>right.Left+1)throw new InvalidOperationException($"Toolbar overlap {bounds}, {left}..{right}");
                    }
                }catch(Exception ex){throw new InvalidOperationException(id+" "+ex.Message,ex);}
            }
        }
        log.WriteLine("PASS 39 capture layouts");
        CheckRepaint(log);
        hub.Dispose();db.Dispose();
        return count;
    }

    // Re-use the same controls while the root's device scale changes. Rebuilding
    // a fresh page at each scale would miss stale bitmaps after moving the window.
    static void CheckRepaint(TextWriter log)
    {
        var caption=Txt("从第一部番剧开始",29,"Text",true);
        var small=Txt("字幕、音轨与倍速",14,"Muted");
        var scene=Stack(caption,small);
        Design.Apply(scene);
        byte[] Paint(double d) {
            VisualTreeHelper.SetRootDpi(scene,new DpiScale(d,d));
            ArrangePage(scene,new Size(320,80));
            var frame=new RenderTargetBitmap((int)(320*d),(int)(80*d),96*d,96*d,PixelFormats.Pbgra32);
            frame.Render(scene);
            var a=GlyphAudit.Check(scene,"DPI-repaint",d);
            if(a.QuadLabels!=1 || a.DoubleLabels!=1)throw new Exception("missing sampled label");
            var pixels=new byte[frame.PixelWidth*frame.PixelHeight*4];
            frame.CopyPixels(pixels,frame.PixelWidth*4,0);
            if(!pixels.Any(b=>b!=0))throw new Exception("empty text frame");
            return pixels;
        }
        var first=Paint(1);
        Paint(1.25);Paint(1.5);
        var before=TextRaster.Stats;
        if(!first.SequenceEqual(Paint(1))||TextRaster.Stats.Hits<=before.Hits)throw new Exception("cached DPI round trip");
        small.Text="点击选择或关闭";
        var next=Paint(1);
        if(first.SequenceEqual(next))throw new Exception("stale replacement");
        small.FontWeight=Design.Emphasis;
        var strong=Paint(1);
        if(next.SequenceEqual(strong))throw new Exception("stale navigation weight");
        small.Foreground=Brushes.White;
        if(strong.SequenceEqual(Paint(1)))throw new Exception("stale colour");
        var stats=TextRaster.Stats;
        log.WriteLine($"PASS DPI 96-120-144-96 and live content / weight / colour updates. Cache hits={stats.Hits} misses={stats.Misses} masks={stats.Count} maskBytes={stats.Bytes}");
    }

    static SharpText? FindButtonText(Visual node)
    {
        if(node is SharpText label && label.RenderedSamples>0)return label;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++){
            if(VisualTreeHelper.GetChild(node,i) is Visual child && FindButtonText(child) is {} t)return t;
        }
        return null;
    }

    static void ArrangePage(FrameworkElement root,Size size)
    {
        root.Measure(size);
        root.Arrange(new Rect(size));
        root.UpdateLayout();
    }

    static (int labels,int buttons) CheckLayout(FrameworkElement root,string id,Size size)
    {
        if(!root.IsMeasureValid || !root.IsArrangeValid || root.RenderSize!=size || !root.UseLayoutRounding || !root.SnapsToDevicePixels)
            throw new InvalidOperationException($"{id}: invalid page layout {root.RenderSize} {root.UseLayoutRounding} {root.SnapsToDevicePixels}");
        var labels=new List<(Rect rect,string text)>();
        int buttons=0;
        void Visit(Visual visual,Rect view){
            if(visual is UIElement e && (e.Visibility!=Visibility.Visible||e.Opacity==0))return;
            if(visual is FrameworkElement f && f!=root){
                var transform=f.TransformToAncestor(root);
                var box=transform.TransformBounds(new Rect(f.RenderSize));
                // Off-screen text reached by scrolling still belongs to the layout.
                // Allow it down to the full extent, but flag horizontal overflow.
                if(f is ScrollContentPresenter && f.TemplatedParent is ScrollViewer sv){
                    view=transform.TransformBounds(new Rect(0,-sv.VerticalOffset,f.RenderSize.Width,Math.Max(f.RenderSize.Height,sv.ExtentHeight)));
                }else if(VisualTreeHelper.GetClip(f) is {} clip){
                    view.Intersect(transform.TransformBounds(clip.Bounds));
                }
                if(f is Button or ComboBox or TextBox or CheckBox){
                    if(!f.IsArrangeValid||box.Width<=0||box.Height<=0 || box.Left<view.Left-1||box.Right>view.Right+1
                        || box.Top<view.Top-1||box.Bottom>view.Bottom+1)
                        throw new InvalidOperationException($"Control {f.GetType().Name} outside viewport {view}, bounds {box}");
                    if(f is Button)buttons++;
                }
                var t=f switch {SharpText s=>(TextBlock)s.Child, TextBlock block=>block, _=>null};
                if(t!=null && !string.IsNullOrWhiteSpace(t.Text)){
                    var ink=VisualTreeHelper.GetDrawing(f)?.Bounds??Rect.Empty;
                    if(!t.IsArrangeValid || ink.IsEmpty || box.Width<=0 || f.RenderSize.Height<t.FontSize-1)
                        throw new InvalidOperationException($"Empty or collapsed label ‘{t.Text}’ at {box}");
                    var rect=transform.TransformBounds(ink);
                    if(rect.Left<view.Left-2||rect.Right>view.Right+2||rect.Top<view.Top-2||rect.Bottom>view.Bottom+2)
                        throw new InvalidOperationException($"‘{t.Text}’ outside viewport {view}, ink {rect}");
                    foreach(var other in labels){
                        var intersection=Rect.Intersect(rect,other.rect);
                        if(intersection.Width>2&&intersection.Height>2)
                            throw new InvalidOperationException($"Overlapping labels ‘{t.Text}’ {rect} and ‘{other.text}’ {other.rect}");
                    }
                    labels.Add((rect,t.Text));
                }
            }
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(visual);i++)
                if(VisualTreeHelper.GetChild(visual,i) is Visual child)Visit(child,view);
        }
        Visit(root,new Rect(size));
        if(labels.Count<2||buttons<1)throw new InvalidOperationException("No page content");
        return (labels.Count,buttons);
    }
}
