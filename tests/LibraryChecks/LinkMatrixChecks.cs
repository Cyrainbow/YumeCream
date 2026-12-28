using System.Text.Json;
using AnimeDesk;
using Microsoft.Data.Sqlite;

internal static class LinkMatrixChecks
{
    // Independent expectations for new E04 and E05. A and B have identical
    // display names. Only B is selected. An alias is the same physical folder.
    sealed record Rule(string Id,int Four,int Five,params (string Owner,int Offset)[] Entries);
    static readonly Rule[] Cases=[
        new("none",4,5),
        new("other-plus",4,5,("A",5)),
        new("other-minus",4,5,("A",-2)),
        new("target-plus",9,10,("B",5)),
        new("target-minus",2,3,("B",-2)),
        new("negative-result",4,5,("B",-8)),
        new("equivalent",9,10,("B",5),("B",5)),
        new("two-owners",4,5,("B",5),("A",5)),
        new("two-offsets",4,5,("B",5),("B",-2)),
        new("orphan",4,5,("removed",5))
    ];

    internal static async Task Run(string tmp,Action<bool,string> check)
    {
        int count=0;
        async Task Exercise(string id,Func<string,Task> run)
        {
            count++;
            try{await run(Directory.CreateDirectory(Path.Combine(tmp,"explicit",id)).FullName);}
            catch(Exception ex){check(false,$"{id} scan/link/reopen expected=complete actual={ex.GetType().Name}");}
        }
        foreach(bool reverse in new[]{false,true}){
            string order=reverse?"reverse":"forward";
            foreach(var rule in Cases)
            foreach(bool mix in new[]{false,true}){
                string id=$"L-{rule.Id}-{(mix?"mixed":"single")}-{order}";
                await Exercise(id,dir=>Selection(dir,id,rule,mix,reverse,check));
            }
            foreach(string fault in new[]{"cancel","cancel-save","io","sql"}){
                string id=$"L-retry-{fault}-{order}";
                await Exercise(id,dir=>Recovery(dir,id,fault,reverse,check));
            }
        }
        Console.WriteLine($"Explicit link matrix exercised {count} scenarios ({Cases.Length} rule layouts, two input orders).");
    }

    static string Clip(string dir,string name)
    {
        var path=Path.Combine(dir,name+".mkv");
        File.WriteAllText(path,name);
        return path;
    }

    static string Owner(LibraryState state,string path)
    {
        var owners=from season in state.Seasons from episode in season.Episodes from file in episode.Files
                   where file.Path==path
                   select $"{(season.Id is "A" or "B" or "C"?season.Id:"unexpected")}/{episode.Kind}/{episode.Number}/{(file.Pending?"pending":"ok")}";
        return string.Join(",",owners.DefaultIfEmpty("missing"));
    }

    static async Task Selection(string dir,string id,Rule rule,bool mixed,bool reverse,Action<bool,string> check)
    {
        var first=Clip(dir,"Example S01E04");
        var second=Clip(dir,"Example S01E04 [1080P]");
        var expected=new Dictionary<string,string>{{first,$"B/正片/{rule.Four}/ok"},{second,$"B/正片/{rule.Four}/ok"}};
        if(mixed){
            expected.Add(Clip(dir,"Example S02E05"),$"B/正片/{rule.Five}/ok");
            expected.Add(Clip(dir,"Example SP04"),"B/SP/4/ok");
        }
        var preferred=new MediaFile{Path=Clip(dir,"Resident S01E01"),Position=42};
        var target=new Episode{Number=rule.Four,Watched=true,Files=[preferred],PreferredFileId=preferred.Id};
        // These manually watched catalogue slots have no file. Even a temporary
        // assignment into A can steal their watched flags when the file leaves.
        var a=new Season{Id="A",Series="Example",Name="Example",Draft="keep",BangumiId=1,
            Episodes=[new(){Number=2,Name="Two",Watched=true},new(){Number=9,Name="Nine",Watched=true}]};
        var b=new Season{Id="B",Series="Example",Name="Example",Episodes=[target]};
        var state=new LibraryState{Seasons=[a,b]};
        if(mixed)state.Seasons.Add(new(){Id="C",Series="Example",Name="Example",Number=2,Episodes=[
            new(){Number=8,Watched=true,Files=[new(){Path=Clip(dir,"Example S02E08"),Position=12}]}]});
        string alias=dir.ToUpperInvariant().Replace('\\','/')+"/./";
        state.FolderRules=rule.Entries.Select((r,i)=>new FolderBinding(i==0?dir:alias,r.Owner,r.Offset)).ToList();
        string[] paths=expected.Keys.ToArray();
        if(reverse){state.Seasons.Reverse();state.FolderRules.Reverse();Array.Reverse(paths);}
        var rules=state.FolderRules.ToArray();
        string Others()=>JsonSerializer.Serialize(state.Seasons.Where(s=>s!=b));
        var before=Others();
        int saves=0;
        var initial=JsonSerializer.Serialize(state);
        var approved=await new ImportSession(state,()=>saves++).PreviewLink(paths,b);
        check(JsonSerializer.Serialize(state)==initial&&saves==0,$"{id} cancel preview expected=unchanged actual=mutated");
        var firstResult=LibraryImport.Apply(state,await LibraryScanner.ScanAsync(state,paths),paths,b,()=>saves++,approved:approved);
        int index=0;
        foreach(var (path,want) in expected){
            string actual=Owner(state,path);
            check(actual==want,$"{id} scan/link file={++index} expected={want} actual={actual}");
        }
        var shape=(target.Watched,target.PreferredFileId==preferred.Id,preferred.Position,target.Files.Count,
            before==Others(),rules.SequenceEqual(state.FolderRules),firstResult.Added.SequenceEqual([b]),saves);
        check(shape==(true,true,42d,3,true,true,true,1),
            $"{id} merge watched/default/position/cuts/others/rules/added/saves expected=(True, True, 42, 3, True, True, True, 1) actual={shape}");
        var linked=JsonSerializer.Serialize(state);
        Array.Reverse(paths);
        var repeat=LibraryImport.Apply(state,await LibraryScanner.ScanAsync(state,paths),paths,b,()=>saves++);
        var again=(JsonSerializer.Serialize(state)==linked,repeat.Added.Count);
        check(again==(true,0),$"{id} link/reverse/relink stable/added expected=(True, 0) actual={again}");
    }

    static async Task Recovery(string dir,string id,string fault,bool reverse,Action<bool,string> check)
    {
        string db=Path.Combine(dir,"store");
        var moved=new MediaFile{Path=Clip(dir,"Example S01E04"),Position=59};
        var keep=new MediaFile{Path=Clip(dir,"Example S01E09")};
        var extra=new MediaFile{Path=Clip(dir,"Example S02E07")};
        var fresh=Clip(dir,"Example S02E06");
        var resident=new MediaFile{Path=Clip(dir,"Example S02E12")};
        var source=new Episode{Number=12,Files=[moved,keep],PreferredFileId=moved.Id,Watched=true};
        var target=new Episode{Number=12,Files=[resident],PreferredFileId=resident.Id,Watched=true};
        var a=new Season{Id="A",Name="Example",Series="Example",AutoStartSeconds=59,
            Episodes=[source,new(){Number=3,Kind="OVA",Files=[extra]}]};
        var b=new Season{Id="B",Name="Example",Series="Example",Number=2,AutoStartSeconds=reverse?null:0,Episodes=[target]};
        var history=new WatchSession{SeasonId="A",FileId=moved.Id,Seconds=59};
        var shot=new Capture{SeasonId="A",FileId=moved.Id,Path="shot.png",Favorite=true};
        var state=new LibraryState{Seasons=[a,b],History=[history],Captures=[shot],FolderRules=[new(dir,"A",5)]};
        string[] paths=[moved.Path,extra.Path,fresh];
        // Moving manually numbered releases must start from verified cuts.
        var baseline=await LibraryScanner.ScanAsync(state,[moved.Path,extra.Path]);
        foreach(var cut in new[]{moved,extra})cut.Fingerprint=baseline.Entries[cut.Path].Fingerprint;
        if(reverse){state.Seasons.Reverse();Array.Reverse(paths);}
        string expectedReopen;
        using(var store=new Store(db)){
            store.Save(state);
            var before=JsonSerializer.Serialize(state);
            state.Prefs.Offline=true;
            expectedReopen=JsonSerializer.Serialize(state);
            state.Prefs.Offline=false;
            var scan=await LibraryScanner.ScanAsync(state,paths);
            using var cancel=new CancellationTokenSource();
            using var connection=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=Path.Combine(db,"library.sqlite3"),Pooling=false}.ToString());
            connection.Open();
            using var cmd=connection.CreateCommand();
            if(fault=="sql"){
                cmd.CommandText="CREATE TRIGGER fail_link BEFORE INSERT ON records WHEN NEW.kind='session' "+
                    "BEGIN SELECT RAISE(ABORT,'link matrix'); END";
                cmd.ExecuteNonQuery();
            }
            if(fault=="cancel")cancel.Cancel();
            int attempts=0;
            void Save()
            {
                attempts++;
                if(fault=="io")throw new IOException("link matrix");
                if(fault=="cancel-save")cancel.Cancel();
                cancel.Token.ThrowIfCancellationRequested();
                store.Save(state);
            }
            string actual="completed";
            try{LibraryImport.Apply(state,scan,paths,b,Save,cancel.Token);}
            catch(OperationCanceledException)when(cancel.IsCancellationRequested){actual=attempts==0?"cancel":"cancel-save";}
            catch(IOException ex)when(ex.Message=="link matrix"){actual="io";}
            catch(SqliteException ex)when(ex.Message.Contains("link matrix")){actual="sql";}
            var rollback=(actual,JsonSerializer.Serialize(state)==before,source.Files.Contains(moved),
                state.History.Contains(history),state.Captures.Contains(shot));
            check(rollback==(fault,true,true,true,true),
                $"{id} scan/link/abort restored state+references expected=({fault}, True, True, True, True) actual={rollback}");
            if(fault=="sql"){cmd.CommandText="DROP TRIGGER fail_link";cmd.ExecuteNonQuery();}
            state.Prefs.Offline=true;
            store.Save(state);
        }
        using(var store=new Store(db)){
            state=store.Load();
            check(JsonSerializer.Serialize(state)==expectedReopen,$"{id} unrelated save/reopen expected=rolled-back state actual=changed");
            var link=state.Seasons.Single(s=>s.Id=="B");
            for(int i=0;i<2;i++){
                Array.Reverse(paths);
                LibraryImport.Apply(state,await LibraryScanner.ScanAsync(state,paths),paths,link,()=>store.Save(state));
            }
        }
        using var read=new Store(db);
        state=read.Load();
        var owners=(Owner(state,moved.Path),Owner(state,extra.Path),Owner(state,fresh));
        check(owners==("B/正片/12/ok","B/OVA/3/ok","B/正片/6/ok"),
            $"{id} retry/repeat/reopen manual/new expected=(B/正片/12/ok, B/OVA/3/ok, B/正片/6/ok) actual={owners}");
        var old=state.Seasons.Single(s=>s.Id=="A");
        var current=state.Seasons.Single(s=>s.Id=="B");
        var ep=current.Episodes.Single(e=>e.Id==target.Id);
        var active=ep.Files.Single(f=>f.Id==moved.Id);
        var h=state.History.Single();
        var c=state.Captures.Single();
        var flags=(h.SeasonId=="B"&&h.EpisodeId==ep.Id&&h.FileId==active.Id&&h.Seconds==59,
            c.SeasonId=="B"&&c.EpisodeId==ep.Id&&c.FileId==active.Id&&c.Favorite,
            active.Position==59&&ep.Watched&&ep.PreferredFileId==resident.Id,old.Episodes.Single().Watched,
            state.FolderRules.Single()==new FolderBinding(dir,"A",5));
        check(flags==(true,true,true,true,true),
            $"{id} reopened history/shot/target/source/rule expected=all true actual={flags}");
        var remaining=old.Episodes.Single();
        Watch.Update(state,old,remaining,remaining.Files.Single(),new(),0,1,120,1);
        Watch.Update(state,current,ep,active,new(),59,60,120,1);
        var time=(old.AutoStartSeconds,current.AutoStartSeconds,old.Status,current.Status);
        check(time==(1d,60d,"未标记","在看"),$"{id} both play 1s expected=(1, 60, 未标记, 在看) actual={time}");
    }
}
