using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using static AnimeDesk.GalleryVisualChecks;

namespace AnimeDesk;

// Opt-in diagnostic. Time the production controls on the STA without depending
// on a monitor's refresh rate. Durations are observations, never CI thresholds.
internal static class GalleryHdChecks
{
    const int Count=96;
    const double MiB=1048576;
    sealed record Picture(string Path,int Width,int Height,bool Caption);

    internal static async Task RunAsync(string scratch,Action<string> log)
    {
        string root=Directory.CreateDirectory(Path.Combine(scratch,Guid.NewGuid().ToString("N"))).FullName;
        string cache=Path.Combine(root,"thumbs");
        var disk=new DriveInfo(Path.GetPathRoot(root)!);
        if(disk.AvailableFreeSpace<3L<<30)throw new IOException("高清图库测试需要至少 3 GiB 的临时可用空间。");
        var subtitle=Subtitle();
        var pictures=await Task.Run(()=>Enumerable.Range(0,Count).Select(i=>{
            if(disk.AvailableFreeSpace<1L<<30)throw new IOException("可用空间不足，已停止生成测试图片。");
            return Generate(root,i,subtitle);
        }).ToArray());
        long bytes=pictures.Sum(p=>new FileInfo(p.Path).Length);
        log($"HD unique originals: {Count} files {bytes/MiB:F1} MiB, subtitles={pictures.Count(p=>p.Caption)}, "+
            string.Join(", ",pictures.GroupBy(p=>(p.Width,p.Height)).Select(g=>$"{g.Key.Width}x{g.Key.Height}={g.Count()}")));
        log("HD off-screen WPF 1070x630. Cold means empty application cache. Hash bytes are logical reads before cache lookup, excluding decoder IO.");
        await Memory(log,"baseline");
        var meter=new Reads();
        var tiles=pictures.Select((p,i)=>{
            string id=i.ToString();
            var photo=new GalleryPhoto(id,()=>p.Path,"高清样片 "+id,"",p.Caption,false){Measure=meter.Observe};
            return new GalleryTile(id,"高清样片",[photo],false);
        }).ToArray();
        await Browse(tiles,cache,meter,log);
        await Memory(log,"closed wall");
        await Preview(tiles,pictures,log);
        await Memory(log,"closed previews");
        await Replace(pictures[0],cache);
        await Memory(log,"before SQLite");
        Catalog(Path.Combine(root,"db"),log);
        await Memory(log,"closed database");
    }

    // A distinct texture, sharp lines, gradients and in-image subtitles. Keep
    // only one uncompressed frame in the generator. Never copy one master file.
    static byte[] Subtitle()
    {
        var drawing=new DrawingVisual();
        using(var dc=drawing.RenderOpen()){
            var text=new FormattedText("「海风吹过灯塔」  让我们在明天的车站见面。",CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,new Typeface(Design.Font,FontStyles.Normal,Design.Heading,FontStretches.Normal),
                38,Brushes.White,1);
            dc.DrawText(text,new Point((960-text.Width)/2,5));
        }
        var image=new RenderTargetBitmap(960,70,96,96,PixelFormats.Pbgra32);
        image.Render(drawing);
        var pixels=new byte[960*70*4];
        image.CopyPixels(pixels,960*4,0);
        Check(pixels.Any(c=>c>0),"Empty subtitle mask");
        return pixels;
    }

    static Picture Generate(string root,int i,byte[] subtitle)
    {
        var (w,h)=(i%12) switch { <6=>(1920,1080),<10=>(3840,2160),10=>(1080,1920),_=>(2560,1080) };
        bool sub=i%3!=1;
        string extension=i==0?".bmp":i%13==2?".png":".jpg";
        string file=Path.Combine(root,$"{i:D3}"+extension);
        byte[] pixels=new byte[w*h*3];
        uint noise=(uint)(1927+i);
        int scale=h==2160?2:1;
        for(int y=0;y<h;y++){
            int band=((y+i*71)/19)%8,t=(y-h*9/10)/scale;
            for(int x=0;x<w;x++){
                noise=unchecked(noise*1664525+1013904223);
                int k=3*(y*w+x),grain=(int)(noise>>27);
                int grid=(((x+i*23)/29+band)&1)*51;
                pixels[k]=(byte)(x*155/w+grain+grid);
                pixels[k+1]=(byte)(y*164/h+grain+band*6);
                pixels[k+2]=(byte)((x+y+i*143)/13+grain);
                if(sub&&t>=0&&t<70){
                    int u=(x-(w-960*scale)/2)/scale;
                    if(u>=0&&u<960){
                        var alpha=subtitle[(t*960+u)*4+3];
                        for(int c=0;c<3;c++)pixels[k+c]=(byte)(alpha+pixels[k+c]*(255-alpha)/640);
                    }
                }
            }
        }
        BitmapEncoder encoder=extension switch{
            ".bmp"=>new BmpBitmapEncoder(),".png"=>new PngBitmapEncoder(),_=>new JpegBitmapEncoder{QualityLevel=92}};
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(w,h,96,96,PixelFormats.Bgr24,null,pixels,3*w)));
        using var stream=new FileStream(file,FileMode.CreateNew,FileAccess.Write);
        encoder.Save(stream);
        return new(file,w,h,sub);
    }

    sealed class Reads
    {
        long bytes;
        int memory,disk,decode;
        readonly List<double> times=[];
        internal void Observe(string phase,long amount,double ms)
        {
            lock(times){
                switch(phase){
                    case "hash":bytes+=amount;times.Add(ms);break;
                    case "memory":memory++;break;
                    case "disk":disk++;break;
                    case "decode":decode++;break;
                }
            }
        }
        internal string Report(string? expected=null)
        {
            lock(times){
                if(expected!=null){
                    Check(bytes>0&&times.Count<Count,"Unexpected hash coverage");
                    Check(expected switch{
                        "cold"=>decode>0&&memory+disk==0,
                        "warm-memory"=>memory>0&&decode==0,
                        "warm-disk"=>disk>0&&decode==0,
                        _=>false
                    },"Unexpected cache path "+expected);
                }
                string line=$"hashed={bytes/MiB:F1}MiB x{times.Count} hash-worker-sum={times.Sum():F1}ms "+
                    $"hash-p95={P(times,.95):F2}ms hits-memory/disk={memory}/{disk} original-decodes={decode}";
                bytes=memory=disk=decode=0;
                times.Clear();
                return line;
            }
        }
    }

    static double P(List<double> laps,double fraction)=>laps.Count==0?0:
        laps.Order().ElementAt((int)Math.Ceiling(laps.Count*fraction)-1);
    static string Stats(List<double> laps)=>$"n={laps.Count} p50={P(laps,.5):F1} p95={P(laps,.95):F1} max={laps.Max():F1} ms";
    static async Task Memory(Action<string> log,string label)
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        using var process=Process.GetCurrentProcess();
        long before=process.PrivateMemorySize64;
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        process.Refresh();
        log($"HD {label}: private before/after GC={before/MiB:F1}/{process.PrivateMemorySize64/MiB:F1}MiB managed={GC.GetTotalMemory(false)/MiB:F1}MiB handles={process.HandleCount}");
    }

    static async Task Measure(string label,Func<Task> run,Action<string> log)
    {
        using var process=Process.GetCurrentProcess();
        long peak=0,working=0;
        using var stop=new CancellationTokenSource();
        var samples=Task.Run(async ()=>{
            do{
                process.Refresh();
                peak=Math.Max(peak,process.PrivateMemorySize64);
                working=Math.Max(working,process.WorkingSet64);
                await Task.Delay(25);
            }while(!stop.IsCancellationRequested);
        });
        var clock=Stopwatch.StartNew();
        var timer=new DispatcherTimer(DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(16)};
        double last=0,gap=0;
        void Tick(){
            double now=clock.Elapsed.TotalMilliseconds;
            gap=Math.Max(gap,now-last);
            last=now;
        }
        timer.Tick+=(_,_)=>Tick();
        timer.Start();
        try{await run();}
        finally{
            timer.Stop();
            Tick();
            stop.Cancel();
            await samples;
        }
        log($"HD {label}: {last:F0}ms longest-dispatch-gap={gap:F1}ms sampled-peak private/working={peak/MiB:F1}/{working/MiB:F1}MiB");
    }

    static async Task Browse(GalleryTile[] tiles,string cache,Reads meter,Action<string> log)
    {
        using var wall=new GalleryWall(cache);
        async Task First(GalleryWall view,string mode){
            var clock=Stopwatch.StartNew();
            view.Show(tiles,false);
            Draw(view);
            await Settle(view);
            Check(view.Thumbnail("0") is Image {Source:not null}&&view.Thumbnail("95")==null,"Unexpected first screen");
            log($"HD first {mode}: {clock.Elapsed.TotalMilliseconds:F1}ms "+meter.Report(mode));
        }
        await First(wall,"cold");
        await First(wall,"warm-memory");
        using(var reopened=new GalleryWall(cache))await First(reopened,"warm-disk");
        var scroll=(ScrollViewer)wall.Children[0];
        async Task Scroll(bool jumps)
        {
            var laps=new List<double>();
            var random=new Random(857);
            for(int i=1;i<=36;i++){
                var clock=Stopwatch.StartNew();
                double ratio=jumps?random.NextDouble():i/36d;
                scroll.ScrollToVerticalOffset(scroll.ScrollableHeight*ratio);
                Draw(wall);
                await Dispatcher.Yield(DispatcherPriority.Background);
                if(!jumps)await Settle(wall);
                laps.Add(clock.Elapsed.TotalMilliseconds);
            }
            await Settle(wall);
            if(!jumps)Check(wall.Thumbnail("95") is Image {Source:not null},"Continuous scroll did not reach the last image");
            log($"HD {(jumps?"jump dispatch":"continuous settled step")} {Stats(laps)} "+meter.Report());
        }
        await Measure("continuous + settle",()=>Scroll(false),log);
        await Measure("jump + final settle",()=>Scroll(true),log);
        var stored=new DirectoryInfo(cache).GetFiles("*.thumb");
        var size=stored.Sum(f=>f.Length);
        Check(wall.CacheBytes<=GalleryThumbnails.MemoryLimit&&size<=GalleryThumbnails.DiskLimit&&size>0,"HD cache budget");
        log($"HD cache: {stored.Length} files memory={wall.CacheBytes/MiB:F1}/48MiB disk={size/MiB:F1}/128MiB");
        wall.Dispose();
        Check(wall.CacheBytes==0,"Dispose retained thumbnails");
        await Measure("4 revisits + cancel",async ()=>{
            for(int i=0;i<4;i++){
                using var visit=new GalleryWall(cache);
                visit.Show(tiles,false);Draw(visit);
                await Settle(visit);
                visit.Show(tiles,true);
                Draw(visit);
                await Settle(visit);
                Check(visit.Thumbnail("0") is Image {Source:BitmapSource { PixelWidth:<=6 }},"Mask leaked clear content");
                visit.Show(tiles,false);
                visit.Dispose();
                await Settle(visit);
                Check(visit.CacheBytes==0&&visit.Pending==0&&visit.Thumbnail("0")==null,"Stale load after cancellation");
            }
        },log);
        log("HD revisits "+meter.Report());
    }

    static async Task Preview(GalleryTile[] tiles,Picture[] files,Action<string> log)
    {
        var loads=new List<double>();
        var zoom=new List<double>();
        var quick=new List<double>();
        await Measure("preview",async ()=>{
            using var viewer=new GalleryPreview(tiles,"0",false,_=>null);
            void Click(string label){
                var button=Buttons(viewer).Single(b=>AutomationProperties.GetName(b)==label);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Draw(viewer);
            }
            async Task WaitForImage(int index){
                var clock=Stopwatch.StartNew();
                while(viewer.CurrentImage==null&&clock.Elapsed.TotalSeconds<15)await Task.Delay(5);
                Check(viewer.CurrentImage is BitmapSource b&&b.PixelWidth==files[index].Width&&b.PixelHeight==files[index].Height,
                    "Unexpected preview size");
            }
            Draw(viewer);
            viewer.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            var target=new RenderTargetBitmap(1070,630,96,96,PixelFormats.Pbgra32);
            for(int i=0;i<12;i++){
                var clock=Stopwatch.StartNew();
                if(i>0)Click("下一张");
                await WaitForImage(i);
                loads.Add(clock.Elapsed.TotalMilliseconds);
                foreach(var action in new[]{"原始像素","适应窗口"}){
                    clock.Restart();
                    Click(action);
                    target.Clear();
                    target.Render(viewer);
                    zoom.Add(clock.Elapsed.TotalMilliseconds);
                }
            }
            for(int step=0;step<36;step++){
                var clock=Stopwatch.StartNew();
                Click(step<24?"下一张":"上一张");
                quick.Add(clock.Elapsed.TotalMilliseconds);
                await Task.Delay(12);
            }
            await WaitForImage(23);
            // Same-sized images may complete out of order. Compare actual pixels.
            using(var input=File.OpenRead(files[23].Path)){
                var sample=new Int32Rect(16,8,10,10);
                byte[] a=new byte[400],b=new byte[400];
                GalleryBitmap.Read(input).Pixels.CopyPixels(sample,a,40,0);
                ((BitmapSource)viewer.CurrentImage!).CopyPixels(sample,b,40,0);
                Check(a.SequenceEqual(b),"Late image replaced the requested frame");
            }
            Click("上一张");
            viewer.Dispose();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(viewer.CurrentImage==null,"Preview retained after dispose");
        },log);
        log($"HD originals ({Stats(loads)}), zoom render ({Stats(zoom)}), rapid next/previous dispatch ({Stats(quick)})");
    }

    static async Task Replace(Picture file,string directory)
    {
        using var cache=new GalleryThumbnails(directory);
        var photo=new GalleryPhoto("replacement",()=>file.Path,"","",false,false);
        var before=await cache.LoadAsync(photo,false,CancellationToken.None);
        long size=new FileInfo(file.Path).Length;
        DateTime stamp=File.GetLastWriteTimeUtc(file.Path);
        // BMP is uncompressed, its final rows cover the upper-left decoded pixel.
        using(var output=File.OpenWrite(file.Path)){
            output.Position=size-3*file.Width*32;
            byte[] white=new byte[3*file.Width*32];
            Array.Fill(white,(byte)255);
            output.Write(white);
        }
        File.SetLastWriteTimeUtc(file.Path,stamp);
        var after=await cache.LoadAsync(photo,false,CancellationToken.None);
        Check(new FileInfo(file.Path).Length==size&&File.GetLastWriteTimeUtc(file.Path)==stamp&&before!=null&&after!=null,
            "BMP replacement preconditions");
        byte[] a=new byte[4],b=new byte[4];
        before!.Pixels.CopyPixels(new Int32Rect(0,0,1,1),a,4,0);
        after!.Pixels.CopyPixels(new Int32Rect(0,0,1,1),b,4,0);
        Check(!a.SequenceEqual(b),"Same-size, same-time replacement went stale");
    }

    static void Catalog(string directory,Action<string> log)
    {
        // This is a separate catalog workload. No invented original file
        // count and no duplicated physical photos feeding the thumbnail cache.
        const int rows=10_000;
        var state=new LibraryState();
        var day=new DateTime(2026,2,11,12,0,0,DateTimeKind.Local);
        for(int i=0;i<10;i++){
            var season=new Season{Name="样本"+i,Series="样本",Number=i+1};
            state.Seasons.Add(season);
            for(int j=1;j<=10;j++)season.Episodes.Add(new(){Number=j});
        }
        for(int i=0;i<rows;i++){
            var season=state.Seasons[i%10];
            var episode=season.Episodes[i/10%10];
            state.Captures.Add(new(){SeasonId=season.Id,EpisodeId=episode.Id,Imported=true,
                Path=$"shots/test/{i:D5}.png",CreatedUtc=day.AddSeconds(i).ToUniversalTime(),Subtitles=i%200<100});
        }
        var single=new List<double>();var batch=new List<double>();
        var save=new List<double>();var query=new List<double>();var refresh=new List<double>();
        var expected=new HashSet<string>();
        using(var db=new Store(directory,true)){
            db.Save(state);
            var archive=new GalleryArchive(state.Captures,()=>{
                var clock=Stopwatch.StartNew();
                db.Save(state);
                save.Add(clock.Elapsed.TotalMilliseconds);
            },state.Gallery);
            var filter=new GalleryFilter(Text:"样本1",Season:2,Episode:2,Date:day.Date,Subtitles:true,Favorite:false,Format:"png");
            for(int i=0;i<15;i++){
                var clock=Stopwatch.StartNew();
                var result=archive.Groups(state.Seasons,filter);
                query.Add(clock.Elapsed.TotalMilliseconds);
                Check(result.Count==50&&result.All(g=>g.Title=="样本1"&&g.EpisodeNumber==2),"HD combined search");
            }
            var items=archive.All();
            int next=0;
            foreach(int n in new[]{1,100}){
                for(int i=0;i<12;i++){
                    var group=items.Skip(next).Take(n).ToArray();
                    next+=n;
                    foreach(var item in group)expected.Add(item.Id);
                    var clock=Stopwatch.StartNew();
                    archive.SetFavorite(group,true);
                    (n==1?single:batch).Add(clock.Elapsed.TotalMilliseconds);
                    var current=archive.Groups(state.Seasons);
                    refresh.Add(clock.Elapsed.TotalMilliseconds);
                    Check(current.Count==rows&&current.Count(g=>g.Favorite)==expected.Count,"HD favorite count");
                }
            }
        }
        using var again=new Store(directory);
        var loaded=again.Load();
        Check(save.Count==24&&loaded.Captures.Count==rows&&loaded.History.Count==0&&
            expected.SetEquals(loaded.Captures.Where(c=>c.Favorite).Select(c=>c.Id)),"HD SQLite reopen");
        log($"HD SQLite {rows} metadata rows, combined query {Stats(query)}");
        log($"HD favorite + save single ({Stats(single)}) batch 100 ({Stats(batch)})");
        log($"HD Store.Save only ({Stats(save)}), favorite + save + full projection ({Stats(refresh)})");
    }
}
