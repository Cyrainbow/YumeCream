using System.IO;

namespace AnimeDesk;

// Creation can block on a disconnected drive. A stale completion is disposed
// without registering callbacks against the replacement set of directories.
internal sealed class FolderMonitor(Action<Action> dispatch,Action queue)
{
    readonly List<FileSystemWatcher> watchers=[];
    int generation;

    internal void Stop()
    {
        ++generation;
        foreach(var watcher in watchers)watcher.Dispose();
        watchers.Clear();
    }

    internal async Task Reset(string[] directories)
    {
        Stop();
        var current=generation;
        void Changed()=>dispatch(()=>{if(current==generation)queue();});
        foreach(var directory in directories.Where(FolderBindings.CanUse).Distinct(FolderBindings.Comparer)){
            if(current!=generation)return;
            try{
                var watcher=await Task.Run(()=>Create(directory,Changed));
                if(current!=generation){watcher.Dispose();return;}
                watchers.Add(watcher);
            }
            catch(Exception ex) when(ex is IOException or ArgumentException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){
                // The next rescan will retry unavailable roots.
            }
        }
    }

    static FileSystemWatcher Create(string path,Action changed)
    {
        var watcher=new FileSystemWatcher(path){
            IncludeSubdirectories=true,
            NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.LastWrite|NotifyFilters.Size
        };
        void OnChange(object? _,FileSystemEventArgs e){
            if(e.ChangeType!=WatcherChangeTypes.Changed||MediaNames.IsVideo(e.FullPath))changed();
        }
        watcher.Created+=OnChange;
        watcher.Renamed+=OnChange;
        watcher.Deleted+=OnChange;
        watcher.Changed+=OnChange;
        watcher.Error+=(_,_)=>changed();
        try{watcher.EnableRaisingEvents=true;return watcher;}
        catch{watcher.Dispose();throw;}
    }
}
