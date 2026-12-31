using System.IO;
using System.Security.Cryptography;

namespace AnimeDesk;

// Own only the new files created by this operation. A copied picture is never
// published with a partial payload. Migration leaves all previous files intact.
internal sealed class GalleryCopies(string profile,string storageRoot,CancellationToken token)
{
    readonly List<(string File,byte[] Digest)> created=[];
    readonly List<(string File,string Safety,byte[] Digest)> retained=[];

    internal void EnsureDestination()
    {
        var shots=GalleryPaths.Shots(profile,storageRoot);
        if(storageRoot!=""){
            if(!Directory.Exists(storageRoot))throw new IOException("图片位置不可用，请重新连接磁盘。");
            var prefix=Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile))+Path.DirectorySeparatorChar;
            if(Path.GetFullPath(shots).StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
                throw new IOException("请选择资料目录以外的位置，或使用默认位置。");
        }
        Directory.CreateDirectory(shots);
        GalleryPaths.CheckLocal(shots);
    }

    internal string Publish(string source,Action<string>? validate=null)
    {
        string extension=Path.GetExtension(source).ToLowerInvariant();
        string relative="shots/gallery/"+Guid.NewGuid().ToString("N")+extension;
        string destination=GalleryPaths.Resolve(profile,storageRoot,relative);
        string directory=Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(directory);
        GalleryPaths.CheckLocal(directory);
        string draft=destination+".tmp";
        var digest=Copy(source,draft);
        try{
            validate?.Invoke(draft);
            token.ThrowIfCancellationRequested();
            File.Move(draft,destination);
            created.Add((destination,digest));
        }finally{CleanDraft(draft);}
        return relative;
    }

    internal void Preserve(string source)
    {
        var safety=source+"."+Guid.NewGuid().ToString("N")+".recover";
        retained.Add((source,safety,Copy(source,safety)));
    }

    internal void Recycle(Action<string> recycle)
    {
        foreach(var (path,_,digest) in retained){
            token.ThrowIfCancellationRequested();
            GalleryPaths.CheckLocal(path);
            // A later file in a batch may have changed while making the other
            // safety copies. Do not send a replacement or a directory to Shell.
            using(var current=File.OpenRead(path)){
                if(!SHA256.HashData(current).SequenceEqual(digest))throw new IOException("图片内容已变化，已停止删除。");
            }
            recycle(path);
            if(File.Exists(path))throw new IOException("无法移入回收站，已停止删除。");
        }
    }

    byte[] Copy(string source,string destination)
    {
        token.ThrowIfCancellationRequested();
        GalleryPaths.CheckLocal(source);
        using var input=File.OpenRead(source);
        if(input.Length is <=0 or >256L<<20)throw new InvalidDataException("图片为空或超过 256 MiB。");
        Span<byte> header=stackalloc byte[8];
        int count=input.Read(header);
        bool recognized=Path.GetExtension(source).ToLowerInvariant() switch{
            ".png"=>count==8&&header[0]==0x89&&header[1..].SequenceEqual("PNG\r\n\u001a\n"u8),
            ".jpg" or ".jpeg"=>count>=3&&header[0]==0xff&&header[1]==0xd8&&header[2]==0xff,
            ".bmp"=>count>=2&&header[..2].SequenceEqual("BM"u8),
            _=>false
        };
        if(!recognized)throw new InvalidDataException("请选择有效的 PNG、JPEG 或 BMP 图片。");
        input.Position=0;
        bool owns=false;
        try{
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using(var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                owns=true;
                byte[] buffer=new byte[65536];
                int read;
                while((read=input.Read(buffer,0,buffer.Length))>0){
                    token.ThrowIfCancellationRequested();
                    hash.AppendData(buffer,0,read);
                    output.Write(buffer,0,read);
                }
                output.Flush(flushToDisk:true);
            }
            using var verify=File.OpenRead(destination);
            byte[] digest=hash.GetHashAndReset();
            if(input.Length!=verify.Length||!digest.AsSpan().SequenceEqual(SHA256.HashData(verify)))
                throw new IOException("图片副本校验失败，已保留原文件。");
            return digest;
        }catch{
            if(owns)CleanDraft(destination);
            throw;
        }
    }

    internal void Rollback()
    {
        Exception? failure=null;
        foreach(var (file,digest) in created){
            try{
                GalleryPaths.CheckLocal(file);
                if(!File.Exists(file))continue;
                // Keep a replacement supplied outside this transaction.
                using var current=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Delete);
                if(!SHA256.HashData(current).SequenceEqual(digest))throw new IOException("图片副本已被修改。");
                File.Delete(file);
            }catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException){failure??=e;}
        }
        foreach(var (file,safety,digest) in retained){
            try{
                GalleryPaths.CheckLocal(safety);
                if(!File.Exists(file))File.Move(safety,file);
                else{
                    // A concurrently created file is never overwritten.
                    using var current=File.OpenRead(file);
                    if(!SHA256.HashData(current).SequenceEqual(digest))throw new IOException("同名文件已变化。");
                    CleanDraft(safety);
                }
            }catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException){failure??=e;}
        }
        if(failure!=null)throw new IOException("回滚未全部完成，请检查目标目录的副本及原目录中的 .recover 文件。",failure);
    }

    internal void Complete()
    {
        foreach(var (_,safety,_) in retained)CleanDraft(safety);
    }

    static void CleanDraft(string file)
    {
        try{
            GalleryPaths.CheckLocal(file);
            File.Delete(file);
        }catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException){}
    }
}
