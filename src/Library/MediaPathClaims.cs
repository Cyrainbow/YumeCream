namespace AnimeDesk;

#if VERIFY || LIBRARY_CHECKS
// Test-only, per decoded object. Never serialized or present in a shipping build.
public partial class LibraryState
{
    internal int FullClaimChecks;
}
#endif

// An ignored path and a detached version often refer to the same deliberate
// unlink. Neither may acquire a live owner as a side effect of a directory move.
internal sealed class MediaPathClaims
{
    internal const string Problem="路径冲突，请先解除错误关联";
    internal const string Hint="路径冲突，请在「文件与版本」解除错误关联，核对后再手动导入。";
    internal const string Replacement="原路径内容有变化，请确认新版本";
    internal const string Unsupported="路径格式不受支持，请重新选择有效的视频路径";
    static readonly StringComparer Paths=StringComparer.OrdinalIgnoreCase;
    readonly HashSet<string> blocked=new(Paths);
    readonly HashSet<string> confirmed=new(Paths);
    readonly HashSet<string> contestedSignatures=new();
    readonly HashSet<string> reserved;

    static IEnumerable<MediaFile> Active(LibraryState state)=>
        state.Seasons.SelectMany(s=>s.Episodes).SelectMany(e=>e.Files);
    static IEnumerable<MediaFile> Detached(LibraryState state)=>
        state.Seasons.SelectMany(s=>s.Episodes).Where(e=>e.DetachedVersions is {Count:>0})
            .SelectMany(e=>e.DetachedVersions!).Select(v=>v.File).Where(f=>!f.ExcludedDuplicate);

    internal MediaPathClaims(LibraryState state)
    {
        var ignored=state.IgnoredPaths.Select(FolderBindings.Key).ToHashSet(Paths);
        var parked=Detached(state).Where(f=>f.Path!="").ToLookup(f=>FolderBindings.Key(f.Path),Paths);
        reserved=new HashSet<string>(ignored,Paths);
        reserved.UnionWith(parked.Select(group=>group.Key));
        reserved.Remove("");
        var seen=new HashSet<string>(Paths);
        foreach(var file in Active(state)){
            var key=FolderBindings.Key(file.Path);
            // Replaced versions can have an empty path. They no longer own
            // that location, even when there are several in the same episode.
            if(key=="")continue;
            if(Unsafe(file.Path)){blocked.Add(key);continue;}
            if(!seen.Add(key)){blocked.Add(key);continue;}
            if(!reserved.Contains(key))continue;
            if(ignored.Contains(key)||!ValidReplacement(state,file,key,parked[key]))blocked.Add(key);
            else if(!file.Pending)confirmed.Add(key);
        }
        confirmed.ExceptWith(blocked);
        if(blocked.Count>0)foreach(var cut in Active(state).Concat(Detached(state)))
            if(cut.Fingerprint!=""&&Conflicted(cut.Path))contestedSignatures.Add(cut.Fingerprint);
    }

    static bool ValidReplacement(LibraryState state,MediaFile file,string key,IEnumerable<MediaFile> parked)
    {
        if(string.IsNullOrWhiteSpace(file.Id)||string.IsNullOrEmpty(file.Fingerprint)||parked.Any(other=>other.Fingerprint==file.Fingerprint||
            string.IsNullOrEmpty(other.Fingerprint)||other.Id==file.Id))return false;
        if(!file.Pending)return file.ConfirmedReplacementPath is {} path&&Paths.Equals(FolderBindings.Key(path),key);
        if(file.PendingReplacement is {} proof)
            return Paths.Equals(FolderBindings.Key(proof.Path),key)&&file.Fingerprint==proof.Fingerprint;
        // Older saves had only the status text. A folder conflict could mask a
        // replacement and set Problem on startup. Accept only the exact legacy
        // combination with one different parked cut, still requiring assignment.
        if(file.Problem is not ("" or Problem)||parked.Count()!=1)return false;
        return file.Reason==Replacement&&file.Problem==""||file.Reason==Season.FolderConflict&&
            state.Seasons.Any(s=>s.IsReviewOwner&&s.Episodes.Any(e=>e.Files.Contains(file)));
    }

    internal void ConfirmReplacement(MediaFile file,MediaChanges changes)
    {
        var key=FolderBindings.Key(file.Path);
        if(blocked.Contains(key))throw new InvalidOperationException(Hint);
        if(!file.Pending)return;
        changes.Set(file.PendingReplacement,null,p=>file.PendingReplacement=p);
        if(reserved.Contains(key)){
            changes.Set(file.ConfirmedReplacementPath,file.Path,p=>file.ConfirmedReplacementPath=p);
            if(file.Problem==Problem)changes.Set(file.Problem,"",p=>file.Problem=p);
        }
    }

    internal bool Reserved(string path)=>reserved.Contains(FolderBindings.Key(path));

    internal HashSet<string> SkipFolderScan()
    {
        var skip=new HashSet<string>(reserved,FolderBindings.Comparer);
        skip.ExceptWith(confirmed);
        skip.UnionWith(blocked);
        return skip;
    }

    internal bool Confirmed(string path)=>confirmed.Count>0&&confirmed.Contains(FolderBindings.Key(path));

    internal bool Conflicted(string path)=>blocked.Count>0&&blocked.Contains(FolderBindings.Key(path));
    internal bool Contested(string fingerprint)=>contestedSignatures.Contains(fingerprint);

    // Playback checks one path on both sides of an await. Walk the current
    // owners each time, without retaining a snapshot or indexing other files.
    internal static bool IsConflicted(LibraryState state,MediaFile file)
    {
        string key=FolderBindings.Key(file.Path);
        if(key=="")return false;
        MediaFile? owner=null;
        List<MediaFile>? parked=null;
        foreach(var season in state.Seasons)
        foreach(var episode in season.Episodes){
            foreach(var cut in episode.Files){
                if(!Matches(cut.Path,key))continue;
                if(owner!=null||Unsafe(cut.Path))return true;
                owner=cut;
            }
            if(episode.DetachedVersions==null)continue;
            foreach(var version in episode.DetachedVersions){
                var cut=version.File;
                if(!cut.ExcludedDuplicate&&Matches(cut.Path,key))(parked??=[]).Add(cut);
            }
        }
        if(owner==null)return false;
        foreach(var path in state.IgnoredPaths)if(Matches(path,key))return true;
        return parked!=null&&!ValidReplacement(state,owner,key,parked);
    }

    // A literal suffix survives prefix folding and directory normalization.
    // Reject differences only until a separator run, dot segment or root is
    // reached. All potential matches still use the shared comparison key.
    static bool Matches(string path,string key)
    {
        if(ReferenceEquals(path,key))return true;
        if(string.IsNullOrEmpty(path))return false;
        var raw=path.AsSpan();
        var target=key.AsSpan();
        while(true){
            int i=raw.LastIndexOfAny('\\','/');
            int j=target.LastIndexOfAny('\\','/');
            if(i<=0||j<=0)break;
            var segment=raw[(i+1)..];
            if(segment.IsEmpty||segment is "." or "..")break;
            if(!segment.Equals(target[(j+1)..],StringComparison.OrdinalIgnoreCase))return false;
            raw=raw[..i];
            target=target[..j];
        }
        return Paths.Equals(FolderBindings.Key(path),key);
    }

    internal static bool Duplicate(LibraryState state,string path)
    {
        string key=FolderBindings.Key(path);
        return key!=""&&Active(state).Where(f=>Paths.Equals(FolderBindings.Key(f.Path),key)).Skip(1).Any();
    }

    // An explicit correction rejects one library association, not the physical
    // path. Keep that version with its own episode for history, never as a
    // candidate for automatic relinking by path or matching content.
    internal static bool DetachDuplicate(LibraryState state,MediaFile file,MediaChanges changes)
    {
        string key=FolderBindings.Key(file.Path);
        if(key=="")return false;
        var records=(from season in state.Seasons
                     from episode in season.Episodes
                     from cut in episode.Files
                     where Paths.Equals(FolderBindings.Key(cut.Path),key)
                     select (season,episode,cut)).ToArray();
        if(records.Length<2)return false;
        var ids=new HashSet<string>();
        if(records.Count(r=>r.cut==file)!=1||records.Any(r=>string.IsNullOrWhiteSpace(r.cut.Id)||!ids.Add(r.cut.Id)))
            throw new InvalidOperationException("视频版本标识重复或缺失，无法确定要解除的关联。");
        foreach(var group in records.GroupBy(r=>r.season)){
            var owner=group.Key;
            var duplicates=Watch.DuplicateVersionIds(owner);
            if(string.IsNullOrWhiteSpace(owner.Id)||state.Seasons.Count(s=>s.Id==owner.Id)!=1||
               group.Any(r=>duplicates.Contains(r.cut.Id)||string.IsNullOrWhiteSpace(r.episode.Id)||
                   owner.Episodes.Count(e=>e.Id==r.episode.Id)!=1))
                throw new InvalidOperationException("视频归属标识重复或缺失，无法解除关联。");
        }
        var original=records.Single(r=>r.cut==file).episode;
        bool preferred=original.PreferredFileId==file.Id;
        if(preferred)changes.Set(original.PreferredFileId,"",id=>original.PreferredFileId=id);
        changes.Remove(original.Files,file);
        changes.Set(file.ExcludedDuplicate,true,v=>file.ExcludedDuplicate=v);
        changes.Set(file.ConfirmedReplacementPath,null,p=>file.ConfirmedReplacementPath=p);
        changes.Set(file.PendingReplacement,null,p=>file.PendingReplacement=p);
        var archive=original.DetachedVersions?.ToList()??[];
        archive.Add(new(file,preferred));
        changes.Set(original.DetachedVersions,archive,v=>original.DetachedVersions=v);

        var claims=new MediaPathClaims(state);
        foreach(var (_,_,cut) in records){
            if(cut==file)continue;
            if(claims.Conflicted(cut.Path)){
                changes.Set(cut.Problem,Problem,v=>cut.Problem=v);
                continue;
            }
            // Keep the selected IO path, including an extended prefix.
            changes.Set((cut.Problem,cut.ModifiedTicks),("待重新扫描",0L),
                v=>(cut.Problem,cut.ModifiedTicks)=v);
        }
        return true;
    }

    internal static int MarkConflicts(LibraryState state)
    {
#if VERIFY || LIBRARY_CHECKS
        state.FullClaimChecks++;
#endif
        var claims=new MediaPathClaims(state);
        if(claims.blocked.Count==0)return 0;
        int count=0;
        foreach(var file in Active(state)){
            if(!claims.Conflicted(file.Path))continue;
            file.Problem=Unsafe(file.Path)?Unsupported:Problem;
            count++;
        }
        return count;
    }

    internal static void RequireAvailable(LibraryState state,IEnumerable<string> paths)=>
        new MediaPathClaims(state).RequireAvailable(paths);

    internal void RequireAvailable(IEnumerable<string> paths)
    {
        foreach(string path in paths){
            if(Unsafe(path))throw new InvalidOperationException(Unsupported);
            if(Conflicted(path))throw new InvalidOperationException(Hint);
        }
    }

    // Relative legacy labels are never opened here. Their records must still
    // be editable even if the original location can no longer be resolved.
    static bool Unsafe(string path)=>System.IO.Path.IsPathRooted(path)&&!FolderBindings.CanUse(path);

    internal HashSet<string> SkipDiscovery(LibraryScan scan)
    {
        var skip=new HashSet<string>(reserved,FolderBindings.Comparer);
        foreach(var path in scan.ExplicitFiles)
            if(scan.Entries.TryGetValue(path,out var entry)&&entry.Error=="")skip.Remove(FolderBindings.Key(path));
        skip.UnionWith(blocked);
        return skip;
    }

    internal static HashSet<string> ValidateMove(LibraryState state,Func<string,bool> moves,
        Func<string,string> remap)
    {
        var active=new HashSet<string>(FolderBindings.Comparer);
        foreach(var file in Active(state)){
            if(string.IsNullOrEmpty(file.Path))continue;
            if(!active.Add(file.Path)&&moves(file.Path))throw new InvalidOperationException(Hint);
        }
        var claims=new MediaPathClaims(state);
        var protectedPaths=new HashSet<string>(claims.reserved,FolderBindings.Comparer);
        foreach(var source in active.Concat(protectedPaths)){
            if(!moves(source))continue;
            if(!FolderBindings.CanUse(source))throw new InvalidOperationException(Unsupported);
            if(active.Contains(source)&&protectedPaths.Contains(source)&&!claims.Confirmed(source))
                throw new InvalidOperationException(Hint);
            var target=remap(source);
            if(!FolderBindings.CanUse(target))throw new InvalidOperationException(Unsupported);
            if(protectedPaths.Contains(target)||protectedPaths.Contains(source)&&active.Contains(target))
                throw new InvalidOperationException("迁移后的路径与已忽略或已解除关联的视频冲突。请核对文件后选择其他目标目录。\n"+target);
            if(active.Contains(target)&&!moves(target))throw new InvalidOperationException("新路径已经关联其他视频，请先核对。");
        }
        return active;
    }
}
