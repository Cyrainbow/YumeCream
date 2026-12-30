namespace AnimeDesk;

// A failed write leaves the original objects pending. Only a successful
// commit may acknowledge a draft or clear the set of dirty seasons.
internal sealed class ProfileWrites(Store store,LibraryState state)
{
    readonly HashSet<Season> dirty=[];
    internal bool Owns(Season season)=>state.Seasons.Contains(season);
    internal bool Pending(Season season)=>dirty.Contains(season);
    internal void Queue(Season? season)
    {
        if(season==null)return;
        // A retired editor is not a successful no-op. In particular, don't
        // transfer its writes to a new owner that inherited the media.
        if(!Owns(season))throw new InvalidOperationException("番剧归属已更新，请重新打开详情。");
        dirty.Add(season);
    }

    internal void Flush(Season? season=null)
    {
        Queue(season);
        store.SaveEdits(state,dirty);
        dirty.Clear();
    }

    internal void Save()
    {
        store.Save(state);
        dirty.Clear();
    }
}
