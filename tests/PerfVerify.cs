using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using static AnimeDesk.Ui;

namespace AnimeDesk;
internal sealed partial class Shell
{
    async Task Verify()
    {
        void Log(string s)=>File.AppendAllText(Local("verify.log"),s+"\n");
        var proc=Process.GetCurrentProcess();
        try{
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            void Memory(string label){
                proc.Refresh();
                Log($"{label} workingSet={proc.WorkingSet64/1048576d:F1} MiB private={proc.PrivateMemorySize64/1048576d:F1} MiB managed={GC.GetTotalMemory(false)/1048576d:F1} MiB");
            }
            Log($"Ready {(DateTime.Now-proc.StartTime).TotalMilliseconds:F0} ms seasons={state.Seasons.Count}");
            Memory("ready");
            if(state.Seasons.Count==0){
                pref.WatchFolders=false;pref.Offline=true;pref.Resume=false;
                for(int i=0;i<250;i++){
                    var s=new Season{Name="样片 "+i,Series="样片 "+i,Number=1,Favorite=i%2==0};
                    state.Seasons.Add(s);
                    for(int j=1;j<=12;j++)s.Episodes.Add(new(){Number=j,Files=[new(){Path=Local($"fixture-{i}-{j}.mkv")}]});
                }
                Save();Log("PASS SEEDED");Close();return;
            }
            Width=1230;Height=760;await Task.Delay(330);
            var times=new List<double>();
            var route=new[]{"番剧库","详情","收藏","历史","统计","设置","首页"};
            var alloc=GC.GetAllocatedBytesForCurrentThread();
            for(int i=0;i<5;i++){
                var values=new List<double>();
                foreach(var p in route){
                    var sw=Stopwatch.StartNew();
                    if(p=="详情")OpenDetail(state.Seasons[0]);else Navigate(p);
                    UpdateLayout();
                    values.Add(sw.Elapsed.TotalMilliseconds);
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    await Task.Delay(55);
                }
                if(i>0)times.AddRange(values);
                Log($"Layout ms {i}: "+string.Join(" ",route.Zip(values,(p,v)=>$"{p}={v:F1}")));
                Memory("lap "+i);
            }
            times.Sort();
            Log($"warm layout p50={times[times.Count/2]:F1} ms p95={times[(int)Math.Ceiling(times.Count*.95)-1]:F1} ms allocatedOnUI={(GC.GetAllocatedBytesForCurrentThread()-alloc)/1048576d:F1} MiB");
            await Task.Delay(350);GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
            Memory("after GC");
            Log("PASS PERF");Close();
        }catch(Exception e){Log("FAIL "+e);Application.Current.Shutdown(4);}
    }
}
