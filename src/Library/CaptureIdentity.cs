namespace AnimeDesk;

// A published file and its source identify a registration. Keep the original
// timestamp and a favorite set on any duplicate. Never delete the PNG.
internal readonly record struct CaptureIdentity(string Season,string Episode,string File,string Root,string Path)
{
    internal static CaptureIdentity Of(Capture shot)=>new(shot.SeasonId,shot.EpisodeId,shot.FileId,
        shot.StorageRoot.Replace('/','\\').TrimEnd('\\').ToUpperInvariant(),shot.Path.Replace('/','\\').ToUpperInvariant());

    internal static bool Complete(Capture shot)=>
        !string.IsNullOrEmpty(shot.Path)&&!string.IsNullOrEmpty(shot.FileId)&&
        !string.IsNullOrEmpty(shot.SeasonId)&&!string.IsNullOrEmpty(shot.EpisodeId);

    internal static void FoldDuplicates(List<Capture> shots)
    {
        var seen=new Dictionary<CaptureIdentity,Capture>();
        var ids=new HashSet<string>();
        shots.RemoveAll(shot=>{
            if(!ids.Add(shot.Id)){
                shot.Id=Guid.NewGuid().ToString("N");
                ids.Add(shot.Id);
            }
            if(!Complete(shot))return false;
            var id=Of(shot);
            if(seen.TryAdd(id,shot))return false;
            seen[id].Favorite|=shot.Favorite;
            if(shot.AlbumIds.Count!=0)seen[id].AlbumIds=seen[id].AlbumIds.Union(shot.AlbumIds).ToList();
            return true;
        });
    }
}
