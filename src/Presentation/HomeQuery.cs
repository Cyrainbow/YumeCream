namespace AnimeDesk;

// Home, posters and the detail header use the continuing cut. An episode
// button (a deliberate play action) still uses PlaybackSelection.Best.
internal readonly record struct PlaybackSummary(Episode? Episode,MediaFile? File)
{
    internal static PlaybackSummary For(Season s)
    {
        var next=PlaybackSelection.Next(s);
        return new(next,PlaybackSelection.ResumeCut(next));
    }

    // The queue starts a finished cut at zero. Keep the episode's actual
    // progress for its checkmark, but don't advertise that as a resume point.
    internal bool Restarting=>File!=null&&PlaybackSelection.AtEnd(File);
    internal bool Continuing=>File is {Position:>0}&&!Restarting;
    internal string ActionText(string initial)=>Restarting?"从头播放":Continuing?"继续观看":initial;
    internal double Ratio=>Continuing?RatioOf(File):0;
    internal static double RatioOf(MediaFile? file)=>file==null||file.Duration<=0?0:Math.Clamp(file.Position/file.Duration,0,1);
}

internal sealed record HomeQuery(Season? Hero,IReadOnlyList<HomeQuery.Row> Rows)
{
    internal sealed record Row(string Title,List<Season> Seasons,bool Wide);

    internal static HomeQuery Read(IReadOnlyList<Season> seasons,Settings prefs,int seed,int columns,int wideColumns)
    {
        var recent=SeasonQuery.Recent(seasons).ToList();
        var hero=ChooseHero(seasons,prefs,seed,recent.FirstOrDefault());
        var rows=new List<Row>();
        foreach(var name in prefs.HomeRows){
            bool wide=name=="继续观看";
            var items=name switch{
                "继续观看"=>recent.Where(s=>s!=hero&&CanContinue(s)),
                "我的收藏"=>seasons.Where(s=>s.Favorite),
                "正在追番"=>seasons.Where(s=>s.Status=="在看"),
                _=>seasons.OrderByDescending(s=>s.AddedUtc)
            };
            // Unlike shelf grouping, the first match in each home row wins.
            var visible=items.DistinctBy(SeasonQuery.Series).Take(wide?wideColumns:columns).ToList();
            if(visible.Count>0)rows.Add(new(name,visible,wide));
        }
        return new(hero,rows);
    }

    static bool CanContinue(Season s)
    {
        var playback=PlaybackSummary.For(s);
        return playback.File!=null&&!playback.Restarting&&(s.Status!="看完"||playback.Continuing);
    }

    static Season? ChooseHero(IReadOnlyList<Season> seasons,Settings prefs,int seed,Season? recent)
    {
        if(prefs.Hero=="关闭")return null;
        if(prefs.Hero=="指定作品"&&seasons.FirstOrDefault(s=>s.Id==prefs.HeroId) is {} selected)return selected;
        if(prefs.Hero is "正在观看" or "我的收藏"){
            var pool=seasons.Where(s=>prefs.Hero=="正在观看"?s.Status=="在看":s.Favorite).ToList();
            if(pool.Count>0)return pool[seed%pool.Count];
        }
        return recent??seasons.OrderByDescending(SeasonQuery.Available).ThenByDescending(s=>s.AddedUtc).FirstOrDefault();
    }

    // Resolve lazily. The UI stops after the first decodable image, and
    // private mode must never consult the user's favorite shots.
    internal static IEnumerable<(string Path,int Width)> Artwork(Season season,bool home,Settings prefs,
        Func<string,string?> favoritePath)
    {
        if(home&&prefs.Hero=="指定图片")yield return (prefs.HeroImage,1440);
        yield return (season.Background,1440);
        if(!prefs.Private&&favoritePath(season.Id) is {} shot)yield return (shot,1440);
        if(home)yield return (season.Cover,480);
    }
}
