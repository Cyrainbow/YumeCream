using System.Text.Json.Serialization;

namespace AnimeDesk;

public partial class LibraryState
{
    public List<Season> Seasons { get; set; } = [];
    public List<WatchSession> History { get; set; } = [];
    public List<string> Roots { get; set; } = [];
    public Settings Prefs { get; set; } = new();
    public List<Capture> Captures { get; set; } = [];
    public GallerySettings Gallery {get;set=>field=value??new();} = new();
}

public sealed record GalleryAlbum(string Id="",string Name="");
public sealed record GalleryMigration(string CaptureId,string Path,string Sha256);

public sealed class GallerySettings
{
    public string StorageRoot {get;set=>field=value??"";} = "";
    public string RestoredRoot {get;set=>field=value??"";} = "";
    public string DeleteReceipt {get;set=>field=value??"";} = "";
    // Only a verified move out of the local shots directory creates a receipt.
    public List<GalleryMigration> RetainedCopies {get;set=>field=value??[];} = [];
    public bool Blur {get;set;}
    public bool BySeries {get;set;}
    public double TileHeight {get;set;} = 164;
    public List<GalleryAlbum> Albums {get;set=>field=value??[];} = [];
}

public partial class Settings
{
    public bool Offline { get; set; }
    public bool Private { get; set; }
    public bool AutoStart { get; set; } = true;
    public bool AutoFinish { get; set; } = true;
    public string Theme { get; set; } = "跟随系统";
    public string Hero { get; set; } = "最近观看";
    public string HeroId { get; set; } = "";
    public string HeroImage { get; set; } = "";
    public bool Collapsed { get; set; }
    public int UiZoomPercent { get; set; } = 100;
    public bool WatchFolders { get; set; } = true;
    public List<string> HomeRows { get; set; } = ["继续观看", "最近添加"];
    public string StartupPage { get; set; } = "首页";
    public string LastPage { get; set; } = "首页";
    public string Sort { get; set; } = "最近添加";
    public bool Group { get; set; } = true;
    public bool ToTray { get; set; }
    public bool BackgroundScan { get; set; }
    public bool Resume { get; set; }
    public bool RememberScreen { get; set; } = true;
    public string External { get; set; } = "";
    public string BackupFolder { get; set; } = "";
    public double Width {get; set;}
    public double Height {get; set;}
    public double Left {get; set;}
    public double Top {get; set;}
    public bool Maximized {get; set;}
    // Some legacy headers explicitly stored null rather than omitting filters.
    public Dictionary<string,string> Filters {get;set=>field=value??[];} = [];
}

public partial class Season
{
    public string Id {get;set;} = Guid.NewGuid().ToString("N");
    public string Series {get;set;} = "";
    public string Name {get;set;} = "";
    public int Number {get;set;} = 1;
    public string Summary {get;set;} = "";
    public string Cover {get;set;} = "";
    public string Background {get;set;} = "";
    public int Year {get;set;}
    public int BangumiId {get;set;}
    public double Score {get;set;}
    public int Total {get;set;}
    public bool Finished {get;set;}
    public bool Favorite {get;set;}
    public int Rating {get;set;}
    public string Status {get;set;} = "未标记";
    public bool Manual {get;set;}
    // A legacy null text is equivalent to an omitted value, even for an
    // intentionally empty active draft. DraftActive is stored independently.
    public string Review {get;set=>field=value??"";} = "";
    public string Draft {get;set=>field=value??"";} = "";
    // A deliberately cleared draft differs from having no draft at all.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool DraftActive {get;set;}
    public DateTime ReviewUtc {get;set;}
    public DateTime AddedUtc {get;set;} = DateTime.UtcNow;
    public List<string> Aliases {get;set;} = [];
    public List<string> Genres {get;set;} = [];
    public List<string> Tags {get;set;} = [];
    public List<string> Collections {get;set;} = [];
    public HashSet<string> Locked {get;set;} = [];
    public List<Episode> Episodes {get;set;} = [];
}

public partial class Episode
{
    public string Id {get;set;} = Guid.NewGuid().ToString("N");
    public double Number {get;set;}
    public string Name {get;set;} = "";
    public string Kind {get;set;} = "正片";
    public bool Watched {get;set;}
    public string PreferredFileId {get;set;} = "";
    public List<MediaFile> Files {get;set;} = [];
}

public sealed record ReplacementEvidence(string Path,string Fingerprint);

// Negative evidence only. An unresolved conflict may prevent automatic
// assignment, never provide a file identity or a playable target.
public sealed record ReviewSlot(string SeasonKey,string? SeasonId,string Kind,double Number);

public partial class MediaFile
{
    // Missing in older archives. Do not infer a manual edit from Pending.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? NumberOrigin {get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ReviewSlot? ContestedSlot {get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ReplacementEvidence? Overwritten {get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool ExcludedDuplicate {get;set;}
    // The displayed reason can change while a different cut at the same path
    // is still awaiting explicit assignment.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ReplacementEvidence? PendingReplacement {get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? ConfirmedReplacementPath {get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool EndedNaturally {get;set;}
    public string Id {get;set;} = Guid.NewGuid().ToString("N");
    public string Path {get;set;} = "";
    public double Duration {get;set;}
    public double Position {get;set;}
    public DateTime UpdatedUtc {get;set;}
}

public partial class WatchSession
{
    public string Id {get;set;} = Guid.NewGuid().ToString("N");
    public string SeasonId {get;set=>field=value??"";} = "";
    public string EpisodeId {get;set=>field=value??"";} = "";
    public string FileId {get;set=>field=value??"";} = "";
    public DateTime StartedUtc {get;set;} = DateTime.UtcNow;
    public double Seconds {get;set;}
    public double Position {get;set;}
}

public class Capture
{
    // Pre-gallery records have no ID. Persist the new ID on the next save.
    public string Id {get;set=>field=string.IsNullOrWhiteSpace(value)?Guid.NewGuid().ToString("N"):value;} = Guid.NewGuid().ToString("N");
    public string GroupId {get;set=>field=value??"";} = "";
    public string StorageRoot {get;set=>field=value??"";} = "";
    public bool Imported {get;set;}
    public List<string> AlbumIds {get;set=>field=value??[];} = [];
    public string SeasonId {get;set=>field=value??"";} = "";
    public string EpisodeId {get;set=>field=value??"";} = "";
    public string FileId {get;set=>field=value??"";} = "";
    public double Position {get;set;}
    public string Path {get;set=>field=value??"";} = "";
    public DateTime CreatedUtc {get;set;} = DateTime.UtcNow;
    public bool Favorite {get;set;}
    public bool Subtitles {get;set;}
}
