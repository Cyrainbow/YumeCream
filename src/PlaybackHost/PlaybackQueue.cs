using static AnimeDesk.PlaybackSelection;

namespace AnimeDesk;

// The host retains the library references. Neither playback engine needs to know
// what a Season, Episode, preferred cut or unconfirmed file is.
internal sealed class PlaybackQueue
{
    internal sealed record Entry(Episode Episode,MediaFile File)
    {
        readonly (string EpisodeId,long Size,string Signature,bool Pending) snapshot=
            (Episode.Id,File.Size,File.Fingerprint,File.Pending);
        internal bool Matches()=>File.Problem==""&&snapshot==(Episode.Id,File.Size,File.Fingerprint,File.Pending);
    }
    readonly Entry[] entries;
    internal Season Season {get;}
    internal int Round {get;}
    internal int Index {get;}
    internal Entry Start=>entries[Index];
    readonly PlayerItem[] items;
    internal IReadOnlyList<PlayerItem> Items=>items;

    PlaybackQueue(Season season,Entry[] entries,int index,Func<Episode,string> label)
    {
        Season=season;
        Round=season.Round;
        this.entries=entries;
        Index=index;
        items=entries.Select((entry,i)=>{
            var (episode,file)=entry;
            bool consecutive=episode.Kind=="正片" && !file.Pending && i+1<entries.Length &&
                !entries[i+1].File.Pending && entries[i+1].Episode.Number==episode.Number+1;
            return new PlayerItem(file.Id,file.Path,season.Name,label(episode),
                AtEnd(file)?0:Math.Max(0,file.Position-5),consecutive);
        }).ToArray();
    }

    internal static PlaybackQueue? Create(Season season,Episode? selected,MediaFile? choice,
        Func<Episode,string> label,out string error)
    {
        var first=selected??Next(season);
        error="没有可播放的视频，请先关联或检查磁盘。";
        if(first==null)return null;
        if(selected==null)choice??=ResumeCut(first);
        error=choice?.Problem is {Length:>0} problem?problem:"本地视频文件不存在";
        if(choice!=null&&!first.Files.Contains(choice))return null;
        var rows=new List<Entry>();
        foreach(var ep in season.Episodes.Where(e=>e.Kind==first.Kind).OrderBy(e=>e.Number)){
            var cut=ep==first?choice??Best(ep):QueueCut(ep);
            if(cut is {Problem:""} && (!cut.Pending||ep==first))rows.Add(new(ep,cut));
        }
        int index=rows.FindIndex(x=>x.Episode==first);
        if(index<0)return null;
        error="";
        return new PlaybackQueue(season,rows.ToArray(),index,label);
    }

    // The library may change on the dispatcher while the disk is being read.
    // Only a successfully revalidated slot takes ownership of the handle.
    internal async Task<IDisposable> AcquireAsync(LibraryState state,PlayerItem item,CancellationToken token,
        Func<MediaFile,CancellationToken,Task<IDisposable>> open,Func<MediaFile,bool> available)
    {
        Entry Current(){
            token.ThrowIfCancellationRequested();
            if(Round!=Season.Round||Resolve(state,item) is not {} current||!available(current.File))
                throw new InvalidOperationException("视频归属或版本已变化，请回到番剧详情重新选择。");
            return current;
        }
        var entry=Current();
        var handle=await open(entry.File,token);
        try{
            Current();
            return handle;
        }catch{handle.Dispose();throw;}
    }

    // A late callback may refer to a detached version or an old handoff.
    internal Entry? Resolve(LibraryState state,PlayerItem item)=>Resolve(state,Array.IndexOf(items,item),item.Id);
    internal Entry? Resolve(LibraryState state,PlaybackPoint point)=>Resolve(state,point.Index,point.FileId);

    Entry? Resolve(LibraryState state,int index,string fileId)
    {
        // Legacy imports can contain duplicate IDs. Check the actual queue slot and
        // reject a file that was moved or detached while the callback was in flight.
        if((uint)index>=(uint)entries.Length||items[index].Id!=fileId||!state.Seasons.Contains(Season))return null;
        var entry=entries[index];
        return entry.Matches()&&entry.File.Id==fileId&&entry.File.Path==items[index].Path&&
            Season.Episodes.Contains(entry.Episode)&&entry.Episode.Files.Contains(entry.File)?entry:null;
    }
}
