namespace AnimeDesk;

// A published file and its source identify a registration. Keep the original
// timestamp and a favorite set on any duplicate. Never delete the PNG.
internal readonly record struct CaptureIdentity(string Season,string Episode,string File,string Path)
{
    internal static CaptureIdentity Of(Capture shot)=>new(shot.SeasonId,shot.EpisodeId,shot.FileId,
        shot.Path.Replace('/','\\').ToUpperInvariant());

    internal static bool Complete(Capture shot)=>
        !string.IsNullOrEmpty(shot.Path)&&!string.IsNullOrEmpty(shot.FileId)&&
        !string.IsNullOrEmpty(shot.SeasonId)&&!string.IsNullOrEmpty(shot.EpisodeId);

    internal static void FoldDuplicates(List<Capture> shots)
    {
        var seen=new Dictionary<CaptureIdentity,Capture>();
        shots.RemoveAll(shot=>{
            if(!Complete(shot))return false;
            var id=Of(shot);
            if(seen.TryAdd(id,shot))return false;
            seen[id].Favorite|=shot.Favorite;
            return true;
        });
    }
}
