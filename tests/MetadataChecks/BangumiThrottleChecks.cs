using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using AnimeDesk;

internal static class BangumiThrottleChecks
{
    sealed class Fake(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => send(request, ct);
    }

    sealed class BrokenStream : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
            => ValueTask.FromException<int>(new IOException("simulated body read failure"));
    }

    sealed class Clock : TimeProvider
    {
        long ticks;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override long GetTimestamp()=>ticks;
        internal void Advance(TimeSpan delta)=>ticks+=delta.Ticks;
    }

    static HttpResponseMessage Ok() => new(HttpStatusCode.OK) { Content = new StringContent("{}") };
    static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json) };

    static async Task<T> Failure<T>(Task request) where T : Exception
    {
        try { await request.WaitAsync(TimeSpan.FromSeconds(4)); }
        catch (T ex) when (request.IsCompleted) { return ex; }
        throw new InvalidDataException("Expected " + typeof(T).Name);
    }

    internal static async Task Run(string root, Action<bool, string> check)
    {
        const string picture = "https://lain.bgm.tv/pic/cover/throttle.jpg";
        var starts = new ConcurrentQueue<long>();
        int active = 0, overlap = 0;
        using (var client = new BangumiClient(root, new(), () => new Fake(async (req, ct) =>
        {
            starts.Enqueue(Stopwatch.GetTimestamp());
            if (Interlocked.Increment(ref active) > 1) Interlocked.Increment(ref overlap);
            try
            {
                if (req.RequestUri!.AbsolutePath == "/slow") await Task.Delay(650, ct);
                if (req.RequestUri.Host != "lain.bgm.tv") return Ok();
                var missing = new HttpResponseMessage(HttpStatusCode.NotFound);
                missing.Headers.RetryAfter = new(TimeSpan.FromMinutes(5));
                return missing;
            }
            finally { Interlocked.Decrement(ref active); }
        })))
        {
            var slow = client.ApiAsync("slow", default);
            var missing = Failure<HttpRequestException>(client.PictureAsync(picture, default, true));
            var next = client.ApiAsync("next", default, new { keyword = "test" });
            await Task.WhenAll(slow, missing, next);
            check((await missing).StatusCode == HttpStatusCode.NotFound && !client.NetworkFailed,
                "a missing cover does not block other requests");
            client.Reset();
            await client.ApiAsync("after-reset", default);
            var times = starts.ToArray();
            check(times.Length == 4 && overlap == 0 && times.Zip(times.Skip(1),
                (a, b) => Stopwatch.GetElapsedTime(a, b).TotalMilliseconds).All(ms => ms >= 550),
                "API and artwork share one slot with 550 ms spacing across proxy resets");
        }

        async Task CheckLimit(HttpStatusCode code, RetryConditionHeaderValue? retry, int seconds, string label)
        {
            int hits = 0;
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            HttpMessageHandler Handler() => new Fake(async (_, ct) =>
            {
                Interlocked.Increment(ref hits);
                await release.Task.WaitAsync(ct);
                var reply = new HttpResponseMessage(code);
                reply.Headers.RetryAfter = retry;
                return reply;
            });
            using var client = new BangumiClient(root, new(), Handler);
            var first = client.ApiAsync("first", default);
            var queued = client.PictureAsync(picture, default, true);
            var before = DateTimeOffset.UtcNow;
            release.SetResult();
            var original = await Failure<HttpRequestException>(first);
            var after = DateTimeOffset.UtcNow;
            var until = client.RetryAfterUtc;
            var blocked = await Failure<HttpRequestException>(queued);
            client.Reset();
            client.ClearNetworkFailure();
            var manual = await Failure<HttpRequestException>(client.ApiAsync("manual", default));
            using var restarted = new BangumiClient(root, new() { BangumiRetryUntil = until }, Handler);
            var restored = await Failure<HttpRequestException>(restarted.ApiAsync("restarted", default));
            check(original.StatusCode == code && hits == 1 && until == client.RetryAfterUtc &&
                new[] { blocked, manual, restored }.All(e => e.StatusCode == HttpStatusCode.TooManyRequests) &&
                (seconds == 0 && retry?.Date is {} date ? until == date :
                    until >= before.AddSeconds(seconds) && until <= after.AddSeconds(seconds)),
                label + " blocks queue, manual retry, reset and restart");
        }

        const HttpStatusCode limited = HttpStatusCode.TooManyRequests;
        var deadline = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 180);
        await CheckLimit(limited, new(deadline), 0, "429 HTTP-date");
        await CheckLimit(limited, new(TimeSpan.FromSeconds(125)), 125, "429 delta");
        await CheckLimit(limited, new(TimeSpan.FromSeconds(int.MaxValue)), 86400, "huge delta capped at one day");
        await CheckLimit(limited, new(DateTimeOffset.MaxValue), 86400, "far future date capped at one day");
        var poisoned = new Settings { BangumiRetryUntil = DateTimeOffset.MaxValue };
        var earliest = DateTimeOffset.UtcNow.AddDays(1);
        using (var recovered = new BangumiClient(root, poisoned))
            check(recovered.RetryAfterUtc >= earliest && recovered.RetryAfterUtc <= DateTimeOffset.UtcNow.AddDays(1)
                && poisoned.BangumiRetryUntil == recovered.RetryAfterUtc, "repair persisted server deadline");
        Store.ResetForTest(poisoned);
        check(poisoned.BangumiRetryUntil == default, "restore clears server cooldown");
        await CheckLimit(limited, new(TimeSpan.Zero), 60, "429 minimum");
        await CheckLimit(limited, null, 600, "429 default");
        await CheckLimit(HttpStatusCode.ServiceUnavailable, new(TimeSpan.FromMinutes(2)), 120, "503 Retry-After");

        async Task CheckFailure<T>(Func<HttpResponseMessage> fail, string label, bool retry = false) where T : Exception
        {
            int hits = 0;
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var client = new BangumiClient(root, new(), () => new Fake(async (_, ct) =>
            {
                if (Interlocked.Increment(ref hits) > 1) return Ok();
                await release.Task.WaitAsync(ct);
                return fail();
            }));
            var first = client.ApiAsync("first", default);
            var queue = Enumerable.Range(0, 5).Select(i => client.ApiAsync("queued/" + i, default)).ToArray();
            release.SetResult();
            await Failure<T>(first);
            await Task.WhenAll(queue.Select(t => Failure<HttpRequestException>(t)));
            client.Reset();
            await Failure<HttpRequestException>(client.PictureAsync(picture, default, true));
            check(hits == 1 && client.NetworkFailed && client.RetryAfterUtc == default,
                label + " stops queued and incoming requests without retries");
            client.ClearNetworkFailure();
            if (!retry) return;
            await client.ApiAsync("manual", default);
            check(!client.NetworkFailed && hits == 2, "manual retry resumes after network recovery");
        }

        await CheckFailure<HttpRequestException>(() => throw new HttpRequestException(), "disconnect", true);
        await CheckFailure<TimeoutException>(() => throw new TaskCanceledException(), "transport timeout");
        await CheckFailure<IOException>(() => new(HttpStatusCode.OK) { Content = new StreamContent(new BrokenStream()) },
            "broken stream");
        foreach (var status in new[] { HttpStatusCode.Forbidden, HttpStatusCode.ProxyAuthenticationRequired,
            HttpStatusCode.RequestTimeout, HttpStatusCode.BadGateway })
            await CheckFailure<HttpRequestException>(() => new(status), status.ToString());

        foreach (bool reset in new[] { false, true })
        {
            using var cancel = new CancellationTokenSource();
            using var client = new BangumiClient(root, new(), () => new Fake(async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return Ok();
            }));
            var activeTask = client.ApiAsync("active", cancel.Token);
            var queued = client.ApiAsync("queued", cancel.Token);
            if (reset) client.Reset(); else cancel.Cancel();
            await Failure<OperationCanceledException>(Task.WhenAll(activeTask, queued));
            check(activeTask.IsCanceled && queued.IsCanceled && !client.NetworkFailed && client.RetryAfterUtc == default,
                (reset ? "proxy reset" : "user cancellation") + " cancels work without triggering a cooldown");
        }
        await Task.WhenAll(SearchCache(root,check),SubjectCache(root,check),CancelledLookup(root,check),FailedSearch(root,check));
    }

    static async Task SearchCache(string root,Action<bool,string> check)
    {
        int hits=0;
        var settings=new Settings();
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client=new BangumiClient(root,settings,()=>new Fake(async (_,ct)=>{
            Interlocked.Increment(ref hits);
            started.TrySetResult();
            await release.Task.WaitAsync(ct);
            return Json("""{"data":[{"id":73,"name":"Orbit S","type":2}]}""");
        }));
        var time=new Clock();
        var catalog=new BangumiCatalog(client,root){Clock=time};
        using var stop=new CancellationTokenSource();
        var first=catalog.SearchAsync("Orbit S",stop.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var second=catalog.SearchAsync("  ＯＲＢＩＴ　 s  ",default);
        stop.Cancel();
        await Failure<OperationCanceledException>(first);
        release.SetResult();
        var result=await second;
        result[0].Name="changed";
        result[0].Aliases.Clear();
        result.Clear();
        var again=await catalog.SearchAsync("Orbit S",default);
        check(hits==1&&again is [{Name:"Orbit S",Aliases:["Orbit S"]}],
            "equivalent searches share one request, cancel independently and return isolated copies");
        await catalog.SearchAsync("Orbit S!",default);
        await catalog.SearchAsync("Orbit S",default,offset:24);
        await catalog.SearchAsync("Orbit S",default,tag:"music");
        await catalog.SearchAsync("Orbit S",default,sort:"rank");
        await catalog.SearchAsync("Orbit S",default,year:2025,quarter:1);
        await catalog.SearchAsync("Orbit S",default,year:2025,quarter:2);
        check(hits==7,"search keys distinguish punctuation, pages, tags, ordering and date ranges");
        settings.Offline=true;
        await Failure<OperationCanceledException>(catalog.SearchAsync("Orbit S",default));
        await Failure<OperationCanceledException>(catalog.SearchAsync("different",default));
        settings.Offline=false;
        await Failure<ArgumentException>(catalog.SearchAsync("Ｃ：＼private＼video",default));
        check(hits==7,"offline and private terms blocked before any cache or transport access");
        client.Reset();
        await catalog.SearchAsync("Orbit S",default);
        await catalog.BoardAsync("cache-check",default);
        await catalog.BoardAsync("cache-check",default);
        check(hits==10,"proxy reset invalidates search cache and explicit board refresh stays fresh");
        time.Advance(TimeSpan.FromMinutes(6));
        await catalog.SearchAsync("Orbit S",default);
        check(hits==11,"successful lookup expires on a monotonic clock");
    }

    static async Task SubjectCache(string root,Action<bool,string> check)
    {
        int subjects=0,requests=0;
        using var client=new BangumiClient(root,new(),()=>new Fake((req,_)=>{
            Interlocked.Increment(ref requests);
            var response=req.RequestUri!.AbsolutePath switch{
                "/v0/subjects/73"=>"""{"id":73,"name":"Orbit S","type":2}""",
                "/v0/episodes"=>"""{"data":[{"type":0,"ep":1,"name":"Orbit"}]}""",
                "/v0/subjects/73/characters"=>"[]",
                "/v0/subjects/73/subjects"=>subjects==2?"{}":"""[{"id":72,"name":"Orbit","relation":"前传","type":2}]""",
                _=>throw new InvalidOperationException("unexpected request")
            };
            if(req.RequestUri.AbsolutePath=="/v0/subjects/73")subjects++;
            return Task.FromResult(Json(response));
        }));
        var time=new Clock();
        var catalog=new BangumiCatalog(client,root){Clock=time};
        var copies=await Task.WhenAll(catalog.LoadAsync(73,default),catalog.LoadAsync(73,default));
        copies[0].Chapters.Clear();
        copies[0].Related.Clear();
        var cached=await catalog.LoadAsync(73,default);
        check(requests==4&&copies[1].Related.Count==1&&cached.Chapters.Count==1&&cached.Related.Count==1,
            "same ID shares a complete subject request without sharing mutable lists");
        var partial=await catalog.LoadAsync(73,default,true);
        var fresh=await catalog.LoadAsync(73,default);
        check(subjects==3&&partial.Incomplete&&!fresh.Incomplete&&fresh.Related.Count==1,
            "forced subject refresh bypasses completed requests and incomplete details never become sticky");
        time.Advance(TimeSpan.FromMinutes(6));
        await catalog.LoadAsync(73,default);
        check(subjects==4,"cached details expire independently of persisted library metadata");
    }

    static async Task CancelledLookup(string root,Action<bool,string> check)
    {
        int hits=0;
        var aborted=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client=new BangumiClient(root,new(),()=>new Fake(async (_,ct)=>{
            if(Interlocked.Increment(ref hits)==1){
                using var reg=ct.Register(()=>aborted.TrySetResult());
                await Task.Delay(Timeout.Infinite,ct);
            }
            return Json("""{"data":[]}""");
        }));
        var time=new Clock();
        var catalog=new BangumiCatalog(client,root){Clock=time};
        using var stop=new CancellationTokenSource();
        var first=catalog.SearchAsync("Orbit",stop.Token);
        stop.Cancel();
        await Failure<OperationCanceledException>(first);
        await aborted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await catalog.SearchAsync("Orbit",default);
        await catalog.SearchAsync("Orbit",default);
        check(hits==2&&!client.NetworkFailed,"last cancellation aborts transport, explicit retry reuses real empty response");
        time.Advance(TimeSpan.FromSeconds(31));
        await catalog.SearchAsync("Orbit",default);
        check(hits==3,"confirmed empty response has a shorter lifetime");
    }

    static async Task FailedSearch(string root,Action<bool,string> check)
    {
        int hits=0;
        using var client=new BangumiClient(root,new(),()=>new Fake((_,_)=>Task.FromResult(
            Interlocked.Increment(ref hits) switch{
                1=>throw new HttpRequestException(),
                2=>Json("{}"),
                _=>Json("""{"data":[{"id":9,"name":"Orbit","type":2}]}""")
            })));
        var catalog=new BangumiCatalog(client,root);
        await Failure<HttpRequestException>(catalog.SearchAsync("Orbit",default));
        await Failure<HttpRequestException>(catalog.SearchAsync("Orbit",default));
        client.ClearNetworkFailure();
        await Failure<InvalidDataException>(catalog.SearchAsync("Orbit",default));
        var fresh=await catalog.SearchAsync("Orbit",default);
        check(hits==3&&fresh is [{Id:9}],"disconnect and malformed response never become cached empty searches");
    }
}

namespace AnimeDesk
{
    // Supply the declarations normally linked from Library/Backup.cs and Store.cs.
    public sealed partial class Store
    {
        static partial void ResetRestoredNetwork(Settings settings);
        static partial void NormalizeMetadata(Season season);
        internal static void ResetForTest(Settings settings) => ResetRestoredNetwork(settings);
    }
}
