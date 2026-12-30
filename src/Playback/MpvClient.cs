using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace AnimeDesk;

/// <summary>Single-thread ownership. Commands are passed as argv, never as interpolated mpv scripts.</summary>
internal sealed class MpvClient : IDisposable
{
    const string Lib = "libmpv-2.dll";
    [DllImport(Lib)] static extern nint mpv_create();
    [DllImport(Lib)] static extern int mpv_initialize(nint handle);
    [DllImport(Lib)] static extern void mpv_terminate_destroy(nint handle);
    [DllImport(Lib)] static extern nint mpv_wait_event(nint handle, double timeout);
    [DllImport(Lib)] static extern nint mpv_get_property_string(nint handle, string name);
    [DllImport(Lib)] static extern void mpv_free(nint data);
    [DllImport(Lib)] static extern int mpv_set_option_string(nint handle, string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
    [DllImport(Lib)] static extern int mpv_command(nint handle, [In] nint[] args);
    [DllImport(Lib)] static extern int mpv_command_async(nint handle, ulong token, [In] nint[] args);
    [DllImport(Lib)] static extern int mpv_command_ret(nint handle, [In] nint[] args, out Node result);
    [DllImport(Lib)] static extern void mpv_free_node_contents(ref Node result);
    [DllImport(Lib)] static extern nint mpv_error_string(int error);
    [StructLayout(LayoutKind.Sequential)]
    struct RawEvent { public int Id, Error; public ulong Token; public nint Data; }
    [StructLayout(LayoutKind.Sequential)]
    struct Node { public long Value; public int Format; }
    [StructLayout(LayoutKind.Sequential)]
    struct NodeList { public int Count; public nint Values, Keys; }
    internal enum Event { None=0, Shutdown=1, Reply=5, StartFile=6, EndFile=7, FileLoaded=8, Seek=20, Restart=21 }
    internal enum EndReason { Error=4 }
    internal readonly record struct Signal(Event Id, EndReason Reason = default, int Error = 0, long Entry = 0, ulong Token = 0);
    nint _handle;
    // Subtitle batches count up from one. Individually awaited commands count
    // down and finish on the same event pump, never on a second decoder thread.
    ulong _nextReply=ulong.MaxValue;
    readonly Dictionary<ulong,TaskCompletionSource<int>> _replies=new();
    internal static string F(double number) => number.ToString("0.#####", CultureInfo.InvariantCulture);
    static void Check(int code, string operation)
    {
        if (code < 0) throw new InvalidOperationException($"{operation} · {ErrorText(code)}");
    }
    internal static string ErrorText(int code) => Marshal.PtrToStringUTF8(mpv_error_string(code)) ?? "";

    internal MpvClient(nint host, bool software = false, bool silent = false, bool preview = false)
    {
        _handle = mpv_create();
        if (_handle == 0) throw new InvalidOperationException("播放器启动失败");
        try
        {
            void Option(string name, string value) => Check(mpv_set_option_string(_handle, name, value), name);
            Option("config", "no");
            // mpv omits these options entirely when script engines are compiled out.
            // On builds with scripting, disabling them must still succeed.
            const int OptionNotFound = -5; // MPV_ERROR_OPTION_NOT_FOUND
            foreach (var key in new[] { "load-scripts", "ytdl", "osc" })
            {
                int status = mpv_set_option_string(_handle, key, "no");
                if (status != OptionNotFound) Check(status, key);
            }
            foreach (var key in new[] { "input-vo-keyboard",
                "input-default-bindings", "terminal", "save-position-on-quit", "audio-file-auto", "sub-auto",
                "ordered-chapters", "gpu-shader-cache", "load-unsafe-playlists", "resume-playback",
                "access-references", "autoload-files" })
                Option(key, "no");
            Option("osd-level", "0");
            Option("pause", "yes");
            Option("keep-open", "yes");
            Option("alang", "jpn,ja");
            Option("slang", "zh-Hans,zho,chi,zh");
            Option("audio-pitch-correction", "yes");
            if (silent) Option("ao", "null");
            if (preview)
            {
                Option("vo", "null");
                Option("audio", "no");
                Option("sub", "no");
                Option("vd-lavc-threads", "2");
                Option("demuxer-readahead-secs", "0");
                Option("screenshot-format", "jpg");
            }
            else
            {
                Option("wid", host.ToString(CultureInfo.InvariantCulture));
                Option("vo", "gpu-next");
                Option("gpu-api", "d3d11");
                Option("gpu-context", "d3d11");
                Option("hwdec", software ? "no" : "auto");
                Option("screenshot-format", "png");
                Option("screenshot-png-compression", "1");
            }
            Check(mpv_initialize(_handle), "播放器初始化");
        }
        catch { Dispose(); throw; }
    }
    internal string Get(string name)
    {
        if (_handle == 0) return "";
        var value = mpv_get_property_string(_handle, name);
        if (value == 0) return "";
        try { return Marshal.PtrToStringUTF8(value) ?? ""; }
        finally { mpv_free(value); }
    }
    internal double Number(string name, double fallback = 0) =>
        double.TryParse(Get(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : fallback;
    internal bool Flag(string name) => Get(name) == "yes";
    internal int Command(params string[] argv) => Run(argv, false, out _);
    internal int CommandAsync(ulong token, params string[] argv) => Run(argv, false, out _, token);
    internal Task<int> CommandWithReplyAsync(params string[] argv)
    {
        var token=_nextReply--;
        int result=CommandAsync(token,argv);
        if(result<0)return Task.FromResult(result);
        var reply=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        _replies.Add(token,reply);
        return reply.Task;
    }
    int Run(string[] argv, bool wantsResult, out Node result, ulong? token = null)
    {
        result = default;
        if (_handle == 0) return -1;
        var args = new nint[argv.Length + 1];
        try
        {
            for (int i = 0; i < argv.Length; i++) args[i] = Marshal.StringToCoTaskMemUTF8(argv[i]);
            if (token.HasValue) return mpv_command_async(_handle, token.Value, args);
            return wantsResult ? mpv_command_ret(_handle, args, out result) : mpv_command(_handle, args);
        }
        finally { foreach (var p in args) if (p != 0) Marshal.FreeCoTaskMem(p); }
    }
    internal void Set(string key, string value) => Command("set", key, value);
    internal void Set(string key, double value) => Set(key, F(value));
    internal void Set(string key, bool value) => Set(key, value ? "yes" : "no");
    internal long Load(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Contains('\0') || path.Contains("://", StringComparison.Ordinal) ||
            path.StartsWith(@"\\.\", StringComparison.Ordinal))
            throw new InvalidOperationException("只能播放本地文件或已连接的共享目录");
        var code = Run(["loadfile", path, "replace"], true, out var result);
        try
        {
            Check(code, "无法打开视频");
            if (result.Format == 8 /* MPV_FORMAT_NODE_MAP */ && result.Value != 0)
            {
                var list = Marshal.PtrToStructure<NodeList>((nint)result.Value);
                for (int i = 0; i < list.Count; i++)
                {
                    var key = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(list.Keys, i * nint.Size));
                    if (key != "playlist_entry_id") continue;
                    var id = Marshal.PtrToStructure<Node>(list.Values + i * Marshal.SizeOf<Node>());
                    if (id.Format == 4 /* MPV_FORMAT_INT64 */ && id.Value > 0) return id.Value;
                }
            }
            throw new InvalidOperationException("无法识别播放器的加载任务");
        }
        finally { mpv_free_node_contents(ref result); }
    }
    internal Signal Next(double timeout = 0)
    {
        if (_handle == 0) return default;
        var msg = Marshal.PtrToStructure<RawEvent>(mpv_wait_event(_handle, timeout));
        var evt = (Event)msg.Id;
        if (evt == Event.Reply) {
            if(_replies.Remove(msg.Token,out var reply))reply.TrySetResult(msg.Error);
            return new(evt, Error: msg.Error, Token: msg.Token);
        }
        if (evt == Event.StartFile && msg.Data != 0)
            return new(evt, Entry: Marshal.ReadInt64(msg.Data));
        if (evt == Event.EndFile && msg.Data != 0)
            return new(evt, (EndReason)Marshal.ReadInt32(msg.Data), Marshal.ReadInt32(msg.Data, 4), Marshal.ReadInt64(msg.Data, 8));
        return new(evt, Error: msg.Error);
    }
    public void Dispose()
    {
        var p = Interlocked.Exchange(ref _handle, 0);
        if(p==0)return;
        try { mpv_terminate_destroy(p); }
        finally {
            // The window has stopped polling. Release staging files only
            // once the native encoders can no longer be using them.
            foreach(var reply in _replies.Values)reply.TrySetResult(-1);
            _replies.Clear();
        }
    }
}
