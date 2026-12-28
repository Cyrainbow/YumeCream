using System.IO;
using System.Net;
using System.Net.Http;

namespace AnimeDesk;

// Dispatcher-agnostic. Called on the library owner context. Only the current
// operation can publish results, and a dialog can cancel only its own token.
internal sealed partial class MetadataJobs : IDisposable
{
    readonly LibraryState state;
    readonly MetadataWriter writer;
    readonly BangumiClient api;
    readonly BangumiCatalog catalog;
    readonly Action refresh;
    readonly Action<string> toast;
    readonly HashSet<string> notifiedFiles = [];
    // The HTTP client is bound to this preference object for its whole lifetime.
    // A restored profile needs its own coordinator, even when the library object survives.
    readonly Settings P;
    bool Current=>!disposed&&ReferenceEquals(state.Prefs,P);
    CancellationTokenSource? job;
    CancellationToken jobOwner;
    internal bool Owns(CancellationToken owner)=>owner.CanBeCanceled&&owner==jobOwner;
    bool automaticJob;
    bool disposed;
    string statusText = "";
    internal event Action? StatusChanged;
    internal Action<string>? DesktopNotify { get; set; }
    internal readonly MetadataBatchRunner Runner;
    internal bool Automatic=>automaticJob;
    internal bool Publishing=>importJob||batches.Processing;

    internal MetadataJobs(LibraryState state,string root,BangumiClient api,BangumiCatalog catalog,
        MetadataWriter writer,Action refresh,Action<string> toast)
    {
        this.state=state;this.api=api;this.catalog=catalog;this.writer=writer;
        this.refresh=refresh;this.toast=toast;
        P=state.Prefs;
        batches=new(state,root);
        Runner=new(state,batches,writer,(term,ct)=>catalog.SearchAsync(term,ct),catalog.LoadAsync,SetStatus);
        foreach(var s in state.Seasons)foreach(var f in s.Episodes.SelectMany(e=>e.Files))notifiedFiles.Add(f.Id);
    }

    public void Cancel() { batches.DiscardPending();job?.Cancel();api.Reset(); }
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        StatusChanged=null;
        batches.DiscardPending();
        job?.Cancel();
        api.Dispose();
    }
    bool AutoEnabled => Current && batches.AutomaticAllowed;
    internal static (int y,int q) Quarter => (DateTime.Today.Year,(DateTime.Today.Month-1)/3+1);
    internal static string CurrentKey => "season-"+Quarter.y+"-"+Quarter.q;

    internal void SetStatus(string status)
    {
        statusText=status;
        if(Current)StatusChanged?.Invoke();
    }
    static string Reason(Exception e) => e switch
    {
        MetadataBackupException => e.Message,
        TimeoutException => "连接有点慢，稍后可重试。",
        HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } => "请求较多，稍后可重试。",
        HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.Forbidden } => "这条资料暂时无法访问。",
        InvalidDataException => "没有找到可用的番剧资料。",
        UnauthorizedAccessException or IOException => "暂时不能保存，请检查本地可用空间和权限。",
        _ => "暂时无法连接 Bangumi，请稍后重试或检查网络设置。"
    };

    // Serialise metadata writes and keep all continuations that touch the library on the dispatcher.
    internal async Task RunAsync(Func<CancellationToken,Task<string>> work, bool automatic=false, Action<string>? message=null,
        List<Season>? imports=null,CancellationToken owner=default)
    {
        void Say(string t)
        {
            if(!Current||owner.IsCancellationRequested)return;
            SetStatus(t);
            if(Current&&!owner.IsCancellationRequested&&!automatic&&t!="") (message??toast)(t);
        }
        if(!Current || (automatic && (!AutoEnabled || CoolingDown)))return;
        if(P.Offline) { Say("当前为完全离线，可在网络设置中切换。");return; }
        if(job!=null) { if(!automatic) (message??toast)("资料正在更新，请稍后再试。");return; }
        if(RateLimited){Say("Bangumi 暂时限制了请求，请稍后重试。");return;}
        if(!automatic)api.ClearNetworkFailure();
        using var cts=owner.CanBeCanceled?CancellationTokenSource.CreateLinkedTokenSource(owner):new CancellationTokenSource();
        job=cts;
        jobOwner=owner;
        automaticJob=automatic;
        importJob=imports!=null;
        var before=Runner.Version;
        bool completed=false;
        try
        {
            SetStatus("正在连接 Bangumi…");
            cts.Token.ThrowIfCancellationRequested();
            if(!Current)return;
            var result=await work(cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            if(!Current)return;
            if(NetworkFault(null)){
                FinishNetwork(true,automatic);
                if(imports!=null)FailedImport(imports);
            }else{
                completed=true;
                FinishNetwork(false,automatic);
            }
            Say(result);
            if(completed && imports!=null && Current && result!="")toast(result);
        }
        catch(Exception ex) {
            if(!cts.IsCancellationRequested && Current && NetworkFault(ex)){
                FinishNetwork(true,automatic);
                if(imports!=null)FailedImport(imports);
            }
            Say(cts.IsCancellationRequested||ex is OperationCanceledException?"已停止，完成的内容已保留。":Reason(ex));
        }
        finally{
            // A page was dismissed, not a request to stop scheduled import work.
            if(owner.IsCancellationRequested)statusText="";
            batches.FinishJob(completed||owner.IsCancellationRequested);
            job=null;jobOwner=default;automaticJob=false;importJob=false;
            if(Current){
                if(before!=Runner.Version){
                    if(automatic)RefreshLibrary?.Invoke();else refresh();
                }
                StatusChanged?.Invoke();
                _=DrainImports();
            }
        }
    }

    internal DateTimeOffset RetryAfterUtc=>api.RetryAfterUtc;

    internal Task TestConnectionAsync(bool fromLibrary)
    {
        if(!Current)return Task.CompletedTask;
        if(fromLibrary)toast("正在测试 Bangumi 连接…");
        return RunAsync(async ct=>{
            var data=await api.ProbeAsync(false,ct);
            ct.ThrowIfCancellationRequested();
            if(!Current)return "";
            if(api.NetworkFailed || RateLimited)return data+"　·　已暂停后续请求";
            var image=await api.ProbeAsync(true,ct);
            return data+"　·　"+image;
        },message:fromLibrary?toast:_=>{});
    }

    // The user approved exactly the seasons and associations in the preview.
    internal Task ConfirmedBatchAsync(IReadOnlyList<MetadataTarget> preview,bool force)
    {
        if(!Current)return Task.CompletedTask;
        bool Valid()=>preview.Count>0&&preview.All(t=>t.Current(state)&&BgmMerge.BatchEligible(t.Season));
        if(!Valid()){
            const string changed="待更新资料已变化，请重新核对。";
            if(!Busy)SetStatus(changed);
            toast(changed);
            return Task.CompletedTask;
        }
        return RunAsync(ct=>{
            // Status subscribers may have changed the library during dispatch.
            if(!Valid())throw new OperationCanceledException(ct);
            return BatchAsync(preview.Select(t=>t.Season).ToList(),force,false,ct);
        });
    }

    internal async Task UpdateAsync()
    {
        if(!AutoEnabled || CoolingDown || !(P.AutoMetadata||P.AutoDiscovery||P.AutoCalendar))return;
        await RunAsync(async ct=>{
            bool Stale(string key,double hours) => catalog.Cached(key) is not {} b ||
                b.UpdatedUtc.AddHours(hours)<DateTime.UtcNow;
            if (P.AutoDiscovery && AutoEnabled && Stale(CurrentKey,24))
            {
                var (y,q)=Quarter;
                var board=await catalog.BoardAsync(CurrentKey,ct,"heat",y,q);
                if(!AutoEnabled)return "";
                await LoadThumbs(board.Items.Take(12),ct);
            }
            if (P.AutoCalendar && AutoEnabled && Stale("calendar",6))
            {
                var calendar=await catalog.BoardAsync("calendar",ct);
                ct.ThrowIfCancellationRequested();
                if(Current&&P.AutoCalendar)NotifyCalendar(calendar);
            }
            if(!Current)return "";
            var targets=batches.Scheduled(DateTime.UtcNow);
            return targets.Count==0?"":await BatchAsync(targets,true,true,ct);
        },true);
    }

    internal void NotifyCalendar(BgmBoard board)
    {
        if(!Current)return;
        foreach(var text in writer.RecordNotices(board,DateTime.Today))
            (DesktopNotify??toast)(text);
    }

    public Task OnImportedAsync(List<Season> all,bool invite=false)
    {
        if(!Current) return Task.CompletedTask;
        var added=all.Where(x=>x.Episodes.SelectMany(e=>e.Files).Count(f=>notifiedFiles.Add(f.Id))>0).ToList();
        writer.ImportTitles(added);
        if(P.NotifyLocal && !P.Private && added.Count>0)
            (DesktopNotify??toast)(added.Count==1?$"{added[0].Name} · 已发现新视频。":$"{added.Count} 部番剧有新视频。");
        return PlanImport(all,invite);
    }

    internal Task<string> BatchAsync(List<Season> targets,bool force,bool automatic,CancellationToken ct)
        =>Runner.RunAsync(targets,force,automatic,importJob,ct);

    internal Task<MetadataLookup.Results> SearchMatches(Season season,string term,CancellationToken ct)=>
        new MetadataLookup(state,(title,token)=>catalog.SearchAsync(title,token),catalog.LoadAsync).ManualAsync(season,term,ct);

    internal async Task LoadThumbs(IEnumerable<BangumiSnapshot> entries,CancellationToken ct,Action? loaded=null)
    {
        foreach(var pair in entries.Where(x=>x.Cover!="").Chunk(2))
        {
            ct.ThrowIfCancellationRequested();
            if(!Current)return;
            try
            {
                await Task.WhenAll(pair.Select(x=>api.PictureAsync(x.Cover,ct)));
                ct.ThrowIfCancellationRequested();
                if(Current)loaded?.Invoke();
            }
            catch (Exception e) when(!ct.IsCancellationRequested)
            {
                if(e is not HttpRequestException {StatusCode:HttpStatusCode.NotFound})break;
            }
        }
    }
}
