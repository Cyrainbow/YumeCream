using System.IO;
using System.Security.Cryptography;

namespace AnimeDesk;

public sealed record FolderBinding(string Folder,string SeasonId,double Offset);
public partial class LibraryState
{
    public List<FolderBinding> FolderRules { get;set; }=[];
    public HashSet<string> IgnoredPaths { get;set; }=[];
}

public sealed class LibraryScan
{
    internal readonly Dictionary<string,ScanEntry> Entries=new(StringComparer.OrdinalIgnoreCase);
    internal readonly HashSet<string> Roots=new(StringComparer.OrdinalIgnoreCase);
    internal readonly HashSet<string> ExplicitFiles=new(StringComparer.OrdinalIgnoreCase);
    internal readonly List<string> Errors=[];
    public int Count=>Entries.Values.Count(x=>x.Error=="");
    public IReadOnlyList<string> Warnings=>Errors;
}
internal sealed record ScanEntry(string Path,long Size=0,long Stamp=0,string Fingerprint="",string Error="",ParsedName? Parsed=null);

public static partial class LibraryScanner
{
    static readonly StringComparer Paths=StringComparer.OrdinalIgnoreCase;
    static string Canonical(string path)=>Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    static bool Under(string path,string root)=>Paths.Equals(path,root) || path.StartsWith(
        Path.EndsInDirectorySeparator(root)?root:root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    static bool IoFailure(Exception e)=>e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
    static string Explain(Exception e,string path)
    {
        if(e is UnauthorizedAccessException)return "无访问权限";
        if(e is DriveNotFoundException || (e.HResult&0xffff) is 21 or 53 or 64 or 67 or 121 or 1231)
            return "存储设备或共享目录未连接";
        if(e is FileNotFoundException or DirectoryNotFoundException)
            return Directory.Exists(Path.GetPathRoot(path))?"本地视频文件不存在":"存储设备或共享目录未连接";
        if((e.HResult&0xffff) is 32 or 33)return "文件正在写入或占用中";
        return "暂时无法读取文件";
    }
    static IEnumerable<MediaFile> Files(LibraryState state)=>state.Seasons.SelectMany(s=>s.Episodes).SelectMany(e=>e.Files);
    static string Key(string series,int no)=>series.Normalize().Trim().ToUpperInvariant()+"\n"+no;
    static bool MatchesKey(Season s,string series,int no)=>s.Number==no && (Key(s.Series,no)==Key(series,no)||
        Key(s.Name,no)==Key(series,no)||s.Aliases.Any(a=>Key(a,no)==Key(series,no)));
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
            ||season.Aliases.Any(a=>SearchIndex.Contains(a,q))||season.Tags.Any(t=>SearchIndex.Contains(t,q))
            ||season.Collections.Any(c=>SearchIndex.Contains(c,q))||season.Genres.Any(g=>SearchIndex.Contains(g,q));
    }

    // The first frame may appear before a full library refresh has completed.
    // Verify only the saved cut, including an equal-size replacement, off the UI thread.
    internal static async Task<bool> CanResumeAsync(MediaFile file)
    {
        var path=file.Path;
        var size=file.Size;
        var signature=file.Fingerprint;
        if(file.Pending||file.Problem!=""||!Path.IsPathFullyQualified(path))return false;
        try{
            return await Task.Run(()=>{
                try{
                    using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
                    var length=stream.Length;
                    return length>0 && (size==0||size==length) &&
                           (signature=="" || Sample(stream,length)==signature);
                }catch(Exception ex)when(IoFailure(ex)){return false;}
            }).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }catch(TimeoutException){return false;}
    }

    // Files imported individually have no watched directory. Probe only their
    // saved paths, never the rest of the folder. A rescan is required before
    // using a replacement at the same path with the original viewing history.
    public static async Task<int> RefreshFilesAsync(LibraryState state,CancellationToken cancellationToken=default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var targets=Files(state).Where(f=>Path.IsPathFullyQualified(f.Path)&&
                (state.Prefs.WatchFolders?!state.Roots.Any(r=>Under(f.Path,r)):!f.Path.StartsWith(@"\\",StringComparison.Ordinal)))
            .Select(f=>(File:f,Entry:new ScanEntry(f.Path,f.Size,f.ModifiedTicks,f.Fingerprint,f.Problem))).ToArray();
        if(targets.Length==0)return 0;
        var results=new string?[targets.Length];
        var groups=Enumerable.Range(0,targets.Length).GroupBy(i=>Path.GetPathRoot(targets[i].Entry.Path),Paths);
        await Parallel.ForEachAsync(groups,new ParallelOptions{MaxDegreeOfParallelism=3,CancellationToken=cancellationToken},async (drive,ct)=>{
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
            var token=stop.Token;
            long updated=Environment.TickCount64;
            var work=Task.Run(()=>{
                foreach(var i in drive){
                    if(token.IsCancellationRequested)break;
                    var entry=targets[i].Entry;
                    string problem;
                    try{
                        var info=new FileInfo(entry.Path);
                        if(info.Length==0)problem="文件尚未写入完成";
                        else if(entry.Size>0&&entry.Size!=info.Length)problem="文件已变化，请重新导入";
                        else if(entry.Fingerprint!=""&&entry.Stamp!=info.LastWriteTimeUtc.Ticks){
                            using var stream=new FileStream(entry.Path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
                            problem=Sample(stream,info.Length)==entry.Fingerprint?"":"文件已变化，请重新导入";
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
        int changed=0;
        for(int i=0;i<targets.Length;i++){
            var (file,entry)=targets[i];
            if(file.Path!=entry.Path||file.ModifiedTicks!=entry.Stamp||file.Fingerprint!=entry.Fingerprint||file.Problem!=entry.Error)continue;
            var problem=results[i]??"存储设备响应超时";
            if(file.Problem!=problem){file.Problem=problem;changed++;}
        }
        return changed;
    }

    // Capture only immutable scan inputs on the caller's thread. Do not hold on
    // to live objects while waiting for a network share or an external drive.
    public static async Task<LibraryScan> ScanAsync(LibraryState state,string[] paths,CancellationToken cancellationToken=default)
    {
        var known=Files(state).Where(f=>!string.IsNullOrWhiteSpace(f.Path)).GroupBy(f=>f.Path,Paths)
            .ToDictionary(g=>g.Key,g=>new ScanEntry(g.Key,g.First().Size,g.First().ModifiedTicks,g.First().Fingerprint),Paths);
        var ignored=new HashSet<string>(state.IgnoredPaths,Paths);
        var bindings=state.FolderRules.Select(r=>r.Folder).ToHashSet(Paths);
        var targets=paths.Where(p=>!string.IsNullOrWhiteSpace(p)).Distinct(Paths).ToArray();
        var result=new LibraryScan();
        await Parallel.ForEachAsync(targets,new ParallelOptions{MaxDegreeOfParallelism=3,CancellationToken=cancellationToken},async (path,ct)=>{
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
            var localStop=stop.Token;
            long updated=Environment.TickCount64;
            var work=Task.Run(()=>ScanRoot(Canonical(path),known,ignored,bindings,localStop,()=>Interlocked.Exchange(ref updated,Environment.TickCount64)),ct);
            while(!work.IsCompleted){
                await Task.WhenAny(work,Task.Delay(500,ct)).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if(!work.IsCompleted && Environment.TickCount64-Interlocked.Read(ref updated)>12000){
                    stop.Cancel();
                    lock(result){
                        result.Errors.Add(path+" 响应超时");
                        foreach(var p in known.Keys.Where(x=>Under(x,path)))result.Entries.TryAdd(p,new(p,Error:"存储设备响应超时"));
                    }
                    return;
                }
            }
            try{
                var scan=await work.ConfigureAwait(false);
                lock(result){
                    result.Roots.UnionWith(scan.Roots);result.ExplicitFiles.UnionWith(scan.ExplicitFiles);
                    result.Errors.AddRange(scan.Errors);
                    foreach(var kv in scan.Entries)
                        if(kv.Value.Error==""||!result.Entries.ContainsKey(kv.Key))result.Entries[kv.Key]=kv.Value;
                }
            }catch(Exception e)when(IoFailure(e)){lock(result)result.Errors.Add(path+" 暂时无法读取");}
        }).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }
    static LibraryScan ScanRoot(string path,Dictionary<string,ScanEntry> known,HashSet<string> ignored,HashSet<string> bindings,CancellationToken ct,Action heartbeat)
    {
        var scan=new LibraryScan();
        var errors=new Dictionary<string,string>(Paths);
        void ProcessFile(string file)
        {
            if(!MediaNames.IsVideo(file))return;
            if(ignored.Contains(file)&&!scan.ExplicitFiles.Contains(file))return;
            // Only filter new folder discoveries. Explicit imports, bound folders and existing links win.
            bool autoDiscovery=!known.ContainsKey(file)&&!scan.ExplicitFiles.Contains(file)&&
               !bindings.Contains(Path.GetDirectoryName(file)??"");
            if(autoDiscovery&&MediaNames.IsNonEpisodeAsset(file))return;
            ct.ThrowIfCancellationRequested();
            try{
                var info=new FileInfo(file);
                long size=info.Length,stamp=info.LastWriteTimeUtc.Ticks;
                if(size==0){scan.Entries[file]=new(file,Error:"文件尚未写入完成");return;}
                if(known.TryGetValue(file,out var old)&&old.Size==size&&old.Stamp==stamp&&old.Fingerprint!=""){
                    scan.Entries[file]=old; return;
                }
                using var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,65536,FileOptions.RandomAccess);
                var hash=Sample(input,size);
                info.Refresh();
                if(input.Length!=size||info.LastWriteTimeUtc.Ticks!=stamp){
                    scan.Entries[file]=new(file,Error:"文件仍在写入");return;
                }
                ParsedName parsed;
                try{parsed=MediaNames.Parse(file);}
                catch(System.Text.RegularExpressions.RegexMatchTimeoutException){parsed=new(Path.GetFileNameWithoutExtension(file),1,1,"正片","","名称复杂，请确认");}
                // A full parse can still identify an asset after a fast-filter timeout.
                if(autoDiscovery&&parsed.Kind is "菜单" or "OVA 菜单" or "CD")return;
                scan.Entries[file]=new(file,size,stamp,hash,"",parsed);
            }catch(Exception e)when(IoFailure(e)){scan.Entries[file]=new(file,Error:Explain(e,file));}
            finally{heartbeat();}
        }
        try{
            if(!File.GetAttributes(path).HasFlag(FileAttributes.Directory)){
                scan.ExplicitFiles.Add(path);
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
        foreach(var file in known.Keys){
            if(!Under(file,path)||scan.Entries.ContainsKey(file))continue;
            ct.ThrowIfCancellationRequested();
            var problem=errors.FirstOrDefault(kv=>Under(file,kv.Key)).Value;
            scan.Entries[file]=new(file,Error:problem??"本地视频文件不存在");
        }
        return scan;
    }
    static string Sample(Stream input,long size)
    {
        // Read at most 192 KiB from each new video. A sampled signature alone
        // never resolves a one-to-many conflict.
        const int chunk=65536;
        var bytes=new byte[(int)Math.Min(size,chunk*3)];
        if(size<=bytes.Length)input.ReadExactly(bytes);
        else{
            input.ReadExactly(bytes,0,chunk);
            input.Position=size/2-chunk/2;input.ReadExactly(bytes,chunk,chunk);
            input.Position=size-chunk;input.ReadExactly(bytes,chunk*2,chunk);
        }
        return size+"-"+Convert.ToHexString(SHA256.HashData(bytes));
    }
    static void Fill(MediaFile f,ScanEntry scan)
    {
        f.Path=scan.Path;f.Size=scan.Size;f.ModifiedTicks=scan.Stamp;f.Fingerprint=scan.Fingerprint;
        f.Problem="";
        if(scan.Parsed is {Resolution.Length:>0} p)f.Resolution=p.Resolution;
    }
    // Fast path only for routine monitoring. A parsed entry, a changed path or a
    // difference in availability must always run through the full reconciliation.
    internal static bool Unchanged(LibraryState state,LibraryScan scan)
    {
        if(scan.ExplicitFiles.Count!=0 || scan.Roots.Any(root=>!state.Roots.Contains(root,Paths)) ||
           scan.Entries.Values.Any(entry=>entry.Parsed!=null))return false;
        int known=0;
        foreach(var season in state.Seasons)foreach(var episode in season.Episodes)foreach(var f in episode.Files){
            if(!scan.Entries.TryGetValue(f.Path,out var scanned))continue;
            if(scanned.Path!=f.Path || scanned.Error!=f.Problem)return false;
            if(scanned.Error=="" && (scanned.Fingerprint!=f.Fingerprint || scanned.Size!=f.Size || scanned.Stamp!=f.ModifiedTicks))return false;
            known++;
        }
        return known==scan.Entries.Count;
    }

    public static string Apply(LibraryState state,LibraryScan scan)
    {
        foreach(string dir in scan.Roots)
            if(!state.Roots.Contains(dir,Paths))state.Roots.Add(dir);
        state.IgnoredPaths.RemoveWhere(p=>scan.ExplicitFiles.Contains(p));
        var files=Files(state).ToList();
        var ignored=new HashSet<string>(state.IgnoredPaths,Paths);
        var handled=new HashSet<string>(Paths);
        var replaced=new HashSet<string>(Paths);
        // Reconcile every known path before looking for moves. A file that
        // returned to its original location always wins over a new duplicate.
        foreach(var f in files){
            if(f.Path==""||!scan.Entries.TryGetValue(f.Path,out var entry)||ignored.Contains(f.Path))continue;
            if(entry.Error!=""){f.Problem=entry.Error;continue;}
            if(f.Fingerprint==""||entry.Fingerprint==f.Fingerprint){
                Fill(f,entry);handled.Add(entry.Path);
            }else{
                replaced.Add(f.Path);
                f.Path="";f.Problem="原视频版本已被替换";
            }
        }
        var missing=files.Where(f=>(f.Problem is "本地视频文件不存在" or "原视频版本已被替换") && f.Fingerprint!="")
            .GroupBy(f=>f.Fingerprint).ToDictionary(g=>g.Key,g=>g.ToList());
        var counts=scan.Entries.Values.Where(x=>x.Error==""&&!handled.Contains(x.Path)&&!ignored.Contains(x.Path))
            .GroupBy(x=>x.Fingerprint).ToDictionary(g=>g.Key,g=>g.Count());
        // Index display names and aliases once per scan. A canonical series name
        // still takes precedence, and ambiguous aliases still require confirmation.
        var seasons=new Dictionary<string,List<Season>>(StringComparer.Ordinal);
        var aliases=new Dictionary<string,List<Season>>(StringComparer.Ordinal);
        static void Index(Dictionary<string,List<Season>> index,string name,Season season){
            if(string.IsNullOrWhiteSpace(name))return;
            var key=Key(name,season.Number);
            if(!index.TryGetValue(key,out var group))index.Add(key,group=[]);
            if(group.Count==0||group[^1]!=season)group.Add(season);
        }
        foreach(var season in state.Seasons){
            Index(seasons,season.Series,season);
            if(season.Name!=season.Series)Index(aliases,season.Name,season);
            foreach(var alias in season.Aliases??[])Index(aliases,alias,season);
        }
        var byId=state.FolderRules.Count==0?null:state.Seasons.ToDictionary(s=>s.Id);
        var folders=state.FolderRules.GroupBy(r=>r.Folder,Paths).ToDictionary(g=>g.Key,g=>g.Last(),Paths);
        int added=0,relinked=0,issues=scan.Warnings.Count,skipped=0;
        foreach(var item in scan.Entries.Values.OrderBy(x=>x.Path,Paths)){
            if(item.Error!=""){skipped++;continue;}
            if(ignored.Contains(item.Path)||handled.Contains(item.Path))continue;
            var reason=replaced.Contains(item.Path)?"原路径内容有变化，请确认新版本":"";
            if(item.Parsed is not { } parsed)continue;
            if(missing.TryGetValue(item.Fingerprint,out var candidates)){
                if(candidates.Count==1&&counts.GetValueOrDefault(item.Fingerprint)==1&&reason==""){
                    Fill(candidates[0],item);relinked++;continue;
                }
                reason="多个文件可能对应同一视频";
            }
            if(reason=="")reason=parsed.Reason;
            Season? dest=null;
            double number=parsed.Number;
            if(folders.TryGetValue(Path.GetDirectoryName(item.Path)??"",out var rule)){
                dest=byId?.GetValueOrDefault(rule.SeasonId);
                if(dest!=null&&parsed.Kind=="正片")number+=rule.Offset;
                if(dest!=null&&reason=="未能确定番剧名")reason="";
            }
            string key=Key(parsed.Title,parsed.Season);
            if(dest==null){
                if(!seasons.TryGetValue(key,out var matches)&&!aliases.TryGetValue(key,out matches)){
                    dest=NewSeason(state,parsed.Title,parsed.Season);
                    seasons.Add(key,[dest]);
                }else{
                    dest=matches[0];
                    if(matches.Count>1)reason="有同名季度，请确认归属";
                }
            }
            if(number<0){number=parsed.Number;reason="目录规则与集号冲突";}
            var ep=FindEpisode(dest,parsed.Kind,number,reason!="");
            var file=new MediaFile{Pending=reason!="",Reason=reason};
            Fill(file,item);
            ep.Files.Add(file);
            added++;
        }
        int pending=Files(state).Count(f=>f.Pending);
        return $"新增 {added} 个视频"+(relinked>0?$"，重新关联 {relinked} 个":"")
            +(pending>0?$"，{pending} 个待确认":"")+(skipped>0?$"，{skipped} 个暂不可用":"")
            +(issues>0?$"，{issues} 处路径暂不可读":"");
    }

    static Season NewSeason(LibraryState state,string title,int season)
    {
        var dest=new Season{Series=title,Name=title,Number=season};
        state.Seasons.Add(dest);
        return dest;
    }
    static Episode FindEpisode(Season season,string kind,double number,bool isolate=false)
    {
        if(!isolate && season.Episodes.FirstOrDefault(e=>e.Kind==kind&&e.Number==number&&
           (e.Files.Count==0||e.Files.Any(f=>!f.Pending))) is { } ep)return ep;
        var added=new Episode{Kind=kind,Number=number};
        season.Episodes.Add(added);
        return added;
    }

    public static Episode Reassign(LibraryState state,MediaFile file,string series,int seasonNumber,double number,string kind,bool rememberFolder=false,Season? target=null)
    {
        series=series.Trim();
        if(series==""||seasonNumber<0||!double.IsFinite(number)||number<0)throw new ArgumentException("请填写番剧名称、季度和集号。");
        if(target!=null&&!state.Seasons.Contains(target))throw new ArgumentException("目标季度不在当前番剧库中。");
        var dest=target??state.Seasons.FirstOrDefault(s=>MatchesKey(s,series,seasonNumber))??NewSeason(state,series,seasonNumber);
        var current=state.Seasons.SelectMany(s=>s.Episodes.Select(e=>(s,e))).FirstOrDefault(pair=>pair.e.Files.Contains(file));
        if(current.e!=null){
            current.e.Files.Remove(file);
            if(current.e.PreferredFileId==file.Id)current.e.PreferredFileId="";
        }
        file.Pending=false;file.Reason="";
        var ep=FindEpisode(dest,kind,number);
        ep.Files.Add(file);
        if(current.e!=null && ep!=current.e && current.e.Files.Count==0){
            ep.Watched|=current.e.Watched;
            if(current.e.Name==""||current.s.BangumiId==0)current.s.Episodes.Remove(current.e);
        }
        foreach(var session in state.History.Where(h=>h.FileId==file.Id)){session.SeasonId=dest.Id;session.EpisodeId=ep.Id;}
        foreach(var shot in state.Captures.Where(h=>h.FileId==file.Id)){shot.SeasonId=dest.Id;shot.EpisodeId=ep.Id;}
        if(rememberFolder && Path.GetDirectoryName(file.Path) is string folder){
            var parsed=MediaNames.Parse(file.Path);
            Unbind(state,folder);
            state.FolderRules.Add(new(folder,dest.Id,kind=="正片"?number-parsed.Number:0));
        }
        return ep;
    }
    public static void Unbind(LibraryState state,string folder)=>state.FolderRules.RemoveAll(r=>Paths.Equals(r.Folder,folder));
    public static void Detach(LibraryState state,MediaFile file)
    {
        if(file.Path!="")state.IgnoredPaths.Add(file.Path);
        foreach(var e in state.Seasons.SelectMany(s=>s.Episodes))
            if(e.Files.Remove(file)&&e.PreferredFileId==file.Id)e.PreferredFileId="";
    }
    static (string Root,string Dest,Dictionary<string,string> Map) RootPlan(LibraryState state,string oldRoot,string newRoot)
    {
        oldRoot=Canonical(oldRoot);newRoot=Canonical(newRoot);
        if(!Path.IsPathFullyQualified(newRoot)||Paths.Equals(oldRoot,newRoot))throw new ArgumentException("请选择不同的目标文件夹。");
        var paths=Files(state).Where(f=>f.Path!="").Select(f=>f.Path).ToHashSet(Paths);
        var changes=paths.Where(p=>Under(p,oldRoot)).ToDictionary(p=>p,p=>Path.Combine(newRoot,Path.GetRelativePath(oldRoot,p)),Paths);
        if(changes.Any(pair=>paths.Contains(pair.Value)&&!changes.ContainsKey(pair.Value)))throw new InvalidOperationException("新路径已经关联其他视频，请先核对。");
        return (oldRoot,newRoot,changes);
    }
    public static string PreviewRoot(LibraryState state,string oldRoot,string newRoot)
    {
        var plan=RootPlan(state,oldRoot,newRoot);
        return $"将重映射 {plan.Map.Count} 个视频，原文件保持不变。\n{plan.Root}\n→ {plan.Dest}\n"+
            string.Join("\n",plan.Map.Take(3).Select(x=>Path.GetFileName(x.Key)+" → "+x.Value));
    }
    public static void MoveRoot(LibraryState state,string oldRoot,string newRoot)
    {
        var (root,dest,map)=RootPlan(state,oldRoot,newRoot);
        string Update(string p)=>Under(p,root)?Canonical(Path.Combine(dest,Path.GetRelativePath(root,p))):p;
        foreach(var f in Files(state)){
            if(map.TryGetValue(f.Path,out var target)){
                f.Path=target;f.ModifiedTicks=0;f.Problem="待重新扫描";
            }
        }
        state.Roots=state.Roots.Select(Update).Distinct(Paths).ToList();
        state.FolderRules=state.FolderRules.Select(x=>x with{Folder=Update(x.Folder)}).ToList();
        state.IgnoredPaths=state.IgnoredPaths.Select(Update).ToHashSet(Paths);
    }
}
