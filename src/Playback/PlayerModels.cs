using System.IO;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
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
    public string Label => GuessLabel(Language+" "+Title) is {Length:>0} label ? label : GuessLabel(Path.GetFileName(File));
    public string Identity => $"{Label}|{External}|{Codec}|{Title}|{Id}";
    public string Origin => External ? "外挂" : "内嵌";
    public static string GuessLabel(string raw)
    {
        string id=raw.ToLowerInvariant().Replace('_',' ').Replace('.',' ');
        if (Regex.IsMatch(id,@"简体|簡體|简中|簡中|\b(chs|hans|sc|gb|gbk|zh-cn|zh cn)\b")) return "简体中文";
        if (Regex.IsMatch(id,@"繁体|繁體|繁中|\b(cht|hant|tc|big5|zh-tw|zh tw)\b")) return "繁体中文";
        if (Regex.IsMatch(id,@"中文|国语|汉语|\b(zh|zho|chi|cmn)\b")) return "中文";
        if (Regex.IsMatch(id,@"日[文语本]|\b(jpn|ja|jp|japanese)\b")) return "日语";
        if (Regex.IsMatch(id,@"英[文语]|\b(eng|en|english)\b")) return "英语";
        if (Regex.IsMatch(id,@"粤语|\byue\b")) return "粤语";
        if (Regex.IsMatch(id,@"韩语|\b(ko|kor)\b")) return "韩语";
        return "";
    }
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
        foreach(var lang in new[] { "简体中文","中文","繁体中文" })
        {
            var found=tracks.Where(t=>t.Label==lang).OrderBy(t=>t.Forced).FirstOrDefault();
            if(found!=null) return found;
        }
        return tracks.FirstOrDefault(t=>t.External);
    }
}

internal static class SubtitleFiles
{
    const string Boundary=@"(?:^|[\s._\[\(\-])";
    const string EpisodeNumber=@"(?<number>[0-9]{1,3}(?:\.[0-9]{1,3})?)(?:v[0-9]+)?(?=$|[\s._\[\]\(\)\-]|[集话話])";
    static readonly Regex ExplicitEpisode = new(Boundary+
        @"(?:s(?<season>[0-9]{1,3})[\s._-]*e[\s._-]*|第\s*(?<season>[0-9]{1,3})\s*季\s*第\s*|第\s*|e(?:p(?:isode)?)?[\s._-]*)"+EpisodeNumber);
    static readonly Regex BareEpisode = new(Boundary+EpisodeNumber);
    static readonly Regex Separators = new(@"[\s._\[\]\(\)\-+]+");
    static readonly Regex Descriptor = new(@"^(?:中文字幕|简体中文|繁体中文|双语|中英|中日|简体|簡體|繁体|繁體|简中|簡中|繁中|中文|日语|英语|字幕|集|话|話|"
        +@"chs|cht|hans|hant|zh|cn|tw|hk|sc|tc|gb|gbk|big5|chi|zho|cmn|ja|jpn|jp|en|eng|english|ko|kor|"
        +@"ass|ssa|srt|forced|signs|songs|sdh|cc|default|commentary|"
        +@"[0-9]{3,4}[pi]|[0-9]{3,4}x[0-9]{3,4}|[0-9]{1,2}bit|[hx]26[45]|hevc|avc|av1|aac|flac|"
        +@"web|dl|webrip|bdrip|bluray|hdr|sdr|remux|v[0-9]+|[a-f0-9]{8})$");
    readonly record struct Episode(decimal Number, int? Season, string Title);

    internal static bool IsSub(string path) => Path.GetExtension(path).ToLowerInvariant() is ".ass" or ".ssa" or ".srt";
    static string Stem(string path) => Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
    static bool DescriptorsOnly(string text) => Separators.Split(text).All(t=>t.Length==0 || Descriptor.IsMatch(t));

    static Episode? Identify(string stem)
    {
        var hit=ExplicitEpisode.Matches(stem).LastOrDefault() ?? BareEpisode.Matches(stem).LastOrDefault();
        if(hit is null || !DescriptorsOnly(stem[(hit.Index+hit.Length)..])) return null;
        var title=stem[..hit.Index].Trim(' ','.','_','-');
        // A bracketed release group can differ between the video and subtitle.
        title=Regex.Replace(title,@"^\[[^\]]+\][\s._\-]*(?=[^\s._\-\[])","");
        var key=string.Concat(title.Where(char.IsLetterOrDigit));
        return new(decimal.Parse(hit.Groups["number"].Value,CultureInfo.InvariantCulture),
            hit.Groups["season"].Success?int.Parse(hit.Groups["season"].Value,CultureInfo.InvariantCulture):null,key);
    }

    internal static IEnumerable<string> For(string path, CancellationToken cancel)
    {
        string? dir = Path.GetDirectoryName(path);
        if (dir==null) yield break;
        string video=Stem(path);
        var episode=Identify(video);
        var ranked=new List<(string path,int score)>();
        foreach(string subDir in new[] { "", "Subs", "Subtitles", "字幕" })
        {
            if(cancel.IsCancellationRequested) yield break;
            var folder=Path.Combine(dir,subDir);
            string[] files;
            try
            {
                if (!Directory.Exists(folder)) continue;
                files=Directory.EnumerateFiles(folder).Where(IsSub).Take(3000).ToArray();
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException) { continue; }
            foreach(var file in files)
            {
                if (cancel.IsCancellationRequested) yield break;
                var name=Stem(file);
                if(name==video || (name.StartsWith(video,StringComparison.Ordinal) && "._-[ (".Contains(name[video.Length]) &&
                    DescriptorsOnly(name[video.Length..])))
                    ranked.Add((file,3));
                else if(episode is Episode target && Identify(name) is Episode sub &&
                    sub.Number==target.Number && sub.Season==target.Season &&
                    (sub.Title=="" || sub.Title==target.Title))
                    ranked.Add((file,sub.Title==""?1:2));
            }
        }
        foreach(var group in ranked.GroupBy(v=>MpvTrack.GuessLabel(Stem(v.path))))
        {
            var best=group.Max(x=>x.score);
            var winners=group.Where(x=>x.score==best).OrderBy(x=>x.path,StringComparer.OrdinalIgnoreCase).ToList();
            if(best==3 || winners.Count==1)
                foreach(var entry in winners) yield return entry.path;
        }
    }
}
