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

internal sealed partial class MetadataJobs
{
    readonly MetadataBatchPlanner batches;
    bool importJob;
    internal bool Busy=>job!=null;
    internal bool OfferImport=>!disposed && batches.OfferImport;
    internal string Activity=>statusText;
    internal bool CoolingDown=>P.ImportPauseUntil>DateTimeOffset.UtcNow || RateLimited || api.NetworkFailed;
    internal bool RateLimited=>api.RetryAfterUtc>DateTimeOffset.UtcNow;
    internal Action? RefreshLibrary {get;set;}
    internal Action<string,Action>? ImportRetry {get;set;}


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
        try{writer.Preferences();}
        catch{SetStatus("联网偏好暂时无法保存，本次运行仍会暂停自动请求。");}
    }

    internal bool ChooseImportMode(int mode)
    {
        if(disposed || mode is <0 or >2)return false;
        var before=(P.AutoMetadata,P.ImportMetadata);
        P.AutoMetadata=mode==2;
        P.ImportMetadata=mode!=0;
        try{writer.Preferences();}
        catch{
            (P.AutoMetadata,P.ImportMetadata)=before;
            toast("暂时无法保存联网偏好，请检查磁盘空间和权限。");
            return false;
        }
        if(automaticJob && (!batches.ImportEnabled || !importJob && !P.AutoMetadata))Cancel();
        var recent=batches.TakeOffered();
        StatusChanged?.Invoke();
        if(batches.ImportEnabled && recent.Count!=0)_=PlanImport(recent,false);
        return true;
    }

    Task PlanImport(List<Season> all,bool invite)
    {
        if(!AutoEnabled)return Task.CompletedTask;
        batches.OnImport(all,invite,CoolingDown);
        if(invite && OfferImport)StatusChanged?.Invoke();
        return DrainImports();
    }

    Task DrainImports()
    {
        if(disposed || job!=null)return Task.CompletedTask;
        var targets=batches.TakeImports(CoolingDown);
        if(targets.Count==0)return Task.CompletedTask;
        return RunAsync(ct=>BatchAsync(targets,false,true,ct),automatic:true,imports:targets);
    }

    void FailedImport(List<Season> targets)
    {
        if(RateLimited){toast("Bangumi 暂时限制了请求，已停止本轮补全。");return;}
        const string text="本地视频已保留，暂时连不上 Bangumi。";
        if(ImportRetry==null){toast(text);return;}
        ImportRetry(text,()=>{
            if(disposed)return;
            var remaining=batches.Retry(targets);
            if(remaining.Count!=0)_=RunAsync(ct=>BatchAsync(remaining,false,false,ct));
        });
    }
}
