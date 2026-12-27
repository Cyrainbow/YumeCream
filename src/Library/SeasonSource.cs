using System.Text.Json.Serialization;

namespace AnimeDesk;

// A release title and season number as first imported, before the user grouped
// the season. This is an identity for scanning, independent of the display title.
public sealed record SeasonSource(string Series,int Number);

public partial class Season
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public SeasonSource? ImportSource {get;set;}

    public void CaptureImportSource()
    {
        if(ImportSource!=null || string.IsNullOrWhiteSpace(Series) || Number<0)return;
        // An unconfirmed file or a metadata-only wishlist entry proves no binding.
        if(Episodes.Any(e=>e.Files.Any(f=>!f.Pending)||e.DetachedVersions?.Any(v=>!v.File.Pending)==true))
            ImportSource=new(Series,Number);
    }
}
