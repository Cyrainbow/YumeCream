namespace AnimeDesk;

// One dialog, one target and one active request. The target is the release the
// user opened, never whatever happens to be bound when a response comes back.
internal sealed class ManualMatch(
    LibraryState state,Season season,MetadataJobs jobs,
    Func<Season,string,CancellationToken,Task<MetadataLookup.Results>> search,
    Func<int,CancellationToken,bool,Task<BangumiSnapshot>> load,
    MetadataWriter writer) : IDisposable
{
    internal sealed class Candidate(BangumiSnapshot item,string note)
    {
        internal int Id {get;}=item.Id;
        internal BangumiSnapshot Item=>item;
        internal string Note=>note;
    }

    readonly MetadataTarget target=MetadataTarget.Capture(season);
    readonly Settings settings=state.Prefs;
    readonly MetadataRequest request=new(jobs);
    readonly string original=BgmMerge.Query(season);
    readonly BgmLink? hint=SeasonLinks.LookupHint(state,season);
    Task pending=Task.CompletedTask;
    int revision;
    string? edited;
    bool closed;

    internal string Name=>target.Name;
    internal int Number=>target.Number;
    internal int Total=>target.Total;
    internal int BangumiId=>target.BangumiId;
    internal string Input=>edited??original;
    internal BgmLink? Shortcut=>Input==original?hint:null;
    internal IReadOnlyList<Candidate> Candidates {get;private set;}=[];
    internal Candidate? Preview {get;private set;}
    internal string? Completion {get;private set;}
    internal string Message {get;private set;}="输入片名或 #条目编号。使用默认片名时也会核对前作关联。";
    internal string? Blocked=>season.IsReviewOwner?"请先确认视频归属，再匹配番剧资料。":
        settings!=state.Prefs||!target.Current(state)?Changed:
        settings.Offline?"当前为完全离线。请先在网络与资料中切换连接方式。":null;
    const string Changed="资料已发生变化，请重新核对。";
    const string Pick="请选择正确的季度，确认后才会写入资料。";
    bool Finished=>closed||Completion!=null;

    public void Dispose()
    {
        closed=true;
        request.Dispose();
    }

    internal string? ShortcutQuery()
    {
        if(Finished||request.Active||jobs.Busy||Shortcut is not {} link)return null;
        if(Blocked!=null||SeasonLinks.LookupHint(state,season)!=link){Message=Changed;return null;}
        return "#"+link.Id;
    }

    internal void Edit(string input)
    {
        string text=input.Trim();
        if(Finished||Input==text)return;
        edited=text;
        revision++;
        if(Candidates.Count>0||request.Active||!pending.IsCompleted)Message="片名已改变，请重新搜索。";
        Candidates=[];
        Preview=null;
        request.Cancel();
    }

    internal async Task SearchAsync()
    {
        if(Finished)return;
        if(Input.Length==0){Message="请输入片名。";return;}
        if(Input.Length>128||BgmMerge.LocalReference(Input)){
            Message="请只输入片名或 #条目编号，不要输入路径或文件名。";return;
        }
        if(request.Active){Message="正在加载，请稍候。";return;}

        // Only wait for our own cancelled query. A newer edit supersedes even
        // a queued search for the same text (A -> B -> A).
        Message="正在搜索…";
        int turn=++revision;
        await pending;
        if(Finished||turn!=revision)return;
        if(Blocked is {} reason){Message=reason;return;}
        if(jobs.Busy){Message="正在加载，请稍候。";return;}
        Candidates=[];
        Preview=null;
        string term=Input;
        pending=request.RunAsync(async ct=>{
            var matches=await search(season,term,ct);
            ct.ThrowIfCancellationRequested();
            if(Blocked is {} stale)return stale;
            var exact=matches.Selected?.Id;
            string note=matches.Selected?.Relation!=null?"前作关联":"片名一致";
            Candidates=matches.Items.OrderByDescending(x=>x.Id==exact)
                .Select(x=>new Candidate(x,x.Id==exact?note:"")).ToArray();
            Message=Candidates.Count>0?Pick:"没找到合适条目。换一个片名或输入 #编号 试试。";
            return "";
        },m=>Message=m);
        await pending;
    }

    string? Conflict(Candidate candidate)
    {
        if(Blocked is {} reason)return reason;
        if(candidate.Id<=0||candidate.Id!=candidate.Item.Id||!Candidates.Contains(candidate))return Changed;
        var other=state.Seasons.FirstOrDefault(s=>s!=season&&s.BangumiId==candidate.Id&&!s.IsReviewOwner);
        return other==null?null:"这一条目已关联「"+other.Name+"」，请先核对季度。";
    }

    internal void View(Candidate candidate)
    {
        if(Finished||request.Active)return;
        if(Conflict(candidate) is {} reason){Message=reason;return;}
        Preview=candidate;
        Message=Pick;
    }

    internal void Back()
    {
        if(Finished||request.Active)return;
        Preview=null;
        Message=Pick;
    }

    internal Task ConfirmAsync(Candidate candidate)
    {
        if(Finished||request.Active||Preview!=candidate)return Task.CompletedTask;
        if(Conflict(candidate) is {} reason){Message=reason;return Task.CompletedTask;}
        if(jobs.Busy){Message="其他资料仍在加载，稍后再试。";return Task.CompletedTask;}
        Message="正在获取封面、剧集和角色资料…";
        pending=request.RunAsync(async ct=>{
            var item=candidate.Item;
            var full=await load(candidate.Id,ct,item.FetchedUtc==default||item.Incomplete);
            ct.ThrowIfCancellationRequested();
            if(full.Id!=candidate.Id)return Changed;
            if(Conflict(candidate) is {} stale)return stale;
            writer.Merge(season,full,true,false);
            Completion=full.Incomplete?"已匹配，部分资料可稍后补全。":"已匹配 "+full.Name;
            return "";
        },m=>Message=m);
        return pending;
    }
}
