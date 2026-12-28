using AnimeDesk;
using Microsoft.Data.Sqlite;
using System.Text.Json;

internal static class ContentCheckTests
{
    enum Route { Rescan,Folder,File }
    static readonly DateTime Stamp=new(2024,3,19,10,11,12,DateTimeKind.Utc);

    static void Write(string path,byte version)
    {
        // Equal size and timestamp, equal first and last sample, different middle.
        var bytes=new byte[512*1024];
        bytes[bytes.Length/2]=version;
        File.WriteAllBytes(path,bytes);
        File.SetLastWriteTimeUtc(path,Stamp);
    }

    static IEnumerable<Episode> Episodes(LibraryState state)=>state.Seasons.SelectMany(s=>s.Episodes);
    static MediaFile Current(LibraryState state)=>Episodes(state).SelectMany(e=>e.Files).Single();
    static MediaFile[] Versions(LibraryState state)=>Episodes(state).SelectMany(Watch.AllVersions).ToArray();
    static LibraryState Restart(string db,LibraryState state)
    {
        using(var store=new Store(db))store.Save(state);
        using(var store=new Store(db))return store.Load();
    }

    static async Task<LibraryState> Seed(string path,bool standalone=false)
    {
        Write(path,1);
        var state=new LibraryState();
        await new ImportSession(state,()=>{}).Run([standalone?path:Path.GetDirectoryName(path)!],false,null,false);
        var season=state.Seasons.Single();
        var ep=season.Episodes.Single();
        var first=ep.Files.Single();
        ep.PreferredFileId=first.Id;
        Watch.Update(state,season,ep,first,new(),0,49,120,49);
        state.Captures.Add(new(){Path="shots/a.png",FileId=first.Id,EpisodeId=ep.Id,SeasonId=season.Id,Position=29});
        return state;
    }

    internal static async Task Run(string tmp,Action<bool,string> check)
    {
        var root=Directory.CreateDirectory(Path.Combine(tmp,"content-check")).FullName;
        foreach(var route in Enum.GetValues<Route>())
            await VerifyEntry(Path.Combine(root,route.ToString()),route,check);
        await OpenProtection(Path.Combine(root,"open"),check);
        await Unavailable(Path.Combine(root,"unavailable"),check);
        await StalePreview(Path.Combine(root,"preview"),check);
        await FailedCommit(Path.Combine(root,"abort"),check);
        Console.WriteLine("Checked same-size same-time first overwrite, rescans, preview, cancellation and SQLite rollback");
    }

    static async Task VerifyEntry(string dir,Route route,Action<bool,string> check)
    {
        string folder=Directory.CreateDirectory(Path.Combine(dir,"library")).FullName;
        string path=Path.Combine(folder,"Series S01E01.mkv");
        string db=Path.Combine(dir,"db");
        var state=await Seed(path,route==Route.File);
        var first=Current(state);
        var firstId=first.Id;
        string firstSignature=first.Fingerprint;
        int saves=0;
        ImportSession Session()=>new(state,()=>saves++);
        Task Manual()=>Session().Run(route switch{Route.Rescan=>[],Route.Folder=>[folder],_=>[path]},
            false,null,route==Route.Rescan);
        if(route!=Route.File){
            await Session().Run([folder],true,null,false);
            check(saves==0,route+" unchanged automatic scan leaves the library untouched");
        }
        Write(path,2);
        check(first.Size==new FileInfo(path).Length&&first.ModifiedTicks==File.GetLastWriteTimeUtc(path).Ticks&&
            !await LibraryScanner.CanResumeAsync(first),route+" equal metadata cannot authorise startup resume");
        if(route==Route.File){
            File.WriteAllText(Path.Combine(folder,"Unrelated S01E02.mkv"),"private sibling");
            await Session().Run([],false,null,true);
            check(first.Problem!=""&&Current(state)==first&&first.Position==49&&state.Roots.Count==0,
                "standalone rescan isolates a changed cut without importing siblings");
        }else{
            await Session().Run([folder],true,null,false);
            check(first.Position==49&&state.History.Single().FileId==firstId&&state.Captures.Single().FileId==firstId,
                route+" background discovery never transfers progress");
            if(route==Route.Rescan){
                string before=JsonSerializer.Serialize(state);
                var staged=await LibraryScanner.RescanAsync(state);
                check(staged.Entries.TryGetValue(path,out var entry)&&entry.Error==""&&entry.Fingerprint!=firstSignature&&
                    before==JsonSerializer.Serialize(state),"manual rescan reads the first changed content before committing");
            }
        }
        await Manual();
        state=Restart(db,state);
        var second=Current(state);
        var prior=Episodes(state).SelectMany(e=>e.DetachedVersions??[]).SingleOrDefault(v=>v.File.Id==firstId);
        bool split=second.Id!=firstId&&second.Position==0&&second.Pending&&second.Fingerprint!=firstSignature&&
            prior is {Preferred:true,File:{Position:49,Path:"",Overwritten:not null}}&&
            prior.File.Fingerprint==firstSignature&&prior.File.Overwritten.Fingerprint==firstSignature&&
            Versions(state).Length==2&&state.History.Single().FileId==firstId&&state.Captures.Single().FileId==firstId;
        check(split,$"{route} first equal-time overwrite keeps both cuts separate, versions={Versions(state).Length} position={second.Position}");
        if(!split)return;

        foreach(var item in new[]{(Content:(byte)1,Id:firstId,Position:49),(Content:(byte)2,Id:second.Id,Position:0)}){
            Write(path,item.Content);
            await Manual();
            state=Restart(db,state);
            var live=Current(state);
            check(live.Id==item.Id&&live.Position==item.Position&&live.Pending==(item.Content==2)&&
                Versions(state).Length==2&&state.History.Single().FileId==firstId&&state.Captures.Single().FileId==firstId,
                route+" round trip reuses the correct identity after reopening");
        }
        File.SetLastWriteTimeUtc(path,Stamp.AddMinutes(5));
        await Manual();
        var same=Current(state);
        check(same.Id==second.Id&&same.Fingerprint==second.Fingerprint&&
            same.ModifiedTicks==File.GetLastWriteTimeUtc(path).Ticks&&Versions(state).Length==2,
            route+" timestamp-only change retains the existing cut");
        if(route==Route.File)check(state.Roots.Count==0,"standalone file verification does not add a watched root");
    }

    static async Task OpenProtection(string dir,Action<bool,string> check)
    {
        var path=Path.Combine(Directory.CreateDirectory(dir).FullName,"Lock S01E01.mkv");
        var state=await Seed(path);
        var cut=Current(state);
        var source=MediaContent.Of(cut);
        using(var lease=await source.AcquireAsync(default)){
            bool refused=false;
            try{using var writer=File.Open(path,FileMode.Open,FileAccess.Write,FileShare.ReadWrite);}
            catch(IOException){refused=true;}
            check(refused&&await LibraryScanner.CanResumeAsync(cut),"open file denies a writer but allows another verified reader");
        }
        using(var writer=File.Open(path,FileMode.Open,FileAccess.Write,FileShare.ReadWrite)){
            try{using var lease=await source.AcquireAsync(default);check(false,"writer was accepted");}
            catch(InvalidOperationException ex){check(ex.Message.Contains("暂时无法读取"),"writer is not reported as a changed cut");}
        }
        using var cancelled=new CancellationTokenSource();
        cancelled.Cancel();
        try{using var lease=await source.AcquireAsync(cancelled.Token);check(false,"cancelled open was accepted");}
        catch(OperationCanceledException){check(true,"cancelled before opening");}
        Write(path,2);
        try{using var lease=await source.AcquireAsync(default);check(false,"new bytes reused prior progress");}
        catch(InvalidOperationException ex){check(ex.Message.Contains("内容已变化")&&cut.Position==49,"content change retains prior position");}
        File.Delete(path);
        check(!await LibraryScanner.CanResumeAsync(cut)&&cut.Problem=="","missing media cannot authorize resume or edit state");
    }

    static async Task Unavailable(string dir,Action<bool,string> check)
    {
        string folder=Directory.CreateDirectory(dir).FullName;
        string path=Path.Combine(folder,"Unavailable S01E04.mkv");
        var state=await Seed(path);
        var initial=Current(state);
        var session=new ImportSession(state,()=>{});
        bool Protected()=>Current(state)==initial&&initial.Position==49&&initial.Problem!=""&&Versions(state).Length==1;
        using(var locked=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
            await session.Run([],false,null,true);
            check(Protected(),"manual verification cannot trust cached metadata when a writer holds the file");
        }
        File.WriteAllBytes(path,[]);
        await session.Run([folder],false,null,false);
        check(Protected(),"zero-byte incomplete file never replaces a saved cut");
        Write(path,1);
        await session.Run([],false,null,true);
        check(Current(state)==initial&&initial.Problem==""&&initial.Position==49,"released original is usable again");
        Write(path,2);
        string before=JsonSerializer.Serialize(state);
        using var stop=new CancellationTokenSource();
        stop.Cancel();
        bool cancelled=false;
        try{await LibraryScanner.RescanAsync(state,stop.Token);}catch(OperationCanceledException){cancelled=true;}
        check(cancelled&&before==JsonSerializer.Serialize(state),"cancelled manual verification cannot mutate the library");
        var staged=await LibraryScanner.RescanAsync(state);
        cancelled=false;
        try{LibraryImport.Apply(state,staged,[],null,()=>throw new IOException(),stop.Token);}
        catch(OperationCanceledException){cancelled=true;}
        check(cancelled&&before==JsonSerializer.Serialize(state),"cancellation after verification prevents commit");
    }

    static async Task StalePreview(string dir,Action<bool,string> check)
    {
        var folder=Directory.CreateDirectory(dir).FullName;
        var path=Path.Combine(folder,"Preview S01E05.mkv");
        var state=await Seed(path);
        var season=state.Seasons.Single();
        int saves=0;
        var session=new ImportSession(state,()=>saves++);
        var before=JsonSerializer.Serialize(state);
        var preview=await session.PreviewLink([path],season);
        Write(path,2);
        bool refused=false;
        try{await session.Run([path],false,season,false,preview);}
        catch(InvalidOperationException){refused=true;}
        check(refused&&saves==0&&!session.Busy&&before==JsonSerializer.Serialize(state),
            "same metadata replacement of a known cut invalidates a stale assignment preview");

        // Cancel at the host's commit check, after the real read has returned.
        // No dependency on whether disk I/O happens to finish within a timer.
        var current=await session.PreviewLink([path],season);
        ImportSession? interrupted=null;
        interrupted=new(state,()=>saves++,()=>{interrupted!.Cancel();return true;});
        bool cancelled=false;
        try{await interrupted.Run([path],false,season,false,current);}
        catch(OperationCanceledException){cancelled=true;}
        check(cancelled&&saves==0&&!interrupted.Busy&&before==JsonSerializer.Serialize(state),
            "cancelling the active session between the content check and assignment leaves no changes");
    }

    static async Task FailedCommit(string dir,Action<bool,string> check)
    {
        string folder=Directory.CreateDirectory(Path.Combine(dir,"library")).FullName;
        string path=Path.Combine(folder,"Retry S01E02.mkv");
        string db=Path.Combine(dir,"db");
        var state=await Seed(path);
        var first=Current(state);
        using(var store=new Store(db)){
            store.Save(state);
            Write(path,2);
            var before=JsonSerializer.Serialize(state);
            using var fault=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=Path.Combine(db,"library.sqlite3"),Mode=SqliteOpenMode.ReadWrite,Pooling=false
            }.ToString());
            fault.Open();
            using var command=fault.CreateCommand();
            command.CommandText="CREATE TRIGGER reject_replace BEFORE INSERT ON records WHEN NEW.kind='season' "+
                "BEGIN SELECT RAISE(ABORT,'injected replacement failure'); END";
            command.ExecuteNonQuery();
            var session=new ImportSession(state,()=>store.Save(state));
            bool failed=false;
            try{await session.Run([],false,null,true);}
            catch(SqliteException e)when(e.Message.Contains("injected replacement failure")){failed=true;}
            command.CommandText="DROP TRIGGER reject_replace";
            command.ExecuteNonQuery();
            check(failed&&!session.Busy&&Current(state)==first&&before==JsonSerializer.Serialize(state),
                "aborted SQLite write leaves the original cut and object graph intact");
            state.Prefs.Offline=true;
            store.Save(state);
        }
        using(var store=new Store(db)){
            state=store.Load();
            check(state.Prefs.Offline&&Versions(state).Length==1&&Current(state).Id==first.Id&&Current(state).Position==49,
                "unrelated save and restart cannot resurrect a failed overwrite");
            await new ImportSession(state,()=>store.Save(state)).Run([],false,null,true);
        }
        using(var store=new Store(db))state=store.Load();
        check(Versions(state).Length==2&&Current(state).Position==0&&Current(state).Pending&&
            Versions(state).Single(v=>v.Id==first.Id).Position==49,
            "explicit retry commits one replacement and retains the original progress");
    }
}
