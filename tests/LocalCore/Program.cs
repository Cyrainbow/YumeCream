using AnimeDesk;
using System.Diagnostics;
using System.Net;

if (args.Length > 2) throw new ArgumentException("Usage: LocalCore [--download | --cancel | archive.7z | libmpv-2.dll] [sample.mp4]");
string local = LocalPlayerCore.AppData;
if (!local.StartsWith(Path.Combine(AppContext.BaseDirectory, "verification-"), StringComparison.OrdinalIgnoreCase) ||
    Directory.Exists(local)) throw new InvalidOperationException("Test data must be isolated.");
string root = Path.Combine(local, "YumeCream", "Playback");
string marker = Path.Combine(root, "active");
string Folder() => Path.Combine(root, File.ReadAllText(marker));

void Check(bool value, string where)
{
    if (!value) throw new InvalidOperationException("Failed: " + where);
    Console.WriteLine("PASS " + where);
}

async Task Reject(string file)
{
    try { await LocalPlayerCore.ImportAsync(file, default); }
    catch (InvalidDataException) { return; }
    throw new InvalidOperationException("Accepted invalid input " + file);
}

Check(!LocalPlayerCore.IsReady && !LocalPlayerCore.TryLoad(out _), "unconfigured library");
try
{
    _ = MpvClient.ErrorText(-1);
    throw new InvalidOperationException("Implicit resolution should have failed.");
}
catch (DllNotFoundException e) when (e.Message.Contains("请先配置"))
{
    Check(true, "no fallback DLL search before verification");
}

Check(LocalPlayerCore.Allowed(new Uri(LocalPlayerCore.DownloadUrl)) &&
    LocalPlayerCore.Allowed(new Uri("https://release-assets.githubusercontent.com/download?x=1")) &&
    new[] { "http://release-assets.githubusercontent.com/file", "https://github.com/other",
        "https://release-assets.githubusercontent.com.evil.invalid/file",
        "https://u:p@release-assets.githubusercontent.com/file", "https://objects.githubusercontent.com:8000/" }
        .All(url => !LocalPlayerCore.Allowed(new Uri(url))), "HTTPS redirect rules");

var canceled = new CancellationToken(true);
var proxy = new WebProxy("http://example:demo@127.0.0.1:8888") { Credentials = new NetworkCredential("example", "demo") };
var route = new LocalPlayerCore.AnonymousRoute(proxy);
Check(route.GetProxy(new Uri(LocalPlayerCore.DownloadUrl))?.AbsoluteUri == "http://127.0.0.1:8888/" &&
    route.Credentials == null && proxy.Credentials != null, "strip proxy credentials without modifying proxy settings");
try { await LocalPlayerCore.DownloadAsync(new Steps(), canceled); throw new Exception("No cancellation"); }
catch (OperationCanceledException) { Check(!Directory.Exists(root), "preemptive cancellation before network and disk"); }

Directory.CreateDirectory(local);
string bad = Path.Combine(local, "bad.7z");
using (var f = File.Create(bad)) f.SetLength(32156873);
await Reject(bad);
await Reject("libmpv-2.dll");
await Reject(Path.Combine(local, "libmpv-2.dll"));
Check(!LocalPlayerCore.IsReady && !Directory.EnumerateFileSystemEntries(root).Any(), "bad full-size archive, relative path and missing DLL leave no installation");
if (args.Length == 0)
{
    File.Delete(bad);
    Directory.Delete(root);
    Directory.Delete(Path.GetDirectoryName(root)!);
    Directory.Delete(local);
    return;
}

if (args[0] == "--cancel")
{
    using var stop = new CancellationTokenSource();
    try
    {
        await LocalPlayerCore.DownloadAsync(new Steps(stop), stop.Token);
        throw new InvalidOperationException("Expected cancellation during extraction");
    }
    catch (OperationCanceledException) when (stop.IsCancellationRequested)
    {
        Check(!Directory.EnumerateFileSystemEntries(root).Any(), "interrupted extraction leaves no files or marker");
    }
    return;
}
if (args[0] == "--download")
{
    var steps = new Steps();
    await LocalPlayerCore.DownloadAsync(steps, default);
    Check(steps.Last == 100, "download and extraction progress");
}
else await LocalPlayerCore.ImportAsync(Path.GetFullPath(args[0]), default);
Check(LocalPlayerCore.IsReady, "user-provided component staged");
var first = Folder();
var dll = Path.Combine(first, "libmpv-2.dll");
await Reject(bad);
Check(first == Folder() && LocalPlayerCore.IsReady && Directory.GetDirectories(root).Length == 1, "interrupted update keeps verified generation");

var stray = Path.Combine(first, "unlisted.dll");
File.WriteAllText(stray, "test");
Check(!LocalPlayerCore.IsReady && !LocalPlayerCore.TryLoad(out _), "reject stray dependency");
File.Delete(stray);
var files = Directory.GetFiles(first);
string candidate = files.Length == 1 ? dll : Path.Combine(first, "avcodec-63.dll");
void Flip()
{
    using var file = File.Open(candidate, FileMode.Open, FileAccess.ReadWrite);
    int b = file.ReadByte();
    file.Position = 0;
    file.WriteByte((byte)(b ^ 1));
}
Flip();
Check(!LocalPlayerCore.TryLoad(out var failure) && failure.Contains("校验"), "reject same-size changes before native code execution");
await Reject(dll);
Flip();

await LocalPlayerCore.ImportAsync(dll, default);
Check(Folder() != first && !Directory.Exists(first), "import raw DLL and retire previous verified generation");
if (!LocalPlayerCore.TryLoad(out var error)) throw new InvalidOperationException(error);
Check(LocalPlayerCore.TryLoad(out _), "idempotent exact-path load");
using (var core = new MpvClient(0, silent:true, preview:true))
{
    Check(core.Get("mpv-version").Length > 0 && core.Get("ffmpeg-version").Length > 0, "native mpv and FFmpeg API");
    if (args.Length == 2)
    {
        long entry = core.Load(Path.GetFullPath(args[1]));
        var time = Stopwatch.StartNew();
        while (time.ElapsedMilliseconds < 10000)
        {
            var ev = core.Next(.05);
            if (ev.Id == MpvClient.Event.Restart) break;
            if (ev.Id == MpvClient.Event.EndFile) throw new Exception("early end of file");
        }
        Check(time.ElapsedMilliseconds < 10000 && entry > 0 && core.Number("duration") > 0, "decode sample in silent preview mode");
    }
}
using (var gpu = new MpvClient(0, silent:true))
    Check(gpu.Get("gpu-api") == "d3d11" && gpu.Get("vo") == "gpu-next", "production player options");

class Steps(CancellationTokenSource? stop = null) : IProgress<int>
{
    public int Last { get; private set; }
    public void Report(int value)
    {
        if (value < Last || value > 100) throw new Exception("Invalid progress");
        Last = value;
        if (value >= 86) stop?.Cancel();
    }
}
