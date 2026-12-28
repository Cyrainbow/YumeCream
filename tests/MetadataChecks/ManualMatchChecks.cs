using AnimeDesk;
using System.IO;
using System.Text.Json;

internal static class ManualMatchChecks
{
    sealed class Fixture : IDisposable
    {
        internal readonly Season Local=new(){Name="自定标题",Series="Aster R",Locked=[nameof(Season.Name)],
            NeedsMatch=true,Rating=9, Episodes=[new(){Number=1,Files=[new(){Position=84}]}]};
        internal readonly Season First=new(){Series="Aster",Name="星之路",BangumiId=10,Metadata=new(){
            Id=10,Name="星之路",Date="2010-01-01",Platform="TV",Related=[new(20,"星之路R","续集",true)]}};
        internal readonly BangumiSnapshot Detail=new(){Id=20,Name="星之路R",Date="2013-03-01",Total=24,
            Platform="TV",FetchedUtc=DateTime.UtcNow,Related=[new(10,"星之路","前传",true)]};
        internal readonly LibraryState State;
        internal readonly MetadataJobs Jobs;
        internal readonly MetadataLookup Lookup;
        internal readonly MetadataWriter Writer;
        internal readonly List<string> Terms=[];
        internal readonly List<int> Loads=[];
        internal Func<Task<List<BangumiSnapshot>>>? SearchResponse;
        internal Func<Task<BangumiSnapshot>>? DetailResponse;
        internal bool FailSave;
        internal int Writes;
        internal string Saved="";

        internal Fixture(string root)
        {
            State=new(){Seasons=[Local,First]};
            Writer=new(State,root,Save);
            var api=new BangumiClient(root,State.Prefs,()=>throw new InvalidOperationException("unexpected network"));
            Jobs=new(State,root,api,new(api,root),Writer,()=>{},_=>{});
            Lookup=new(State,(text,_)=>{
                Terms.Add(text);
                return SearchResponse?.Invoke()??Task.FromResult<List<BangumiSnapshot>>([First.Metadata]);
            },Load);
        }

        internal Task<BangumiSnapshot> Load(int id,CancellationToken ct,bool force)
        {
            Loads.Add(id);
            return DetailResponse?.Invoke()??Task.FromResult(Detail.Copy());
        }

        internal ManualMatch Open()=>new(State,Local,Jobs,Lookup.ManualAsync,Load,Writer);

        internal void Save()
        {
            if(FailSave)throw new IOException();
            Saved=JsonSerializer.Serialize(State);
            Writes++;
        }
        public void Dispose()=>Jobs.Dispose();
    }

    internal static async Task Run(string root,Action<bool,string> check)
    {
        using var f=new Fixture(root);
        var target=MetadataTarget.Capture(f.Local);
        var matches=await f.Lookup.ManualAsync(f.Local,BgmMerge.Query(f.Local),default);
        check(matches.Selected is {Id:20,Relation:not null}&&matches.Items[0].Id==20&&
            SeasonLinks.LookupHint(f.State,f.Local)?.Id==20&&target.Current(f.State)&&f.Writes==0,
            "manual search recommends a verified sequel without changing the release");
        var byId=await f.Lookup.ManualAsync(f.Local," #20 ",default);
        check(byId.Items.Single().Id==20&&f.Terms.SequenceEqual(["Aster R"])&&f.Loads.SequenceEqual([20,20])&&f.Writes==0,
            "manual ID lookup bypasses the title query and waits for confirmation");
        f.Local.BangumiId=30;
        check(!target.Current(f.State),"a different binding invalidates the original manual target");

        await Candidates(root,check);
        await Stale(root,check);
        await Cancellation(root,check);
        await ChangedDuringConfirm(root,check);
        await RepeatAndRebind(root,check);
        await SaveAndRetry(root,check);
    }

    static async Task Candidates(string root,Action<bool,string> check)
    {
        using var f=new Fixture(root);
        using var dialog=f.Open();
        check(dialog.Input=="Aster R"&&dialog.Shortcut?.Id==20,"manual dialog opens on the local release with one shortcut");
        var initial=dialog.Message;
        dialog.Edit("New");
        check(dialog.Message==initial&&dialog.Shortcut==null,"initial editing retains the original search instructions");
        foreach(string text in new[]{"  ","private.mkv",new string('a',129)}){
            dialog.Edit(text);
            await dialog.SearchAsync();
        }
        check(f.Terms.Count==0&&f.Loads.Count==0&&dialog.Shortcut==null,"invalid manual input stays local");
        dialog.Edit("Aster R");
        check(dialog.ShortcutQuery()=="#20","restoring the release restores its shortcut");
        f.First.Metadata.Related.Clear();
        check(dialog.ShortcutQuery()==null,"an obsolete predecessor shortcut cannot trigger an ID search");
        f.First.Metadata.Related.Add(new(20,"星之路R","续集",true));
        await dialog.SearchAsync();
        var list=dialog.Candidates;
        var top=list[0];
        check(top.Item.Id==20&&top.Note=="前作关联"&&f.Writes==0,"predecessor evidence is shown before confirmation");
        dialog.View(list[1]);
        check(dialog.Preview==null&&dialog.Message.Contains(f.First.Name),"already owned subject rejected on preview");
        dialog.View(top);
        check(dialog.Preview==top&&f.Writes==0,"viewing a recommendation is read only");
        dialog.Back();
        await dialog.ConfirmAsync(top);
        check(dialog.Preview==null&&dialog.Candidates==list&&f.Loads.Count==1&&f.Writes==0,
            "back keeps the original list and invalidates an old confirm button");
        dialog.Edit("Different");
        dialog.View(top);
        check(dialog.Shortcut==null&&dialog.Candidates.Count==0&&dialog.Preview==null,"editing removes stale choices immediately");
        f.SearchResponse=()=>Task.FromResult<List<BangumiSnapshot>>([new(){Id=50,Name="Different"},new(){Id=60,Name="Different"}]);
        await dialog.SearchAsync();
        check(dialog.Candidates.Count==2&&dialog.Candidates.All(c=>c.Note=="")&&f.Loads.Count==1&&f.Writes==0,
            "custom ambiguous search is literal with no sequel promotion");
        dialog.Edit("#20");
        await dialog.SearchAsync();
        check(dialog.Candidates.Single().Item.Id==20&&f.Terms.Count==2&&f.Writes==0,"ID search stays a manual choice");
    }

    static async Task Stale(string root,Action<bool,string> check)
    {
        async Task Reject(string label,Action<Fixture> change,bool beforeLoad=false)
        {
            using var f=new Fixture(root);
            using var dialog=f.Open();
            await dialog.SearchAsync();
            var item=dialog.Candidates[0];
            dialog.View(item);
            var gate=new TaskCompletionSource<BangumiSnapshot>();
            f.DetailResponse=()=>gate.Task;
            if(beforeLoad)change(f);
            var confirm=dialog.ConfirmAsync(item);
            if(!beforeLoad)change(f);
            gate.SetResult(f.Detail.Copy());
            await confirm;
            check(dialog.Completion==null&&f.Writes==0&&f.Loads.Count==(beforeLoad?1:2),"stale manual confirmation rejected: "+label);
        }
        await Reject("rebound after preview",f=>f.Local.BangumiId=78,true);
        await Reject("claimed after preview",f=>f.State.Seasons.Add(new(){BangumiId=20}),true);
        await Reject("released while waiting",f=>f.State.Seasons.Remove(f.Local));
        await Reject("changed season",f=>f.Local.Number=3);
        await Reject("replacement profile",f=>f.State.Prefs=new());
        await Reject("connection revoked",f=>f.State.Prefs.Offline=true);
        await Reject("pending owner",f=>f.Local.FolderReviewSource=new("Aster R",1));
        await Reject("concurrent duplicate",f=>f.State.Seasons.Add(new(){BangumiId=20}));
        await Reject("wrong detail",f=>f.Detail.Id=99);
        using var f=new Fixture(root);
        using var dialog=f.Open();
        f.SearchResponse=()=>{f.Local.Number=7;return Task.FromResult<List<BangumiSnapshot>>([]);};
        await dialog.SearchAsync();
        check(dialog.Candidates.Count==0&&f.Writes==0,"change during search invalidates results before display");
    }

    static async Task Cancellation(string root,Action<bool,string> check)
    {
        using var f=new Fixture(root);
        var slow=new TaskCompletionSource<List<BangumiSnapshot>>();
        f.SearchResponse=()=>slow.Task;
        using var dialog=f.Open();
        var pending=dialog.SearchAsync();
        await dialog.SearchAsync();
        using(var second=f.Open())await second.SearchAsync();
        check(f.Jobs.Busy&&f.Terms.Count==1,"another dialog cannot issue or cancel an active manual query");
        dialog.Edit("Other");
        var obsolete=dialog.SearchAsync();
        dialog.Edit("Latest");
        var latest=dialog.SearchAsync();
        f.SearchResponse=()=>Task.FromResult<List<BangumiSnapshot>>([new(){Id=20,Name="Latest"}]);
        slow.SetResult([new(){Id=77,Name="Obsolete"}]);
        await Task.WhenAll(pending,obsolete,latest);
        check(f.Terms.SequenceEqual(["Aster R","Latest"])&&dialog.Candidates.Single().Item.Id==20&&f.Loads.Count==0,
            "late response and superseded queued edit cannot replace the latest query");
        var gate=new TaskCompletionSource<BangumiSnapshot>();
        f.DetailResponse=()=>gate.Task;
        var item=dialog.Candidates.Single();
        dialog.View(item);
        pending=dialog.ConfirmAsync(item);
        await dialog.ConfirmAsync(item);
        dialog.Dispose();
        gate.SetResult(f.Detail.Copy());
        await pending;
        check(f.Loads.Count==1&&f.Writes==0&&dialog.Completion==null&&!f.Jobs.Busy,"double confirm followed by close drops late detail");
        using var reopened=f.Open();
        await reopened.SearchAsync();
        check(reopened.Candidates[0].Item.Id==20&&f.Writes==0,"reopening after cancellation can issue an independent search");
    }

    static async Task ChangedDuringConfirm(string root,Action<bool,string> check)
    {
        using var f=new Fixture(root);
        using var dialog=f.Open();
        await dialog.SearchAsync();
        var selected=dialog.Candidates[0];
        dialog.View(selected);
        var gate=new TaskCompletionSource<BangumiSnapshot>();
        f.DetailResponse=()=>gate.Task;
        var pending=dialog.ConfirmAsync(selected);
        dialog.Edit("Replacement");
        var next=dialog.SearchAsync();
        dialog.Edit("Unsubmitted");
        gate.SetResult(f.Detail.Copy());
        await Task.WhenAll(pending,next);
        check(dialog.Candidates.Count==0&&dialog.Preview==null&&dialog.Completion==null&&f.Local.BangumiId==0&&
            f.Terms.Count==1&&f.Writes==0&&dialog.Message.Contains("重新搜索"),
            "edits invalidate an in-flight confirmation and a queued replacement search");
    }

    static async Task RepeatAndRebind(string root,Action<bool,string> check)
    {
        using var f=new Fixture(root);
        f.Local.BangumiId=77;
        f.Local.Metadata=new(){Id=77,Name="previous"};
        using var dialog=f.Open();
        var slow=new TaskCompletionSource<List<BangumiSnapshot>>();
        f.SearchResponse=()=>slow.Task;
        var pending=dialog.SearchAsync();
        dialog.Edit("different");
        dialog.Edit(f.Local.Series);
        slow.SetResult([new(){Id=77,Name="previous"}]);
        await pending;
        check(dialog.Candidates.Count==0&&dialog.Preview==null&&f.Writes==0,
            "editing back to the same term never resurrects an obsolete search");
        dialog.Edit("#20");
        await dialog.SearchAsync();
        var selected=dialog.Candidates.Single();
        dialog.View(selected);
        check(f.Local.BangumiId==77&&f.Writes==0,"a direct ID preview cannot silently replace a binding");
        await dialog.ConfirmAsync(selected);
        check(f.Local.BangumiId==20&&f.Writes==1&&f.Local.Name=="自定标题","explicit manual replacement preserves locked fields");

        using var offline=f.Open();
        f.State.Prefs.Offline=true;
        await offline.SearchAsync();
        check(offline.Blocked!=null&&f.Terms.Count==1&&f.Loads.Count==2,"manual matching cannot dispatch while offline");
    }

    static async Task SaveAndRetry(string root,Action<bool,string> check)
    {
        using var f=new Fixture(root);
        using var dialog=f.Open();
        await dialog.SearchAsync();
        var item=dialog.Candidates[0];
        dialog.View(item);
        f.FailSave=true;
        await dialog.ConfirmAsync(item);
        check(dialog.Preview==item&&dialog.Completion==null&&f.Local.BangumiId==0&&f.Local.NeedsMatch&&f.Writes==0,
            "manual save failure leaves the confirmed choice retryable");
        f.FailSave=false;
        f.Local.Draft="local";
        f.Save();
        Season Reload()=>JsonSerializer.Deserialize<LibraryState>(f.Saved)!.Seasons[0];
        check(Reload() is {BangumiId:0,NeedsMatch:true,Draft:"local"},"unrelated persistence does not revive a failed manual binding");
        await dialog.ConfirmAsync(item);
        await dialog.ConfirmAsync(item);
        var saved=Reload();
        check(dialog.Completion!=null&&f.Writes==2&&saved is {BangumiId:20,NeedsMatch:false,Rating:9,Name:"自定标题",Number:1}&&
              saved.Locked.Contains(nameof(Season.Name))&&saved.Metadata.Name=="星之路R"&&saved.Episodes[0].Files[0].Position==84,
            "retry writes exactly once, retaining manual lock, review and progress");
    }
}
