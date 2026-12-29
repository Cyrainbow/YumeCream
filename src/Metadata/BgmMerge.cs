using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace AnimeDesk;

internal static class BgmMerge
{
    private static string Fold(string text) =>
        string.Concat(MediaNames.NormalizeText(text,NormalizationForm.FormKC).Where(char.IsLetterOrDigit)).ToUpperInvariant();
    private static string SeasonNo(int n)=>n is >=1 and <=10 ? "一二三四五六七八九十"[n-1].ToString():n.ToString();

    // Explicit search accepts real titles such as "Fate/stay night", but never
    // a pasted Windows path, UNC path, URL or a local media/subtitle filename.
    internal static bool LocalReference(string value)
    {
        var t=value.Trim().Trim('"','\'').Trim();
        return t.IndexOfAny(['\\','\r','\n','\0'])>=0 || t.StartsWith('/') || t.Contains("://") ||
            Regex.IsMatch(t,@"(?i)[^\s@]+@[^\s@]+\.[^\s@]+|^(?:www\.|file:|[a-z]:)|(?:^|\s)(?:\.{1,2}|[a-z]:)/") ||
            Regex.IsMatch(t,@"(?i)\.(?:zip|rar|7z|torrent|nfo|txt|png|jpe?g|webp|flac|mp3|mka|m4a|aac|wav|ass|ssa|srt|vtt|lrc|sup|idx|sub|mkv|mp4|avi|mov|wmv|json|sqlite3?|db|pdf|xlsx?|docx?|csv)(?=$|[\s(\[])") ||
            MediaNames.IsVideo(t);
    }

    public static string Query(Season s)
    {
        if(s.IsReviewOwner)return "";
        string title = s.SeasonDecision is {Grouped:true,Series.Length:>0} grouped ? grouped.Series :
            string.IsNullOrWhiteSpace(s.Series) ? s.Name : s.Series;
        return SafeTitle(title);
    }

    internal static string SafeTitle(string title)
    {
        title=title.Normalize(NormalizationForm.FormKC);
        if(title.Length>128 || title.IndexOfAny(['/',':'])>=0 || LocalReference(title) ||
           Regex.IsMatch(title,@"(?i)(?:\[.*\]|[0-9]{3,4}p\b|(?:^|\W)S\d{1,2}E\d+)")) return "";
        return title.Trim();
    }

    // A real video can be a bonus even if the scanner kept it for playback.
    // Inspect the stored kind, never a word in an anime title. Some old menu
    // files were catalogued as regular episodes, so also inspect their paths.
    static bool ContentFile(MediaFile file) =>
        string.IsNullOrEmpty(file.Path) || !MediaNames.IsNonEpisodeAsset(file.Path);

    static bool Supplement(Episode episode) => episode.Kind is
        "附加" or "NCOP" or "NCED" or "特典" or "MMR" or "OVA NCOP" or "OVA NCED" or "菜单" or "OVA 菜单" or "CD";

    // Keep explicit associations (including OVA) and entries without local
    // episodes. A later manual match may turn an excluded entry into a target.
    public static bool BatchEligible(Season season) => !season.IsReviewOwner && (
        season.BangumiId>0 || season.Episodes.Count==0 ||
        season.Episodes.Any(ep=>!Supplement(ep) && (ep.Files.Count==0 || ep.Files.Any(ContentFile))));

    public static bool MainFile(MediaFile file) => !file.Pending && ContentFile(file);

    public static bool MainEpisode(Episode ep) => ep.Kind=="正片" &&
        (ep.Files.Count==0 || ep.Files.Any(MainFile));

    // Do not send filenames left over from an ambiguous import. Non-series
    // extras also require the user's choice before a specific title is known.
    public static string BatchQuery(Season season)
    {
        if(season.Number<=0 || (season.Episodes.Count>0 && !season.Episodes.Any(MainEpisode)))return "";
        string title=Query(season);
        string key=Fold(title);
        return key.Length<2 || key.All(char.IsDigit) ? "" : title;
    }

    public static Season Wish(BangumiSnapshot item)
    {
        var s=new Season {Series=item.Name,Status="想看",Manual=true};
        // A bare number can be part of a title. Strip only an explicit season suffix.
        var match=Regex.Match(item.Name,@"(?i)(?:第\s*[一二三四五六七八九十\d]{1,3}\s*[季期]|\b\d+(?:st|nd|rd|th)\s*season|\bseason\s*\d+)\s*$");
        if(match.Success && item.Name[..match.Index].Trim().Length>0)
        {
            try{s.Number=MediaNames.Parse(match.Value+".mkv").Season;}
            catch(RegexMatchTimeoutException){return s;}
            s.Series=item.Name[..match.Index].Trim();
        }
        return s;
    }

    // Never select a fuzzy result merely because it is first in the search.
    public static int Exact(Season season, IEnumerable<BangumiSnapshot> results)
    {
        var ids=ExactIds(season,BatchQuery(season),results);
        return ids.Length==1?ids[0]:0;
    }

    // Keep a tie distinct from no result: another query must never break it.
    internal static int[] ExactIds(Season season,string title,IEnumerable<BangumiSnapshot> results)
    {
        string key=Fold(title);
        if(key=="")return [];
        var names = season.SeasonDecision is {Grouped:true} ? new[]{key} :
            season.Number<=1?new[]{key,key+"第一季",key+"第1季"}:
            [key+"第"+SeasonNo(season.Number)+"季",key+"第"+season.Number+"季",key+"SEASON"+season.Number,key+"S"+season.Number];
        bool Conflicts(string name)
        {
            var m=Regex.Match(name.Normalize(NormalizationForm.FormKC),
                @"(?i)(?:第\s*([一二三四五六七八九十\d]{1,3})\s*[季期]|\b(\d+)(?:st|nd|rd|th)\s*season|(?:season\s*|\bS)(\d+))\s*$");
            if(!m.Success)return false;
            var number=m.Groups.Cast<Group>().Skip(1).First(g=>g.Success).Value;
            return int.TryParse(number,out int n)?n!=season.Number:number!=SeasonNo(season.Number);
        }
        return results.Where(x=>x.Id>0 && (season.Year==0 || x.Year==season.Year))
            .Where(x=>!Conflicts(x.Name) && !Conflicts(x.Original))
            .Where(x=>x.Aliases.Append(x.Name).Append(x.Original).Any(v=>names.Contains(Fold(v))))
            .Where(x=>x.Total<=0 || season.Episodes.All(ep=>ep.Number<=x.Total || !MainEpisode(ep)))
            .Select(x=>x.Id).Distinct().Take(2).ToArray();
    }

    public static bool Missing(Season s,string root) =>
        s.BangumiId<=0 || s.Metadata.Id!=s.BangumiId || s.Metadata.Incomplete ||
        (s.Metadata.Cover.Length>0 && !s.Locked.Contains(nameof(s.Cover)) &&
         (string.IsNullOrEmpty(s.Cover) || (!Path.IsPathRooted(s.Cover) && !File.Exists(Path.Combine(root,s.Cover)))));

    public static int Aired(Season s) => s.Metadata.Chapters.Count(e => Past(e.Date));
    public static bool Past(string date) => DateOnly.TryParseExact(date, "yyyy-MM-dd", out var day)
        && day<DateOnly.FromDateTime(DateTime.Now);

    public static BgmChapter? Chapter(Season s,Episode ep) =>
        s.Metadata.Chapters.FirstOrDefault(c=>c.Episode==ep.Number) ?? s.Metadata.Chapters.FirstOrDefault(c=>c.Sort==ep.Number);

    public static void ApplyEpisodeTitles(Season s,bool switching=false)
    {
        if(s.Metadata.Chapters.Count==0&&!switching)return;
        foreach(var ep in s.Episodes.Where(MainEpisode))
        {
            var found=Chapter(s,ep);
            if ((ep.Name==""||ep.Name==ep.OnlineName) && (found!=null||switching))
                ep.Name=ep.OnlineName=found?.Name??"";
        }
    }

    public static void Apply(Season s, BangumiSnapshot incoming, string root, bool refresh)
    {
        if(s.IsReviewOwner)throw new InvalidOperationException("请先确认视频归属，再匹配番剧资料。");
        var old=s.Metadata;
        bool same = old.Id==incoming.Id;
        bool switching = s.BangumiId!=0 && s.BangumiId!=incoming.Id;
        var data=incoming;
        if(same)
        {
            if (data.Chapters.Count==0 || (data.Incomplete && old.Chapters.Count>data.Chapters.Count)) data.Chapters=old.Chapters;
            if (data.Cast.Count==0) data.Cast=old.Cast;
            if (data.Related.Count==0) data.Related=old.Related;
            if (data.Cover.Length==0) data.Cover=old.Cover;
            if (data.Summary.Length==0) data.Summary=old.Summary;
            if (data.Total==0) data.Total=old.Total;
            if (data.Genres.Count==0) data.Genres=old.Genres;
            if (data.Score==0) data.Score=old.Score;
            if (data.Original.Length==0) data.Original=old.Original;
            if (data.Aliases.Count==0) data.Aliases=old.Aliases;
            if (data.Incomplete && data.Votes==0) data.Votes=old.Votes;
            if (data.Incomplete && data.Rank==0) data.Rank=old.Rank;
            if (data.End.Length==0) data.End=old.End;
            if (data.Studio.Length==0) data.Studio=old.Studio;
            if (data.Staff.Length==0) data.Staff=old.Staff;
            if (data.Director.Length==0) data.Director=old.Director;
            if (data.OriginalWork.Length==0) data.OriginalWork=old.OriginalWork;
            if (data.Date.Length==0) data.Date=old.Date;
            if (data.Platform.Length==0) data.Platform=old.Platform;
            if (data.Weekday.Length==0) data.Weekday=old.Weekday;
        }
        s.Metadata=data;
        s.NeedsMatch=false;
        s.BangumiId=data.Id;
        bool Can(string field, bool empty)=>!s.Locked.Contains(field)&&(empty||refresh||switching);
        if (Can(nameof(s.Name),s.Name==""||s.Name==s.Series||s.Name==s.SeasonDecision?.Series)&&data.Name.Length>0) s.Name=data.Name;
        if (s.Series.Length==0) s.Series=data.Name;
        if (Can(nameof(s.Summary),s.Summary=="")&&(data.Summary!=""||switching)) s.Summary=data.Summary;
        if (Can(nameof(s.Score),s.Score==0)&&(data.Score>0||switching)) s.Score=data.Score;
        if (Can(nameof(s.Year),s.Year==0)&&(data.Year>0||switching)) s.Year=data.Year;
        if (Can(nameof(s.Total),s.Total==0)&&(data.Total>0||switching)) s.Total=data.Total;
        if (Can(nameof(s.Finished),!s.Finished)&&(data.Finished||switching)) s.Finished=data.Finished;
        if (Can(nameof(s.Genres),s.Genres.Count==0)&&(data.Genres.Count>0||switching)) s.Genres=[..data.Genres];
        if (!s.Locked.Contains(nameof(s.Aliases)))
            s.Aliases=s.Aliases.Except(switching?old.Aliases:[]).Concat(data.Aliases).Distinct().ToList();
        bool ownCover=s.Cover.Length>0&&!s.Cover.Replace('\\','/').StartsWith("cache/",StringComparison.OrdinalIgnoreCase);
        if (!ownCover && Can(nameof(s.Cover),!File.Exists(Path.Combine(root,s.Cover)) || (same && old.FetchedUtc==default)))
        {
            if (data.CachedImage!="" && File.Exists(Path.Combine(root,data.CachedImage))) s.Cover=data.CachedImage;
            else if (switching) s.Cover="";
        }
        ApplyEpisodeTitles(s,switching);
    }
}
