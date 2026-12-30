using System.IO;

namespace AnimeDesk;

// The dialog may stay open and the backup runs asynchronously. Freeze only
// ownership relevant to the preview, never positions, history or user drafts.
internal sealed class CorrectionPlan
{
    internal sealed record Edit(Season Source,Episode Episode,MediaFile Selected,
        string Series,int SeasonNumber,string Kind,double Number,bool Batch,bool RememberFolder);
    internal sealed record Move(MediaFile File,string Path,double Number,bool Merges);
    sealed record Owner(Season Season,string Id,string Name,string Series,int Number,bool Review);
    sealed record Slot(Episode Episode,string Id,string Kind,double Number,string Preferred,bool Watched,int Detached);
    sealed record Version(Episode Episode,MediaFile File,string Id,string Path,string Fingerprint,bool Pending);

    internal Edit Input {get;}
    internal Season? Target {get;}
    internal IReadOnlyList<Move> Moves {get;}
    readonly Owner[] owners;
    readonly Slot[] slots;
    readonly Version[] versions;
    readonly FolderBinding[] rules;

    internal CorrectionPlan(LibraryState state,Edit input,LibraryScanner.ParseName? parse=null)
    {
        Input=input with{Series=input.Series.Trim()};
        var (source,episode,selected,series,seasonNumber,kind,number,batch,remember)=Input;
        if(series==""||seasonNumber<0||number<0||!double.IsFinite(number)||string.IsNullOrWhiteSpace(kind))
            throw new ArgumentException("请填写有效的名称、季度、类型与集数。");
        if(!source.Episodes.Contains(episode)||!episode.Files.Contains(selected))throw Changed();
        // Unedited source coordinates refer to this exact season even when
        // several editions have identical display names and season numbers.
        Target=!LibraryScanner.IsFolderReview(source)&&series==source.Series.Trim()&&seasonNumber==source.Number
            ?source:LibraryScanner.Destination(state,series,seasonNumber);
        owners=new[]{source,Target}.OfType<Season>().Distinct()
            .Select(s=>new Owner(s,s.Id,s.Name,s.Series,s.Number,LibraryScanner.IsFolderReview(s))).ToArray();
        if(owners.Any(o=>string.IsNullOrWhiteSpace(o.Id)||!state.Seasons.Contains(o.Season)||
            state.Seasons.Count(s=>s.Id==o.Id)!=1))throw Changed();

        var folder=Path.GetDirectoryName(selected.Path);
        bool SameDirectory(string path)=>!string.IsNullOrEmpty(folder)&&Path.GetDirectoryName(path) is {} dir&&
            LibraryScanner.SameFolder(folder,dir);
        parse??=MediaNames.Parse;
        double EpisodeNumber(string path)
        {
            try{return parse(path,out _).Number;}
            catch(System.Text.RegularExpressions.RegexMatchTimeoutException){
                throw new ArgumentException("部分文件名识别超时，请取消批量修改后单独调整。");
            }
        }
        var anchor=batch?EpisodeNumber(selected.Path):0;
        var entries=(from ep in source.Episodes
                     where ep.Kind==episode.Kind
                     from file in ep.Files
                     where file==selected||batch&&!file.Pending&&SameDirectory(file.Path)
                     let next=file==selected?number:number+(EpisodeNumber(file.Path)-anchor)
                     orderby next,file.Path
                     select (ep,file,next)).ToArray();
        if(entries.Any(x=>x.next<0||!double.IsFinite(x.next)))throw new ArgumentException("新集数包含无效值，请调整起始集数。");
        var moved=entries.Select(x=>x.file).ToHashSet();
        var numbers=entries.Select(x=>x.next).ToHashSet();
        var targets=Target?.Episodes.Where(e=>e.Kind==kind&&numbers.Contains(e.Number)&&EpisodeAssignment.AcceptsVersions(e))
            .GroupBy(e=>e.Number).Select(group=>EpisodeAssignment.UniqueSlot(group)!).ToArray()??[];
        var occupied=targets.Where(e=>e.Files.Any(f=>!moved.Contains(f))||e.DetachedVersions is {Count:>0})
            .Select(e=>e.Number).ToHashSet();
        foreach(var group in entries.GroupBy(x=>x.next))
            if(group.Any(x=>x.ep!=group.First().ep))occupied.Add(group.Key);
        Moves=Array.AsReadOnly(entries.Select(x=>new Move(x.file,x.file.Path,x.next,occupied.Contains(x.next))).ToArray());
        slots=entries.Select(x=>x.ep).Concat(targets).Distinct()
            .Select(e=>new Slot(e,e.Id,e.Kind,e.Number,e.PreferredFileId,e.Watched,e.DetachedVersions?.Count??0)).ToArray();
        versions=slots.SelectMany(s=>s.Episode.Files.Select(f=>new Version(s.Episode,f,f.Id,f.Path,f.Fingerprint,f.Pending))).ToArray();
        rules=remember&&!string.IsNullOrEmpty(folder)
            ?state.FolderRules.Where(r=>LibraryScanner.SameFolder(r.Folder,folder)).ToArray():[];
    }

    static InvalidOperationException Changed()=>new("文件或目标季度已变化，请重新预览后再确认。");

    internal void Verify(LibraryState state)
    {
        var fresh=new CorrectionPlan(state,Input);
        if(!owners.SequenceEqual(fresh.owners)||!slots.SequenceEqual(fresh.slots)||
           !versions.SequenceEqual(fresh.versions)||!Moves.SequenceEqual(fresh.Moves)||!rules.SequenceEqual(fresh.rules))
            throw Changed();
    }
}
