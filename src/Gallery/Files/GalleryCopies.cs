using System.IO;
using System.Security.Cryptography;

namespace AnimeDesk;

// Own only the new files created by this operation. A copied picture is never
// published with a partial payload. Migration leaves all previous files intact.
internal sealed class GalleryCopies(string profile,string storageRoot,CancellationToken token)
{
    readonly List<(string File,byte[] Digest)> created=[];
    GalleryRecovery? deletion;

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

    internal string Publish(string source,Action<string>? validate=null,Action<string>? verified=null)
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
            verified?.Invoke(Convert.ToHexString(digest));
        }finally{CleanDraft(draft);}
        return relative;
    }

    internal string Preserve(IEnumerable<GalleryItem> targets,string previous)
    {
        deletion=GalleryRecovery.Begin(profile,previous,targets,token);
        foreach(var (path,safety,digest) in deletion.Targets())
            if(Convert.ToHexString(Copy(path,safety))!=digest)throw new IOException("备份期间图片已变化。");
        return deletion.Receipt;
    }

    internal void Recycle(Action<string> recycle)
    {
        if(deletion==null)throw new InvalidOperationException("尚未保护原图。");
        foreach(var (path,safety,digest) in deletion.Targets()){
            token.ThrowIfCancellationRequested();
            GalleryPaths.CheckLocal(path);
            // A later file in a batch may have changed while making the other
            // safety copies. Do not send a replacement or a directory to Shell.
            GalleryPaths.CheckLocal(safety);
            using var backup=File.OpenRead(safety);
            using(var current=File.OpenRead(path)){
                if(Convert.ToHexString(SHA256.HashData(current))!=digest||Convert.ToHexString(SHA256.HashData(backup))!=digest)
                    throw new IOException("图片或安全副本已变化，已停止删除。");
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
        var probe=new GalleryImageProbe(source,input.Length);
        bool owns=false;
        try{
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using(var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                owns=true;
                byte[] buffer=new byte[65536];
                int read;
                while((read=input.Read(buffer,0,buffer.Length))>0){
                    token.ThrowIfCancellationRequested();
                    probe.Append(buffer.AsSpan(0,read));
                    hash.AppendData(buffer,0,read);
                    output.Write(buffer,0,read);
                }
                if(!probe.Complete)throw new InvalidDataException("请选择完整的 PNG、JPEG 或 BMP 图片。");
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
        deletion?.Finish(false);
        if(failure!=null)throw new IOException("回滚未全部完成，请检查目标目录的副本及原目录中的 .recover 文件。",failure);
    }

    internal void Complete()
    {
        try{deletion?.Finish(true);}
        catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException){
            throw new GalleryCleanupPending(e);
        }
    }

    static void CleanDraft(string file)
    {
        try{
            GalleryPaths.CheckLocal(file);
            File.Delete(file);
        }catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException){}
    }
}
