using System.IO;

namespace AnimeDesk;

// A failed parse supplies no grouping key. Keep each version in its own
// pending slot, outside the normal season and metadata indexes.
internal sealed record DeferredName(Season Source,MediaFile File,bool Protected)
{
    internal static readonly SeasonSource Owner=new("视频归属",0);
    internal static bool IsPlaceholder(Season s)=>s.FolderReviewSource==Owner||
        s.FolderReviewSource is {Number:0,Series:"名称识别超时"};
    const string Timeout="名称复杂，请确认";
    internal const string Versions="同一集有其他版本或已有记录，请确认归属。";
    const string Personal="已有个人记录或资料，请手动确认归属。";

    internal static MediaFile Pending(ScanEntry entry,string reason,bool reserved)=>new(){
        Pending=true,Reason=reason==""?Timeout:reason,
        NumberOrigin=NumberSource.Unparsed,
        PendingReplacement=reserved?new(FolderBindings.Key(entry.Path),entry.Fingerprint):null
    };

    internal static string Hint(MediaFile file)=>file.Reason is "" or Timeout
        ?"文件名识别超时。可以重新扫描，或手动填写系列名、季度和集号。":file.Reason;

    internal static bool NeedsParse(MediaFile f)=>f.Pending&&f.PendingReplacement==null&&f.ConfirmedReplacementPath==null&&
        (f.NumberOrigin==NumberSource.Review||f.Reason==Timeout&&f.NumberOrigin is NumberSource.Unparsed or NumberSource.Name);

    internal sealed class References(LibraryState state)
    {
        internal readonly HashSet<string> Seasons=SeasonRetention.SeasonReferences(state).ToHashSet();
        internal readonly ILookup<string,(string EpisodeId,string FileId)> Versions=state.History
            .Select(h=>(h.SeasonId,h.EpisodeId,h.FileId))
            .Concat(state.Captures.Select(c=>(c.SeasonId,c.EpisodeId,c.FileId)))
            .ToLookup(r=>r.SeasonId,r=>(r.EpisodeId,r.FileId));
    }

    internal static HashSet<string>? ProtectedFiles(LibraryState state,Season source)=>ProtectedFiles(new References(state),source);

    // A reference is local only if it identifies one version in this owner.
    // Unknown or contradictory legacy identifiers protect the entire owner.
    internal static HashSet<string>? ProtectedFiles(References references,Season source)
    {
        if(!SeasonRetention.Untouched(source)||references.Seasons.Contains(source.Id))return null;
        var files=new Dictionary<string,string>();
        var episodes=new HashSet<string>();
        foreach(var ep in source.Episodes){
            if(string.IsNullOrWhiteSpace(ep.Id)||!episodes.Add(ep.Id))return null;
            foreach(var file in Watch.AllVersions(ep))
                if(string.IsNullOrWhiteSpace(file.Id)||!files.TryAdd(file.Id,ep.Id))return null;
        }
        var keep=new HashSet<string>();
        foreach(var (ep,id) in references.Versions[source.Id]){
            if(string.IsNullOrWhiteSpace(id)||!files.TryGetValue(id,out var actual)||!string.IsNullOrEmpty(ep)&&actual!=ep)return null;
            keep.Add(id);
        }
        return keep;
    }

    // The old fallback must also stay out of the index on a partial scan,
    // including when this particular path was not selected or timed out again.
    internal static bool LegacyOwner(Season source)=>source.Number==1&&
        source.Episodes is [{Number:1,Files:[var file]}]&&NeedsParse(file)&&
        !source.IsReviewOwner&&source.Series==Path.GetFileNameWithoutExtension(file.Path);

    internal static DeferredName? Review(Season source,Episode ep,MediaFile file,HashSet<string>? keep)
    {
        bool placeholder=IsPlaceholder(source)&&ep.Number==0&&file.NumberOrigin is NumberSource.Unparsed or NumberSource.Review;
        if(!placeholder&&!LegacyOwner(source))return null;
        bool protect=keep==null||keep.Contains(file.Id)||ep.Watched||ep.PreferredFileId!=""||ep.Name!=""||ep.Kind!="正片"||
            ep.DetachedVersions is {Count:>0}||ep.Files.Count!=1||file.Position!=0||file.Duration!=0||
            file.UpdatedUtc!=default||file.EndedNaturally||file.Played is not {Count:0};
        return new(source,file,protect);
    }

    internal void Hold(string reason,MediaChanges changes)
    {
        // Upgrade only a verified old fallback. A new reason must not prevent
        // an explicit rescan or make its made-up episode number authoritative.
        changes.Set(File.NumberOrigin,NumberSource.Review,x=>File.NumberOrigin=x);
        changes.Set(File.Reason,Protected?Personal:reason,x=>File.Reason=x);
    }

    internal sealed record Choice(DeferredName Review,Season Target,string SeasonKey,EpisodeAssignment.Request Request);

    // Ordinary discoveries have now filled their slots. Decide all recoveries
    // against those slots and one another before moving any version.
    internal static int Assign(LibraryState state,List<Choice> choices,List<MediaFile>? contested,
        IReadOnlyDictionary<string,Season>? byId,MediaChanges changes)
    {
        // Fresh decisions supersede only their own previous claims. A skipped,
        // unreadable or timed-out peer still occupies its last disputed slot.
        var unseen=contested?.Except(choices.Select(c=>c.Review.File))
            .Where(f=>f.Path!="").Select(f=>f.ContestedSlot!).ToLookup(s=>(s.Kind,s.Number));
        int moved=0;
        foreach(var group in choices.GroupBy(x=>x.Target)){
            var target=group.Key;
            var occupied=target.Episodes.Select(e=>(e.Kind,e.Number)).ToHashSet();
            string key=group.First().SeasonKey;
            var accepted=new List<Choice>();
            var disputed=new List<Choice>();
            foreach(var slot in group.GroupBy(x=>(x.Request.Kind,x.Request.Number))){
                bool conflict=slot.Skip(1).Any()||unseen?[slot.Key].Any(s=>
                    s.SeasonId!=null&&byId?.ContainsKey(s.SeasonId)==true?s.SeasonId==target.Id:s.SeasonKey==key)==true;
                if(conflict)disputed.AddRange(slot);
                bool busy=occupied.Contains(slot.Key)||conflict;
                foreach(var choice in slot){
                    var item=choice.Review;
                    if(busy||item.Protected||item.Source==target){
                        item.Hold(Versions,changes);
                        if(!conflict)changes.Set(item.File.ContestedSlot,null,x=>item.File.ContestedSlot=x);
                    // An open queue still owns this exact slot even before its
                    // first checkpoint. Reconsider after the read lease ends.
                    }else if(!MediaContent.IsOpen(state,item.File))accepted.Add(choice);
                }
            }
            if(accepted.Count>0){
                EpisodeAssignment.Apply(state,target,accepted.Select(x=>x.Request),changes);
                foreach(var source in accepted.Select(x=>x.Review.Source).Distinct())
                    SeasonRetention.RemoveEmpty(state,source,target,changes);
                moved+=accepted.Count;
            }
            if(disputed.Count==0)continue;
            // An empty provisional season is never stored. Its generated ID
            // cannot identify the same release after reopening the library.
            string? id=target.Episodes.Count>0||state.Seasons.Contains(target)?target.Id:null;
            foreach(var choice in disputed){
                var file=choice.Review.File;
                var next=new ReviewSlot(key,id,choice.Request.Kind,choice.Request.Number);
                changes.Set(file.ContestedSlot,next,x=>file.ContestedSlot=x);
            }
        }
        return moved;
    }
}
