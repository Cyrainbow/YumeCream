using System.Windows.Threading;

namespace AnimeDesk;

// One subscription set per profile. All decisions run on the dispatcher.
// FolderMonitor already discards late events from replaced watcher sets.
internal sealed class FolderSchedule : IDisposable
{
    readonly DispatcherTimer debounce=new(){Interval=TimeSpan.FromSeconds(4)};
    readonly DispatcherTimer periodic=new(){Interval=TimeSpan.FromHours(2)};
    readonly FolderMonitor monitor;
    readonly Settings prefs;
    readonly Func<IReadOnlyList<string>> roots;
    readonly Func<bool> busy,visible;
    readonly Action<string[]> scan;
    readonly Action backup;
    bool dirty,disposed;

    internal FolderSchedule(Settings prefs,Func<IReadOnlyList<string>> roots,Func<bool> busy,
        Func<bool> visible,Action<string[]> scan,Action backup)
    {
        this.prefs=prefs;this.roots=roots;this.busy=busy;
        this.visible=visible;this.scan=scan;this.backup=backup;
        var dispatcher=Dispatcher.CurrentDispatcher;
        monitor=new(action=>{
            if(!dispatcher.HasShutdownStarted)dispatcher.InvokeAsync(action);
        },Queue);
        debounce.Tick+=ScanDue;
        periodic.Tick+=MaintenanceDue;
    }

    internal void Start()
    {
        if(!disposed)periodic.Start();
    }
    internal void Reset()
    {
        if(disposed)return;
        if(!prefs.WatchFolders||roots().Count==0){
            dirty=false;debounce.Stop();monitor.Stop();
        }else _=monitor.Reset(roots().ToArray());
    }

    void MaintenanceDue(object? sender,EventArgs args)
    {
        if(disposed)return;
        backup();
        Queue();
    }

    void Queue()
    {
        if(disposed||!prefs.WatchFolders||roots().Count==0)return;
        dirty=true;
        debounce.Stop();
        debounce.Start();
    }
    internal void Resume(){if(dirty)Queue();}

    void ScanDue(object? sender,EventArgs args)
    {
        debounce.Stop();
        if(disposed||!prefs.WatchFolders||roots().Count==0)return;
        if(busy()){Queue();return;}
        if(!visible()&&!prefs.BackgroundScan)return;
        dirty=false;
        scan(roots().ToArray());
    }

    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        periodic.Stop();periodic.Tick-=MaintenanceDue;
        debounce.Stop();debounce.Tick-=ScanDue;
        monitor.Stop();
    }
}
