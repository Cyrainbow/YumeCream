using System.IO;

namespace AnimeDesk;

public sealed record FolderBinding(string Folder,string SeasonId,double Offset)
{
    // Only set when a user explicitly maps a differently numbered release.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SeasonSource? FileSeason {get;init;}
}
public partial class LibraryState
{
    public List<FolderBinding> FolderRules { get;set; }=[];
    public HashSet<string> IgnoredPaths { get;set; }=[];
    // Runtime evidence only. Overlapping opens during handoff each own a
    // registration; no handle or availability override is written to disk.
    internal readonly record struct ReadVersion(MediaFile File,string Id,string Path,long Size,string Fingerprint);
    internal readonly List<ReadVersion> OpenReads=[];
}

public sealed class LibraryScan
{
    internal readonly Dictionary<string,ScanEntry> Entries=new(FolderBindings.Comparer);
    internal readonly HashSet<string> Roots=new(FolderBindings.Comparer);
    internal readonly HashSet<string> ExplicitFiles=new(FolderBindings.Comparer);
    // A targeted old-path check supplies evidence for relinking, not an import.
    internal readonly record struct OriginalCheck(string FileId,long Stamp,string Before,string After);
    internal Dictionary<MediaContent,OriginalCheck>? OriginalChecks;
    internal readonly List<string> Errors=[];
    public int Count=>Entries.Values.Count(x=>x.Error=="");
    public IReadOnlyList<string> Warnings=>Errors;

    // A selected file may also be covered by a selected folder. For the
    // same observation a late timeout must not discard a successful parse.
    internal void Observe(ScanEntry entry)
    {
        if(Entries.TryGetValue(entry.Path,out var prior)){
            if(entry.Error!="")return;
            if(entry.RetryName&&prior.Parsed!=null&&prior.Size==entry.Size&&prior.Stamp==entry.Stamp&&
                prior.Fingerprint!=""&&prior.Fingerprint==entry.Fingerprint)return;
        }
        Entries[entry.Path]=entry;
    }
}
internal sealed record ScanEntry(string Path,long Size=0,long Stamp=0,string Fingerprint="",string Error="",
    ParsedName? Parsed=null,bool SeasonInName=false,bool RetryName=false,bool RetryRead=false);

public static partial class LibraryScanner
{
    static readonly StringComparer Paths=StringComparer.OrdinalIgnoreCase;
    const string Missing="本地视频文件不存在";
    internal static string Canonical(string path)=>FolderBindings.Canonical(path);
    internal static bool SameFolder(string left,string right)=>Paths.Equals(FolderBindings.Key(left),FolderBindings.Key(right));
    internal static bool Under(string path,string root)
    {
        path=FolderBindings.Key(path);root=FolderBindings.Key(root);
        return Paths.Equals(path,root)||path.StartsWith(
            Path.EndsInDirectorySeparator(root)?root:root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    }
    static bool IoFailure(Exception e)=>e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
    const string BusyFile="文件正在写入或占用中";
    static bool StaleLock(LibraryState state,MediaFile file,string error)=>
        error==BusyFile&&file.Problem==""&&MediaContent.IsOpen(state,file);
    static string Explain(Exception e,string path)
    {
        if(e is UnauthorizedAccessException)return "无访问权限";
        if(e is DriveNotFoundException || (e.HResult&0xffff) is 21 or 53 or 64 or 67 or 121 or 1231)
            return "存储设备或共享目录未连接";
        if(e is FileNotFoundException or DirectoryNotFoundException)
            return Directory.Exists(Path.GetPathRoot(path))?Missing:"存储设备或共享目录未连接";
        if((e.HResult&0xffff) is 32 or 33)return BusyFile;
        return "暂时无法读取文件";
    }
    static IEnumerable<MediaFile> Files(LibraryState state)=>state.Seasons.SelectMany(s=>s.Episodes).SelectMany(e=>e.Files);
    static string Key(string series,int no)=>MediaNames.NormalizeText(series).Trim().ToUpperInvariant()+"\n"+no;
    static string? OriginalKey(Season season)
    {
        if(season.ImportSource is not {Number:>=0} source || string.IsNullOrWhiteSpace(source.Series))return null;
        var key=Key(source.Series,source.Number);
        return key==Key(season.Series,season.Number)?null:key;
    }
    static bool MatchesTitle(Season s,string series,int no)=>s.Number==no && (Key(s.Series,no)==Key(series,no)||
        Key(s.Name,no)==Key(series,no)||s.Aliases.Any(a=>Key(a,no)==Key(series,no)));
    static bool MatchesKey(Season s,string series,int no)=>MatchesTitle(s,series,no)&&!IsFolderReview(s);
    // Manual corrections refer to the displayed season, not an old release key.
    static Season[] Targets(LibraryState state,string series,int number)=>
        state.Seasons.Where(s=>MatchesKey(s,series,number)).Take(2).ToArray();
    public static bool AmbiguousTarget(LibraryState state,string series,int number)=>Targets(state,series,number).Length>1;
    public static bool Matches(Season season,string query)
    {
        if(string.IsNullOrWhiteSpace(query))return true;
        string q=SearchIndex.Fold(query);
        return Matches(season,query,q);
    }
    internal static Func<Season,bool> Matcher(string query)
    {
        if(string.IsNullOrWhiteSpace(query))return static _=>true;
        string q=SearchIndex.Fold(query);
        return season=>Matches(season,query,q);
    }
    static bool Matches(Season season,string query,string q)
    {
        if(q.Length==0)return season.Name.Contains(query,StringComparison.OrdinalIgnoreCase);
        return SearchIndex.Contains(season.Series,q)||(season.Series!=season.Name&&SearchIndex.Contains(season.Name,q))
            ||(season.ImportSource?.Series is {Length:>0} source&&SearchIndex.Contains(source,q))
            ||season.Aliases.Any(a=>SearchIndex.Contains(a,q))||season.Tags.Any(t=>SearchIndex.Contains(t,q))
            ||season.Collections.Any(c=>SearchIndex.Contains(c,q))||season.Genres.Any(g=>SearchIndex.Contains(g,q));
    }

    // The first frame may appear before a full library refresh has completed.
    // Verify only the saved cut, including an equal-size replacement, off the UI thread.
    internal static async Task<bool> CanResumeAsync(MediaFile file)
    {
        if(file.Pending||file.Problem!="")return false;
        var source=MediaContent.Of(file);
        try{
            using var lease=await source.AcquireAsync(default);
            return !file.Pending&&file.Problem==""&&source==MediaContent.Of(file);
        }catch(InvalidOperationException){return false;}
    }

    // Files imported individually have no watched directory. Probe only their
    // saved paths, never the rest of the folder. A rescan is required before
    // using a replacement at the same path with the original viewing history.
    public static Task<int> RefreshFilesAsync(LibraryState state,CancellationToken cancellationToken=default) =>
        ProbeFilesAsync(state,null,cancellationToken);

    internal static Task<int> RefreshAndSaveAsync(LibraryState state,Action save,Func<bool>? isClosing)=>
        ProbeFilesAsync(state,null,default,save,isClosing);

    // Verify the one retained association. Never turn correction of an old
    // duplicate into a folder scan or an explicit import of an ignored cut.
    internal static Task<int> VerifyRetainedAsync(LibraryState state,string path,Action save,Func<bool>? isClosing)=>
        ProbeFilesAsync(state,null,default,save,isClosing,FolderBindings.Key(path));

    // A manual rescan includes saved standalone files, even with no watched folders.
    // Stage both sets of results first so a cancelled scan cannot partly modify the library.
    public static async Task<LibraryScan> RescanAsync(LibraryState state,CancellationToken cancellationToken=default)
    {
        var scan=await ScanAsync(state,state.Roots.ToArray(),MediaNames.Parse,cancellationToken,discovery:true);
        await ProbeFilesAsync(state,scan,cancellationToken);
        return scan;
    }

    static async Task<int> ProbeFilesAsync(LibraryState state,LibraryScan? scan,CancellationToken cancellationToken,
        Action? save=null,Func<bool>? isClosing=null,string? retainedPath=null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var files=Files(state).Where(f=>FolderBindings.CanUse(f.Path)&&
                (retainedPath!=null?f.Problem=="待重新扫描"&&f.Fingerprint!=""&&Paths.Equals(FolderBindings.Key(f.Path),retainedPath):
                 scan!=null||state.Prefs.WatchFolders?!state.Roots.Any(r=>Under(f.Path,r)):!FolderBindings.Key(f.Path).StartsWith(@"\\",StringComparison.Ordinal)))
            .ToArray();
        if(files.Length==0)return 0;
        var targets=files.Select(f=>new ScanEntry(f.Path,f.Size,f.ModifiedTicks,f.Fingerprint,f.Problem,RetryName:DeferredName.NeedsParse(f))).ToArray();
        var names=scan!=null&&targets.Any(t=>t.RetryName)?new ScanEntry?[targets.Length]:null;
        var results=await ProbePathsAsync(targets,scan!=null,names,cancellationToken);
        if(isClosing?.Invoke()==true)return 0;
        var live=Files(state).ToHashSet();
        var claims=new MediaPathClaims(state);
        int changed=0;
        return MediaChanges.Run(c=>{
            for(int i=0;i<targets.Length;i++){
                var file=files[i];
                var entry=targets[i];
                if(!live.Contains(file)||file.Path!=entry.Path||file.ModifiedTicks!=entry.Stamp||
                    file.Fingerprint!=entry.Fingerprint||file.Problem!=entry.Error)continue;
                var problem=claims.Conflicted(file.Path)?MediaPathClaims.Problem:results[i]??"存储设备响应超时";
                if(StaleLock(state,file,problem))continue;
                if(scan!=null)scan.Entries.TryAdd(entry.Path,problem==""&&names?[i] is {} parsed?parsed:entry with{Error=problem});
                else if(file.Problem!=problem){c.Set(file.Problem,problem,p=>file.Problem=p);changed++;}
            }
            cancellationToken.ThrowIfCancellationRequested();
            return changed;
        },()=>{if(changed>0)save?.Invoke();});
    }

    static async Task<string?[]> ProbePathsAsync(ScanEntry[] targets,bool verify,ScanEntry?[]? names,CancellationToken cancellationToken)
    {
        var results=new string?[targets.Length];
        var groups=Enumerable.Range(0,targets.Length).GroupBy(i=>Path.GetPathRoot(targets[i].Path),Paths);
        await Parallel.ForEachAsync(groups,new ParallelOptions{MaxDegreeOfParallelism=3,CancellationToken=cancellationToken},async (drive,ct)=>{
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
            var token=stop.Token;
            long updated=Environment.TickCount64;
            var work=Task.Run(()=>{
                foreach(var i in drive){
                    if(token.IsCancellationRequested)break;
                    var entry=targets[i];
                    string problem;
                    try{
                        var info=new FileInfo(entry.Path);
                        if(info.Length==0)problem="文件尚未写入完成";
                        else if(verify||entry.Error!=""||entry.Size>0&&entry.Size!=info.Length||entry.Stamp!=info.LastWriteTimeUtc.Ticks){
                            using var stream=MediaContent.Read(entry.Path);
                            var length=stream.Length;
                            if(length==0||length!=info.Length)problem="文件仍在写入";
                            else if(entry.Fingerprint=="")problem="请重新添加文件以核对版本";
                            else problem=new MediaContent(entry.Path,entry.Size,entry.Fingerprint).Matches(MediaContent.Sample(stream,length),length)
                                ?"":"文件已变化，请重新导入";
                            if(names!=null&&entry.RetryName&&problem=="")
                                names[i]=ReadName(entry.Path,length,info.LastWriteTimeUtc.Ticks,entry.Fingerprint,MediaNames.Parse);
                        }else problem="";
                    }catch(Exception e)when(IoFailure(e)){problem=Explain(e,entry.Path);}
                    if(token.IsCancellationRequested)break;
                    results[i]=problem;
                    Interlocked.Exchange(ref updated,Environment.TickCount64);
                }
            },ct);
            while(!work.IsCompleted){
                await Task.WhenAny(work,Task.Delay(500,ct)).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if(Environment.TickCount64-Interlocked.Read(ref updated)>12000){stop.Cancel();return;}
            }
            await work.ConfigureAwait(false);
        });
        cancellationToken.ThrowIfCancellationRequested();
        return results;
    }

    // Capture only immutable scan inputs on the caller's thread. Do not hold on
    // to live objects while waiting for a network share or an external drive.
    public static Task<LibraryScan> ScanAsync(LibraryState state,string[] paths,CancellationToken cancellationToken=default,bool allowCached=false)
        =>ScanAsync(state,paths,MediaNames.Parse,cancellationToken,allowCached);

    internal delegate ParsedName ParseName(string path,out bool seasonInName);
    readonly record struct KnownFile(ScanEntry Entry,string Id,string Problem);
    internal static async Task<LibraryScan> ScanAsync(LibraryState state,string[] paths,ParseName parse,
        CancellationToken cancellationToken=default,bool allowCached=false,Dictionary<string,ScanEntry>? reviewedNames=null,
        bool discovery=false)
    {
        List<string>? pending=null;
        var known=Files(state).Where(f=>!string.IsNullOrWhiteSpace(f.Path)).GroupBy(f=>FolderBindings.Key(f.Path),Paths)
            .ToDictionary(g=>g.Key,g=>{
                var f=g.First();
                bool retry=DeferredName.NeedsParse(f);
                if(retry&&reviewedNames!=null){
                    (pending??=[]).Add(f.Path);
                    if(reviewedNames.TryGetValue(f.Path,out var prior)&&prior.Path==f.Path&&prior.Size==f.Size&&
                        prior.Stamp==f.ModifiedTicks&&prior.Fingerprint==f.Fingerprint)
                        return new KnownFile(prior with{RetryName=true},f.Id,f.Problem);
                }
                return new KnownFile(new(f.Path,f.Size,f.ModifiedTicks,f.Fingerprint,RetryName:retry),f.Id,f.Problem);
            },FolderBindings.Comparer);
        bool offline=state.Prefs.Offline;
        var verify=Detached(state).Select(v=>v.Version.File.Overwritten).OfType<ReplacementEvidence>()
            .Where(o=>!string.IsNullOrWhiteSpace(o.Fingerprint)).Select(o=>o.Path).ToHashSet(FolderBindings.Comparer);
        var ignored=new MediaPathClaims(state).SkipFolderScan();
        var bindings=ScanBindings(state).BoundFolders();
        var targets=paths.Where(p=>!string.IsNullOrWhiteSpace(p)).Distinct(FolderBindings.Comparer).ToArray();
        var result=new LibraryScan();
        await Parallel.ForEachAsync(targets,new ParallelOptions{MaxDegreeOfParallelism=3,CancellationToken=cancellationToken},async (path,ct)=>{
            if(!FolderBindings.CanUse(path)){
                lock(result)result.Errors.Add("路径格式不受支持，请选择普通文件或文件夹。");
                return;
            }
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
            var localStop=stop.Token;
            long updated=Environment.TickCount64;
            var work=Task.Run(()=>ScanRoot(Canonical(path),known,ignored,bindings,verify,allowCached,discovery,parse,localStop,()=>Interlocked.Exchange(ref updated,Environment.TickCount64)),ct);
            while(!work.IsCompleted){
                await Task.WhenAny(work,Task.Delay(500,ct)).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if(!work.IsCompleted && Environment.TickCount64-Interlocked.Read(ref updated)>12000){
                    stop.Cancel();
                    lock(result){
                        result.Errors.Add(path+" 响应超时");
                        foreach(var p in known.Values.Select(x=>x.Entry.Path).Where(x=>Under(x,path)))result.Entries.TryAdd(p,new(p,Error:"存储设备响应超时"));
                    }
                    return;
                }
            }
            try{
                var scan=await work.ConfigureAwait(false);
                lock(result){
                    result.Roots.UnionWith(scan.Roots);result.ExplicitFiles.UnionWith(scan.ExplicitFiles);
                    result.Errors.AddRange(scan.Errors);
                    foreach(var entry in scan.Entries.Values)result.Observe(entry);
                }
            }catch(Exception e)when(IoFailure(e)){lock(result)result.Errors.Add(path+" 暂时无法读取");}
        }).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if(known.Count>0)await CheckOriginalsAsync(result,known,offline,cancellationToken).ConfigureAwait(false);
        if(reviewedNames!=null){
            reviewedNames.Clear();
            if(pending!=null)foreach(var path in pending){
                if(result.Entries.TryGetValue(path,out var entry)){
                    if(entry.Parsed!=null)reviewedNames[path]=entry;
                }else if(known[path].Entry.Parsed!=null)reviewedNames[path]=known[path].Entry with{RetryName=false};
            }
        }
        return result;
    }

    // Both "available" and "missing" can be stale before the watcher runs.
    // Probe only saved paths matching a newly observed cut. Never enumerate
    // their siblings or treat a locked file or disconnected drive as a move.
    static async Task CheckOriginalsAsync(LibraryScan scan,Dictionary<string,KnownFile> known,bool offline,CancellationToken token)
    {
        var samples=scan.Entries.Values.Where(e=>e.Parsed!=null&&e.Error==""&&e.Fingerprint!=""&&
            (!known.TryGetValue(e.Path,out var old)||old.Entry.Fingerprint!=e.Fingerprint)).Select(e=>e.Fingerprint).ToHashSet();
        if(samples.Count==0)return;
        // Transient read failures expire too. Do not use this side probe
        // to clear an unresolved ownership or migration safeguard.
        var targets=known.Values.Where(f=>f.Problem is not ("待重新扫描" or MediaPathClaims.Problem or MediaPathClaims.Unsupported))
            .Select(f=>f.Entry).Where(e=>
            samples.Contains(e.Fingerprint)&&!scan.Entries.ContainsKey(e.Path)&&FolderBindings.CanUse(e.Path)&&
            (!offline||!FolderBindings.Key(e.Path).StartsWith(@"\\",StringComparison.Ordinal))).ToArray();
        if(targets.Length==0)return;
        var results=await ProbePathsAsync(targets,true,null,token).ConfigureAwait(false);
        scan.OriginalChecks=new();
        for(int i=0;i<targets.Length;i++){
            var old=targets[i];
            var source=known[old.Path];
            scan.OriginalChecks[new(old.Path,old.Size,old.Fingerprint)]=
                new(source.Id,old.Stamp,source.Problem,results[i]??"存储设备响应超时");
        }
    }
    static ScanEntry ReadName(string path,long size,long stamp,string hash,ParseName parse)
    {
        try{
            var parsed=parse(path,out bool named);
            return new(path,size,stamp,hash,Parsed:parsed,SeasonInName:named);
        }catch(System.Text.RegularExpressions.RegexMatchTimeoutException){
            // A failed observation is neither an episode number nor a title.
            return new(path,size,stamp,hash,RetryName:true);
        }
    }

    static LibraryScan ScanRoot(string path,Dictionary<string,KnownFile> known,HashSet<string> ignored,
        HashSet<string> bindings,HashSet<string> verify,bool allowCached,bool discovery,ParseName parse,CancellationToken ct,Action heartbeat)
    {
        var scan=new LibraryScan();
        var errors=new Dictionary<string,string>(FolderBindings.Comparer);
        void ProcessFile(string file)
        {
            if(!MediaNames.IsVideo(file))return;
            if(!FolderBindings.CanUse(file)){scan.Errors.Add("已跳过无法安全识别的路径。");return;}
            if(ignored.Contains(file)&&!scan.ExplicitFiles.Contains(file))return;
            // Only filter new folder discoveries. Explicit imports, bound folders and existing links win.
            bool autoDiscovery=!known.ContainsKey(file)&&!scan.ExplicitFiles.Contains(file)&&
               !bindings.Contains(Path.GetDirectoryName(file)??"");
            if(autoDiscovery&&MediaNames.IsNonEpisodeAsset(file))return;
            ct.ThrowIfCancellationRequested();
            try{
                var info=new FileInfo(file);
                long size=info.Length,stamp=info.LastWriteTimeUtc.Ticks;
                if(size==0){scan.Entries[file]=new(file,Error:"文件尚未写入完成",RetryRead:true);return;}
                var old=known.TryGetValue(file,out var prior)?prior.Entry:null;
                bool cached=old is {RetryName:false}&&!scan.ExplicitFiles.Contains(file)&&old.Size==size&&old.Stamp==stamp&&old.Fingerprint!="";
                if(allowCached&&cached&&prior.Problem==""&&!verify.Contains(file)){scan.Entries[file]=old!;return;}
                using var input=MediaContent.Read(file);
                if(input.Length!=size){scan.Entries[file]=new(file,Error:"文件仍在写入",RetryRead:true);return;}
                var hash=MediaContent.Sample(input,size);
                info.Refresh();
                if(input.Length!=size||info.LastWriteTimeUtc.Ticks!=stamp){
                    scan.Entries[file]=new(file,Error:"文件仍在写入",RetryRead:true);return;
                }
                // A restored cut can have the current cut's length and timestamp.
                // Retain the no-write fast path when the content also matches.
                if(cached&&old!.Fingerprint==hash){scan.Entries[file]=old;return;}
                // Reuse only the name, never a prior decision or content check.
                // Fresh evidence is required even for equal-size, equal-time edits.
                if(allowCached&&old is {RetryName:true,Parsed:not null}&&old.Path==file&&old.Stamp==stamp&&
                    old.Size==size&&old.Fingerprint==hash){
                    scan.Entries[file]=old with{RetryName=false};
                    return;
                }
                var entry=ReadName(file,size,stamp,hash,parse);
                // A full parse can still identify an asset after a fast-filter timeout.
                if(autoDiscovery&&entry.Parsed?.Kind is "菜单" or "OVA 菜单" or "CD")return;
                scan.Entries[file]=entry;
            }catch(Exception e)when(IoFailure(e)){
                var error=Explain(e,file);
                scan.Entries[file]=new(file,Error:error,RetryRead:error==BusyFile);
            }
            finally{heartbeat();}
        }
        try{
            if(!File.GetAttributes(path).HasFlag(FileAttributes.Directory)){
                // A saved directory can later be replaced by a video. Only a
                // user-selected file may override an intentional detach.
                if(!discovery)scan.ExplicitFiles.Add(path);
                ProcessFile(path);
                return scan;
            }
            scan.Roots.Add(path);
            var dirs=new Stack<string>();
            dirs.Push(path);
            while(dirs.TryPop(out var dir)){
                ct.ThrowIfCancellationRequested();
                heartbeat();
                try{
                    foreach(var item in new DirectoryInfo(dir).EnumerateFileSystemInfos()){
                        ct.ThrowIfCancellationRequested();
                        if((item.Attributes&(FileAttributes.ReparsePoint|FileAttributes.System))!=0)continue;
                        if(item is DirectoryInfo)dirs.Push(item.FullName);
                        else ProcessFile(item.FullName);
                    }
                }catch(Exception e)when(IoFailure(e)){errors[dir]=Explain(e,dir);}
            }
        }catch(Exception e)when(IoFailure(e)){errors[path]=Explain(e,path);}
        foreach(var kv in errors)scan.Errors.Add(kv.Key+" "+kv.Value);
        var rootKey=FolderBindings.Key(path);
        var problems=errors.Count==0?null:errors.ToDictionary(kv=>FolderBindings.Key(kv.Key),kv=>kv.Value,Paths);
        foreach(var file in known.Values.Select(x=>x.Entry.Path)){
            if(!Under(file,path)||scan.Entries.ContainsKey(file))continue;
            ct.ThrowIfCancellationRequested();
            string? problem=null;
            if(problems!=null&&!problems.TryGetValue(rootKey,out problem)){
                // Parents were enumerated first, so their errors take precedence.
                for(var dir=FolderBindings.Key(file);dir!=null&&!Paths.Equals(dir,rootKey);dir=Path.GetDirectoryName(dir))
                    if(problems.TryGetValue(dir,out var error))problem=error;
            }
            scan.Entries[file]=new(file,Error:problem??Missing);
        }
        return scan;
    }
    static void Fill(MediaFile f,ScanEntry scan,MediaChanges? changes=null,bool existing=false)
    {
        var previous=(f.Path,f.Size,f.ModifiedTicks,f.Fingerprint,f.Problem,f.Resolution);
        // Equivalent spellings must not invalidate a live queue or lose a long-path prefix.
        var path=existing?f.Path:scan.Path;
        var next=(path,scan.Size,scan.Stamp,scan.Fingerprint,"",
            scan.Parsed is {Resolution.Length:>0} p?p.Resolution:f.Resolution);
        if(previous==next)return;
        if(changes==null)(f.Path,f.Size,f.ModifiedTicks,f.Fingerprint,f.Problem,f.Resolution)=next;
        else changes.Set(previous,next,v=>(f.Path,f.Size,f.ModifiedTicks,f.Fingerprint,f.Problem,f.Resolution)=v);
    }
    static bool Covers(LibraryScan scan,string path)
    {
        var key=FolderBindings.Key(path);
        return scan.Entries.ContainsKey(path)||scan.Roots.Any(root=>Under(key,root));
    }

    // Fast path only for routine monitoring. A parsed entry, a changed path or a
    // difference in availability must always run through the full reconciliation.
    internal static bool Unchanged(LibraryState state,LibraryScan scan)
    {
        if(scan.ExplicitFiles.Count!=0 || scan.Roots.Any(root=>!state.Roots.Any(r=>SameFolder(root,r))) ||
           scan.Entries.Values.Any(entry=>entry.Parsed!=null))return false;
        int known=0;
        var claims=new MediaPathClaims(state);
        foreach(var season in state.Seasons)foreach(var episode in season.Episodes)foreach(var f in episode.Files){
            if(claims.Conflicted(f.Path)&&Covers(scan,f.Path)){
                if(f.Problem!=MediaPathClaims.Problem)return false;
                if(scan.Entries.ContainsKey(f.Path))known++;
                continue;
            }
            if(!scan.Entries.TryGetValue(f.Path,out var scanned))continue;
            if(!SameFolder(scanned.Path,f.Path) || scanned.Error!=f.Problem)return false;
            if(scanned.Error=="" && (scanned.Fingerprint!=f.Fingerprint || scanned.Size!=f.Size || scanned.Stamp!=f.ModifiedTicks))return false;
            known++;
        }
        return known==scan.Entries.Count;
    }

    static IEnumerable<(Episode Episode,DetachedVersion Version)> Detached(LibraryState state)
    {
        foreach(var s in state.Seasons)
            foreach(var e in s.Episodes)
                if(e.DetachedVersions!=null)
                    foreach(var version in e.DetachedVersions)
                        if(!version.File.ExcludedDuplicate)yield return (e,version);
    }

    // Folder discovery must never undo a deliberate detach. For explicit reimports
    // prefer the original path AND content. A moved cut must have a unique signature
    // across the detached versions, active library and incoming batch.
    static int Reattach(ILookup<string,(Episode Episode,DetachedVersion Version)> bySignature,LibraryScan scan,List<MediaFile> files,
        Dictionary<string,int> counts,HashSet<string> handled,HashSet<string> replaced,FolderBindings folders,
        MediaPathClaims claims,MediaChanges changes,Season? explicitTarget,OverwrittenCuts overwrites)
    {
        if(bySignature.Count==0)return 0;
        var detached=bySignature.SelectMany(g=>g);
        var manual=detached.Where(x=>x.Version.File.Overwritten==null);
        var priorPaths=manual.ToLookup(x=>FolderBindings.Key(x.Version.File.Path),Paths);
        var covered=detached.Where(x=>x.Version.File.Overwritten!=null)
            .ToLookup(x=>FolderBindings.Key(x.Version.File.Overwritten!.Path),Paths);
        if(covered.Count==0&&scan.ExplicitFiles.Count==0)return 0;
        var active=files.Select(f=>f.Fingerprint).ToHashSet();
        int restored=0;
        var returned=covered.Select(g=>g.Key).Where(path=>!claims.Reserved(path)&&!scan.ExplicitFiles.Contains(path));
        foreach(var path in scan.ExplicitFiles.Concat(returned)){
            if(handled.Contains(path)||!scan.Entries.TryGetValue(path,out var entry)||entry.Error!="")continue;
            var group=bySignature[entry.Fingerprint];
            var key=FolderBindings.Key(path);
            var matches=priorPaths[key].Concat(covered[key])
                .Where(x=>MediaContent.Of(x.Version.File).Matches(entry.Fingerprint,entry.Size)).Take(2).ToArray();
            if(matches.Length>1)
                throw new InvalidOperationException("同一路径的多个旧版本内容相同，归属冲突。请换一个路径手动导入并确认归属。");
            if(matches.Length==0&&!priorPaths.Contains(key)&&!covered.Contains(key)&&!replaced.Contains(path)&&
                !folders.For(Path.GetDirectoryName(path)??"").Conflict&&
                !active.Contains(entry.Fingerprint)&&counts.GetValueOrDefault(entry.Fingerprint)==1)
            {
                // Establish uniqueness before testing size. A contradictory
                // record must not make a second candidate look unambiguous.
                // A cut detached since the probe was an active original,
                // not a parked version selected for explicit reattachment.
                matches=group.Take(2).ToArray();
                if(matches.Length==1&&(matches[0].Version.File.Overwritten!=null||
                    !MediaContent.Of(matches[0].Version.File).Matches(entry.Fingerprint,entry.Size)||
                    scan.OriginalChecks?.ContainsKey(MediaContent.Of(matches[0].Version.File))==true||
                    explicitTarget!=null&&!explicitTarget.Episodes.Contains(matches[0].Episode)))
                    matches=[];
            }
            if(matches.Length!=1||claims.Conflicted(matches[0].Version.File.Path)){
                if(priorPaths.Contains(key)||covered.Contains(key)||group.Any(x=>x.Version.File.Overwritten==null))replaced.Add(path);
                continue;
            }
            var (episode,version)=matches[0];
            var origin=version.File.Overwritten;
            if(origin!=null&&(version.File.Path!=""||origin.Fingerprint!=entry.Fingerprint||entry.Fingerprint==""))
                throw new InvalidOperationException("旧版本的文件记录冲突，请核对后重新导入。");
            if(string.IsNullOrWhiteSpace(version.File.Id)||
                priorPaths[key].Concat(covered[key]).Count(x=>x.Version.File.Id==version.File.Id)>1)
                throw new InvalidOperationException("旧版本标识缺失或冲突，请先核对原记录。");
            if(episode.DetachedVersions==null||!changes.Remove(episode.DetachedVersions,version))continue;
            if(episode.DetachedVersions.Count==0)
                changes.Set(episode.DetachedVersions,null,v=>episode.DetachedVersions=v);
            Fill(version.File,entry,changes);
            changes.Set(version.File.Overwritten,null,p=>version.File.Overwritten=p);
            // A unique explicit path + content match restores this exact cut.
            // Keep any other cut parked and preserve the selected cut's status.
            bool shared=priorPaths[key].Count()>(origin==null?1:0);
            changes.Set(version.File.ConfirmedReplacementPath,shared&&!version.File.Pending?key:null,
                p=>version.File.ConfirmedReplacementPath=p);
            changes.Set(version.File.PendingReplacement,shared&&version.File.Pending?
                new ReplacementEvidence(key,entry.Fingerprint):null,p=>version.File.PendingReplacement=p);
            changes.Add(episode.Files,version.File);
            if(version.Preferred)overwrites.RestoreDefault(episode,version.File);
            handled.Add(path);
            restored++;
        }
        return restored;
    }

    // Older manual edits did not retain a release key. Keep one confirmed
    // example per season and directory, without reading the video or changing
    // its saved identity. Only an otherwise unmatched import needs this index.
    static Dictionary<string,Dictionary<Season,string>> LegacySamples(LibraryState state,LibraryScan scan,HashSet<string> handled)
    {
        var result=new Dictionary<string,Dictionary<Season,string>>(FolderBindings.Comparer);
        foreach(var season in state.Seasons){
            if(season.Number<=1||season.ImportSource!=null||IsFolderReview(season))continue;
            foreach(var ep in season.Episodes){
                if(ep.Kind!="正片")continue;
                foreach(var file in ep.Files){
                    if(file.Pending||file.Problem!=""||!Path.IsPathFullyQualified(file.Path)||
                        (scan.Entries.ContainsKey(file.Path)&&!handled.Contains(file.Path)))continue;
                    if(Path.GetDirectoryName(file.Path) is not {} folder)continue;
                    if(!result.TryGetValue(folder,out var examples))result[folder]=examples=[];
                    examples.TryAdd(season,file.Path);
                }
            }
        }
        return result;
    }

    public static string Apply(LibraryState state,LibraryScan scan)=>MediaChanges.Run(c=>Apply(state,scan,c).Report(state));

    // A surviving copy is another possible source, even if only one
    // matching path disappeared. Keep ambiguous samples for review.
    static Dictionary<string,MediaFile?> MissingCuts(List<MediaFile> files,MediaPathClaims claims)
    {
        var missing=new Dictionary<string,MediaFile?>();
        foreach(var file in files)
            if(file.Problem is Missing or "原视频版本已被替换"&&file.Fingerprint!=""&&!claims.Conflicted(file.Path))
                missing[file.Fingerprint]=file;
        if(missing.Count>0)foreach(var file in files)
            if(missing.TryGetValue(file.Fingerprint,out var candidate)&&candidate!=file)
                missing[file.Fingerprint]=null;
        return missing;
    }

    internal static ScanCounts Apply(LibraryState state,LibraryScan scan,MediaChanges changes,
        Season? explicitTarget=null,IReadOnlySet<string>? selected=null)
    {
        var claims=new MediaPathClaims(state);
        claims.RequireAvailable(scan.ExplicitFiles);
        foreach(string dir in scan.Roots)
            if(!state.Roots.Any(root=>SameFolder(root,dir)))changes.Add(state.Roots,dir);
        if(scan.ExplicitFiles.Count>0)
            foreach(string path in state.IgnoredPaths.Where(p=>scan.ExplicitFiles.Contains(FolderBindings.Key(p))&&
                scan.Entries.TryGetValue(FolderBindings.Key(p),out var item)&&item.Error=="").ToArray())
                changes.RestorePath(state.IgnoredPaths,path);
        var files=new List<MediaFile>();
        var ignored=claims.SkipDiscovery(scan);
        int conflicts=0;
        var handled=new HashSet<string>(FolderBindings.Comparer);
        var replaced=new HashSet<string>(FolderBindings.Comparer);
        HashSet<MediaFile>? verifiedMissing=null;
        var overwrites=new OverwrittenCuts();
        var folders=ScanBindings(state);
        Dictionary<string,HashSet<Season>>? mixed=null;
        Dictionary<string,DeferredName>? recovered=null;
        List<MediaFile>? contested=null;
        // Reconcile every known path before looking for moves. A file that
        // returned to its original location always wins over a new duplicate.
        Season? checkedOwner=null;
        DeferredName.References? references=null;
        HashSet<string>? keep=null;
        foreach(var owner in state.Seasons)foreach(var episode in owner.Episodes)foreach(var f in episode.Files){
            files.Add(f);
            // Record confirmed neighbours before applying this batch. A title in
            // some other folder is not evidence against a deliberate binding.
            if(state.FolderRules.Count!=0&&!f.Pending&&Path.GetDirectoryName(f.Path) is {} directory&&
                folders.For(directory).Rule is {} binding&&binding.SeasonId!=owner.Id){
                mixed??=new(FolderBindings.Comparer);
                if(!mixed.TryGetValue(directory,out var neighbours))mixed.Add(directory,neighbours=[]);
                neighbours.Add(owner);
            }
            if(f.Pending&&f.ContestedSlot!=null)(contested??=[]).Add(f);
            if(claims.Conflicted(f.Path)){
                if(!Covers(scan,f.Path))continue;
                changes.Set(f.Problem,MediaPathClaims.Problem,p=>f.Problem=p);
                conflicts++;
                continue;
            }
            if(f.Path==""||!scan.Entries.TryGetValue(f.Path,out var entry)){
                if(scan.OriginalChecks?.TryGetValue(MediaContent.Of(f),out var check)==true&&
                    check.FileId==f.Id&&check.Stamp==f.ModifiedTicks&&check.Before==f.Problem){
                    if(StaleLock(state,f,check.After))continue;
                    if(check.After==Missing)(verifiedMissing??=[]).Add(f);
                    changes.Set(f.Problem,check.After,p=>f.Problem=p);
                }
                continue;
            }
            if(StaleLock(state,f,entry.Error))continue;
            if(ignored.Contains(entry.Path)){
                // Observe the confirmed cut, but never silently attach another
                // version at this protected path, even if the old bytes return.
                if(claims.Confirmed(f.Path)){
                    if(entry.Error==""&&MediaContent.Of(f).Matches(entry.Fingerprint,entry.Size))Fill(f,entry,changes,existing:true);
                    else changes.Set(f.Problem,entry.Error!=""?entry.Error:"文件已变化，请重新导入",p=>f.Problem=p);
                }
                continue;
            }
            if(entry.Error!=""){changes.Set(f.Problem,entry.Error,p=>f.Problem=p);continue;}
            if(MediaContent.Of(f).Matches(entry.Fingerprint,entry.Size)){
                Fill(f,entry,changes,existing:true);handled.Add(entry.Path);
                if(explicitTarget!=null||entry.Parsed==null||!DeferredName.NeedsParse(f)||claims.Reserved(f.Path))continue;
                if(checkedOwner!=owner){
                    checkedOwner=owner;
                    references??=new(state);
                    keep=DeferredName.ProtectedFiles(references,owner);
                }
                if(DeferredName.Review(owner,episode,f,keep) is not {} retry)continue;
                if(entry.Parsed.Ambiguous)retry.Hold(entry.Parsed.Reason,changes);
                else if(entry.Parsed.Kind is "CD" or "菜单" or "OVA 菜单")retry.Hold("可能是附加内容，请确认归属。",changes);
                else (recovered??=new(FolderBindings.Comparer)).Add(entry.Path,retry);
            }else{
                replaced.Add(entry.Path);
                overwrites.Displace(f,entry.Path,changes);
            }
        }
        var missing=MissingCuts(files,claims);
        var parked=Detached(state).ToLookup(x=>x.Version.File.Fingerprint);
        // An archived copy can veto a move, never authorize one. Reattach
        // still gives an exact original path and content match precedence.
        foreach(var group in parked)
            if(group.Key!=""&&(group.Count()>1||missing.ContainsKey(group.Key)))missing[group.Key]=null;
        var directedCuts=missing.Count>0?explicitTarget?.Episodes.SelectMany(e=>e.Files).ToHashSet():null;
        var counts=scan.Entries.Values.Where(x=>x.Error==""&&!handled.Contains(x.Path)&&!ignored.Contains(x.Path))
            .GroupBy(x=>x.Fingerprint).ToDictionary(g=>g.Key,g=>g.Count());
        // A confirmed grouping changes the displayed season but not the title and
        // number in future releases. Keep both keys to detect any collisions.
        var seasons=new Dictionary<string,List<Season>>(StringComparer.Ordinal);
        var aliases=new Dictionary<string,List<Season>>(StringComparer.Ordinal);
        var translations=new Dictionary<string,List<Season>>(StringComparer.Ordinal);
        var originalKeys=new Dictionary<Season,string>();
        static void Index(Dictionary<string,List<Season>> index,string key,Season season){
            if(!index.TryGetValue(key,out var group))index.Add(key,group=[]);
            if(group.Count==0||group[^1]!=season)group.Add(season);
        }
        foreach(var season in state.Seasons){
            if(IsFolderReview(season)||DeferredName.LegacyOwner(season))continue;
            void Alias(string name){
                if(string.IsNullOrWhiteSpace(name)||name==season.Series)return;
                Index(aliases,Key(name,season.Number),season);
                // A different release group may use the translated title, still
                // with no season marker. This is only a review hint. A real
                // first season (including its own localized name) wins below.
                if(season.ImportSource is not { } old || old.Number==season.Number ||
                   !originalKeys.TryGetValue(season,out var original))return;
                var translated=Key(name,old.Number);
                if(translated!=original&&translated!=Key(season.Series,old.Number))
                    Index(translations,translated,season);
            }
            if(OriginalKey(season) is { } source){
                Index(seasons,source,season);
                originalKeys[season]=source;
            }
            if(!string.IsNullOrWhiteSpace(season.Series))Index(seasons,Key(season.Series,season.Number),season);
            Alias(season.Name);
            foreach(var alias in season.Aliases??[])Alias(alias);
        }
        var byId=state.FolderRules.Count==0&&contested==null?null:state.Seasons.ToDictionary(s=>s.Id);
        string? ReviewReason(string directory,bool named,ParsedName parsed,string key,Season? bound,FolderBinding? rule,bool conflict){
            if(parsed.Season==0)return parsed.Reason;
            if(conflict)return Season.FolderConflict;
            if(bound==null)return null;
            const string different="文件名与目录规则的季度不同，请确认归属";
            if(named&&rule?.FileSeason is {} source)
                return FolderBindings.MatchesSource(source,parsed)?null:different;
            if(named&&parsed.Season!=bound.Number)return different;
            if(parsed.Ambiguous||mixed?.GetValueOrDefault(directory) is not {} neighbours)return null;
            var names=seasons.GetValueOrDefault(key);
            var alternate=aliases.GetValueOrDefault(key);
            if(names?.Contains(bound)==true||alternate?.Contains(bound)==true)return null;
            return names?.Any(neighbours.Contains)==true||alternate?.Any(neighbours.Contains)==true
                ?"片名指向另一部已入库番剧，请确认归属":null;
        }
        Dictionary<string,Season>? reviewSeasons=null;
        Dictionary<string,Dictionary<Season,string>>? legacySamples=null;
        var legacyHints=new Dictionary<string,Dictionary<string,List<Season>>>(FolderBindings.Comparer);
        List<Season>? LegacyMatches(string folder,string key){
            legacySamples??=LegacySamples(state,scan,handled);
            if(!legacySamples.TryGetValue(folder,out var examples))return null;
            if(!legacyHints.TryGetValue(folder,out var hints)){
                legacyHints[folder]=hints=[];
                foreach(var (season,path) in examples){
                    ParsedName old;
                    try{old=scan.Entries.GetValueOrDefault(path)?.Parsed??MediaNames.Parse(path);}
                    catch(System.Text.RegularExpressions.RegexMatchTimeoutException){continue;}
                    if(old.Kind=="正片"&&!old.Ambiguous)Index(hints,Key(old.Title,old.Season),season);
                }
            }
            return hints.GetValueOrDefault(key);
        }
        int relinked=Reattach(parked,scan,files,counts,handled,replaced,folders,claims,changes,explicitTarget,overwrites);
        int added=0,issues=scan.Warnings.Count,skipped=0;
        // A recovered name must use the ordinary grouping rules, but the
        // file itself is already accounted for. Never use it to relink a cut.
        if(recovered!=null)handled.ExceptWith(recovered.Keys);
        List<DeferredName.Choice>? choices=null;
        Season? deferredOwner=null;
        List<Season>? proposed=null;
        foreach(var item in scan.Entries.Values.OrderBy(x=>x.Path,Paths)){
            if(item.Error!=""){if(!claims.Conflicted(item.Path))skipped++;continue;}
            if(ignored.Contains(item.Path)||handled.Contains(item.Path))continue;
            var reason=replaced.Contains(item.Path)?overwrites.Reason(item.Path):"";
            if(claims.Contested(item.Fingerprint))reason="路径冲突，请核对视频归属";
            if(item.RetryName){
                deferredOwner??=ReviewFolder(state,DeferredName.Owner,changes);
                var slot=FindEpisode(deferredOwner,"正片",0,changes,isolate:true);
                var waiting=DeferredName.Pending(item,reason,claims.Reserved(item.Path));
                Fill(waiting,item);
                changes.Add(slot.Files,waiting);
                added++;
                continue;
            }
            if(item.Parsed is not { } parsed)continue;
            var retry=recovered?.GetValueOrDefault(item.Path);
            var folder=Path.GetDirectoryName(item.Path)??"";
            var (rule,conflict)=folders.For(folder);
            var bound=rule==null?null:byId?.GetValueOrDefault(rule.SeasonId);
            string key=Key(parsed.Title,parsed.Season);
            var reviewReason=ReviewReason(folder,item.SeasonInName,parsed,key,bound,rule,conflict);
            bool directed=explicitTarget!=null&&selected?.Contains(FolderBindings.Key(item.Path))==true;
            if(retry!=null&&(reviewReason!=null||reason!=""||missing.ContainsKey(item.Fingerprint))){
                retry.Hold(reviewReason??(reason!=""?reason:"可能对应失联版本，请确认归属。"),changes);
                continue;
            }
            if(reviewReason==null&&missing.TryGetValue(item.Fingerprint,out var original)){
                // A legacy overwritten entry with no path cannot prove that
                // this copy is a rename. Only this very scan knows its origin.
                bool unknown=original is {Path:""}&&!overwrites.DisplacedNow(original);
                if(original!=null&&!unknown&&!string.IsNullOrWhiteSpace(original.Id)&&
                    (!directed||directedCuts?.Contains(original)==true)&&
                    counts.GetValueOrDefault(item.Fingerprint)==1&&reason==""&&
                    (original.Path==""||scan.Entries.ContainsKey(original.Path)||verifiedMissing?.Contains(original)==true)&&
                    MediaContent.Of(original).Matches(item.Fingerprint,item.Size)){
                    Fill(original,item,changes);relinked++;continue;
                }
                reason=unknown?"旧记录缺少原路径，请确认归属":"多个文件可能对应同一视频";
            }
            if(reason=="")reason=parsed.Reason;
            Season? dest=null;
            double number=parsed.Number;
            string origin=NumberSource.Name;
            if(directed){
                // Stage new files alone, never in an existing watched episode.
                // The explicit assignment owns numbering and merging.
                dest=explicitTarget;
            }else if(reviewReason!=null){
                reviewSeasons??=[];
                if(!reviewSeasons.TryGetValue(key,out dest)){
                    dest=ReviewFolder(state,new(parsed.Title,parsed.Season),changes);
                    reviewSeasons.Add(key,dest);
                }
                reason=reviewReason;
            }else if(rule!=null&&bound!=null){
                dest=bound;
                if(parsed.Kind=="正片"){number+=rule.Offset;origin=NumberSource.Folder;}
                if(reason=="未能确定番剧名")reason="";
            }
            if(dest==null){
                if(!seasons.TryGetValue(key,out var matches)&&!aliases.TryGetValue(key,out matches)){
                    if(translations.TryGetValue(key,out var hints)){
                        // Pending files need a storage owner, but never join a confirmed episode.
                        dest=hints[0];
                        if(reason=="")reason=hints.Count==1?"仅匹配到译名或别名，请确认季度":"多个季度使用这个译名或别名，请确认归属";
                    }else if(!parsed.Ambiguous&&parsed.Kind=="正片"&&LegacyMatches(folder,key) is {} legacy){
                        dest=legacy[0];
                        if(reason=="")reason=legacy.Count==1?"与同目录旧档案的片名相同，请确认季度":"同目录有多个同名旧档案，请确认季度";
                    }else{
                        // A proposed recovery alone must not leave an empty season.
                        dest=NewSeason(state,parsed.Title,parsed.Season,retry==null?changes:null);
                        if(retry!=null)(proposed??=[]).Add(dest);
                        seasons.Add(key,[dest]);
                    }
                }else{
                    dest=matches[0];
                    if(matches.Count>1)reason="有同名季度，请确认归属";
                    else if(reason==""&&originalKeys.TryGetValue(dest,out var source)&&key!=source)
                        reason="仅匹配到调整后的季度，请确认归属";
                }
            }
            if(number<0||!double.IsFinite(number)){number=parsed.Number;origin=NumberSource.Name;reason="目录规则与集号冲突";}
            if(retry!=null){
                if(reason!="")retry.Hold(reason,changes);
                else (choices??=[]).Add(new(retry,dest,Key(dest.Series,dest.Number),new(retry.File,number,parsed.Kind,origin)));
                continue;
            }
            var ep=FindEpisode(dest,parsed.Kind,number,changes,directed||reason!="");
            var file=new MediaFile{Pending=directed||reason!="",Reason=reason,NumberOrigin=origin};
            Fill(file,item);
            if(file.Pending&&scan.ExplicitFiles.Contains(item.Path)&&replaced.Contains(item.Path)&&claims.Reserved(item.Path))
                file.PendingReplacement=new(FolderBindings.Key(item.Path),item.Fingerprint);
            changes.Add(ep.Files,file);
            added++;
        }
        if(choices!=null)relinked+=DeferredName.Assign(state,choices,contested,byId,changes);
        if(proposed!=null)foreach(var season in proposed)
            if(season.Episodes.Count!=0)changes.Add(state.Seasons,season);
        overwrites.Finish(state,changes);
        return new(added,relinked,skipped,issues,conflicts);
    }

    internal readonly record struct ScanCounts(int Added,int Relinked,int Skipped,int Issues,int PathConflicts=0)
    {
        internal string Report(LibraryState state)
        {
            int pending=Files(state).Count(f=>f.Pending);
            return $"新增 {Added} 个视频"+(Relinked>0?$"，重新关联 {Relinked} 个":"")
                +(pending>0?$"，{pending} 个待确认":"")+(Skipped>0?$"，{Skipped} 个暂不可用":"")
                +(Issues>0?$"，{Issues} 处路径暂不可读":"")
                +(PathConflicts>0?$"。{PathConflicts} 处{MediaPathClaims.Hint}":"");
        }
    }

    internal static FolderBindings ScanBindings(LibraryState state)=>new(state.FolderRules,
        state.FolderRules.Count==0?null:state.Seasons.Where(IsFolderReview).Select(s=>s.Id).ToHashSet());

    internal static bool IsFolderReview(Season s)=>s.IsReviewOwner;
    internal static string ReviewTitle(Season s)=>s.ReviewOrigin?.Series??s.Series;

    // Pending versions still need a persistent owner. Never put them into a
    // candidate season or carry over an offset, a watched flag or progress.
    static Season ReviewFolder(LibraryState state,SeasonSource source,MediaChanges changes)
    {
        foreach(var candidate in state.Seasons)
            if(candidate.ReviewOrigin is {} origin&&origin.Number==source.Number&&
                Paths.Equals(origin.Series,source.Series))return candidate;
        var review=NewSeason(state,Season.ReviewPrefix+source.Series,source.Number,changes);
        review.FolderReviewSource=source;
        return review;
    }

    static Season NewSeason(LibraryState state,string title,int season,MediaChanges? changes)
    {
        var dest=new Season{Series=title,Name=title,Number=season};
        changes?.Add(state.Seasons,dest);
        return dest;
    }
    static Episode FindEpisode(Season season,string kind,double number,MediaChanges changes,bool isolate=false)
    {
        if(!isolate && season.Episodes.FirstOrDefault(e=>e.Kind==kind&&e.Number==number&&
           EpisodeAssignment.AcceptsVersions(e)) is { } ep)return ep;
        var added=new Episode{Kind=kind,Number=number};
        changes.Add(season.Episodes,added);
        return added;
    }

    public static Episode Reassign(LibraryState state,MediaFile file,string series,int seasonNumber,double number,
        string kind,bool rememberFolder=false,Season? target=null)=>
        MediaChanges.Run(c=>{
            var source=state.Seasons.FirstOrDefault(s=>s.Episodes.Any(e=>e.Files.Contains(file)));
            var review=source is {IsReviewOwner:true}?source:null;
            var dest=Destination(state,series,seasonNumber,c,target);
            if(rememberFolder)Remember(state,file,source,dest,number,kind,c);
            var ep=EpisodeAssignment.Apply(state,dest,[new(file,number,kind)],c)[file];
            if(review!=null)SeasonRetention.RemoveEmpty(state,review,dest,c);
            return ep;
        });

    internal static void RequireDestination(Season target)
    {
        if(IsFolderReview(target))throw new ArgumentException("待确认档案不能作为归属目标，请填写真实的系列名和季度。");
    }

    // Preview and commit share resolution. A real season with this title wins
    // even when a pending owner happens to have the exact same display name.
    internal static Season? Destination(LibraryState state,string series,int seasonNumber)
    {
        series=series.Trim();
        if(series==""||seasonNumber<0)throw new ArgumentException("请填写番剧名称和季度。");
        return Targets(state,series,seasonNumber) switch {
            [] when state.Seasons.Any(s=>IsFolderReview(s)&&MatchesTitle(s,series,seasonNumber))=>
                throw new ArgumentException("待确认档案不能作为归属目标，请填写真实的系列名和季度。"),
            []=>null,
            [var only]=>only,
            _=>throw new ArgumentException("有多个匹配的季度，请先指定目标季度。")
        };
    }

    internal static Season Destination(LibraryState state,string series,int seasonNumber,MediaChanges changes,Season? target=null)
    {
        if(target==null)return Destination(state,series,seasonNumber)??NewSeason(state,series.Trim(),seasonNumber,changes);
        if(string.IsNullOrWhiteSpace(series)||seasonNumber<0)throw new ArgumentException("请填写番剧名称和季度。");
        if(!state.Seasons.Contains(target))throw new ArgumentException("目标季度不在当前番剧库中。");
        RequireDestination(target);
        return target;
    }

    internal static void Remember(LibraryState state,MediaFile file,Season? source,Season dest,double number,string kind,MediaChanges changes,ParseName? parse=null)
    {
        RequireDestination(dest);
        if(Path.GetDirectoryName(file.Path) is not {Length:>0} folder)return;
        SeasonSource? mapping=null;
        double offset=0;
        try{
            parse??=MediaNames.Parse;
            var parsed=parse(file.Path,out bool explicitSeason);
            if(kind=="正片")offset=number-parsed.Number;
            // A renamed file can lose its season token. Preserve an explicit
            // cross-season mapping only for that original series and season.
            if(explicitSeason&&parsed.Season!=dest.Number)mapping=new(parsed.Title,parsed.Season);
            else if(!explicitSeason&&!file.Pending&&file.NumberOrigin==NumberSource.Name&&
                source is {IsReviewOwner:false}&&source.Number!=dest.Number)
                mapping=new(source.Series,source.Number);
        }catch(System.Text.RegularExpressions.RegexMatchTimeoutException){
            if(state.FolderRules.Any(r=>SameFolder(r.Folder,folder)))
                throw new InvalidOperationException("文件名识别超时，原目录规则已保留。请重试，或取消勾选“记住此目录”后再调整。");
        }
        Unbind(state,folder,changes);
        changes.Add(state.FolderRules,new FolderBinding(Canonical(folder),dest.Id,offset){
            FileSeason=mapping
        });
    }

    public static void Unbind(LibraryState state,string folder)=>MediaChanges.Run(c=>Unbind(state,folder,c));

    internal static void Unbind(LibraryState state,string folder,MediaChanges changes)
    {
        changes.RemoveWhere(state.FolderRules,r=>SameFolder(r.Folder,folder));
    }

    public static void Detach(LibraryState state,MediaFile file)=>MediaChanges.Run(c=>Detach(state,file,c));

    internal static void Detach(LibraryState state,MediaFile file,MediaChanges changes)
    {
        OverwrittenCuts.RequireArchivable(file);
        if(MediaPathClaims.DetachDuplicate(state,file,changes))return;
        foreach(var e in state.Seasons.SelectMany(s=>s.Episodes)){
            if(!changes.Remove(e.Files,file))continue;
            changes.Set(file.ConfirmedReplacementPath,null,p=>file.ConfirmedReplacementPath=p);
            changes.Set(file.PendingReplacement,null,p=>file.PendingReplacement=p);
            if(file.Path!="")changes.Ignore(state.IgnoredPaths,file.Path);
            OverwrittenCuts.ArchiveUnlinked(e,file,changes);
            return;
        }
    }

    static string Remap(string original,string root,string dest)
    {
        var key=FolderBindings.Key(original);
        root=FolderBindings.Key(root);
        if(Under(key,root))return Paths.Equals(key,root)?dest:Canonical(Path.Combine(dest,Path.GetRelativePath(root,key)));
        return SameFolder(key,dest)?dest:original;
    }

    static (string Root,string Dest,Dictionary<string,string> Map,List<FolderBinding> Rules) RootPlan(
        LibraryState state,string oldRoot,string newRoot)
    {
        if(!FolderBindings.CanUse(oldRoot)||!FolderBindings.CanUse(newRoot))
            throw new ArgumentException("请选择完整的文件夹路径。");
        oldRoot=Canonical(oldRoot);newRoot=Canonical(newRoot);
        if(SameFolder(oldRoot,newRoot))throw new ArgumentException("请选择不同的目标文件夹。");
        // A literal extended child (for example a directory ending in a dot)
        // cannot safely be projected into the ordinary destination namespace.
        var recorded=state.Roots.Concat(state.IgnoredPaths).Concat(state.FolderRules.Select(r=>r.Folder))
            .Concat(Files(state).Select(f=>f.Path))
            .Concat(Detached(state).SelectMany(x=>new[]{x.Version.File.Path,x.Version.File.Overwritten?.Path??""}));
        if(recorded.Any(p=>FolderBindings.UnsafeUnder(p,oldRoot)||FolderBindings.UnsafeUnder(p,newRoot)))
            throw new InvalidOperationException("源目录或目标目录含有无法安全迁移的特殊路径，请先核对相关文件。");
        var rules=FolderBindings.Project(state.FolderRules,p=>Remap(p,oldRoot,newRoot),p=>!string.IsNullOrEmpty(p)&&Under(p,newRoot));
        var paths=MediaPathClaims.ValidateMove(state,p=>Under(p,oldRoot),p=>Remap(p,oldRoot,newRoot));
        OverwrittenCuts.ValidateMove(Detached(state).Select(v=>v.Version.File),paths.Concat(state.IgnoredPaths),
            p=>Remap(p,oldRoot,newRoot));
        var changes=paths.Where(p=>Under(p,oldRoot)).ToDictionary(p=>p,p=>Remap(p,oldRoot,newRoot),FolderBindings.Comparer);
        return (oldRoot,newRoot,changes,rules);
    }
    public static string PreviewRoot(LibraryState state,string oldRoot,string newRoot)
    {
        var plan=RootPlan(state,oldRoot,newRoot);
        return $"将重映射 {plan.Map.Count} 个视频，原文件保持不变。\n{plan.Root}\n→ {plan.Dest}\n"+
            string.Join("\n",plan.Map.Take(3).Select(x=>Path.GetFileName(x.Key)+" → "+x.Value));
    }
    public static void MoveRoot(LibraryState state,string oldRoot,string newRoot)=>
        MediaChanges.Run(c=>MoveRoot(state,oldRoot,newRoot,c));

    internal static void MoveRoot(LibraryState state,string oldRoot,string newRoot,MediaChanges changes)
    {
        var (root,dest,map,rules)=RootPlan(state,oldRoot,newRoot);
        string Update(string p)=>Remap(p,root,dest);
        foreach(var f in Files(state)){
            if(map.TryGetValue(FolderBindings.Key(f.Path),out var target)){
                if(f.ConfirmedReplacementPath is {} path&&SameFolder(path,f.Path))
                    changes.Set(f.ConfirmedReplacementPath,target,p=>f.ConfirmedReplacementPath=p);
                changes.Set((f.Path,f.ModifiedTicks,f.Problem),(target,0L,"待重新扫描"),v=>(f.Path,f.ModifiedTicks,f.Problem)=v);
            }
        }
        foreach(var (_,version) in Detached(state)){
            if(version.File.Overwritten is {} origin)
                changes.Set(origin,origin with{Path=Update(origin.Path)},p=>version.File.Overwritten=p);
            changes.Set(version.File.Path,Update(version.File.Path),path=>version.File.Path=path);
        }
        changes.Set(state.Roots,state.Roots.Select(Update).Distinct(FolderBindings.Comparer).ToList(),v=>state.Roots=v);
        changes.Set(state.FolderRules,rules,v=>state.FolderRules=v);
        changes.Set(state.IgnoredPaths,state.IgnoredPaths.Select(Update).ToHashSet(FolderBindings.Comparer),v=>state.IgnoredPaths=v);
    }
}
