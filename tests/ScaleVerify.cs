using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static AnimeDesk.Ui;

namespace AnimeDesk;

// Disconnected WPF root, local temporary SQLite only. Does not open or scan any video.
static class ScaleEntry
{
    sealed class ScaleApp : App { protected override void OnStartup(StartupEventArgs e) {} }
    [STAThread] public static int Main(string[] args)
    {
        if(args.Length!=2 || args[0]!="--verify" || Environment.GetEnvironmentVariable("ANIME_TEST_ROOT") is not {Length:>0} path)return 2;
        var profile=new AppProfile(Path.GetFullPath(path),true,true);
        var size=int.Parse(args[1],CultureInfo.InvariantCulture);
        using var log=new StreamWriter(Path.Combine(profile.Root,"scale.log")){AutoFlush=true};
        try{
            var app=new ScaleApp();app.InitializeComponent();Palette("浅灰");
            var watch=Stopwatch.StartNew();
            var shell=new Shell(profile);
            log.WriteLine($"OpenMs={watch.Elapsed.TotalMilliseconds:F1} seasons={size}");
            shell.ExerciseScale(log,size);
            return 0;
        }catch(Exception ex){log.WriteLine("FAIL "+ex);return 1;}
    }
}

internal sealed partial class Shell
{
    new double ActualWidth=>stage.ActualWidth;
    new double ActualHeight=>stage.ActualHeight;
    Task Verify()=>throw new InvalidOperationException();
    partial void VerifyScaleInteractions(TextWriter log);
    internal void ExerciseScale(TextWriter log,int size)
    {
        using var proc=Process.GetCurrentProcess();
        void Check(bool ok,string name){if(!ok)throw new InvalidDataException(name);}
        void Measure(string label,Action action){
            var before=GC.GetAllocatedBytesForCurrentThread();
            var watch=Stopwatch.StartNew();action();watch.Stop();
            log.WriteLine($"{label} ms={watch.Elapsed.TotalMilliseconds:F2} allocatedMiB={(GC.GetAllocatedBytesForCurrentThread()-before)/1048576d:F2}");
        }
        void Arrange(){
            var size=new Size(1232,760);stage.Measure(size);stage.Arrange(new Rect(size));stage.UpdateLayout();
        }
        void Snap(string name){
            var image=new RenderTargetBitmap(1232,760,96,96,PixelFormats.Pbgra32);
            image.Render(stage);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
            using var output=File.Create(Local(name+".png"));png.Save(output);
        }
        void Memory(string name){
            GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();proc.Refresh();
            log.WriteLine($"{name} privateMiB={proc.PrivateMemorySize64/1048576d:F1} workingSetMiB={proc.WorkingSet64/1048576d:F1} managedMiB={GC.GetTotalMemory(false)/1048576d:F1}");
        }
        if(state.Seasons.Count==0){
            pref.Offline=true;pref.Resume=false;pref.WatchFolders=false;pref.Theme="浅灰";
            var batch=new LibraryScan();
            for(int i=0;i<size;i++){
                string title=$"第{i:D5}号海岸";
                for(int j=1;j<=12;j++){
                    string path=$@"D:\测试\{title}\{j:00}.mkv";
                    batch.Entries.Add(path,new(path,1024,1234,$"{i}-{j}","",new(title,1,j,"正片","1080p","")));
                }
            }
            Measure("Merge",()=>LibraryScanner.Apply(state,batch));
            var now=DateTime.UtcNow;
            for(int i=0;i<state.Seasons.Count;i++){
                var s=state.Seasons[i];s.AddedUtc=now.AddMinutes(-i);s.Favorite=i%2==0;s.Tags.Add("日常");
                if(i>=Math.Min(500,size))continue;
                var e=s.Episodes[0];var f=e.Files.Single();
                f.UpdatedUtc=now.AddHours(-i-1);f.Duration=1440;f.Position=368;
                state.History.Add(new(){SeasonId=s.Id,EpisodeId=e.Id,FileId=f.Id,StartedUtc=f.UpdatedUtc,Seconds=99,Position=f.Position});
            }
            Check(state.Seasons.Count==size&&state.Seasons.All(s=>s.Episodes.Count==12),"incorrect merge");
            Measure("SeedSave",Save);log.WriteLine("PASS SEED");
        }else{
            Check(state.Seasons.Count==size&&state.Seasons.Sum(s=>Files(s).Count())==size*12,"reload");
            var first=state.Seasons[0];
            Arrange();
            Measure("Home",()=>{Navigate("首页");Arrange();});
            Measure("Library",()=>{Navigate("番剧库");Arrange();});
            Measure("Favorite",()=>{Favorite(first);Arrange();});
            message.Visibility=Visibility.Collapsed;
            int count=0;
            Measure("FindHan",()=>count=state.Seasons.Count(s=>LibraryScanner.Matches(s,"海岸")));
            Check(count==size,"CJK search");
            Measure("FindPinYin",()=>count=state.Seasons.Count(s=>LibraryScanner.Matches(s,"haian")));
            Check(count==size,"pinyin search");
            Measure("FindWarm",()=>count=state.Seasons.Count(s=>LibraryScanner.Matches(s,"海岸")));
            Measure("WarmLatin",()=>count=state.Seasons.Count(s=>LibraryScanner.Matches(s,"haian")));
            Check(count==size,"warm pinyin search");
            Measure("History",()=>{Navigate("历史");Arrange();});
            Measure("Filter",()=>{pref.Filters["状态"]="未标记";Navigate("番剧库");Arrange();pref.Filters.Clear();});
            if(size==1000)Snap("library");
            var pages=new[]{"首页","番剧库","收藏","历史","统计","设置","详情"};
            var times=new List<double>();
            for(int lap=0;lap<5;lap++){
                foreach(var name in pages){
                    var sw=Stopwatch.StartNew();
                    if(name=="详情")OpenDetail(first);else Navigate(name);
                    Arrange();sw.Stop();
                    if(lap>0)times.Add(sw.Elapsed.TotalMilliseconds);
                    if(lap==0&&size==1000)Snap(name);
                }
                if(lap==0||lap==4)Memory($"lap{lap+1}");
            }
            times.Sort();
            log.WriteLine($"Layout P50={times[times.Count/2]:F2} P95={times[(int)Math.Ceiling(times.Count*.95)-1]:F2}");
            Measure("FullSave",Save);
            using var copy=new Store(profile.Root);
            var reloaded=copy.Load();
            Check(reloaded.Seasons.Count==size&&reloaded.Seasons[0].Favorite==first.Favorite&&reloaded.History.Count==Math.Min(500,size),"data loss");
            if(size==1000)VerifyScaleInteractions(log);
            log.WriteLine("PASS SCALE");
        }
        db.Dispose();hub.Dispose();
    }
}
