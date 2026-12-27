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

    static HttpResponseMessage Ok() => new(HttpStatusCode.OK) { Content = new StringContent("{}") };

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
                (retry?.Date is {} date ? until == date :
                    until >= before.AddSeconds(seconds) && until <= after.AddSeconds(seconds)),
                label + " blocks queue, manual retry, reset and restart");
        }

        const HttpStatusCode limited = HttpStatusCode.TooManyRequests;
        var deadline = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 180);
        await CheckLimit(limited, new(deadline), 0, "429 HTTP-date");
        await CheckLimit(limited, new(TimeSpan.FromSeconds(125)), 125, "429 delta");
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
    }
}
