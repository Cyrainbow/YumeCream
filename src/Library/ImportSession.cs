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
    internal void Cancel()=>active?.Cancel();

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
            if(!monitor||rescan)reviewedNames.Clear();
            var scan=rescan?await LibraryScanner.RescanAsync(state,source.Token)
                :await LibraryScanner.ScanAsync(state,paths,parse??MediaNames.Parse,source.Token,monitor,monitor?reviewedNames:null);
            source.Token.ThrowIfCancellationRequested();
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
