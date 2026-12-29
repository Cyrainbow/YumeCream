using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using static AnimeDesk.SubtitleLanguage;

namespace AnimeDesk;

internal static class SubtitleFiles
{
    const string Boundary=@"(?:^|[\s._\[\(\-])";
    const string EpisodeNumber=@"(?<number>[0-9]{1,4}(?:\.[0-9]{1,3})?)(?:v[0-9]+)?(?=$|[\s._\[\]\(\)\-]|[集话話])";
    static readonly Regex ExplicitEpisode = new(
        @"(?:"+Boundary+@"(?:s(?<season>[0-9]{1,3})[\s._-]*e[\s._-]*|e(?:p(?:isode)?)?[\s._-]*)|第\s*(?:(?<season>[0-9]{1,3})\s*季\s*第\s*)?)"+EpisodeNumber);
    static readonly Regex BareEpisode = new(Boundary+EpisodeNumber);
    static readonly Regex Extras = new(@"(?:^|[\W_])(?:ova|oad|ona|sp|specials?|pv|op|ed|ncop|nced|cm|trailer|preview|menu|extras?|bonus|tokuten|mmr)(?![a-z])"
        +@"|剧场版|劇場版|电影版|電影版|[总總総]集[篇编編]|特典|特[别別][篇编編]|番外|预告|預告|片[头頭尾]|第[一二三四五六七八九十百〇零]+[集季话話]");
    // Ambiguous words like "Film" can also be a title or release group.
    static readonly Regex EditionSuffix = new(@"(?:^|[\W_])(?:movie|film|recap|compilation)(?![a-z])|剧场|劇場|电影|電影");
    static readonly Regex Range = new(@"(?:^|[\s\[\(._])(?:s\d+e|ep?)?\d{1,4}\s*[-~+&]\s*(?:ep?)?\d{1,4}(?=$|[\s\]\)._])");
    static readonly Regex Descriptor = new(@"^(?:字幕|双语|雙語|中日文|集|话|話|内挂|外挂|外掛|内嵌|特效|"
        +@"ass|ssa|srt|forced|signs|songs|sdh|cc|default|commentary|"
        +@"[0-9]{3,4}[pi]|[0-9]{3,4}x[0-9]{3,4}|[0-9]{1,2}bits?|[hx]26[45]|hevc|avc|av1|hi10p|"
        +@"[1-9]?(?:aac|flac|opus|ac3|eac3|dts|truehd)(?:x[1-9])?|ma|"
        +@"web|dl|webrip|bdrip|bd|blu|ray|bluray|hdr10|hdr|sdr|remux|v[0-9]+|[a-f0-9]{8})$");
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
        if(!"._-[ (+{".Contains(suffix[0])||Extras.IsMatch(suffix)||EditionSuffix.IsMatch(suffix))return false;
        if(DescriptorsOnly(suffix))return true;
        // Accept a release group's unrecognised suffix only on an exact stem.
        // Never allow a following number, extra, range or episode to be swallowed.
        if(suffix[0] is not ('.' or '[' or '('))return false;
        var unknown=Tokens(suffix).Where(t=>!IsTag(t)&&!Descriptor.IsMatch(t)).ToArray();
        return unknown.Length==1 && unknown[0].Length<=24 && unknown[0].All(char.IsLetter);
    }

    static Episode? Identify(string stem)
    {
        if(Extras.IsMatch(stem)||Range.IsMatch(stem))return null;
        stem=stem.Replace("h.264","h264").Replace("h.265","h265");
        var hit=ExplicitEpisode.Matches(stem).LastOrDefault() ?? BareEpisode.Matches(stem).LastOrDefault();
        if(hit==null || !DescriptorsOnly(stem[(hit.Index+hit.Length)..]))return null;
        var title=stem[..hit.Index].Trim(' ','.','_','-');
        // [Group] Title [01] and [Group][Title][01] both carry a title.
        // A lone [Title] is part of the series identity and must be retained.
        title=Regex.Replace(title,@"^\[[^\]]+\][\s._\-]*(?=[^\s._\-])","");
        var key=string.Concat(title.Where(char.IsLetterOrDigit));
        return new(decimal.Parse(hit.Groups["number"].Value,CultureInfo.InvariantCulture),
            hit.Groups["season"].Success?int.Parse(hit.Groups["season"].Value,CultureInfo.InvariantCulture):null,key);
    }

    static bool UniqueTarget(string path,Episode episode,CancellationToken cancel)
    {
        try{
            foreach(var sibling in Directory.EnumerateFiles(Path.GetDirectoryName(path)!)){
                if(cancel.IsCancellationRequested)return false;
                if(!VideoExtensions.Contains(Path.GetExtension(sibling))||sibling.Equals(path,StringComparison.OrdinalIgnoreCase))continue;
                if(Identify(Stem(sibling)) is Episode other && other.Number==episode.Number &&
                    (other.Season==episode.Season||episode.Season==null||other.Season==null))return false;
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
                    if(sub.Title=="" && !(unique??=UniqueTarget(path,target,cancel)))continue;
                    score=sub.Title==""?1:2;
                }else continue;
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
