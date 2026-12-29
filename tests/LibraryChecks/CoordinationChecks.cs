using AnimeDesk;
using Microsoft.Data.Sqlite;

internal static class CoordinationChecks
{
    internal static async Task Run(string temporary,Action<bool,string> check)
    {
        var root=Path.Combine(temporary,"coordination");
        var dir=Path.Combine(root,"backups");
        var output=Path.Combine(dir,"manual.zip");
        using var store=new Store(root);
        var data=store.Load();
        var season=new Season{Name="独立档案",Review="初始",Rating=7};
        data.Seasons.Add(season);
        var settings=data.Prefs;
        var original=settings.HomeRows;
        var failChanges=true;
        var change=new PreferenceChange<List<string>>(original,v=>settings.HomeRows=v,()=>{
            if(failChanges)throw new IOException();
        });
        var rows=new HomeRowSettings(settings,change.Apply);
        try{rows.Move("最近添加",-1);check(false,"row save failure injected");}catch(IOException){}
        check(ReferenceEquals(original,settings.HomeRows)&&original[0]=="继续观看","row rollback preserves identity");
        failChanges=false;
        rows.Move("最近添加",-1);rows.Toggle("我的收藏",true);rows.Toggle("我的收藏",true);
        check(settings.HomeRows.SequenceEqual(["最近添加","继续观看","我的收藏"]),"row order and idempotence");
        var writes=new ProfileWrites(store,data);
        writes.Save();
        var full=0;
        void Save(){writes.Save();full++;}
        var jobs=new BackupCoordinator(store,()=>dir,Save,()=>writes.Flush());
        await jobs.Automatic(false);
        check(!Directory.Exists(dir)||!Directory.EnumerateFiles(dir).Any(),"empty library skips automatic backup");
        season.Draft="未提交草稿";season.DraftActive=true;writes.Queue(season);
        await jobs.Manual(output);
        check(!writes.Pending(season)&&full==1&&File.Exists(output),"backup flushes pending edits");
        using(var verify=new Store(Path.Combine(temporary,"coordination-copy"))){
            verify.Restore(output);
            check(verify.Load().Seasons.Single().Draft==season.Draft,"snapshot includes current draft");
        }
        var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reading=jobs.Inspect(()=>{gate.Task.GetAwaiter().GetResult();return 4;});
        try{
            await jobs.Automatic(true);
            try{await jobs.Manual(output);check(false,"cannot overwrite running inspection");}
            catch(InvalidOperationException){}
            using var cancel=new CancellationTokenSource();
            var queued=jobs.Protect(false,cancel.Token);
            cancel.Cancel();
            check(jobs.Busy&&!queued.IsCompleted&&full==1,"cancelled waiter cannot release running operation");
        }finally{gate.TrySetResult();}
        await reading;
        try{await jobs.Completion;check(false,"cancel blocked protected save");}
        catch(OperationCanceledException){}
        check(full==1&&!jobs.Busy,"cancel does not run save callback");
        await jobs.Protect(false,default);
        await jobs.Automatic(true);
        await jobs.Automatic(true);
        check(Directory.EnumerateFiles(dir,"*.zip").Count()==3,"one manual one protected one daily");
        check((await jobs.Check()).Seasons==1,"check reads saved profile");
        bool reject=false;
        var denied=await jobs.RestoreAsync(output,()=>!reject,_=>{reject=true;return true;},()=>throw new Exception());
        check(!denied&&!jobs.Restored&&!jobs.Busy,"restore rechecks intent after dialog");
        check(!await jobs.RestoreAsync(output,()=>true,_=>false,()=>throw new Exception()),"restore cancellation");
        var damaged=Path.Combine(dir,"damaged.zip");
        File.WriteAllText(damaged,"invalid");
        try{await jobs.RestoreAsync(damaged,()=>true,_=>true,()=>throw new Exception());check(false,"damaged archive refused");}
        catch(InvalidDataException){}
        check(!jobs.Busy&&!jobs.Restored,"archive errors release the barrier");

        using var fail=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=Path.Combine(root,"library.sqlite3"),Pooling=false}.ToString());
        fail.Open();
        using var trigger=fail.CreateCommand();
        trigger.CommandText="CREATE TRIGGER deny_update BEFORE UPDATE ON records BEGIN SELECT RAISE(ABORT,'injected'); END;";
        trigger.ExecuteNonQuery();
        season.Draft="待重试";writes.Queue(season);
        try{await jobs.Manual(output);check(false,"failed save before manual backup");}
        catch(SqliteException){}
        try{await jobs.RestoreAsync(output,()=>true,_=>true,()=>{});check(false,"failed save before restore");}
        catch(SqliteException){}
        check(!jobs.Restored&&writes.Pending(season)&&store.Load().Seasons.Single().Draft=="未提交草稿",
            "persistence failure keeps draft pending and previous database intact");
        trigger.CommandText="DROP TRIGGER deny_update";trigger.ExecuteNonQuery();
        writes.Flush();
        check(!writes.Pending(season)&&store.Load().Seasons.Single().Draft=="待重试","retry writes pending draft");
        bool cancelledOldWork=false;
        check(await jobs.RestoreAsync(output,()=>true,_=>true,()=>cancelledOldWork=true)&&jobs.Restored&&cancelledOldWork,
            "restore validates and retires old profile");
        try{await jobs.Protect(false,default);check(false,"stale request after restore");}
        catch(OperationCanceledException){}
        await jobs.StopAsync();
        using(var reopened=new Store(root))
            check(reopened.Load().Seasons.Single().Draft=="未提交草稿","failed manual save did not replace old backup");
        var closing=new BackupCoordinator(store,()=>dir,()=>throw new Exception(),()=>throw new Exception());
        var blocker=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var before=closing.Inspect(()=>{blocker.Task.GetAwaiter().GetResult();return 1;});
        var following=closing.Protect(true,default);
        var draining=closing.StopAsync();
        check(!draining.IsCompleted,"close waits for active inspection");
        blocker.SetResult();await before;await draining;
        check(following.IsCanceled&&!closing.Busy,"close drops queued snapshot before profile disposal");
        var watched=Directory.CreateDirectory(Path.Combine(temporary,"watched")).FullName;
        var queuedChange=new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
        int scanRequests=0,callbacks=0;
        var monitor=new FolderMonitor(action=>{Interlocked.Increment(ref callbacks);queuedChange.TrySetResult(action);},()=>scanRequests++);
        try{
            await monitor.Reset([watched]);
            File.WriteAllText(Path.Combine(watched,"watch.mkv"),"synthetic");
            var changed=await queuedChange.Task.WaitAsync(TimeSpan.FromSeconds(10));
            for(int i=0;i<20;i++)File.AppendAllText(Path.Combine(watched,"watch.mkv"),"x");
            await Task.Delay(100);
            check(Volatile.Read(ref callbacks)==1,"burst queues one dispatcher callback");
            changed();
            await monitor.Reset([]);
            changed();
            monitor.Stop();
            changed();
            check(scanRequests==1,"stale OS watcher callbacks cannot rescan a replacement profile");
        }finally{monitor.Stop();}
        var warm=new SearchWarmup();
        var building=warm.Prepare(350,[season]);
        warm.Dispose();warm.Dispose();
        await building;
        check(warm.Prepare(350,[season]).IsCompletedSuccessfully,"retired search warmer remains stopped");
        Console.WriteLine("PASS backup coordination, draft retry, protected cancellation, restore and close");
    }
}
