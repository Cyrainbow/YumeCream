namespace AnimeDesk;

internal sealed partial class GalleryArchive
{
    internal bool Blur=>options.Blur;
    internal bool BySeries=>options.BySeries;
    internal double TileHeight=>Math.Clamp(options.TileHeight,64,640);
    // Never bind an ambiguous album ID to an arbitrary name. Keep unreadable
    // metadata intact so an unrelated save cannot destroy the original rows.
    internal IReadOnlyList<GalleryAlbum> Albums=>options.Albums
        .Where(a=>a!=null&&!string.IsNullOrWhiteSpace(a.Id))
        .GroupBy(a=>a.Id).Where(g=>g.Count()==1&&!string.IsNullOrWhiteSpace(g.First().Name))
        .Select(g=>g.First()).ToArray();

    internal void SetDisplay(bool? bySeries=null,bool? blur=null,double? tileHeight=null)
    {
        if(tileHeight is {} size&&!double.IsFinite(size))throw new ArgumentOutOfRangeException(nameof(tileHeight));
        var old=(options.BySeries,options.Blur,options.TileHeight);
        var next=(bySeries??BySeries,blur??Blur,Math.Clamp(tileHeight??TileHeight,64,640));
        if(old==next)return;
        (options.BySeries,options.Blur,options.TileHeight)=next;
        Commit(()=>(options.BySeries,options.Blur,options.TileHeight)=old);
    }

    string AlbumName(string name,string? except=null)
    {
        name=name.Trim();
        if(name=="")throw new InvalidOperationException("请输入相册名称。");
        if(options.Albums.Any(a=>a!=null&&a.Id!=except&&string.Equals(a.Name,name,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("已有同名相册。");
        return name;
    }

    int AlbumIndex(string id)
    {
        int index=options.Albums.FindIndex(a=>a?.Id==id);
        if(string.IsNullOrWhiteSpace(id)||index<0||index!=options.Albums.FindLastIndex(a=>a?.Id==id))
            throw new InvalidOperationException("相册已变化，请重新选择。");
        return index;
    }

    internal string CreateAlbum(string name)=>CreateAlbum(name,[]);

    internal string CreateAlbum(string name,IEnumerable<GalleryItem> items)
    {
        var album=new GalleryAlbum(Guid.NewGuid().ToString("N"),AlbumName(name));
        var changed=Memberships(Selected(items,true),album.Id,true);
        options.Albums.Add(album);
        Commit(()=>{
            options.Albums.Remove(album);
            foreach(var (row,ids) in changed)row.AlbumIds=ids;
        });
        return album.Id;
    }

    internal void RenameAlbum(string id,string name)
    {
        int index=AlbumIndex(id);
        var old=options.Albums[index];
        var next=AlbumName(name,id);
        if(old.Name==next)return;
        options.Albums[index]=old with{Name=next};
        Commit(()=>options.Albums[index]=old);
    }

    internal void DeleteAlbum(string id)
    {
        int index=AlbumIndex(id);
        var old=options.Albums[index];
        var changed=Memberships(records,id,false);
        options.Albums.RemoveAt(index);
        Commit(()=>{
            options.Albums.Insert(index,old);
            foreach(var (row,ids) in changed)row.AlbumIds=ids;
        });
    }

    internal void SetAlbum(IEnumerable<GalleryItem> items,string albumId,bool add)
    {
        AlbumIndex(albumId);
        var changed=Memberships(Selected(items,true),albumId,add);
        if(changed.Length>0)Commit(()=>{foreach(var (row,ids) in changed)row.AlbumIds=ids;});
    }

    static (Capture Row,List<string> Ids)[] Memberships(IEnumerable<Capture> rows,string id,bool add)
    {
        var changed=rows.Where(row=>row.AlbumIds.Contains(id)!=add).Select(row=>(row,row.AlbumIds)).ToArray();
        foreach(var (row,ids) in changed)row.AlbumIds=add?[..ids,id]:ids.Where(a=>a!=id).ToList();
        return changed;
    }

    internal void SetFavorite(IEnumerable<GalleryItem> items,bool favorite)
    {
        var changed=Selected(items,true).Where(row=>row.Favorite!=favorite).ToArray();
        if(changed.Length==0)return;
        foreach(var row in changed)row.Favorite=favorite;
        Commit(()=>{foreach(var row in changed)row.Favorite=!favorite;});
    }
}
