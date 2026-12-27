using System.Net;
using System.Net.Http;
using System.Text.Json.Serialization;

namespace AnimeDesk;

public partial class Settings
{
    // AutoMetadata is the original opt-in for scheduled refreshes (mode C).
    // null means no decision on the new, import-only invitation.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public bool? ImportMetadata {get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public DateTimeOffset BangumiRetryUntil {get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public DateTimeOffset ImportPauseUntil {get;set;}
}

public sealed partial class MetadataHub
{
    readonly HashSet<Season> offered=[];
    readonly HashSet<Season> queued=[];
    readonly HashSet<Season> processing=[];
    bool importJob;
    internal bool Busy=>job!=null;
    internal bool OfferImport=>offered.Count>0 && AutoEnabled && P.ImportMetadata==null && !P.AutoMetadata;
    internal string Activity=>statusText;
    internal bool CoolingDown=>P.ImportPauseUntil>DateTimeOffset.UtcNow || RateLimited || api.NetworkFailed;
    bool RateLimited=>api.RetryAfterUtc>DateTimeOffset.UtcNow;
    bool ImportEnabled=>P.ImportMetadata==true || P.AutoMetadata;
    internal Action? SavePreferences {get;set;}
    internal Action? RefreshLibrary {get;set;}
    internal Action<Season>? CoverChanged {get;set;}
    internal Action<string,Action>? ImportRetry {get;set;}
#if VERIFY
    internal bool EnableImportTests {get;set;}
#else
    internal bool EnableImportTests=>false;
#endif

    // Keep a failed operation distinct from a successful lookup with no exact match.
    // The latter belongs in the manual review list, never the network retry queue.
    bool NetworkFault(Exception? error)=>RateLimited || api.NetworkFailed ||
        error is TimeoutException or HttpRequestException {StatusCode:not HttpStatusCode.NotFound};

    void FinishNetwork(bool failed,bool automatic)
    {
        if(disposed)return;
        var until=api.RetryAfterUtc;
        var pause=P.ImportPauseUntil;
        if(failed)pause=DateTimeOffset.UtcNow.AddMinutes(30);
        else if(!automatic || pause<=DateTimeOffset.UtcNow)pause=default;
        if(P.BangumiRetryUntil==until && pause==P.ImportPauseUntil)return;
        P.BangumiRetryUntil=until;
        P.ImportPauseUntil=pause;
        try{(SavePreferences??save)();}
        catch{SetStatus("联网偏好暂时无法保存，本次运行仍会暂停自动请求。");}
    }

    internal bool ChooseImportMode(int mode)
    {
        if(disposed || mode is <0 or >2)return false;
        var before=(P.AutoMetadata,P.ImportMetadata);
        P.AutoMetadata=mode==2;
        P.ImportMetadata=mode!=0;
        try{(SavePreferences??save)();}
        catch{
            (P.AutoMetadata,P.ImportMetadata)=before;
            toast("暂时无法保存联网偏好，请检查磁盘空间和权限。");
            return false;
        }
        if(automaticJob && (!ImportEnabled || !importJob && !P.AutoMetadata))Cancel();
        var recent=offered.ToList();
        offered.Clear();
        StatusChanged?.Invoke();
        if(ImportEnabled && recent.Count!=0)_=QueueImport(recent);
        return true;
    }

    bool Missing(Season season)=>!season.NeedsMatch && BgmMerge.BatchEligible(season) && BgmMerge.Missing(season,root);
    bool CanLookUp(Season season)=>season.BangumiId>0 || BgmMerge.BatchQuery(season)!="";

    Task PlanImport(List<Season> all,bool invite)
    {
        if(!AutoEnabled)return Task.CompletedTask;
        if(!ImportEnabled){
            if(invite && P.ImportMetadata==null){
                foreach(var s in all.Where(Missing).Where(CanLookUp))offered.Add(s);
                if(offered.Count!=0)StatusChanged?.Invoke();
            }
            return Task.CompletedTask;
        }
        return QueueImport(all);
    }

    Task QueueImport(IEnumerable<Season> seasons)
    {
        if(!AutoEnabled || !ImportEnabled || CoolingDown)return Task.CompletedTask;
        foreach(var s in seasons)
            if(!processing.Contains(s) && Missing(s))queued.Add(s);
        return DrainImports();
    }

    Task DrainImports()
    {
        if(job!=null || queued.Count==0)return Task.CompletedTask;
        if(!AutoEnabled || !ImportEnabled || CoolingDown){queued.Clear();return Task.CompletedTask;}
        var targets=state.Seasons.Where(queued.Contains).Where(Missing).ToList();
        queued.Clear();
        if(targets.Count==0)return Task.CompletedTask;
        return RunAsync(ct=>BatchAsync(targets,false,true,ct),automatic:true,imports:targets);
    }

    void FailedImport(List<Season> targets)
    {
        if(RateLimited){toast("Bangumi 暂时限制了请求，已停止本轮补全。");return;}
        const string text="本地视频已保留，暂时连不上 Bangumi。";
        if(ImportRetry==null){toast(text);return;}
        ImportRetry(text,()=>{
            if(!AutoEnabled || !ImportEnabled)return;
            var remaining=targets.Where(s=>state.Seasons.Contains(s) && Missing(s)).ToList();
            if(remaining.Count!=0)_=RunAsync(ct=>BatchAsync(remaining,false,false,ct));
        });
    }
}
