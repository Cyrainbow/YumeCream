using System.Buffers;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;

namespace AnimeDesk;

// Resolve is a profile-scoped, read-only resolver for this snapshot. Never resolve
// every path while projecting a library. Only visible cells and the preview use it.
internal sealed record GalleryPhoto(string Id,Func<string> Resolve,string Caption,string Details,
    bool Subtitles,bool CanReplay)
{
    internal string ReplayLabel {get;init;}="回到这一刻";
    internal string? VideoPath {get;init;}
    internal Func<GalleryPicture>? Inspect {get;init;}
#if VERIFY
    // Instance-local counters for the optional HD harness. No file identity
    // or path leaves the snapshot, and a normal build has no probe.
    internal Action<string,long,double>? Measure {get;init;}
#endif
}
internal sealed record GalleryTile(string Id,string Section,IReadOnlyList<GalleryPhoto> Versions,
    bool Favorite,double Aspect=0)
{
    internal string SectionKey {get;init;}=Section;
}

internal sealed record GalleryBitmap(BitmapSource Pixels,int Width,int Height)
{
    // The gallery inspector and the backup writer must agree on whether
    // these bytes can actually be displayed. Do not retain the decoded image.
    internal static void CheckBackup(Stream stream)=>Read(stream,256);

    internal static GalleryBitmap Read(Stream stream,int limit=0)
    {
        var info=BitmapFrame.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
        int w=info.PixelWidth,h=info.PixelHeight;
        if(w<1||h<1||(long)w*h>100_000_000)throw new InvalidDataException();
        stream.Position=0;
        var image=new BitmapImage();
        image.BeginInit();
        image.CacheOption=BitmapCacheOption.OnLoad;
        image.StreamSource=stream;
        if(limit>0&&Math.Max(w,h)>limit){
            if(w>=h)image.DecodePixelWidth=limit;
            else image.DecodePixelHeight=limit;
        }
        image.EndInit();
        image.Freeze();
        return new(image,w,h);
    }
}

// No UI object owns an open file. Reads and encodes are limited independently
// of how often the scroll position changes. The content hash, not the capture
// ID, invalidates memory and disk hits even after restoring old timestamps.
internal sealed class GalleryThumbnails(string directory) : IDisposable
{
    internal const long MemoryLimit=48L<<20,DiskLimit=128L<<20;
    readonly SemaphoreSlim workers=new(2);
    readonly object memory=new(),disk=new();
    readonly Dictionary<string,(GalleryBitmap Source,long Used)> cache=[];
    long sequence,bytes;
    int generation;
    bool disposed;
    long diskBytes=-1;
    internal long Bytes{get{lock(memory)return bytes;}}

    internal async Task<GalleryBitmap?> LoadAsync(GalleryPhoto photo,bool blurred,CancellationToken token)
    {
        var version=Volatile.Read(ref generation);
        try{
            await workers.WaitAsync(token).ConfigureAwait(false);
            try{
                return await Task.Run(()=>Load(photo,blurred,version,token),token).ConfigureAwait(false);
            }finally{workers.Release();}
        }catch(OperationCanceledException) when(token.IsCancellationRequested){return null;}
        catch(Exception){return null;} // Unavailable drives, invalid images or stale paths.
    }

    // Already on one of two workers. Read full content in cancellable blocks
    // instead of scheduling thousands of asynchronous reads on a sync stream.
    static string Digest(GalleryPhoto photo,Stream input,CancellationToken token)
    {
#if VERIFY
        var started=System.Diagnostics.Stopwatch.GetTimestamp();
#endif
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer=ArrayPool<byte>.Shared.Rent(128*1024);
        try{
            while(true){
                token.ThrowIfCancellationRequested();
                int n=input.Read(buffer,0,buffer.Length);
                if(n==0)return Convert.ToHexString(hash.GetHashAndReset());
                hash.AppendData(buffer,0,n);
            }
        }finally{
            ArrayPool<byte>.Shared.Return(buffer,clearArray:true);
#if VERIFY
            photo.Measure?.Invoke("hash",input.Position,System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
#endif
        }
    }

    GalleryBitmap? Load(GalleryPhoto photo,bool blurred,int version,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var input=File.OpenRead(photo.Resolve());
        var id=Digest(photo,input,token);
        token.ThrowIfCancellationRequested();
        string key=blurred?"mask-"+id:id;
        lock(memory){
            if(disposed)return null;
            if(generation==version&&cache.TryGetValue(key,out var hit)){
                cache[key]=(hit.Source,++sequence);
#if VERIFY
                photo.Measure?.Invoke("memory",0,0);
#endif
                return hit.Source;
            }
        }
        // A protected cell is never assigned a clear thumbnail, even for one frame.
        var image=blurred?null:FromDisk(id);
#if VERIFY
        photo.Measure?.Invoke(image==null?"decode":"disk",0,0);
#endif
        if(image==null){
            input.Position=0;
            image=GalleryBitmap.Read(input,blurred?6:512);
            token.ThrowIfCancellationRequested();
            if(!blurred)Store(id,image.Pixels,version);
        }
        lock(memory){
            if(disposed)return null;
            // Manual purge during a read suppresses all cache updates, not the
            // cell itself. Already visible images need not be loaded a second time.
            if(version!=generation)return image;
            if(cache.TryGetValue(key,out var existing))return existing.Source;
            bytes+=Cost(image.Pixels);
            cache[key]=(image,++sequence);
            while(cache.Count>384||bytes>MemoryLimit){
                var first=cache.MinBy(pair=>pair.Value.Used);
                bytes-=Cost(first.Value.Source.Pixels);
                cache.Remove(first.Key);
            }
        }
        return image;
    }

    static long Cost(BitmapSource image)=>(long)image.PixelWidth*image.PixelHeight*Math.Max(4,(image.Format.BitsPerPixel+7)/8);
    string FileName(string id)=>Path.Combine(directory,"v1-"+id+".thumb");
    bool SafeFolder()=>Directory.Exists(directory)&&!File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint);

    GalleryBitmap? FromDisk(string id)
    {
        try{
            var path=FileName(id);
            if(!SafeFolder()||!File.Exists(path)||File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))return null;
            using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            return GalleryBitmap.Read(input,512);
        }catch(Exception){return null;}
    }

    IEnumerable<FileInfo> Files()=>new DirectoryInfo(directory).EnumerateFiles("v1-*.thumb")
        .Where(f=>f.Name.Length==73&&f.Name.AsSpan(3,64).IndexOfAnyExcept("0123456789ABCDEF")<0
            &&!f.Attributes.HasFlag(FileAttributes.ReparsePoint));

    void Store(string id,BitmapSource image,int version)
    {
        try{
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var content=new MemoryStream();
            encoder.Save(content);
            lock(disk){
                if(version!=Volatile.Read(ref generation))return;
                Directory.CreateDirectory(directory);
                if(!SafeFolder()||File.Exists(FileName(id)))return;
                if(diskBytes<0)diskBytes=Files().Sum(f=>f.Length);
                if(diskBytes+content.Length>DiskLimit){
                    foreach(var f in Files().OrderBy(f=>f.LastWriteTimeUtc)){
                        var size=f.Length;
                        f.Delete();
                        diskBytes-=size;
                        if(diskBytes<DiskLimit*0.85)break;
                    }
                }
                using var output=new FileStream(FileName(id),FileMode.CreateNew,FileAccess.Write,FileShare.None);
                content.WriteTo(output);
                diskBytes+=content.Length;
            }
        }catch(Exception){lock(disk)diskBytes=-1;} // A read-only or full cache must not hide the original.
    }

    void Reset(bool closing)
    {
        lock(memory){
            disposed|=closing;
            Interlocked.Increment(ref generation);
            cache.Clear();
            bytes=0;
        }
    }

    internal Task ClearAsync()
    {
        Reset(false);
        return Task.Run(()=>{
            lock(disk){
                if(!Directory.Exists(directory))return;
                if(!SafeFolder())throw new IOException("缩略图目录不可用");
                diskBytes=-1;
                foreach(var file in Files())file.Delete();
            }
        });
    }

    public void Dispose()=>Reset(true);
}
