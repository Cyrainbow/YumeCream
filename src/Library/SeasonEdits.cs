namespace AnimeDesk;

internal sealed class SeasonEdits(Action<Season> persist)
{
    internal bool Favorite(Season season)
    {
        season.Favorite=!season.Favorite;
        try{persist(season);return season.Favorite;}
        catch{season.Favorite=!season.Favorite;throw;}
    }

    internal void Rate(Season season,int value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value,10);
        var old=season.Rating;
        season.Rating=value;
        try{persist(season);}
        catch{season.Rating=old;throw;}
    }

    internal void Status(Season season,string? manual)
    {
        var old=(season.Status,season.Manual);
        if(manual!=null)season.Status=manual;
        season.Manual=manual!=null;
        try{persist(season);}
        catch{(season.Status,season.Manual)=old;throw;}
    }

    internal void ToggleWatched(Season season,Episode episode)
    {
        if(!season.Episodes.Contains(episode))throw new InvalidOperationException("剧集归属已更改。");
        ChangeProgress(season,[episode],()=>{
            if(episode.Watched)Watch.MarkUnwatched(episode);
            else episode.Watched=true;
        });
    }

    internal void Rewatch(Season season)=>ChangeProgress(season,season.Episodes,()=>Watch.Rewatch(season));

    void ChangeProgress(Season season,IEnumerable<Episode> affected,Action apply)
    {
        var previous=(season.Round,season.Status,season.Manual,season.AutoStartSeconds);
        var episodes=affected.Select(e=>(Item:e,e.Watched)).ToArray();
        var files=episodes.SelectMany(e=>Watch.AllVersions(e.Item))
            .Select(f=>(File:f,f.Position,f.UpdatedUtc,f.EndedNaturally,Coverage:f.Played.ToArray())).ToArray();
        try{apply();persist(season);}
        catch{
            (season.Round,season.Status,season.Manual,season.AutoStartSeconds)=previous;
            foreach(var (episode,watched) in episodes)episode.Watched=watched;
            foreach(var (file,position,updated,ended,coverage) in files){
                (file.Position,file.UpdatedUtc,file.EndedNaturally)=(position,updated,ended);
                file.Played.Clear();
                file.Played.AddRange(coverage);
            }
            throw;
        }
    }
}
