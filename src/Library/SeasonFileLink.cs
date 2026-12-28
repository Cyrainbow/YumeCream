using System.IO;

namespace AnimeDesk;

// A link starts with an explicit list of selected paths and one real season.
// The scanner reconciles the physical versions first. Only this operation
// decides the numbers used for an explicit link.
internal sealed class SeasonFileLink
{
    internal sealed record Slot(string Id,bool Watched,string Preferred);
    internal sealed record Row(string Path,string From,string Kind,double Number,int Versions,
        bool Merging,bool Watched,bool IgnoredRule,bool Replacement,bool Pending,string ReplacedOwner,Slot? Original,bool Legacy,bool Unverified);
    internal sealed record Version(string SeasonId,string EpisodeId,string FileId,string Path,
        string Fingerprint,long Size,string Kind,double Number,bool Pending,bool Watched,string Preferred,bool Detached,
        string? Origin,ReplacementEvidence? Overwritten,bool Excluded);
    internal sealed record Preview(string SeasonId,string Target,IReadOnlyList<Row> Files,
        IReadOnlyList<Version> Owners,IReadOnlyList<FolderBinding> Rules,IReadOnlyList<ScanEntry> Contents,
        IReadOnlyList<string> Ignored)
    {
        internal void Verify(Preview current)
        {
            if(SeasonId!=current.SeasonId||Target!=current.Target||Files.Count!=current.Files.Count||
                Files.Zip(current.Files).Any(p=>!FolderBindings.Comparer.Equals(p.First.Path,p.Second.Path)||
                    p.First!=(p.Second with{Path=p.First.Path}))||
                !Owners.SequenceEqual(current.Owners)||!Rules.SequenceEqual(current.Rules)||
                Contents.Count!=current.Contents.Count||
                Contents.Zip(current.Contents).Any(p=>!FolderBindings.Comparer.Equals(p.First.Path,p.Second.Path)||
                    p.First!=(p.Second with{Path=p.First.Path}))||!Ignored.SequenceEqual(current.Ignored))
                throw new InvalidOperationException("文件、目录规则或目标剧集已变化。请重新选择并确认。");
        }
    }

    readonly LibraryState state;
    readonly Season target;
    readonly LibraryScan scan;
    readonly FolderBindings bindings;
    readonly HashSet<MediaFile> known=[];
    readonly Dictionary<Episode,Slot> original;
    readonly Dictionary<string,MediaFile> active=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,string> replaced=new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> unverified=new(FolderBindings.Comparer);
    readonly List<Version> owners=[];
    readonly FolderBinding[] rules;
    readonly ScanEntry[] contents;
    readonly string[] ignored;
    internal IReadOnlySet<string> Selected {get;}

    internal SeasonFileLink(LibraryState state,LibraryScan scan,string[] paths,Season target)
    {
        this.state=state;
        this.scan=scan;
        this.target=target;
        if(!state.Seasons.Contains(target)||state.Seasons.Count(s=>s.Id==target.Id)!=1)
            throw new InvalidOperationException("目标季度已移除或不唯一。");
        LibraryScanner.RequireDestination(target);
        // Empty catalogue slots have identities too. Only compare slots the
        // plan actually reaches, never an ID allocated for a new projection.
        original=target.Episodes.ToDictionary(e=>e,e=>new Slot(e.Id,e.Watched,e.PreferredFileId));
        Selected=paths.ToHashSet(FolderBindings.Comparer);
        if(Selected.Count==0||Selected.Any(p=>!FolderBindings.CanUse(p)))
            throw new InvalidOperationException("请重新选择视频。");
        MediaPathClaims.RequireAvailable(state,Selected);
        contents=Selected.Where(scan.Entries.ContainsKey).Select(p=>scan.Entries[p])
            .OrderBy(e=>FolderBindings.Key(e.Path),StringComparer.OrdinalIgnoreCase).ToArray();
        if(contents.Any(e=>e.RetryName))
            throw new InvalidOperationException("识别文件名超时，请重试，或导入后手动调整归属。");
        if(!Selected.SetEquals(scan.ExplicitFiles)||!Selected.SetEquals(scan.Entries.Keys)||scan.Roots.Count!=0||
            contents.Any(e=>!FolderBindings.CanUse(e.Path)||!Selected.Contains(e.Path)||e.Error!=""||e.Parsed==null||
                e.Fingerprint=="")||scan.Warnings.Count>0)
            throw new InvalidOperationException("有视频无法读取，请核对文件后重试。");
        ignored=state.IgnoredPaths.Where(p=>Selected.Contains(FolderBindings.Key(p))).Order().ToArray();
        var folders=Selected.Select(p=>FolderBindings.Key(Path.GetDirectoryName(p)??"")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        rules=state.FolderRules.Where(r=>folders.Contains(FolderBindings.Key(r.Folder))).ToArray();
        bindings=LibraryScanner.ScanBindings(state);
        var fingerprints=contents.Select(e=>e.Fingerprint).Where(f=>f!="").ToHashSet();
        foreach(var s in state.Seasons)
        foreach(var ep in s.Episodes){
            foreach(var f in Watch.AllVersions(ep)){
                string path=FolderBindings.Key(f.Path);
                if(f.Overwritten is {Fingerprint:""} old&&Selected.Contains(old.Path))unverified.Add(old.Path);
                if(s!=target&&!Selected.Contains(path)&&!fingerprints.Contains(f.Fingerprint))continue;
                known.Add(f);
                var detached=!ep.Files.Contains(f);
                if(!detached&&Selected.Contains(path)){
                    if(!active.TryAdd(path,f))throw new InvalidOperationException(MediaPathClaims.Hint);
                    var entry=scan.Entries[path];
                    if(f.Fingerprint=="")unverified.Add(path);
                    if(!MediaContent.Of(f).Matches(entry.Fingerprint,entry.Size))
                        replaced.Add(path,$"{Label(s)} · {ep.Kind} {ep.Number}");
                }
                owners.Add(new(s.Id,ep.Id,f.Id,path,f.Fingerprint,f.Size,ep.Kind,ep.Number,f.Pending,
                    ep.Watched,ep.PreferredFileId,detached,f.NumberOrigin,f.Overwritten,f.ExcludedDuplicate));
            }
        }
    }

    static string Label(Season season)=>$"{(string.IsNullOrWhiteSpace(season.Name)?season.Series:season.Name)} · 第 {season.Number} 季";

    (double Number,string Kind,bool IgnoredRule,string? Origin,bool Legacy) Resolve(Season source,Episode ep,MediaFile file)
    {
        // A completed scan is not a manual correction. Crossing a season
        // boundary invalidates automatic coordinates, not explicit edits.
        var key=FolderBindings.Key(file.Path);
        var parsed=scan.Entries[key].Parsed!;
        var origin=file.NumberOrigin;
        bool automatic=origin is NumberSource.Name or NumberSource.Folder;
        if(!file.Pending&&(source==target||!automatic))
            return (ep.Number,ep.Kind,false,origin,source!=target&&origin!=NumberSource.Manual);
        var (rule,conflict)=bindings.For(Path.GetDirectoryName(key)??"");
        bool ignored=conflict||rule!=null&&(rule.SeasonId!=target.Id||
            rule.FileSeason is {} named&&scan.Entries[key].SeasonInName&&!FolderBindings.MatchesSource(named,parsed));
        if(!ignored&&rule!=null&&parsed.Kind=="正片"){
            var adjusted=parsed.Number+rule.Offset;
            if(double.IsFinite(adjusted)&&adjusted>=0)return (adjusted,parsed.Kind,false,NumberSource.Folder,false);
            ignored=true;
        }
        return (parsed.Number,parsed.Kind,ignored,NumberSource.Name,false);
    }

    internal Preview Assign(MediaChanges changes,CancellationToken cancellation)
    {
        var inputs=(from s in state.Seasons
                    from ep in s.Episodes
                    from file in ep.Files
                    where Selected.Contains(FolderBindings.Key(file.Path))
                    let dest=Resolve(s,ep,file)
                    orderby FolderBindings.Key(file.Path)
                    select new {Source=s,Episode=ep,File=file,dest.Number,dest.Kind,dest.IgnoredRule,dest.Origin,dest.Legacy,
                        Existing=known.Contains(file),file.Pending,Replacement=file.PendingReplacement!=null}).ToArray();
        if(inputs.Length!=Selected.Count||!Selected.SetEquals(inputs.Select(p=>FolderBindings.Key(p.File.Path)))||
            inputs.Any(p=>p.File.Problem!=""))
            throw new InvalidOperationException("所选视频无法唯一关联，请核对路径和版本。");
        var reviews=inputs.Select(x=>x.Source).Distinct().Where(LibraryScanner.IsFolderReview).ToArray();
        var result=EpisodeAssignment.Apply(state,target,inputs.Select(x=>
            new EpisodeAssignment.Request(x.File,x.Number,x.Kind,x.Origin)),changes,cancellation);
        foreach(var source in reviews)SeasonRetention.RemoveEmpty(state,source,target,changes);
        var rows=inputs.Select(x=>{
            var ep=result[x.File];
            var path=FolderBindings.Key(x.File.Path);
            var prior=replaced.GetValueOrDefault(path,"");
            bool unknown=unverified.Contains(path)&&(prior!=""||x.Pending);
            bool joining=ep!=x.Episode||active.GetValueOrDefault(path)!=x.File;
            var from=x.Existing&&x.Source!=target&&!reviews.Contains(x.Source)?Label(x.Source):"";
            if(from==Label(target))from+="（另一份同名档案）";
            return new Row(x.File.Path,from,x.Kind,x.Number,ep.Files.Count,ep.Files.Count>1&&joining,ep.Watched,
                x.IgnoredRule,x.Replacement||prior!=""||unknown,x.Existing&&x.Pending,prior,original.GetValueOrDefault(ep),x.Legacy,unknown);
        }).ToArray();
        return new(target.Id,Label(target),rows,owners.AsReadOnly(),rules,contents,ignored);
    }
}
