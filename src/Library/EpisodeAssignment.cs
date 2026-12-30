namespace AnimeDesk;

// Optional persisted provenance. Older archives and unknown values retain
// their coordinates until the user has reviewed them.
internal static class NumberSource
{
    internal const string Name="name",Folder="folder",Manual="manual",Unparsed="unparsed",Review="review";
}

// Plan from the unmodified library. A destination can simultaneously be the
// source of another move. Never use its intermediate file count or watched flag.
internal static class EpisodeAssignment
{
    internal readonly record struct Request(MediaFile File,double Number,string Kind,string? Origin=NumberSource.Manual);
    sealed record Route(Season Source,Episode From,MediaFile File,Episode To);
    sealed record Result(Episode Episode,bool Watched,string Preferred);

    // An unconfirmed download has its own provisional episode. Overwriting
    // it archives the cut, but does not turn that placeholder into a second
    // confirmed destination. Keep genuine empty slots and manual detaches.
    internal static bool AcceptsVersions(Episode episode)=>
        episode.Files.Count!=0?episode.Files.Any(f=>!f.Pending):
        episode.DetachedVersions is not {Count:>0} versions||
        versions.Any(v=>!v.File.Pending||v.File.Overwritten==null);

    internal static Episode? UniqueSlot(IEnumerable<Episode> matches)
    {
        using var iterator=matches.GetEnumerator();
        if(!iterator.MoveNext())return null;
        var first=iterator.Current;
        if(iterator.MoveNext())throw new InvalidOperationException("这个集号对应多个剧集，请先核对归属。");
        return first;
    }

    internal static Dictionary<MediaFile,Episode> Apply(LibraryState state,Season destination,
        IEnumerable<Request> plan,MediaChanges changes,CancellationToken cancellation=default)
    {
        var requests=new Dictionary<MediaFile,Request>();
        foreach(var item in plan){
            if(!double.IsFinite(item.Number)||item.Number<0||string.IsNullOrWhiteSpace(item.Kind))
                throw new ArgumentException("请填写有效的集数和类型。");
            if(!requests.TryAdd(item.File,item))throw new InvalidOperationException("同一视频有多个调整目标。");
        }
        if(requests.Count==0)return [];
        var routes=Plan(state,destination,requests,cancellation);
        var results=Resolve(routes);
        var index=routes.ToDictionary(r=>(r.Source.Id,r.File.Id));
        cancellation.ThrowIfCancellationRequested();
        TransferTime(state,destination,index,changes);

        // Remove the outbound versions as a group before attaching any inbound ones.
        var claims=new MediaPathClaims(state);
        foreach(var move in routes){
            claims.ConfirmReplacement(move.File,changes);
            changes.Set(move.File.NumberOrigin,requests[move.File].Origin,x=>move.File.NumberOrigin=x);
            changes.Set(move.File.ContestedSlot,null,x=>move.File.ContestedSlot=x);
            if(move.From!=move.To)changes.Remove(move.From.Files,move.File);
            changes.Set((move.File.Pending,move.File.Reason),(false,""),p=>(move.File.Pending,move.File.Reason)=p);
        }
        foreach(var target in routes.Select(r=>r.To).Distinct())
            if(!destination.Episodes.Contains(target))changes.Add(destination.Episodes,target);
        foreach(var move in routes)
            if(move.From!=move.To)changes.Add(move.To.Files,move.File);
        foreach(var result in results){
            var ep=result.Episode;
            changes.Set((ep.Watched,ep.PreferredFileId),(result.Watched,result.Preferred),
                v=>(ep.Watched,ep.PreferredFileId)=v);
        }
        foreach(var (source,from) in routes.Select(r=>(r.Source,r.From)).Distinct())
            if(from.Files.Count==0&&from.DetachedVersions is not {Count:>0}&&(from.Name==""||source.BangumiId==0))
                changes.Remove(source.Episodes,from);

        void Update(string season,string episode,string file,Action<(string,string)> set)
        {
            if(Match(index,season,episode,file) is {} move)
                changes.Set((season,episode),(destination.Id,move.To.Id),set);
        }
        foreach(var h in state.History)Update(h.SeasonId,h.EpisodeId,h.FileId,v=>(h.SeasonId,h.EpisodeId)=v);
        foreach(var c in state.Captures)Update(c.SeasonId,c.EpisodeId,c.FileId,v=>(c.SeasonId,c.EpisodeId)=v);
        cancellation.ThrowIfCancellationRequested();
        return routes.ToDictionary(r=>r.File,r=>r.To);
    }

    // Plan has verified that this version belongs to exactly one episode
    // within its source season. Only a missing legacy ID can use that fallback.
    static Route? Match(Dictionary<(string,string),Route> index,string season,string? episode,string file)=>
        index.TryGetValue((season,file),out var move)&&(string.IsNullOrEmpty(episode)||episode==move.From.Id)
            ?move:null;

    // Move only the known contribution to an unfinished auto-start counter.
    // Leave manual status, completed thresholds and seconds from deleted history alone.
    static void TransferTime(LibraryState state,Season dest,Dictionary<(string,string),Route> index,MediaChanges changes)
    {
        var delta=new Dictionary<Season,double>();
        foreach(var row in state.History){
            if(Match(index,row.SeasonId,row.EpisodeId,row.FileId) is not {} move||
                !double.IsFinite(row.Seconds)||row.Seconds<=0)continue;
            bool before=move.From.Kind=="正片"&&!move.File.Pending&&row.Round==move.Source.Round;
            bool after=move.To.Kind=="正片"&&row.Round==dest.Round;
            if(before==after&&move.Source==dest)continue;
            if(before)delta[move.Source]=delta.GetValueOrDefault(move.Source)-row.Seconds;
            if(after)delta[dest]=delta.GetValueOrDefault(dest)+row.Seconds;
        }
        foreach(var (season,seconds) in delta){
            // Legacy null counters are derived from the final history by Watch.Update.
            if(season.AutoStartSeconds is not double prior||prior>=Watch.AutoStartThreshold)continue;
            changes.Set<double?>(prior,Math.Clamp(prior+seconds,0,Watch.AutoStartThreshold),value=>season.AutoStartSeconds=value);
        }
    }

    static void ValidateEpisodes(Season season)
    {
        var ids=new HashSet<string>();
        if(season.Episodes.Any(ep=>string.IsNullOrWhiteSpace(ep.Id)||!ids.Add(ep.Id)))
            throw new InvalidOperationException("剧集标识重复或缺失，未调整文件归属。");
    }

    static List<Route> Plan(LibraryState state,Season dest,Dictionary<MediaFile,Request> requests,
        CancellationToken cancellation)
    {
        // Pending-only episodes must not absorb unrelated confirmed files.
        ValidateEpisodes(dest);
        var slots=dest.Episodes.Where(AcceptsVersions)
            .ToLookup(e=>(e.Kind,e.Number));
        var targets=new Dictionary<(string,double),Episode>();
        var ids=dest.Episodes.SelectMany(Watch.AllVersions).Select(f=>f.Id).ToHashSet();
        var routes=new List<Route>();
        // Follow library order, not the order in which the caller happened to
        // enumerate the requests. Keep stationary versions first on a merge.
        foreach(var source in state.Seasons){
            cancellation.ThrowIfCancellationRequested();
            HashSet<string>? duplicates=null;
            foreach(var from in source.Episodes)
            foreach(var file in from.Files){
                if(!requests.TryGetValue(file,out var request))continue;
                if(duplicates==null&&source!=dest)ValidateEpisodes(source);
                duplicates??=Watch.DuplicateVersionIds(source);
                if(string.IsNullOrWhiteSpace(file.Id)||duplicates.Contains(file.Id)||source!=dest&&!ids.Add(file.Id))
                    throw new InvalidOperationException("视频版本标识重复或缺失，未调整文件归属。");
                var key=(request.Kind,request.Number);
                if(!targets.TryGetValue(key,out var to)){
                    targets.Add(key,to=UniqueSlot(slots[key])??new Episode{Number=key.Number,Kind=key.Kind});
                }
                routes.Add(new(source,from,file,to));
            }
        }
        if(routes.Count!=requests.Count)throw new InvalidOperationException("找不到要调整的视频，请重新确认。");
        return routes;
    }

    static List<Result> Resolve(List<Route> routes)
    {
        var departures=routes.Where(r=>r.From!=r.To).ToLookup(r=>r.From);
        var arrivals=routes.Where(r=>r.From!=r.To).ToLookup(r=>r.To);
        var transfer=new HashSet<Episode>();
        var vacated=new HashSet<Episode>();
        foreach(var group in departures){
            var from=group.Key;
            if(from.DetachedVersions is {Count:>0}||group.Count()!=from.Files.Count)continue;
            vacated.Add(from);
            if(!from.Watched)continue;
            var targets=group.Select(r=>r.To).Distinct().Take(2).ToArray();
            if(targets.Length!=1)throw new InvalidOperationException("已看剧集将分到多个集号，请分别调整视频版本。");
            transfer.Add(targets[0]);
        }
        var results=new List<Result>();
        foreach(var ep in routes.SelectMany(r=>new[]{r.From,r.To}).Distinct()){
            // A retained target preference has priority. Two incoming, different
            // preferences require a choice, never an order-dependent winner.
            var preferred=ep.PreferredFileId;
            if(departures[ep].Any(r=>r.File.Id==preferred))preferred="";
            if(preferred==""){
                var options=arrivals[ep].Where(r=>r.From.PreferredFileId==r.File.Id).Take(2).ToArray();
                if(options.Length>1)throw new InvalidOperationException("同一集有多个默认版本，请先单独移入希望保留的默认版本。");
                if(options.Length==1)preferred=options[0].File.Id;
            }
            results.Add(new(ep,transfer.Contains(ep)||ep.Watched&&!vacated.Contains(ep),preferred));
        }
        return results;
    }
}
