using AnimeDesk;
using Microsoft.Data.Sqlite;
using System.Text.Json;

internal static class LegacyFingerprintChecks
{
    enum Signature { Missing,Empty,Whitespace,Null }
    enum Size { Different,Equal,Missing }
    enum Entry { Rescan,Monitor,Standalone,Assign }
    enum Fault { None,Io,Sqlite }

    static SqliteConnection Open(string db)
    {
        var connection=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=Path.Combine(db,"library.sqlite3"),Mode=SqliteOpenMode.ReadWrite,Pooling=false
        }.ToString());
        connection.Open();
        return connection;
    }

    // Modify the stored JSON, not the already deserialized model. An absent
    // property must exercise the same decoder as an actual pre-fingerprint DB.
    static void MakeLegacy(string db,Signature kind,Size size)
    {
        using var connection=Open(db);
        using var command=connection.CreateCommand();
        const string field="$.Episodes[0].Files[0].Fingerprint";
        string payload=kind==Signature.Missing?$"json_remove(payload,'{field}')":$"json_set(payload,'{field}',$value)";
        if(kind!=Signature.Missing)
            command.Parameters.AddWithValue("$value",kind switch{Signature.Null=>DBNull.Value,Signature.Empty=>"",_=>" \t "});
        if(size==Size.Missing)payload=$"json_remove({payload},'$.Episodes[0].Files[0].Size')";
        command.CommandText=$"UPDATE records SET payload={payload} WHERE kind='season' AND id='legacy'";
        if(command.ExecuteNonQuery()!=1)throw new InvalidOperationException("Missing synthetic legacy season");
    }

    static string Alias(string path)=>Path.Combine(Path.GetDirectoryName(path)!,".",Path.GetFileName(path))
        .Replace('\\','/').ToUpperInvariant();
    static Season Original(LibraryState state)=>state.Seasons.Single(s=>s.Id=="legacy");
    static MediaFile[] Versions(LibraryState state)=>state.Seasons.SelectMany(s=>s.Episodes).SelectMany(Watch.AllVersions).ToArray();
    static bool Intact(LibraryState state)
    {
        var season=state.Seasons.SingleOrDefault(s=>s.Id=="legacy");
        var episode=season?.Episodes.SingleOrDefault(e=>e.Id=="original");
        if(episode==null||season==null)return false;
        var old=Watch.AllVersions(episode).SingleOrDefault(f=>f.Id=="first");
        return old is {Position:84,Duration:120,Played:[{Start:0,End:84}]}&&string.IsNullOrWhiteSpace(old.Fingerprint)&&
            season.Manual&&season.Status=="看完"&&episode.Watched&&
            state.History is [{SeasonId:"legacy",EpisodeId:"original",FileId:"first",Position:84,Seconds:84}]&&
            state.Captures is [{SeasonId:"legacy",EpisodeId:"original",FileId:"first",Position:32,Favorite:true}];
    }

    internal static async Task Run(string tmp,Action<bool,string> check)
    {
        string root=Path.Combine(tmp,"legacy-signature");
        int cases=0;
        async Task Case(Signature signature,Size size,Entry entry,bool backup=false,Fault fault=Fault.None)
        {
            string label=$"legacy {signature}/{size}/{entry}/{fault}";
            try{await Exercise(Path.Combine(root,(++cases).ToString()),signature,size,entry,backup,fault,
                (ok,description)=>check(ok,label+" "+description));}
            catch(Exception ex){check(false,label+" unexpected "+ex.GetType().Name);}
        }
        foreach(var kind in Enum.GetValues<Signature>()){
            foreach(var size in Enum.GetValues<Size>())await Case(kind,size,Entry.Rescan);
            await Case(kind,Size.Equal,Entry.Monitor);
            await Case(kind,Size.Missing,Entry.Standalone);
            await Case(kind,Size.Different,Entry.Assign,backup:true);
        }
        await Case(Signature.Missing,Size.Equal,Entry.Rescan,backup:true,fault:Fault.Sqlite);
        await Case(Signature.Empty,Size.Different,Entry.Assign,fault:Fault.Io);
        await Unlink(tmp,check);
        Console.WriteLine($"Checked {cases} legacy fingerprint cases with real SQLite payloads");
    }

    static async Task Unlink(string tmp,Action<bool,string> check)
    {
        string dir=Directory.CreateDirectory(Path.Combine(tmp,"unverified-unlink")).FullName;
        var path=Path.Combine(dir,"Series S01E01.mkv");
        File.WriteAllText(path,"new content");
        var old=new MediaFile{Path=path,Position=84};
        var ep=new Episode{Number=1,Files=[old],PreferredFileId=old.Id,Watched=true};
        var season=new Season{Series="Series",Name="Series",Episodes=[ep]};
        var state=new LibraryState{Seasons=[season],Roots=[dir]};
        foreach(var invalid in new[]{new MediaFile{Path=path,Id=""},new MediaFile{Path="",Position=84},
                                      new MediaFile{Path=path,Played=null!}}){
            var slot=new Episode{Files=[invalid]};
            var broken=new LibraryState{Seasons=[new(){Episodes=[slot]}]};
            bool refused=false;
            try{LibraryScanner.Detach(broken,invalid);}catch(InvalidOperationException){refused=true;}
            check(refused&&slot.Files.SingleOrDefault()==invalid&&broken.IgnoredPaths.Count==0,
                "incomplete legacy source cannot be removed or saved as an unreadable archive");
        }
        var before=JsonSerializer.Serialize(state);
        try{new MediaEdits(state,()=>throw new IOException()).Detach(old);}catch(IOException){}
        check(JsonSerializer.Serialize(state)==before&&ep.Files.Single()==old,"unverified detach rollback restores identity");
        string root=Path.Combine(tmp,"archive-db");
        using(var db=new Store(root)){
            void Save()=>db.Save(state);
            var edits=new MediaEdits(state,Save);
            edits.Detach(old);
            var inputs=new ImportSession(state,Save);
            await inputs.Run([dir],true,null,false);
            check(ep.Files.Count==0&&state.IgnoredPaths.Count==1,"automatic discovery respects an explicit legacy unlink");
            var preview=await inputs.PreviewLink([path],season);
            check(preview.Files.Single().Unverified,"archived legacy sample still prompts on explicit reimport");
            await inputs.Run([path],false,season,false,preview);
            var current=ep.Files.Single();
            check(current.Id!=old.Id&&current.Position==0,"manual relink never resurrects an unverified owner");
            edits.SetDefault(ep,current);
            edits.Detach(current);
            var zip=Path.Combine(tmp,"archive-after.zip");
            db.Backup(zip);
            db.Save(new());
            state=db.Restore(zip);
        }
        using var read=new Store(root);
        state=read.Load();
        var saved=state.Seasons.Single().Episodes.Single();
        check(saved.DetachedVersions?.Count==2&&saved.DetachedVersions.Any(v=>v.Preferred&&v.File.Id==old.Id&&
            v.File.Fingerprint==""&&v.File.Position==84)&&saved.Watched,
            "a later default cannot erase an archived legacy preference across backup and reopen");
    }

    static async Task Exercise(string dir,Signature signature,Size size,Entry entry,bool backup,Fault fault,
        Action<bool,string> check)
    {
        string db=Path.Combine(dir,"db");
        string folder=Directory.CreateDirectory(Path.Combine(dir,"video")).FullName;
        string path=Path.Combine(folder,"Legacy S01E01.mkv");
        string shot=Path.Combine(Directory.CreateDirectory(Path.Combine(db,"shots")).FullName,"legacy.png");
        File.WriteAllText(shot,"old capture");
        File.WriteAllText(path,size==Size.Different?"short":"prior cut");
        var stamp=File.GetLastWriteTimeUtc(path);
        var file=new MediaFile{Id="first",Path=Alias(path),Position=84,Duration=120,Played=[new(0,84)],
            Size=new FileInfo(path).Length,ModifiedTicks=stamp.Ticks};
        var ep=new Episode{Id="original",Number=1,Watched=true,PreferredFileId=file.Id,Files=[file]};
        var season=new Season{Id="legacy",Name="Legacy",Series="Legacy",Manual=true,Status="看完",Episodes=[ep]};
        var state=new LibraryState{Roots=entry==Entry.Standalone?[]:[folder],Seasons=[season],
            History=[new(){SeasonId=season.Id,EpisodeId=ep.Id,FileId=file.Id,Seconds=84,Position=84}],
            Captures=[new(){SeasonId=season.Id,EpisodeId=ep.Id,FileId=file.Id,Position=32,Path="shots/legacy.png",Favorite=true}]};
        if(entry==Entry.Assign)state.Seasons.Add(new(){Id="chosen",Name="Chosen",Series="Chosen"});
        using(var store=new Store(db))store.Save(state);
        MakeLegacy(db,signature,size);
        using(var store=new Store(db)){
            if(backup){
                string zip=Path.Combine(dir,"legacy.zip");
                store.Backup(zip);
                store.Save(new());
                state=store.Restore(zip);
            }else state=store.Load();
        }
        check(Intact(state)&&Versions(state).Length==1&&Original(state).Episodes.Single().PreferredFileId=="first",
            "old default, history, capture and manual state load without a signature");
        File.WriteAllText(path,"fresh cut");
        File.SetLastWriteTimeUtc(path,stamp);
        if(entry==Entry.Standalone)File.WriteAllText(Path.Combine(folder,"Sibling S01E02.mkv"),"unselected");
        string[] paths=entry switch{Entry.Rescan=>[],Entry.Monitor=>[folder],_=>[path]};
        Season? Target()=>state.Seasons.SingleOrDefault(s=>s.Id=="chosen");
        SeasonFileLink.Preview? preview=null;
        var prior=Versions(state).Single();
        string before=JsonSerializer.Serialize(state);
        if(Target() is {} target){
            preview=await new ImportSession(state,()=>throw new IOException()).PreviewLink(paths,target);
            var row=preview.Files.Single();
            check(row.Replacement&&row.Unverified&&row.ReplacedOwner!=""&&JsonSerializer.Serialize(state)==before,
                "explicit preview identifies the unverified original owner and makes no changes");
        }
        var scan=await LibraryScanner.ScanAsync(state,[path]);
        bool cancelled=false;
        try{LibraryImport.Apply(state,scan,[path],Target(),()=>throw new IOException(),new CancellationToken(true),preview);}
        catch(OperationCanceledException){cancelled=true;}
        check(cancelled&&JsonSerializer.Serialize(state)==before&&Versions(state).Single()==prior,
            "cancelled assignment leaves all prior values in place");

        Task Run(Action save)=>new ImportSession(state,save).Run(paths,entry==Entry.Monitor,Target(),entry==Entry.Rescan,preview);
        if(fault!=Fault.None){
            using(var store=new Store(db)){
                using var connection=Open(db);
                using var command=connection.CreateCommand();
                if(fault==Fault.Sqlite){
                    command.CommandText="CREATE TRIGGER fail_signature BEFORE INSERT ON records WHEN NEW.kind='season' "+
                        "BEGIN SELECT RAISE(ABORT,'legacy save injection'); END";
                    command.ExecuteNonQuery();
                }
                bool failed=false;
                try{await Run(()=>{if(fault==Fault.Io)throw new IOException();store.Save(state);});}
                catch(IOException)when(fault==Fault.Io){failed=true;}
                catch(SqliteException e)when(fault==Fault.Sqlite&&e.Message.Contains("legacy save injection")){failed=true;}
                if(fault==Fault.Sqlite){
                    command.CommandText="DROP TRIGGER fail_signature";
                    command.ExecuteNonQuery();
                }
                check(failed&&JsonSerializer.Serialize(state)==before&&Versions(state).Single()==prior,
                    "failure restores the same objects and no uncommitted fingerprint");
                state.Prefs.Offline=true;
                store.Save(state);
            }
            using(var store=new Store(db))state=store.Load();
            check(state.Prefs.Offline&&Intact(state)&&Versions(state).Length==1,"unrelated save and restart retain only the old version");
        }
        using(var store=new Store(db))await Run(()=>store.Save(state));
        using(var store=new Store(db))state=store.Load();
        var all=Versions(state);
        var active=state.Seasons.SelectMany(s=>s.Episodes).SelectMany(e=>e.Files).ToList();
        var fresh=active.SingleOrDefault(f=>f.Id!="first"&&FolderBindings.Comparer.Equals(f.Path,path));
        check(Intact(state)&&all.Length==2&&active.All(f=>f.Id!="first"),
            $"old version stays separate and inactive, total={all.Length}");
        check(state.Seasons.SelectMany(s=>s.Episodes).SelectMany(e=>e.DetachedVersions??[])
            .Any(v=>v.File.Id=="first"&&v.Preferred),"old default is preserved with the inactive version");
        check(fresh is {Position:0,Played.Count:0,EndedNaturally:false}&&fresh.Pending==(entry!=Entry.Assign)&&
            fresh.Fingerprint==scan.Entries[path].Fingerprint&&
            (Target()==null||Target()!.Episodes.Any(e=>e.Files.Contains(fresh)))&&
            (entry!=Entry.Standalone||state.Roots.Count==0),"fresh content gets its own owner, identity and progress");
        check(File.ReadAllText(shot)=="old capture"&&File.ReadAllText(path)=="fresh cut","capture and video bytes are preserved");
        using(var store=new Store(db)){
            await new ImportSession(state,()=>store.Save(state)).Run(entry==Entry.Standalone?[path]:[folder],false,null,false);
            state=store.Load();
        }
        check(Intact(state)&&Versions(state).Length==2&&fresh!=null&&Versions(state).Count(f=>f.Id==fresh.Id)==1,
            "repeated import does not duplicate the replacement or revive an unverified version");
    }
}
