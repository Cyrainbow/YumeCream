namespace AnimeDesk;

internal sealed partial class GalleryArchive
{
    internal string StorageRoot=>options.StorageRoot;
    internal string RestoredRoot=>options.RestoredRoot;
    internal string DeleteReceipt=>options.DeleteReceipt;

    // Legacy rows may have received their stable IDs only during decoding.
    // Persist them before a deletion journal can refer to those IDs.
    internal void EnsureCaptureIds()
    {
        if(DeleteReceipt!="")return;
        options.DeleteReceipt=Guid.NewGuid().ToString("N");
        Commit(()=>options.DeleteReceipt="");
    }

    // Validate the entire selection before changing any row. Expansion is
    // explicit: moving a file, removing one variant or re-linking is per ID.
    HashSet<Capture> Selected(IEnumerable<GalleryItem> items,bool expand=false)
    {
        var requested=new Dictionary<string,GalleryItem>();
        foreach(var item in items)requested[item.Id]=item;
        var selected=new HashSet<Capture>();
        foreach(var row in records){
            if(!requested.TryGetValue(row.Id,out var item))continue;
            if(!item.Matches(row)||!selected.Add(row))throw Stale();
        }
        if(selected.Count!=requested.Count)throw Stale();
        if(expand&&selected.Any(c=>c.GroupId!=""))
            foreach(var (row,other) in GalleryQuery.Frames(records))
                if(other!=null&&(selected.Contains(row)||selected.Contains(other))){
                    selected.Add(row);
                    selected.Add(other);
                }
        return selected;
    }

    static InvalidOperationException Stale()=>new("截图已变化，请重新选择。");

    internal void RequireCurrent(IEnumerable<GalleryItem> items)=>Selected(items);

    internal void AddImports(IEnumerable<Capture> imports)
    {
        var batch=imports.ToList();
        if(batch.Count==0)return;
        var ids=records.Select(row=>row.Id).ToHashSet();
        if(batch.Any(row=>!row.Imported||row.Path==""||row.GroupId!=""||!ids.Add(row.Id)))throw Stale();
        int index=records.Count;
        records.AddRange(batch);
        Commit(()=>records.RemoveRange(index,batch.Count));
    }

    internal void Link(GalleryItem item,string seasonId,string episodeId,string fileId)
    {
        var row=Selected([item]).Single();
        if(!row.Imported||seasonId==""&&episodeId!=""||episodeId==""&&fileId!="")
            throw new InvalidOperationException("请选择导入图片及有效的关联目标。");
        var old=(row.SeasonId,row.EpisodeId,row.FileId);
        if(old==(seasonId,episodeId,fileId))return;
        (row.SeasonId,row.EpisodeId,row.FileId)=(seasonId,episodeId,fileId);
        Commit(()=>(row.SeasonId,row.EpisodeId,row.FileId)=old);
    }

    internal void Remove(IEnumerable<GalleryItem> items,string? receipt=null)
    {
        var selected=Selected(items);
        if(selected.Count==0)return;
        var removed=records.Select((row,i)=>(row,i)).Where(p=>selected.Contains(p.row)).ToArray();
        var previous=options.DeleteReceipt;
        if(receipt!=null)options.DeleteReceipt=receipt;
        records.RemoveAll(selected.Contains);
        Commit(()=>{
            options.DeleteReceipt=previous;
            foreach(var (row,index) in removed)records.Insert(index,row);
        });
    }

    internal void Relocate(IEnumerable<(GalleryItem Item,string StorageRoot,string Path)> changes,string? newRoot=null,
        IReadOnlyDictionary<string,string>? hashes=null)
    {
        var moves=changes.ToDictionary(c=>c.Item.Id);
        var rows=Selected(moves.Values.Select(c=>c.Item));
        var previous=(options.StorageRoot,options.RestoredRoot);
        if(rows.Count==0&&(newRoot==null||previous==(newRoot,"")))return;
        int start=options.RetainedCopies.Count;
        foreach(var row in rows){
            var move=moves[row.Id];
            if(row.StorageRoot==""&&newRoot is {Length:>0}&&move.StorageRoot==newRoot&&
                hashes!=null&&hashes.TryGetValue(row.Id,out var hash))
                options.RetainedCopies.Add(new(row.Id,row.Path,hash));
            (row.StorageRoot,row.Path)=(move.StorageRoot,move.Path);
        }
        if(newRoot!=null)(options.StorageRoot,options.RestoredRoot)=(newRoot,"");
        Commit(()=>{
            (options.StorageRoot,options.RestoredRoot)=previous;
            options.RetainedCopies.RemoveRange(start,options.RetainedCopies.Count-start);
            foreach(var row in rows){
                var old=moves[row.Id].Item;
                (row.StorageRoot,row.Path)=(old.StorageRoot,old.Path);
            }
        });
    }
}
