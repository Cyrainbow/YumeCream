using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace AnimeDesk;

// Run on the verification app's STA. Files are generated only below the caller's scratch root.
internal static class GalleryVisualChecks
{
    internal static async Task<string> RunAsync(string scratch,bool stress=false)
    {
        var root=Directory.CreateDirectory(Path.Combine(scratch,"wall-"+Guid.NewGuid().ToString("N"))).FullName;
        var cache=Path.Combine(root,"thumbs");
        var result=new List<string>();
        string FileAt(int i)=>Path.Combine(root,$"{i:D5}.png");
        var created=0;
        foreach(int count in stress?new[]{100,1000,5000,10000}:[100]){
            await Task.Run(()=>{
                for(;created<count;created++)Sample(FileAt(created),created);
            });
            int reads=0;
            var tiles=Enumerable.Range(0,count).Select(i=>{
                string id=i.ToString();
                var first=new GalleryPhoto(id,()=>{Interlocked.Increment(ref reads);return FileAt(i);},
                    $"样片 · {id}","来源信息",false,true);
                return new GalleryTile(id,$"第 {i/45+1} 组",i==0?[first,first with{Id="sub",Subtitles=true}]:[first],false);
            }).ToArray();
            using var wall=new GalleryWall(cache);
            var clock=Stopwatch.StartNew();
            wall.Show(tiles,false);
            Draw(wall);
            await Settle(wall);
            var loaded=clock.Elapsed.TotalMilliseconds;
            Check(reads<count&&reads>0,"Only viewport and neighbors should be read.");
            Check(wall.Thumbnail("0")!=null&&wall.Thumbnail((count-1).ToString())==null,"Virtualization");
            if(count==100){
                Select(tiles);
                Sections(tiles);
                var clear=wall.Thumbnail("0") as Image;
                wall.Show(tiles,true);
                Check(clear?.Source==null,"Previous pixels still attached after activating privacy");
                Draw(wall);
                await Settle(wall);
                var masked=wall.Thumbnail("0")!;
                Check(masked is Image {Source:BitmapSource {PixelWidth:<=8}},"Protected image must not contain original pixels.");
                await Preview(tiles,wall);
                await DelayedOriginal(root);
                wall.Show(tiles,false);
                wall.TileHeight=132;
                Draw(wall,654);
                await Settle(wall);
                Check(wall.Thumbnail("0") is Image {Source:BitmapSource {PixelWidth:>8}},"Reveal");
                wall.ClearSelection();
            }
            var scroll=(ScrollViewer)wall.Children[0];
            int steps=stress?30:4;
            clock.Restart();
            for(int step=1;step<=steps;step++){
                scroll.ScrollToVerticalOffset(scroll.ScrollableHeight*step/steps);
                Draw(wall);
                await Dispatcher.Yield(DispatcherPriority.Background);
            }
            await Settle(wall);
            var elapsed=clock.Elapsed.TotalMilliseconds;
            Check(wall.Thumbnail((count-1).ToString())!=null,$"Last picture reachable after reflow, offset={scroll.VerticalOffset:F0}/{scroll.ScrollableHeight:F0}");
            long bytes=Directory.EnumerateFiles(cache).Sum(x=>new FileInfo(x).Length);
            Check(bytes is >0 and <=GalleryThumbnails.DiskLimit,"Disk budget");
            Check(wall.CacheBytes<=GalleryThumbnails.MemoryLimit,"Memory budget");
            using var process=Process.GetCurrentProcess();
            result.Add($"{count}: first={loaded:F0}ms {steps} scrolls={elapsed:F0}ms reads={reads} memory={wall.CacheBytes/1048576d:F1}MiB disk={bytes/1024d:F0}KiB private={process.PrivateMemorySize64/1048576d:F1}MiB");
            await wall.ClearCacheAsync();
            Check(!Directory.EnumerateFiles(cache).Any()&&wall.CacheBytes==0,"Manual purge");
            wall.Dispose();
            Check(wall.Thumbnail("0")==null&&wall.CacheBytes==0,"Close releases images.");
            if(stress){
                for(int i=0;i<4;i++){
                    using var reopened=new GalleryWall(cache);
                    reopened.Show(tiles,false);
                    Draw(reopened);
                    await Settle(reopened);
                    Check(reopened.Thumbnail("0") is Image {Source:not null},"Reopen cached image");
                }
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
                process.Refresh();
                result.Add($"After 4 reopens and GC: private={process.PrivateMemorySize64/1048576d:F1}MiB");
            }
        }
        await Invalidation(FileAt(0),cache);
        if(stress)result.Add(await Pressure(root,cache));
        return string.Join(Environment.NewLine,result);
    }

    static async Task<string> Pressure(string root,string cache)
    {
        // Different full thumbnails overflow both budgets. Use noisy, lossless pixels
        // so the disk eviction path is exercised without giant source collections.
        var path=Path.Combine(root,"rewrite.bmp");
        var photo=new GalleryPhoto("rewrite",()=>path,"","",false,false);
        using var images=new GalleryThumbnails(cache);
        var random=new Random(857);
        byte[] pixels=new byte[512*512*3];
        long peak=0;
        const int count=176;
        for(int i=0;i<count;i++){
            await Task.Run(()=>{
                random.NextBytes(pixels);
                var frame=BitmapSource.Create(512,512,96,96,PixelFormats.Bgr24,null,pixels,512*3);
                var writer=new BmpBitmapEncoder();
                writer.Frames.Add(BitmapFrame.Create(frame));
                using var output=File.Create(path);
                writer.Save(output);
            });
            Check(await images.LoadAsync(photo,false,CancellationToken.None)!=null,"Large thumbnail");
            peak=Math.Max(peak,images.Bytes);
        }
        var files=new DirectoryInfo(cache).GetFiles("*.thumb");
        var size=files.Sum(f=>f.Length);
        Check(peak is >0 and <=GalleryThumbnails.MemoryLimit&&size is >0 and <=GalleryThumbnails.DiskLimit&&
              files.Length<count,"Thumbnail eviction");
        await images.ClearAsync();
        return $"pressure: {count}×512px, memory peak={peak/1048576d:F1}MiB disk={size/1048576d:F1}MiB retained={files.Length}";
    }

    static void Select(GalleryTile[] tiles)
    {
        var selection=new GallerySelection();
        selection.Choose(tiles,2,false,true);
        selection.Choose(tiles,5,true,false);
        Check(selection.Ids.SetEquals(["2","3","4","5"]),"Range");
        selection.Choose(tiles,3,false,true);
        Check(selection.Ids.SetEquals(["2","4","5"]),"Toggle");
        var rows=new GalleryRows();
        rows.Arrange(tiles,[],900,150);
        Check(rows.Adjacent(0,1)==4&&rows.Adjacent(4,-1)==0&&rows.Adjacent(0,-1)==0,"Keyboard row navigation");
        selection.Box(tiles,rows,Rect.Union(rows.Bounds[0],rows.Bounds[1]),["8"]);
        Check(selection.Ids.SetEquals(["0","1","8"]),"Box");
        selection.Reset(tiles[..6],false);
        Check(selection.Ids.SetEquals(["0","1"]),"Selection after filtering");
    }

    static void Sections(GalleryTile[] tiles)
    {
        var rows=new GalleryRows();
        GalleryTile[] series=[
            tiles[0] with{Section="同名",SectionKey="season/a"},
            tiles[1] with{Section="同名",SectionKey="season/a"},
            tiles[2] with{Section="同名",SectionKey="season/b"},
            tiles[3] with{Section="同名",SectionKey="season/b"},
            tiles[4] with{Section="导入图片",SectionKey="season/"},
            tiles[5] with{Section="未关联番剧",SectionKey="season/"}];
        void Arrange(GalleryTile[] input,double width,int[] starts,string label){
            rows.Arrange(input,[],width,150);
            Check(rows.Headers.Keys.Order().SequenceEqual(starts)&&starts.All(i=>
                rows.Headers[i]<rows.Bounds[i].Top&&(i==0||rows.Bounds[i-1].Bottom<rows.Headers[i])),label);
        }
        Arrange(series,1600,[0,2,4],"Same title with different season IDs, unlinked photos share a section");
        Check(rows.Bounds[0].Top==rows.Bounds[1].Top,"Wide section shares one row");
        series[1]=series[1] with{Section="改名"};
        Arrange(series,180,[0,2,4],"Narrow reflow preserves season IDs across title changes");
        Check(rows.Bounds[0].Bottom<rows.Bounds[1].Top,"Narrow section wraps without extra header");
        Arrange([series[1],series[3],series[5]],980,[0,1,2],"Filtering reindexes section headers");
        Arrange(series,1600,[0,2,4],"Widening after filter restores original breaks");
        GalleryTile[] dates=series.Select((tile,i)=>{
            string day=i<3?"2026 年 6 月 2 日":"2026 年 6 月 1 日";
            return tile with{Section=day,SectionKey="date/"+day};
        }).ToArray();
        Arrange(dates,1600,[0,3],"Date boundaries ignore season names and links");
        Arrange(dates[3..],360,[0],"Single date filter discards stale sections");
        Arrange([],360,[],"Empty filter leaves no headers");
    }

    static async Task Preview(GalleryTile[] tiles,GalleryWall wall)
    {
        using var viewer=new GalleryPreview(tiles,"0",true,wall.Thumbnail);
        Draw(viewer);
        viewer.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        Draw(viewer);
        Check(wall.Focusable&&viewer.Focusable&&KeyboardNavigation.GetTabNavigation(viewer)==KeyboardNavigationMode.Cycle,
            "Preview focus must stay inside the viewer");
        string? favorite=null,more=null,replay=null;
        var full=new List<bool>();
        viewer.FullScreen+=full.Add;
        viewer.Favorite+=p=>favorite=p.Id;
        viewer.More+=p=>more=p.Id;
        viewer.Replay+=p=>replay=p.Id;
        void Click(string name){
            var button=Buttons(viewer).Single(b=>AutomationProperties.GetName(b)==name);
            Check(button.IsEnabled&&button.Visibility==Visibility.Visible,"Disabled: "+name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Draw(viewer);
        }
        void CheckPrivate(){
            Check(viewer.CurrentImage==null&&!Buttons(viewer).Any(b=>AutomationProperties.GetName(b) is "更多操作" or "回到这一刻"),
                "Hidden image or file actions exposed without consent");
        }
        CheckPrivate();
        Click("显示这张图片");
        var timer=Stopwatch.StartNew();
        while(viewer.CurrentImage==null&&timer.ElapsedMilliseconds<5000)await Task.Delay(10);
        Check(viewer.CurrentImage!=null,"Explicit reveal");
        Click("原始像素");Click("适应窗口");Click("图片信息");Click("图片信息");
        Click("收藏");Click("更多操作");Click("回到这一刻");
        Check(favorite=="0"&&more=="0"&&replay=="0","Action target");
        viewer.Refresh(tiles);
        Draw(viewer);
        Click("切换同帧版本");
        CheckPrivate();
        Click("显示这张图片");
        Click("更多操作");
        Check(more=="sub","Version command");
        Click("下一张");Click("上一张");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        CheckPrivate();
        Click("全屏");
        Check(viewer.IsFullScreen,"Full screen");
        viewer.ExitFullScreen();
        Check(!viewer.IsFullScreen&&full.SequenceEqual([true,false]),"Restore");
        viewer.Close();
    }

    // Pause the per-photo resolver inside the real decoder job. No timing
    // assumptions about disk speed, WPF animations or the machine's CPU.
    internal static async Task DelayedOriginal(string root)
    {
        string path=Path.Combine(root,"original.png");
        static BitmapSource Picture(int w,int h)=>
            BitmapSource.Create(w,h,96,96,PixelFormats.Gray8,null,new byte[w*h],w);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Picture(3840,2160)));
        using(var stream=File.Create(path))encoder.Save(stream);
        var thumb=new Image{Source=Picture(512,288)};
        var failures=new List<string>();
        async Task Case(bool thumbnail,string next="",double dpi=1,double app=1)
        {
            var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseNext=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            string Resolve(){
                started.TrySetResult();
                if(!release.Task.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException("Decode gate");
                return path;
            }
            string Next(){
                if(!releaseNext.Task.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException("Next decode gate");
                return path;
            }
            var photo=new GalleryPhoto("a",Resolve,"","",false,false);
            GalleryTile[] items=[
                new("a","",[photo,photo with{Id="sub",Subtitles=true,Resolve=Next}],false),
                new("b","",[photo with{Id="b",Resolve=Next}],false)];
            using var viewer=new GalleryPreview(items,"a",false,id=>thumbnail&&id=="a"?thumb:null);
            VisualTreeHelper.SetRootDpi(viewer,new DpiScale(dpi,dpi));
            Design.ApplyZoom(viewer,app);
            Draw(viewer,1120);
            viewer.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Draw(viewer,1120);
            var viewport=(Grid)viewer.Children[0];
            var image=(Image)((Canvas)viewport.Children[0]).Children[0];
            var scale=(ScaleTransform)((TransformGroup)image.RenderTransform).Children[0];
            // Inspect the settled target while a transition may still be running.
            double Pixels()=>image.Width*(double)scale.GetAnimationBaseValue(ScaleTransform.ScaleXProperty)*dpi*app;
            void Press(string label){
                Buttons(viewer).Single(b=>AutomationProperties.GetName(b)==label)
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Draw(viewer,1120);
            }
            double expected=3840;
            string id="a";
            var pending=viewer.CurrentLoad;
            try{
                await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Check(viewer.CurrentImage==(thumbnail?thumb.Source:null),"Original loaded before decode gate");
                double width=Pixels();
                Press("原始像素");
                Check(thumbnail?Pixels()==width:viewer.CurrentImage==null,"100% must not shrink to thumbnail pixels");
                if(next=="关闭"){viewer.Close();viewer.Dispose();}
                else if(next=="滚轮"){
                    var wheel=new MouseWheelEventArgs(Mouse.PrimaryDevice,Environment.TickCount,120){RoutedEvent=Mouse.MouseWheelEvent};
                    viewport.RaiseEvent(wheel);
                    if(thumbnail)Check(wheel.Handled&&Pixels()>width,"Wheel on thumbnail");
                    expected=thumbnail?Pixels():1120;
                }else if(next!=""){
                    Press(next);
                    id=next switch{"切换同帧版本"=>"sub","下一张"=>"b",_=>"a"};
                    expected=Math.Min(viewport.ActualWidth,viewport.ActualHeight*16/9)*dpi*app;
                }
            }finally{release.TrySetResult();}
            try{
                await pending.WaitAsync(TimeSpan.FromSeconds(10));
                if(id!="a")Check(viewer.IsShowing(id)&&viewer.CurrentImage==null,"Late original leaked across "+next);
            }finally{releaseNext.TrySetResult();}
            await viewer.CurrentLoad.WaitAsync(TimeSpan.FromSeconds(10));
            if(next=="关闭"){
                Check(viewer.CurrentImage==null&&!viewer.IsShowing(id),"Close cancelled pending picture");
                return;
            }
            Draw(viewer,1120);
            Check(viewer.CurrentImage is BitmapSource {PixelWidth:3840}&&viewer.IsShowing(id),"Decoded active photo "+id);
            if(Math.Abs(Pixels()-expected)>.01)
                failures.Add($"thumb={thumbnail} then {next} dpi={dpi} app={app} expected {expected:F2}px got {Pixels():F2}px");
            Press("适应窗口");Press("原始像素");
            Check(Math.Abs(Pixels()-3840)<.01,"100% after decode");
        }
        await Case(true);
        await Case(false);
        await Case(true,dpi:1.25,app:1.2);
        await Case(false,dpi:1.5,app:1.25);
        await Case(true,"适应窗口");
        await Case(false,"适应窗口");
        await Case(true,"滚轮");
        await Case(false,"滚轮");
        await Case(true,"切换同帧版本");
        await Case(false,"下一张");
        await Case(true,"关闭");
        Check(failures.Count==0,"Delayed original: "+string.Join("; ",failures));
    }

    internal static IEnumerable<Button> Buttons(DependencyObject node)
    {
        if(node is Button button){yield return button;yield break;}
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
            foreach(var child in Buttons(VisualTreeHelper.GetChild(node,i)))yield return child;
    }

    static async Task Invalidation(string path,string cache)
    {
        using var images=new GalleryThumbnails(cache);
        var file=new GalleryPhoto("shot",()=>path,"","",false,false);
        var original=await images.LoadAsync(file,false,CancellationToken.None);
        var stamp=File.GetLastWriteTimeUtc(path);
        Sample(path,30);
        File.SetLastWriteTimeUtc(path,stamp);
        var edited=await images.LoadAsync(file,false,CancellationToken.None);
        Check(original!=null&&edited!=null&&!ReferenceEquals(original,edited),"Edited image reused stale pixels.");
        var one=new byte[4];var two=new byte[4];
        original!.Pixels.CopyPixels(new Int32Rect(0,0,1,1),one,4,0);
        edited!.Pixels.CopyPixels(new Int32Rect(0,0,1,1),two,4,0);
        Check(!one.SequenceEqual(two),"Content did not change in the thumbnail.");
        var sentinel=Path.Combine(cache,"not-a-thumbnail.png");
        File.Copy(path,sentinel);
        await images.ClearAsync();
        Check(File.Exists(sentinel),"Cache clear must not touch other files.");
        File.Delete(path);
        Check(await images.LoadAsync(file,false,CancellationToken.None)==null,"Deleted file must not return old pixels.");
    }

    internal static void Draw(FrameworkElement view,double width=1070)
    {
        var size=new Size(width,630);
        view.Measure(size);
        view.Arrange(new Rect(size));
        view.UpdateLayout();
    }

    internal static async Task Settle(GalleryWall wall)
    {
        var elapsed=Stopwatch.StartNew();
        do{
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Draw(wall,wall.ActualWidth);
            if(wall.Pending==0)return;
            if(elapsed.Elapsed.TotalSeconds>30)throw new TimeoutException("Wall did not settle");
            await Task.Delay(10);
        }while(true);
    }

    static void Sample(string path,int i)
    {
        int w=i%3==0?160:90,h=i%3==0?90:120;
        var pixels=new byte[w*h*3];
        for(int k=0;k<pixels.Length;k+=3){
            pixels[k]=(byte)i;pixels[k+1]=(byte)(i>>8);pixels[k+2]=(byte)(k/3/w);
        }
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(w,h,96,96,PixelFormats.Bgr24,null,pixels,w*3)));
        using var stream=File.Create(path);
        encoder.Save(stream);
    }

    internal static void Check(bool condition,string name)
    {
        if(!condition)throw new InvalidOperationException(name);
    }
}
