using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AnimeDesk;

public partial class Season
{
    public BangumiSnapshot Metadata { get; set; } = new();
    public bool NeedsMatch { get; set; }
    public string LastCalendarNotice { get; set; } = "";
    public int LastFinalNotice { get; set; }
}
public partial class Episode
{
    public string OnlineName { get; set; } = "";
}

public sealed record BgmActor(string Name, string Role, string Actors, string Summary, string Picture);
public sealed record BgmLink(int Id, string Name, string Type, bool Animation);
public sealed record BgmChapter(double Episode, double Sort, string Name, string Date, string Summary);

public sealed class BangumiSnapshot
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Original { get; set; } = "";
    public string Summary { get; set; } = "";
    public string Cover { get; set; } = "";
    public string Date { get; set; } = "";
    public string Platform { get; set; } = "";
    public string End { get; set; } = "";
    public string Weekday { get; set; } = "";
    public string Studio { get; set; } = "";
    public string Director { get; set; } = "";
    public string OriginalWork { get; set; } = "";
    public string Staff { get; set; } = "";
    public int Total { get; set; }
    public int Rank { get; set; }
    public int Votes { get; set; }
    public double Score { get; set; }
    public List<string> Aliases { get; set; } = [];
    public List<string> Genres { get; set; } = [];
    public List<BgmActor> Cast { get; set; } = [];
    public List<BgmChapter> Chapters { get; set; } = [];
    public List<BgmLink> Related { get; set; } = [];
    public DateTime FetchedUtc { get; set; }
    public bool Incomplete { get; set; }
    // Merging can fill gaps from the user's previous snapshot. Share only
    // immutable strings and records, never their mutable containers.
    internal BangumiSnapshot Copy()
    {
        var result=(BangumiSnapshot)MemberwiseClone();
        result.Aliases=[..Aliases];
        result.Genres=[..Genres];
        result.Cast=[..Cast];
        result.Chapters=[..Chapters];
        result.Related=[..Related];
        return result;
    }
    [JsonIgnore] public int Year => int.TryParse(Date.Split('-')[0], out var n) ? n : 0;
    [JsonIgnore] public bool Finished => DateOnly.TryParseExact(End, "yyyy-MM-dd", CultureInfo.InvariantCulture,
        DateTimeStyles.None, out var d) && d < DateOnly.FromDateTime(DateTime.Now);
    [JsonIgnore] public string CachedImage
    {
        get
        {
            try { return BangumiImageCache.PathFor(Cover); }
            catch (InvalidDataException) { return ""; }
        }
    }
}

internal sealed record BgmBoard(DateTime UpdatedUtc, List<BangumiSnapshot> Items);
internal static class BgmJson
{
    public static JsonElement Field(this JsonElement e, string k) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var result) ? result : default;
    public static string Str(this JsonElement e, string k) => e.Field(k).ToString().Trim();
    public static int Int(this JsonElement e, string k) => int.TryParse(e.Str(k), out var i) ? i : 0;
    public static double Num(this JsonElement e, string k) =>
        double.TryParse(e.Str(k), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : 0;
    public static IEnumerable<JsonElement> Items(this JsonElement e) =>
        e.ValueKind == JsonValueKind.Array ? e.EnumerateArray() : [];
    public static string Title(this JsonElement e) => e.Str("name_cn") is { Length: > 0 } cn ? cn : e.Str("name");
    public static string Picture(this JsonElement e, string size)
    {
        var images = e.Field("images");
        return images.Str(size) is {Length: > 0} url ? url : images.Str("common");
    }
}

internal sealed class BangumiCatalog(BangumiClient client, string root)
{
    static string NormalizeTerm(string term) =>
        Regex.Replace(term.Normalize(NormalizationForm.FormKC).Trim(), @"\s+", " ");
    internal static string QueryKey(string term) => NormalizeTerm(term).ToUpperInvariant();

    // Short-lived, per library. Never write searches or negative results to disk.
    readonly record struct SearchKey(string Title,string Sort,int Year,int Quarter,string Tag,int Offset);
    readonly Requests<SearchKey,List<BangumiSnapshot>> searches=new(32);
    readonly Requests<int,BangumiSnapshot> subjects=new(24);
    internal TimeProvider Clock { get; init; }=TimeProvider.System;

    // One transfer per key. Each waiter can leave independently. When the last
    // one leaves, cancel the transfer as well, including any queued API calls.
    sealed class Requests<TKey,T>(int limit) where TKey:notnull
    {
        sealed class Transfer
        {
            internal readonly CancellationToken Session;
            internal readonly CancellationTokenSource Stop;
            internal readonly bool Refresh;
            internal readonly Lazy<Task<T>> Work;
            internal int Waiters;

            internal Transfer(CancellationToken session,bool refresh,Func<CancellationToken,Task<T>> read)
            {
                Session=session;
                Refresh=refresh;
                Stop=CancellationTokenSource.CreateLinkedTokenSource(session);
                Work=new(()=>read(Stop.Token)); // Start outside the cache lock.
            }
        }
        readonly Dictionary<TKey,Transfer> active=[];
        readonly Dictionary<TKey,(T Value,long At,CancellationToken Session)> saved=[];

        internal async Task<T> Get(TKey key,TimeProvider clock,CancellationToken session,CancellationToken ct,
            bool refresh,Func<T,TimeSpan> lifetime,Func<CancellationToken,Task<T>> read)
        {
            ct.ThrowIfCancellationRequested();
            Transfer item;
            lock(active)
            {
                session.ThrowIfCancellationRequested();
                if(!refresh&&saved.TryGetValue(key,out var hit)&&hit.Session==session&&
                    clock.GetElapsedTime(hit.At)<lifetime(hit.Value))return hit.Value;
                saved.Remove(key);
                if(!active.TryGetValue(key,out item!)||item.Session!=session||refresh&&!item.Refresh)
                    active[key]=item=new(session,refresh,read);
                item.Waiters++;
            }
            try
            {
                var value=await item.Work.Value.WaitAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                session.ThrowIfCancellationRequested();
                lock(active)
                {
                    if(active.GetValueOrDefault(key)==item&&lifetime(value)>TimeSpan.Zero)
                    {
                        active.Remove(key);
                        if(saved.Count>=limit)saved.Remove(saved.MinBy(x=>x.Value.At).Key);
                        saved[key]=(value,clock.GetTimestamp(),session);
                    }
                }
                return value;
            }
            finally
            {
                bool last;
                lock(active)
                {
                    last=--item.Waiters==0;
                    if(last&&active.GetValueOrDefault(key)==item)active.Remove(key);
                }
                if(last)
                {
                    if(item.Work.IsValueCreated&&!item.Work.Value.IsCompleted)item.Stop.Cancel();
                    item.Stop.Dispose();
                }
            }
        }
    }

    internal static BangumiSnapshot Parse(JsonElement item, bool thumb = false)
    {
        var rating = item.Field("rating");
        var info = item.Field("infobox").Items().ToList();
        string Info(string key) => info.FirstOrDefault(x => x.Str("key") == key).Str("value");
        var date = Regex.Match(Info("播放结束"), @"(\d{4})\D+(\d{1,2})\D+(\d{1,2})");
        var name = item.Title();
        return new BangumiSnapshot
        {
            Id = item.Int("id"), Name = name, Original = item.Str("name"),
            Summary = item.Str("summary"), Cover = item.Picture(thumb ? "small" : "medium"),
            Date = item.Str("date") is {Length: > 0} start ? start : item.Str("air_date"),
            Platform = item.Str("platform"), Weekday = Info("放送星期"),
            End = date.Success ? $"{date.Groups[1]}-{date.Groups[2].Value.PadLeft(2,'0')}-{date.Groups[3].Value.PadLeft(2,'0')}" : "",
            Studio = Info("动画制作"), Director = Info("导演"), OriginalWork = Info("原作"),
            Total = item.Int("eps"), Score = rating.Num("score"), Rank = rating.Int("rank"), Votes = rating.Int("total"),
            Aliases = info.Where(x => x.Str("key") == "别名").SelectMany(x => x.Field("value").Items()).Select(x=>x.Str("v"))
                .Append(item.Str("name")).Append(name).Where(x=>x.Length>0).Distinct().ToList(),
            Genres = item.Field("meta_tags").Items().Select(x=>x.ToString())
                .Concat(item.Field("tags").Items().Select(x=>x.Str("name")))
                .Where(x=>x.Length>0 && !int.TryParse(x, out _)).Distinct().Take(12).ToList(),
            Staff = string.Join("    ", info.Where(x=>x.Str("key") is "音乐" or "人物设定" or "系列构成" or "总作画监督")
                .Select(x=>x.Str("key")+"  "+x.Str("value")))
        };
    }

    private string Cache(string key) => Path.Combine(root, "cache", "bgm", BangumiImageCache.CacheKey(key)+".json");

    public BgmBoard? Cached(string key)
    {
        try
        {
            var file = new FileInfo(Cache(key));
            if (!file.Exists || file.Length is <= 0 or > 16 * 1024 * 1024) return null;
            var data = JsonSerializer.Deserialize<BgmBoard>(File.ReadAllBytes(file.FullName));
            if (data is not { Items.Count: > 0 } || data.UpdatedUtc > DateTime.UtcNow.AddDays(1)) return null;
            // Reject an incomplete cache as a whole instead of showing a misleading partial board.
            return data.Items.All(i => i is { Id: > 0, Name.Length: > 0, Original: not null, Cover: not null,
                Summary: not null, Date: not null, Weekday: not null, Platform: not null, Genres: not null, Aliases: not null }
                && i.Genres.All(t=>t!=null) && i.Aliases.All(t=>t!=null)) ? data : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    public async Task<List<BangumiSnapshot>> SearchAsync(string title, CancellationToken ct, string sort="match",
        int year = 0, int quarter = 0, string tag = "", int offset = 0)
    {
        string query=NormalizeTerm(title),filter=NormalizeTerm(tag);
        if(BgmMerge.LocalReference(title)||BgmMerge.LocalReference(tag)||
            BgmMerge.LocalReference(query)||BgmMerge.LocalReference(filter))
            throw new ArgumentException("只可使用番剧名称和标签搜索。", nameof(title));
        // Boards already own a persistent cache and their explicit refresh must
        // always go to the transport. Only keyword searches share these entries.
        if(query=="")return await FetchSearch(query,ct,sort,year,quarter,filter,offset).ConfigureAwait(false);
        var key=new SearchKey(query.ToUpperInvariant(),sort,year,quarter,filter.ToUpperInvariant(),offset);
        var items=await searches.Get(key,Clock,client.Session,ct,false,
            rows=>rows.Count==0?TimeSpan.FromSeconds(30):TimeSpan.FromMinutes(5),
            token=>FetchSearch(query,token,sort,year,quarter,filter,offset)).ConfigureAwait(false);
        return items.ConvertAll(s=>s.Copy());
    }

    async Task<List<BangumiSnapshot>> FetchSearch(string title,CancellationToken ct,string sort,
        int year,int quarter,string tag,int offset)
    {
        var filters = new Dictionary<string,object> { ["type"] = new[] { 2 } };
        if (year > 0)
        {
            var start = new DateOnly(year, quarter == 0 ? 1 : quarter * 3 - 2, 1);
            filters["air_date"] = new[] { $">={start:yyyy-MM-dd}", $"<{start.AddMonths(quarter == 0 ? 12 : 3):yyyy-MM-dd}" };
        }
        if (tag != "") filters["tag"] = new[] { tag };
        if (sort == "rank") filters["rank"] = new[] { ">0" };
        if (sort == "score") filters["rating_count"] = new[] { ">=100" };
        var result = await client.ApiAsync($"v0/search/subjects?limit=24&offset={offset}", ct,
            new { keyword=title, sort, filter=filters }).ConfigureAwait(false);
        if (result.Field("data").ValueKind != JsonValueKind.Array) throw new InvalidDataException();
        return result.Field("data").Items().Where(x=>x.Int("type")==2 && x.Field("nsfw").ValueKind != JsonValueKind.True)
            .Select(x=>Parse(x, true)).Where(x=>x.Id>0 && x.Name.Length>0).ToList();
    }

    public async Task<BgmBoard> BoardAsync(string key, CancellationToken ct, string sort = "heat",
        int year=0, int quarter=0, string tag="", int offset=0)
    {
        List<BangumiSnapshot> items;
        if (key=="calendar")
        {
            var days = await client.ApiAsync("calendar", ct).ConfigureAwait(false);
            if (days.ValueKind != JsonValueKind.Array) throw new InvalidDataException();
            items = [];
            foreach (var day in days.Items())
                foreach (var anime in day.Field("items").Items().Where(i=>i.Int("type")==2))
                {
                    var x = Parse(anime, true);
                    if(x.Id<=0 || x.Name.Length==0)continue;
                    x.Weekday=day.Field("weekday").Str("cn");
                    items.Add(x);
                }
        }
        else items=await SearchAsync("",ct,sort,year,quarter,tag,offset).ConfigureAwait(false);
        var board = new BgmBoard(DateTime.UtcNow,items);
        if (items.Count!=0)
            await BangumiClient.WriteAsync(Cache(key),JsonSerializer.SerializeToUtf8Bytes(board),ct).ConfigureAwait(false);
        return board;
    }

    public async Task<BangumiSnapshot> LoadAsync(int id, CancellationToken ct, bool refreshImage = false)
    {
        if (id<=0) throw new ArgumentOutOfRangeException(nameof(id));
        var snapshot=await subjects.Get(id,Clock,client.Session,ct,refreshImage,
            s=>s.Incomplete?TimeSpan.Zero:TimeSpan.FromMinutes(5),
            token=>FetchSubject(id,token,refreshImage)).ConfigureAwait(false);
        return snapshot.Copy();
    }

    async Task<BangumiSnapshot> FetchSubject(int id,CancellationToken ct,bool refreshImage)
    {
        var item=await client.ApiAsync($"v0/subjects/{id}",ct).ConfigureAwait(false);
        var s=Parse(item);
        if (s.Id!=id || item.Int("type")!=2 || s.Name.Length==0) throw new InvalidDataException("未找到动画条目。");
        // Failures of optional sections do not invalidate the successfully fetched main entry.
        async Task Optional(Func<Task> operation)
        {
            try { await operation().ConfigureAwait(false); }
            catch (Exception e) when (!ct.IsCancellationRequested && !client.NetworkFailed && e is not OperationCanceledException
                && e is not HttpRequestException {StatusCode: HttpStatusCode.TooManyRequests})
            { s.Incomplete=true; }
        }
        var cover = Optional(async ()=>{await client.PictureAsync(s.Cover,ct,refreshImage).ConfigureAwait(false);});
        var episodes = Optional(async ()=>{
            for(int offset=0; offset<3000; offset+=100)
            {
                var page=await client.ApiAsync($"v0/episodes?subject_id={id}&type=0&limit=100&offset={offset}",ct).ConfigureAwait(false);
                if (page.Field("data").ValueKind!=JsonValueKind.Array) throw new InvalidDataException();
                var entries=page.Field("data").Items().ToList();
                s.Chapters.AddRange(entries.Where(e=>e.Int("type")==0).Select(e=>new BgmChapter(
                    e.Num("ep")>0?e.Num("ep"):e.Num("sort"),e.Num("sort"),e.Title(),e.Str("airdate"),e.Str("desc"))));
                if (entries.Count<100 || offset+100>=page.Int("total")) break;
                if (offset==2900) s.Incomplete=true;
            }
        });
        var actors=Optional(async ()=>{
            var cast=await client.ApiAsync($"v0/subjects/{id}/characters",ct).ConfigureAwait(false);
            if (cast.ValueKind!=JsonValueKind.Array) throw new InvalidDataException();
            s.Cast=cast.Items().Select(c=>new BgmActor(c.Str("name"),c.Str("relation"),
                string.Join("、", c.Field("actors").Items().Select(a=>a.Str("name"))),c.Str("summary"),c.Picture("small"))).ToList();
        });
        var links=Optional(async ()=>{
            var result=await client.ApiAsync($"v0/subjects/{id}/subjects",ct).ConfigureAwait(false);
            if (result.ValueKind!=JsonValueKind.Array) throw new InvalidDataException();
            s.Related=result.Items().Select(c=>new BgmLink(c.Int("id"),c.Title(),c.Str("relation"),c.Int("type")==2)).ToList();
        });
        await Task.WhenAll(cover,episodes,actors,links).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        s.FetchedUtc=DateTime.UtcNow;
        return s;
    }
}
