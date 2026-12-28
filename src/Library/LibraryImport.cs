namespace AnimeDesk;

// Commit scan results and any explicit reassignment together. Only a successful
// commit returns candidates for a view refresh or subsequent metadata requests.
internal static class LibraryImport
{
    internal static SeasonFileLink.Preview PreviewLink(LibraryState state,LibraryScan scan,string[] paths,
        Season target,CancellationToken cancellation=default)=>MediaChanges.Preview(changes=>
    {
        cancellation.ThrowIfCancellationRequested();
        var request=new SeasonFileLink(state,scan,paths,target);
        LibraryScanner.Apply(state,scan,changes,target,request.Selected);
        return request.Assign(changes,cancellation);
    });

    internal static (string Report,List<Season> Added,bool FirstImport) Apply(LibraryState state,LibraryScan scan,
        string[] paths,Season? link,Action? save=null,CancellationToken cancellation=default,SeasonFileLink.Preview? approved=null)
        =>MediaChanges.Run(changes=>Reconcile(state,scan,paths,link,changes,cancellation,approved),save);

    // A successful parse can still leave exactly the same review decision.
    // Only background monitoring may suppress an empty commit. Manual imports
    // can own additional view preference changes outside this journal.
    internal static (string Report,List<Season> Added,bool FirstImport)? Monitor(LibraryState state,LibraryScan scan,
        string[] paths,Action save,CancellationToken cancellation)
    {
        if(LibraryScanner.Unchanged(state,scan))return null;
        return MediaChanges.Run<(string,List<Season>,bool)?>(changes=>{
            var result=Reconcile(state,scan,paths,null,changes,cancellation,null);
            if(!changes.Changed)return null;
            save();
            return result;
        });
    }

    static (string,List<Season>,bool) Reconcile(LibraryState state,LibraryScan scan,string[] paths,Season? link,
        MediaChanges changes,CancellationToken cancellation,SeasonFileLink.Preview? approved)
    {
        cancellation.ThrowIfCancellationRequested();
        if(approved!=null&&link==null)throw new ArgumentException(nameof(link));
        var request=link==null?null:new SeasonFileLink(state,scan,paths,link);
        var known=state.Seasons.ToDictionary(s=>s.Id,s=>s.Episodes.Sum(e=>e.Files.Count));
        var report=LibraryScanner.Apply(state,scan,changes,link,request?.Selected);
        if(request!=null){
            var current=request.Assign(changes,cancellation);
            approved?.Verify(current);
        }
        var added=state.Seasons.Where(s=>!LibraryScanner.IsFolderReview(s)&&
            (!known.ContainsKey(s.Id)||s.Episodes.Sum(e=>e.Files.Count)>known[s.Id])).ToList();
        cancellation.ThrowIfCancellationRequested();
        return (report.Report(state),added,known.Count==0);
    }

    internal static void RemoveEmpty(LibraryState state,Season s,Season? keep)=>MediaChanges.Run(c=>RemoveEmpty(state,s,keep,c));

    internal static void RemoveEmpty(LibraryState state,Season s,Season? keep,MediaChanges changes)=>
        SeasonRetention.RemoveEmpty(state,s,keep,changes);
}

// Removing an automatically created shell after reassignment or legacy
// cleanup must never leave a preference, rule or season decision orphaned.
internal static class SeasonRetention
{
    internal static void RemoveEmpty(LibraryState state,Season s,Season? keep,MediaChanges changes)
    {
        if(s!=keep&&s.Episodes.Count==0&&Untouched(s)&&!References(state).Contains(s.Id))
            changes.Remove(state.Seasons,s);
    }

    internal static IEnumerable<string> References(LibraryState state)=>
        state.History.Select(h=>h.SeasonId).Concat(state.Captures.Select(c=>c.SeasonId))
            .Concat(SeasonReferences(state));

    internal static IEnumerable<string> SeasonReferences(LibraryState state)=>
        state.FolderRules.Select(r=>r.SeasonId).Append(state.Prefs.HeroId)
            .Concat(state.Seasons.Select(s=>s.SeasonDecision).OfType<SeasonDecision>().Select(d=>d.PreviousId));

    internal static bool Untouched(Season s)=>s.Series==s.Name&&s.BangumiId==0&&s.SeasonDecision==null&&s.ImportSource==null&&
        (s.FolderReviewSource is not {} origin||s.Series==Season.ReviewPrefix+origin.Series&&s.Number==origin.Number)&&
        !s.Favorite&&!s.Manual&&s.Status=="未标记"&&s.Rating==0&&s.Round==1&&s.AutoStartSeconds==null&&
        s.Summary==""&&s.Cover==""&&s.Background==""&&s.Year==0&&s.Total==0&&!s.Finished&&s.Score==0&&
        s.Review==""&&s.Draft==""&&!s.DraftActive&&s.ReviewUtc==default&&
        s.Aliases.Count+s.Genres.Count+s.Tags.Count+s.Collections.Count+s.Locked.Count==0;
}
