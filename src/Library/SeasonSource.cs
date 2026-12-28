using System.Text.Json.Serialization;

namespace AnimeDesk;

// A release title and season number as first imported, before the user grouped
// the season. This is an identity for scanning, independent of the display title.
public sealed record SeasonSource(string Series,int Number);

internal static class SeasonIdentity
{
    internal static bool Occupied(LibraryState state,Season current,string series,int number)=>
        state.Seasons.Any(s=>s!=current&&s.Number==number&&!s.IsReviewOwner&&string.Equals(
            string.IsNullOrWhiteSpace(s.Series)?s.Name:s.Series,series.Trim(),StringComparison.OrdinalIgnoreCase));
}

public sealed record SeasonDecision(string PreviousId,string Series,int Number,bool Grouped);

public partial class Season : IJsonOnDeserialized
{
    internal const string ReviewPrefix="待确认 · ";
    internal const string FolderConflict="文件夹识别规则冲突，请确认归属并重新绑定目录";

    // A provisional owner is distinct from its editable title and ImportSource.
    // It never establishes a confirmed key for scanning or metadata matching.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public SeasonSource? FolderReviewSource {get;set;}
    internal SeasonSource? ReviewOrigin=>FolderReviewSource??LegacyReviewSource();
    internal bool IsReviewOwner=>ReviewOrigin!=null;

    void IJsonOnDeserialized.OnDeserialized()=>FolderReviewSource??=LegacyReviewSource();

    SeasonSource? LegacyReviewSource()
    {
        // A title alone is not evidence. Retain the identity of old pending
        // owners across detached cuts, favorites and edited notes.
        var title=Series?.StartsWith(ReviewPrefix,StringComparison.Ordinal)==true?Series:Name;
        if(title?.StartsWith(ReviewPrefix,StringComparison.Ordinal)!=true||title.Length==ReviewPrefix.Length||
            Episodes==null)return null;
        static bool Conflict(MediaFile? f)=>f is {Pending:true,Reason:FolderConflict};
        bool found=false;
        foreach(var ep in Episodes){
            if(ep?.Files==null||ep.Files.Any(f=>!Conflict(f))||
                ep.DetachedVersions?.Any(v=>!Conflict(v?.File))==true)return null;
            found|=ep.Files.Count>0||ep.DetachedVersions is {Count:>0};
        }
        return found?new(title[ReviewPrefix.Length..],Number):null;
    }

    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public SeasonDecision? SeasonDecision {get;set;}

    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public SeasonSource? ImportSource {get;set;}

    public void CaptureImportSource()
    {
        if(ImportSource!=null || IsReviewOwner || string.IsNullOrWhiteSpace(Series) || Number<0)return;
        // An unconfirmed file or a metadata-only wishlist entry proves no binding.
        if(Episodes.Any(e=>e.Files.Any(f=>!f.Pending)||e.DetachedVersions?.Any(v=>!v.File.Pending)==true))
            ImportSource=new(Series,Number);
    }
}
