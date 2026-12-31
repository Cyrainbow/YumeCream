using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace AnimeDesk;

internal sealed class GalleryCleanupPending(Exception inner)
    :IOException("删除已保存。安全副本尚未清理，请检查磁盘后重试恢复。",inner);

// One profile has one writer. Publish the plan before creating any safety
// file. The hash of that exact plan is committed with the deleted rows.
internal sealed class GalleryRecovery
{
    const int MaxBytes=64<<20;
    const string Name=".gallery-delete.json";
    sealed record Entry(string Id,string Root,string Path,string Hash);
    sealed record Plan(string Token,string Previous,Entry[] Items);
    sealed record Journal(string Receipt,Plan Plan);
    readonly string profile;
    readonly Plan plan;
    internal string Receipt {get;}
    string Filename=>Path.Combine(profile,Name);

    GalleryRecovery(string profile,Plan plan)
    {
        this.profile=profile;
        this.plan=plan;
        Receipt=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(plan)));
    }

    internal static bool Pending(string profile)=>File.Exists(Path.Combine(profile,Name));

    internal static GalleryRecovery Begin(string profile,string previous,IEnumerable<GalleryItem> targets,CancellationToken token)
    {
        var items=new List<Entry>();
        foreach(var row in targets){
            token.ThrowIfCancellationRequested();
            var file=GalleryPaths.Resolve(profile,row.StorageRoot,row.Path);
            using var source=File.OpenRead(file);
            if(source.Length is <=0 or >256L<<20)throw new InvalidDataException("图片为空或超过 256 MiB。");
            items.Add(new(row.Id,row.StorageRoot,row.Path,Convert.ToHexString(SHA256.HashData(source))));
        }
        if(previous==""||items.Count==0)throw new InvalidOperationException("请先保存图库。");
        var operation=new GalleryRecovery(profile,new(Guid.NewGuid().ToString("N"),previous,[..items]));
        GalleryPaths.CheckLocal(operation.Filename);
        var bytes=JsonSerializer.SerializeToUtf8Bytes(new Journal(operation.Receipt,operation.plan));
        if(bytes.Length>MaxBytes)throw new IOException("一次选择的图片过多，请分批删除。");
        // CreateNew never overwrites an unresolved operation. An interrupted
        // journal write is quarantined before any safety file could exist.
        using(var output=new FileStream(operation.Filename,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
            output.Write(bytes);
            output.Flush(flushToDisk:true);
        }
        return operation;
    }

    internal static bool Recover(string profile,GalleryArchive gallery)=>
        Recover(profile,gallery.DeleteReceipt,gallery.All());

    internal static bool Recover(string profile,string receipt,IReadOnlyList<GalleryItem> images)
    {
        if(!Pending(profile))return false;
        string file=Path.Combine(profile,Name);
        try{
            GalleryPaths.CheckLocal(file);
            var operation=Read(profile,file);
            if(receipt!=operation.Receipt&&receipt!=operation.plan.Previous)
                throw new InvalidDataException("图库已从其他备份恢复。");
            bool committed=receipt==operation.Receipt;
            var byId=images.ToLookup(i=>i.Id);
            foreach(var entry in operation.plan.Items){
                var rows=byId[entry.Id].Take(2).ToArray();
                if(committed?rows.Length!=0:rows.Length!=1||rows[0].StorageRoot!=entry.Root||rows[0].Path!=entry.Path)
                    throw new IOException("图库记录或位置已更改，请核对原图和安全副本后重试。");
            }
            operation.Finish(committed);
            return true;
        }catch(Exception e)when(e is InvalidDataException or JsonException){
            // Never interpret a stale receipt from a different restored profile.
            // Keep the journal for manual inspection and leave every image alone.
            File.Move(file,Path.Combine(profile,$".gallery-delete-{Guid.NewGuid():N}.review"));
            throw new IOException("无法核实上次删除，已保留安全副本和 .review 记录，请人工核对。",e);
        }catch(UnauthorizedAccessException e){
            throw new IOException("无法读取删除记录，请检查权限后重试。",e);
        }
    }

    static GalleryRecovery Read(string profile,string file)
    {
        using var stream=File.OpenRead(file);
        if(stream.Length>MaxBytes)throw new InvalidDataException();
        var journal=JsonSerializer.Deserialize<Journal>(stream,new JsonSerializerOptions{AllowDuplicateProperties=false});
        if(journal?.Plan is not {Items.Length:>0,Previous.Length:>0} data||!Guid.TryParseExact(data.Token,"N",out _)||
            data.Items.Any(i=>i is not {Id.Length:>0,Root:not null,Path.Length:>0,Hash.Length:64}))
            throw new InvalidDataException();
        var operation=new GalleryRecovery(profile,data);
        if(operation.Receipt!=journal.Receipt)throw new InvalidDataException();
        return operation;
    }

    (string File,string Safety,string Hash) Target(Entry item)
    {
        string path=GalleryPaths.Resolve(profile,item.Root,item.Path);
        return (path,path+"."+plan.Token+".recover",item.Hash);
    }

    internal IEnumerable<(string File,string Safety,string Hash)> Targets()=>plan.Items.Select(Target);

    // Missing safety files are valid both before copying and after a completed
    // cleanup. A missing directory, unlike a missing file, can mean an offline disk.
    static FileStream? OpenVerified(string path,string digest)
    {
        GalleryPaths.CheckLocal(path);
        FileStream stream;
        try{stream=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);}
        catch(FileNotFoundException){return null;}
        try{
            if(stream.Length is <=0 or >256L<<20||Convert.ToHexString(SHA256.HashData(stream))!=digest)
                throw new IOException("图片已被其他文件替换。");
            return stream;
        }catch{stream.Dispose();throw;}
    }

    internal void Finish(bool committed)
    {
        Exception? failure=null;
        foreach(var item in plan.Items){
            try{
                var (path,safety,digest)=Target(item);
                using var current=OpenVerified(path,digest);
                using var saved=OpenVerified(safety,digest);
                if(committed&&current!=null)throw new IOException("原位置已有文件。");
                if(!committed&&current==null){
                    if(saved==null)throw new IOException("未找到原图与安全副本。");
                    File.Move(safety,path);
                }else if(saved!=null)File.Delete(safety);
            }catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException){failure??=e;}
        }
        if(failure!=null)throw new IOException("部分图片待恢复。请重新连接磁盘或核对同名文件后重试，已保留删除记录。",failure);
        // A changed journal must never be removed by the previous operation.
        GalleryPaths.CheckLocal(Filename);
        if(Read(profile,Filename).Receipt!=Receipt)throw new IOException("删除记录已变化，请重新检查。");
        File.Delete(Filename);
    }
}
