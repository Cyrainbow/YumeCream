using System.IO;
using System.Threading;

namespace AnimeDesk;

// Keep unchanged subscriptions across scans. Callbacks and slow installations
// must still belong to the same root subscription on the owner thread.
internal sealed class FolderMonitor(Action<Action> dispatch,Action queue)
{
    sealed class Subscription : IDisposable
    {
        internal FileSystemWatcher? Parent,Contents;
        internal bool Invalidated;
        public void Dispose(){Contents?.Dispose();Parent?.Dispose();}
    }

    readonly Dictionary<string,Subscription> watchers=new(FolderBindings.Comparer);
    readonly HashSet<string> writers=new(FolderBindings.Comparer);
    CancellationTokenSource? retry;
    int revision;

    internal void Stop()
    {
        ++revision;
        retry?.Cancel();
        writers.Clear();
        foreach(var watcher in watchers.Values)watcher.Dispose();
        watchers.Clear();
    }

    internal async Task Reset(string[] directories)
    {
        var current=++revision;
        var requested=directories.Where(FolderBindings.CanUse).ToHashSet(FolderBindings.Comparer);
        writers.RemoveWhere(file=>!requested.Any(dir=>LibraryScanner.Under(file,dir)));
        foreach(var (path,watcher) in watchers.ToArray()){
            if(requested.Contains(path)&&!watcher.Invalidated)continue;
            watchers.Remove(path);
            watcher.Dispose();
        }
        foreach(var directory in requested){
            if(current!=revision)return;
            var watcher=new Subscription();
            if(!watchers.TryAdd(directory,watcher))continue;
            bool Active()=>watchers.GetValueOrDefault(directory)==watcher;
            int pending=0,replaced=0;
            void Changed(bool refresh){
                if(refresh)Interlocked.Exchange(ref replaced,1);
                if(Interlocked.Exchange(ref pending,1)!=0)return;
                dispatch(()=>{
                    Interlocked.Exchange(ref pending,0);
                    if(!Active())return;
                    if(Volatile.Read(ref replaced)!=0)watcher.Invalidated=true;
                    queue();
                });
            }
            // The OS follows a directory handle when it is renamed. Watch
            // its name in the parent too, before opening the directory itself.
            var (parent,contents)=await Task.Run(()=>{
                var path=Path.TrimEndingDirectorySeparator(directory);
                var outer=Path.GetDirectoryName(path) is {} dir?Create(dir,Changed,Path.GetFileName(path)):null;
                return (outer,Create(path,Changed));
            });
            if(!Active()){parent?.Dispose();contents?.Dispose();return;}
            watcher.Parent=parent;
            watcher.Contents=contents;
            // A root not currently accessible may return by the next rescan.
            // Only a newly active subscription needs a catch-up pass.
            if(contents==null)watcher.Invalidated=true;
            else queue();
        }
    }

    // Closing a writer can be silent. Probe only the outstanding paths, then
    // let the normal scan revalidate contents and commit on the owner thread.
    internal async Task RetryWrites(string[] paths,bool full,Func<bool> canProbe)
    {
        if(full)writers.Clear();
        foreach(var path in paths)
            if(watchers.Keys.Any(dir=>LibraryScanner.Under(path,dir)))writers.Add(path);
        if(writers.Count==0){retry?.Cancel();return;}
        if(retry is {IsCancellationRequested:false})return;
        using var owner=retry=new();
        try{
            int seconds=4;
            while(writers.Count>0){
                await Task.Delay(TimeSpan.FromSeconds(seconds),owner.Token);
                if(!canProbe()){queue();return;}
                var pending=writers.ToArray();
                var ready=await Task.Run(()=>pending.FirstOrDefault(p=>!owner.IsCancellationRequested&&Ready(p)));
                if(owner.IsCancellationRequested)return;
                if(ready!=null&&writers.Remove(ready)){queue();return;}
                seconds=Math.Min(60,seconds*2);
            }
        }catch(OperationCanceledException)when(owner.IsCancellationRequested){}
        finally{if(retry==owner)retry=null;}
    }

    internal static bool Ready(string path)
    {
        try{
            using var input=MediaContent.Read(path);
            // Byte-range locks permit opening the file and querying its size
            // but still prevent the next scan from reading the sampled ranges.
            long length=input.Length;
            if(length<=0)return false;
            _=MediaContent.Sample(input,length);
            return input.Length==length;
        }catch(Exception e)when(e is FileNotFoundException or DirectoryNotFoundException){return true;}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){return false;}
    }

    static FileSystemWatcher? Create(string path,Action<bool> changed,string? name=null)
    {
        FileSystemWatcher? watcher=null;
        try{
            watcher=new FileSystemWatcher(path);
            watcher.IncludeSubdirectories=name==null;
            watcher.InternalBufferSize=64*1024;
            if(name!=null)watcher.Filter=name;
            watcher.NotifyFilter=name!=null?NotifyFilters.DirectoryName:
                NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.LastWrite|NotifyFilters.Size;
            void OnChange(object? _,FileSystemEventArgs e){
                if(e.ChangeType!=WatcherChangeTypes.Changed||MediaNames.IsVideo(e.FullPath))changed(name!=null);
            }
            watcher.Created+=OnChange;
            watcher.Renamed+=OnChange;
            watcher.Deleted+=OnChange;
            watcher.Changed+=OnChange;
            watcher.Error+=(_,_)=>changed(true);
            watcher.EnableRaisingEvents=true;
            return watcher;
        }catch(Exception ex) when(ex is IOException or ArgumentException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){
            watcher?.Dispose();
            return null;
        }
    }
}
