namespace AnimeDesk;

// Only fields editable in the details dialog. No snapshots of playback, reviews,
// remote scores, episode trees or the rest of the library.
internal sealed record SeasonDetails(string Name,string Series,int Number,int Total,int Year,bool Finished,
    string Summary,List<string> Aliases,List<string> Genres,List<string> Tags,List<string> Collections)
{
    internal static SeasonDetails Read(Season s)=>new(s.Name,s.Series,s.Number,s.Total,s.Year,s.Finished,
        s.Summary,s.Aliases,s.Genres,s.Tags,s.Collections);

    // Modal WPF dialogs still process dispatcher callbacks. Preserve metadata
    // that completed while the form was open unless the user changed that field.
    internal SeasonDetails Merge(SeasonDetails initial,Season live)=>new(
        Name==initial.Name?live.Name:Name,Series==initial.Series?live.Series:Series,
        Number==initial.Number?live.Number:Number,Total==initial.Total?live.Total:Total,
        Year==initial.Year?live.Year:Year,Finished==initial.Finished?live.Finished:Finished,
        Summary==initial.Summary?live.Summary:Summary,
        Aliases.SequenceEqual(initial.Aliases)?live.Aliases:Aliases,
        Genres.SequenceEqual(initial.Genres)?live.Genres:Genres,
        Tags.SequenceEqual(initial.Tags)?live.Tags:Tags,
        Collections.SequenceEqual(initial.Collections)?live.Collections:Collections);

    internal void Write(Season s)
    {
        (s.Name,s.Series,s.Number,s.Total,s.Year,s.Finished)=(Name,Series,Number,Total,Year,Finished);
        (s.Summary,s.Aliases,s.Genres,s.Tags,s.Collections)=(Summary,Aliases,Genres,Tags,Collections);
    }

    internal HashSet<string> Locks(Season s)
    {
        var locks=new HashSet<string>(s.Locked,s.Locked.Comparer);
        if(Name!=s.Name)locks.Add(nameof(s.Name));
        if(Summary!=s.Summary)locks.Add(nameof(s.Summary));
        if(Year!=s.Year)locks.Add(nameof(s.Year));
        if(Total!=s.Total)locks.Add(nameof(s.Total));
        if(Finished!=s.Finished)locks.Add(nameof(s.Finished));
        if(!Genres.SequenceEqual(s.Genres))locks.Add(nameof(s.Genres));
        if(!Aliases.SequenceEqual(s.Aliases))locks.Add(nameof(s.Aliases));
        return locks;
    }
}

// The dispatcher owns all writes. Each command is synchronous from validation
// through persistence. Re-read the affected values when committing, not when a
// dialog opens or before an asynchronous backup.
internal sealed class ArchiveEdits(LibraryState state,Action save,Action<string>? requireRelease=null)
{
    void RequireCurrent(Season season)
    {
        if(!state.Seasons.Contains(season))throw new InvalidOperationException("档案已变化，请重新打开。");
    }

    internal Season Edit(Season? existing,SeasonDetails details)
    {
        if(existing!=null)RequireCurrent(existing);
        var season=existing??new Season();
        var changed=existing==null||season.Series!=details.Series||season.Number!=details.Number;
        if(string.IsNullOrWhiteSpace(details.Name)||(changed&&string.IsNullOrWhiteSpace(details.Series))||
           details.Number<0||details.Year<0||details.Total<0)throw new ArgumentException("请检查名称、年份、季度和总集数。");
        if(changed&&SeasonIdentity.Occupied(state,season,details.Series,details.Number))
            throw new InvalidOperationException("这个系列的该季已有档案，请核对系列和季度。");
        var old=SeasonDetails.Read(season);
        var identity=(season.Locked,season.ImportSource,season.SeasonDecision);
        try{
            if(changed&&existing!=null){
                season.CaptureImportSource();
                season.SeasonDecision=null;
            }
            season.Locked=details.Locks(season);
            details.Write(season);
            if(existing==null)state.Seasons.Add(season);
            save();
            return season;
        }catch{
            if(existing==null)state.Seasons.Remove(season);
            old.Write(season);
            (season.Locked,season.ImportSource,season.SeasonDecision)=identity;
            throw;
        }
    }

    internal void SetArtwork(Season season,string path,bool background,bool home=false)
    {
        RequireCurrent(season);
        var prefs=state.Prefs;
        var prior=(season.Cover,season.Background,season.Locked);
        var hero=(prefs.Hero,prefs.HeroId);
        try{
            if(background||home)season.Background=path;
            else season.Cover=path;
            season.Locked=new(season.Locked,season.Locked.Comparer){
                background||home?nameof(season.Background):nameof(season.Cover)};
            if(home)(prefs.Hero,prefs.HeroId)=("指定作品",season.Id);
            save();
        }catch{
            (season.Cover,season.Background,season.Locked)=prior;
            if(home)(prefs.Hero,prefs.HeroId)=hero;
            throw;
        }
    }

    internal void RenameCollection(string current,string title)
    {
        if(title==current)return;
        var affected=state.Seasons.Where(s=>s.Collections.Contains(current))
            .Select(s=>(Season:s,Old:s.Collections)).ToArray();
        try{
            foreach(var (season,old) in affected){
                var items=old.Where(c=>c!=current).ToList();
                if(title!=""&&!items.Contains(title))items.Add(title);
                season.Collections=items;
            }
            save();
        }catch{
            foreach(var (season,old) in affected)season.Collections=old;
            throw;
        }
    }

    // A deletion drops references, never media files. Do not detach the versions
    // of a season that is going away. Playback pointers stay valid on failure.
    internal void Delete(Season season)
    {
        RequireDelete(season);
        MediaChanges.Run(changes=>{
            var surviving=state.Seasons.Where(other=>other!=season).SelectMany(s=>s.Episodes)
                .SelectMany(e=>e.Files).Select(f=>f.Path).ToHashSet(FolderBindings.Comparer);
            foreach(var file in season.Episodes.SelectMany(e=>e.Files))
                if(file.Path!=""&&!surviving.Contains(file.Path))changes.Ignore(state.IgnoredPaths,file.Path);
            changes.RemoveWhere(state.History,h=>h.SeasonId==season.Id);
            changes.RemoveWhere(state.Captures,c=>c.SeasonId==season.Id);
            changes.RemoveWhere(state.FolderRules,r=>r.SeasonId==season.Id);
            if(state.Prefs.HeroId==season.Id)changes.Set(season.Id,"",id=>state.Prefs.HeroId=id);
            changes.Remove(state.Seasons,season);
        },save);
    }

    // Check before the dialog and again at the synchronous commit boundary.
    internal void RequireDelete(Season season)
    {
        RequireCurrent(season);
        if(string.IsNullOrWhiteSpace(season.Id)||state.Seasons.Count(s=>s.Id==season.Id)!=1)
            throw new InvalidOperationException("档案归属不明确，请先核对。");
        if(!state.Captures.Any(c=>c.SeasonId==season.Id))return;
        if(requireRelease==null)throw new InvalidOperationException("暂时无法核验截图，请稍后重试。");
        requireRelease(season.Id);
    }

    internal void RemoveHistory(WatchSession entry)
    {
        if(!state.History.Contains(entry))return;
        MediaChanges.Run(changes=>{changes.Remove(state.History,entry);},save);
    }

    internal void ClearHistory()=>MediaChanges.Run(changes=>changes.RemoveWhere(state.History,_=>true),save);
}
