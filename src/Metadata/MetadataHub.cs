using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace AnimeDesk;

/// <summary>Single UI-thread coordinator. The client never pushes remote content on its own.</summary>
public sealed partial class MetadataHub : IDisposable
{
    readonly Window owner;
    readonly LibraryState state;
    readonly string root;
    readonly Action save, refresh;
    readonly Action<Season> open;
    readonly Action<string> toast;
    readonly BangumiClient api;
    readonly BangumiCatalog catalog;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromHours(1) };
    readonly HashSet<string> notifiedFiles = [];
    Settings P => state.Prefs;
    CancellationTokenSource? job;
    bool automaticJob;
    bool disposed;
    string statusText = "";
    event Action? StatusChanged;
    public Action? OpenNetworkSettings { get; set; }
    public Action<string>? DesktopNotify { get; set; }
    public Action<Season>? SaveSeason { get; set; }
    public Action? BackupBeforeChanges { get; set; }

    public MetadataHub(Window owner, LibraryState state, string root, Action save,
        Action refresh, Action<Season> open, Action<string> toast)
    {
        this.owner=owner; this.state=state; this.root=root; this.save=save;
        this.refresh=refresh; this.open=open; this.toast=toast;
        api = new(root,P);
        catalog = new(api,root);
        foreach(var s in state.Seasons) foreach(var f in s.Episodes.SelectMany(e=>e.Files)) notifiedFiles.Add(f.Id);
        timer.Tick += (_,_)=>_ = UpdateAsync();
    }

    public void Cancel() { job?.Cancel(); api.Reset(); }
    public void Dispose() { disposed=true;timer.Stop();job?.Cancel();api.Dispose(); }
    bool AutoEnabled => !P.Private&&!P.Offline&&!disposed;
    static (int y,int q) Quarter => (DateTime.Today.Year,(DateTime.Today.Month-1)/3+1);
    static string CurrentKey => "season-"+Quarter.y+"-"+Quarter.q;

    void SetStatus(string status)
    {
        statusText=status;
        if(!disposed)StatusChanged?.Invoke();
    }
    static string Reason(Exception e) => e switch
    {
        TimeoutException => "连接有点慢，稍后可重试。",
        HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } => "请求较多，稍后可重试。",
        HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.Forbidden } => "这条资料暂时无法访问。",
        InvalidDataException => "没有找到可用的番剧资料。",
        UnauthorizedAccessException or IOException => "暂时不能保存，请检查本地可用空间和权限。",
        _ => "暂时无法连接 Bangumi，请稍后重试或检查网络设置。"
    };

    // Serialise metadata writes and keep all continuations that touch the library on the dispatcher.
    async Task RunAsync(Func<CancellationToken,Task<string>> work, bool automatic=false, Action<string>? message=null)
    {
        void Say(string t)
        {
            if(disposed) return;
            SetStatus(t);
            if(!automatic && t!="") (message??toast)(t);
        }
        if(disposed || (automatic && !AutoEnabled))return;
        if(P.Offline) { Say("当前为完全离线，可在网络设置中切换。");return; }
        if(job!=null) { if(!automatic) (message??toast)("资料正在更新，请稍后再试。");return; }
        using var cts = new CancellationTokenSource();
        job=cts;
        automaticJob=automatic;
        SetStatus("正在连接 Bangumi…");
        try
        {
            var result=await work(cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            Say(result);
        }
        catch(Exception ex) { Say(cts.IsCancellationRequested?"已停止，完成的内容已保留。":Reason(ex)); }
        finally{ job=null; automaticJob=false; if(!disposed)StatusChanged?.Invoke(); }
    }

    public Task OnStartupAsync()
    {
        timer.Start();
        return UpdateAsync();
    }

    async Task UpdateAsync()
    {
        if(!AutoEnabled || !(P.AutoMetadata||P.AutoDiscovery||P.AutoCalendar))return;
        await RunAsync(async ct=>{
            bool Stale(string key,double hours) => catalog.Cached(key) is not {} b ||
                b.UpdatedUtc.AddHours(hours)<DateTime.UtcNow;
            if (P.AutoDiscovery && AutoEnabled && Stale(CurrentKey,24))
            {
                var (y,q)=Quarter;
                var board=await catalog.BoardAsync(CurrentKey,ct,"heat",y,q);
                await LoadThumbs(board.Items.Take(12),ct);
            }
            if (P.AutoCalendar && AutoEnabled && Stale("calendar",6))
            {
                var calendar=await catalog.BoardAsync("calendar",ct);
                NotifyCalendar(calendar);
            }
            if (!P.AutoMetadata || !AutoEnabled) return "";
            var targets=state.Seasons.Where(s=>!s.NeedsMatch && BgmMerge.BatchEligible(s) && (BgmMerge.Missing(s,root) ||
                s.Metadata.FetchedUtc.AddDays(s.Finished?30:1)<DateTime.UtcNow)).ToList();
            return targets.Count==0?"":await BatchAsync(targets,true,true,ct);
        },true);
    }

    void NotifyCalendar(BgmBoard board)
    {
        if(P.Private||P.Offline||(!P.NotifyAiring&&!P.NotifyFinale))return;
        var today=DateTime.Today;
        string day="星期"+"日一二三四五六"[(int)today.DayOfWeek];
        bool changed=false;
        foreach(var s in state.Seasons.Where(x=>x.Status=="在看" && x.BangumiId>0 && !x.Finished))
        {
            if(!board.Items.Any(x=>x.Id==s.BangumiId&&x.Weekday==day))continue;
            if(P.NotifyAiring && s.LastCalendarNotice!=today.ToString("yyyy-MM-dd"))
            {
                s.LastCalendarNotice=today.ToString("yyyy-MM-dd"); changed=true;
                (DesktopNotify??toast)($"{s.Name} · 今天有放送安排，具体时间以官方为准。");
            }
            if(P.NotifyFinale && s.Total>1 && BgmMerge.Aired(s)==s.Total-1 && s.LastFinalNotice!=s.Total)
            {
                s.LastFinalNotice=s.Total;changed=true;
                (DesktopNotify??toast)($"{s.Name} · 按现有资料，即将迎来最后一集。");
            }
        }
        if(changed)save();
    }

    public Task OnImportedAsync(List<Season> all)
    {
        if(disposed) return Task.CompletedTask;
        var added=all.Where(x=>x.Episodes.SelectMany(e=>e.Files).Count(f=>notifiedFiles.Add(f.Id))>0).ToList();
        if(added.Any(s=>s.Metadata.Chapters.Count>0))
        {
            foreach(var s in added)BgmMerge.ApplyEpisodeTitles(s);
            save();
        }
        if(P.NotifyLocal && !P.Private && added.Count>0)
            (DesktopNotify??toast)(added.Count==1?$"{added[0].Name} · 已发现新视频。":$"{added.Count} 部番剧有新视频。");
        if(!AutoEnabled || !P.AutoMetadata)return Task.CompletedTask;
        var missing=all.Where(x=>!x.NeedsMatch && BgmMerge.BatchEligible(x) && BgmMerge.Missing(x,root)).ToList();
        if(missing.Count==0)return Task.CompletedTask;
        return RunAsync(ct=>BatchAsync(missing,false,true,ct),true);
    }

    async Task<string> BatchAsync(List<Season> targets,bool force,bool automatic,CancellationToken ct)
    {
        // Content can change after the preview, or while an earlier request is running.
        targets=targets.Where(BgmMerge.BatchEligible).ToList();
        if(targets.Count==0)return "没有需要更新的番剧。";
        if(targets.Count>1)BackupBeforeChanges?.Invoke();
        int done=0,pending=0,partial=0;
        foreach (var s in targets.OrderByDescending(x=>x.BangumiId>0))
        {
            ct.ThrowIfCancellationRequested();
            if(automatic && (!AutoEnabled || !P.AutoMetadata)) break;
            SetStatus($"正在处理 {done+pending+1} / {targets.Count}　·　{s.Name}");
            int id=s.BangumiId;
            var initial=(s.BangumiId,s.Series,s.Name,s.Number,s.Year);
            bool Unchanged()=>!disposed && state.Seasons.Contains(s) && BgmMerge.BatchEligible(s) &&
                initial==(s.BangumiId,s.Series,s.Name,s.Number,s.Year);
            void Persist(){if(SaveSeason!=null)SaveSeason(s);else save();}
            void Pending(){pending++;if(Unchanged() && !s.NeedsMatch){s.NeedsMatch=true;Persist();}}
            if(!Unchanged()){pending++;continue;}
            if(id==0)
            {
                string title=BgmMerge.BatchQuery(s);
                if(title!="")id=BgmMerge.Exact(s,await catalog.SearchAsync(title,ct));
                ct.ThrowIfCancellationRequested();
                if(!Unchanged()){pending++;continue;}
                if(id==0 || state.Seasons.Any(x=>x!=s && x.BangumiId==id))
                {
                    Pending();continue;
                }
            }
            BangumiSnapshot data;
            try { data=await catalog.LoadAsync(id,ct,force&&!automatic); }
            catch(HttpRequestException ex) when(ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
            {Pending();continue;}
            ct.ThrowIfCancellationRequested();
            if(automatic && !AutoEnabled)break;
            if(!Unchanged()){pending++;continue;}
            if(initial.BangumiId==0 && (BgmMerge.Exact(s,[data])!=id || state.Seasons.Any(x=>x!=s && x.BangumiId==id)))
            {Pending();continue;}
            BgmMerge.Apply(s,data,root,force);
            if(data.Incomplete)partial++;
            done++;Persist();
        }
        if(done>0 && !automatic && !disposed)refresh();
        return $"已更新 {done} 部　·　待确认 {pending} 部"+(partial>0?$"　·　{partial} 部仍有缺项":"");
    }

    async Task LoadThumbs(IEnumerable<BangumiSnapshot> entries,CancellationToken ct,Action? loaded=null)
    {
        foreach(var pair in entries.Where(x=>x.Cover!="").Chunk(2))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await Task.WhenAll(pair.Select(x=>api.PictureAsync(x.Cover,ct)));
                loaded?.Invoke();
            }
            catch (Exception e) when(!ct.IsCancellationRequested)
            {
                if(e is not HttpRequestException {StatusCode:HttpStatusCode.NotFound})break;
            }
        }
    }
}
