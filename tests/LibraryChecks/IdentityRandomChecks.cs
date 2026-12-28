using AnimeDesk;
using Microsoft.Data.Sqlite;
using System.Text.Json;

// Separate physical identity model for local Windows drive paths. Never ask
// the production path comparer whether two of the generated aliases match.
internal static class IdentityRandomChecks
{
    sealed class Difference(string message):Exception(message);
    static void Expect<T>(string name,T expected,T actual)
    {
        if(!EqualityComparer<T>.Default.Equals(expected,actual))
            throw new Difference($"{name} expected={expected} actual={actual}");
    }

    internal static async Task Run(string tmp,Action<bool,string> check,int seed,int rounds)
    {
        int passed=0,sequences=0,steps=0;
        for(int i=0;i<rounds;i++)
        foreach(bool aliasesFirst in new[]{true,false}){
            int replay=unchecked(seed+i);
            string id=$"identity-{++sequences}-{(aliasesFirst?"aliases":"stamp")}";
            var trace=new List<string>();
            try{
                var trial=new Trial(Path.Combine(tmp,id),new Random(replay),trace);
                await trial.Run(aliasesFirst);
                passed++;
                check(true,id);
            }catch(Exception e){
                var detail=e is Difference?e.Message:"expected=success actual="+e.GetType().Name;
                check(false,$"{id} replay --seed {replay} --rounds 1 | {string.Join(" > ",trace)} | {detail}");
            }
            steps+=trace.Count;
        }
        Console.WriteLine($"Identity random seed={seed} rounds={rounds} sequences={passed}/{sequences} steps={steps}");
    }

    sealed record Cut(int Owner,int Number,int Seconds,string Slot,string Id,string Signature,string Session);
    sealed class Trial(string home,Random rng,List<string> trace)
    {
        readonly Dictionary<char,Cut> expected=[];
        readonly Dictionary<int,string> owners=[];
        LibraryState state=new();
        string root="";
        char current='A';
        bool parked;
        string Db=>Path.Combine(home,"db");
        string PathOf(char key)=>Path.Combine(root,key switch{
            'M'=>"Rain S02E05.mkv",'R'=>"Rain S02E11.mkv",_=>"Rain S01E02.mkv"});
        static string Extended(string path)=>@"\\?\"+char.ToLowerInvariant(path[0])+path[1..];
        static string Dotted(string path)=>Path.Combine(Path.GetDirectoryName(path)!,".",Path.GetFileName(path)).Replace('\\','/');
        static string Physical(string path)=>Path.TrimEndingDirectorySeparator(Path.GetFullPath(
            path.StartsWith(@"\\?\",StringComparison.Ordinal)?path[4..]:path)).ToUpperInvariant();
        static bool Same(string path,string expected)=>path!=""&&Physical(path)==Physical(expected);
        Season Owner(int n)=>state.Seasons.Single(s=>s.Number==n&&s.Series=="Rain");
        IEnumerable<MediaFile> Active()=>state.Seasons.SelectMany(s=>s.Episodes).SelectMany(e=>e.Files);
        MediaFile At(char key)=>Active().Single(f=>Same(f.Path,PathOf(key)));
        string Snapshot()=>JsonSerializer.Serialize(state);
        void Save(){using var db=new Store(Db);db.Save(state);}
        void Reopen(){using var db=new Store(Db);state=db.Load();}
        ImportSession Import()=>new(state,Save);

        internal async Task Run(bool aliasesFirst)
        {
            root=Directory.CreateDirectory(Path.Combine(home,"left")).FullName;
            trace.Add("import");
            foreach(char key in "AMR")File.WriteAllText(PathOf(key),"cut-"+key);
            await Import().Run([root],false,null,false);
            foreach(int n in new[]{1,2}){
                var s=Owner(n);owners[n]=s.Id;
                s.Favorite=true;s.Manual=true;s.Status="看完";s.Rating=9;s.Review="keep"+n;
            }
            Record('A',1,2,84);Record('M',2,5,35);Record('R',2,11,19);
            Save();Verify();
            if(aliasesFirst)await Aliases();
            await Replace();
            if(!aliasesFirst)await Aliases();

            // The same operations are legal whichever spelling was last used,
            // which version is on disk and which season currently owns M.
            string[] bag=["alias","replace","replace","replace","move","move","detach","detach","cross","cross","reopen"];
            rng.Shuffle(bag);
            foreach(var op in bag.Concat(Enumerable.Range(0,4).Select(_=>bag[rng.Next(bag.Length)]))){
                switch(op){
                    case "alias":await Aliases();break;
                    case "replace":await Replace();break;
                    case "move":await Move();break;
                    case "detach":await Detach();break;
                    case "cross":Cross();break;
                    case "reopen":trace.Add(op);Reopen();break;
                }
                Verify();
            }
            trace.Add("reopen");Reopen();Verify();
        }

        void Record(char key,int owner,int n,int seconds)
        {
            var ep=Owner(owner).Episodes.Single(e=>e.Number==n);
            var file=ep.Files.Single();
            Expect(key+" arrival",true,Same(file.Path,PathOf(key))&&!file.Pending&&file.Position==0&&
                file.Fingerprint!=""&&!expected.Values.Any(c=>c.Signature==file.Fingerprint||c.Id==file.Id));
            ep.PreferredFileId=file.Id;ep.Watched=key=='M';
            var session=new WatchSession();
            Watch.Update(state,Owner(owner),ep,file,session,0,seconds,200,seconds);
            state.Captures.Add(new(){SeasonId=Owner(owner).Id,EpisodeId=ep.Id,FileId=file.Id,
                Position=seconds,Path=key+".png",Favorite=true});
            expected[key]=new(owner,n,seconds,ep.Id,file.Id,file.Fingerprint,session.Id);
        }

        void Verify(bool moving=false,bool pending=false)
        {
            Expect("root",true,state.Roots.Count==1&&Same(state.Roots[0],root));
            Expect("seasons",2,state.Seasons.Count);
            var active=Active().ToArray();
            Expect("active",parked?2:3,active.Length);
            Expect("physical uniqueness",active.Length,active.Select(f=>Physical(f.Path)).Distinct().Count());
            var all=state.Seasons.SelectMany(s=>s.Episodes).SelectMany(Watch.AllVersions).ToArray();
            Expect("versions",expected.Count+(pending?1:0),all.Length);
            Expect("unique ids",all.Length,all.Select(f=>f.Id).Distinct().Count());
            Expect("ignored",parked?1:0,state.IgnoredPaths.Count);
            if(parked)Expect("ignored identity",true,Same(state.IgnoredPaths.Single(),PathOf('M')));
            Expect("sessions",expected.Count,state.History.Count);
            Expect("captures",expected.Count,state.Captures.Count);
            foreach(var (key,c) in expected){
                var s=Owner(c.Owner);
                var ep=s.Episodes.Single(e=>e.Id==c.Slot);
                var f=Watch.AllVersions(ep).Single(v=>v.Id==c.Id);
                bool present=key switch{'M'=>!parked,'R'=>true,_=>key==current};
                Expect(key+" status",true,s.Id==owners[c.Owner]&&s.Favorite&&s.Manual&&s.Rating==9&&
                    s.Status=="看完"&&s.Review=="keep"+c.Owner);
                Expect(key+" episode",true,ep.Kind=="正片"&&ep.Number==c.Number&&ep.Watched==(key=='M'));
                Expect(key+" live",present,ep.Files.Contains(f));
                Expect(key+" progress",true,!f.Pending&&f.Position==c.Seconds&&f.Fingerprint==c.Signature&&
                    f.Played.SequenceEqual([new Coverage(0,c.Seconds)]));
                if(present)Expect(key+" location",true,Same(f.Path,PathOf(key))&&(moving||f.Problem==""));
                else if(key=='M')Expect("parked identity",true,Same(f.Path,PathOf(key)));
                else Expect(key+" displaced",true,f.Path==""&&f.Overwritten is {} proof&&
                    proof.Fingerprint==c.Signature&&Same(proof.Path,PathOf(key)));
                string preferred=present?c.Id:key=='M'||pending?"":expected[current].Id;
                Expect(key+" preferred",true,ep.PreferredFileId==preferred);
                Expect(key+" history",1,state.History.Count(h=>h.Id==c.Session&&h.FileId==c.Id&&h.SeasonId==s.Id&&
                    h.EpisodeId==ep.Id&&h.Position==c.Seconds&&h.Seconds==c.Seconds));
                Expect(key+" capture",1,state.Captures.Count(h=>h.FileId==c.Id&&h.SeasonId==s.Id&&h.EpisodeId==ep.Id&&
                    h.Position==c.Seconds&&h.Favorite&&h.Path==key+".png"));
            }
        }

        async Task Aliases()
        {
            char key=rng.Next(2)==0?'M':current;
            string file=PathOf(key);
            trace.Add("extended-"+key);
            await Import().Run([Extended(file)],false,null,false);Verify();
            string[] paths=[file,Dotted(file),Extended(file)];
            rng.Shuffle(paths);
            trace.Add("mixed-"+key);
            await Import().Run(paths,false,null,false);Verify();
            trace.Add("folder-aliases");
            await Import().Run([Extended(root),Dotted(root)],false,null,false);Verify();
        }

        async Task Replace()
        {
            var next=current=='A'?'B':'A';
            trace.Add("same-stamp-"+next);
            string path=PathOf(next);
            var stamp=File.GetLastWriteTimeUtc(path);
            long size=new FileInfo(path).Length;
            File.WriteAllText(path,"cut-"+next);
            File.SetLastWriteTimeUtc(path,stamp);
            Expect("same stamp/size",true,File.GetLastWriteTimeUtc(path)==stamp&&new FileInfo(path).Length==size);
            Expect("old cut blocked",false,await LibraryScanner.CanResumeAsync(At(current)));
            trace.Add("manual-rescan");
            await Import().Run([],false,null,true);
            current=next;
            if(!expected.ContainsKey(next)){
                var fresh=At(next);
                Expect("replacement pending",true,fresh.Pending&&fresh.Position==0&&fresh.Id!=expected['A'].Id);
                string id=fresh.Id;
                Verify(pending:true);
                trace.Add("reopen-pending");
                Reopen();
                Verify(pending:true);
                Expect("durable pending",true,At(next).Id==id&&At(next).Pending);
                var paths=new[]{Extended(path)};
                var before=Snapshot();
                trace.Add("preview-B");
                var plan=await Import().PreviewLink(paths,Owner(1));
                Expect("preview",true,plan.Files.Single().Number==2&&Snapshot()==before);
                trace.Add("confirm-B");
                await Import().Run(paths,false,Owner(1),false,plan);
                Record('B',1,2,17);
                Expect("confirmed identity",true,expected['B'].Id==id);
                Save();
            }
            Verify();
            Expect("active resumes",true,await LibraryScanner.CanResumeAsync(At(current)));
        }

        async Task Move()
        {
            string dest=Directory.CreateDirectory(Path.Combine(home,Path.GetFileName(root)=="left"?"right":"left")).FullName;
            foreach(var path in Directory.GetFiles(root))File.Copy(path,Path.Combine(dest,Path.GetFileName(path)),true);
            string from=Extended(root),to=Dotted(dest);
            if(rng.Next(2)==0){from=Dotted(root);to=Extended(dest);}
            trace.Add(from==Extended(root)?"move-from-extended":"move-to-extended");
            var before=Snapshot();
            LibraryScanner.PreviewRoot(state,from,to);
            Expect("preview root",true,before==Snapshot());
            new MediaEdits(state,Save).MoveRoot(from,to);root=dest;
            Verify(moving:true);
            trace.Add("rescan");
            await Import().Run([],false,null,true);
        }

        async Task Detach()
        {
            void Remove(Action save)=>new MediaEdits(state,save).Detach(At('M'));
            FailThenRetry(Remove,false);
            parked=true;Verify();
            trace.Add("ignored-rescan");
            await Import().Run([],false,null,true);Verify();
            trace.Add("reattach");
            await Import().Run([Extended(PathOf('M')),Dotted(PathOf('M'))],false,null,false);
            parked=false;
        }

        void Cross()
        {
            var prior=expected['M'];
            int target=3-prior.Owner,number=rng.Next(6,10);
            if(prior.Number==number)number++;
            trace.Add("S"+target+"-E"+number);
            void Apply(Action save){
                var file=At('M');
                var source=Owner(prior.Owner);
                var ep=source.Episodes.Single(e=>e.Id==prior.Slot);
                var plan=new CorrectionPlan(state,new(source,ep,file,"Rain",target,"正片",number,false,false));
                new MediaEdits(state,save).Reassign(plan);
            }
            FailThenRetry(Apply,true);
            var slot=Owner(target).Episodes.Single(e=>e.Number==number);
            expected['M']=prior with{Owner=target,Number=number,Slot=slot.Id};
        }

        void FailThenRetry(Action<Action> command,bool sql)
        {
            trace.Add(sql?"abort-session":"abort-io");
            string before=Snapshot();
            using(var db=new Store(Db))
            using(var connection=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=Path.Combine(Db,"library.sqlite3"),Pooling=false}.ToString())){
                connection.Open();
                using var cmd=connection.CreateCommand();
                if(sql){
                    cmd.CommandText="CREATE TRIGGER fail_identity BEFORE INSERT ON records WHEN NEW.kind='session' "+
                        "BEGIN SELECT RAISE(ABORT,'identity stop'); END";
                    cmd.ExecuteNonQuery();
                }
                bool failed=false;
                try{command(()=>{if(!sql)throw new IOException("identity stop");db.Save(state);});}
                catch(SqliteException e)when(sql&&e.Message.Contains("identity stop")){failed=true;}
                catch(IOException e)when(!sql&&e.Message=="identity stop"){failed=true;}
                Expect("abort",true,failed&&Snapshot()==before);
                Verify();
                if(sql){cmd.CommandText="DROP TRIGGER fail_identity";cmd.ExecuteNonQuery();}
                using(var read=new Store(Db))Expect("disk",true,JsonSerializer.Serialize(read.Load())==before);
                trace.Add("unrelated-save");
                state.Prefs.Collapsed=!state.Prefs.Collapsed;
                before=Snapshot();
                db.Save(state);
            }
            trace.Add("reopen");
            Reopen();Verify();
            Expect("durable",true,Snapshot()==before);
            trace.Add("retry");
            command(Save);
        }
    }
}
