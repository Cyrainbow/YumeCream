namespace AnimeDesk;

// A replaced cut has no live path. Keep it with its own episode, out of
// playback and manual detach lookups, until that exact content returns.
internal sealed class OverwrittenCuts
{
    readonly Dictionary<MediaFile,ReplacementEvidence> displaced=[];
    readonly List<(Episode Episode,MediaFile File)> preferences=[];

    readonly HashSet<string> unverified=new(FolderBindings.Comparer);
    internal const string UnverifiedReason="旧档案缺少内容记录，已保留旧进度。请确认新版本的归属。";
    internal string Reason(string path)=>unverified.Contains(path)?UnverifiedReason:MediaPathClaims.Replacement;

    internal static void RequireArchivable(MediaFile file)
    {
        if(string.IsNullOrWhiteSpace(file.Id)||file.Played==null||file.Path==null||
            file.Fingerprint==""&&string.IsNullOrWhiteSpace(file.Path))
            throw new InvalidOperationException("旧视频记录不完整，无法安全保留原记录。请先核对备份。");
    }

    internal static void ArchiveUnlinked(Episode episode,MediaFile file,MediaChanges changes)
    {
        bool preferred=episode.PreferredFileId==file.Id;
        if(preferred)changes.Set(episode.PreferredFileId,"",id=>episode.PreferredFileId=id);
        if(file.Fingerprint==""){
            // Only the explicit ignore list reserves this location. The
            // original remains readable as history, never as a matching cut.
            changes.Set(file.Overwritten,new ReplacementEvidence(file.Path,""),p=>file.Overwritten=p);
            changes.Set(file.Path,"",p=>file.Path=p);
        }
        Archive(episode,file,preferred,changes);
    }

    static void Archive(Episode episode,MediaFile file,bool preferred,MediaChanges changes)
    {
        if(!preferred&&episode.DetachedVersions is {} existing){
            changes.Add(existing,new DetachedVersion(file,false));
            return;
        }
        var versions=episode.DetachedVersions?.ToList()??[];
        if(preferred)for(int i=0;i<versions.Count;i++){
            if(!versions[i].Preferred||versions[i].File.Overwritten is {Fingerprint:""})continue;
            versions[i]=versions[i] with{Preferred=false};
        }
        versions.Add(new(file,preferred));
        changes.Set(episode.DetachedVersions,versions,v=>episode.DetachedVersions=v);
    }

    // An empty sample keeps only the historical location. Such an archive
    // cannot authorize a return by path, by size or by fingerprint.
    internal void Displace(MediaFile file,string path,MediaChanges changes)
    {
        RequireArchivable(file);
        if(file.Fingerprint=="")unverified.Add(path);
        displaced.Add(file,new(path,file.Fingerprint));
        changes.Set(file.ConfirmedReplacementPath,null,p=>file.ConfirmedReplacementPath=p);
        changes.Set(file.PendingReplacement,null,p=>file.PendingReplacement=p);
        var problem=file.Fingerprint==""?"旧版本缺少内容记录，已保留观看资料":"原视频版本已被替换";
        changes.Set((file.Path,file.Problem),("",problem),v=>(file.Path,file.Problem)=v);
    }

    internal bool DisplacedNow(MediaFile file)=>displaced.ContainsKey(file);

    internal void RestoreDefault(Episode episode,MediaFile file)=>preferences.Add((episode,file));

    internal static void ValidateMove(IEnumerable<MediaFile> versions,IEnumerable<string> paths,Func<string,string> remap)
    {
        // Several cuts from the same location can travel together. Two
        // unrelated locations may not acquire the same restoration key.
        var origins=new Dictionary<string,string>(FolderBindings.Comparer);
        void Check(string path,bool register)
        {
            if(string.IsNullOrEmpty(path))return;
            string target=remap(path);
            if(origins.TryGetValue(target,out var previous)&&!origins.Comparer.Equals(path,previous))
                throw new InvalidOperationException("迁移后路径与曾被覆盖的视频记录冲突，请选择其他目标目录。\n"+target);
            if(register)origins[target]=path;
        }
        foreach(var file in versions)
            if(file.Overwritten!=null)Check(file.Overwritten.Path,true);
        if(origins.Count==0)return;
        foreach(var path in paths)Check(path,false);
        foreach(var file in versions)Check(file.Path,false);
    }

    internal void Finish(LibraryState state,MediaChanges changes)
    {
        // First give the normal scan a chance to recognise a rename in the
        // same batch. Only cuts still without a path have been overwritten.
        if(displaced.Count!=0)foreach(var season in state.Seasons)
        foreach(var episode in season.Episodes){
            for(int i=episode.Files.Count-1;i>=0;i--){
                var file=episode.Files[i];
                if(file.Path!=""||!displaced.TryGetValue(file,out var evidence))continue;
                bool preferred=episode.PreferredFileId==file.Id;
                if(preferred)changes.Set(episode.PreferredFileId,"",id=>episode.PreferredFileId=id);
                changes.Remove(episode.Files,file);
                changes.Set(file.Overwritten,evidence,p=>file.Overwritten=p);
                Archive(episode,file,preferred,changes);
            }
        }
        // A different active default selected since the overwrite wins.
        foreach(var (episode,file) in preferences)
            if(episode.PreferredFileId=="")changes.Set(episode.PreferredFileId,file.Id,id=>episode.PreferredFileId=id);
    }
}
