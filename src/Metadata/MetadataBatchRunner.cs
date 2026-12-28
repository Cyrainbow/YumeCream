using System.IO;
using System.Net;
using System.Net.Http;

namespace AnimeDesk;

internal sealed class MetadataBackupException(Exception inner)
    :IOException("备份未完成，本次批量更新没有写入。请检查备份位置和剩余空间。",inner);

// One run at a time. The catalog owns transport throttling. This runner owns
// batch pacing, the one-time backup, association guards and write order.
internal sealed class MetadataBatchRunner(
    LibraryState state,MetadataBatchPlanner planner,MetadataWriter writer,
    Func<string,CancellationToken,Task<List<BangumiSnapshot>>> search,
    Func<int,CancellationToken,bool,Task<BangumiSnapshot>> load,
    Action<string> status)
{
    internal Func<bool,CancellationToken,Task>? BackupBeforeChanges {get;set;}
    internal int Version {get;private set;}

    internal async Task<string> RunAsync(List<Season> selection,bool force,bool automatic,bool import,CancellationToken ct)
    {
        var targets=planner.BeginBatch(selection).Select(MetadataTarget.Capture).ToArray();
        if(targets.Length==0)return "没有需要更新的番剧。";
        var lookup=new MetadataLookup(state,search,load);
        var settings=state.Prefs;
        void CheckActive()
        {
            ct.ThrowIfCancellationRequested();
            if(settings!=state.Prefs||settings.Offline||automatic&&
                (!planner.AutomaticAllowed||!(import?planner.ImportEnabled:settings.AutoMetadata)))
                throw new OperationCanceledException(ct);
        }
        var backup=targets.Length>1?BackupBeforeChanges:null;
        async Task BeforeFirstWrite()
        {
            CheckActive();
            if(backup==null)return;
            status("正在保存更新前的备份…");
            try{await backup(automatic,ct);}
            catch(Exception ex) when(ex is not OperationCanceledException){throw new MetadataBackupException(ex);}
            CheckActive();
            backup=null;
        }

        int done=0,pending=0,partial=0;
        bool sent=false;
        foreach(var target in lookup.InOrder(targets)){
            CheckActive();
            var s=target.Season;
            bool Current()=>target.Current(state)&&BgmMerge.BatchEligible(s);
            if(!Current()){pending++;continue;}
            if(automatic&&sent&&MetadataBatchPlanner.CanLookUp(s))await Task.Delay(TimeSpan.FromSeconds(2),ct);
            status($"正在处理 {done+pending+1} / {targets.Length}　·　{s.Name}");
            CheckActive();
            if(!Current()){pending++;continue;}
            int id=target.BangumiId;
            async Task Pending()
            {
                pending++;
                CheckActive();
                if(!Current()||s.NeedsMatch)return;
                await BeforeFirstWrite();
                if(Current()&&!s.NeedsMatch){writer.MarkPending(s);Version++;}
            }

            MetadataLookup.Results? found=null;
            if(id==0){
                sent|=MetadataBatchPlanner.CanLookUp(s);
                found=await lookup.ResolveAsync(s,ct,CheckActive);
                CheckActive();
                if(!Current()){pending++;continue;}
                if(found.Selected==null){await Pending();continue;}
                id=found.Selected.Id;
            }
            // A forced download can overwrite the previous cover at its cache path.
            if(force&&!automatic){
                await BeforeFirstWrite();
                if(!Current()){pending++;continue;}
            }
            sent=true;
            BangumiSnapshot data;
            try{data=await load(id,ct,force&&!automatic);}
            catch(HttpRequestException ex) when(ex.StatusCode==HttpStatusCode.NotFound)
            {await Pending();continue;}
            CheckActive();
            if(!Current()){pending++;continue;}
            bool Match()=>data.Id==id&&(found==null||lookup.Verify(s,found,data));
            if(!Match()){await Pending();continue;}
            await BeforeFirstWrite();
            if(!Current()||!Match()){pending++;continue;}
            writer.Merge(s,data,force,true);
            Version++;
            if(data.Incomplete)partial++;
            done++;
        }
        return $"已更新 {done} 季资料"+(pending>0?$"　·　{pending} 季需手动匹配":"")+(partial>0?$"　·　{partial} 季仍有缺项":"");
    }
}
