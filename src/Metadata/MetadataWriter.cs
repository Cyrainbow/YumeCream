using System.IO;

namespace AnimeDesk;

// Capture the association that the user or the planner actually chose.
// Guard each asynchronous boundary, including the pre-write backup.
internal readonly record struct MetadataTarget(Season Season,string Id,int BangumiId,string Series,string Name,int Number,int Year,
    int Total,SeasonDecision? Decision)
{
    internal static MetadataTarget Capture(Season s)=>new(s,s.Id,s.BangumiId,s.Series,s.Name,s.Number,s.Year,s.Total,s.SeasonDecision);
    internal bool Current(LibraryState library)=>library.Seasons.Contains(Season)&&this==Capture(Season);
}

// Season updates run synchronously on the library owner. Roll back only the
// fields owned by the merge, preserving object identity and playback history.
internal sealed class MetadataWriter(LibraryState state,string root,Action save)
{
    internal Action<Season>? SaveSeason {get;set;}
    internal Action? SavePreferences {get;set;}
    internal Action<Season>? CoverChanged {get;set;}

    internal List<string> RecordNotices(BgmBoard board,DateTime today)
    {
        var prefs=state.Prefs;
        var messages=new List<string>();
        if(prefs.Private||prefs.Offline||(!prefs.NotifyAiring&&!prefs.NotifyFinale))return messages;
        var previous=new List<(Season Season,string Day,int Finale)>();
        var day="星期"+"日一二三四五六"[(int)today.DayOfWeek];
        var date=today.ToString("yyyy-MM-dd");
        var airing=board.Items.Where(x=>x.Weekday==day).Select(x=>x.Id).ToHashSet();
        foreach(var s in state.Seasons.Where(x=>x.Status=="在看"&&x.BangumiId>0&&!x.Finished&&airing.Contains(x.BangumiId)&&!x.IsReviewOwner)){
            var scheduled=prefs.NotifyAiring&&s.LastCalendarNotice!=date;
            var ending=prefs.NotifyFinale&&s.Total>1&&BgmMerge.Aired(s)==s.Total-1&&s.LastFinalNotice!=s.Total;
            if(!scheduled&&!ending)continue;
            previous.Add((s,s.LastCalendarNotice,s.LastFinalNotice));
            if(scheduled){
                s.LastCalendarNotice=date;
                messages.Add($"{s.Name} · 今天有放送安排，具体时间以官方为准。");
            }
            if(ending){
                s.LastFinalNotice=s.Total;
                messages.Add($"{s.Name} · 按现有资料，即将迎来最后一集。");
            }
        }
        if(previous.Count>0){
            try{save();}
            catch{
                foreach(var (s,oldDay,oldFinale) in previous)(s.LastCalendarNotice,s.LastFinalNotice)=(oldDay,oldFinale);
                throw;
            }
        }
        return messages;
    }

    internal void Preferences()=>(SavePreferences??save)();

    void Commit(Season s,Action mutate,bool incremental)
    {
        if(!state.Seasons.Contains(s))throw new InvalidOperationException("此季度已移除。");
        var source=(s.Metadata,s.NeedsMatch,s.BangumiId,s.Name,s.Series,s.Summary,s.Cover,s.Background);
        var fields=(s.Score,s.Year,s.Total,s.Finished,s.Genres,s.Aliases);
        var titles=s.Episodes.Select(e=>(Episode:e,e.Name,e.OnlineName)).ToArray();
        var locks=s.Locked.ToArray();
        try{
            mutate();
            if(incremental&&SaveSeason!=null)SaveSeason(s);else save();
        }catch(Exception ex){
            (s.Metadata,s.NeedsMatch,s.BangumiId,s.Name,s.Series,s.Summary,s.Cover,s.Background)=source;
            (s.Score,s.Year,s.Total,s.Finished,s.Genres,s.Aliases)=fields;
            foreach(var (episode,name,onlineName) in titles)(episode.Name,episode.OnlineName)=(name,onlineName);
            s.Locked.Clear();
            s.Locked.UnionWith(locks);
            throw new IOException("本次资料变更暂时无法保存。",ex);
        }
    }

    internal void MarkPending(Season s)=>Commit(s,()=>s.NeedsMatch=true,true);

    internal void Merge(Season s,BangumiSnapshot data,bool force,bool incremental)
    {
        string oldCover=s.Cover;
        Commit(s,()=>BgmMerge.Apply(s,data,root,force),incremental);
        if(incremental&&s.Cover!=""&&s.Cover!=oldCover)CoverChanged?.Invoke(s);
    }

    internal Season? AddWish(BangumiSnapshot data)
    {
        if(state.Seasons.Any(s=>s.BangumiId==data.Id&&!s.IsReviewOwner))return null;
        var s=BgmMerge.Wish(data);
        BgmMerge.Apply(s,data,root,true);
        var wasIncomplete=data.Incomplete;
        s.Metadata.Incomplete=data.FetchedUtc==default||wasIncomplete;
        state.Seasons.Add(s);
        try{save();return s;}
        catch{state.Seasons.Remove(s);data.Incomplete=wasIncomplete;throw;}
    }

    internal void RestoreFields(Season s,BangumiSnapshot original,IEnumerable<string> fields)
    {
        if(!ReferenceEquals(original,s.Metadata))throw new InvalidOperationException("资料已变化。");
        Commit(s,()=>{
            foreach(var key in fields){
                if(!s.Locked.Contains(key))continue;
                switch(key){
                    case nameof(s.Name):s.Name=original.Name;break;
                    case nameof(s.Year):s.Year=original.Year;break;
                    case nameof(s.Total):s.Total=original.Total;break;
                    case nameof(s.Finished):s.Finished=original.Finished;break;
                    case nameof(s.Summary):s.Summary=original.Summary;break;
                    case nameof(s.Aliases):s.Aliases=[..original.Aliases];break;
                    case nameof(s.Genres):s.Genres=[..original.Genres];break;
                    case nameof(s.Cover):
                        if(!File.Exists(Path.Combine(root,original.CachedImage)))throw new FileNotFoundException();
                        s.Cover=original.CachedImage;break;
                    case nameof(s.Background):s.Background="";break;
                    default:throw new InvalidDataException();
                }
                s.Locked.Remove(key);
            }
        },false);
    }

    internal void ImportTitles(List<Season> added)
    {
        if(!added.Any(s=>s.Metadata.Chapters.Count>0))return;
        var titles=added.SelectMany(s=>s.Episodes).Select(e=>(Episode:e,e.Name,e.OnlineName)).ToArray();
        try{
            foreach(var s in added)BgmMerge.ApplyEpisodeTitles(s);
            save();
        }catch{
            foreach(var (episode,name,onlineName) in titles)(episode.Name,episode.OnlineName)=(name,onlineName);
            throw;
        }
    }
}
