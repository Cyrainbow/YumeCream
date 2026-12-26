#if PUBLIC_EDITION
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace AnimeDesk;

/// <summary>
/// User-acquired playback support. No search in the working directory, PATH,
/// portable data, backups or folder containing the application.
/// </summary>
internal static class LocalPlayerCore
{
    const string Library = "libmpv-2.dll";
    internal const string DownloadUrl = "https://github.com/shinchiro/mpv-winbuild-cmake/releases/download/20261210/mpv-dev-x86_64-20261210-git-afd386480c.7z";
    sealed record Part(string Name, long Size, string Hash);
    static readonly Part Archive = new("download.7z", 32156873, "9F7CB0C52E4E1297AA5AB2E33FE59273B81646A8D93B9361042D8D4C875D3AF5");
    static readonly Part[] Single = [
        new(Library, 123267584, "0CDEA144D82472C0FA7B74E6184D30CBEA123D2BCAD9F4F8DEC9BDED4FCCB62A")
    ];
    // The known local build is optional. Neither a selected manifest nor files
    // next to the selected DLL can extend this list or change a digest.
    static readonly Part[] Local = [
        new("avcodec-63.dll", 17626112, "285183142C6DBE7E91BAFD24F3363A3130F2F000CA1269E708757D368A56E59A"),
        new("avfilter-12.dll", 6305792, "3F849829472AA6F83FCB319CE8F72FFDEA6F0CDBF5F51DE2AE53F31EFF182FD3"),
        new("avformat-63.dll", 1756672, "3F66EB6E470ECC3ED5520B912117B94D045D6DC0B777558D09A26F3B83B9D49A"),
        new("avutil-61.dll", 1084928, "FC0CF7E72E85CEB2355147BA2CC2D102B9EF15E871C8719930BFED8243FC96FE"),
        new("libass-9.dll", 345174, "CB2B46133B3BD9630384148BD7229E987AF9703208D4329FC2215F4170B8DC6B"),
        new("libbrotlicommon.dll", 139131, "6B8455686657435BDC1F254F90FE3B9BB49B89063CB91948E06482F989ED17A7"),
        new("libbrotlidec.dll", 59682, "AE012261A83BB52FC12FC661AC40F5DAF87929E28267FE906228CE8BEC1B9174"),
        new("libbz2-1.dll", 107741, "1790BF6473C9D48DB14C1F0EE8124142327556D281299EA2A72EE361118EE01A"),
        new("libdav1d-7.dll", 1928165, "4F58C005ECC51DD689FCA1670ED7FBCC090ABC6C424BABC30CA3A186E699B960"),
        new("libdovi.dll", 1435027, "255DFD14064465C5EC0B209E5B76D71DC38BAEB123B9EA03600C5848474D70E2"),
        new("libexpat-1.dll", 246931, "97819CB50D47DA017DB6EAE9B91587AD0A8FAEDB261D0AAA6863BF7DCEEE1DB5"),
        new("libfontconfig-1.dll", 505218, "D3C21C68A989E738E23516C3460F73DB7C21E03C9A3A022457A0C49DB1B2EA7D"),
        new("libfreetype-6.dll", 808305, "19604DDE573CBB8A13053FC231EEE99B91CD972E0E9A3E1465F44AD6985E83EE"),
        new("libfribidi-0.dll", 153053, "4C775E98B38991C93AFFAF71F088306B37FD2C0D94FF8A90C4906DB4669746C9"),
        new("libgcc_s_seh-1.dll", 142827, "8F02112916A37B44DD19D9D4BE0DBC226525A2692B77910EA087BC2A4C300CBB"),
        new("libglib-2.0-0.dll", 1562972, "841A02E44D6AE50F052F1F5540A7180988AFFE0DEAE0BE7F2CB496CBC51D830E"),
        new("libgraphite2.dll", 167857, "93953E4744BCFCE9A7BC439B956544BC213095CB1349C3602A58370F32B25C18"),
        new("libharfbuzz-0.dll", 1945209, "E228D8FE0C5AFE204032F2D9A3BB948893CE9734AC55C4255B73C428CEACE7C5"),
        new("libiconv-2.dll", 1139262, "9824E9F78E76AD513E5BA0D697C60DE2FB24A21C20922BC2F918C86998A08CAB"),
        new("libintl-8.dll", 298164, "0E5A178731E6BE6D115442A6ADE3DF7F03265CD1FC4338F8B6F86A8001CBF582"),
        new("liblcms2-2.dll", 451042, "54CE5A43219A39A52EAFD10F40180F75B659DDA59C40204795D9BE13350055A2"),
        new("libmpv-2.dll", 3324592, "DC3BED3E16A9D810D6CA89A153F8CF740B81D4D03FB8039CFFCF53BC15E416DC"),
        new("libpcre2-8-0.dll", 687048, "941418215175856C45D835207D5B87615A0B6BA1C356B521B4A25EB7B92C67A4"),
        new("libplacebo-387.dll", 1328772, "EBDC2D898EE396DB8F342427F77A0AF59B0823F853001EEDEFC801F05BD791B3"),
        new("libpng16-16.dll", 254777, "28DB7A8C6FCC579CE621729D27F1952324CD3A2B4E24DA121611BB586346E732"),
        new("libshaderc_shared.dll", 10764694, "9B8531FB116297ECBD0113499C4DF4821682F76CCD9381FD4E9E900802AD9A18"),
        new("libspirv-cross-c-shared.dll", 3576628, "A800139851D816A992DD2F39362E909674E9EEEEFF37DF3A40005DBC0C481A1D"),
        new("libstdc++-6.dll", 2659194, "E12F2ABDAD21CD8AF39B2FD18C7B4A4965CB3359576761B4515A09456157971E"),
        new("libunibreak-7.dll", 141442, "F1F4BB5B5BB3DBF8D142DF3012F13E4B5B0246565496D43718A6F33321E96283"),
        new("libwinpthread-1.dll", 73341, "8AEA76A1541FA76FAF73B2C44EEB718DACD988D05C5C6970761A5C4EF94B776C"),
        new("libz-1.dll", 147130, "95CFF90B9096E42749BA2B3394AA33D7D8AD49E02F467B8C4E741C6406BB291D"),
        new("swresample-7.dll", 180736, "29D8FF6C23C2CFB1C04E920D09284CE961A453DA6C51A94A137D7EB422062B85"),
        new("swscale-10.dll", 2286080, "4EAF21E5DE0F15F3F33DA262AF8208F9BE080CA492357CD62E98E291C4CE968D"),
        new("vulkan-1.dll", 631694, "B475E2B0F4AB0E15B9C3098FEB433DA68B27F1D898E1B47E049611F9DDF19C9E"),
        new("zlib1.dll", 189299, "768EA55978163BA5BBDF311E7D8A4BB88C1C268109A969121A62897F10A40DFE"),
    ];
    static readonly SemaphoreSlim Installing = new(1, 1);
    static readonly object Loading = new();
    static nint handle;
#if VERIFY && LOCAL_CORE_TEST
    internal static readonly string AppData = Path.Combine(AppContext.BaseDirectory, "verification-" + Guid.NewGuid().ToString("N"));
#elif VERIFY
    static readonly string AppData = Path.Combine(AppContext.BaseDirectory, "verification-local");
#else
    static readonly string AppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
#endif

    [ModuleInitializer]
    internal static void Register()
    {
        NativeLibrary.SetDllImportResolver(typeof(LocalPlayerCore).Assembly, (name, _, _) =>
        {
            if (!name.Equals(Library, StringComparison.OrdinalIgnoreCase)) return 0;
            var loaded = Volatile.Read(ref handle);
            return loaded != 0 ? loaded : throw new DllNotFoundException("请先配置播放组件。");
        });
    }

    static bool LocalPath(string path) =>
        Path.IsPathFullyQualified(path) && char.IsAsciiLetter(path[0]) && path[1] == ':' &&
        new DriveInfo(Path.GetPathRoot(path)!).DriveType is DriveType.Fixed or DriveType.Removable;

    static bool DirectorySafe(string path) =>
        Directory.Exists(path) && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    static string Root(bool create)
    {
        if (!LocalPath(AppData)) throw new IOException("请将播放组件保存在本机磁盘。");
        var path = AppData;
        foreach (var part in new[] { "", "YumeCream", "Playback" })
        {
            path = Path.Combine(path, part);
            if (create) Directory.CreateDirectory(path);
            if (!DirectorySafe(path)) throw new IOException("播放组件目录不可用。");
        }
        return path;
    }

    static bool Regular(string path, long size)
    {
        var info = new FileInfo(path);
        return info.Exists && info.Length == size && !info.Attributes.HasFlag(FileAttributes.ReparsePoint);
    }

    // Each import writes a new generation. The sole commit point is the
    // atomic replacement of the selector, never an overwrite of a loaded DLL.
    static (string Folder, Part[] Parts)? Selected(string root)
    {
        string marker = Path.Combine(root, "active");
        if (!Regular(marker, 33)) return null;
        using var input = File.OpenRead(marker);
        Span<byte> bytes = stackalloc byte[33];
        input.ReadExactly(bytes);
        var id = System.Text.Encoding.ASCII.GetString(bytes);
        if (id[0] is not ('s' or 'y') || !Guid.TryParseExact(id.AsSpan(1), "N", out _)) return null;
        return (Path.Combine(root, id), id[0] == 's' ? Single : Local);
    }

    static bool Complete(string folder, Part[] parts) =>
        DirectorySafe(folder) &&
        Directory.EnumerateFileSystemEntries(folder).Take(parts.Length + 1).Count() == parts.Length &&
        parts.All(p => Regular(Path.Combine(folder, p.Name), p.Size));

    // A cheap settings-page hint only. Never authorize executable loading here.
    internal static bool IsReady
    {
        get
        {
            try { return Selected(Root(false)) is var (folder, parts) && Complete(folder, parts); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    static extern nint LoadLibraryExW(string path, nint file, DllImportSearchPath flags);

    internal static bool TryLoad(out string error)
    {
        lock (Loading)
        {
            error = "";
            if (handle != 0) return true;
            var held = new List<FileStream>();
            try
            {
                if (Selected(Root(false)) is not (var folder, var parts) || !Complete(folder, parts))
                {
                    error = "请先配置播放组件。";
                    return false;
                }
                // Keep all files open without delete/write sharing through LoadLibraryExW.
                foreach (var part in parts)
                {
                    var file = File.OpenRead(Path.Combine(folder, part.Name));
                    held.Add(file);
                    if (file.Length != part.Size || Convert.ToHexString(SHA256.HashData(file)) != part.Hash)
                        throw InvalidCore();
                }
                var flags = DllImportSearchPath.System32;
                if (parts == Local) flags |= DllImportSearchPath.UseDllDirectoryForDependencies;
                var loaded = LoadLibraryExW(Path.Combine(folder, Library), 0, flags);
                if (loaded == 0)
                {
                    int code = Marshal.GetLastWin32Error();
                    error = parts == Single && !File.Exists(Path.Combine(Environment.SystemDirectory, "vulkan-1.dll"))
                        ? "缺少 Vulkan 运行库。请更新显卡驱动，或导入本机自编组件。"
                        : $"播放组件未能加载，请重新配置。系统代码 {code}";
                    return false;
                }
                // The import resolver and seek-preview workers share this handle
                // for the lifetime of the process. A change takes effect on restart.
                Volatile.Write(ref handle, loaded);
                return true;
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or CryptographicException)
            {
                error = e is InvalidDataException ? e.Message : "播放组件不可用，请重新配置。";
                return false;
            }
            finally { foreach (var file in held) file.Dispose(); }
        }
    }

    static InvalidDataException InvalidCore() => new("播放组件校验未通过。请使用指定版本的原始压缩包或完整的本机自编组件。");

    internal static Task DownloadAsync(IProgress<int> progress, CancellationToken token) =>
        DownloadAsync(progress, token, true, null);

    internal static Task DownloadAsync(IProgress<int> progress, CancellationToken token, bool useProxy, IWebProxy? proxy) =>
        Task.Run(() => Install(null, progress, token, useProxy, proxy), token);

    internal static Task ImportAsync(string file, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        return Task.Run(() => Install(file, null, token, false, null), token);
    }

    static async Task Install(string? file, IProgress<int>? progress, CancellationToken token, bool useProxy, IWebProxy? proxy)
    {
        await Installing.WaitAsync(token);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            var ct = deadline.Token;
            ct.ThrowIfCancellationRequested();
            var root = Root(true);
            bool archive = file == null || Path.GetExtension(file).Equals(".7z", StringComparison.OrdinalIgnoreCase);
            if (file != null && (!LocalPath(file) || !DirectorySafe(Path.GetDirectoryName(file)!) ||
                (!archive && !Path.GetFileName(file).Equals(Library, StringComparison.OrdinalIgnoreCase))))
                throw InvalidCore();
            var parts = archive || Regular(file!, Single[0].Size) ? Single : Local;
            var id = (parts == Single ? "s" : "y") + Guid.NewGuid().ToString("N");
            string folder = Path.Combine(root, id), pending = folder + ".new";
            if (Directory.Exists(folder)) throw new IOException("无法创建播放组件目录。");
            Directory.CreateDirectory(folder);
            bool committed = false;
            try
            {
                if (!DirectorySafe(folder)) throw InvalidCore();
                if (archive)
                {
                    if (file == null) await Download(folder, progress!, ct, useProxy, proxy);
                    else await Copy(file, folder, Archive, ct);
                    await Extract(folder, progress, ct);
                    File.Delete(Path.Combine(folder, Archive.Name));
                }
                else
                {
                    foreach (var part in parts)
                        await Copy(Path.Combine(Path.GetDirectoryName(file!)!, part.Name), folder, part, ct);
                }
                if (!Complete(folder, parts)) throw InvalidCore();
                using (var marker = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    marker.Write(System.Text.Encoding.ASCII.GetBytes(id));
                    marker.Flush(true);
                }
                (string Folder, Part[] Parts)? old;
                lock (Loading)
                {
                    ct.ThrowIfCancellationRequested();
                    old = Selected(root);
                    File.Move(pending, Path.Combine(root, "active"), true);
                    committed = true;
                }
                progress?.Report(100);
                if (old is (var previous, var prior) && previous != folder)
                    Discard(previous, prior, true);
            }
            finally
            {
                if (!committed)
                {
                    Discard(folder, parts, false);
                    try { File.Delete(pending); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("播放组件获取超时。可稍后重试或从本机导入。");
        }
        finally { Installing.Release(); }
    }

    static void Discard(string folder, Part[] parts, bool previous)
    {
        try
        {
            if (!DirectorySafe(folder)) return;
            if (previous)
            {
                // Never clean up a folder containing unexpected or replaced files.
                if (!Complete(folder, parts)) return;
                foreach (var p in parts)
                {
                    using var f = File.OpenRead(Path.Combine(folder, p.Name));
                    if (Convert.ToHexString(SHA256.HashData(f)) != p.Hash) return;
                }
            }
            else File.Delete(Path.Combine(folder, Archive.Name));
            foreach (var part in parts) File.Delete(Path.Combine(folder, part.Name));
            Directory.Delete(folder, false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static async Task Copy(string file, string folder, Part part, CancellationToken token)
    {
        if (!Regular(file, part.Size)) throw InvalidCore();
        await using var src = File.OpenRead(file);
        await Receive(src, folder, part, null, token);
    }

    static async Task Receive(Stream input, string folder, Part part, IProgress<int>? progress, CancellationToken token)
    {
        await using var dest = new FileStream(Path.Combine(folder, part.Name), FileMode.CreateNew,
            FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[65536];
        long total = 0;
        int last = -1;
        while (true)
        {
            int count = await input.ReadAsync(buffer, token);
            if (count == 0) break;
            total += count;
            if (total > part.Size) throw InvalidCore();
            hash.AppendData(buffer, 0, count);
            await dest.WriteAsync(buffer.AsMemory(0, count), token);
            int value = part == Archive ? (int)(total * 85 / part.Size) : 85 + (int)(total * 14 / part.Size);
            if (value != last) progress?.Report(value);
            last = value;
        }
        if (total != part.Size || Convert.ToHexString(hash.GetHashAndReset()) != part.Hash) throw InvalidCore();
        dest.Flush(true);
    }

    // Validate every redirect ourselves. Never send cookies, credentials, or an
    // authenticated GitHub API request, and never forward the signed link to logs.
    internal static bool Allowed(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
        uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 &&
        (uri.AbsoluteUri == DownloadUrl ||
            uri.IdnHost is "release-assets.githubusercontent.com" or "objects.githubusercontent.com");

    // Retain the user's system proxy routing without accepting credentials
    // supplied by an environment proxy URL or changing global proxy settings.
    internal sealed class AnonymousRoute(IWebProxy route) : IWebProxy
    {
        public ICredentials? Credentials { get => null; set => throw new NotSupportedException(); }
        public bool IsBypassed(Uri destination) => route.IsBypassed(destination);
        public Uri? GetProxy(Uri destination)
        {
            var proxy = route.GetProxy(destination);
            return proxy == null || proxy.UserInfo.Length == 0
                ? proxy : new UriBuilder(proxy) { UserName = "", Password = "" }.Uri;
        }
    }

    static async Task Download(string folder, IProgress<int> progress, CancellationToken token, bool useProxy, IWebProxy? proxy)
    {
        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, Credentials = null,
            UseProxy = useProxy, Proxy = useProxy ? new AnonymousRoute(proxy ?? HttpClient.DefaultProxy) : null,
            DefaultProxyCredentials = null,
            AutomaticDecompression = DecompressionMethods.None, ActivityHeadersPropagator = null,
            ConnectTimeout = TimeSpan.FromSeconds(20)
        };
        using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("YumeCream/" + typeof(LocalPlayerCore).Assembly.GetName().Version);
        var uri = new Uri(DownloadUrl);
        progress.Report(0);
        for (int i = 0; i < 4 && Allowed(uri); i++)
        {
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                var next = response.Headers.Location;
                if (next == null) break;
                uri = new Uri(uri, next);
                continue;
            }
            if (response.StatusCode != HttpStatusCode.OK) break;
            if (response.Content.Headers.ContentLength is long size && size != Archive.Size) throw InvalidCore();
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            await Receive(stream, folder, Archive, progress, token);
            return;
        }
        throw new HttpRequestException("暂时无法获取播放组件。请检查网络或从本机导入。");
    }

    static async Task Extract(string folder, IProgress<int>? progress, CancellationToken token)
    {
        string archive = Path.Combine(folder, Archive.Name);
        string tar = Path.Combine(Environment.SystemDirectory, "tar.exe");
        if (!File.Exists(tar)) throw new IOException("系统不支持解包。请手动解压后选择 libmpv-2.dll。");
        // Recheck the on-disk archive and keep its bytes read-only for tar.
        using var input = File.OpenRead(archive);
        if (input.Length != Archive.Size || Convert.ToHexString(await SHA256.HashDataAsync(input, token)) != Archive.Hash)
            throw InvalidCore();
        var start = new ProcessStartInfo(tar)
        {
            WorkingDirectory = Environment.SystemDirectory, UseShellExecute = false,
            CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add("-xOf");
        start.ArgumentList.Add(archive);
        start.ArgumentList.Add(Library);
        using var process = Process.Start(start) ?? throw InvalidCore();
        void Stop()
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        using var cancel = token.Register(Stop);
        var drain = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try
        {
            await Receive(process.StandardOutput.BaseStream, folder, Single[0], progress, token);
            await process.WaitForExitAsync(token);
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw InvalidCore();
        }
        finally
        {
            Stop();
            await process.WaitForExitAsync();
            await drain;
            token.ThrowIfCancellationRequested();
        }
    }
}
#endif
