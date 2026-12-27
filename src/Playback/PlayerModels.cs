using System.IO;
using System.Text.Json;
using System.Windows.Input;

namespace AnimeDesk;

public sealed record PlayerItem(string Id, string Path, string Title, string EpisodeLabel, double ResumeSeconds = 0, bool CanAutoNext = false);
public sealed record PlayerRequest(IReadOnlyList<PlayerItem> Items, int Index, string DataRoot, string ScreenshotDirectory,
    bool Private = false, double? StartSeconds = null, string SeasonKey = "", bool Silent = false);
public sealed record PlayerProgress(PlayerItem Item, double Position, double Duration, double Elapsed,
    double From, double To, bool Flush, bool Ended, string SessionId);
public sealed record PlayerCapture(PlayerItem Item, double Position, string Path, bool Subtitles);

internal sealed class SeasonTrack
{
    public string Subtitle { get; set; } = "";
    public bool SubtitleHidden { get; set; }
    public string Audio { get; set; } = "";
    public double Scale { get; set; } = 1;
    public double Position { get; set; } = 100;
    public double Delay { get; set; }
}

internal sealed class PlayerPrefs
{
    public double Volume { get; set; } = 75;
    public bool Muted { get; set; }
    public bool Software { get; set; }
    public bool AutoNext { get; set; } = true;
    public bool PauseMin { get; set; } = true;
    public bool ExitAtEnd { get; set; }
    // Older builds saved ScreenshotSubs=true even when the user never picked
    // a preference. Give the new capture default its own persistent key.
    [System.Text.Json.Serialization.JsonPropertyName("CaptureWithSubtitles")]
    public bool ScreenshotSubs { get; set; }
    public bool AlwaysShowCapture { get; set; }
    public bool MousePause { get; set; } = true;
    public bool MouseFull { get; set; } = true;
    public bool WheelVolume { get; set; } = true;
    public bool Preview { get; set; } = true;
    public int Seek { get; set; } = 5;
    public double Boost { get; set; } = 2;
    public double Width { get; set; } = 1120;
    public double Height { get; set; } = 680;
    public double? Left { get; set; }
    public double? Top { get; set; }
    public Dictionary<string, SeasonTrack> Seasons { get; set; } = new();
    public Dictionary<string, string> Keys { get; set; } = DefaultKeys();
    internal static Dictionary<string, string> DefaultKeys() => new()
    {
        ["播放或暂停"]="Space", ["后退"]="Left", ["快进"]="Right", ["提高音量"]="Up", ["降低音量"]="Down",
        ["静音"]="M", ["全屏"]="F", ["字幕开关"]="S", ["上一集"]="P", ["下一集"]="N",
        ["截图"]="Ctrl+S", ["降低倍速"]=Key.OemOpenBrackets.ToString(), ["提高倍速"]=Key.OemCloseBrackets.ToString(),
        ["正常速度"]="Back", ["画中画"]="Ctrl+P",
        ["上一帧"]=Key.OemComma.ToString(), ["下一帧"]=Key.OemPeriod.ToString()
    };
    internal static PlayerPrefs Read(string root)
    {
        try
        {
            var p = JsonSerializer.Deserialize<PlayerPrefs>(File.ReadAllText(Path.Combine(root, "player.json")));
            if (p?.Keys is null || p.Seasons is null) return new();
            var savedKeys=p.Keys;
            p.Keys=DefaultKeys().ToDictionary(kv=>kv.Key,kv=>{
                if(savedKeys.TryGetValue(kv.Key,out var key) && !string.IsNullOrWhiteSpace(key))return key;
                // A user may already have assigned comma or period in an older version.
                if(kv.Key is "上一帧" or "下一帧" && savedKeys.ContainsValue(kv.Value))return "";
                return kv.Value;
            });
            foreach (var s in p.Seasons.Values)
            {
                if(s is null)continue;
                s.Audio ??= "";
                s.Subtitle ??= "";
                if(s.Subtitle=="off")
                {
                    s.Subtitle="";
                    s.SubtitleHidden=true;
                }
                s.Scale=Math.Clamp(s.Scale,.5,2.5);
                s.Position=Math.Clamp(s.Position,0,100);
            }
            p.Volume = Math.Clamp(p.Volume,0,100);
            p.Seek = Math.Clamp(p.Seek,1,120);
            p.Boost = Math.Clamp(p.Boost,1.25,4);
            return p;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }
    internal void Save(string root)
    {
        var file=Path.Combine(root,"player.json");
        Directory.CreateDirectory(root);
        File.WriteAllText(file+".tmp",JsonSerializer.Serialize(this));
        File.Move(file+".tmp",file,true);
    }
}

internal sealed record MpvTrack(int Id, string Language, string Title, string Codec, string File, bool Forced = false)
{
    public bool External => File.Length>0;
    public string Label => SubtitleLanguage.ForTrack(Language,Title,File);
    // mpv can use the full subtitle filename as the track title. It changes by
    // episode and should not become part of the saved season preference.
    public string Identity => $"{Label}|{External}|{Codec}|{(External?"":Title)}|{Id}";
    public string Origin => External ? "外挂" : "内嵌";
    internal static MpvTrack? Pick(List<MpvTrack> tracks, string pref, bool audio)
    {
        var key=pref.Split('|');
        if(pref!="")
        {
            var exact=tracks.FirstOrDefault(t=>t.Identity==pref);
            if(exact!=null) return exact;
            if(key[0]!="")
            {
                var title=key.Length>=5?string.Join("|",key[3..^1]):"";
                var match=tracks.Where(t=>t.Label==key[0])
                    .OrderByDescending(t=>key.Length>1 && t.External.ToString()==key[1])
                    .ThenByDescending(t=>title.Length>0 && t.Title==title)
                    .ThenByDescending(t=>key.Length>2 && t.Codec==key[2])
                    .ThenBy(t=>t.Forced).FirstOrDefault();
                if(match!=null) return match;
            }
        }
        if (audio) return tracks.FirstOrDefault(t=>t.Label=="日语");
        return tracks.Where(t=>t.External || SubtitleLanguage.Rank(t.Label)<SubtitleLanguage.Other)
            .OrderBy(t=>t.Forced || SubtitleLanguage.IsPartial(t.External?Path.GetFileName(t.File):t.Title))
            .ThenBy(t=>SubtitleLanguage.Rank(t.Label)).FirstOrDefault();
    }
}
