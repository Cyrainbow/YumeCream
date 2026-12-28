using System.Text.Json;
using AnimeDesk;
using Microsoft.Data.Sqlite;

static class ImportCommitChecks
{
    internal static async Task Run(string temporary,Action<bool,string> check)
    {
        VerifyRetention(temporary,check);
        VerifyOwnership(check);
        string db=Path.Combine(temporary,"commit-db");
        string root=Directory.CreateDirectory(Path.Combine(temporary,"commit-files")).FullName;
        string path=Path.Combine(root,"CommitTest S01E01.mkv");
        File.WriteAllText(path,"synthetic video");
        var state=new LibraryState();
        var originalRoots=state.Roots;
        var originalFilter=state.Prefs.Filters;
        originalFilter.Add("收藏","已收藏");
        int manual=0,committed=0,delayed=0;
        ImportSession Start(Store owner){
            var edits=new ShelfPreferences(state.Prefs,()=>delayed++);
            void Save(){committed++;owner.Save(state);}
            return new(state,Save,saveManual:()=>{manual++;edits.SaveImport(Save);});
        }
        using(var store=new Store(db)){
            store.Save(state);
            // The header has already been written when insertion of the new
            // season fails. Check the SQLite transaction and the live state.
            using var fault=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=Path.Combine(db,"library.sqlite3"),Mode=SqliteOpenMode.ReadWrite,Pooling=false
            }.ToString());
            fault.Open();
            using var command=fault.CreateCommand();
            command.CommandText="CREATE TRIGGER fail_season BEFORE INSERT ON records WHEN NEW.kind='season' "+
                "BEGIN SELECT RAISE(ABORT,'injected season failure'); END";
            command.ExecuteNonQuery();
            var session=Start(store);
            bool failed=false;
            try{await session.Run([root],false,null,false);}
            catch(SqliteException ex)when(ex.Message.Contains("injected season failure")){failed=true;}
            check(failed&&!session.Busy&&state.Roots==originalRoots&&state.Roots.Count==0&&state.Seasons.Count==0,
                "failed import restores existing collections and unlocks scanning");
            check(manual==1&&committed==1&&delayed==0&&state.Prefs.Filters==originalFilter&&originalFilter.Count==1,
                "failed import restores filter identity without queueing another save");
            command.CommandText="DROP TRIGGER fail_season";
            command.ExecuteNonQuery();
            using(var verify=new Store(db))check(verify.Load().Roots.Count==0,"SQLite abort restores previous header");
            state.Prefs.Offline=true;
            store.Save(state);
        }
        using(var store=new Store(db)){
            state=store.Load();
            check(state.Prefs.Offline&&state.Seasons.Count+state.Roots.Count==0,"later save cannot resurrect failed import");
            check(state.Prefs.Filters.GetValueOrDefault("收藏")=="已收藏","failed import cannot clear filters on unrelated save and restart");
            var scan=await LibraryScanner.ScanAsync(state,[root]);
            bool cancelled=false;
            try{LibraryImport.Apply(state,scan,[root],null,()=>throw new Exception("unexpected save"),new(true));}
            catch(OperationCanceledException){cancelled=true;}
            check(cancelled&&state.Roots.Count+state.Seasons.Count==0,"cancelled reconciliation preserves live library");
            var session=Start(store);
            check(state.Prefs.Filters.Count==1&&committed==1&&delayed==0,"cancelled import leaves filters and writes untouched");
            var result=await session.Run([root],false,null,false);
            check(manual==2&&committed==2&&delayed==0&&state.Prefs.Filters.Count==0,
                "manual retry commits one header and no delayed filter write");
            check(result is {FirstImport:true}&&state.Roots.Single()==root&&
                state.Seasons.Single().Episodes.Single().Files.Single().Path==path,"explicit retry imports once");
        }

        using(var store=new Store(db))state=store.Load();
        check(state.Prefs.Filters.Count==0,"manually cleared filter persists after reloading");
        var season=state.Seasons.Single();
        var episode=season.Episodes.Single();
        var file=episode.Files.Single();
        episode.PreferredFileId=file.Id;
        episode.Watched=true;
        var history=new WatchSession();
        Watch.Update(state,season,episode,file,history,0,10,120,10);
        var shot=new Capture{SeasonId=season.Id,EpisodeId=episode.Id,FileId=file.Id,Path="shots/test.png"};
        state.Captures.Add(shot);
        var dest=new Season{Series="Destination",Name="Destination",Draft="草稿",DraftActive=true};
        var next=new Episode{Number=2};
        dest.Episodes.Add(next);
        state.Seasons.Add(dest);
        var rule=new FolderBinding(root,season.Id,0);
        state.FolderRules.Add(rule);
        var roots=state.Roots;
        var rules=state.FolderRules;
        var ignored=state.IgnoredPaths;

        static void Fail()=>throw new IOException("simulated full disk");
        var edits=new MediaEdits(state,Fail);
        async Task Reject(string name,Func<Task> operation)
        {
            var before=JsonSerializer.Serialize(state);
            bool failed=false;
            try{await operation();}catch(IOException){failed=true;}
            check(failed&&JsonSerializer.Serialize(state)==before&&state.Roots==roots&&state.FolderRules==rules&&
                state.IgnoredPaths==ignored&&state.Seasons[0]==season&&season.Episodes.Single()==episode&&
                state.History.Single()==history&&state.Captures.Single()==shot,name+" rollback retains identities");
        }
        Task RejectEdit(string name,Action operation)=>Reject(name,()=>{operation();return Task.CompletedTask;});
        string moved=Path.Combine(temporary,"moved");
        await RejectEdit("move root",()=>edits.MoveRoot(root,moved));
        await RejectEdit("remove root",()=>edits.RemoveRoot(root));
        await RejectEdit("unbind",()=>edits.Unbind(root));
        episode.PreferredFileId="";
        await RejectEdit("default version",()=>edits.SetDefault(episode,file));
        episode.PreferredFileId=file.Id;
        await RejectEdit("detach",()=>edits.Detach(file));
        check(episode.Files.Single()==file&&episode.DetachedVersions==null&&state.IgnoredPaths.Count==0,
            "failed detach retains active version and default");
        LibraryScanner.Detach(state,file);
        var detached=episode.DetachedVersions;
        await RejectEdit("move detached",()=>edits.MoveRoot(root,moved));
        var imports=new ImportSession(state,Fail);
        await Reject("reattach",()=>imports.Run([path],false,null,false));
        check(episode.DetachedVersions==detached&&detached!.Single().File==file&&state.IgnoredPaths.Contains(path),
            "failed reattachment restores the previous version object and ignore rule");
        LibraryScanner.Apply(state,await LibraryScanner.ScanAsync(state,[path]));
        await Reject("explicit link",()=>imports.Run([path],false,dest,false));
        await RejectEdit("reassign",()=>edits.Reassign(season,file,[(file,2)],dest.Series,1,"正片",true));
        check(episode.Files.Single()==file&&next.Files.Count==0&&!next.Watched&&state.FolderRules.Single()==rule,
            "failed move restores both episodes and binding");
        bool stale=false;
        try{edits.Reassign(season,file,[(file,2),(new MediaFile(),3)],"New season",1,"正片",true);}
        catch(InvalidOperationException){stale=true;}
        check(stale&&state.Seasons.Count==2&&episode.Files.Single()==file&&history.SeasonId==season.Id&&
            shot.EpisodeId==episode.Id&&state.FolderRules.Single()==rule,"failure in batch undoes earlier move and implicit season");

        state.Prefs.WatchFolders=false;
        string renamed=Path.Combine(root,"CommitTest S01E03.mkv");
        File.Move(path,renamed);
        check(await edits.RefreshAsync(()=>true)==0&&file.Problem=="","closing skips late availability result");
        await Reject("refresh",()=>edits.RefreshAsync());
        await Reject("rescan move",()=>imports.Run([],false,null,true));
        File.WriteAllText(path,"replacement with a different signature");
        await Reject("rescan replacement",()=>imports.Run([],false,null,true));
        check(episode.Files.Single()==file&&file.Path==path&&file.Position==10&&File.Exists(renamed)&&
            File.ReadAllText(path)=="replacement with a different signature","rollback never changes real files");

        // A late position and an unrelated draft must survive a write error.
        var concurrent=new MediaEdits(state,()=>{file.Position=15;history.Seconds=15;dest.Draft="新草稿";Fail();});
        try{concurrent.Reassign(season,file,[(file,2)],dest.Series,1,"正片",true);}
        catch(IOException){}
        check(file.Position==15&&history.Seconds==15&&dest.Draft=="新草稿"&&history.SeasonId==season.Id&&
            shot.SeasonId==season.Id&&episode.Files.Single()==file,"rollback excludes concurrent progress and draft");
        using(var store=new Store(db)){state.Prefs.AutoStart=false;store.Save(state);}
        using(var store=new Store(db)){
            state=store.Load();
            season=state.Seasons.Single(s=>s.Id==season.Id);
            dest=state.Seasons.Single(s=>s.Id==dest.Id);
            episode=season.Episodes.Single();
            file=episode.Files.Single();
            check(state.Roots.Single()==root&&file.Path==path&&file.Position==15&&episode.PreferredFileId==file.Id&&
                dest.Draft=="新草稿"&&state.History.Single().SeasonId==season.Id&&state.Captures.Single().EpisodeId==episode.Id&&
                state.FolderRules.Single()==rule&&state.IgnoredPaths.Count==0,"no failed changes after unrelated save and restart");
            var retry=new MediaEdits(state,()=>store.Save(state));
            check(retry.Reassign(season,file,[(file,2)],dest.Series,1,"正片",true)==dest,"explicit reassign retry");
        }
        using(var verify=new Store(db)){
            var saved=verify.Load();
            var entry=saved.Seasons.SelectMany(s=>s.Episodes).Single(e=>e.Files.Any());
            check(entry.Files.Single().Id==file.Id&&entry.Watched&&entry.Id==next.Id&&saved.History.Single().EpisodeId==next.Id&&
                saved.Captures.Single().EpisodeId==next.Id&&saved.FolderRules.Single().SeasonId==dest.Id,
                "successful retry moves version, history, shot and folder rule exactly once");
        }
    }

    static void VerifyRetention(string root,Action<bool,string> check)
    {
        void Move(string name,Action<LibraryState,Season,Season>? protect)
        {
            var file=new MediaFile{Path=Path.Combine(root,"Test S01E01.mkv")};
            var source=new Season{Name="Test",Series="Test",Episodes=[new(){Number=1,Files=[file]}]};
            var dest=new Season{Name="Chosen",Series="Chosen"};
            var state=new LibraryState{Seasons=[source,dest]};
            protect?.Invoke(state,source,dest);
            new MediaEdits(state,()=>{}).Reassign(source,file,[(file,1)],dest.Series,1,"正片",false);
            check(state.Seasons.Contains(source)==(protect!=null)&&source.Episodes.Count==0&&
                dest.Episodes.Single().Files.Single()==file,"empty season retention "+name);
        }
        Move("unused",null);
        Move("hero",(state,source,_)=>state.Prefs.HeroId=source.Id);
        Move("folder",(state,source,_)=>state.FolderRules.Add(new(root,source.Id,0)));
        Move("prior season",(_,source,dest)=>dest.SeasonDecision=new(source.Id,"Chosen",1,true));
        Move("explicitly separate",(_,source,dest)=>dest.SeasonDecision=new(source.Id,"Chosen",1,false));
        Move("grouping decision",(_,source,dest)=>source.SeasonDecision=new(dest.Id,"Test",1,true));
        Move("import identity",(_,source,_)=>source.ImportSource=new("Original",1));
        Move("manual summary",(_,source,_)=>source.Summary="Edited");

        const string title="Sora no Post Office";
        Season Card(string name,string tag,string folder="")=>new(){Name=name,Series=name,Episodes=[new(){
            Number=1,Files=[new(){Path=Path.Combine(root,folder,$"[Group][{title}]{tag}[1080P][BDRip][HEVC-10bit][FLACx2].mkv"),
                Fingerprint="sample-"+tag}]}]};
        var main=Card(title,"[01]");
        var extra=Card("Tokuten","[Tokuten][01]","特典映像");
        var legacy=new LibraryState{Roots=[root],Seasons=[main,extra]};
        main.SeasonDecision=new(extra.Id,title,1,false);
        check(LibraryScanner.RepairLegacyExtras(legacy)==0&&legacy.Seasons.Contains(extra),"legacy repair respects season decision");
        main.SeasonDecision=null;
        check(LibraryScanner.RepairLegacyExtras(legacy)==1&&!legacy.Seasons.Contains(extra),"unreferenced legacy extra still repaired");
    }

    static void VerifyOwnership(Action<bool,string> check)
    {
        var file=new MediaFile();
        var episode=new Episode{Number=1,Files=[file]};
        var owner=new Season{Series="原季",Episodes=[episode]};
        var otherEpisode=new Episode{Number=1,Files=[new(){Id=file.Id}]};
        var other=new Season{Series="另一季",Episodes=[otherEpisode]};
        var state=new LibraryState{Seasons=[owner,other]};
        foreach(var pair in new[]{(owner,episode),(other,otherEpisode)}){
            state.History.Add(new(){SeasonId=pair.Item1.Id,EpisodeId=pair.Item2.Id,FileId=file.Id});
            state.Captures.Add(new(){SeasonId=pair.Item1.Id,EpisodeId=pair.Item2.Id,FileId=file.Id});
        }
        var before=JsonSerializer.Serialize(state);
        bool refused=false;
        try{LibraryScanner.Reassign(state,file,other.Series,1,1,"正片",target:other);}
        catch(InvalidOperationException){refused=true;}
        check(refused&&before==JsonSerializer.Serialize(state),"refuse ambiguous target without removing the original");
        var moved=LibraryScanner.Reassign(state,file,"目标",1,2,"正片");
        check(state.History[0].EpisodeId==moved.Id&&state.Captures[0].EpisodeId==moved.Id&&
            state.History[1].SeasonId==other.Id&&state.Captures[1].SeasonId==other.Id&&
            state.History[1].EpisodeId==otherEpisode.Id&&state.Captures[1].EpisodeId==otherEpisode.Id,
            "same file ID in a different season never moves another history or screenshot");
        moved.Files.Add(new(){Id=file.Id});
        refused=false;
        before=JsonSerializer.Serialize(state);
        try{LibraryScanner.Reassign(state,file,"新目标",1,3,"正片");}
        catch(InvalidOperationException){refused=true;}
        check(refused&&before==JsonSerializer.Serialize(state),"ambiguous source cannot create a phantom season");
    }
}
