using AnimeDesk;
using Microsoft.Data.Sqlite;

internal static class CoordinationChecks
{
    static void CheckpointContention(string temporary,Action<bool,string> check)
    {
        string path=Path.Combine(temporary,"interactive-writes");
        using var db=new Store(path,interactive:true);
        var state=db.Load();
        var cut=new MediaFile{Path="sample.mkv",Position=7};
        var episode=new Episode{Files=[cut]};
        var season=new Season{Episodes=[episode]};
        state.Seasons.Add(season);db.Save(state);
        using var reader=new Store(path);
        using var writer=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=Path.Combine(path,"library.sqlite3"),Pooling=false}.ToString());
        writer.Open();
        var edits=new ProfileWrites(db,state);
        var actions=new SeasonEdits(s=>edits.Flush(s));
        var history=new WatchSession();
        Watch.Update(state,season,episode,cut,history,7,9,60,2);
        using(var held=writer.BeginTransaction()){
            try{db.SavePlayback(season,history);check(false,"busy writer refused a checkpoint");}
            catch(Store.WriterBusy){}
            try{actions.Favorite(season);check(false,"busy writer refused a favorite");}
            catch(Store.WriterBusy){}
            var before=reader.Load();
            check(!season.Favorite&&before.History.Count==0&&before.Seasons.Single().Episodes.Single().Files.Single().Position==7,
                "no partial writes when SQLite is busy");
            held.Rollback();
        }
        // A retry must use the current aggregate, not a delayed copy of the
        // checkpoint. Cleared history and failed edits must stay cleared.
        state.History.Clear();
        cut.Position=13;
        edits.Save();
        var saved=reader.Load();
        check(saved.History.Count==0&&!saved.Seasons.Single().Favorite&&
            saved.Seasons.Single().Episodes.Single().Files.Single().Position==13,
            "checkpoint recovery respects newer progress, removed history and rollback");
        actions.Favorite(season);
        check(reader.Load().Seasons.Single().Favorite,"explicit retry persists once after contention");
        // Exercise the in-process writer as well as SQLite's file lock. A
        // background snapshot can own this monitor when a checkpoint retries.
        using var entered=new ManualResetEventSlim();
        using var leave=new ManualResetEventSlim();
        IEnumerable<Season> HoldWriter(){
            entered.Set();
            leave.Wait(TimeSpan.FromSeconds(4));
            yield break;
        }
        var owner=Task.Run(()=>db.SaveEdits(state,HoldWriter()));
        try{
            if(!entered.Wait(TimeSpan.FromSeconds(6)))throw new TimeoutException();
            try{db.SavePlayback(season,new());check(false,"local snapshot held up the checkpoint");}
            catch(Store.WriterBusy){}
            try{edits.Save();check(false,"local snapshot held up the coalesced retry");}
            catch(Store.WriterBusy){}
            try{edits.Flush(season);check(false,"local snapshot held up an interactive draft");}
            catch(Store.WriterBusy){}
            check(edits.Pending(season)&&!owner.IsCompleted,"all writes returned to input before the local writer released");
        }finally{leave.Set();owner.GetAwaiter().GetResult();}
        edits.Save();
        check(!edits.Pending(season)&&reader.Load().Seasons.Single().Favorite,"fresh retry after a local snapshot keeps the user's edit");
    }

    static async Task BackupDuringPlayback(string temporary,Action<bool,string> check)
    {
        foreach(bool interrupted in new[]{false,true}){
            var root=Path.Combine(temporary,"active-backup-"+interrupted);
            using var db=new Store(root,interactive:true);
            var state=db.Load();
            var file=new MediaFile{Path="movie.mkv"};
            var ep=new Episode{Files=[file],Kind="正片"};
            var season=new Season{Episodes=[ep]};
            state.Seasons.Add(season);
            Watch.Update(state,season,ep,file,new(),0,59,300,59);
            db.Save(state);
            var current=new WatchSession();
            Watch.Update(state,season,ep,file,current,59,60,300,1);
            if(interrupted){
                using var writer=new SqliteConnection(new SqliteConnectionStringBuilder{
                    DataSource=Path.Combine(root,"library.sqlite3"),Pooling=false}.ToString());
                writer.Open();
                using var tx=writer.BeginTransaction();
                try{db.SavePlayback(season,current);check(false,"checkpoint must fail while locked");}
                catch(Store.WriterBusy){}
                tx.Rollback();
            }
            var edits=new ProfileWrites(db,state);
            new SeasonEdits(s=>edits.Flush(s)).Favorite(season);
            var folder=Path.Combine(root,"daily");
            var jobs=new BackupCoordinator(db,()=>folder,edits.Save,()=>edits.Flush());
            await jobs.Automatic(true);
            using var copy=new Store(Path.Combine(root,"copy"));
            copy.Restore(Directory.EnumerateFiles(folder,"*.zip").Single());
            var recovered=copy.Load();
            var restored=recovered.Seasons.Single();
            check(restored.Favorite&&restored.AutoStartSeconds==60&&restored.Episodes.Single().Files.Single().Position==60&&
                recovered.History.Count==2&&recovered.History.Sum(s=>s.Seconds)==60&&
                recovered.History.SingleOrDefault(s=>s.Id==current.Id)?.Seconds==1,
                $"automatic snapshot keeps session and progress together after edit, interrupted={interrupted}");
            Watch.Update(state,season,ep,file,current,60,61,300,1);
            edits.Flush(season);
            using var reader=new Store(root);
            var committed=reader.Load();
            check(committed.History.Count==2&&committed.History.Single(s=>s.Id==current.Id).Seconds==2,
                "next edit updates the same history row without duplicating it");
        }
    }

    static async Task RemoveWhileScanning(string temporary,Action<bool,string> check)
    {
        foreach(var mode in new[]{"only","keep","rollback"}){
            var root=Path.Combine(temporary,"watch-removal-"+mode);
            var a=Directory.CreateDirectory(Path.Combine(root,"A")).FullName;
            var b=Directory.CreateDirectory(Path.Combine(root,"B")).FullName;
            var x=Path.Combine(a,"Sample S01E01.mkv");
            var y=Path.Combine(b,"Sample S01E02.mkv");
            File.WriteAllText(x,"original");File.WriteAllText(y,"second");
            var profile=Path.Combine(root,"db");
            using var db=new Store(profile);
            var state=db.Load();state.Roots.Add(a);
            if(mode=="keep")state.Roots.Add(b);
            db.Save(state);
            var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release=new ManualResetEventSlim();
            ParsedName Parse(string path,out bool named)
            {
                if(path==x){started.TrySetResult();release.Wait(TimeSpan.FromSeconds(8));}
                return MediaNames.Parse(path,out named);
            }
            int saves=0;
            var session=new ImportSession(state,()=>{db.Save(state);saves++;},parse:Parse);
            var scan=session.Run(state.Roots.Select(p=>Path.Combine(p,".")).ToArray(),true,null,false);
            try{
                await started.Task.WaitAsync(TimeSpan.FromSeconds(6));
                new MediaEdits(state,()=>{if(mode=="rollback")throw new IOException();db.Save(state);}).RemoveRoot(a);
            }catch(IOException)when(mode=="rollback"){}
            finally{release.Set();}
            await scan;
            using var reader=new Store(profile);
            var reopened=reader.Load();
            string[] expected=mode=="only"?[]:[mode=="keep"?b:a];
            check(state.Roots.SequenceEqual(expected)&&reopened.Roots.SequenceEqual(expected)&&saves==expected.Length,
                $"late scan respects committed watch removal and rollback ({mode})");
            var files=reopened.Seasons.SelectMany(s=>s.Episodes).SelectMany(e=>e.Files).Select(f=>f.Path);
            check(files.SequenceEqual(expected.Select(p=>p==b?y:x))&&File.ReadAllText(x)=="original",
                $"only current roots contribute files ({mode})");
            if(mode=="only"){
                await session.Run([a],false,null,false);
                check(state.Roots.SequenceEqual([a])&&state.Seasons.Single().Episodes.Single().Files.Single().Path==x,
                    "a later manual import may explicitly restore the folder");
            }
        }
    }

    internal static async Task Run(string temporary,Action<bool,string> check)
    {
        CheckpointContention(temporary,check);
        await BackupDuringPlayback(temporary,check);
        await RemoveWhileScanning(temporary,check);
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
