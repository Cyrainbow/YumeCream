using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows.Media.Imaging;

namespace AnimeDesk;

public partial class Settings
{
    public bool AutoMetadata { get; set; }
    public bool AutoCalendar { get; set; }
    public bool AutoDiscovery { get; set; }
    public bool NotifyAiring { get; set; }
    public bool NotifyFinale { get; set; }
    public bool NotifyLocal { get; set; }
}

// Keep all API and artwork traffic behind the same gate. The offline transition
// aborts existing sockets as well as work waiting for a connection slot.
internal sealed class BangumiClient(string root, Settings prefs, Func<HttpMessageHandler>? handlerFactory = null) : IDisposable
{
    private const string ApiHost = "api.bgm.tv";
    private static readonly TimeSpan RequestInterval = TimeSpan.FromMilliseconds(550);
    private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromHours(24);
    private readonly SemaphoreSlim _slot = new(1, 1);
    private readonly object _gate = new();
    private HttpClient? _client;
    private CancellationTokenSource _active = new();
    private bool _disposed;
    private long _lastDispatch;
    private DateTimeOffset _retryAfter = InitialRetryAfter(prefs);
    private DateTimeOffset _networkFailedUntil;
    private int _failureVersion;

    internal DateTimeOffset RetryAfterUtc { get { lock (_gate) return _retryAfter; } }
    internal bool NetworkFailed { get { lock (_gate) return _networkFailedUntil > DateTimeOffset.UtcNow; } }
    // A reset invalidates both active requests and catalog results fetched
    // under the previous connection settings.
    internal CancellationToken Session
    {
        get
        {
            lock (_gate)
            {
                if (_disposed || prefs.Offline) throw new OperationCanceledException("已切换到完全离线。");
                return _active.Token;
            }
        }
    }

    // A user retry can recover from a lost connection, but never overrides a
    // server deadline or revives work queued before the connection failed.
    internal void ClearNetworkFailure()
    {
        lock (_gate) _networkFailedUntil = default;
    }

    private void CheckCooldown(int version)
    {
        var now = DateTimeOffset.UtcNow;
        if (_retryAfter > now)
            throw new HttpRequestException("请求较多，请稍后再试。", null, HttpStatusCode.TooManyRequests);
        if (_networkFailedUntil > now || version != _failureVersion)
            throw new HttpRequestException("连接暂不可用，请稍后再试。");
    }

    private static DateTimeOffset InitialRetryAfter(Settings prefs)
    {
        var limit = DateTimeOffset.UtcNow + MaxRetryAfter;
        // Keep the corrected deadline on the next profile save, across restarts.
        if (prefs.BangumiRetryUntil > limit) prefs.BangumiRetryUntil = limit;
        return prefs.BangumiRetryUntil.ToUniversalTime();
    }

    private void RespectRetryAfter(HttpResponseMessage response)
    {
        // A missing item only affects this resource, never the entire queue.
        if (response.StatusCode == HttpStatusCode.NotFound) return;
        var retry = response.Headers.RetryAfter;
        bool limited = response.StatusCode == HttpStatusCode.TooManyRequests;
        if (!limited && retry == null) return;
        var now = DateTimeOffset.UtcNow;
        var delta = retry?.Delta ?? TimeSpan.FromMinutes(10);
        var until = retry?.Date?.ToUniversalTime() ?? now + (delta > MaxRetryAfter ? MaxRetryAfter : delta);
        if (until > now + MaxRetryAfter) until = now + MaxRetryAfter;
        if (limited && until < now.AddMinutes(1)) until = now.AddMinutes(1);
        lock (_gate)
            if (until > _retryAfter) _retryAfter = until;
    }

    public void Reset(bool dispose = false)
    {
        CancellationTokenSource old;
        HttpClient? client;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = dispose;
            old = _active;
            if (!dispose) _active = new();
            client = _client;
            _client = null;
        }
        old.Cancel();
        client?.Dispose();
        old.Dispose();
    }

    public void Dispose() => Reset(true);

    private HttpClient CreateClient()
    {
        var proxy=ProxyOptions.From(prefs.ProxyMode,prefs.ProxyEndpoint);
        HttpMessageHandler CreateHandler()
        {
            var h=proxy.CreateHandler(TimeSpan.FromSeconds(5));
            h.AutomaticDecompression=DecompressionMethods.All;
            h.PooledConnectionLifetime=TimeSpan.FromMinutes(3);
            return h;
        }
        var c = new HttpClient(handlerFactory?.Invoke() ?? CreateHandler()) { Timeout = Timeout.InfiniteTimeSpan };
        c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"Cyrainbow/YumeCream/{typeof(BangumiClient).Assembly.GetName().Version?.ToString(3)} (Windows) (https://github.com/Cyrainbow/YumeCream)");
        return c;
    }

    private async Task<byte[]> RequestAsync(Uri url, object? body, CancellationToken ct)
    {
        if (url.Scheme != "https" || url.Host is not (ApiHost or BangumiImageCache.PictureHost)
            || !url.IsDefaultPort || url.UserInfo.Length != 0)
            throw new InvalidDataException("不是受支持的 Bangumi 地址。");
        ct.ThrowIfCancellationRequested();
        HttpClient client;
        int version;
        CancellationTokenSource life;
        lock (_gate)
        {
            if (_disposed || prefs.Offline) throw new OperationCanceledException("已切换到完全离线。");
            version = _failureVersion;
            CheckCooldown(version);
            client = _client ??= CreateClient();
            life = CancellationTokenSource.CreateLinkedTokenSource(ct, _active.Token);
        }
        using (life)
        {
            var token = life.Token;
            await _slot.WaitAsync(token).ConfigureAwait(false);
            try
            {
                token.ThrowIfCancellationRequested();
                lock (_gate) CheckCooldown(version);
                // Use elapsed time, not wall-clock time. A timer may fire early
                // on Windows, so recheck the remaining interval after waking.
                while (_lastDispatch != 0)
                {
                    var remaining = RequestInterval - Stopwatch.GetElapsedTime(_lastDispatch);
                    if (remaining <= TimeSpan.Zero) break;
                    await Task.Delay((int)Math.Ceiling(remaining.TotalMilliseconds), token).ConfigureAwait(false);
                }
                token.ThrowIfCancellationRequested();
                using var req = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, url);
                if (body != null) req.Content = JsonContent.Create(body);
                life.CancelAfter(TimeSpan.FromSeconds(15));
                try
                {
                    return await SendAsync(client, req, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is OperationCanceledException or TimeoutException or IOException
                    or System.Net.Sockets.SocketException or ObjectDisposedException
                    or HttpRequestException { StatusCode: null or HttpStatusCode.Forbidden or HttpStatusCode.ProxyAuthenticationRequired
                        or HttpStatusCode.RequestTimeout or >= HttpStatusCode.InternalServerError })
                {
                    lock (_gate)
                    {
                        if (ct.IsCancellationRequested || prefs.Offline || _client != client)
                            throw new OperationCanceledException("已取消请求。", ex, token);
                        _networkFailedUntil = DateTimeOffset.UtcNow.AddMinutes(1);
                        _failureVersion++;
                    }
                    if (ex is OperationCanceledException)
                        throw new TimeoutException("连接等待时间较长，可稍后重试。", ex);
                    throw;
                }
            }
            finally { _slot.Release(); }
        }
    }

    private async Task<byte[]> SendAsync(HttpClient client, HttpRequestMessage req, CancellationToken token)
    {
        var pending = client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token);
        _lastDispatch = Stopwatch.GetTimestamp();
        using var response = await pending.ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) RespectRetryAfter(response);
        response.EnsureSuccessStatusCode();
        const int max = 12 * 1024 * 1024;
        if (response.Content.Headers.ContentLength > max) throw new InvalidDataException("单次返回内容过大。");
        using var ms = new MemoryStream();
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var buffer = new byte[32768];
        int n;
        while ((n = await stream.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
        {
            if (ms.Length + n > max) throw new InvalidDataException("单次返回内容过大。");
            ms.Write(buffer, 0, n);
        }
        return ms.ToArray();
    }

    public async Task<JsonElement> ApiAsync(string route, CancellationToken ct, object? body = null)
    {
        var bytes = await RequestAsync(new Uri($"https://{ApiHost}/{route}"), body, ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<JsonElement>(bytes);
    }

    private static void ValidateImage(byte[] bytes)
    {
        bool jpeg = bytes is [0xFF, 0xD8, 0xFF, ..];
        bool png = bytes is [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, ..];
        bool webp = bytes.Length >= 12 && bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) && bytes.AsSpan(8, 4).SequenceEqual("WEBP"u8);
        if (!jpeg && !png && !webp)
            throw new InvalidDataException("不支持的图片格式。");
        using var ms = new MemoryStream(bytes);
        var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
        if (decoder.Frames.Count == 0) throw new InvalidDataException("图片没有可用帧。");
        var frame = decoder.Frames[0];
        if (frame.PixelWidth is <= 0 or > 8192 || frame.PixelHeight is <= 0 or > 8192
            || (long)frame.PixelWidth * frame.PixelHeight > 30_000_000)
            throw new InvalidDataException("图片尺寸不符合要求。");
        long stride = ((long)frame.Format.BitsPerPixel * frame.PixelWidth + 7) / 8;
        if (stride is <= 0 or > 1024 * 1024) throw new InvalidDataException("图片行宽不符合要求。");
        var copy = new byte[stride];
        frame.CopyPixels(new System.Windows.Int32Rect(0, 0, frame.PixelWidth, 1), copy, copy.Length, 0);
    }

    public async Task<string> PictureAsync(string url, CancellationToken ct, bool force = false)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        var relative = BangumiImageCache.PathFor(url);
        var path = Path.Combine(root, relative);
        ct.ThrowIfCancellationRequested();
        if (!force && File.Exists(path))
        {
            try
            {
                if (new FileInfo(path).Length is > 0 and <= 12 * 1024 * 1024)
                {
                    ValidateImage(await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false));
                    return relative;
                }
            }
            catch (Exception ex) when (ex is IOException or FormatException or NotSupportedException
                or InvalidDataException or ArgumentException or System.Runtime.InteropServices.COMException)
            {
                // Keep the old file until a replacement has passed the same validation.
            }
        }
        var bytes = await RequestAsync(BangumiImageCache.PictureUri(url), null, ct).ConfigureAwait(false);
        ValidateImage(bytes);
        await WriteAsync(path, bytes, ct).ConfigureAwait(false);
        return relative;
    }

    internal static async Task WriteAsync(string path, byte[] bytes, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            await File.WriteAllBytesAsync(tmp, bytes, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            File.Move(tmp, path, true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    public async Task<string> ProbeAsync(bool image, CancellationToken ct)
    {
        string name = image ? "图片" : "资料";
        var watch = Stopwatch.StartNew();
        try
        {
            if (image)
            {
                var pic = await RequestAsync(BangumiImageCache.PictureUri("https://lain.bgm.tv/r/200/pic/cover/l/13/c5/400602_ZI8Y9.jpg"), null, ct)
                    .ConfigureAwait(false);
                ValidateImage(pic);
            }
            else if ((await ApiAsync("v0/subjects/400602", ct).ConfigureAwait(false)).GetProperty("id").GetInt32() != 400602)
                throw new InvalidDataException();
            return $"{name}可用  {watch.ElapsedMilliseconds} ms";
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return $"{name}暂不可用  {watch.ElapsedMilliseconds} ms";
        }
    }
}
