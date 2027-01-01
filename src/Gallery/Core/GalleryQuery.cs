using System.IO;

namespace AnimeDesk;

internal sealed record GalleryFilter(string Text="",int? Season=null,double? Episode=null,DateTime? Date=null,
    bool? Subtitles=null,bool? Favorite=null,string Format="",string AlbumId="",string SeasonId="");

internal sealed record GalleryGroup(string Id,IReadOnlyList<GalleryItem> Items,string Title,string Series,
    int? SeasonNumber,double? EpisodeNumber,string EpisodeKind,string SourceFile,string VideoPath)
{
    internal bool CanReplay=>VideoPath!="";
    internal GalleryItem Primary=>Items[0];
    // Keep the whole pair for preview and group operations. Export only the
    // versions that passed every version-specific filter in this projection.
    internal IReadOnlyList<GalleryItem> MatchingItems {get;init;}=Items;
    internal string SeasonId=>Primary.SeasonId;
    internal bool Favorite=>Primary.Favorite||Items.Count==2&&Items[1].Favorite;
    internal DateTime CreatedUtc=>Items.Count==2&&Items[1].CreatedUtc>Primary.CreatedUtc?Items[1].CreatedUtc:Primary.CreatedUtc;
}

internal static class GalleryQuery
{
    // A timestamp is not a frame identity. Unknown, reused or incomplete
    // tokens cannot authorize an operation on another image.
    internal static bool IsPair(Capture a,Capture b)=>
        Guid.TryParseExact(a.GroupId,"N",out var token)&&token!=Guid.Empty&&a.GroupId==b.GroupId&&
        !a.Imported&&!b.Imported&&a.Id!=b.Id&&a.Subtitles!=b.Subtitles&&
        double.IsFinite(a.Position)&&a.Position>=0&&a.Position==b.Position&&
        CaptureIdentity.Complete(a)&&CaptureIdentity.Complete(b)&&
        a.SeasonId==b.SeasonId&&a.EpisodeId==b.EpisodeId&&a.FileId==b.FileId&&
        CaptureIdentity.Of(a)!=CaptureIdentity.Of(b);

    internal static IEnumerable<(Capture Row,Capture? Other)> Frames(List<Capture> rows)
    {
        var tokens=rows.Where(c=>c.GroupId!="").GroupBy(c=>c.GroupId).ToDictionary(g=>g.Key,g=>g.ToArray());
        foreach(var row in rows){
            if(row.GroupId!=""&&tokens[row.GroupId] is [var a,var b]&&IsPair(a,b)){
                if(!row.Subtitles)yield return (row,a==row?b:a);
            }else yield return (row,null);
        }
    }

    static Dictionary<K,T?> Unique<T,K>(IEnumerable<T> rows,Func<T,K> key) where T:class where K:notnull
    {
        var index=new Dictionary<K,T?>();
        foreach(var row in rows){
            var id=key(row);
            if(!index.TryAdd(id,row))index[id]=null;
        }
        return index;
    }

    internal static IReadOnlyList<GalleryGroup> Read(List<Capture> rows,IEnumerable<Season> seasons,GalleryFilter filter)
    {
        if(rows.Count==0)return [];
        var owners=Unique(seasons.Where(s=>!string.IsNullOrEmpty(s.Id)),s=>s.Id);
        // Resolve a season's episodes once even for many captures of one cut.
        var episodes=new Dictionary<Season,Dictionary<string,Episode?>>();
        var versions=new Dictionary<Episode,Dictionary<string,MediaFile?>>();
        var groups=new List<GalleryGroup>();
        var text=filter.Text.Trim();
        var format=filter.Format.TrimStart('.');
        bool Contains(string name)=>name.Contains(text,StringComparison.OrdinalIgnoreCase);
        bool Fits(Capture row)=>
            (filter.Subtitles==null||row.Subtitles==filter.Subtitles)&&
            (format==""||Path.GetExtension(row.Path).TrimStart('.').Equals(format,StringComparison.OrdinalIgnoreCase))&&
            (filter.Date==null||row.CreatedUtc.ToLocalTime().Date==filter.Date.Value.Date);
        foreach(var (row,other) in Frames(rows)){
            if(filter.SeasonId!=""&&filter.SeasonId!=row.SeasonId||
               filter.Favorite!=null&&filter.Favorite!=(row.Favorite||other?.Favorite==true)||
               filter.AlbumId!=""&&!row.AlbumIds.Contains(filter.AlbumId)&&other?.AlbumIds.Contains(filter.AlbumId)!=true)continue;
            bool first=Fits(row),second=other!=null&&Fits(other);
            if(!first&&!second)continue;
            var owner=owners.GetValueOrDefault(row.SeasonId);
            if(filter.Season!=null&&owner?.Number!=filter.Season||
                text!=""&&(owner==null||!Contains(owner.Name)&&!Contains(owner.Series)&&!owner.Aliases.Any(Contains)))continue;
            Episode? ep=null;
            if(owner!=null&&row.EpisodeId!=""){
                if(!episodes.TryGetValue(owner,out var lookup))
                    episodes[owner]=lookup=Unique(owner.Episodes.Where(e=>!string.IsNullOrEmpty(e.Id)),e=>e.Id);
                ep=lookup.GetValueOrDefault(row.EpisodeId);
            }
            if(filter.Episode!=null&&ep?.Number!=filter.Episode)continue;
            MediaFile? file=null;
            if(ep!=null&&row.FileId!=""){
                if(!versions.TryGetValue(ep,out var cuts))
                    versions[ep]=cuts=Unique(ep.Files.Where(f=>!string.IsNullOrEmpty(f.Id)),f=>f.Id);
                file=cuts.GetValueOrDefault(row.FileId);
            }
            var single=GalleryItem.Of(row);
            GalleryItem[] items=other==null?[single]:
                first?[single,GalleryItem.Of(other)]:[GalleryItem.Of(other),single];
            groups.Add(new(other==null?row.Id:row.GroupId,items,
                owner==null?row.Imported?"导入图片":"未关联番剧":owner.Name==""?owner.Series:owner.Name,
                owner?.Series??"",owner?.Number,ep?.Number,ep?.Kind??"",Path.GetFileName(file?.Path)??"",
                file is {Pending:false,Problem:""}&&!string.IsNullOrWhiteSpace(file.Path)?file.Path:""){
                MatchingItems=other==null||first&&second?items:[items[0]]
            });
        }
        return groups.OrderByDescending(g=>g.CreatedUtc).ToArray();
    }
}
