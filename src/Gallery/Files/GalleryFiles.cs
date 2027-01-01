using System.IO;

namespace AnimeDesk;

// Take immutable selections on the UI thread. Only disk work runs off-thread.
// The archive revalidates the selected records at the synchronous save boundary.
internal sealed class GalleryFiles(string profile,GalleryArchive archive,Action<string>? validateImage=null,
    Func<IReadOnlySet<string>>? artwork=null)
{
    readonly Action<string> recycle=GalleryRecycle.Send;

    internal bool Busy {get;private set;}

#if LIBRARY_CHECKS
    internal GalleryFiles(string profile,GalleryArchive archive,Action<string> validate,Action<string> recycle,
        Func<IReadOnlySet<string>>? artwork=null):this(profile,archive,validate,artwork)=>this.recycle=recycle;
#endif

    internal static void RequireRelease(string root,GalleryArchive gallery,string seasonId)=>
        GalleryRecovery.RequireRelease(root,gallery,seasonId);

    internal static Task<GalleryRecoveryResult> RecoverAsync(string root,GalleryArchive gallery,GalleryDetachedReview? approval=null)
    {
        if(!GalleryRecovery.Pending(root))return Task.FromResult(GalleryRecoveryResult.None);
        var receipt=gallery.DeleteReceipt;
        var items=gallery.All();
        return Task.Run(()=>GalleryRecovery.Recover(root,receipt,items,approval));
    }
    internal bool RecoveryPending=>GalleryRecovery.Pending(profile);
    internal Task<GalleryRecoveryResult> RecoverAsync(GalleryDetachedReview? approval=null)=>RecoverAsync(profile,archive,approval);

    void RequireSettled()
    {
        if(RecoveryPending)throw new IOException("上次删除尚未完成，请从图库选项中重试恢复。");
    }

    string Location(GalleryItem item)=>GalleryPaths.Resolve(profile,item.StorageRoot,item.Path);

    internal Task ImportAsync(IEnumerable<string> paths,CancellationToken token=default)
    {
        string root=archive.StorageRoot;
        var sources=paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return Change(root,copies=>{
            copies.EnsureDestination();
            var imports=sources.Select(source=>new Capture{
                StorageRoot=root,Path=copies.Publish(source,validateImage),Imported=true
            }).ToList();
            return ()=>archive.AddImports(imports);
        },token);
    }

    internal Task RelinkAsync(GalleryItem item,string path,CancellationToken token=default)
    {
        string root=archive.StorageRoot;
        return Change(root,copies=>{
            RequireSettled();
            RequireMissing(item);
            copies.EnsureDestination();
            string relative=copies.Publish(path,validateImage);
            RequireMissing(item);
            return ()=>archive.Relocate([(item,root,relative)]);
        },token);
    }

    internal Task MoveAsync(string storageRoot,bool copyExisting,CancellationToken token=default)
    {
        string target=storageRoot==""?"":Path.TrimEndingDirectorySeparator(Path.GetFullPath(storageRoot));
        var items=copyExisting?archive.All():[];
        return Change(target,copies=>{
            copies.EnsureDestination();
            if(copyExisting)RequireSettled();
            var moves=new List<(GalleryItem,string,string)>();
            var hashes=new Dictionary<string,string>();
            foreach(var item in items){
                if(item.StorageRoot.Equals(target,StringComparison.OrdinalIgnoreCase))continue;
                moves.Add((item,target,copies.Publish(Location(item),verified:hash=>{
                    if(item.StorageRoot=="")hashes[item.Id]=hash;
                })));
            }
            return ()=>archive.Relocate(moves,target,hashes);
        },token);
    }

    internal Task DeleteAsync(IEnumerable<GalleryItem> items,CancellationToken token=default)
    {
        var selected=items.DistinctBy(item=>item.Id).ToArray();
        var ids=selected.Select(i=>i.Id).ToHashSet();
        // Legacy rows may reference the same managed file. Removing one row
        // cannot make an unselected picture disappear.
        string Key(GalleryItem item)=>GalleryPaths.Key(profile,item.StorageRoot,item.Path);
        if(Busy)throw new InvalidOperationException("正在处理图片，请稍后再试。");
        token.ThrowIfCancellationRequested();
        RequireSettled();
        archive.RequireCurrent(selected);
        var all=archive.All();
        var shared=all.Where(i=>!ids.Contains(i.Id)).Select(Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(artwork!=null)shared.UnionWith(artwork());
        var targets=selected.Where(i=>!shared.Contains(Key(i))).DistinctBy(Key,StringComparer.OrdinalIgnoreCase).ToArray();
        if(targets.Length==0){archive.Remove(selected);return Task.CompletedTask;}
        archive.EnsureCaptureIds();
        string previous=archive.DeleteReceipt;
        return Change("",copies=>{
            var receipt=copies.Preserve(targets,previous);
            copies.Recycle(recycle);
            return ()=>{
                // Recheck on the owner thread. A new reference during recycling
                // requires the same file rollback as a failed database commit.
                if(artwork?.Invoke() is {} live&&targets.Any(i=>live.Contains(Key(i))))
                    throw new InvalidOperationException("图片已用作封面或背景，请重新选择。");
                archive.Remove(selected,receipt);
            };
        },token,shell:true);
    }

    internal GalleryPicture Inspect(GalleryItem item)=>GalleryPictureCheck.Inspect(profile,item,validateImage);

    internal Task ForgetMissingAsync(GalleryItem item,CancellationToken token=default)=>
        Change("",_=>{
            RequireSettled();
            RequireMissing(item);
            return ()=>archive.Remove([item]);
        },token);

    void RequireMissing(GalleryItem item)
    {
        var state=Inspect(item);
        if(state is GalleryPicture.Missing or GalleryPicture.Damaged)return;
        throw new IOException(state==GalleryPicture.Available?"原图已恢复，请刷新图库。":"无法核实原图，请检查磁盘、权限或占用情况。");
    }

    // Shell file operations require an STA. Use one per deletion batch, never
    // the window dispatcher or a process-wide apartment shared across profiles.
    static Task<Action> OnShellThread(Func<Action> work)
    {
        var done=new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>{
            try{done.SetResult(work());}
            catch(Exception e){done.SetException(e);}
        }){IsBackground=true};
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    async Task Change(string location,Func<GalleryCopies,Action> prepare,CancellationToken token,bool shell=false)
    {
        if(Busy)throw new InvalidOperationException("正在处理图片，请稍后再试。");
        Busy=true;
        var copies=new GalleryCopies(profile,location,token);
        bool committed=false;
        try{
            token.ThrowIfCancellationRequested();
            var commit=await (shell?OnShellThread(()=>prepare(copies)):Task.Run(()=>prepare(copies),token));
            token.ThrowIfCancellationRequested();
            commit();
            committed=true;
            await Task.Run(copies.Complete);
        }catch when(!committed){
            await Task.Run(copies.Rollback);
            throw;
        }finally{Busy=false;}
    }
}
