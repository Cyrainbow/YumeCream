using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using static AnimeDesk.SubtitleLanguage;

namespace AnimeDesk;

internal static class SubtitleFiles
{
    const string Boundary=@"(?:^|[\s._\[\(\-])";
    const string EpisodeNumber=@"(?<number>[0-9]{1,4}(?:\.[0-9]{1,3})?)(?:v[0-9]+)?(?=$|[\s._\[\]\(\)\-]|[集话話])";
    const string EpisodeWord=@"e(?:p(?:isode)?)?[\s._-]*";
    static readonly Regex ExplicitEpisode = new(@"(?:"+Boundary+EpisodeWord+@"|第\s*)"+EpisodeNumber);
    static readonly Regex AfterSeason = new(@"\G[\])]?[\s._-]*(?:[\[(]\s*)?(?:"+EpisodeWord+@"|第\s*)?"+EpisodeNumber);
    static readonly Regex BareEpisode = new(Boundary+EpisodeNumber);
    static readonly Regex Extras = new(@"(?:^|[\W_])(?:ova|oad|ona|sp|specials?|pv|op|ed|ncop|nced|cm|trailer|preview|menu|extras?|bonus|tokuten|mmr)(?![a-z])"
        +@"|剧场版|劇場版|电影版|電影版|[总總総]集[篇编編]|特典|特[别別][篇编編]|番外|预告|預告|片[头頭尾]");
    // Ambiguous words like "Film" can also be a title or release group.
    static readonly Regex EditionSuffix = new(@"(?:^|[\W_])(?:movie|film|recap|compilation)(?![a-z])|剧场|劇場|电影|電影");
    const string HanNumber=@"[一二三四五六七八九十百〇零两兩]+";
    static readonly Regex UnparsedNumber = new(@"第\s*"+HanNumber+@"\s*[集季话話]");
    static readonly Regex SeasonMarker = new(@"(?<![a-z0-9])(?:s|season[\s._-]*)(?<season>[0-9]{1,3})(?=e[\s._-]*[0-9]|[^a-z0-9]|$)"
        +@"|第\s*(?<season>[0-9]{1,3}|"+HanNumber+@")\s*季");
    static readonly Regex Range = new(@"(?:^|[\s\[\(._])(?:s\d+e|ep?)?(?<first>\d{1,4})\s*[-~+&]\s*(?:ep?)?(?<last>\d{1,4})(?=$|[\s\]\)._])");
    static readonly Regex Descriptor = new(@"^(?:字幕|双语|雙語|中日文|集|话|話|内挂|外挂|外掛|内嵌|特效|"
        +@"ass|ssa|srt|forced|signs|songs|sdh|cc|default|commentary|"
        +@"[0-9]{3,4}[pi]|[0-9]{3,4}x[0-9]{3,4}|[0-9]{1,2}bits?|[hx]26[45]|hevc|avc|av1|hi10p|"
        +@"[1-9]?(?:aac|flac|opus|ac3|eac3|dts|truehd)(?:x[1-9])?|ma|"
        +@"web|dl|webrip|baha|bahamut|bdrip|bd|blu|ray|bluray|hdr10|hdr|sdr|remux|v[0-9]+|[a-f0-9]{8})$");
    static readonly HashSet<string> VideoExtensions=new(StringComparer.OrdinalIgnoreCase){
        ".mkv",".mp4",".m4v",".avi",".ts",".m2ts",".mts",".webm",".mpg",".mpeg",".mov",
        ".wmv",".flv",".ogm",".m2v",".vob",".rmvb",".3gp",".mxf"
    };
    static readonly HashSet<string> SubFolders=new(StringComparer.OrdinalIgnoreCase){
        "sub","subs","subtitle","subtitles","字幕","字幕文件","外挂字幕","外掛字幕","字幕组","字幕組"
    };
    readonly record struct Episode(decimal Number,int? Season,string Title);

    internal static bool IsSub(string path)=>Path.GetExtension(path).ToLowerInvariant() is ".ass" or ".ssa" or ".srt";
    static string Stem(string path)=>Normalize(Path.GetFileNameWithoutExtension(path));
    static bool DescriptorsOnly(string text)=>Tokens(text).All(t=>IsTag(t)||Descriptor.IsMatch(t));
    static bool MatchingSuffix(string suffix)
    {
        if(suffix.Length==0)return true;
        if(!"._-[ (+{".Contains(suffix[0])||Extras.IsMatch(suffix)||EditionSuffix.IsMatch(suffix)||UnparsedNumber.IsMatch(suffix))return false;
        if(DescriptorsOnly(suffix))return true;
        // Accept a release group's unrecognised suffix only on an exact stem.
        // Never allow a following number, extra, range or episode to be swallowed.
        if(suffix[0] is not ('.' or '[' or '('))return false;
        var unknown=Tokens(suffix).Where(t=>!IsTag(t)&&!Descriptor.IsMatch(t)).ToArray();
        return unknown.Length==1 && unknown[0].Length<=24 && unknown[0].All(char.IsLetter);
    }

    // Keep the decimal in a real episode, but not the channel suffix of DDP5.1.
    static readonly Regex CodecNumbers = new(@"(?<![a-z0-9])(?:[hx]\.26[45]|[0-9]{1,2}[\s._-]*bits?|v[0-9]+\.[0-9]+"
        +@"|(?:ddp?|dd\+|dts|e?ac3|aac|flac|ma)[\s._-]*[257]\.[01](?:ch)?)(?![a-z0-9])");
    static readonly Regex ReleaseNumbers = new(@"(?<![a-z0-9])(?:19[0-9]{2}|20[0-9]{2}|2160|1080|720|480)(?![a-z0-9])");
    static MatchCollection EpisodeHits(string stem)
    {
        var hits=ExplicitEpisode.Matches(stem);
        return hits.Count!=0?hits:BareEpisode.Matches(stem);
    }
    static decimal Number(Match hit)=>decimal.Parse(hit.Groups["number"].Value,CultureInfo.InvariantCulture);

    static int? SeasonNumber(Match marker)
    {
        var value=marker.Groups["season"].Value;
        if(int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int season))return season;
        // Accept ordinary Chinese ordinals up to ninety-nine, never guess a malformed label.
        const string digits="一二三四五六七八九";
        var parts=value.Split('十');
        if(parts.Any(p=>p.Length>1||p.Length==1&&!digits.Contains(p[0])))return null;
        return parts switch{
            [var one]=>digits.IndexOf(one[0])+1,
            [var ten,var unit]=>(ten==""?1:digits.IndexOf(ten[0])+1)*10+(unit==""?0:digits.IndexOf(unit[0])+1),
            _=>null
        };
    }

    static Episode? Identify(string stem)
    {
        if(Extras.IsMatch(stem))return null;
        stem=CodecNumbers.Replace(stem," ");
        var marker=SeasonMarker.Match(stem);
        Match? hit;
        int? season=null;
        if(marker.Success){
            // Read the episode immediately after the only season marker. A
            // second number after it cannot be a language or release tag.
            season=SeasonNumber(marker);
            if(season==null||marker.NextMatch().Success)return null;
            var prefix=stem[..marker.Index];
            if(Range.IsMatch(prefix)||ExplicitEpisode.IsMatch(prefix)||UnparsedNumber.IsMatch(prefix))return null;
            hit=AfterSeason.Match(stem,marker.Index+marker.Length);
        }else{
            if(UnparsedNumber.IsMatch(stem)||Range.IsMatch(stem))return null;
            hit=EpisodeHits(stem).LastOrDefault();
        }
        if(hit is not {Success:true} || !DescriptorsOnly(stem[(hit.Index+hit.Length)..]))return null;
        var title=stem[..(marker.Success?marker.Index:hit.Index)].Trim(' ','.','_','-');
        // [Group] Title [01] and [Group][Title][01] both carry a title.
        // A bracket before a season token is not another title. Strip a
        // leading group only when an actual title character remains.
        title=Regex.Replace(title,@"^\[[^\]]+\](?=.*[\p{L}\p{Nd}])","");
        var key=string.Concat(title.Where(char.IsLetterOrDigit));
        return new(Number(hit),season,key);
    }

    // Weaker evidence can veto a number-only match, never establish one. In
    // particular a release tag we don't recognise cannot rule out a sibling.
    static bool CouldShareNumber(string stem,Episode target)
    {
        if(Extras.IsMatch(stem))return false;
        var marker=SeasonMarker.Match(stem);
        if(marker.Success){
            if(marker.NextMatch().Success)return true;
            if(target.Season is int season && SeasonNumber(marker) is int other && season!=other)return false;
            // Don't read "Season 2 - 01" as a range starting with episode 2.
            stem=stem[..marker.Index]+" "+stem[(marker.Index+marker.Length)..];
        }
        if(UnparsedNumber.IsMatch(stem))return true;
        stem=ReleaseNumbers.Replace(CodecNumbers.Replace(stem," ")," ");
        var ranges=Range.Matches(stem);
        foreach(Match range in ranges){
            if(!int.TryParse(range.Groups["first"].Value,out int first) ||
               !int.TryParse(range.Groups["last"].Value,out int last))return true;
            if(target.Number>=Math.Min(first,last) && target.Number<=Math.Max(first,last))return true;
        }
        var hits=EpisodeHits(stem);
        return (hits.Count==0 && ranges.Count==0) || hits.Any(hit=>Number(hit)==target.Number);
    }

    static bool UniqueTarget(string path,Episode episode,CancellationToken cancel)
    {
        try{
            foreach(var sibling in Directory.EnumerateFiles(Path.GetDirectoryName(path)!)){
                if(cancel.IsCancellationRequested)return false;
                if(!VideoExtensions.Contains(Path.GetExtension(sibling))||sibling.Equals(path,StringComparison.OrdinalIgnoreCase))continue;
                if(CouldShareNumber(Stem(sibling),episode))return false;
            }
            return true;
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException){return false;}
    }

    static IEnumerable<string> Children(string dir,Func<string,bool> include,CancellationToken cancel)
    {
        try{
            var options=new EnumerationOptions{AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=true};
            return Directory.EnumerateDirectories(dir,"*",options)
                .TakeWhile(_=>!cancel.IsCancellationRequested).Where(f=>include(Path.GetFileName(f))).Take(24).ToArray();
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException){return [];}
    }
    static IEnumerable<string> Folders(string dir,CancellationToken cancel)
    {
        yield return dir;
        foreach(var sub in Children(dir,SubFolders.Contains,cancel)){
            yield return sub;
            foreach(var language in Children(sub,IsLanguageFolder,cancel))yield return language;
        }
    }

    internal static IEnumerable<string> For(string path,CancellationToken cancel)
    {
        if(cancel.IsCancellationRequested||Path.GetDirectoryName(path) is not {Length:>0} dir)yield break;
        var video=Stem(path);
        var episode=Identify(video);
        bool? unique=null;
        var ranked=new List<(string file,int score,string label)>();
        foreach(string folder in Folders(dir,cancel)){
            if(cancel.IsCancellationRequested)yield break;
            string[] files;
            try{
                files=Directory.EnumerateFiles(folder).TakeWhile(_=>!cancel.IsCancellationRequested)
                    .Where(IsSub).Take(3000).ToArray();
            }catch(Exception e)when(e is IOException or UnauthorizedAccessException){continue;}
            foreach(var file in files){
                if(cancel.IsCancellationRequested)yield break;
                var name=Stem(file);
                int score;
                if(name.StartsWith(video,StringComparison.Ordinal) && MatchingSuffix(name[video.Length..]))score=3;
                else if(episode is Episode target && Identify(name) is Episode sub &&
                        sub.Number==target.Number && sub.Season==target.Season &&
                        (sub.Title=="" || sub.Title==target.Title)){
                    score=sub.Title==""?1:2;
                }else continue;
                if(episode is Episode numbered && (score==1||numbered.Title=="") &&
                    !(unique??=UniqueTarget(path,numbered,cancel)))continue;
                ranked.Add((file,score,FileLabel(file)));
            }
        }
        // Resolve ambiguity within a language before applying the player's track cap.
        var winners=ranked.GroupBy(x=>x.label).SelectMany(group=>{
            int best=group.Max(x=>x.score);
            var tied=group.Where(x=>x.score==best).ToArray();
            return best==3||tied.Length==1?tied:[];
        });
        foreach(var item in winners.OrderBy(x=>IsPartial(Path.GetFileName(x.file)))
            .ThenBy(x=>Rank(x.label)).ThenByDescending(x=>x.score).ThenBy(x=>x.file,StringComparer.OrdinalIgnoreCase)){
            if(cancel.IsCancellationRequested)yield break;
            yield return item.file;
        }
    }
}
