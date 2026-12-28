namespace AnimeDesk;

// One set of selection rules shared by the library, manual play and automatic resume.
// A deliberate selection may use a pending file. Background continuation must not.
internal static class PlaybackSelection
{
    internal static MediaFile? Best(Episode? e)=>e?.Files.OrderBy(f=>f.Problem!="").ThenBy(f=>f.Pending).ThenByDescending(f=>f.Id==e.PreferredFileId).ThenByDescending(f=>f.UpdatedUtc).FirstOrDefault();
    // Continue uses the cut actually watched. Explicit episode selection
    // still honors the user's preferred version.
    internal static MediaFile? ResumeCut(Episode? ep)
    {
        var last=ep?.Files.Where(f=>!f.Pending&&f.Problem=="").MaxBy(f=>f.UpdatedUtc);
        return last is {Position:>0} && last.UpdatedUtc!=default?last:Confirmed(ep);
    }
    internal static MediaFile? Confirmed(Episode? e)=>Best(e) is {Pending:false,Problem:""} f?f:null;
    internal static bool AtEnd(MediaFile file)=>file.Duration>0 && file.Position>0 && file.Position>=file.Duration-.7;
    // A continuing episode keeps its own cut. For a fresh start, honour the default.
    internal static MediaFile? QueueCut(Episode episode) =>
        ResumeCut(episode) is {Position:>0} cut && !AtEnd(cut) ? cut : Best(episode);
    internal static Episode? Next(Season s)
    {
        var eps=s.Episodes.Where(e=>Confirmed(e)!=null).OrderBy(e=>e.Kind!="正片").ThenBy(e=>e.Number).ToList();
        var primary=eps.Where(e=>e.Kind=="正片").ToList();
        if(primary.Count==0)primary=eps;
        var recent=eps.MaxBy(e=>ResumeCut(e)!.UpdatedUtc);
        if(recent!=null&&ResumeCut(recent) is {Position:>0} f && f.UpdatedUtc>DateTime.MinValue){
            if(!AtEnd(f))return recent;
            return eps.FirstOrDefault(e=>e.Kind==recent.Kind && e.Number==recent.Number+1)??primary.FirstOrDefault(e=>!e.Watched)??primary.FirstOrDefault();
        }
        return primary.FirstOrDefault(e=>!e.Watched)??primary.FirstOrDefault();
    }
    // Auto-resume must never substitute an unrelated season, a different cut
    // or episode one when the last file ends or disappears.
    internal static (Season Season,Episode Episode,MediaFile File)? StartupTarget(LibraryState library,bool allowNext=true)
    {
        (Season Season,Episode Episode,MediaFile File)? last=null;
        foreach(var s in library.Seasons)foreach(var e in s.Episodes)foreach(var f in e.Files)
            if(f.UpdatedUtc>(last?.File.UpdatedUtc??DateTime.MinValue))last=(s,e,f);
        if(last is not {} current)return null;
        var (season,episode,file)=current;
        if(file.Pending||file.Problem!="")return null;
        if(!AtEnd(file))return last;
        if(!allowNext||!file.EndedNaturally||episode.Kind!="正片" || season.Status=="看完")return null;
        var next=season.Episodes.FirstOrDefault(e=>e.Kind=="正片" && e.Number==episode.Number+1 &&
            !e.Watched && Confirmed(e)!=null);
        return next!=null && ResumeCut(next) is {} cut && !AtEnd(cut)?(season,next,cut):null;
    }
}
