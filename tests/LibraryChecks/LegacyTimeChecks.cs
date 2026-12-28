using System.Text.Json;
using AnimeDesk;
using Microsoft.Data.Sqlite;

internal static class LegacyTimeChecks
{
    internal static void Run(string tmp,Action<bool,string> check)
    {
        Commit(Path.Combine(tmp,"legacy-time"),check);
        Counters(check);
        Ambiguous(check);
    }

    static void Commit(string dir,Action<bool,string> check)
    {
        var video=new MediaFile{Path="S01E01.mkv"};
        var first=new Episode{Number=1,Files=[video,new()]};
        var second=new Episode{Number=2};
        var a=new Season{Series="A",Episodes=[first],AutoStartSeconds=59};
        var b=new Season{Series="B",Episodes=[second],AutoStartSeconds=0};
        var history=new WatchSession{SeasonId=a.Id,FileId=video.Id,Seconds=59};
        var shot=new Capture{SeasonId=a.Id,FileId=video.Id,Path="shot.png"};
        var state=new LibraryState{Seasons=[a,b],History=[history],Captures=[shot]};
        var before=JsonSerializer.Serialize(state);
        using(var db=new Store(dir)){
            db.Save(state);
            var edits=new MediaEdits(state,()=>db.Save(state));
            void Move()=>edits.Reassign(a,video,[(video,2)],b.Series,1,"正片",false);
            using var token=new CancellationTokenSource();
            bool saved=false;
            try{
                MediaChanges.Run(changes=>{
                    EpisodeAssignment.Apply(state,b,[new(video,2,"正片")],changes,token.Token);
                    token.Cancel();
                    token.Token.ThrowIfCancellationRequested();
                },()=>saved=true);
            }catch(OperationCanceledException){}
            check(!saved&&before==JsonSerializer.Serialize(state),"legacy timing cancelled before commit");
            using var connection=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=Path.Combine(dir,"library.sqlite3"),Pooling=false}.ToString());
            connection.Open();
            using var cmd=connection.CreateCommand();
            cmd.CommandText="CREATE TRIGGER fail_move BEFORE INSERT ON records WHEN NEW.kind='session' "+
                "BEGIN SELECT RAISE(ABORT,'legacy timing fault'); END";
            cmd.ExecuteNonQuery();
            try{Move();throw new Exception("missing legacy timing write failure");}
            catch(SqliteException ex)when(ex.Message.Contains("legacy timing fault")){}
            check(before==JsonSerializer.Serialize(state)&&first.Files[0]==video&&state.History.Single()==history&&
                state.Captures.Single()==shot,"legacy timing SQL rollback restores owners and counters");
            cmd.CommandText="DROP TRIGGER fail_move";
            cmd.ExecuteNonQuery();
            state.Prefs.Collapsed=!state.Prefs.Collapsed;
            db.Save(state);
        }
        using(var db=new Store(dir)){
            state=db.Load();
            var source=state.Seasons.Single(s=>s.Id==a.Id);
            var target=state.Seasons.Single(s=>s.Id==b.Id);
            var file=source.Episodes.Single().Files.Single(f=>f.Id==video.Id);
            check(source.AutoStartSeconds==59&&target.AutoStartSeconds==0&&state.History.Single().EpisodeId==""&&
                state.Captures.Single().SeasonId==source.Id,"legacy timing unchanged after unrelated save and restart");
            var edits=new MediaEdits(state,()=>db.Save(state));
            edits.Reassign(source,file,[(file,2)],target.Series,1,"正片",false);
            edits.Reassign(target,file,[(file,2)],target.Series,1,"正片",false);
        }
        using var read=new Store(dir);
        state=read.Load();
        var oldOwner=state.Seasons.Single(s=>s.Id==a.Id);
        var newOwner=state.Seasons.Single(s=>s.Id==b.Id);
        var row=state.History.Single();
        var capture=state.Captures.Single();
        check(oldOwner.AutoStartSeconds==0&&newOwner.AutoStartSeconds==59&&row.SeasonId==b.Id&&row.EpisodeId==second.Id&&
            capture.SeasonId==b.Id&&capture.EpisodeId==second.Id,"legacy retry and repeat count time once across restart");
        foreach(var season in state.Seasons){
            var episode=season.Episodes.Single();
            Watch.Update(state,season,episode,episode.Files.Single(),new(),0,1,120,1);
        }
        check(oldOwner is {AutoStartSeconds:1,Status:"未标记"}&&newOwner is {AutoStartSeconds:60,Status:"在看"},
            "only the new owner reaches the automatic threshold");
    }

    static void Counters(Action<bool,string> check)
    {
        foreach(double? initial in new double?[]{null,0,60}){
            var file=new MediaFile();
            var ep=new Episode{Number=1,Files=[file,new()]};
            var a=new Season{Series="Old",Round=2,Episodes=[ep],AutoStartSeconds=initial==0?55:initial};
            var b=new Season{Series="New",Round=2,AutoStartSeconds=initial,Status="看完",Manual=true};
            var other=new Season{Episodes=[new(){Files=[new(){Id=file.Id}]}]};
            WatchSession Row(string episode="",int round=2)=>new(){
                SeasonId=a.Id,EpisodeId=episode,FileId=file.Id,Seconds=40,Round=round};
            var valid=Row(null!);
            var prior=Row(round:1);
            var wrong=Row("wrong");
            var missing=Row();missing.FileId="";
            var unrelated=Row();unrelated.SeasonId=other.Id;
            var state=new LibraryState{Seasons=[a,b,other],History=[valid,prior,wrong,missing,unrelated],
                Captures=[new(){SeasonId=a.Id,EpisodeId="wrong",FileId=file.Id}]};
            if(initial==0){
                var deleted=Row(ep.Id);
                deleted.Seconds=15;
                state.History.Add(deleted);
                new ArchiveEdits(state,()=>{}).RemoveHistory(deleted);
            }
            new MediaEdits(state,()=>{}).Reassign(a,file,[(file,3)],b.Series,1,"正片",false);
            check(state.History.Count==5&&valid.SeasonId==b.Id&&prior.SeasonId==b.Id&&prior.Round==1&&wrong.SeasonId==a.Id&&
                missing.SeasonId==a.Id&&unrelated.SeasonId==other.Id&&state.Captures.Single().SeasonId==a.Id,
                "legacy only same-season rows with missing or correct episode IDs transfer");
            check(a.AutoStartSeconds==(initial==0?15:initial)&&b.AutoStartSeconds==(initial==0?40:initial),
                "legacy preserves deleted-history credit, completed thresholds and lazy counters");
            Watch.Update(state,b,b.Episodes.Single(),file,new(),0,20,120,20);
            check(b is {AutoStartSeconds:60,Manual:true,Status:"看完"},"legacy transfer preserves manual completion");
        }
    }

    static void Ambiguous(Action<bool,string> check)
    {
        foreach(string duplicate in new[]{"none","pending","detached","live"}){
            var file=new MediaFile();
            var ep=new Episode{Number=1,Files=[file]};
            var a=new Season{Series="A",Episodes=[ep]};
            var b=new Season{Series="B"};
            var copy=new MediaFile{Id=file.Id,Pending=duplicate=="pending"};
            if(duplicate=="detached")ep.DetachedVersions=[new(copy,false)];
            if(duplicate is "pending" or "live")a.Episodes.Add(new(){Number=2,Files=[copy]});
            var state=new LibraryState{Seasons=[a,b],History=[new(){SeasonId=a.Id,FileId=file.Id,Seconds=27},
                new(){SeasonId=a.Id,FileId=file.Id,EpisodeId="mismatch",Seconds=30}]};
            Watch.Update(state,a,ep,file,new(),0,1,120,1);
            check(a.AutoStartSeconds==(duplicate=="none"?28:1),"legacy null-counter eligibility "+duplicate);
            if(duplicate=="none")continue;
            var before=JsonSerializer.Serialize(state);
            bool saved=false;
            try{new MediaEdits(state,()=>saved=true).Reassign(a,file,[(file,1)],b.Series,1,"正片",false);}
            catch(InvalidOperationException){}
            check(!saved&&before==JsonSerializer.Serialize(state),"legacy refuses ambiguous version "+duplicate);
        }
    }
}
