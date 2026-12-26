using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using AnimeDesk;
using Event = AnimeDesk.MpvClient.Event;

Console.OutputEncoding = Encoding.UTF8;
var output = Directory.CreateDirectory(args[1]).FullName;
var h264 = Path.GetFullPath("测试 h264.mp4");
try
{
    using (var dll = File.OpenRead(args[0]))
        Console.WriteLine($"SHA256 {Convert.ToHexString(SHA256.HashData(dll))}");
    // Keep import resolution local to this process. Only the DLL's siblings and System32
    // are eligible for its native dependencies. Do not search the working directory or PATH.
    var library = NativeMethods.LoadLibraryExW(Path.GetFullPath(args[0]), 0,
        DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.System32);
    if (library == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    NativeLibrary.SetDllImportResolver(typeof(MpvClient).Assembly,
        (name, _, _) => name == "libmpv-2.dll" ? library : IntPtr.Zero);

    // Use the production constructors, including the GPU option checks, but never open a VO window.
    using var core = new MpvClient(0, silent: true);
    Console.WriteLine($"{core.Get("mpv-version")} / FFmpeg {core.Get("ffmpeg-version")}");
    Expect(core, "vo", "gpu-next");
    Expect(core, "gpu-api", "d3d11");
    Expect(core, "gpu-context", "d3d11");
    Command(core, "set", "vo", "null");
    Command(core, "set", "hwdec", "no");
    Console.WriteLine("PASS gpu-next / D3D11 options. Starting software playback with null VO/AO.");
    CheckPlayback(h264, "h264", "yuv420p", controls: true);
    CheckPlayback(Path.GetFullPath("hi10p.mkv"), "h264", "yuv420p10");
    CheckPlayback(Path.GetFullPath("hevc.mkv"), "hevc", "yuv420p10");
    CheckPlayback(Path.GetFullPath("av1.mp4"), "av1", "yuv420p10");

    using var preview = new MpvClient(0, software: true, silent: true, preview: true);
    Load(preview, h264);
    Seek(preview, 2.5, "absolute+keyframes");
    using var jpg = Capture(preview, "preview.jpg", "video", ImageFormat.Jpeg);
    Console.WriteLine("PASS preview decoder, keyframe seek and JPEG");
    if (args.Contains("--gpu")) CheckGpu();
    return 0;

    void CheckGpu()
    {
        // The hidden parent must process messages while mpv creates and destroys its child.
        var host = new NativeWindow();
        host.CreateHandle(new CreateParams
        {
            Style = unchecked((int)0x80000000), // WS_POPUP, no WS_VISIBLE
            ExStyle = 0x08000080, // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            X = -32000, Y = -32000, Width = 640, Height = 360
        });
        try
        {
            var hwnd = host.Handle;
            Require(hwnd != 0 && !NativeMethods.IsWindowVisible(hwnd), "hidden HWND creation");
            var playback = Task.Run(() =>
            {
                using var gpu = new MpvClient(hwnd, silent: true);
                Expect(gpu, "gpu-api", "d3d11");
                Expect(gpu, "gpu-context", "d3d11");
                Expect(gpu, "hwdec", "auto");
                Command(gpu, "set", "mute", "yes");
                CheckGpuClip(gpu, h264, "h264");
                CheckGpuClip(gpu, Path.GetFullPath("hi10p.mkv"), "hi10p");
                CheckGpuClip(gpu, Path.GetFullPath("hevc.mkv"), "hevc");
                CheckGpuClip(gpu, Path.GetFullPath("av1.mp4"), "av1");
                Require(!NativeMethods.IsWindowVisible(hwnd), "GPU host visibility");
            });
            while (!playback.IsCompleted)
            {
                Application.DoEvents();
                Thread.Sleep(5);
            }
            playback.GetAwaiter().GetResult();
        }
        finally { host.DestroyHandle(); }
    }

    void CheckGpuClip(MpvClient gpu, string path, string name)
    {
        var entry = Load(gpu, path, "gpu-next");
        Expect(gpu, "current-vo", "gpu-next");
        Expect(gpu, "current-ao", "null");
        Expect(gpu, "vo-configured", "yes");
        string decoder = gpu.Get("hwdec-current");
        Require(decoder.Length > 0, "hwdec-current unavailable");
        var prefix = $"gpu-{name}";
        using var before = Capture(gpu, $"{prefix}-start.png", "window", ImageFormat.Png, 640, 360);
        Command(gpu, "set", "pause", "no");
        Until(gpu, () => gpu.Number("time-pos") > .75, "GPU playback progress");
        Command(gpu, "set", "pause", "yes");
        using var after = Capture(gpu, $"{prefix}-played.png", "window", ImageFormat.Png, 640, 360);
        using var video = Capture(gpu, $"{prefix}-video.png", "video", ImageFormat.Png);
        int changed = 0;
        for (int y = 0; y < after.Height; y += 4)
            for (int x = 0; x < after.Width; x += 4)
                if (Math.Abs(before.GetPixel(x, y).R - after.GetPixel(x, y).R) > 20) changed++;
        Require(changed > 100, "GPU image did not change during playback");
        Command(gpu, "stop");
        Require(WaitEvent(gpu, Event.EndFile).Entry == entry, "GPU end-file entry");
        Console.WriteLine($"PASS {name} gpu-next / D3D11, hwdec-current={decoder}, {changed} changed samples, window 640x360 and video 320x180");
    }

    void CheckPlayback(string path, string codec, string pixels, bool controls = false)
    {
        var entry = Load(core, path);
        Expect(core, "current-vo", "null");
        Expect(core, "current-ao", "null");
        Expect(core, "hwdec-current", "no");
        Expect(core, "video-format", codec);
        Expect(core, "video-params/pixelformat", pixels);
        Expect(core, "audio-codec-name", "aac");
        Expect(core, "audio-out-params/samplerate", "48000");
        Expect(core, "track-list/count", "2");
        Expect(core, "track-list/0/type", "video");
        Expect(core, "track-list/1/type", "audio");
        Require(Math.Abs(core.Number("duration") - 4) < .1 && core.Number("container-fps") == 24, "duration or FPS");
        if (controls) CheckControls();
        Seek(core, 1, "absolute+exact");
        using var png = Capture(core, Path.GetFileNameWithoutExtension(path) + ".png", "video", ImageFormat.Png);
        Command(core, "set", "speed", "2");
        Require(core.Number("speed") == 2, "speed set");
        var clock = Stopwatch.StartNew();
        Command(core, "set", "pause", "no");
        Until(core, () => core.Number("time-pos") >= 2.2, "playback progress");
        Command(core, "set", "pause", "yes");
        var rate = (core.Number("time-pos") - 1) / clock.Elapsed.TotalSeconds;
        Require(rate is > 1.35 and < 2.7, $"2x rate measured {rate:F2}");
        if (controls)
        {
            Seek(core, 3.5, "absolute+exact");
            Command(core, "set", "pause", "no");
            Until(core, () => core.Flag("eof-reached") && core.Flag("pause"), "keep-open at EOF");
            Console.WriteLine("PASS end of file and keep-open");
        }
        Command(core, "stop");
        Require(WaitEvent(core, Event.EndFile).Entry == entry, "end-file entry");
        Console.WriteLine($"PASS {codec} {pixels} + AAC 48kHz, PNG, seek, pause and 2x ({rate:F2}x)");
    }

    void CheckControls()
    {
        Command(core, "set", "volume", "45");
        Require(core.Number("volume") == 45, "volume");
        Command(core, "set", "mute", "yes");
        Expect(core, "mute", "yes");
        Command(core, "set", "mute", "no");
        Command(core, "set", "sub-scale", "1.1");
        Command(core, "set", "sub-delay", "0.1");
        Command(core, "set", "sub-pos", "95");
        Require(core.Number("sub-scale") == 1.1 && core.Number("sub-delay") == .1 &&
            core.Number("sub-pos") == 95, "subtitle option readback");
        foreach (var ext in new[] { "ass", "srt" })
        {
            var file = Path.GetFullPath($"外部 字幕.{ext}");
            Command(core, "sub-add", file, ext == "ass" ? "select" : "auto");
            int index = (int)core.Number("track-list/count") - 1;
            Expect(core, $"track-list/{index}/external-filename", file);
            Command(core, "set", "sid", core.Get($"track-list/{index}/id"));
            Seek(core, 2, "absolute+exact");
            Until(core, () => core.Get("sub-text").Contains($"字幕测试 {ext.ToUpperInvariant()}"), $"{ext} text");
            using var clean = Capture(core, $"{ext}-clean.png", "video", ImageFormat.Png);
            using var sub = Capture(core, $"{ext}-sub.png", "subtitles", ImageFormat.Png);
            int changed = 0;
            for (int y = clean.Height / 2; y < clean.Height; y++)
                for (int x = 0; x < clean.Width; x++)
                    if (clean.GetPixel(x, y) != sub.GetPixel(x, y)) changed++;
            Require(changed > 100, $"{ext} subtitle overlay");
            Console.WriteLine($"PASS external {ext} text and rendered PNG ({changed} changed pixels)");
        }
        Command(core, "set", "sub-visibility", "no");
        Expect(core, "sub-visibility", "no");
        Seek(core, 1.5, "absolute+exact");
        var origin = core.Number("time-pos");
        Command(core, "frame-step", "1", "mute");
        Until(core, () => core.Flag("pause") && core.Number("time-pos") > origin, "forward frame");
        Require(Math.Abs(core.Number("time-pos") - origin - 1d/24) < .005, "forward step size");
        Command(core, "frame-step", "-1", "seek");
        Until(core, () => core.Flag("pause") && !core.Flag("seeking") &&
            Math.Abs(core.Number("time-pos") - origin) < .005, "backward frame");
        Console.WriteLine("PASS audio controls, subtitle settings and forward/backward frame step");
    }
}
catch (Exception error)
{
    Console.Error.WriteLine($"FAIL {error}");
    return 1;
}

static long Load(MpvClient p, string path, string vo = "null")
{
    Expect(p, "vo", vo);
    Expect(p, "ao", "null");
    Expect(p, "pause", "yes");
    var entry = p.Load(path);
    Require(WaitEvent(p, Event.StartFile).Entry == entry, "start-file entry");
    WaitEvent(p, Event.FileLoaded);
    WaitEvent(p, Event.Restart);
    return entry;
}

static void Seek(MpvClient p, double seconds, string flags)
{
    Command(p, "seek", MpvClient.F(seconds), flags);
    WaitEvent(p, Event.Seek);
    WaitEvent(p, Event.Restart);
    // The H.264 fixture has a one-second GOP. Keyframe seeking can land on either side.
    var position = p.Number("time-pos", -1);
    var valid = flags == "absolute+keyframes"
        ? Math.Abs(position - seconds) <= 1 && Math.Abs(position - Math.Round(position)) < .06
        : Math.Abs(position - seconds) < .06;
    Require(!p.Flag("seeking") && valid, $"seek {seconds} ({flags}) landed at {position}");
}

Bitmap Capture(MpvClient p, string file, string mode, ImageFormat format, int width = 320, int height = 180)
{
    var path = Path.Combine(output, file);
    Command(p, "screenshot-to-file", path, mode);
    var bitmap = new Bitmap(path);
    Require(bitmap.Width == width && bitmap.Height == height && bitmap.RawFormat.Guid == format.Guid,
        $"{file}: got {bitmap.Width}x{bitmap.Height} {bitmap.RawFormat}");
    Require(bitmap.GetPixel(20, 90) != bitmap.GetPixel(200, 90), $"blank image {file}");
    return bitmap;
}

static void Command(MpvClient p, params string[] args)
{
    int code = p.Command(args);
    if (code < 0) throw new InvalidOperationException($"{string.Join(" ", args)} failed: {MpvClient.ErrorText(code)}");
}

static MpvClient.Signal WaitEvent(MpvClient p, Event wanted)
{
    var limit = Environment.TickCount64 + 5000;
    while (Environment.TickCount64 < limit)
    {
        var signal = p.Next(.05);
        if (signal.Id == wanted && signal.Error >= 0) return signal;
        if (signal.Id is Event.Shutdown or Event.EndFile)
            throw new InvalidOperationException($"waiting for {wanted}, got {signal}");
    }
    throw new TimeoutException($"waiting for {wanted}");
}

static void Until(MpvClient p, Func<bool> condition, string message)
{
    var limit = Environment.TickCount64 + 5000;
    while (!condition())
    {
        if (Environment.TickCount64 > limit) throw new TimeoutException(message);
        p.Next(.01);
    }
}

static void Expect(MpvClient p, string key, string expected)
{
    var actual = p.Get(key);
    Require(actual == expected, $"{key} expected '{expected}', got '{actual}'");
}

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static class NativeMethods
{
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern nint LoadLibraryExW(string path, nint file, DllImportSearchPath flags);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern bool IsWindowVisible(nint hwnd);
}
