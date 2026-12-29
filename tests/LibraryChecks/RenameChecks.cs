using AnimeDesk;
using Microsoft.Data.Sqlite;

static class RenameChecks
{
    enum Route { File,WatchedFolder,OtherFolder,Link,ManualLink,Alias,Rollback,Copy,Locked,Changed,Contradiction,
        TwoNew,TwoOld,OtherSeason,Returned,Stale,Detached,Disconnected,WasLocked,WasEmpty }
    enum Rival { Detached,Overwritten,BothParked }

    static IEnumerable<MediaFile> Files(LibraryState state)=>
        state.Seasons.SelectMany(s=>s.Episodes).SelectMany(e=>e.Files);

    internal static async Task Run(string tmp,Action<bool,string> check)
    {
        foreach(var route in Enum.GetValues<Route>())
            await Verify(route,Path.Combine(tmp,"rename-"+route),check);
        foreach(var rival in Enum.GetValues<Rival>())
        foreach(bool folder in new[]{true,false})
            await Collision(rival,folder,Path.Combine(tmp,$"rival-{rival}-{folder}"),check);
        Console.WriteLine($"Checked {Enum.GetValues<Route>().Length} rename cases and {Enum.GetValues<Rival>().Length*2} parked rivals, including SQLite reopen");
    }

    static async Task Collision(Rival rival,bool folder,string root,Action<bool,string> check)
    {
        string label=$"rename rival {rival}/{(folder?"folder":"file")}";
        var dir=Directory.CreateDirectory(Path.Combine(root,"new")).FullName;
        var a=Path.Combine(root,"Orbit S01E01.mkv");
        var b=Path.Combine(root,"Orbit S01E02.mkv");
        var c=Path.Combine(dir,"Orbit S01E01 [1080p].mkv");
        var db=Path.Combine(root,"db");
        File.WriteAllText(a,"sample A");
        File.Copy(a,b);
        var state=new LibraryState();
        void Save(){using var writer=new Store(db);writer.Save(state);}
        void Reopen(){using var reader=new Store(db);state=reader.Load();}
        var session=new ImportSession(state,Save);
        await session.Run([a],false,null,false);
        await session.Run([b],false,null,false);
        var season=state.Seasons.Single();
        MediaFile Watched(string path,int seconds){
            var ep=season.Episodes.Single(e=>e.Files.Any(f=>f.Path==path));
            var cut=ep.Files.Single();
            Watch.Update(state,season,ep,cut,new(),0,seconds,180,seconds);
            state.Captures.Add(new(){SeasonId=season.Id,EpisodeId=ep.Id,FileId=cut.Id,Path=$"shots/{seconds}.png"});
            return cut;
        }
        var first=Watched(a,85);
        var second=Watched(b,27);
        File.Move(b,c);
        if(rival==Rival.Detached)LibraryScanner.Detach(state,second);
        else{
            File.WriteAllText(b,"a replacement");
            await session.Run([b],false,null,false);
        }
        if(rival==Rival.BothParked)LibraryScanner.Detach(state,first);
        File.Delete(a);
        Save();
        Reopen();
        string[] paths=[folder?dir:c];
        await new ImportSession(state,Save).Run(paths,false,null,false);
        Reopen();
        var active=Files(state).Single(f=>f.Path==c);
        var versions=state.Seasons.SelectMany(s=>s.Episodes).SelectMany(Watch.AllVersions).ToArray();
        check(active.Id!=first.Id&&active.Id!=second.Id&&active.Pending&&active.Position==0&&
            !await LibraryScanner.CanResumeAsync(active),
            $"{label} expected new pending version, got first={active.Id==first.Id} second={active.Id==second.Id} position={active.Position}");
        check(versions.Single(f=>f.Id==first.Id) is {Position:85} old&&old.Path==a&&
            versions.Single(f=>f.Id==second.Id) is {Position:27} other&&!Files(state).Contains(other)&&
            state.History.Select(h=>h.FileId).ToHashSet().SetEquals([first.Id,second.Id])&&
            state.Captures.Select(s=>s.FileId).ToHashSet().SetEquals([first.Id,second.Id]),
            label+" retains both prior identities and references");
    }

    static async Task Verify(Route route,string root,Action<bool,string> check)
    {
        string label="rename "+route;
        string folder=Directory.CreateDirectory(Path.Combine(root,"A")).FullName;
        string other=Directory.CreateDirectory(Path.Combine(root,"B")).FullName;
        string from=Path.Combine(folder,"Orbit S01E01.mkv");
        string to=Path.Combine(route==Route.OtherFolder?other:folder,"Orbit S01E01 [1080p].mkv");
        string extra=Path.Combine(folder,"Orbit S01E02.mkv");
        string db=Path.Combine(root,"db");
        File.WriteAllText(from,"sample A");
        var state=new LibraryState();
        void Save(){using var writer=new Store(db);writer.Save(state);}
        void Reopen(){using var reader=new Store(db);state=reader.Load();}
        await new ImportSession(state,Save).Run([route==Route.WatchedFolder?folder:from],false,null,false);
        var season=state.Seasons.Single();
        var file=Files(state).Single();
        var ep=route==Route.ManualLink?LibraryScanner.Reassign(state,file,"Orbit",1,9,"正片"):season.Episodes.Single();
        ep.PreferredFileId=file.Id;
        Watch.Update(state,season,ep,file,new(),0,85,180,85);
        state.Captures.Add(new(){SeasonId=season.Id,EpisodeId=ep.Id,FileId=file.Id,Path="shots/keep.png",Favorite=true});
        if(route==Route.Contradiction)file.Size++;
        if(route==Route.TwoOld){
            File.Copy(from,extra);
            await new ImportSession(state,Save).Run([extra],false,null,false);
        }
        Save();
        Reopen();
        if(route is Route.WasLocked or Route.WasEmpty){
            if(route==Route.WasEmpty)File.WriteAllText(from,"");
            using(var held=route==Route.WasLocked?File.Open(from,FileMode.Open,FileAccess.Read,FileShare.None):null)
                await new ImportSession(state,Save).Run([],false,null,true);
            Reopen();
            check(Files(state).Single().Problem!="",label+" prior error saved");
            if(route==Route.WasEmpty)File.WriteAllText(from,"sample A");
        }
        if(route is Route.Copy or Route.Locked)File.Copy(from,to);
        else File.Move(from,to);
        if(route==Route.Changed)File.WriteAllText(to,"sample B");
        if(route==Route.Alias)to=@"\\?\"+to;
        if(route==Route.OtherFolder)File.WriteAllText(extra,"unselected sibling");
        if(route==Route.TwoNew)File.Copy(to,extra);
        string[] paths=route==Route.TwoNew?[to,extra]:[to];
        if(route==Route.Rollback){
            var live=Files(state).Single();
            using var fault=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=Path.Combine(db,"library.sqlite3"),Mode=SqliteOpenMode.ReadWrite,Pooling=false
            }.ToString());
            fault.Open();
            using var command=fault.CreateCommand();
            command.CommandText="CREATE TRIGGER reject_move BEFORE INSERT ON records WHEN NEW.kind='season' "+
                "BEGIN SELECT RAISE(ABORT,'rename interrupted'); END";
            command.ExecuteNonQuery();
            bool failed=false;
            try{await new ImportSession(state,Save).Run(paths,false,null,false);}
            catch(SqliteException ex)when(ex.Message.Contains("rename interrupted")){failed=true;}
            check(failed&&Files(state).Single()==live&&live.Path==from&&live.Problem==""&&live.Position==85,
                label+" transaction restores original object and availability");
            command.CommandText="DROP TRIGGER reject_move";
            command.ExecuteNonQuery();
            state.Seasons.Single().Rating=8;
            Save();
            Reopen();
            check(state.Seasons.Single().Rating==8&&Files(state).Single().Path==from,label+" unrelated save keeps rollback");
        }

        var current=state.Seasons.Single();
        var old=Files(state).Single(f=>f.Id==file.Id);
        var queue=PlaybackQueue.Create(current,null,null,_=>"episode",out _);
        var session=new ImportSession(state,Save);
        var target=route switch{
            Route.Link or Route.ManualLink or Route.Returned=>current,
            Route.OtherSeason=>new Season{Series="Orbit",Name="Orbit",Number=2},
            _=>null
        };
        if(route==Route.OtherSeason)state.Seasons.Add(target!);
        var preview=target==null?null:await session.PreviewLink(paths,target);
        if(preview!=null){
            check(old.Path==from&&old.Problem==""&&old.Position==85,label+" preview never commits");
            if(target==current)check(preview.Files.Single() is {Versions:1,Merging:false} row&&row.Number==ep.Number,
                label+" preview keeps the existing slot and version");
        }
        if(route==Route.Returned){
            File.Copy(to,from);
            bool refused=false;
            try{await session.Run(paths,false,target,false,preview);}
            catch(InvalidOperationException){refused=true;}
            check(refused&&Files(state).Single()==old&&old.Path==from&&old.Position==85,
                label+" original returned between preview and commit");
            return;
        }
        if(route is Route.Stale or Route.Detached or Route.Disconnected){
            var scan=await LibraryScanner.ScanAsync(state,paths);
            if(route==Route.Detached)LibraryScanner.Detach(state,old);
            else if(route==Route.Stale)old.ModifiedTicks++;
            else{
                // Simulate a disconnected drive without touching drive mappings.
                var key=MediaContent.Of(old);
                var probe=scan.OriginalChecks![key];
                scan.OriginalChecks[key]=probe with{After="存储设备或共享目录未连接"};
            }
            LibraryImport.Apply(state,scan,paths,null,Save);
            Reopen();
            var kept=state.Seasons.SelectMany(s=>s.Episodes).SelectMany(Watch.AllVersions).Single(f=>f.Id==file.Id);
            check(kept.Path==from&&kept.Position==85&&(!Files(state).Contains(kept))==(route==Route.Detached)&&
                kept.Problem==(route==Route.Disconnected?"存储设备或共享目录未连接":"")&&
                Files(state).Single(f=>f.Path==to).Position==0,label+" inconclusive or obsolete probe cannot transfer a record");
            return;
        }
        using(var locked=route==Route.Locked?File.Open(from,FileMode.Open,FileAccess.Read,FileShare.None):null)
            await session.Run(paths,false,target,false,preview);
        bool move=route is Route.File or Route.WatchedFolder or Route.OtherFolder or Route.Link or
            Route.ManualLink or Route.Alias or Route.Rollback or Route.WasEmpty or Route.WasLocked;
        if(move&&route is not (Route.WasEmpty or Route.WasLocked))
            check(queue!=null&&queue.Resolve(state,queue.Items[queue.Index])==null,label+" old playback callback rejected");
        Reopen();
        var active=Files(state).Single(f=>f.Path==to);
        var original=Files(state).Single(f=>f.Id==file.Id);
        var saved=state.Seasons.Single(s=>s.Id==season.Id).Episodes.Single(e=>e.Id==ep.Id);
        check(saved.Files.Contains(original)&&saved.PreferredFileId==original.Id&&original.Position==85&&
            original.Played is [{Start:0,End:85}]&&original.Fingerprint==file.Fingerprint&&original.Size==file.Size&&
            state.History.Single() is {} history&&history.FileId==file.Id&&history.EpisodeId==ep.Id&&
            state.Captures.Single() is {Favorite:true} shot&&shot.FileId==file.Id&&shot.EpisodeId==ep.Id,
            label+" saved references and playback stay with the original");
        if(move){
            var resumed=PlaybackQueue.Create(state.Seasons.Single(),null,null,_=>"episode",out _);
            check(Files(state).Count()==1&&active==original&&active.Problem==""&&!active.Pending&&
                saved.Number==ep.Number&&active.NumberOrigin==file.NumberOrigin&&
                resumed?.Start.File==active&&resumed.Items[resumed.Index].ResumeSeconds==80&&
                await LibraryScanner.CanResumeAsync(active),
                $"{label} expected 1 cut/old ID/85s/80s queue, got {Files(state).Count()}/{active==original}/{active.Position}/{resumed?.Items[resumed.Index].ResumeSeconds}");
            await new ImportSession(state,Save).Run([],false,null,true);
            Reopen();
            check(Files(state).Count()==1&&Files(state).Single().Id==file.Id&&Files(state).Single().Path==to,
                label+" repeated rescan after restart keeps the same ID");
        }else{
            check(original.Path==from&&active.Id!=file.Id&&active.Position==0&&active.Played.Count==0,
                label+" no copy or uncertain match can inherit the original");
            if(route is Route.TwoNew or Route.TwoOld or Route.Contradiction)
                check(active.Pending,label+" ambiguous evidence needs review");
        }
    }
}
