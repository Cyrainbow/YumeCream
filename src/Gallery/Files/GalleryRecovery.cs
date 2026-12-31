using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace AnimeDesk;

internal enum GalleryRecoveryResult { None, Completed, PartialCopyRetained, DetachedRetained }

// Explicit consent applies only to the missing registrations in this exact plan.
internal sealed class GalleryDetachedReview(string profile,string receipt,HashSet<string> missing)
    :IOException("上次删除的部分截图已没有档案登记，请在截图库的更多选项中重试恢复并核对。")
{
    internal int Count=>missing.Count;
    internal bool Matches(string root,string operation,HashSet<string> current)=>
        profile==root&&receipt==operation&&missing.SetEquals(current);
}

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

    // Read only the local journal. No external volume needs to be online
    // to determine whether deleting this season would discard an owner.
    internal static void RequireRelease(string profile,GalleryArchive gallery,string seasonId)
    {
        try{
            string file=Path.Combine(profile,Name);
            GalleryPaths.CheckLocal(file);
            GalleryRecovery operation;
            try{operation=Read(profile,file);}
            catch(FileNotFoundException){return;}
            operation.Committed(gallery.DeleteReceipt);
            var ids=operation.plan.Items.Select(i=>i.Id).ToHashSet();
            var paths=operation.plan.Items.Select(i=>GalleryPaths.Key(profile,i.Root,i.Path))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if(gallery.ForSeason(seasonId).Any(i=>string.IsNullOrWhiteSpace(i.Id)||ids.Contains(i.Id)||
                paths.Contains(GalleryPaths.Key(profile,i.StorageRoot,i.Path))))
                throw new InvalidOperationException("本季有截图等待恢复，请连接磁盘，在截图库的更多选项中重试恢复后再删除。");
        }catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException){
            throw new InvalidOperationException("无法核验待恢复的截图，请在截图库中重试恢复后再删除。",e);
        }
    }

    bool Committed(string receipt)
    {
        if(receipt==Receipt)return true;
        if(receipt==plan.Previous)return false;
        throw new InvalidDataException("图库已从其他备份恢复。");
    }

    internal static bool Recover(string profile,GalleryArchive gallery)=>
        Recover(profile,gallery.DeleteReceipt,gallery.All())!=GalleryRecoveryResult.None;

    internal static GalleryRecoveryResult Recover(string profile,string receipt,IReadOnlyList<GalleryItem> images,GalleryDetachedReview? approval=null)
    {
        if(!Pending(profile))return GalleryRecoveryResult.None;
        string file=Path.Combine(profile,Name);
        try{
            GalleryPaths.CheckLocal(file);
            var operation=Read(profile,file);
            bool committed=operation.Committed(receipt);
            var byId=images.ToLookup(i=>i.Id);
            var missing=new HashSet<string>();
            HashSet<string>? locations=null;
            foreach(var entry in operation.plan.Items){
                var rows=byId[entry.Id].Take(2).ToArray();
                if(rows.Length==0){
                    locations??=images.Select(i=>GalleryPaths.Key(profile,i.StorageRoot,i.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    if(locations.Contains(GalleryPaths.Key(profile,entry.Root,entry.Path)))
                        throw new IOException("截图位置已被其他记录使用，请核对原图和安全副本。");
                    if(!committed)missing.Add(entry.Id);
                }else if(committed||rows.Length!=1||rows[0].StorageRoot!=entry.Root||rows[0].Path!=entry.Path)
                    throw new IOException("图库记录或位置已更改，请核对原图和安全副本后重试。");
            }
            if(approval!=null&&!approval.Matches(profile,operation.Receipt,missing))
                throw new IOException("待恢复的截图已变化，请重新核对。");
            if(missing.Count>0&&approval==null)throw new GalleryDetachedReview(profile,operation.Receipt,missing);
            return operation.Finish(committed,ownerVerified:!committed,missing);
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
    static FileStream? OpenCopy(string path,FileShare share)
    {
        GalleryPaths.CheckLocal(path);
        try{return File.Open(path,FileMode.Open,FileAccess.Read,share);}
        catch(FileNotFoundException){return null;}
    }

    static void Verify(Stream stream,string digest)
    {
        if(stream.Length is <=0 or >256L<<20||Convert.ToHexString(SHA256.HashData(stream))!=digest)
            throw new IOException("图片已被其他文件替换。");
    }

    // An interrupted copy can be empty or a strict prefix. An unrelated
    // shorter file still needs manual review. Keep the original locked while
    // comparing it with this operation's safety file.
    static bool IsPrefix(Stream original,Stream partial)
    {
        original.Position=0;
        Span<byte> left=stackalloc byte[4096],right=stackalloc byte[4096];
        while(partial.Position<partial.Length){
            int count=(int)Math.Min(left.Length,partial.Length-partial.Position);
            original.ReadExactly(left[..count]);
            partial.ReadExactly(right[..count]);
            if(!left[..count].SequenceEqual(right[..count]))return false;
        }
        return true;
    }

    bool Settle(Entry item,bool committed,bool ownerVerified)
    {
        var (path,safety,digest)=Target(item);
        using var current=OpenCopy(path,FileShare.Read);
        if(current!=null){
            if(committed)throw new IOException("原位置已有文件。");
            Verify(current,digest);
        }
        using var saved=OpenCopy(safety,FileShare.Read|FileShare.Delete);
        if(saved==null){
            if(!committed&&current==null)throw new IOException("未找到原图与安全副本。");
            return false;
        }
        if(ownerVerified&&current!=null&&saved.Length<current.Length){
            if(IsPrefix(current,saved))return true;
            throw new IOException("安全副本内容已变化。");
        }
        Verify(saved,digest);
        if(!committed&&current==null)File.Move(safety,path);
        else File.Delete(safety);
        return false;
    }

    // In-process cleanup has no fresh ownership snapshot. Only startup and
    // explicit recovery have validated all identities against persisted data.
    internal void Finish(bool committed)=>Finish(committed,false);

    GalleryRecoveryResult Finish(bool committed,bool ownerVerified,HashSet<string>? detached=null)
    {
        Exception? failure=null;
        bool retained=detached?.Count>0;
        foreach(var item in plan.Items){
            // Never touch a file without its owner, even after confirmation.
            if(detached?.Contains(item.Id)==true)continue;
            try{retained|=Settle(item,committed,ownerVerified);}
            catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException){failure??=e;}
        }
        if(failure!=null)throw new IOException("部分图片待恢复。请重新连接磁盘或核对同名文件后重试，已保留删除记录。",failure);
        // A changed journal must never be removed by the previous operation.
        GalleryPaths.CheckLocal(Filename);
        if(Read(profile,Filename).Receipt!=Receipt)throw new IOException("删除记录已变化，请重新检查。");
        if(retained){
            // Keep the incomplete bytes in place. A single no-overwrite rename
            // retires the whole verified plan or leaves it pending for retry.
            File.Move(Filename,Path.Combine(profile,$".gallery-delete-{plan.Token}.review"));
            return detached?.Count>0?GalleryRecoveryResult.DetachedRetained:GalleryRecoveryResult.PartialCopyRetained;
        }
        File.Delete(Filename);
        return GalleryRecoveryResult.Completed;
    }
}
