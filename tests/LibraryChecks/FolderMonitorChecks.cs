using AnimeDesk;

internal static class FolderMonitorChecks
{
    internal static async Task Run(string tmp,Action<bool,string> check)
    {
        foreach(bool parent in new[]{true,false})await ReplacedWithVideo(tmp,parent,check);
        await Notifications(tmp,check);
        await StartupFailure(tmp,check);
        await ReplacedDirectory(tmp,check);
        await Download(tmp,check);
    }

    static async Task Download(string tmp,Action<bool,string> check)
    {
        string folder=Directory.CreateDirectory(Path.Combine(tmp,"download")).FullName;
        string first=Path.Combine(folder,"Next S01E01.mkv"),second=Path.Combine(folder,"Next S01E02.mkv");
        File.WriteAllText(first,"first");
        using var store=new Store(Path.Combine(tmp,"download-db"));
        var state=store.Load();
        void Save()=>store.Save(state);
        var session=new ImportSession(state,Save);
        await session.Run([folder],false,null,false);
        if(OperatingSystem.IsWindows()){
            using var reader=File.Open(first,FileMode.Open,FileAccess.Read,FileShare.Read);
            reader.Lock(0,1);
            try{check(!FolderMonitor.Ready(first),"readable length does not bypass a byte-range lock");}
            finally{reader.Unlock(0,1);}
            check(FolderMonitor.Ready(first),"an unlocked sampled range can be scanned");
        }
        var season=state.Seasons.Single();
        var episode=season.Episodes.Single();
        var file=episode.Files.Single();
        Watch.Update(state,season,episode,file,new(),0,7.5,120,7.5);
        episode.PreferredFileId=file.Id;
        state.Captures.Add(new(){Path="shots/one.png",SeasonId=season.Id,EpisodeId=episode.Id,FileId=file.Id});
        Save();
        File.SetLastWriteTimeUtc(first,File.GetLastWriteTimeUtc(first).AddMinutes(-1));
        File.WriteAllText(second,"second");
        using(var a=File.Open(first,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
        using(var b=File.Open(second,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
            await session.Run([folder],true,null,false);
            check(file.Problem!=""&&season.Episodes.Count==1,"a locked download cannot be played or imported");
            check(session.PendingWrites.ToHashSet().SetEquals([first,second])&&
                !FolderMonitor.Ready(first)&&!FolderMonitor.Ready(second),"only locked downloads need a follow-up probe");
        }
        // No subsequent write, rename or watcher notification.
        int requests=0;
        var monitor=new FolderMonitor(_=>{},()=>requests++);
        try{
            await monitor.Reset([folder]);
            int before=requests;
            await monitor.RetryWrites(session.PendingWrites,true,()=>true).WaitAsync(TimeSpan.FromSeconds(10));
            check(requests==before+1,"closing both handles coalesces into one follow-up");
            if(requests>before)await session.Run([folder],true,null,false);
            var saved=store.Load();
            check(session.PendingWrites.Length==0&&saved.Seasons.Single().Episodes.Count==2&&
                saved.Seasons.Single().Episodes.Any(e=>e.PreferredFileId==file.Id&&
                    e.Files is [{Problem:"",Position:7.5} f]&&f.Id==file.Id)&&
                saved.History.Single().FileId==file.Id&&saved.Captures.Single().FileId==file.Id,
                "the new cut is discovered and the unlocked old cut retains its links");
        }finally{monitor.Stop();}
    }

    static async Task Notifications(string temporary,Action<bool,string> check)
    {
        var watched=Directory.CreateDirectory(Path.Combine(temporary,"watched")).FullName;
        var queuedChange=new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
        int scanRequests=0,callbacks=0;
        var monitor=new FolderMonitor(action=>{Interlocked.Increment(ref callbacks);queuedChange.TrySetResult(action);},()=>scanRequests++);
        try{
            await monitor.Reset([watched]);
            check(scanRequests==1,"registration catches up arrivals during the first scan");
            File.WriteAllText(Path.Combine(watched,"watch.mkv"),"synthetic");
            var changed=await queuedChange.Task.WaitAsync(TimeSpan.FromSeconds(10));
            for(int i=0;i<20;i++)File.AppendAllText(Path.Combine(watched,"watch.mkv"),"x");
            await Task.Delay(100);
            check(Volatile.Read(ref callbacks)==1,"burst queues one dispatcher callback");
            var other=Directory.CreateDirectory(Path.Combine(temporary,"added-watch")).FullName;
            await monitor.Reset([other,watched]);
            var before=scanRequests;
            await monitor.Reset([watched,other]);
            changed();
            check(scanRequests==before+1,"a queued event on an unchanged root survives an update without extra scans");
            before=scanRequests;
            await monitor.Reset([]);
            changed();
            monitor.Stop();
            changed();
            check(scanRequests==before,"stale OS watcher callbacks cannot rescan a replacement profile");
        }finally{monitor.Stop();}
    }

    static async Task StartupFailure(string tmp,Action<bool,string> check)
    {
        string folder=Directory.CreateDirectory(Path.Combine(tmp,"watch-startup")).FullName;
        using var store=new Store(Path.Combine(tmp,"watch-startup-db"));
        var state=store.Load();
        state.Roots.Add(folder);
        store.Save(state);
        File.WriteAllText(Path.Combine(folder,"Orbit S01E01.mkv"),"before");
        var dispatcher=new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
        int scans=0;
        var monitor=new FolderMonitor(a=>dispatcher.TrySetResult(a),()=>scans++);
        try{
            await monitor.Reset([folder]);
            try{await new ImportSession(state,()=>throw new IOException()).Run([folder],true,null,false);}
            catch(IOException){}
            check(state.Seasons.Count==0&&store.Load().Seasons.Count==0,"startup write rolls back");
            int before=scans;
            File.WriteAllText(Path.Combine(folder,"Orbit S01E02.mkv"),"after");
            (await dispatcher.Task.WaitAsync(TimeSpan.FromSeconds(10)))();
            if(scans>before)await new ImportSession(state,()=>store.Save(state)).Run([folder],true,null,false);
            check(store.Load().Seasons.SingleOrDefault()?.Episodes.Count==2,"startup write failure leaves monitoring active");
        }finally{monitor.Stop();}
    }

    static async Task ReplacedDirectory(string tmp,Action<bool,string> check)
    {
        string folder=Directory.CreateDirectory(Path.Combine(tmp,"watch-replaced")).FullName;
        var dispatcher=System.Threading.Channels.Channel.CreateUnbounded<Action>();
        int scans=0;
        var monitor=new FolderMonitor(a=>dispatcher.Writer.TryWrite(a),()=>scans++);
        async Task<bool> Notified(){
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            int before=scans;
            try{
                while(before==scans)(await dispatcher.Reader.ReadAsync(timeout.Token))();
                return true;
            }catch(OperationCanceledException){return false;}
        }
        try{
            await monitor.Reset([folder]);
            Directory.Move(folder,folder+"-old");
            Directory.CreateDirectory(folder);
            check(await Notified(),"moving the watched root itself requests a scan of the configured path");
            await monitor.Reset([folder]);
            while(dispatcher.Reader.TryRead(out var action))action();
            File.WriteAllText(Path.Combine(folder,"Next S01E01.mkv"),"new directory");
            check(await Notified(),"the new object at the same path delivers additions");
        }finally{monitor.Stop();}
    }

    static async Task ReplacedWithVideo(string tmp,bool parent,Action<bool,string> check)
    {
        string folder=Path.Combine(tmp,"root-video-"+parent),path=Path.Combine(folder,"Harbor S01E01.mkv");
        Directory.CreateDirectory(path);
        using var store=new Store(Path.Combine(tmp,"root-db-"+parent));
        var state=store.Load();
        void Save()=>store.Save(state);
        await new ImportSession(state,Save).Run(parent?[folder,path]:[path],false,null,false);
        Directory.Move(path,path+".old");
        File.WriteAllText(path,"replacement");
        await new ImportSession(state,Save).Run([path],false,null,false);
        var episode=state.Seasons.Single().Episodes.Single();
        var file=episode.Files.Single();
        Watch.Update(state,state.Seasons.Single(),episode,file,new(),0,5,90,5);
        new MediaEdits(state,Save).Detach(file);
        foreach(bool rescan in new[]{false,true}){
            state=store.Load();
            await new ImportSession(state,Save).Run(rescan?[]:state.Roots.ToArray(),!rescan,null,rescan);
            var saved=store.Load();
            var ep=saved.Seasons.Single().Episodes.Single();
            check(ep.Files.Count==0&&ep.DetachedVersions is [{File:var retained}]&&retained.Id==file.Id&&
                retained.Position==5&&saved.History.Single().FileId==file.Id&&saved.IgnoredPaths.Contains(path),
                $"a saved root cannot reattach its replacement video, parent={parent}, rescan={rescan}");
        }
        await new ImportSession(state,Save).Run([path],false,null,false);
        var restored=store.Load();
        check(restored.Seasons.Single().Episodes.Single().Files.Single().Id==file.Id&&
            restored.IgnoredPaths.Count==0,"picking the file explicitly can still restore the original cut");
    }
}
