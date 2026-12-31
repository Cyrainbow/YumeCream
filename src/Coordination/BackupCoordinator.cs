using System.IO;

namespace AnimeDesk;

// Owned by one profile's dispatcher. Only the store and immutable paths cross
// to a worker. A cancelled waiter must never release the writer's place.
internal sealed class BackupCoordinator(Store store,Func<string> folder,Action save,Action flush)
{
    Task active=Task.CompletedTask;
    bool stopped,previewing;
    internal bool Busy=>!active.IsCompleted;
    internal bool Restored {get;private set;}
#if VERIFY || LIBRARY_CHECKS
    internal Task Completion=>active;
#endif

    void RequireIdle()
    {
        if(stopped||Restored)throw new OperationCanceledException();
        if(Busy)throw new InvalidOperationException("请等待当前检查或备份完成。");
    }

    internal Task Automatic(bool hasSeasons)
    {
        if(!hasSeasons||Busy||stopped||Restored)return Task.CompletedTask;
        flush();
        var directory=folder();
        return active=Task.Run(()=>store.AutoBackup(directory));
    }

    internal Task<bool> Manual(string destination)
    {
        RequireIdle();
        save();
        var work=Task.Run(()=>store.Backup(destination,beforeExtras:false));
        active=work;
        return work;
    }

    internal Task<(int Seasons,int History,int Pending,int Unavailable)> Check()=>Inspect(store.CheckRecords);

#if VERIFY || LIBRARY_CHECKS
    internal
#endif
    Task<T> Inspect<T>(Func<T> read)
    {
        RequireIdle();
        var work=Task.Run(read);
        active=work;
        return work;
    }

    internal Task Protect(bool automatic,CancellationToken token)
    {
        if(stopped||Restored)throw new OperationCanceledException();
        if(previewing)throw new InvalidOperationException("正在检查恢复资料。");
        return active=After(active);
        async Task After(Task previous)
        {
            try{await previous;}
            catch(Exception){/* The previous owner handles its own failure. */}
            token.ThrowIfCancellationRequested();
            if(stopped||Restored)throw new OperationCanceledException();
            if(automatic)flush();else save();
            await store.BackupBeforeChangeAsync(folder(),automatic,token);
        }
    }

    // Hold the selected ZIP read-only from the preview through confirmation.
    // Switching pages, starting playback or a new scan invalidates the intent.
    internal async Task<bool> RestoreAsync(string path,Func<bool> allowed,Func<string,bool> confirm,Action beforeCommit)
    {
        if(!allowed())return false;
        RequireIdle();
        previewing=true;
        try{
            var work=Restore();
            active=work;
            return await work;
        }finally{previewing=false;}

        async Task<bool> Restore()
        {
            // Publish the exclusion gate before a modal dialog can pump messages.
            await Task.Yield();
            if(!Current())return false;
            using var held=await Task.Run(()=>File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read));
            if(!Current())return false;
            var summary=await Task.Run(()=>store.Preview(path));
            if(!Current()||!confirm(summary)||!Current())return false;
            beforeCommit();
            save();
            // No dispatcher yield between the last save, the existing recovery
            // transaction and invalidating the old in-memory profile.
            store.Restore(path);
            Restored=true;
            return true;
        }
        bool Current()=>!stopped&&!Restored&&allowed();
    }

    internal async Task StopAsync()
    {
        stopped=true;
        try{await active;}
        catch(Exception){/* The application already reports each operation. */}
    }
}
