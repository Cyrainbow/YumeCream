namespace AnimeDesk;

// One planner per library, used on the library's owning thread. It selects
// seasons only. MetadataJobs owns cancellation. MetadataWriter owns commits.
internal sealed class MetadataBatchPlanner(LibraryState library,string root)
{
    readonly HashSet<Season> offered=[];
    readonly HashSet<Season> queued=[];
    readonly HashSet<Season> processing=[];
    Settings Prefs=>library.Prefs;
    internal bool AutomaticAllowed=>!Prefs.Private&&!Prefs.Offline;
    internal bool ImportEnabled=>Prefs.ImportMetadata==true || Prefs.AutoMetadata;
    internal bool OfferImport=>offered.Count>0 && AutomaticAllowed && Prefs.ImportMetadata==null && !Prefs.AutoMetadata;
    internal bool Processing=>processing.Count>0;

    static bool Eligible(Season s)=>!s.NeedsMatch && BgmMerge.BatchEligible(s);
    bool Missing(Season s)=>Eligible(s) && BgmMerge.Missing(s,root);
    internal static bool CanLookUp(Season s)=>s.BangumiId>0 || BgmMerge.BatchQuery(s)!="";

    // Only invite for titles safe to send. An opted-in batch may still include
    // ambiguous titles, which BatchAsync marks for review without sending them.
    internal void OnImport(IEnumerable<Season> seasons,bool invite,bool coolingDown)
    {
        if(!AutomaticAllowed)return;
        if(!ImportEnabled){
            if(invite && Prefs.ImportMetadata==null)
                offered.UnionWith(seasons.Where(Missing).Where(CanLookUp));
            return;
        }
        if(coolingDown)return;
        foreach(var s in seasons)
            if(!processing.Contains(s) && Missing(s))queued.Add(s);
    }

    internal List<Season> TakeOffered()
    {
        var recent=offered.ToList();
        offered.Clear();
        return recent;
    }

    // Selection can go stale while another job runs. Respect current consent,
    // drop deleted or newly matched seasons, and preserve library order.
    internal List<Season> TakeImports(bool coolingDown)
    {
        if(queued.Count==0)return [];
        var targets=AutomaticAllowed && ImportEnabled && !coolingDown
            ? library.Seasons.Where(queued.Contains).Where(Missing).ToList() : [];
        queued.Clear();
        return targets;
    }

    internal List<Season> Scheduled(DateTime utcNow)
    {
        if(!AutomaticAllowed || !Prefs.AutoMetadata)return [];
        return library.Seasons.Where(s=>Eligible(s) && (BgmMerge.Missing(s,root) ||
            s.Metadata.FetchedUtc.AddDays(s.Finished?30:1)<utcNow)).ToList();
    }

    // An explicit retry may bypass the local pause. Server limits still apply
    // in RunAsync, and a withdrawn opt-in always invalidates an old retry.
    internal List<Season> Retry(IEnumerable<Season> targets)=>
        AutomaticAllowed && ImportEnabled
            ? targets.Where(s=>library.Seasons.Contains(s) && Missing(s)).ToList() : [];

    internal List<Season> BeginBatch(IEnumerable<Season> targets)
    {
        var current=targets.Where(BgmMerge.BatchEligible).Distinct().ToList();
        processing.UnionWith(current);
        return current;
    }
    internal void DiscardPending()=>queued.Clear();
    internal void FinishJob(bool completed)
    {
        processing.Clear();
        if(!completed)DiscardPending();
    }
}
