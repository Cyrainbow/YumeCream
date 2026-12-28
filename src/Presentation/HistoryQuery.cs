namespace AnimeDesk;

internal sealed record HistoryQuery(HistoryQuery.Row[] Rows,int Shown,bool More)
{
    // Ambiguous IDs are unusable even if only one matching row is playable.
    static T? Unique<T>(IEnumerable<T> items,string id,Func<T,string> key) where T:class
    {
        if(string.IsNullOrWhiteSpace(id))return null;
        T? found=null;
        foreach(var item in items){
            if(key(item)!=id)continue;
            if(found!=null)return null;
            found=item;
        }
        return found;
    }

    internal sealed class Row
    {
        internal WatchSession Session {get;}
        internal Season? Season {get;}
        internal Episode? Episode {get;}
        internal DateTime Started {get;}
        internal double ResumePosition {get;}
        readonly (string History,string Season,string Episode,string File) source;
        readonly MediaFile? file;
        readonly MediaContent content;

        internal Row(WatchSession session,Season? season)
        {
            Session=session;
            Season=season;
            Started=session.StartedUtc.ToLocalTime();
            ResumePosition=Math.Max(0,session.Position-5);
            source=(session.Id,session.SeasonId,session.EpisodeId,session.FileId);
            if(season==null)return;
            Episode=Unique(season.Episodes,source.Episode,e=>e.Id);
            if(Episode==null)return;
            var cut=Unique(Episode.Files,source.File,f=>f.Id);
            if(cut is not {Pending:false,Problem:""})return;
            file=cut;
            content=MediaContent.Of(cut);
        }

        // A scan or correction may change even the session's IDs in place.
        // Validate the clicked source again, without reselecting by path or preference.
        internal MediaFile? CurrentFile(LibraryState state)
        {
            if(Season==null||Episode==null||file is not {Pending:false,Problem:""}||
               string.IsNullOrWhiteSpace(file.Path)||string.IsNullOrWhiteSpace(file.Fingerprint)||
               MediaContent.Of(file)!=content)return null;
            if(source!=(Session.Id,Session.SeasonId,Session.EpisodeId,Session.FileId)||
               Unique(state.History,source.History,h=>h.Id)!=Session||
               Unique(state.Seasons,source.Season,s=>s.Id)!=Season||
               Unique(Season.Episodes,source.Episode,e=>e.Id)!=Episode)return null;
            // Version IDs belong to a season, including detached versions.
            return Episode.Files.Contains(file)&&Unique(Season.Episodes.SelectMany(Watch.AllVersions),source.File,f=>f.Id)==file
                ?file:null;
        }
    }

    internal static HistoryQuery Read(LibraryState state,string text,int limit,int shown)
    {
        // Filtering must not turn two owners into a seemingly unique match.
        var seasons=new Dictionary<string,Season?>();
        foreach(var season in state.Seasons){
            var id=season.Id??"";
            if(string.IsNullOrWhiteSpace(id)||!seasons.TryAdd(id,season))seasons[id]=null;
        }
        if(!string.IsNullOrWhiteSpace(text)){
            var match=LibraryScanner.Matcher(text.Trim());
            foreach(var (id,season) in seasons)
                if(season==null||!match(season))seasons.Remove(id);
        }
        var recent=state.History.Where(h=>seasons.ContainsKey(h.SeasonId??""))
            .OrderByDescending(h=>h.StartedUtc).Take(limit+1).ToArray();
        var rows=recent.Take(limit).Skip(shown).Select(h=>new Row(h,seasons[h.SeasonId??""])).ToArray();
        return new(rows,Math.Min(recent.Length,limit),recent.Length>limit);
    }
}

// Statistics derive from watch sessions, not cut positions or completion
// flags. Keep the original local-day boundaries and distinct episode IDs.
internal sealed class YearStatistics
{
    internal int[] Years {get;}
    internal double LifetimeSeconds {get;}
    internal double Seconds {get;}
    internal int Completed {get;}
    internal int Seasons {get;}
    internal int Episodes {get;}
    internal int Rewatches {get;}
    internal string[] Genres {get;}
    internal (int Rating,int Count)[] Ratings {get;}
    internal IReadOnlyDictionary<DateTime,double> Days {get;}
    internal double[] MonthHours {get;}

    internal YearStatistics(LibraryState state,int year,int currentYear)
    {
        var years=new HashSet<int>{currentYear};
        var watched=new HashSet<string>();
        var episodes=new HashSet<string>();
        var rounds=new HashSet<(string,int)>();
        var days=new Dictionary<DateTime,double>();
        var months=new double[12];
        foreach(var h in state.History){
            var date=h.StartedUtc.ToLocalTime().Date;
            years.Add(date.Year);
            LifetimeSeconds+=h.Seconds;
            if(date.Year!=year)continue;
            Seconds+=h.Seconds;
            watched.Add(h.SeasonId);
            episodes.Add(h.EpisodeId);
            if(h.Round>1)rounds.Add((h.SeasonId,h.Round));
            days[date]=days.GetValueOrDefault(date)+h.Seconds;
            months[date.Month-1]+=h.Seconds;
        }
        Years=years.OrderDescending().ToArray();
        Days=days;
        MonthHours=months.Select(seconds=>seconds/3600).ToArray();
        Episodes=episodes.Count;
        Rewatches=rounds.Count;
        var seen=state.Seasons.Where(s=>watched.Contains(s.Id)).ToArray();
        Seasons=seen.Length;
        Completed=state.Seasons.Count(s=>s.Status=="看完");
        Genres=seen.SelectMany(s=>s.Genres).GroupBy(x=>x)
            .OrderByDescending(g=>g.Count()).Take(4).Select(g=>g.Key).ToArray();
        Ratings=seen.Where(s=>s.Rating>0).GroupBy(s=>s.Rating)
            .OrderByDescending(g=>g.Key).Select(g=>(g.Key,g.Count())).ToArray();
    }

    internal static string Duration(double seconds)
    {
        if(seconds<=0)return "0 分钟";
        if(seconds<60)return "不足 1 分钟";
        long minutes=(long)(seconds/60);
        return minutes<60?$"{minutes} 分钟":minutes%60==0?$"{minutes/60} 小时":$"{minutes/60} 小时 {minutes%60} 分钟";
    }
}
