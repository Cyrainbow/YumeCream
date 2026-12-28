namespace AnimeDesk;

// A failed write leaves the original objects pending. Only a successful
// commit may acknowledge a draft or clear the set of dirty seasons.
internal sealed class ProfileWrites(Store store,LibraryState state)
{
    readonly HashSet<Season> dirty=[];
    internal bool Pending(Season season)=>dirty.Contains(season);
    internal void Queue(Season? season)
    {
        if(season!=null)dirty.Add(season);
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
