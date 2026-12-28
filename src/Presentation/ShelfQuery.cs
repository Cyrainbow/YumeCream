using System.Globalization;

namespace AnimeDesk;

// Shared read-only projections over the currently attached files. A missing
// or unconfirmed cut can be shown in a filter but cannot supply a resume date.
internal static class SeasonQuery
{
    internal static string Series(Season s)=>string.IsNullOrWhiteSpace(s.Series)?s.Name:s.Series;
    internal static IEnumerable<MediaFile> Files(Season s)=>s.Episodes.SelectMany(e=>e.Files);
    internal static int CountLocal(Season s)=>s.Episodes.Count(e=>e.Kind=="正片"&&PlaybackSelection.Confirmed(e)!=null);
    static bool Playable(MediaFile file)=>!file.Pending&&file.Problem=="";

    internal static int ExpectedEpisodes(Season s,Func<Season,int>? aired)=>
        s.Finished&&s.Total>0?s.Total:aired?.Invoke(s)??0;

    // CountLocal includes fractional episodes. Only distinct playable numbers
    // in the expected regular run can fill its gaps.
    internal static HashSet<int> CoveredNumbers(Season s,int expected)
    {
        var covered=new HashSet<int>();
        foreach(var episode in s.Episodes){
            var n=episode.Number;
            if(episode.Kind=="正片"&&n>=1&&n<=expected&&double.IsInteger(n)&&episode.Files.Exists(Playable))
                covered.Add((int)n);
        }
        return covered;
    }

    internal static bool Available(Season s)
    {
        foreach(var episode in s.Episodes)foreach(var file in episode.Files)if(Playable(file))return true;
        return false;
    }

    internal static DateTime Latest(Season s)
    {
        var latest=DateTime.MinValue;
        foreach(var episode in s.Episodes)foreach(var file in episode.Files)
            if(Playable(file)&&file.UpdatedUtc>latest)latest=file.UpdatedUtc;
        return latest;
    }

    internal static int PendingCount(IEnumerable<Season> seasons)
    {
        int pending=0;
        foreach(var s in seasons)foreach(var episode in s.Episodes)foreach(var f in episode.Files)
            if(f.Pending)pending++;
        return pending;
    }

    internal static IEnumerable<Season> Recent(IEnumerable<Season> seasons)=>seasons
        .Select(s=>(Season:s,Stamp:Latest(s))).Where(x=>x.Stamp>DateTime.MinValue)
        .OrderByDescending(x=>x.Stamp).Select(x=>x.Season);

    internal static IEnumerable<Season> QuickFind(IEnumerable<Season> seasons,string text)
    {
        var key=text.Trim();
        return (key==""?Recent(seasons):seasons.Where(LibraryScanner.Matcher(key))).Take(7);
    }
}

// Scope is transient. Only the heart view masks a saved favorite filter.
// Aired reads the already-cached chapter dates, never a network client.
internal sealed class ShelfQuery(bool favorites,string collection,Func<Season,int> aired)
{
    internal static IReadOnlyList<string> Statuses {get;}=Array.AsReadOnly<string>(["未标记","想看","在看","看完","搁置","弃番"]);

    // Keep the stored dictionary untouched when opening a view. Validate each
    // entry independently and parse the persisted decimal point once per query.
    readonly record struct Criterion(string Key,string Value,double Minimum);
    static IEnumerable<Criterion> Valid(Dictionary<string,string> filters)
    {
        foreach(var (key,value) in filters){
            if(string.IsNullOrWhiteSpace(value)||value=="不限")continue;
            if(key=="年份"){
                if(int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int year)&&year is >=1 and <=9999)
                    yield return new(key,year.ToString(CultureInfo.InvariantCulture),0);
                continue;
            }
            double minimum=0;
            bool valid=key switch{
                "个人评分" or "公共评分"=>double.TryParse(value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out minimum)&&
                    double.IsFinite(minimum)&&minimum is >=0 and <=10,
                "状态"=>Statuses.Contains(value),
                "收藏"=>value is "已收藏" or "未收藏",
                "完结"=>value is "已完结" or "未确认完结",
                "本地视频"=>value is "可播放" or "无可用文件" or "缺集" or "待确认",
                "类型" or "标签" or "清晰度"=>true,
                _=>false
            };
            if(valid)yield return new(key,value,minimum);
        }
    }
    Criterion[] Compile(Dictionary<string,string> filters)=>
        filters.Count==0?[]:Valid(filters).Where(f=>Active(f.Key)).ToArray();
    internal int ActiveCount(Dictionary<string,string> filters)=>Valid(filters).Count(f=>Active(f.Key));
    internal static Dictionary<string,string> Draft(Dictionary<string,string> filters)=>
        Valid(filters).ToDictionary(f=>f.Key,f=>f.Value,filters.Comparer);

    internal bool HeartsOnly=>favorites&&collection=="";
    internal bool Active(string key)=>key!="收藏"||!HeartsOnly;
    internal Dictionary<string,string> Cleared(Dictionary<string,string> filters)=>
        filters.Where(f=>!Active(f.Key)).ToDictionary(f=>f.Key,f=>f.Value,filters.Comparer);

    internal static IEnumerable<string> Collections(IEnumerable<Season> seasons)=>seasons.SelectMany(s=>s.Collections).Distinct();

    // Options always describe the whole library, including entries currently
    // hidden by another filter. Keep the dialog order stable on both shelves.
    internal IEnumerable<(string Key,IEnumerable<string> Values)> FilterOptions(
        IReadOnlyList<Season> seasons,IEnumerable<string> statuses)
    {
        yield return ("状态",statuses);
        yield return ("年份",seasons.Where(s=>s.Year>0).Select(s=>s.Year).Distinct().OrderDescending().Select(y=>y.ToString(CultureInfo.InvariantCulture)));
        yield return ("类型",seasons.SelectMany(s=>s.Genres));
        yield return ("标签",seasons.SelectMany(s=>s.Tags));
        yield return ("个人评分",["6","7","8","9","10"]);
        yield return ("公共评分",["6","7","7.5","8","8.5","9"]);
        if(!HeartsOnly)yield return ("收藏",["已收藏","未收藏"]);
        yield return ("完结",["已完结","未确认完结"]);
        yield return ("本地视频",["可播放","无可用文件","缺集","待确认"]);
        yield return ("清晰度",seasons.SelectMany(SeasonQuery.Files).Select(f=>f.Resolution));
    }

    internal List<Season> Select(IEnumerable<Season> seasons,string text,Settings settings)
    {
        var matches=LibraryScanner.Matcher(text.Trim());
        var filters=Compile(settings.Filters);
        var items=seasons.Where(s=>(!favorites||(HeartsOnly?s.Favorite:s.Collections.Contains(collection)))&&
            matches(s)&&Pass(s,filters));
        items=settings.Sort switch{
            "名称"=>items.OrderBy(s=>s.Name),
            "最近观看"=>items.OrderByDescending(SeasonQuery.Latest),
            "个人评分"=>items.OrderByDescending(s=>s.Rating),
            "Bangumi 评分"=>items.OrderByDescending(s=>s.Score),
            "上映年份"=>items.OrderByDescending(s=>s.Year),
            _=>items.OrderByDescending(s=>s.AddedUtc)};
        return (settings.Group?GroupSeries(items):items).ToList();
    }

    // The representative may change, but retain the first matching season's
    // place in the sorted list. Grouping before filtering would hide favorites.
    static IEnumerable<Season> GroupSeries(IEnumerable<Season> items)
    {
        var order=new Dictionary<string,Season>(StringComparer.Ordinal);
        foreach(var season in items){
            var key=SeasonQuery.Series(season);
            if(!order.TryGetValue(key,out var earlier)){order.Add(key,season);continue;}
            var playable=SeasonQuery.Available(season);var prior=SeasonQuery.Available(earlier);
            if(playable!=prior){if(playable)order[key]=season;continue;}
            var a=SeasonQuery.Latest(season);var b=SeasonQuery.Latest(earlier);
            if(a>b||a==b&&season.Number<earlier.Number)order[key]=season;
        }
        return order.Values;
    }

    internal bool Pass(Season s,Dictionary<string,string> filters)=>
        Pass(s,Compile(filters));

    bool Pass(Season s,Criterion[] filters)
    {
        foreach(var (key,value,minimum) in filters)
            if(!Matches(s,key,value,minimum))return false;
        return true;
    }

    bool Matches(Season s,string key,string value,double minimum)=>key switch{
        "状态"=>s.Status==value,"年份"=>s.Year.ToString(CultureInfo.InvariantCulture)==value,
        "类型"=>s.Genres.Contains(value),"标签"=>s.Tags.Contains(value),
        "个人评分"=>s.Rating>=minimum,
        "公共评分"=>s.Score>=minimum,
        "清晰度"=>SeasonQuery.Files(s).Any(v=>v.Resolution==value),
        "收藏"=>s.Favorite==(value=="已收藏"),"完结"=>s.Finished==(value=="已完结"),
        "本地视频"=>value switch{
            "可播放"=>SeasonQuery.Available(s),
            "无可用文件"=>!SeasonQuery.Available(s),
            "缺集"=>Missing(s),
            "待确认"=>SeasonQuery.Files(s).Any(v=>v.Pending),
            _=>true},
        _=>true};

    bool Missing(Season s)
    {
        int expected=SeasonQuery.ExpectedEpisodes(s,aired);
        return expected>0&&(s.Episodes.Count<expected||SeasonQuery.CoveredNumbers(s,expected).Count<expected);
    }
}
