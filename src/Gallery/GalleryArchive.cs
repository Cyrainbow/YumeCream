namespace AnimeDesk;

// A menu can outlive the projection that created it. Keep a value snapshot,
// never the writable row or an episode/file object inside an action.
internal sealed record GalleryItem(string SeasonId,string EpisodeId,string FileId,string Path,
    double Position,bool Subtitles,bool Favorite,DateTime CreatedUtc)
{
    internal string ReplayLabel=>Imported?"从头播放":"回到这一刻";
    internal double StartPosition=>Imported?0:Position;
    internal string Id {get;init;}="";
    internal string GroupId {get;init;}="";
    internal string StorageRoot {get;init;}="";
    internal bool Imported {get;init;}
    internal IReadOnlyList<string> AlbumIds {get;init;}=[];
    internal static GalleryItem Of(Capture row)=>new(row.SeasonId,row.EpisodeId,row.FileId,
        row.Path,row.Position,row.Subtitles,row.Favorite,row.CreatedUtc){
            Id=row.Id,GroupId=row.GroupId,StorageRoot=row.StorageRoot,Imported=row.Imported,AlbumIds=row.AlbumIds.ToArray()};

    internal bool Matches(Capture row)=>row.Id==Id&&row.GroupId==GroupId&&row.Imported==Imported&&
        row.StorageRoot==StorageRoot&&row.CreatedUtc==CreatedUtc&&row.Path==Path&&row.SeasonId==SeasonId&&
        row.EpisodeId==EpisodeId&&row.FileId==FileId&&row.Position==Position&&row.Subtitles==Subtitles;
}

// Journal only changed catalog metadata. The publisher or file adapter
// owns the disk operation. This class never opens media or writes progress.
internal sealed partial class GalleryArchive(List<Capture> records,Action save,GallerySettings? settings=null)
{
    readonly GallerySettings options=settings??new();
    internal IReadOnlyList<GalleryItem> All()=>records.Select(GalleryItem.Of).ToArray();
    internal IReadOnlyList<GalleryGroup> Groups(IEnumerable<Season> seasons,GalleryFilter? filter=null)=>
        GalleryQuery.Read(records,seasons,filter??new());

    void Commit(Action undo)
    {
        try{save();}
        catch{undo();throw;}
    }

    internal bool HasAny=>records.Count>0;
    internal bool HasCaptures(string seasonId)=>records.Any(c=>c.SeasonId==seasonId);

    internal string? LatestFavorite(string seasonId)=>LatestFavoriteItem(seasonId)?.Path;

    internal GalleryItem? LatestFavoriteItem(string seasonId)
    {
        var latest=records.Where(c=>c.SeasonId==seasonId&&c.Favorite).MaxBy(c=>c.CreatedUtc);
        if(latest==null)return null;
        if(latest.Subtitles&&Partner(latest) is {Favorite:true} clean)latest=clean;
        return GalleryItem.Of(latest);
    }

    internal IEnumerable<GalleryItem> ForSeason(string seasonId)=>records
        .Where(c=>c.SeasonId==seasonId).OrderByDescending(c=>c.Favorite)
        .ThenByDescending(c=>c.CreatedUtc).Select(GalleryItem.Of);

    internal bool IsCurrent(GalleryItem item)=>records.Where(r=>r.Id==item.Id).Take(2).ToArray() is [var row]&&item.Matches(row);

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
            if(Partner(candidate) is {} previous){
                // Retry after publishing the first half, possibly already starred.
                candidate.Favorite=previous.Favorite;
                candidate.AlbumIds=[..previous.AlbumIds];
            }
            records.Add(candidate);
            Commit(()=>records.Remove(candidate));
            return false;
        }
        var first=matches[0].row;
        if(!toggle&&matches.Length==1)return first.Favorite;
        var (favorite,albums)=(first.Favorite,first.AlbumIds);
        var partner=Partner(first);
        bool prior=partner?.Favorite==true;
        first.Favorite=(prior||matches.Any(m=>m.row.Favorite))^toggle;
        if(partner!=null)partner.Favorite=first.Favorite;
        if(matches.Length>1)first.AlbumIds=matches.SelectMany(m=>m.row.AlbumIds).Distinct().ToList();
        // Preserve row identity, ordering and unrelated edits on rollback.
        for(int i=matches.Length-1;i>0;i--)records.RemoveAt(matches[i].index);
        Commit(()=>{
            (first.Favorite,first.AlbumIds)=(favorite,albums);
            if(partner!=null)partner.Favorite=prior;
            for(int i=1;i<matches.Length;i++)records.Insert(matches[i].index,matches[i].row);
        });
        return first.Favorite;
    }

    Capture? Partner(Capture row)
    {
        if(row.GroupId=="")return null;
        return records.Where(c=>c!=row&&c.GroupId==row.GroupId).Take(2).ToArray() is [var other]&&
            GalleryQuery.IsPair(row,other)?other:null;
    }
}
