namespace AnimeDesk;

// One scan owns the cancellation token until its results are handed back.
// The caller awaits this on the same context that owns the library.
internal sealed class ImportSession(LibraryState state,Action save,Func<bool>? canCommitLink=null,Action? saveManual=null,
    LibraryScanner.ParseName? parse=null)
{
    // This import session belongs to one library. Never persist guessed coordinates.
    readonly Dictionary<string,ScanEntry> reviewedNames=new(FolderBindings.Comparer);
    CancellationTokenSource? active;
    internal bool Busy=>active!=null;
    internal string[] PendingWrites {get;private set;}=[];
    internal void Cancel()=>active?.Cancel();

    async Task<LibraryScan?> Observe(string[] paths,bool monitor,bool rescan,CancellationToken token)
    {
        if(!monitor||rescan)reviewedNames.Clear();
        if(rescan){
            var roots=state.Roots.ToHashSet(FolderBindings.Comparer);
            var full=await LibraryScanner.RescanAsync(state,token);
            if(!roots.SetEquals(state.Roots))throw new InvalidOperationException("监控文件夹已变更，请重新扫描。");
            return full;
        }
        if(!monitor)return await LibraryScanner.ScanAsync(state,paths,parse??MediaNames.Parse,token);

        // A removal prompt may have opened before the watcher started. A
        // combined scan includes cross-folder moves, so discard it as a unit.
        // Each retry drops at least one root, never widening the request.
        while(paths.Length!=0){
            var watched=state.Roots.ToHashSet(FolderBindings.Comparer);
            watched.IntersectWith(paths);
            var scan=await LibraryScanner.ScanAsync(state,paths,parse??MediaNames.Parse,token,true,reviewedNames,discovery:true);
            token.ThrowIfCancellationRequested();
            watched.ExceptWith(state.Roots);
            if(watched.Count==0)return scan;
            reviewedNames.Clear();
            paths=paths.Where(p=>!watched.Contains(p)).ToArray();
        }
        return null;
    }

    internal async Task<SeasonFileLink.Preview> PreviewLink(string[] paths,Season target)
    {
        if(Busy)throw new InvalidOperationException("已经有扫描任务。");
        using var source=active=new();
        try{
            var scan=await LibraryScanner.ScanAsync(state,paths,source.Token);
            return LibraryImport.PreviewLink(state,scan,paths,target,source.Token);
        }finally{active=null;}
    }

    internal async Task<(string Report,List<Season> Added,bool FirstImport)?> Run(
        string[] paths,bool automatic,Season? link,bool rescan,SeasonFileLink.Preview? approved=null)
    {
        if(Busy)throw new InvalidOperationException("已经有扫描任务。");
        using var source=active=new();
        try{
            bool monitor=automatic&&link==null;
            PendingWrites=[];
            var scan=await Observe(paths,monitor,rescan,source.Token);
            source.Token.ThrowIfCancellationRequested();
            if(scan==null)return null;
            PendingWrites=scan.Entries.Values.Where(e=>e.RetryRead).Select(e=>e.Path).ToArray();
            // The user can start playback while a disk or share is being read.
            // Check again on the owner thread immediately before reconciliation.
            if(link!=null&&canCommitLink?.Invoke()==false)
                throw new InvalidOperationException("当前无法调整归属。请结束播放后重新选择。");
            if(link!=null&&!state.Seasons.Contains(link))throw new InvalidOperationException("目标季度已移除。");
            if(monitor)return LibraryImport.Monitor(state,scan,paths,save,source.Token);
            // A manual import may commit view preferences in the same save.
            // A background scan or explicit reassignment never owns those edits.
            var commit=!automatic&&link==null&&saveManual!=null?saveManual:save;
            return LibraryImport.Apply(state,scan,paths,link,commit,source.Token,approved);
        }finally{active=null;}
    }
}
