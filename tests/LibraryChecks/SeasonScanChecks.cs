using AnimeDesk;
using Microsoft.Data.Sqlite;
using System.Text.RegularExpressions;

internal static class SeasonScanChecks
{
    static LibraryState Reopen(string db,LibraryState state)
    {
        using(var store=new Store(db))store.Save(state);
        using(var store=new Store(db))return store.Load();
    }

    static MediaFile[] Active(LibraryState state)=>state.Seasons.SelectMany(s=>s.Episodes).SelectMany(e=>e.Files).ToArray();

    static bool Pair(LibraryState state)=>state.Seasons is [{Series:"星海来信",Number:1} season]&&
        !season.IsReviewOwner&&season.Episodes.Count==2&&new[]{1,2}.All(n=>
            season.Episodes.Any(e=>e.Kind=="正片"&&e.Number==n&&e.Files is [{Pending:false,Problem:""} file]&&
                Path.GetFileName(file.Path)==$"星海来信 S01E{n:00}.mkv"));

    // Throw at the boundary after the parser's own bounded retry. No timer or
    // process-wide switch is involved, including when files are read in parallel.
    static LibraryScanner.ParseName Timeout(string[] paths,int mask)=>(string path,out bool named)=>{
        int index=Array.IndexOf(paths,path);
        if(index>=0&&(mask&(1<<index))!=0)throw new RegexMatchTimeoutException();
        return MediaNames.Parse(path,out named);
    };

    internal static async Task Run(string tmp,Action<bool,string> check)
    {
        await ReadingPending(tmp,check);
        await SeasonGuards(tmp,check);
        var folder=Directory.CreateDirectory(Path.Combine(tmp,"season-scan","fixture")).FullName;
        var paths=new[]{1,2}.Select(n=>Path.Combine(folder,$"星海来信 S01E{n:00}.mkv")).ToArray();
        for(int n=0;n<2;n++)File.WriteAllText(paths[n],"episode "+n);
        {
            var file=new MediaFile{Path=paths[0]};
            var episode=new Episode{Files=[file,new(){Path=paths[1]}]};
            var season=new Season{Series="星海来信",Number=1,Episodes=[episode]};
            var state=new LibraryState{Seasons=[season]};
            MediaChanges.Run(c=>LibraryScanner.Remember(state,file,season,season,5,"正片",c,Timeout(paths,1)));
            check(state.FolderRules.Single() is {Offset:0,FileSeason:null},"timeout keeps neutral folder rule");
            foreach(int mask in new[]{1,2}){
                try{
                    _=new CorrectionPlan(state,new(season,episode,file,season.Series,1,"正片",5,true,false),Timeout(paths,mask));
                    check(false,"batch timeout accepted");
                }catch(ArgumentException ex){check(ex.Message=="部分文件名识别超时，请取消批量修改后单独调整。","batch timeout message");}
            }
        }
        foreach(int mask in new[]{0,1,2,3}){
            string tag=$"season scan {mask}";
            var state=new LibraryState();
            var scan=await LibraryScanner.ScanAsync(state,[folder],Timeout(paths,mask));
            var report=LibraryImport.Apply(state,scan,[folder],null);
            int failed=(mask&1)+(mask>>1);
            int expected=failed==2?0:1;
            var confirmed=state.Seasons.Where(s=>!s.IsReviewOwner).ToArray();
            Console.WriteLine($"{tag} entries={scan.Count} real={confirmed.Length} review={state.Seasons.Count-confirmed.Length} pending={Active(state).Count(f=>f.Pending)}");
            check(scan.Count==2&&Active(state).Length==2&&Active(state).Count(f=>f.Pending)==failed,tag+" all files retained");
            check(confirmed.Length==expected&&report.Added.Count==expected&&confirmed.All(s=>s.Series=="星海来信"),
                tag+" timeout cannot create a real season or a metadata invite");
            check(state.Seasons.Count==expected+(mask==0?0:1),tag+" at most one provisional owner");
            check(scan.Entries.Values.Count(e=>e.Parsed==null)==failed,tag+" no fabricated season or episode");
            check(Active(state).All(f=>f.Pending==((mask&(1<<Array.IndexOf(paths,f.Path)))!=0)),tag+" pending follows exact file");
            var ids=Active(state).ToDictionary(f=>f.Path,f=>f.Id);
            string db=Path.Combine(tmp,"scan-db-"+mask);
            state=Reopen(db,state);
            var second=await LibraryScanner.ScanAsync(state,[folder],Timeout(paths,mask));
            LibraryImport.Apply(state,second,[folder],null);
            check(Active(state).Length==2&&Active(state).All(f=>ids[f.Path]==f.Id),tag+" repeated timeout retains identity");
            await new ImportSession(state,()=>{}).Run([folder],true,null,false);
            state=Reopen(db,state);
            check(Pair(state)&&Active(state).All(f=>ids[f.Path]==f.Id),tag+" cached recovery and restart");
            await new ImportSession(state,()=>{}).Run([],false,null,true);
            check(Pair(state),tag+" explicit rescan");
            var hit=await LibraryScanner.ScanAsync(state,[folder],Timeout(paths,3),allowCached:true);
            check(LibraryScanner.Unchanged(state,hit)&&hit.Entries.Values.All(x=>x.Parsed==null&&!x.RetryName),
                tag+" confirmed pair still uses fast cache");
        }
        await Recovery(tmp,paths,check);
        await Mixed(tmp,check);
        foreach(var order in new[]{"together","separate","still-timeout"})await LegacyCollision(tmp,check,order);
        await Uncertain(tmp,check);
        await References(tmp,check);
        await Competition(tmp,check);
        await StableReview(tmp,check);
        await Combined(tmp,check);
        await CacheChanges(tmp,check);
        await AcrossBatches(tmp,check);
        await DisputeScope(tmp,check);
    }

    static async Task Recovery(string tmp,string[] paths,Action<bool,string> check)
    {
        var folder=Path.GetDirectoryName(paths[0])!;
        async Task<LibraryState> Pending(bool standalone=false){
            var state=new LibraryState();
            string[] input=standalone?[paths[1]]:[folder];
            var scan=await LibraryScanner.ScanAsync(state,input,Timeout(paths,2));
            LibraryImport.Apply(state,scan,input,null);
            return state;
        }

        var state=await Pending();
        var target=state.Seasons.Single(s=>!s.IsReviewOwner);
        var file=Active(state).Single(f=>f.Pending);
        var first=target.Episodes.Single().Files.Single();
        first.Position=84;
        target.Episodes.Single().Watched=true;
        state.History.Add(new(){SeasonId=target.Id,EpisodeId=target.Episodes.Single().Id,FileId=first.Id,Position=84});
        var scan=await LibraryScanner.ScanAsync(state,[paths[1]],Timeout(paths,2));
        var timedOut=scan.Entries[paths[1]];
        var parsed=(await LibraryScanner.ScanAsync(state,[paths[1]])).Entries[paths[1]];
        foreach(bool late in new[]{true,false}){
            var overlapping=new LibraryScan();
            overlapping.Observe(late?parsed:timedOut);
            overlapping.Observe(late?timedOut:parsed);
            check(overlapping.Entries[paths[1]]==parsed,"overlapping roots retain successful parse in either order");
            var changed=timedOut with{Fingerprint="different"};
            overlapping.Observe(changed);
            check(overlapping.Entries[paths[1]]==changed,"overlapping roots cannot carry a parse across a replacement");
        }
        bool blocked=false;
        try{LibraryImport.PreviewLink(state,scan,[paths[1]],target);}
        catch(InvalidOperationException){blocked=true;}
        check(blocked&&file.Pending&&target.Episodes.Count==1,"timeout cannot offer an invented first episode");
        var before=System.Text.Json.JsonSerializer.Serialize(state);
        bool failed=false;
        try{await new ImportSession(state,()=>throw new IOException()).Run([],false,null,true);}
        catch(IOException){failed=true;}
        check(failed&&before==System.Text.Json.JsonSerializer.Serialize(state)&&Active(state).Contains(file),
            "timeout recovery rollback restores provisional ownership");
        target.Rating=7;
        string db=Path.Combine(tmp,"name-rollback");
        state=Reopen(db,state);
        check(Active(state).Single(x=>x.Pending).Id==file.Id,"unrelated save cannot revive a failed assignment");
        await new ImportSession(state,()=>{}).Run([],false,null,true);
        state=Reopen(db,state);
        check(Pair(state)&&Active(state).Any(f=>f.Id==file.Id)&&Active(state).Single(f=>f.Id==first.Id).Position==84&&
            state.Seasons.Single().Episodes.Single(e=>e.Number==1).Watched&&state.History.Single().FileId==first.Id&&
            state.Seasons.Single().Rating==7,"explicit retry preserves other episode and history");

        state=await Pending(true);
        var standalone=Active(state).Single();
        await new ImportSession(state,()=>{}).Run([],false,null,true);
        check(state.Roots.Count==0&&state.Seasons.Single().Episodes.Single().Number==2&&
            Active(state).Single()==standalone&&!standalone.Pending,"standalone rescan recovers only the selected file");

        state=await Pending();
        file=Active(state).Single(f=>f.Pending);
        LibraryScanner.Reassign(state,file,"Manual",3,12,"SP");
        state=Reopen(db,state);
        await new ImportSession(state,()=>{}).Run([folder],false,null,false);
        check(state.Seasons.Single(s=>s.Series=="Manual").Episodes.Single() is {Number:12,Kind:"SP",Files:[{Pending:false} cut]}&&
            cut.Id==file.Id,"manual correction takes precedence after restart");

        state=await Pending();
        target=state.Seasons.Single(s=>!s.IsReviewOwner);
        file=Active(state).Single(f=>f.Pending);
        target.Episodes.Add(new(){Number=2,Watched=true});
        await new ImportSession(state,()=>{}).Run([folder],false,null,false);
        check(file.Pending&&target.Episodes.Last().Files.Count==0&&target.Episodes.Last().Watched,
            "occupied slot cannot silently pass on watched state");
        state=await Pending();
        state.FolderRules=[new(folder,state.Seasons.First().Id,5),new(folder,state.Seasons.First().Id,2)];
        await new ImportSession(state,()=>{}).Run([folder],false,null,false);
        check(Active(state).Single(f=>f.Path==paths[1]).Pending,"conflicting offsets cannot resolve a timeout");

        // Older builds persisted a plain season named after the file stem.
        foreach(bool edited in new[]{false,true}){
            state=await Pending();
            var legacy=state.Seasons.Single(s=>s.IsReviewOwner);
            legacy.Series=legacy.Name=Path.GetFileNameWithoutExtension(paths[1]);
            legacy.FolderReviewSource=null;
            legacy.Number=1;
            legacy.Favorite=edited;
            var ep=legacy.Episodes.Single();
            ep.Number=1;
            ep.Files.Single().NumberOrigin=NumberSource.Name;
            state=Reopen(db,state);
            await new ImportSession(state,()=>{}).Run([folder],false,null,false);
            check(edited?state.Seasons.Any(s=>s.Id==legacy.Id&&s.Favorite&&s.Episodes.Single().Files.Single().Pending):Pair(state),
                "legacy recovery respects personal data");
        }
    }

    static async Task Uncertain(string tmp,Action<bool,string> check)
    {
        var root=Directory.CreateDirectory(Path.Combine(tmp,"uncertain-scan")).FullName;
        var path=Path.Combine(root,"Example S01E01.mkv");
        File.WriteAllText(path,"first");
        var state=new LibraryState();
        async Task Hold(){
            var scan=await LibraryScanner.ScanAsync(state,[root],Timeout([path],1));
            LibraryImport.Apply(state,scan,[root],null);
        }
        await Hold();
        var first=Active(state).Single();
        var ready=await LibraryScanner.ScanAsync(state,[root]);
        using(var stop=new CancellationTokenSource()){
            stop.Cancel();
            try{LibraryImport.Apply(state,ready,[root],null,cancellation:stop.Token);}
            catch(OperationCanceledException){}
            check(first.Pending&&Active(state).Single()==first,"cancelled recovery retains pending source");
        }
        LibraryScanner.Reassign(state,first,"Chosen",2,9,"正片");
        LibraryImport.Apply(state,ready,[root],null);
        check(state.Seasons.Single().Episodes.Single().Number==9&&first.NumberOrigin==NumberSource.Manual,
            "manual correction during a scan cannot be undone by the completed parse");
        first.Position=84;
        File.WriteAllText(path,"another version");
        await Hold();
        state=Reopen(Path.Combine(tmp,"uncertain-db"),state);
        await new ImportSession(state,()=>{}).Run([],false,null,true);
        var current=Active(state).Single();
        var versions=state.Seasons.SelectMany(s=>s.Episodes).SelectMany(Watch.AllVersions).ToArray();
        check(current.Pending&&current.Id!=first.Id&&current.Position==0&&versions.Single(f=>f.Id==first.Id).Position==84,
            "a timed-out replacement cannot inherit its predecessor or confirm itself");

        var unclear=Path.Combine(root,"Example - 01-12.mkv");
        File.WriteAllText(unclear,"batch");
        state=new LibraryState();
        var batch=await LibraryScanner.ScanAsync(state,[unclear],Timeout([unclear],1));
        LibraryImport.Apply(state,batch,[unclear],null);
        await new ImportSession(state,()=>{}).Run([unclear],false,null,false);
        check(Active(state).Single().Pending&&state.Seasons.Single().IsReviewOwner,
            "a successful but ambiguous parse must remain pending");
    }

    static async Task LegacyCollision(string tmp,Action<bool,string> check,string order)
    {
        var root=Directory.CreateDirectory(Path.Combine(tmp,"legacy-collision-"+order)).FullName;
        string old=Path.Combine(root,"Show - 02.mkv");
        File.WriteAllText(old,"old");
        var state=new LibraryState();
        var scan=await LibraryScanner.ScanAsync(state,[root],Timeout([old],1));
        LibraryImport.Apply(state,scan,[root],null);
        var legacy=state.Seasons.Single();
        legacy.Series=legacy.Name=Path.GetFileNameWithoutExtension(old);
        legacy.FolderReviewSource=null;
        legacy.Number=1;
        legacy.Episodes.Single().Number=1;
        var file=Active(state).Single();
        file.NumberOrigin=NumberSource.Name;
        string added=Path.Combine(root,"Show - 02_S01E03.mkv");
        File.WriteAllText(added,"another title");
        if(order=="separate")await new ImportSession(state,()=>{}).Run([added],false,null,false);
        if(order=="still-timeout"){
            var retry=await LibraryScanner.ScanAsync(state,[root],Timeout([old],1));
            LibraryImport.Apply(state,retry,[root],null);
        }
        await new ImportSession(state,()=>{}).Run([root],true,null,false);
        state=Reopen(Path.Combine(tmp,"collision-db"),state);
        check(state.Seasons.Count==2&&Active(state).Length==2&&
            state.Seasons.Single(s=>s.Series=="Show").Episodes.Single().Files.Single().Id==file.Id&&
            state.Seasons.Single(s=>s.Series=="Show - 02").Episodes.Single().Files.Single().Path==added,
            "real title colliding with the former fallback survives recovery "+order);
    }

    static async Task Mixed(string tmp,Action<bool,string> check)
    {
        var folder=Directory.CreateDirectory(Path.Combine(tmp,"scan-order")).FullName;
        string Add(string stem){
            var path=Path.Combine(folder,stem+".mkv");
            File.WriteAllText(path,stem);
            return path;
        }
        var paths=new[]{"Coast S01E01","Coast S01E02","Coast S02E01","Coast S - 01","Coast T - 01",
            "Coast SP03","Coast OVA02","Coast 特典映像 01"}.Select(Add).ToArray();
        Add("Coast [CD][01]");
        Add("Coast [menu][01]");
        var writing=Path.Combine(folder,"Coast S01E03.mkv");
        File.WriteAllBytes(writing,[]);
        var random=new Random(5227);
        for(int i=0;i<6;i++){
            var state=new LibraryState();
            var session=new ImportSession(state,()=>{});
            var order=paths.ToArray();
            random.Shuffle(order);
            if(i==0)await session.Run([folder],false,null,false);
            else foreach(var batch in order.Chunk(i==1?1:i))await session.Run(batch,false,null,false);
            await session.Run([folder],true,null,false);
            var main=state.Seasons.SingleOrDefault(s=>s.Series=="Coast"&&s.Number==1);
            check(state.Seasons.Count==4&&main!=null&&Active(state).Length==paths.Length&&
                Active(state).All(f=>!f.Pending&&paths.Contains(f.Path))&&
                state.Seasons.Single(s=>s.Number==2).Episodes.Single().Files.Single().Path==paths[2]&&
                state.Seasons.Any(s=>s.Series=="Coast S")&&state.Seasons.Any(s=>s.Series=="Coast T")&&
                main.Episodes.Select(e=>(e.Kind,e.Number)).ToHashSet().SetEquals(
                    [("正片",1d),("正片",2d),("SP",3d),("OVA",2d),("特典",1d)]),
                $"mixed scan seed 5227 batch {i}");
        }
        var partial=new LibraryState();
        var importer=new ImportSession(partial,()=>{});
        await importer.Run([folder],false,null,false);
        File.WriteAllText(writing,"now complete");
        await importer.Run([folder],true,null,false);
        check(partial.Seasons.Single(s=>s.Series=="Coast"&&s.Number==1).Episodes.Any(e=>
            e.Kind=="正片"&&e.Number==3&&e.Files.Single().Path==writing),"newly finished video recognized without a new season");
    }

    static async Task<LibraryState> Held(string root,params string[] paths)
    {
        var state=new LibraryState();
        var scan=await LibraryScanner.ScanAsync(state,[root],Timeout(paths,(1<<paths.Length)-1));
        LibraryImport.Apply(state,scan,[root],null);
        return state;
    }

    static async Task ReadingPending(string tmp,Action<bool,string> check)
    {
        foreach(bool record in new[]{true,false}){
            var root=Path.Combine(tmp,"pending-reader-"+record);
            string path=Clip(root,"","Orbit S01E01"),other=Clip(root,"","Orbit S01E02");
            var state=await Held(root,path,other);
            var (season,episode,file)=Locate(state,path);
            var queue=PlaybackQueue.Create(season,episode,file,_=>"pending",out _)!;
            string db=Path.Combine(tmp,"pending-db-"+record);
            using(var store=new Store(db)){
                void Save()=>store.Save(state);
                Save();
                var scan=new ImportSession(state,Save);
                using(await queue.AcquireAsync(state,queue.Items[queue.Index],default,
                    (f,token)=>MediaContent.OpenForPlaybackAsync(state,f,token),f=>!MediaPathClaims.IsConflicted(state,f))){
                    await scan.Run([root],true,null,false);
                    check(Locate(state,path)==(season,episode,file)&&file.Pending&&!Locate(state,other).File.Pending,
                        "before first sample only the open cut must stay in its original pending slot");
                    var recorder=new WatchRecorder(state,queue,!record,null,store.SavePlayback,Save);
                    recorder.Report(new(queue.Items[queue.Index],5,90,5,0,5,true,false,"pending-reader"));
                }
                await scan.Run([root],true,null,false);
            }
            using var reader=new Store(db);
            var restored=reader.Load();
            var cut=Locate(restored,path);
            check(cut.File.Id==file.Id&&cut.File.Pending==record&&cut.File.Position==(record?5:0)&&
                (record?restored.History is [{Seconds:5} h]&&h.SeasonId==season.Id&&h.EpisodeId==episode.Id&&h.FileId==file.Id:
                    restored.History.Count==0&&cut.Episode.Number==1),
                "first checkpoint survives rescan and restart, private playback leaves no permanent hold "+record);
        }
    }

    static (Season Season,Episode Episode,MediaFile File) Locate(LibraryState state,string path)=>
        (from s in state.Seasons from e in s.Episodes from f in e.Files where f.Path==path select (s,e,f)).Single();

    static string Clip(string root,string folder,string stem)
    {
        string path=Path.Combine(Directory.CreateDirectory(Path.Combine(root,folder)).FullName,stem+".mkv");
        File.WriteAllText(path,stem+" "+folder);
        return path;
    }

    static async Task SeasonGuards(string tmp,Action<bool,string> check)
    {
        foreach(var (sub,name) in new[]{("files","Example S00E01"),("files","Example 第零季 第01集"),
            ("files","Example 第0期 第01集"),("Season 00","Example - 01")}){
            // Keep the fixture directory itself free of titles and season tokens.
            string folder=Path.Combine(tmp,"zero",Guid.NewGuid().ToString("N"));
            string first=Clip(folder,"files","Example S01E01"),zero=Clip(folder,sub,name);
            var state=new LibraryState();
            var session=new ImportSession(state,()=>{});
            await session.Run([first],false,null,false);
            var original=Active(state).Single();
            var ep=state.Seasons.Single().Episodes.Single();
            ep.Watched=true;ep.PreferredFileId=original.Id;original.Position=84;
            await session.Run([folder],false,null,false);
            File.Delete(first);
            await session.Run([],false,null,true);
            state=Reopen(Path.Combine(folder,"db"),state);
            var kept=state.Seasons.Single(s=>!s.IsReviewOwner&&s.Number==1).Episodes.Single(e=>e.Id==ep.Id);
            var extra=Active(state).Single(f=>f.Path==zero);
            check(extra.Pending&&extra.Position==0&&state.Seasons.Any(s=>s.IsReviewOwner&&s.Episodes.Any(e=>e.Files.Contains(extra))),
                "zero season needs explicit assignment "+name);
            check(kept.Watched&&kept.PreferredFileId==original.Id&&kept.Files is [{Position:84}]&&
                kept.Files[0].Id==original.Id&&kept.Files[0].Problem!="","missing first season has no playable substitute "+name);
            LibraryScanner.Reassign(state,extra,"Example",1,1,"特别篇");
            check(!extra.Pending&&kept.Files.Count==1,"explicit zero season correction "+name);
        }
        {
            string folder=Path.Combine(tmp,"zero-controls");
            var state=new LibraryState();
            var session=new ImportSession(state,()=>{});
            foreach(string name in new[]{"Example S00E01","Example S01E01","Example S02E01","Example S00 SP02","Example - 03"})
                await session.Run([Clip(folder,"files",name)],false,null,false);
            check(Active(state).Count(f=>f.Pending)==1&&state.Seasons.Count(s=>!s.IsReviewOwner)==2&&
                state.Seasons.Single(s=>!s.IsReviewOwner&&s.Number==1).Episodes.Count(e=>e.Kind=="正片")==2&&
                state.Seasons.SelectMany(s=>s.Episodes).Any(e=>e.Kind!="正片"&&e.Files is [{Pending:false}]),
                "zero first, regular, unmarked, second season and SP stay distinct");
        }
        foreach(bool mapped in new[]{true,false}){
            string folder=Path.Combine(tmp,"rules",mapped.ToString());
            string first=Clip(folder,"files","Example S01E01");
            var state=new LibraryState();
            await new ImportSession(state,()=>{}).Run([first],false,null,false);
            var file=Active(state).Single();
            int number=mapped?2:1;
            LibraryScanner.Reassign(state,file,"Example",number,13,"正片",true);
            var dest=state.Seasons.Single(s=>s.Number==number);
            var rule=state.FolderRules.Single();
            bool refused=false;
            try{MediaChanges.Run(c=>LibraryScanner.Remember(state,file,dest,dest,13,"正片",c,Timeout([first],1)));}
            catch(InvalidOperationException error){refused=error.Message.Contains("目录");}
            check(refused&&state.FolderRules.Single()==rule,"rule timeout does not erase binding "+mapped);
            state=Reopen(Path.Combine(folder,"db"),state);
            string next=Clip(folder,"files","Example S01E02");
            await new ImportSession(state,()=>{}).Run([folder],true,null,false);
            check(state.FolderRules.Single()==rule&&state.Seasons.Single(s=>s.Id==dest.Id).Episodes
                .Any(e=>e.Number==14&&e.Files is [{Pending:false} f]&&f.Path==next),"rule survives reload "+mapped);
        }
        {
            string folder=Path.Combine(tmp,"mixed-series");
            string first=Clip(folder,"files","Example S01E01"),other=Clip(folder,"files","Other S01E01");
            string unrelated=Clip(tmp,"elsewhere","Translated S01E01");
            var state=new LibraryState();
            await new ImportSession(state,()=>{}).Run([first,other,unrelated],false,null,false);
            state.Seasons.Single(s=>s.Series=="Other").Aliases.Add("Translated");
            var dest=state.Seasons.Single(s=>s.Series=="Example");
            LibraryScanner.Reassign(state,Active(state).Single(f=>f.Path==first),"Example",1,13,"正片",true);
            dest.Aliases.Add("Localized");
            string normal=Clip(folder,"files","Example S01E02");
            await new ImportSession(state,()=>{}).Run([normal],false,null,false);
            var watched=dest.Episodes.Single(e=>e.Number==14);
            watched.Watched=true;watched.PreferredFileId=watched.Files.Single().Id;
            string foreign=Clip(folder,"files","Other S01E02"),alias=Clip(folder,"files","Localized S01E03");
            string translated=Clip(folder,"files","Translated S01E04");
            await new ImportSession(state,()=>{}).Run([folder],true,null,false);
            state=Reopen(Path.Combine(folder,"db"),state);
            var owner=state.Seasons.Single(s=>s.Id==dest.Id);
            check(Active(state).Single(f=>f.Path==foreign).Pending&&owner.Episodes.Single(e=>e.Id==watched.Id) is
                {Watched:true,Files:[var original]}&&original.Id==watched.PreferredFileId,"foreign title cannot borrow watched episode");
            check(owner.Episodes.Any(e=>e.Number==15&&e.Files is [{Pending:false} f]&&f.Path==alias),"bound aliases still receive offsets");
            check(Active(state).Single(f=>f.Path==translated).Pending,"same-folder alias survives a primary title elsewhere");
            var otherSeason=state.Seasons.Single(s=>s.Series=="Other");
            var link=new ImportSession(state,()=>{});
            var preview=await link.PreviewLink([foreign],otherSeason);
            await link.Run([foreign],false,otherSeason,false,preview);
            check(otherSeason.Episodes.Any(e=>e.Number==2&&e.Files is [{Pending:false} f]&&f.Path==foreign)&&
                state.FolderRules.Single().Offset==12,"explicit assignment overrides a mixed folder without rebinding");
        }
    }

    static async Task References(string tmp,Action<bool,string> check)
    {
        string root=Path.Combine(tmp,"held-refs");
        string[] paths=[Clip(root,"","星海来信 S01E01"),Clip(root,"","星海来信 S01E02")];
        foreach(int index in new[]{0,1})
        foreach(string mode in new[]{"history","capture","legacy","unresolved","conflict","preference","edit"}){
            string tag=$"review {index} {mode}";
            var state=await Held(root,paths);
            var (owner,ep,file)=Locate(state,paths[index]);
            var sibling=Locate(state,paths[1-index]).File;
            if(index==1)owner.Episodes.Reverse();
            if(mode=="history")Watch.Update(state,owner,ep,file,new(),0,1,3,1);
            if(mode=="capture")state.Captures.Add(new(){SeasonId=owner.Id,EpisodeId=ep.Id,FileId=file.Id,Path="still.png",Favorite=true});
            if(mode=="legacy")state.History.Add(new(){SeasonId=owner.Id,FileId=file.Id,Seconds=1});
            if(mode=="unresolved")state.History.Add(new(){SeasonId=owner.Id,Seconds=1});
            if(mode=="conflict")state.Captures.Add(new(){SeasonId=owner.Id,EpisodeId=ep.Id,FileId=sibling.Id,Path="mismatch.png"});
            if(mode=="preference")state.Prefs.HeroId=owner.Id;
            if(mode=="edit")owner.Draft="keep";
            string db=Path.Combine(tmp,"ref-db");
            state=Reopen(db,state);
            await new ImportSession(state,()=>{}).Run([root],true,null,false);
            state=Reopen(db,state);
            var held=Locate(state,paths[index]);
            var other=Locate(state,paths[1-index]);
            check(held.File.Pending&&held.File.Id==file.Id&&held.Episode.Id==ep.Id&&held.Season.Id==owner.Id&&
                held.File.Position==(mode=="history"?1:0)&&state.History.Count==(mode is "history" or "legacy" or "unresolved"?1:0)&&
                state.History.All(h=>h.SeasonId==owner.Id&&h.FileId==(mode=="unresolved"?"":file.Id)&&
                    h.EpisodeId==(mode=="history"?ep.Id:""))&&state.Captures.Count==(mode is "capture" or "conflict"?1:0)&&
                state.Captures.All(c=>c.FileId==(mode=="conflict"?sibling.Id:file.Id)&&c.SeasonId==owner.Id&&c.EpisodeId==ep.Id&&
                    c.Favorite==(mode=="capture")),tag+" original intact");
            bool local=mode is "history" or "capture" or "legacy";
            check(other.File.Id==sibling.Id&&other.File.Position==0&&!other.Episode.Watched&&
                (local?!other.File.Pending&&other.Season.Series=="星海来信"&&other.Episode.Number==2-index:
                    other.File.Pending&&other.Season.Id==owner.Id),tag+" sibling ownership");
        }
    }

    static async Task Competition(string tmp,Action<bool,string> check)
    {
        var random=new Random(5228);
        foreach(bool both in new[]{false,true})
        foreach(string side in new[]{"A","Z"})
        for(int order=0;order<3;order++){
            var tag=$"cuts {side} {both} order {order}";
            string root=Path.Combine(tmp,$"cuts-{side}-{both}-{order}");
            var hd=Clip(root,"M","星海来信 S01E01 [1080p]");
            string sd=both?Clip(root,side,"星海来信 S01E01 [720p]"):"";
            var state=await Held(root,both?[hd,sd]:[hd]);
            string id=Locate(state,hd).File.Id;
            string? otherId=both?Locate(state,sd).File.Id:null;
            if(!both)sd=Clip(root,side,"星海来信 S01E01 [720p]");
            string next=Clip(root,"N","星海来信 S01E02");
            string sp=Clip(root,"O","星海来信 SP01");
            string[] input=[hd,sd,next,sp];
            if(order==1)Array.Reverse(input);
            if(order==2)random.Shuffle(input);
            await new ImportSession(state,()=>{}).Run(input,false,null,false);
            state=Reopen(Path.Combine(tmp,"multi-db"),state);
            var held=Locate(state,hd);
            var other=Locate(state,sd);
            check(held.File.Id==id&&held.File.Pending&&held.Season.IsReviewOwner&&held.File.Position==0&&
                held.File.Reason.Contains("版本")&&other.File.Id!=id&&other.File.Position==0&&
                (both?other.File.Id==otherId&&other.File.Pending&&other.Season.IsReviewOwner:
                    !other.File.Pending&&other.Season.Series=="星海来信"&&other.Episode.Number==1&&other.Episode.Files.Count==1),
                tag+" same slot requires review");
            check(Active(state).Length==4&&Locate(state,next).Episode is {Number:2,Kind:"正片"}&&
                Locate(state,sp).Episode is {Number:1,Kind:"SP"}&&state.Seasons.Count==2,tag+" unrelated slots");
        }
    }

    static async Task StableReview(string tmp,Action<bool,string> check)
    {
        foreach(var mode in new[]{"history","occupied","unclear","rule","two"}){
            var root=Path.Combine(tmp,"stable-"+mode);
            var path=Clip(root,"",mode=="unclear"?"星海来信 - 01-12":"星海来信 S01E01 [1080p]");
            string? another=mode=="two"?Clip(root,"","星海来信 S01E01 [720p]"):null;
            var state=await Held(root,another==null?[path]:[path,another]);
            var (owner,ep,file)=Locate(state,path);
            Season? target=null;
            if(mode=="history")Watch.Update(state,owner,ep,file,new(),0,1,3,1);
            if(mode is "occupied" or "rule"){
                var cut=new MediaFile{Path=Path.Combine(tmp,"untouched.mkv"),Position=84};
                target=new(){Series="星海来信",Name="星海来信",Number=1,
                    Episodes=[new(){Number=1,Watched=true,Files=[cut],PreferredFileId=cut.Id}]};
                state.Seasons.Add(target);
                if(mode=="rule")state.FolderRules=[new(root,target.Id,1),new(root,target.Id,2)];
            }
            int writes=0,parses=0;
            int candidates=another==null?1:2;
            ParsedName Count(string name,out bool named){
                Interlocked.Increment(ref parses);
                return MediaNames.Parse(name,out named);
            }
            var session=new ImportSession(state,()=>writes++,parse:Count);
            await session.Run([root],true,null,false);
            var again=await session.Run([root],true,null,false);
            var third=await session.Run([root],true,null,false);
            check(file.Pending&&file.Reason.Length>0&&!file.Reason.Contains("超时")&&!file.Reason.Contains("名称复杂")&&
                (mode!="occupied"||file.Reason.Contains("版本"))&&(mode!="history"||file.Reason.Contains("记录"))&&
                (mode!="rule"||file.Reason.Contains("规则")),"resolved reason "+mode);
            check(writes==1&&again==null&&third==null,$"unchanged {mode} saves={writes} expected 1");
            check(parses==candidates,$"stable {mode} parsed {parses} expected {candidates}");
            var priorId=target?.Episodes[0].PreferredFileId;
            state=Reopen(Path.Combine(tmp,"stable-db"),state);
            session=new ImportSession(state,()=>writes++,parse:Count);
            var after=await session.Run([root],true,null,false);
            await session.Run([root],true,null,false);
            check(writes==1&&after==null&&parses==2*candidates&&Locate(state,path).File.Id==file.Id&&
                Locate(state,path).File.Reason==file.Reason,"reopen unchanged "+mode);
            if(target==null)continue;
            target=state.Seasons.Single(s=>s.Id==target.Id);
            check(target.Episodes.Single() is {Watched:true,Files:[{Position:84}]}&&
                target.Episodes.Single().PreferredFileId==priorId,"preserve default "+mode);
            if(mode=="occupied")target.Episodes[0].Number=3;
            else state.FolderRules.RemoveAt(1);
            await session.Run([root],true,null,false);
            var current=Locate(state,path);
            check(!current.File.Pending&&current.File.Id==file.Id&&current.Episode.Number==(mode=="rule"?2:1)&&
                current.File.Position==0&&!current.Episode.Watched&&writes==2,"changed condition "+mode);
        }
    }


    static async Task AcrossBatches(string tmp,Action<bool,string> check)
    {
        var random=new Random(5229);
        foreach(bool reverse in new[]{false,true}){
            string root=Path.Combine(tmp,"partial-"+reverse),db=Path.Combine(tmp,"partial-db");
            string[] paths=[Clip(root,reverse?"A":"M","星海来信 S01E01 [1080p]"),
                Clip(root,reverse?"M":"A","星海来信 S01E01 [720p]")];
            var basis=await Held(root,paths);
            var ids=paths.Select(p=>Locate(basis,p).File.Id).ToArray();
            if(reverse)basis.Seasons.Single().Episodes.Reverse();
            await new ImportSession(basis,()=>{}).Run([root],true,null,false);
            bool Both(LibraryState s)=>s.Seasons is [{IsReviewOwner:true}]&&Active(s).Length==2&&
                s.History.Count==0&&s.Captures.Count==0&&paths.Select((path,i)=>{
                    var item=Locate(s,path);
                    return item.File.Id==ids[i]&&item.File.Pending&&item.File.ContestedSlot is {Kind:"正片",Number:1,SeasonId:null}&&
                        item.File.Position==0&&!item.Episode.Watched&&
                        item.Episode.PreferredFileId==""&&item.Episode.Files.Count==1;
                }).All(ok=>ok);
            check(Both(basis),"full scan retains both competitors");
            string[] cases=["all","part0","part1","timeout0","timeout1","locked0","locked1"];
            random.Shuffle(cases);
            foreach(string mode in cases){
                string tag=$"seed 5229 cross-batch reverse={reverse} {mode}";
                var state=Reopen(db,basis);
                int i=mode.EndsWith('1')?1:0;
                int saves=0,parses=0;
                bool partial=mode.StartsWith("part");
                ParsedName Count(string path,out bool named){
                    if(partial&&path!=paths[i])throw new InvalidOperationException("scanned unselected sibling");
                    Interlocked.Increment(ref parses);
                    if(mode.StartsWith("timeout")&&path==paths[i])throw new RegexMatchTimeoutException();
                    return MediaNames.Parse(path,out named);
                }
                var session=new ImportSession(state,()=>saves++,parse:Count);
                using(var locked=mode.StartsWith("locked")?File.Open(paths[i],FileMode.Open,FileAccess.Read,FileShare.None):null){
                    await session.Run(partial?[Path.GetDirectoryName(paths[i])!]:[root],!partial,null,false);
                    if(locked!=null)check(Locate(state,paths[i]).File.Problem!="",tag+" actually inaccessible");
                }
                check(Both(state),tag+" must not choose the only observed version");
                if(partial)check(parses==1,tag+" only requested directory read");
                if(mode=="all"){
                    await session.Run([root],true,null,false);
                    check(saves==0&&parses==2,tag+" reuse successful names without saving");
                }
                state=Reopen(db,state);
                await new ImportSession(state,()=>{}).Run([root],true,null,false);
                check(Both(Reopen(db,state))&&Active(state).All(f=>f.Problem==""),tag+" after restart and full scan");
            }
            foreach(string action in new[]{"confirm","move","detach","rollback"}){
                var state=Reopen(db,basis);
                var (owner,_,file)=Locate(state,paths[0]);
                bool failed=false;
                var edits=new MediaEdits(state,()=>{if(action=="rollback")throw new IOException();});
                try{
                    if(action=="detach")edits.Detach(file);
                    else edits.Reassign(owner,file,[(file,1)],"星海来信",action=="confirm"?1:2,"正片",false);
                }catch(IOException)when(action=="rollback"){failed=true;}
                if(action=="confirm"){
                    var chosen=Locate(state,paths[0]);
                    chosen.Episode.Watched=true;
                    chosen.Episode.PreferredFileId=file.Id;
                    Watch.Update(state,chosen.Season,chosen.Episode,file,new(),0,1,3,1);
                    state.Captures.Add(new(){SeasonId=chosen.Season.Id,EpisodeId=chosen.Episode.Id,FileId=file.Id,Path="frame.png"});
                }
                state.Prefs.Offline=true;
                state=Reopen(db,state);
                await new ImportSession(state,()=>{}).Run([Path.GetDirectoryName(paths[1])!],false,null,false);
                state=Reopen(db,state);
                var other=Locate(state,paths[1]);
                check(other.File.Id==ids[1]&&other.File.Position==0&&!other.Episode.Watched&&other.Episode.PreferredFileId==""&&
                    other.File.Pending==(action is "rollback" or "confirm")&&state.Prefs.Offline,"cross-batch release "+action);
                if(action=="rollback"){check(failed&&Both(state),"failed selection remains contested after unrelated save");continue;}
                if(action=="detach"){
                    await new ImportSession(state,()=>{}).Run([root],true,null,false);
                    check(Active(state).Length==1&&state.IgnoredPaths.Contains(paths[0])&&
                        state.Seasons.SelectMany(s=>s.Episodes).SelectMany(Watch.AllVersions).Any(f=>f.Id==ids[0])&&
                        other.Season.Number==1&&other.Episode.Number==1,"detached peer stays archived");
                }else{
                    var chosen=Locate(state,paths[0]);
                    check(chosen.File.Id==ids[0]&&!chosen.File.Pending&&chosen.File.ContestedSlot==null&&chosen.Episode.Files.Count==1&&
                        (action=="confirm"?chosen.Episode.Watched&&chosen.Episode.PreferredFileId==ids[0]&&chosen.File.Position==1&&
                            state.History.Single().FileId==ids[0]&&state.Captures.Single().FileId==ids[0]:
                            chosen.Season.Number==2&&other.Season.Number==1&&other.Episode.Number==1),"manual selection retained "+action);
                }
            }
        }
    }

    static async Task DisputeScope(string tmp,Action<bool,string> check)
    {
        string root=Path.Combine(tmp,"dispute-scope"),db=Path.Combine(tmp,"scope-db");
        string[] paths=[Clip(root,"M","Coast S01E01 [1080p]"),Clip(root,"A","Coast S01E01 [720p]"),
            Clip(root,"Z","Coast S01E01 [480p]"),Clip(root,"M","Coast S01E02"),
            Clip(root,"M","Coast S02E01"),Clip(root,"M","Coast SP01")];
        var state=await Held(root,paths);
        var ids=paths.Select(p=>Locate(state,p).File.Id).ToArray();
        await new ImportSession(state,()=>{}).Run([root],true,null,false);
        state=Reopen(db,state);
        var season=Locate(state,paths[3]).Season;
        check(paths.Take(3).All(p=>Locate(state,p).File.ContestedSlot?.SeasonId==season.Id)&&
            Locate(state,paths[3]).Episode.Number==2&&Locate(state,paths[4]).Season.Number==2&&
            Locate(state,paths[5]).Episode.Kind=="SP"&&paths.Skip(3).All(p=>!Locate(state,p).File.Pending),
            "contested slot leaves the other season, episode and SP independent");
        // Resolve by the existing target ID even after the displayed key changes.
        season.Aliases.Add(season.Series);
        season.Series=season.Name="Coast renamed";
        var peer=Locate(state,paths[1]).File;
        peer.Reason="review";
        LibraryScanner.Detach(state,Locate(state,paths[2]).File);
        state=Reopen(db,state);
        await new ImportSession(state,()=>{}).Run([paths[0]],false,null,false);
        var first=Locate(state,paths[0]).File;
        check(first.Pending&&first.Id==ids[0]&&first.ContestedSlot?.SeasonId==season.Id&&
            Locate(state,paths[1]).File.Pending,"unseen third-party peer doesn't depend on prompt text or title");
        LibraryScanner.Reassign(state,Locate(state,paths[1]).File,"Coast renamed",1,7,"正片",target:Locate(state,paths[3]).Season);
        await new ImportSession(state,()=>{}).Run([paths[0]],false,null,false);
        state=Reopen(db,state);
        var recovered=Locate(state,paths[0]);
        check(recovered.Season.Id==season.Id&&recovered.File.Id==ids[0]&&!recovered.File.Pending&&
            recovered.File.ContestedSlot==null&&recovered.Episode.Number==1&&Locate(state,paths[1]).Episode.Number==7&&
            state.IgnoredPaths.Contains(paths[2])&&Active(state).Length==5,"last active peer moved to another episode");
    }

    static async Task CacheChanges(string tmp,Action<bool,string> check)
    {
        string root=Path.Combine(tmp,"review-evidence");
        var path=Clip(root,"","星海来信 S01E01");
        var state=await Held(root,path);
        var (owner,episode,file)=Locate(state,path);
        Watch.Update(state,owner,episode,file,new(),0,1,3,1);
        int parses=0,saves=0;
        ParsedName Count(string name,out bool named){
            if(++parses==1)throw new RegexMatchTimeoutException();
            return MediaNames.Parse(name,out named);
        }
        var session=new ImportSession(state,()=>saves++,parse:Count);
        await session.Run([root],true,null,false);
        await session.Run([root],true,null,false);
        await session.Run([root],true,null,false);
        check(parses==2&&saves==1&&file.Reason.Contains("记录"),"timeout retries, stable successful parse reused");
        await session.Run([root],false,null,false);
        check(parses==3&&saves==2&&file.Pending,"manual import verifies again");
        await session.Run([root],true,null,false);
        var stamp=File.GetLastWriteTimeUtc(path);
        var bytes=File.ReadAllBytes(path);
        bytes[^1]^=1;
        File.WriteAllBytes(path,bytes);
        File.SetLastWriteTimeUtc(path,stamp);
        await session.Run([root],true,null,false);
        var now=Locate(state,path);
        check(parses==5&&saves==3&&now.File.Id!=file.Id&&now.File.Pending&&now.File.Position==0&&
            state.History.Single().FileId==file.Id&&file.Position==1&&Watch.AllVersions(episode).Contains(file),
            "cached name cannot authorize a replacement with identical timestamp and size");
    }

    static async Task Combined(string tmp,Action<bool,string> check)
    {
        string root=Path.Combine(tmp,"sequence"),db=Path.Combine(tmp,"sequence-db");
        var a=Clip(root,"M","星海来信 S01E01");
        var b=Clip(root,"M","星海来信 S01E02 [1080p]");
        var c=Clip(root,"M","星海来信 S01E03");
        var state=await Held(root,a,b,c);
        var (owner,first,file)=Locate(state,a);
        string second=Locate(state,b).File.Id,third=Locate(state,c).File.Id;
        Watch.Update(state,owner,first,file,new(),0,1,3,1);
        state.Captures.Add(new(){SeasonId=owner.Id,EpisodeId=first.Id,FileId=file.Id,Path="sequence.png"});
        var other=Clip(root,"Z","星海来信 S01E02 [720p]");
        string alternate;
        using(var store=new Store(db)){
            store.Save(state);
            using var observer=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=Path.Combine(db,"library.sqlite3"),Mode=SqliteOpenMode.ReadWrite,Pooling=false
            }.ToString());
            observer.Open();
            using var command=observer.CreateCommand();
            long Version(){command.CommandText="PRAGMA data_version";return (long)command.ExecuteScalar()!;}
            int saves=0;
            var session=new ImportSession(state,()=>{saves++;store.Save(state);});
            var before=Version();
            await session.Run([root],true,null,false);
            var committed=Version();
            await session.Run([root],true,null,false);
            check(saves==1&&before!=committed&&committed==Version(),"sequence no extra callback or SQLite commit");
            var alt=Locate(state,other);
            alternate=alt.File.Id;
            check(Locate(state,b).File.Pending&&!alt.File.Pending&&!Locate(state,c).File.Pending&&
                Locate(state,c).File.Id==third,"sequence two held and two confirmed");
            LibraryScanner.Reassign(state,alt.File,"Manual",2,9,"SP");
            store.Save(state);
            var snapshot=System.Text.Json.JsonSerializer.Serialize(state);
            command.CommandText="CREATE TRIGGER reject_recovery BEFORE INSERT ON records WHEN NEW.kind='season' "+
                "BEGIN SELECT RAISE(ABORT,'injected review failure'); END";
            command.ExecuteNonQuery();
            bool failed=false;
            try{await session.Run([root],true,null,false);}
            catch(SqliteException e)when(e.Message.Contains("injected review failure")){failed=true;}
            command.CommandText="DROP TRIGGER reject_recovery";
            command.ExecuteNonQuery();
            check(failed&&snapshot==System.Text.Json.JsonSerializer.Serialize(state)&&
                Locate(state,a).File==file&&state.Seasons.Contains(owner)&&!session.Busy,"sequence rollback");
            using(var verify=new Store(db))check(Locate(verify.Load(),b).File.Pending,"sequence database abort");
            Locate(state,other).Season.Rating=8;
            store.Save(state);
        }
        using(var store=new Store(db)){
            state=store.Load();
            check(Locate(state,b).File.Pending&&Locate(state,b).File.Id==second,"sequence rollback after independent save");
            await new ImportSession(state,()=>store.Save(state)).Run([root],true,null,false);
        }
        using(var store=new Store(db))state=store.Load();
        var moved=Locate(state,b);
        var chosen=Locate(state,other);
        check(Active(state).Length==4&&Active(state).Select(f=>f.Id).Distinct().Count()==4&&
            !moved.File.Pending&&moved.File.Id==second&&moved.Episode.Number==2&&moved.File.Position==0&&!moved.Episode.Watched&&
            chosen.File.Id==alternate&&chosen.Season is {Rating:8,Number:2,Series:"Manual"}&&chosen.Episode is {Kind:"SP",Number:9}&&
            Locate(state,a).File is {Pending:true,Position:1}&&Locate(state,a).File.Id==file.Id&&
            state.History.Single().FileId==file.Id&&state.History.Single().EpisodeId==first.Id&&state.Captures.Single().FileId==file.Id&&
            state.Captures.Single().SeasonId==owner.Id,"sequence retry preserves identities and references");
    }
}
