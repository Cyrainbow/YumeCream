using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace AnimeDesk;

public sealed record ParsedName(string Title, int Season, double Number, string Kind, string Resolution, string Reason)
{
    public bool Ambiguous => Reason.Length > 0;
}

public static class MediaNames
{
    static Regex Rx(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(100));

    static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".m4v", ".avi", ".ts", ".m2ts", ".mts", ".webm", ".mpg", ".mpeg", ".mov",
        ".wmv", ".flv", ".ogm", ".m2v", ".vob", ".rmvb", ".3gp", ".mxf"
    };

    const string DecimalNumber = @"[0-9]{1,4}(?:\.[0-9]{1,2})?";
    const string HanNumber = @"[〇零一二三四五六七八九十百两兩]{1,5}";
    const string EpisodeWord = @"E(?:P(?:ISODE)?)?";
    const string Revision = @"(?:[ ._-]*v[0-9]{1,2})?";
    const string FinalWord = @"(?:(?:[ ._-]*(?:END|FIN|完|终|終|最终话|最終話))(?=$|[ ._-]))?";
    // E07.1080p is delimited even when an unknown release suffix prevents
    // trimming all metadata. Keep rejecting partial decimals such as E07.123.
    const string NumberEnd = @"(?:(?![a-z0-9]|\.[0-9])|(?=\." + PixelPattern + "))";
    const string PixelPattern = @"(?<![a-z0-9])(?:[0-9]{3,4}[X×*](?<height>4320|2160|1440|1080|900|720|576|480|360)(?:[pi])?|(?<height>4320|2160|1440|1080|900|720|576|480|360)[pi]|(?<uhd>[48])K)(?![a-z0-9])";
    const string DatePattern = @"(?<![0-9])(?:19|20)[0-9]{2}[-.](?:0?[1-9]|1[0-2])[-.](?:0?[1-9]|[12][0-9]|3[01])(?![0-9])";
    const string Segment = @"(?:第\s*|" + EpisodeWord + @"[ ._#-]*|#\s*)?(?:" + DecimalNumber + "|" + HanNumber + @")(?:\s*[话話集回])?";
    static readonly Regex Pixels = Rx(PixelPattern);
    // A channel count belongs to its audio/source tag. Matching 2.0 or 5.1
    // independently would discard legitimate fractional episode numbers.
    const string Channels = @"[1257][. ][01](?:CH)?";
    const string AudioPattern =
        @"(?:DTS(?:[ ._-]?(?:HD|X)(?:[ ._-]?MA)?)?|TRUEHD|E?AC[ ._-]?3|DDP|" +
        @"(?:[1-9][0-9]?\s*[x×*]\s*)?(?:AAC|OPUS|FLAC|ALAC))(?:[ ._]*" + Channels + @")?(?:\s*[x×*]\s*[1-9][0-9]?)?";
    const string TechPattern =
        @"(?<![a-z0-9])(?:[xh][ .]?26[456]|HEVC(?:[ ._-]MAIN10)?|AVC|AV1|VC-?1|VP[89]|MPEG[ ._-]?[24]|" +
        AudioPattern + @"|ATMOS|[257]\.1CH|HI10P?|VORBIS|MP3|WEB[ ._-]?(?:DL|RIP)(?:[ ._]+(?:DV|" + Channels + @"))?|" +
        @"BLU[ ._-]?RAY|DVD(?:[ ._-]?RIP)?|BD(?:MV|RIP)|HDTV|HDR(?:10\+?)?|SDR|UHD|DOLBY[ ._-]?VISION|(?:8|10|12)[ ._-]?BIT|[0-9]{2,3}(?:\.[0-9]+)?FPS|MP4|MKV|GB|BIG5|CH[ST]|ZH(?:[-_]?(?:HANS?|HANT|CN|TW))?|JPN|ENG|MULTI(?:[ ._-]?SUBS?)?|DUAL[ ._-]?AUDIO|REPACK|PROPER|REMUX|V[0-9]{1,2}|[0-9A-F]{8})(?![a-z0-9])|(?:简繁日|繁简日|简繁|繁简|简日|繁日|日简|日繁|双语|雙語|简体|簡體|繁体|繁體|內嵌|内嵌|外挂|外掛|中字|无字幕|無字幕|日语|日語|修正版|重制版|重製版|动画版|動畫版|字幕|内封|內封)";
    static readonly Regex Metadata = Rx(@"(?:" + PixelPattern + "|" + DatePattern + "|" + TechPattern + ")");
    static readonly Regex ShortMetadata = Rx(@"^(?:BD|WEB|DV|RAW|GB|BIG5|CRC32?|简|簡|繁|日|中|英|完|END|FIN)$");
    static readonly Regex Bracket = Rx(@"\[(?<square>[^\[\]]+)\]|\((?<round>[^()]+)\)");
    static readonly Regex SeasonToken = Rx(
        @"(?<![a-z0-9])(?:S|Season[ ._-]*)0*(?<s>[0-9]{1,2})(?=(?:[ ._-]*" + EpisodeWord + @"[ ._#-]*[0-9])|[^a-z0-9]|$)|第\s*(?<s>[0-9]{1,2}|" + HanNumber + @")\s*(?:[季期]|シーズン)|シーズン\s*(?<s>[0-9]{1,2}|" + HanNumber + @")|(?<![0-9])(?<s>[0-9]{1,2})(?:st|nd|rd|th)[ ._-]*Season\b");
    static readonly Regex KindToken = Rx(
        @"(?<![a-z0-9])(?<k>(?:OVA|OAD)[ ._-]+NC(?:OP|ED)|NCOP|NCED|MMR|TOKUTEN|OVA|OAD|ONA|SP(?:ECIALS?)?|MOVIE|FILM|PREVIEW|PV|OP|ED|TRAILER|EXTRAS?)(?![a-z])|(?<k>特别篇|特別篇|特別編|特别编|特典映像|映像特典|特典|番外篇?|剧场版|劇場版|电影版|電影版|总集篇|總集篇|総集編|片头|片頭|片尾|预告片?|預告片?)");
    static readonly Regex Explicit = Rx(
        @"(?:(?<![a-z0-9])" + EpisodeWord + @"[ ._#-]*(?<n>" + DecimalNumber + @")|第\s*(?<n>" + DecimalNumber + "|" + HanNumber + @")\s*[话話集回]|#\s*(?<n>" + DecimalNumber + @"))" + Revision + NumberEnd);
    static readonly Regex Bare = Rx(
        @"(?:^|[ _-]|(?<![0-9])\.)(?<n>" + DecimalNumber + @")" + Revision + FinalWord + @"[ ._-]*$");
    static readonly Regex BareMarked = Rx(
        @"(?:^|[ ._-])(?<n>" + DecimalNumber + "|" + HanNumber + @")\s*[话話集回]" + Revision + FinalWord + @"[ ._-]*$");
    static readonly Regex Range = Rx(
        @"(?<![a-z0-9.])(?=(?<a>" + Segment + @")(?<separator>\s*(?<sign>[-~〜～至到&+、,]|\bto\b|\band\b)\s*)(?<b>" + Segment + @")" + Revision + NumberEnd + ")");
    static readonly Regex JoinedEpisodes = Rx(@"(?<![a-z0-9])" + EpisodeWord + DecimalNumber + @"(?:" + EpisodeWord + DecimalNumber + @")+" + NumberEnd);
    // Without an audio tag, a second number after "- 07" is ambiguous.
    static readonly Regex AdjacentNumbers = Rx(@" - " + DecimalNumber + Revision + @" +" + Channels + "$");
    static readonly Regex Batch = Rx(
        @"(?<![a-z0-9])(?:BATCH|COMPLETE(?:[ ._-]+(?:SERIES|SEASON))?|BOX[ ._-]+SET|BD[ ._-]*BOX)(?![a-z0-9])|(?:全\s*(?:[0-9]{1,3}|" + HanNumber + @")\s*[集话話回]|全集|合[集辑輯]|一挙放送|双[集话]|雙[集話]|兩集|两集)(?=$|[ ._-])");
    static readonly Regex MarkedBatch = Rx(
        @"(?<![a-z0-9])(?:ALL[ ._-]+(?:EPISODES?|SEASONS?)|SEASON(?<plural>S)?[ ._-]+[0-9]{1,2}(?<separator>[ ._-]*[-~][ ._-]*)(?<last>[0-9]{1,2}))(?![a-z0-9])");
    // In a directory "Season 1-2" and "第1-2季" describe the collection,
    // not a series called "2". Keep this interpretation out of filenames.
    const string SeasonValue = @"(?:[0-9]{1,2}|" + HanNumber + ")";
    const string SeasonPair = @"(?<first>" + SeasonValue + @")\s*(?<join>[-~至到+&、,])\s*(?<last>" + SeasonValue + ")";
    static readonly Regex SeasonSpan = Rx(@"(?<![a-z0-9])(?:S(?:EASONS?)?|季)[ ._-]*" + SeasonPair + @"(?![a-z0-9])|第\s*" + SeasonPair + @"\s*季");
    // Only whole folder labels are weak evidence. Keep titles such as "TV Days".
    static readonly Regex ReleaseDir = Rx(
        @"^(?:BD(?:[ ._-]*REMUX)?|WEB|F?HD|SD|TV版?|EPISODES?|(?:全\s*(?:[0-9]{1,4}|" + HanNumber +
        @")?|第\s*[0-9]{1,4}\s*[-~至到]\s*[0-9]{1,4})\s*[集话話回]|(?:[简簡繁][体體]?中(?:文)?|" +
        @"[日英粤粵国國][语語文配]|[国國][日粤粵]|[日粤粵][国國]|普通[话話]|原[声聲])版?)$");
    static readonly Regex Squeeze = Rx(@"[\s_]+");
    static readonly Regex CommonDir = Rx(
        @"^(?:animation|anime|video[s]?|downloads?|new[ _]folder(?:[ _][0-9]+)?|untitled|新建文件夹|新增資料夾|番剧库?|番劇庫?|新番|动漫|動漫|动画|動畫|下载|下載|合集|正片|正片合集|剧集|劇集|temp|video[ _]ts|stream|bdmv|credits?|extras?|specials?|sp|ova|oad|ncop|nced|movies?|附加|附录|附錄|(?:disc|disk|cd|vol(?:ume)?)[ _.-]*[0-9]+)$");
    static readonly Regex SkipDir = Rx(@"^(?:video[ _]ts|stream|bdmv|credits?|extras?|specials?|sp|ova|oad|ncop|nced|movies?|附加|附录|附錄|正片|剧集|劇集|(?:disc|disk|cd|vol(?:ume)?)[ _.-]*[0-9]+)$");
    static readonly Regex GroupTag = Rx(@"(?:字幕[组組社]|汉化[组組]|漢化[组組]|Raw[s]?|发布组|發佈組)$|^(?:ANi|Group|字幕|组|組)$");
    static readonly Regex BoxContents = Rx(@"^(?:[0-9]{1,4}\s*[-~]\s*[0-9]{1,4}\s*(?:TV)?\s*(?:全[集話话]?|合集)?|(?:TV)?全集)\s*(?:[+&].*)?$");
    static readonly Regex CombinedCredits = Rx(@"^NC(?:OP|ED)\s*[+&、]\s*NC(?:OP|ED)$");
    const string MenuTag = @"(?:(?:(?:BD|DVD|TOP|MAIN)[ ._-]*)?MENUS?|メニュー|光盘菜单|光碟選單|菜单|菜單)";
    const string AudioTag = @"(?:(?:(?:DRAMA|AUDIO|BONUS|SOUNDTRACK|CHARACTER|特典|音乐|音樂|ドラマ)[ ._-]*)?CDS?|OST|(?:ORIGINAL[ ._-]*)?SOUNDTRACKS?|原声带|原聲帶)";
    static readonly Regex AssetDir = Rx(@"^(?:(?<menu>" + MenuTag + ")|" + AudioTag + ")$");
    static readonly Regex AssetLabel = Rx(@"[\[(]\s*(?:(?<menu>" + MenuTag + @")(?:[ ._-]*(?<n>[0-9]+))?|" + AudioTag + @")\s*[\])]");
    static readonly Regex AssetName = Rx(@"^(?:" + MenuTag + @"|TRACK|DISC[ ._-]*MENU|音轨|音軌)?[ ._]*[0-9]*$");
    static readonly Regex DiscDir = Rx(@"^(?:disc|disk|cd|vol(?:ume)?)[ _.-]*[0-9]+$");
    static readonly Regex Year = Rx(@"^(?:19|20)[0-9]{2}$");
    static readonly Regex ASCII = Rx(@"^[0-9]+$");
    static readonly Regex Subpart = Rx(@"(?:^|[ ._-]|[话話集回])(?:[上中下][集篇部]?|前編|後編|前篇|后篇|後篇|(?:PART|PT)[ ._-]*(?:[A-D]|[0-9]{1,2}))[ ._-]*$");
    static readonly char[] Ends = " .-_:：─–—~[]()【】『』「」".ToCharArray();
    static readonly char[] MetadataSeparators = " .-_:：+&、,[]()".ToCharArray();

    public static bool IsVideo(string path) => Extensions.Contains(Path.GetExtension(path));

    // A disc number alone is not an audio marker. A release tag needs a title before
    // it, otherwise [Menu][01] and Menu - 01 can be valid episode names.
    static Match TaggedAsset(string name)
    {
        foreach (Match label in AssetLabel.Matches(name))
        {
            if (label.Index == 0) continue;
            var prefix = Clean(name[..label.Index]);
            // A final tag after an episode number may be the episode's own title.
            if (!Explicit.IsMatch(SeasonToken.Replace(prefix, " ")) && HasTitle(TitleOf(prefix))) return label;
        }
        return Match.Empty;
    }

    public static bool IsNonEpisodeAsset(string path)
    {
        // Uncertain names stay visible for review, including pathological regex input.
        try {
            // Bracket parsing runs nested patterns. On cold starts their initial
            // JIT can exhaust the outer timeout. Retry once for short filenames.
            try { return DiscAsset(path); }
            catch (RegexMatchTimeoutException) when (Path.GetFileName(path).Length<=255) { return DiscAsset(path); }
        }
        catch (RegexMatchTimeoutException) { return false; }
        catch (ArgumentException) { return false; }
    }

    static bool DiscAsset(string path)
    {
        var name = Normalize(Path.GetFileNameWithoutExtension(path));
        if (TaggedAsset(name).Success) return true;
        var parent = Path.GetDirectoryName(path);
        if (DiscDir.IsMatch(Path.GetFileName(parent) ?? "")) parent = Path.GetDirectoryName(parent);
        var directory = Normalize(Path.GetFileName(parent) ?? "").Trim(Ends);
        var folder=AssetDir.Match(directory);
        if (!folder.Success) return false;
        // A label at the start can be a series title. It becomes a disc label
        // only inside a folder of the same type, e.g. menu/[menu][01].mkv.
        var first=AssetLabel.Match(name);
        if (first.Success && first.Index==0 && folder.Groups["menu"].Success==first.Groups["menu"].Success)
            return true;
        if (!IsVideo(path)) return true;
        var stem = Clean(name);
        if (AssetName.IsMatch(stem) || AssetDir.IsMatch(stem)) return true;
        // Keep explicitly named episodes and playable extras under similarly named folders.
        return !FindKind(stem).Success && !FindEpisode(stem).Success &&
            !Bracket.Matches(name).Any(m => Year.IsMatch(m.Value.Trim(Ends)));
    }

    internal static string NormalizeText(string value, NormalizationForm form = NormalizationForm.FormC)
    {
        try { return value.Normalize(form); }
        catch (ArgumentException) { return value; }
    }
    static string Normalize(string value) => NormalizeText(value, NormalizationForm.FormKC)
        .Replace('【', '[').Replace('】', ']').Replace('〖', '[').Replace('〗', ']')
        .Replace('–', '-').Replace('—', '-').Replace('−', '-').Replace('〜', '~');
    static string Pretty(string value) => Squeeze.Replace(value.Replace('.', ' ').Trim(Ends), " ").Trim();
    static bool HasTitle(string value) => value.Length > 0 && !CommonDir.IsMatch(value) && !Year.IsMatch(value);

    static int Integer(string value)
    {
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number)) return number;
        const string digits = "〇一二三四五六七八九";
        int result = 0;
        int pending = 0;
        foreach (var digit in value)
        {
            if (digit is '十' or '百')
            {
                result += (pending == 0 ? 1 : pending) * (digit == '百' ? 100 : 10);
                pending = 0;
                continue;
            }
            var position = digits.IndexOf(digit switch { '零' => '〇', '两' or '兩' => '二', _ => digit });
            if (position < 0) return -1;
            pending = pending * 10 + position;
        }
        return result + pending;
    }

    static bool TryNumber(string value, out double number)
    {
        if (double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out number)) return true;
        number = Integer(value);
        return number >= 0;
    }

    static string Kind(string value) => value.ToUpperInvariant() switch
    {
        "MOVIE" or "FILM" or "剧场版" or "劇場版" or "电影版" or "電影版" => "剧场版",
        "NCOP" => "NCOP",
        "NCED" => "NCED",
        "MMR" => "MMR",
        "TOKUTEN" or "特典映像" or "映像特典" => "特典",
        string token when token.EndsWith("NCOP", StringComparison.Ordinal) => "OVA NCOP",
        string token when token.EndsWith("NCED", StringComparison.Ordinal) => "OVA NCED",
        "OP" or "ED" or "片头" or "片頭" or "片尾" or "PREVIEW" or "PV" or "TRAILER" or "预告" or "预告片" or "預告" or "預告片" or "EXTRA" or "EXTRAS" or "特典" => "附加",
        "OVA" or "OAD" => "OVA",
        _ => "SP"
    };

    static string Resolution(string raw)
    {
        var match = Pixels.Match(raw);
        return !match.Success ? "" : match.Groups["height"].Success ? match.Groups["height"].Value + "p" :
            match.Groups["uhd"].Value == "8" ? "4320p" : "2160p";
    }

    static bool IsMetadata(string value) => Year.IsMatch(value) || ShortMetadata.IsMatch(value) ||
        Metadata.Replace(value, "").Trim(MetadataSeparators).Length == 0;

    static string TrimMetadata(string value)
    {
        var end = value.TrimEnd(MetadataSeparators).Length;
        var matches = Metadata.Matches(value);
        for (int i = matches.Count - 1; i >= 0; i--)
        {
            var match = matches[i];
            if (match.Index + match.Length != end) break;
            end = value[..match.Index].TrimEnd(MetadataSeparators).Length;
        }
        return value[..end];
    }

    static Match FindKind(string value)
    {
        foreach (Match match in KindToken.Matches(value))
        {
            var tail = value[(match.Index + match.Length)..].Trim(Ends);
            if (match.Value.Equals("MMR", StringComparison.OrdinalIgnoreCase) ||
                match.Value.Equals("TOKUTEN", StringComparison.OrdinalIgnoreCase))
            {
                // MMR can also start a real title, e.g. "MMR Report E01" or "MMR - 01".
                if (match.Index == 0 && value[match.Length..].TrimStart().StartsWith('-')) continue;
                if (tail.Length > 0 && !char.IsAsciiDigit(tail[0]) &&
                    Explicit.Match(tail) is not { Success: true, Index: 0 }) continue;
            }
            if (tail.Length == 0 || char.IsAsciiDigit(tail[0]) || Explicit.IsMatch(tail) || Range.IsMatch(tail) ||
                BareMarked.IsMatch(tail) || Kind(match.Value) == "剧场版" &&
                (match.Value[0] > 127 || value[(match.Index + match.Length)..].TrimStart().StartsWith('-')))
                return match;
        }
        return Match.Empty;
    }

    static bool StructuralGroup(string value)
    {
        if (IsMetadata(value)) return false;
        var season = SeasonToken.Match(value);
        var explicitEpisode = Explicit.Match(value);
        var kind = FindKind(value);
        return season.Success && season.Index == 0 || explicitEpisode.Success && explicitEpisode.Index == 0 ||
            kind.Success && kind.Index == 0 || Batch.IsMatch(value) || MarkedBatch.IsMatch(value) ||
            Range.IsMatch(value) || JoinedEpisodes.IsMatch(value) ||
            Bare.Match(value) is { Success: true, Index: 0 } || BareMarked.Match(value) is { Success: true, Index: 0 };
    }

    static string Clean(string raw, bool directory = false)
    {
        var bracketTitles = new List<(int Position, string Title)>();
        int firstNumber = int.MaxValue;
        var plain = Bracket.Replace(raw, match =>
        {
            var value = (match.Groups["square"].Success ? match.Groups["square"] : match.Groups["round"]).Value.Trim();
            if (value.Length == 0 || IsMetadata(value) || GroupTag.IsMatch(value) || DiscDir.IsMatch(value) ||
                directory && BoxContents.IsMatch(value)) return " ";
            if (StructuralGroup(value))
            {
                var bare = Bare.Match(value);
                if (bare.Success || Explicit.IsMatch(value) || Range.IsMatch(value))
                    firstNumber = Math.Min(firstNumber, match.Index);
                if (bare is not { Success: true, Index: 0 }) return " " + value + " ";
                // Preserve both candidates in "- 07 [12.01]" for the existing
                // multi-episode check. Do not reinterpret explicit SxxExx tokens.
                var prefix = raw[..match.Index];
                var prior = Bare.Match(prefix);
                bool second = prior.Success && prefix[..prior.Index].TrimEnd().EndsWith('-');
                return (second ? " + E" : " E") + value + " ";
            }
            if (Subpart.Match(value) is { Success: true, Index: 0 }) return " " + value + " ";
            if (match.Groups["square"].Success) bracketTitles.Add((match.Index, value));
            return " ";
        });
        // Bracketed release titles usually follow one or more release group names.
        plain = TrimMetadata(plain);
        if (bracketTitles.Count > 0 && !HasTitle(TitleOf(plain)))
        {
            var title = bracketTitles.LastOrDefault(entry => entry.Position < firstNumber).Title;
            plain = (title ?? bracketTitles[^1].Title) + " " + plain;
        }
        return Squeeze.Replace(plain, " ").Trim(Ends);
    }

    static string Remove(string value, Match token) => token.Success ?
        value[..token.Index] + new string(' ', token.Length) + value[(token.Index + token.Length)..] : value;

    static Match FindEpisode(string value, Match? kind = null)
    {
        var episode = Explicit.Match(value);
        if (episode.Success) return episode;
        // Some releases keep a group name after the codec. In that case
        // "- 07" and "SP02" before a resolution still outrank trailing audio
        // numbers. A numeric title alone (e.g. Area 88) is not such a marker.
        if (Pixels.Match(value) is { Success: true } resolution)
        {
            var before = Bare.Match(value[..resolution.Index]);
            if (before.Success && (value[..before.Index].TrimEnd().EndsWith('-') ||
                kind is { Success: true } && kind.Index < before.Index)) return before;
        }
        episode = BareMarked.Match(value);
        return episode.Success ? episode : Bare.Match(value);
    }

    static string TitleOf(string value)
    {
        value = SeasonToken.Replace(value, match => new string(' ', match.Length));
        value = Remove(value, FindKind(value));
        value = Subpart.Replace(value, " ");
        var range = FindRange(value, null);
        var episode = FindEpisode(value);
        if (range.Success && (range.Index > 0 || !HasTitle(Pretty(value[..episode.Index])))) value = value[..range.Index];
        else if (episode.Success) value = value[..episode.Index];
        return Pretty(TrimMetadata(Batch.Replace(value, " ")));
    }

    static Match FindRange(string value, string? parentTitle)
    {
        foreach (Match range in Range.Matches(value))
        {
            var first = range.Groups["a"].Value;
            var second = range.Groups["b"].Value;
            bool firstBare = ASCII.IsMatch(first);
            bool secondBare = ASCII.IsMatch(second);
            if (firstBare && Year.IsMatch(first) || secondBare && Year.IsMatch(second))
                continue;
            if (range.Groups["sign"].Value != "-" || !firstBare)
                return range;
            var prefix = Pretty(value[..range.Index]);
            var separator = range.Groups["separator"].Value;
            var candidateTitle = Pretty(value[..(range.Index + first.Length)]);
            if (separator.Length > 1 && (string.Equals(parentTitle, candidateTitle, StringComparison.OrdinalIgnoreCase) ||
                !secondBare || first[0] != '0' && Integer(first) > Integer(second)))
                continue;
            if (prefix.Length > 0 || Integer(first) <= Integer(second) || first[0] == '0')
                return range;
        }
        return AdjacentNumbers.Match(value);
    }

    public static ParsedName Parse(string path)=>Parse(path,out _);

    internal static ParsedName Parse(string path,out bool seasonInName)
    {
        try { return ParseCore(path,out seasonInName); }
        catch (RegexMatchTimeoutException) when (Path.GetFileName(path).Length<=255) { return ParseCore(path,out seasonInName); }
    }

    static string ReadDirectorySeason(string directory, ref int season, ref bool zeroSeason, ref string reason)
    {
        var range = SeasonSpan.Match(directory);
        if (range.Success)
        {
            int start = Integer(range.Groups["first"].Value), end = Integer(range.Groups["last"].Value);
            bool continuous = range.Groups["join"].Value is "-" or "~" or "至" or "到";
            bool included = season == start || season == end || continuous && start < season && season < end;
            if (reason.Length == 0 && (season < 1 || !included)) reason = "目录含多个季度";
            return Remove(directory, range);
        }

        var tokens = SeasonToken.Matches(directory);
        if (tokens.Count == 0) return directory;
        directory = SeasonToken.Replace(directory, " ");
        int candidate = Integer(tokens[0].Groups["s"].Value);
        if (tokens.Count > 1)
        {
            var numbers = tokens.Select(m => Integer(m.Groups["s"].Value)).Distinct().ToArray();
            if (numbers.Length > 1)
            {
                if (reason.Length == 0 && (season < 1 || !numbers.Contains(season))) reason = "目录含多个季度";
                directory = directory.Trim(MetadataSeparators);
                return directory is "至" or "到" ? "" : directory;
            }
        }
        zeroSeason |= candidate == 0;
        if (season < 1) season = candidate;
        else if (candidate > 0 && season != candidate && reason.Length == 0)
            reason = "文件名与目录的季度不一致";
        return directory;
    }

    static ParsedName ParseCore(string path,out bool seasonInName)
    {
        var raw = Normalize(Path.GetFileNameWithoutExtension(path));
        var asset = TaggedAsset(raw);
        var clean = Clean(asset.Success ? raw[..asset.Index] + " " + asset.Groups["n"].Value + " " +
            raw[(asset.Index + asset.Length)..] : raw);
        var resolution = Resolution(raw);
        var seasons = SeasonToken.Matches(clean).Select(match => Integer(match.Groups["s"].Value)).Distinct().ToArray();
        seasonInName = seasons.Any(n=>n>0);
        bool zeroSeason = seasons.Contains(0);
        var kindToken = FindKind(clean);
        var kind = kindToken.Success ? Kind(kindToken.Value) : "正片";
        var season = seasons.FirstOrDefault();
        var reason = seasons.Length > 1 ? "文件名含多个季度" : "";
        string? parentTitle = null;
        var parent = Path.GetDirectoryName(path);
        for (int depth = 0; depth < 6 && !string.IsNullOrEmpty(parent); depth++, parent = Path.GetDirectoryName(parent))
        {
            var name = Normalize(Path.GetFileName(parent));
            if (name.Length == 0) break;
            var directory = Clean(name, directory: true);
            if (resolution.Length == 0) resolution = Resolution(name);
            if (CombinedCredits.IsMatch(directory)) continue;
            if (AssetDir.Match(directory) is { Success: true } folder && (asset.Success || IsNonEpisodeAsset(path)))
            {
                if (!asset.Success) asset = folder;
                continue;
            }
            var dirWithoutSeason = ReadDirectorySeason(directory, ref season, ref zeroSeason, ref reason);
            var dirKind = FindKind(directory);
            if (kind == "正片" && dirKind.Success) kind = Kind(dirKind.Value);
            var title = Pretty(Remove(dirWithoutSeason, FindKind(dirWithoutSeason)));
            if (ReleaseDir.IsMatch(title)) continue;
            if (HasTitle(title))
            {
                parentTitle = title;
                break;
            }
            if (CommonDir.IsMatch(title) && !SkipDir.IsMatch(title)) break;
        }

        // Manually selected menu clips can be kept, even if directory scans ignore them.
        if (asset.Success) kind = !asset.Groups["menu"].Success ? "CD" : kind == "OVA" ? "OVA 菜单" : "菜单";
        var candidate = Remove(SeasonToken.Replace(clean, match => new string(' ', match.Length)), kindToken);
        var subpart = Subpart.Match(candidate);
        candidate = Remove(candidate, subpart);
        var episode = FindEpisode(candidate, kindToken);
        var explicitEpisodes = Explicit.Matches(candidate);
        if (kindToken.Success && episode.Success && explicitEpisodes.Count == 0 && episode.Index < kindToken.Index)
            episode = Match.Empty;
        var range = FindRange(candidate, parentTitle);
        var joined = JoinedEpisodes.Match(candidate);
        var batch = Batch.Match(candidate);
        if (!batch.Success)
        {
            batch = MarkedBatch.Match(clean);
            // Season tokens are blanked without shifting offsets. In "Season 2 - 01"
            // the right-hand number is also the standalone episode, unlike "Seasons 1-3".
            if (batch.Success && episode.Success && !batch.Groups["plural"].Success &&
                batch.Groups["separator"].Value == " - " && batch.Groups["last"].Length == 2 &&
                batch.Groups["last"].Index == episode.Groups["n"].Index)
                batch = batch.NextMatch();
        }
        var multiple = range.Success || joined.Success || explicitEpisodes.Count > 1;
        var number = 1d;
        var titleText = candidate;
        if (multiple)
        {
            reason = "可能包含多集";
            int start = range.Success ? range.Index : joined.Success ? joined.Index : episode.Index;
            titleText = candidate[..start];
        }
        else if (batch.Success)
        {
            reason = "可能是合集";
            if (batch.Index <= candidate.Length) titleText = candidate[..batch.Index];
        }
        else if (episode.Success && (explicitEpisodes.Count > 0 || !Year.IsMatch(episode.Groups["n"].Value)) &&
            !(kind == "正片" && explicitEpisodes.Count == 0 && season < 1 && ASCII.IsMatch(episode.Groups["n"].Value) &&
                episode.Groups["n"].Value[0] != '0' && episode.Index > 0 && candidate[episode.Index] == ' ' &&
                !candidate[..episode.Index].TrimEnd().EndsWith('-') && parentTitle is null))
        {
            titleText = candidate[..episode.Index];
            if (!TryNumber(episode.Groups["n"].Value, out number))
            {
                number = 1;
                if (reason.Length == 0) reason = "编号不规范";
            }
            if (subpart.Success && reason.Length == 0) reason = "集数含分段标记";
        }
        else if (kind == "正片" && reason.Length == 0)
        {
            reason = subpart.Success ? "集数含分段标记" : "未能确定集数";
        }

        if (kindToken.Success && kind == "剧场版" && titleText.Length > kindToken.Index + kindToken.Length)
            titleText = titleText[..kindToken.Index].TrimEnd(Ends) + " " +
                titleText[(kindToken.Index + kindToken.Length)..].TrimStart(Ends);
        var titleResult = Pretty(TrimMetadata(titleText));
        if (!episode.Success && ASCII.IsMatch(titleResult) && parentTitle is not null) titleResult = parentTitle;
        if (!HasTitle(titleResult)) titleResult = parentTitle ?? "";
        if (titleResult.Length == 0)
        {
            if (reason.Length == 0) reason = "未能确定番剧名";
            titleResult = Pretty(clean);
        }
        if (titleResult.Length == 0) titleResult = raw.Trim();
        if (titleResult.Length == 0) titleResult = "未命名";
        // A specials folder may contain several kinds of extras. Without a kind
        // token, S00 is evidence against the ordinary season-one fallback.
        if (zeroSeason && kind == "正片")
            return new(titleResult, 0, number, kind, resolution, "第 0 季，请确认季度和视频类型");
        return new(titleResult, Math.Max(1, season), number, kind, resolution, reason);
    }
}
