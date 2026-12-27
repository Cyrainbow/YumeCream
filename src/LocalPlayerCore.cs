using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace AnimeDesk;

/// <summary>The application and its seek previews share one verified, process-lifetime mpv handle.</summary>
internal static class LocalPlayerCore
{
    const string Library = "libmpv-2.dll";
    internal const string Manifest = "YumeCream.PlaybackManifest";
    const string Missing = "播放器文件不完整，请重新安装 YumeCream 或完整解压便携包。";
    const string Damaged = "播放器文件校验失败，请重新安装 YumeCream 或重新解压便携包。";
    static readonly object Gate = new();
    static Task<(bool Loaded,string Error)>? loading;
    static nint handle;
    internal static bool IsLoaded => Volatile.Read(ref handle)!=0;

    // Installing the resolver does no I/O. In particular a missing core cannot
    // trigger the usual search in the working directory or the user's PATH.
    [ModuleInitializer]
    internal static void Register()
    {
        NativeLibrary.SetDllImportResolver(typeof(LocalPlayerCore).Assembly,(name,_,_)=>{
            if(!name.Equals(Library,StringComparison.OrdinalIgnoreCase))return 0;
            var loaded=Volatile.Read(ref handle);
            return loaded!=0 ? loaded : throw new DllNotFoundException(Missing);
        });
    }

    internal static Task<(bool Loaded,string Error)> LoadAsync()
    {
        if(IsLoaded)return Task.FromResult((true,""));
        lock(Gate){
            if(IsLoaded)return Task.FromResult((true,""));
            if(loading is not {IsCompleted:false})loading=Task.Run(Load);
            return loading;
        }
    }

    [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode,SetLastError=true)]
    static extern nint LoadLibraryExW(string path,nint file,DllImportSearchPath flags);

    static (bool Loaded,string Error) Load()
    {
        var held=new List<FileStream>();
        try{
            // Trust the manifest embedded by the build, never an adjacent JSON
            // file. A new native build supplies its own hashes without code edits.
            using var resource=typeof(LocalPlayerCore).Assembly.GetManifestResourceStream(Manifest);
            if(resource==null)return (false,Missing);
            using var data=JsonDocument.Parse(resource);
            if(!data.RootElement.TryGetProperty("files",out var files) || files.ValueKind!=JsonValueKind.Object ||
               !files.TryGetProperty(Library,out _))return (false,Missing);
            var folder=AppContext.BaseDirectory;
            foreach(var part in files.EnumerateObject()){
                var name=part.Name;
                if(!name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)||Path.GetFileName(name)!=name||
                   name.Contains(':')||part.Value.ValueKind!=JsonValueKind.String)return (false,Damaged);
                var path=Path.Combine(folder,name);
                var info=new FileInfo(path);
                if(!info.Exists)return (false,Missing);
                if(info.Attributes.HasFlag(FileAttributes.ReparsePoint))return (false,Damaged);
                // Hold every file without write/delete sharing until the entire
                // native dependency graph has been loaded by Windows.
                var file=File.OpenRead(path);
                held.Add(file);
                if(!Convert.ToHexString(SHA256.HashData(file)).Equals(part.Value.GetString(),StringComparison.OrdinalIgnoreCase))
                    return (false,Damaged);
            }
            var loaded=LoadLibraryExW(Path.Combine(folder,Library),0,
                DllImportSearchPath.System32|DllImportSearchPath.UseDllDirectoryForDependencies);
            if(loaded==0)return (false,$"无法加载内置播放器，请重新安装或完整解压 YumeCream。系统代码 {Marshal.GetLastWin32Error()}");
            Volatile.Write(ref handle,loaded);
            return (true,"");
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){return (false,Missing);}
        catch(Exception e) when(e is JsonException or CryptographicException or ArgumentException){return (false,Damaged);}
        finally{foreach(var file in held)file.Dispose();}
    }
}
