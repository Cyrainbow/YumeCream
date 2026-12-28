namespace AnimeDesk;

// A menu can outlive the projection that created it. Keep a value snapshot,
// never the writable row or an episode/file object inside an action.
internal sealed record GalleryItem(string SeasonId,string EpisodeId,string FileId,string Path,
    double Position,bool Subtitles,bool Favorite,DateTime CreatedUtc)
{
    internal static GalleryItem Of(Capture row)=>new(row.SeasonId,row.EpisodeId,row.FileId,
        row.Path,row.Position,row.Subtitles,row.Favorite,row.CreatedUtc);

    internal bool Matches(Capture row)=>row.CreatedUtc==CreatedUtc&&row.Path==Path&&row.SeasonId==SeasonId&&
        row.EpisodeId==EpisodeId&&row.FileId==FileId&&row.Position==Position&&row.Subtitles==Subtitles;
}

// Only catalog entries and their stars are transactional. The generator
// already published the image; never delete a file or touch playback data.
internal sealed class GalleryArchive(List<Capture> records,Action save)
{
    internal bool HasCaptures(string seasonId)=>records.Any(c=>c.SeasonId==seasonId);

    internal string? LatestFavorite(string seasonId)=>
        records.Where(c=>c.SeasonId==seasonId&&c.Favorite).MaxBy(c=>c.CreatedUtc)?.Path;

    internal IEnumerable<GalleryItem> ForSeason(string seasonId)=>records
        .Where(c=>c.SeasonId==seasonId).OrderByDescending(c=>c.Favorite)
        .ThenByDescending(c=>c.CreatedUtc).Select(GalleryItem.Of);

    internal bool IsCurrent(GalleryItem item)=>records.Exists(item.Matches);

    internal void Register(Capture published)=>Apply(published,false);
    internal bool ToggleFavorite(Capture published)=>Apply(published,true);

    internal bool ToggleFavorite(GalleryItem item)
    {
        if(records.Where(item.Matches).Take(2).ToArray() is not [var record]||record.Favorite!=item.Favorite)
            throw new InvalidOperationException("截图已变化，请重新打开。");
        return Apply(record,true,fromMenu:true);
    }

    bool Apply(Capture candidate,bool toggle,bool fromMenu=false)
    {
        bool complete=CaptureIdentity.Complete(candidate);
        if(!fromMenu&&string.IsNullOrEmpty(candidate.Path))throw new InvalidOperationException("截图路径为空。");
        var key=fromMenu&&!complete?default:CaptureIdentity.Of(candidate);
        bool Matches(Capture row)
        {
            // An incomplete legacy row selected in the gallery is only ever
            // edited by identity. A live retry must also match the exact frame.
            if(!complete&&fromMenu)return row==candidate;
            return row.Path is {Length:>0}&&CaptureIdentity.Of(row)==key&&
                (complete||row.Position==candidate.Position&&row.Subtitles==candidate.Subtitles);
        }
        var matches=records.Select((row,index)=>(row,index)).Where(m=>Matches(m.row)).ToArray();
        if(!complete&&matches.Length>1)throw new InvalidOperationException("无法唯一确定截图来源。");
        if(matches.Length==0){
            if(toggle)throw new InvalidOperationException("截图尚未登记。");
            records.Add(candidate);
            try{save();return false;}
            catch{records.Remove(candidate);throw;}
        }
        var first=matches[0].row;
        if(!toggle&&matches.Length==1)return first.Favorite;
        var favorite=first.Favorite;
        first.Favorite=matches.Any(m=>m.row.Favorite)^toggle;
        // Preserve row identity, ordering and unrelated edits on rollback.
        for(int i=matches.Length-1;i>0;i--)records.RemoveAt(matches[i].index);
        try{save();return first.Favorite;}
        catch{
            first.Favorite=favorite;
            for(int i=1;i<matches.Length;i++)records.Insert(matches[i].index,matches[i].row);
            throw;
        }
    }
}
