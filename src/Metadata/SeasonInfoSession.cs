using System.IO;
using System.Net;
using System.Net.Http;

namespace AnimeDesk;

// The details tab can disappear while an actor portrait or related title is
// loading. Explicit season updates, in contrast, belong to the shared queue.
internal sealed class SeasonInfoSession(LibraryState library,Season season,MetadataJobs jobs,
    Func<string,CancellationToken,Task<string>> portrait,Func<int,CancellationToken,Task<BangumiSnapshot>> load)
{
    readonly MetadataRequest request=new(jobs);
    readonly MetadataTarget target=MetadataTarget.Capture(season);
    readonly BangumiSnapshot snapshot=season.Metadata;
    readonly Settings profile=library.Prefs;

    bool Current=>library.Prefs==profile&&target.Current(library)&&season.Metadata==snapshot;
    internal bool Online=>!profile.Offline;
    internal IEnumerable<BgmLink> Related=>snapshot.Related.Where(link=>link.Animation);
    internal Season? Local(int id)=>library.Seasons.FirstOrDefault(s=>s.BangumiId==id&&!s.IsReviewOwner);
    internal static string Portrait(BgmActor actor)=>BangumiImageCache.PathFor(actor.Picture);

    internal Task PortraitsAsync(Action<int> loaded)=>request.RunAsync(async ct=>{
        int got=0;
        for(int i=0;i<snapshot.Cast.Count;i++){
            string url=snapshot.Cast[i].Picture;
            if(url=="")continue;
            ct.ThrowIfCancellationRequested();
            if(!Current)return "";
            try{await portrait(url,ct);}
            catch(Exception e) when(e is InvalidDataException or FormatException or NotSupportedException
                or System.Runtime.InteropServices.COMException or HttpRequestException {StatusCode:HttpStatusCode.NotFound}){
                ct.ThrowIfCancellationRequested();
                continue;
            }
            ct.ThrowIfCancellationRequested();
            if(!Current)return "";
            loaded(i);
            got++;
        }
        return $"已保存 {got} 张角色图片。";
    });

    internal Task RelatedAsync(BgmLink link,Action<BangumiSnapshot> show)=>request.RunAsync(async ct=>{
        if(!Current||!Related.Contains(link))return "";
        var data=await load(link.Id,ct);
        ct.ThrowIfCancellationRequested();
        if(Current&&data.Id==link.Id)show(data);
        return "";
    });

    internal Task UpdateAsync()=>jobs.ConfirmedBatchAsync([target],true);
    internal void Cancel()=>request.Cancel();

    internal (int Aired,int Ready,int Seen,int Remaining,string Missing) Progress()
    {
        var local=season.Episodes.Where(BgmMerge.MainEpisode).ToList();
        var aired=snapshot.Chapters.Where(x=>BgmMerge.Past(x.Date)).ToList();
        var playable=local.Where(e=>e.Files.Any(f=>f.Problem==""&&BgmMerge.MainFile(f))).ToList();
        var available=playable.Select(e=>BgmMerge.Chapter(season,e)).ToHashSet();
        var missing=aired.Where(c=>!available.Contains(c)).Select(c=>c.Episode);
        return (aired.Count,playable.Count,local.Count(x=>x.Watched),playable.Count(x=>!x.Watched),string.Join("、",missing));
    }
}
