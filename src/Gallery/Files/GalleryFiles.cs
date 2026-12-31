using System.IO;

namespace AnimeDesk;

// Take immutable selections on the UI thread. Only disk work runs off-thread.
// The archive revalidates the selected records at the synchronous save boundary.
internal sealed class GalleryFiles(string profile,GalleryArchive archive,Action<string>? validateImage=null)
{
    readonly Action<string> recycle=GalleryRecycle.Send;

    internal bool Busy {get;private set;}

#if LIBRARY_CHECKS
    internal GalleryFiles(string profile,GalleryArchive archive,Action<string> validate,Action<string> recycle)
        :this(profile,archive,validate)=>this.recycle=recycle;
#endif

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
            var moves=new List<(GalleryItem,string,string)>();
            foreach(var item in items){
                if(item.StorageRoot.Equals(target,StringComparison.OrdinalIgnoreCase))continue;
                moves.Add((item,target,copies.Publish(Location(item))));
            }
            return ()=>archive.Relocate(moves,target);
        },token);
    }

    internal Task DeleteAsync(IEnumerable<GalleryItem> items,CancellationToken token=default)
    {
        var selected=items.DistinctBy(item=>item.Id).ToArray();
        var ids=selected.Select(i=>i.Id).ToHashSet();
        // Legacy rows may reference the same managed file. Removing one row
        // cannot make an unselected picture disappear.
        static string Key(GalleryItem item)=>(Path.TrimEndingDirectorySeparator(item.StorageRoot)+"|"+item.Path).Replace('/','\\');
        archive.RequireCurrent(selected);
        var shared=archive.All().Where(i=>!ids.Contains(i.Id)).Select(Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Change("",copies=>{
            var targets=selected.Where(i=>!shared.Contains(Key(i))).Select(Location)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            foreach(var path in targets)copies.Preserve(path);
            copies.Recycle(recycle);
            return ()=>archive.Remove(selected);
        },token,shell:true);
    }

    internal void ForgetMissing(GalleryItem item)
    {
        if(Busy)throw new InvalidOperationException("正在处理图片，请稍后再试。");
        RequireMissing(item);
        archive.Remove([item]);
    }

    void RequireMissing(GalleryItem item)
    {
        // Called only after explicit relocation or removal of a missing row.
        // No disconnected volume is ever scanned, modified or auto-pruned.
        if(GalleryPaths.Disconnected(item.StorageRoot))return;
        var path=Location(item);
        try{_ = File.GetAttributes(path);}
        catch(FileNotFoundException){return;}
        catch(DirectoryNotFoundException){return;}
        throw new IOException("原图已恢复，请刷新图库。");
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
        try{
            token.ThrowIfCancellationRequested();
            var commit=await (shell?OnShellThread(()=>prepare(copies)):Task.Run(()=>prepare(copies),token));
            token.ThrowIfCancellationRequested();
            commit();
        }catch{
            await Task.Run(copies.Rollback);
            throw;
        }finally{Busy=false;}
        await Task.Run(copies.Complete);
    }
}
