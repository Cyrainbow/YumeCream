using AnimeDesk;

// No Window, Dispatcher, HTTP handler or clock-dependent sleeps are needed.
internal static class MetadataBatchPlannerChecks
{
    internal static void Run(string root,Action<bool,string> check)
    {
        var active=new Season{Name="山间邮局"};
        var first=new Season{Name="海岸来信"};
        var second=new Season{Name="天空来信"};
        var removed=new Season{Name="即将删除"};
        var ambiguous=new Season{Name="未确认",Number=0};
        var bonus=new Season{Name="特典合集",Episodes=[new(){Kind="CD"}]};
        var state=new LibraryState{Seasons=[active,first,second,removed,ambiguous,bonus]};
        var plan=new MetadataBatchPlanner(state,root);
        plan.OnImport([bonus,ambiguous,first,first],true,false);
        check(plan.OfferImport && plan.TakeOffered().SequenceEqual([first]) &&
            !plan.OfferImport && plan.TakeImports(false).Count==0,
            "invitation deduplicates safe titles without admitting unapproved work");

        state.Prefs.ImportMetadata=true;
        var batch=plan.BeginBatch([active,active,bonus]);
        plan.OnImport([active,second,first,second,ambiguous,bonus,removed],false,false);
        state.Seasons.Remove(removed);
        ambiguous.NeedsMatch=true;
        check(plan.Processing && batch.SequenceEqual([active]),"manual batch also reserves active targets");
        plan.FinishJob(true);
        check(!plan.Processing && plan.TakeImports(false).SequenceEqual([first,second]) &&
            plan.TakeImports(false).Count==0,"drain rechecks eligibility and preserves library order");

        plan.OnImport([first],false,false);
        state.Prefs.Private=true;
        check(plan.TakeImports(false).Count==0 && plan.Retry([first]).Count==0,
            "privacy cancels both queued work and a prior retry action");
        state.Prefs.Private=false;
        plan.OnImport([first],false,false);
        plan.FinishJob(false);
        plan.OnImport([second],true,true);
        check(plan.TakeImports(false).Count==0 && plan.Retry([first,removed,ambiguous]).SequenceEqual([first]),
            "failed jobs and paused imports do not leak into retries");
        state.Prefs.ImportMetadata=false;
        check(plan.Retry([first]).Count==0,"revoking import consent also disables old retry actions");

        var now=new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc);
        Season Matched(int id,bool ended,int ageDays)=>new(){
            BangumiId=id,Finished=ended,Metadata=new(){Id=id,FetchedUtc=now.AddDays(-ageDays)}};
        var airing=Matched(1,false,2);
        var ended=Matched(2,true,31);
        var incomplete=Matched(3,true,0);
        incomplete.Metadata.Incomplete=true;
        state.Seasons=[airing,ended,Matched(4,false,1),Matched(5,true,30),incomplete,bonus,ambiguous];
        state.Prefs=new Settings{AutoMetadata=true};
        check(plan.Scheduled(now).SequenceEqual([airing,ended,incomplete]),
            "scheduled refresh retains separate airing, finished and incomplete policies");
        state.Prefs.Offline=true;
        check(plan.Scheduled(now).Count==0,"offline prevents scheduled selections after settings change");
    }
}
