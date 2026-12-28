using System.Text.Json;
using AnimeDesk;
using Microsoft.Data.Sqlite;

internal static class MediaTransactionChecks
{
    enum Operation { SetDefault,Detach,Reassign,MoveRoot }

    internal static void Run(string tmp,Action<bool,string> check)
    {
        foreach(var operation in Enum.GetValues<Operation>())
            Verify(operation,Path.Combine(tmp,"media-tx-"+operation),check);
        Console.WriteLine("PASS 4 media operations, IO and SQLite faults, two restarts each");
    }

    static IEnumerable<object> Owners(LibraryState library)
    {
        yield return library.Seasons;
        yield return library.Roots;
        yield return library.IgnoredPaths;
        yield return library.FolderRules;
        yield return library.History;
        yield return library.Captures;
        foreach(var rule in library.FolderRules)yield return rule;
        foreach(var session in library.History)yield return session;
        foreach(var shot in library.Captures)yield return shot;
        foreach(var season in library.Seasons){
            yield return season;
            yield return season.Episodes;
            foreach(var episode in season.Episodes){
                yield return episode;
                yield return episode.Files;
                foreach(var file in episode.Files){
                    yield return file;
                    yield return file.Played;
                }
            }
        }
    }

    static void Verify(Operation op,string directory,Action<bool,string> check)
    {
        string from=Directory.CreateDirectory(Path.Combine(directory,"original")).FullName;
        string to=Directory.CreateDirectory(Path.Combine(directory,"moved")).FullName;
        MediaFile Cut(string name)=>new(){Path=Path.Combine(from,name+".mkv"),Fingerprint=name,Position=13,Played=[new(0,13)]};
        var first=Cut("Test S01E01 [1080p]");
        var alt=Cut("Test S01E01 [720p]");
        var second=Cut("Test S01E02");
        string[] originals=[first.Path,alt.Path,second.Path,Path.Combine(from,"Test S01E01.ass"),Path.Combine(from,"shot.png")];
        foreach(var path in originals)File.WriteAllText(path,"original");
        var one=new Episode{Number=1,Files=[first,alt],Watched=true,PreferredFileId=first.Id};
        var two=new Episode{Number=2,Files=[second],PreferredFileId=second.Id};
        var season=new Season{Name="Test",Series="Test",Episodes=[one,two]};
        var other=new Season{Id="other",Name="Other"};
        var state=new LibraryState{
            Seasons=[season,other],Roots=[from,to],FolderRules=[new(from,season.Id,0),new(to,season.Id,0)],
            History=[new(){SeasonId=season.Id,EpisodeId=one.Id,FileId=first.Id,Seconds=13,Position=13}],
            Captures=[new(){SeasonId=season.Id,EpisodeId=two.Id,FileId=second.Id,Path="original/shot.png",Favorite=true}]
        };

        void Change(LibraryState library,Action save)
        {
            var edits=new MediaEdits(library,save);
            var current=library.Seasons.Single(s=>s.Id==season.Id);
            var a=current.Episodes.Single(e=>e.Number==1);
            var b=current.Episodes.Single(e=>e.Number==2);
            switch(op){
                case Operation.SetDefault:edits.SetDefault(a,a.Files[1]);break;
                case Operation.Detach:edits.Detach(a.Files[0]);break;
                case Operation.Reassign:
                    edits.Reassign(current,a.Files[0],[(a.Files[0],2),(a.Files[1],2),(b.Files.Single(),3)],"Test",1,"正片",true);
                    break;
                case Operation.MoveRoot:edits.MoveRoot(from,to);break;
            }
        }

        bool Committed(LibraryState library)
        {
            var primary=library.Seasons.Single(s=>s.Id==season.Id);
            var cuts=primary.Episodes.SelectMany(Watch.AllVersions).ToList();
            var a=primary.Episodes.Single(e=>e.Number==(op==Operation.Reassign?2:1));
            var b=primary.Episodes.Single(e=>e.Number==(op==Operation.Reassign?3:2));
            if(primary.Episodes.Count!=2||cuts.Count!=3||cuts.Select(f=>f.Id).Distinct().Count()!=3||
                cuts.Single(f=>f.Id==first.Id).Position!=24||!a.Watched||b.Watched||b.PreferredFileId!=second.Id||
                library.History.Single().EpisodeId!=a.Id||library.Captures.Single().EpisodeId!=b.Id)return false;
            return op switch{
                Operation.SetDefault=>a.PreferredFileId==alt.Id&&a.Files.Count==2,
                Operation.Detach=>a.Files.Single().Id==alt.Id&&a.PreferredFileId==""&&library.IgnoredPaths.SetEquals([first.Path])&&
                    a.DetachedVersions is [{Preferred:true} detached]&&detached.File.Id==first.Id,
                Operation.Reassign=>a.Id==two.Id&&a.PreferredFileId==first.Id&&a.Files.Count==2&&b.Files.Single().Id==second.Id&&
                    library.FolderRules.Single(r=>r.Folder==from).Offset==1,
                Operation.MoveRoot=>library.Roots.Single()==to&&library.FolderRules.Single()==new FolderBinding(to,season.Id,0)&&
                    cuts.All(f=>Path.GetDirectoryName(f.Path)==to&&f.Problem=="待重新扫描"),
                _=>false
            };
        }

        string expected;
        using(var db=new Store(directory)){
            db.Save(state);
            var disk=JsonSerializer.Serialize(state);
            other.DraftActive=true;
            other.Draft="未提交的草稿";
            var original=JsonSerializer.Serialize(state);
            var owners=Owners(state).ToArray();
            void Preserved(string phase){
                check(JsonSerializer.Serialize(state)==original,op+" rollback includes draft "+phase);
                check(Owners(state).SequenceEqual(owners,ReferenceEqualityComparer.Instance),op+" rollback keeps identities "+phase);
            }
            try{Change(state,()=>throw new IOException("synthetic full disk"));throw new Exception(op+" expected IO fault");}
            catch(IOException){}
            Preserved("IO");

            // The draft is encoded after the affected season. Abort at that
            // point to exercise rollback of earlier writes in the transaction.
            using var connection=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=Path.Combine(directory,"library.sqlite3"),Mode=SqliteOpenMode.ReadWrite,Pooling=false}.ToString());
            connection.Open();
            using var command=connection.CreateCommand();
            command.CommandText="CREATE TRIGGER fail_media BEFORE INSERT ON records WHEN NEW.kind='season' AND NEW.id='other' "+
                "BEGIN SELECT RAISE(ABORT,'media transaction fault'); END";
            command.ExecuteNonQuery();
            try{Change(state,()=>db.Save(state));throw new Exception(op+" expected database fault");}
            catch(SqliteException ex)when(ex.Message.Contains("media transaction fault")){}
            Preserved("SQLite");
            command.CommandText="DROP TRIGGER fail_media";
            command.ExecuteNonQuery();
            using(var reader=new Store(directory))check(JsonSerializer.Serialize(reader.Load())==disk,op+" no partial database commit");
            new SeasonEdits(s=>db.SaveEdits(state,[s])).Rate(other,8);
            first.Position=state.History.Single().Position=24;
            db.SavePlayback(season,state.History.Single());
            db.Save(state);
            expected=JsonSerializer.Serialize(state);
        }
        using(var db=new Store(directory)){
            var reopened=db.Load();
            check(JsonSerializer.Serialize(reopened)==expected,op+" unrelated save and exit keep original associations");
            int writes=0;
            Change(reopened,()=>{writes++;db.Save(reopened);});
            check(writes==1&&Committed(reopened),op+" explicit retry commits once");
            db.Save(reopened);
            expected=JsonSerializer.Serialize(reopened);
        }
        using(var db=new Store(directory)){
            var reopened=db.Load();
            var saved=reopened.Seasons.Single(s=>s.Id==other.Id);
            check(Committed(reopened)&&JsonSerializer.Serialize(reopened)==expected&&saved.Rating==8&&
                saved.DraftActive&&saved.Draft==other.Draft,op+" second restart retains retry, draft, rating and progress");
        }
        check(originals.All(p=>File.ReadAllText(p)=="original")&&!Directory.EnumerateFiles(to).Any(),op+" never alters source files");
    }
}
