using AnimeDesk;
using Microsoft.Data.Sqlite;
using System.Text.Json;

// Keep expected coordinates and version identities outside the library. Random
// choices use only this model, never the order returned by a scan or SQLite.
internal static class OwnershipRandomChecks
{
    sealed class Mismatch(string message):Exception(message);
    static void Equal<T>(string field,T expected,T actual)
    {
        if(!EqualityComparer<T>.Default.Equals(expected,actual))
            throw new Mismatch($"{field} expected={expected} actual={actual}");
    }

    internal static async Task Run(string tmp,Action<bool,string> check,int seed,int rounds)
    {
        int attempted=0,passed=0,steps=0;
        for(int i=0;i<rounds;i++){
            int current=unchecked(seed+i);
            string[]? forward=null;
            foreach(bool reverse in new[]{false,true}){
                var trace=new List<string>();
                string id=$"random-{i+1}-{(reverse?"reverse":"forward")}";
                attempted++;
                try{
                    var run=new Trial(Path.Combine(tmp,id),new Random(current),reverse,trace);
                    var states=await run.Play();
                    if(forward==null)forward=states;
                    else Equal("equivalent order",true,forward.SequenceEqual(states));
                    passed++;
                    check(true,id);
                }catch(Exception ex){
                    string reason=ex is Mismatch?ex.Message:"expected=success actual="+ex.GetType().Name;
                    check(false,$"{id} replay --seed {current} --rounds 1 | {string.Join(" > ",trace)} | {reason}");
                }
                steps+=trace.Count;
            }
        }
        Console.WriteLine($"Ownership random seed={seed} rounds={rounds} sequences={passed}/{attempted} steps={steps}");
    }

    sealed record Cut(string Key,int Season,int Number,int Seconds,string Id,string Hash,string History);
    sealed class Trial(string home,Random rng,bool reverse,List<string> trace)
    {
        readonly Dictionary<string,Cut> cuts=[];
        readonly Dictionary<int,string> owners=[];
        readonly Dictionary<(int,int),string> slots=[];
        readonly List<string> states=[];
        LibraryState state=new();
        string root="",live="A",preferred="P";
        bool rule,detached,manual;
        string Db=>Path.Combine(home,"db");
        Season Season(int n)=>state.Seasons.Single(s=>s.Number==n&&s.Series=="Cloud"&&!s.IsReviewOwner);
        string PathOf(string key)=>Path.Combine(root,"Cloud "+(key switch{
            "X"=>"S01E01","Y"=>"S02E13","M"=>"S02E05","A" or "B"=>"S02E09",
            "P"=>"S02E07 [720p]","Q"=>"S02E07 [1080p]","N"=>"S02E01",
            _=>throw new ArgumentException()
        })+".mkv");
        Episode Episode(int s,int n)=>Season(s).Episodes.Single(e=>e.Number==n&&e.Kind=="正片");
        Episode Slot(string key)=>Episode(cuts[key].Season,cuts[key].Number);
        MediaFile FileOf(string key)=>Slot(key).Files.Single(f=>f.Id==cuts[key].Id);
        void Save(){using var db=new Store(Db);db.Save(state);}
        void Restart(){using var db=new Store(Db);state=db.Load();}
        string Snapshot()=>JsonSerializer.Serialize(state);
        MediaEdits Edit()=>new(state,Save);
        ImportSession Session()=>new(state,Save);

        internal async Task<string[]> Play()
        {
            root=Directory.CreateDirectory(Path.Combine(home,"first")).FullName;
            state.Roots.Add(root);
            string[] initial=["X","Y","M","P","Q","A"];
            if(reverse)Array.Reverse(initial);
            foreach(string key in initial){
                trace.Add("add-"+key);
                File.WriteAllText(PathOf(key),"synthetic-"+key);
                await Session().Run([PathOf(key)],false,null,false);
            }
            Restart();
            Equal("stored order",reverse,state.Seasons[0]==Season(2));
            foreach(int n in new[]{1,2}){
                var s=Season(n);
                owners.Add(n,s.Id);
                s.Favorite=true;s.Rating=8;s.Manual=true;s.Status="看完";s.Review="keep"+n;
            }
            Track("X",1,1,29);Track("Y",2,13,39);Track("M",2,5,16);
            Track("P",2,7,12);Track("Q",2,7,27);Track("A",2,9,84);
            Save();Verify();
            Bind();
            // Each command is legal in every reachable state. A shuffled
            // coverage pass guarantees the rare cases even on a single round.
            string[] bag=["mixed","swap","swap","swap","swap","move","move","detach","stale","hand","link","rule","scan","restart"];
            rng.Shuffle(bag);
            var plan=bag.Concat(Enumerable.Range(0,6).Select(_=>bag[rng.Next(bag.Length)])).ToArray();
            foreach(var op in plan){
                switch(op){
                    case "mixed":if(!cuts.ContainsKey("N"))await Mixed();else await Scan();break;
                    case "swap":await Swap();break;
                    case "move":await Move();break;
                    case "detach":await Reattach();break;
                    case "stale":await Stale();break;
                    case "hand":Renumber();break;
                    case "link":await LinkOther();break;
                    case "rule":Bind();break;
                    case "scan":await Scan();break;
                    case "restart":trace.Add("restart");Restart();break;
                }
                states.Add(Verify());
            }
            trace.Add("reopen");
            Restart();states.Add(Verify());
            return states.ToArray();
        }

        void Track(string key,int s,int n,int seconds)
        {
            var ep=Episode(s,n);
            var f=ep.Files.Single(x=>x.Path==PathOf(key));
            Equal(key+" new progress",0d,f.Position);
            Equal(key+" new identity",false,cuts.Values.Any(c=>c.Id==f.Id||c.Hash==f.Fingerprint));
            Equal(key+" confirmed",true,!f.Pending&&f.Fingerprint!=""&&f.Id!="");
            if(key is "N" or "B")Equal(key+" arrival",true,!ep.Watched&&ep.PreferredFileId=="");
            ep.Watched=key is not ("N" or "A" or "B");
            if(key!="Q")ep.PreferredFileId=f.Id;
            var h=new WatchSession();
            Watch.Update(state,Season(s),ep,f,h,0,seconds,240,seconds);
            state.Captures.Add(new(){FileId=f.Id,EpisodeId=ep.Id,SeasonId=Season(s).Id,Position=seconds,
                Path=key+".png",Favorite=true});
            cuts.Add(key,new(key,s,n,seconds,f.Id,f.Fingerprint,h.Id));
        }

        string Verify(bool moving=false)
        {
            var episodes=state.Seasons.SelectMany(s=>s.Episodes).ToArray();
            var versions=episodes.SelectMany(Watch.AllVersions).ToArray();
            var paths=episodes.SelectMany(e=>e.Files).Where(f=>f.Path!="").Select(f=>Path.GetFullPath(f.Path)).ToArray();
            Equal("active path uniqueness",paths.Length,paths.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Equal("all versions",cuts.Count,versions.Length);
            Equal("distinct ids",cuts.Count,versions.Select(f=>f.Id).Distinct().Count());
            Equal("history",cuts.Count,state.History.Count);
            Equal("captures",cuts.Count,state.Captures.Count);
            Equal("owner count",2,state.Seasons.Count);
            Equal("root",true,state.Roots.SequenceEqual([root]));
            Equal("ignore",true,state.IgnoredPaths.SetEquals(detached?[PathOf("M")]:[]));
            Equal("rule",true,state.FolderRules.SequenceEqual(rule?[new FolderBinding(root,owners[1],12)]:[]));
            var digest=new List<string>();
            foreach(var c in cuts.Values){
                var s=Season(c.Season);
                var ep=Slot(c.Key);
                var f=Watch.AllVersions(ep).Single(v=>v.Id==c.Id);
                bool present=c.Key switch{"A" or "B"=>live==c.Key,"M"=>!detached,_=>true};
                if(!slots.TryAdd((c.Season,c.Number),ep.Id))
                    Equal(c.Key+" episode id",true,ep.Id==slots[(c.Season,c.Number)]);
                Equal(c.Key+" season",true,s.Id==owners[c.Season]&&s.Manual&&s.Favorite&&s.Rating==8&&
                    s.Status=="看完"&&s.Review=="keep"+c.Season);
                Equal(c.Key+" available",present,ep.Files.Contains(f)&&f.Path==PathOf(c.Key));
                if(present&&!moving)Equal(c.Key+" playable",true,f.Problem=="");
                Equal(c.Key+" identity",true,f.Fingerprint==c.Hash&&!f.Pending&&f.Position==c.Seconds&&
                    f.Played.SequenceEqual([new Coverage(0,c.Seconds)]));
                Equal(c.Key+" watched",c.Key is not ("N" or "A" or "B"),ep.Watched);
                string choice=c.Key switch{"P" or "Q"=>preferred,"A" or "B"=>live,"M" when detached=>"",_=>c.Key};
                Equal(c.Key+" default",true,ep.PreferredFileId==(choice==""?"":cuts[choice].Id));
                Equal(c.Key+" history",1,state.History.Count(h=>h.Id==c.History&&h.SeasonId==s.Id&&h.EpisodeId==ep.Id&&
                    h.FileId==f.Id&&h.Seconds==c.Seconds&&h.Position==c.Seconds));
                Equal(c.Key+" capture",1,state.Captures.Count(h=>h.Path==c.Key+".png"&&h.Favorite&&h.SeasonId==s.Id&&
                    h.EpisodeId==ep.Id&&h.FileId==f.Id&&h.Position==c.Seconds));
                digest.Add($"{c.Key}/{s.Number}/{ep.Number}/{f.Position}/{ep.Watched}/{ep.PreferredFileId==f.Id}/{ep.Files.Contains(f)}");
            }
            return string.Join(",",digest);
        }

        async Task Scan()
        {
            trace.Add("auto");await Session().Run([],true,null,true);
        }
        CorrectionPlan Plan(string key,int number,bool remember=false)
        {
            var s=Season(cuts[key].Season);
            return new(state,new(s,Slot(key),FileOf(key),s.Series,s.Number,"正片",number,false,remember));
        }
        void Coordinate(string key,int s,int n)
        {
            var old=cuts[key];
            if(old.Season!=s||old.Number!=n)slots.Remove((old.Season,old.Number));
            cuts[key]=old with{Season=s,Number=n};
        }
        void Bind()
        {
            trace.Add(rule?"forget":"bind+12");
            if(rule)Edit().Unbind(root);
            else{Edit().Reassign(Plan("X",13,true));Coordinate("X",1,13);}
            rule=!rule;Verify();
        }

        async Task<SeasonFileLink.Preview> Preview(string key,int season,int number)
        {
            trace.Add("preview-"+key);
            string before=Snapshot();
            var result=await Session().PreviewLink([PathOf(key)],Season(season));
            Equal(key+" preview/cancel",true,before==Snapshot());
            Equal(key+" number",(double)number,result.Files.Single().Number);
            Equal(key+" target",true,result.SeasonId==owners[season]);
            return result;
        }
        async Task Mixed()
        {
            if(!rule)Bind();
            File.WriteAllText(PathOf("N"),"new season");
            string? id=null;
            if(!reverse){
                await Scan();
                var added=(from s in state.Seasons from e in s.Episodes from f in e.Files
                           where f.Path==PathOf("N") select (s,e,f)).Single();
                id=added.f.Id;
                Equal("mixed S02E01 isolated",true,!added.e.Watched&&added.f.Position==0&&
                    (added.f.Pending||added.s==Season(2)&&added.e.Number==1));
            }
            var plan=await Preview("N",2,1);
            trace.Add("link-N");
            await Session().Run([PathOf("N")],false,Season(2),false,plan);
            Track("N",2,1,3);
            if(id!=null)Equal("N identity",true,cuts["N"].Id==id);
            Save();Verify();await Scan();
        }
        async Task Swap()
        {
            var next=live=="A"?"B":"A";
            var path=PathOf(next);
            File.WriteAllText(path,next=="A"?"synthetic-A":"replacement-B");
            if(cuts.ContainsKey(next)&&rng.Next(2)==0){
                trace.Add("auto-return-"+next);
                await Session().Run([],true,null,true);
            }else{
                var plan=await Preview(next,2,9);
                if(!cuts.ContainsKey(next)){
                    trace.Add("overwrite-io");
                    var before=Snapshot();
                    bool failed=false;
                    try{await new ImportSession(state,()=>throw new IOException()).Run([path],false,Season(2),false,plan);}
                    catch(IOException){failed=true;}
                    Recover(before,failed);
                }
                trace.Add("overwrite-"+next);
                await Session().Run([path],false,Season(2),false,plan);
            }
            live=next;
            if(!cuts.ContainsKey(next)){Track(next,2,9,17);Save();}
        }
        async Task Move()
        {
            string to=Directory.CreateDirectory(Path.Combine(home,Path.GetFileName(root)=="first"?"second":"first")).FullName;
            foreach(string file in Directory.GetFiles(root))File.Copy(file,Path.Combine(to,Path.GetFileName(file)),true);
            trace.Add("move");
            var before=Snapshot();
            LibraryScanner.PreviewRoot(state,root,to);
            Equal("move preview",true,before==Snapshot());
            Edit().MoveRoot(root,to);root=to;
            Verify(moving:true);await Scan();
        }
        async Task Reattach()
        {
            trace.Add("detach-M");
            Edit().Detach(FileOf("M"));detached=true;
            Verify();await Scan();Verify();
            trace.Add("restore-M");
            await Session().Run([PathOf("M")],false,null,false);
            detached=false;
        }
        async Task Stale()
        {
            var plan=await Preview("P",2,7);
            trace.Add("cancel");
            var path=PathOf("P");
            var scan=await LibraryScanner.ScanAsync(state,[path]);
            var baseline=Snapshot();
            bool canceled=false;
            int saves=0;
            try{LibraryImport.Apply(state,scan,[path],Season(2),()=>saves++,new CancellationToken(true),plan);}
            catch(OperationCanceledException){canceled=true;}
            Equal("cancel",(true,0,true),(canceled,saves,baseline==Snapshot()));
            preferred=preferred=="P"?"Q":"P";
            trace.Add("default-"+preferred);
            Edit().SetDefault(Slot(preferred),FileOf(preferred));
            Verify();
            string before=Snapshot();
            bool rejected=false;
            trace.Add("stale");
            try{await new ImportSession(state,()=>saves++).Run([PathOf("P")],false,Season(2),false,plan);}
            catch(InvalidOperationException){rejected=true;}
            Equal("stale rejected",(true,0,true),(rejected,saves,before==Snapshot()));
            var fresh=await Preview("P",2,7);
            trace.Add("retry-P");
            await Session().Run([PathOf("P")],false,Season(2),false,fresh);
        }
        async Task LinkOther()
        {
            int s=3-cuts["M"].Season;
            int n=manual?cuts["M"].Number:5+(s==1&&rule?12:0);
            var plan=await Preview("M",s,n);
            trace.Add("link-M-S"+s);
            await Session().Run([PathOf("M")],false,Season(s),false,plan);
            Coordinate("M",s,n);
        }
        void Renumber()
        {
            int n=(cuts["M"].Number-4+rng.Next(1,3))%3+4;
            trace.Add("hand-M-"+n);
            string before=Snapshot();
            var plan=Plan("M",n);
            Equal("manual preview",true,before==Snapshot()&&plan.Moves.Single().Number==n);
            bool failed=false;
            // Fail after the season UPSERT, at the first relocated history
            // row. This exercises a real partially executed transaction.
            trace.Add("sqlite-abort");
            using(var connection=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=Path.Combine(Db,"library.sqlite3"),Pooling=false}.ToString())){
                connection.Open();
                using var cmd=connection.CreateCommand();
                cmd.CommandText="CREATE TRIGGER abort_renumber BEFORE INSERT ON records WHEN NEW.kind='session' "+
                    "BEGIN SELECT RAISE(ABORT,'ownership sequence'); END";
                cmd.ExecuteNonQuery();
                try{Edit().Reassign(plan);}
                catch(SqliteException e)when(e.SqliteExtendedErrorCode==1811){failed=true;}
                finally{cmd.CommandText="DROP TRIGGER abort_renumber";cmd.ExecuteNonQuery();}
            }
            Recover(before,failed);
            trace.Add("retry-M");
            Edit().Reassign(Plan("M",n));
            Coordinate("M",cuts["M"].Season,n);
            manual=true;
        }
        void Recover(string before,bool failed)
        {
            Equal("rollback",true,failed&&before==Snapshot());
            Verify();
            using(var reader=new Store(Db))
                Equal("unchanged before unrelated save",true,before==JsonSerializer.Serialize(reader.Load()));
            trace.Add("unrelated-save/reopen");
            bool offline=state.Prefs.Offline=!state.Prefs.Offline;
            Save();Restart();Verify();
            Equal("independent save",offline,state.Prefs.Offline);
            state.Prefs.Offline=!offline;
            Equal("durable rollback",true,before==Snapshot());
            state.Prefs.Offline=offline;
        }
    }
}
