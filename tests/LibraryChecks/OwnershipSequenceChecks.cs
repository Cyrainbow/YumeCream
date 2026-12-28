using AnimeDesk;
using System.Text.Json;

// A version's identity must survive a sequence of ordinary commands. The
// expected owner, episode and progress are independent of later scan results.
internal static class OwnershipSequenceChecks
{
    enum Route { Manual, ExplicitConflict, ExplicitOther }
    sealed record Cut(string Label,string SeasonId,string EpisodeId,string FileId,string HistoryId,string Fingerprint,
        double Number,double Position,string Name);
    sealed class Mismatch(string message):Exception(message);

    internal static async Task Run(string tmp,Action<bool,string> check)
    {
        int count=0,passed=0;
        foreach(var route in Enum.GetValues<Route>())
        foreach(bool reverse in new[]{false,true}){
            var trace=new List<string>{reverse?"reverse":"forward",route.ToString()};
            var id=$"sequence-{++count:00}";
            try{
                await Exercise(Path.Combine(tmp,id),route,reverse,trace);
                passed++;
                check(true,id);
            }catch(Exception e){
                // Never put local paths, generated IDs, SQLite errors or titles in CI logs.
                var failure=e is Mismatch?e.Message:"expected=success actual="+e.GetType().Name;
                check(false,$"{id} {string.Join(" > ",trace)} {failure}");
            }
        }
        Console.WriteLine($"Ownership sequences {passed}/{count} passed (mixed folder, replacement, rebind, two round trips)");
    }

    static void Equal<T>(string field,T expected,T actual)
    {
        if(!EqualityComparer<T>.Default.Equals(expected,actual))
            throw new Mismatch($"{field} expected={expected} actual={actual}");
    }

    static async Task Exercise(string home,Route route,bool reverse,List<string> trace)
    {
        var original=Directory.CreateDirectory(Path.Combine(home,"source")).FullName;
        var mirror=Directory.CreateDirectory(Path.Combine(home,"mirror")).FullName;
        var db=Path.Combine(home,"profile");
        string root=original;
        const string shared="Cloud S01E01.mkv",anchor="Cloud S01E02.mkv",neighbor="Coast S02E07.mkv";
        const string first="cut A",second="replacement cut B";
        string PathOf(string name)=>Path.Combine(root,name);
        File.WriteAllText(PathOf(shared),first);
        File.WriteAllText(PathOf(anchor),"anchor");
        File.WriteAllText(PathOf(neighbor),"other series");
        var state=new LibraryState{Roots=[root]};
        void Save(){using var store=new Store(db);store.Save(state);}
        void Restart(){using var store=new Store(db);state=store.Load();}
        MediaEdits Edit()=>new(state,Save);
        async Task Import(string path,Season? link=null)=>await new ImportSession(state,Save).Run([path],false,link,false);
        Season Main()=>state.Seasons.Single(s=>s.Series=="Cloud");
        Season Other()=>state.Seasons.Single(s=>s.Series=="Coast");
        Episode Slot(Season s,double number)=>s.Episodes.Single(e=>e.Number==number);
        MediaFile Active()=>state.Seasons.SelectMany(s=>s.Episodes).SelectMany(e=>e.Files).Single(f=>f.Path==PathOf(shared));
        CorrectionPlan Plan(Season source,Episode ep,Season target,int number,bool batch=false)=>
            new(state,new(source,ep,ep.Files.Single(),target.Series,target.Number,"正片",number,batch,true));
        trace.Add("mixed +12");
        string[] files=[PathOf(shared),PathOf(anchor),PathOf(neighbor)];
        if(reverse)Array.Reverse(files);
        // A single scan sorts its entries, so import separately to exercise
        // different persistent row orders as well as opposite rule orders.
        foreach(var path in files)await Import(path);
        Restart();
        Equal("stored order",reverse,state.Seasons[0]==Other());
        var plan=Plan(Main(),Slot(Main(),1),Main(),13,true);
        Equal("mixed preview size",2,plan.Moves.Count);
        Edit().Reassign(plan);
        Equal("anchor offset",12d,state.FolderRules.Single().Offset);

        var cuts=new List<Cut>();
        void Protect(string label,Season season,int number,string name,int position)
        {
            var ep=Slot(season,number);
            var f=ep.Files.Single();
            Equal(label+" source",true,f.Path==PathOf(name));
            Equal(label+" prior progress",0d,f.Position);
            f.Position=position;
            ep.Watched=label=="A";
            ep.PreferredFileId=f.Id;
            season.Favorite=true;season.Manual=true;season.Status="看完";season.Rating=8;season.Review="note-"+season.Id;
            state.History.Add(new(){SeasonId=season.Id,EpisodeId=ep.Id,FileId=f.Id,Position=position,Seconds=position});
            state.Captures.Add(new(){SeasonId=season.Id,EpisodeId=ep.Id,FileId=f.Id,Position=position,Favorite=true,
                Path="shots/"+label+".png"});
            cuts.Add(new(label,season.Id,ep.Id,f.Id,state.History[^1].Id,f.Fingerprint,number,position,name));
        }
        Protect("A",Main(),13,shared,41);
        Protect("anchor",Main(),14,anchor,22);
        Protect("neighbor",Other(),7,neighbor,73);
        Save();
        string current="A";
        string? pending=null,reviewId=null;
        void Verify()
        {
            var eps=state.Seasons.SelectMany(s=>s.Episodes).ToArray();
            var active=eps.SelectMany(e=>e.Files).ToArray();
            var versions=eps.SelectMany(Watch.AllVersions).ToArray();
            Equal("season numbering",true,Main().Number==1&&Other().Number==2);
            Equal("owners",cuts.Count+(pending!=null?1:0),versions.Length);
            Equal("distinct IDs",versions.Length,versions.Select(f=>f.Id).Distinct().Count());
            Equal("unique active paths",active.Length,active.Select(f=>f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Equal("ignored path",current==""&&pending==null,state.IgnoredPaths.Contains(PathOf(shared)));
            Equal("history",cuts.Count,state.History.Count);
            Equal("captures",cuts.Count,state.Captures.Count);
            foreach(var c in cuts){
                var s=state.Seasons.Single(x=>x.Id==c.SeasonId);
                var ep=s.Episodes.Single(x=>x.Id==c.EpisodeId);
                bool attached=c.Name!=shared||current==c.Label;
                var f=Watch.AllVersions(ep).Single(x=>x.Id==c.FileId);
                Equal(c.Label+" number",c.Number,ep.Number);
                Equal(c.Label+" position",c.Position,f.Position);
                Equal(c.Label+" binding",true,ep.Kind=="正片"&&f.Path==PathOf(c.Name)&&f.Fingerprint==c.Fingerprint&&!f.Pending);
                Equal(c.Label+" active",attached,ep.Files.Contains(f));
                if(attached)Equal(c.Label+" available",true,f.Problem=="");
                Equal(c.Label+" preferred",true,attached?ep.PreferredFileId==f.Id:
                    ep.PreferredFileId==""&&ep.DetachedVersions!.Single(v=>v.File==f).Preferred);
                Equal(c.Label+" watched",c.Label=="A",ep.Watched);
                Equal(c.Label+" notes",true,s.Favorite&&s.Manual&&s.Status=="看完"&&s.Rating==8&&s.Review=="note-"+s.Id);
                Equal(c.Label+" history owner",1,state.History.Count(h=>h.Id==c.HistoryId&&h.SeasonId==s.Id&&h.EpisodeId==ep.Id&&
                    h.FileId==f.Id&&h.Position==c.Position&&h.Seconds==c.Position));
                Equal(c.Label+" shot owner",1,state.Captures.Count(h=>h.SeasonId==s.Id&&h.EpisodeId==ep.Id&&
                    h.FileId==f.Id&&h.Position==c.Position&&h.Favorite&&h.Path=="shots/"+c.Label+".png"));
            }
            Equal("temporary owners",pending==null?0:1,state.Seasons.Count(LibraryScanner.IsFolderReview));
            if(pending!=null){
                var review=state.Seasons.Single(LibraryScanner.IsFolderReview);
                Equal("B pending",true,review.Id==reviewId&&Slot(review,1).Files.Single().Id==pending&&
                    Active().Id==pending&&Active().Pending&&Active().Position==0);
            }else if(current!=""&&cuts.Any(c=>c.Label=="B"))
                Equal("confirmed path",true,Active().ConfirmedReplacementPath==PathOf(shared));
        }
        void Reopen(){Verify();Restart();Verify();}
        async Task Repeat(){
            await Import(root);Verify();
            await Import(root);Reopen();
        }
        void Rollback(Action<Action> command){
            var before=JsonSerializer.Serialize(state);
            bool aborted=false;
            try{command(()=>throw new IOException());}
            catch(IOException){aborted=true;}
            catch(Exception error){throw new Mismatch("save failure expected=IOException actual="+error.GetType().Name);}
            Equal("save attempted",true,aborted);
            Equal("rollback",true,before==JsonSerializer.Serialize(state));
            Reopen();
            Equal("durable rollback",true,before==JsonSerializer.Serialize(state));
        }
        Reopen();
        if(route==Route.ExplicitOther){
            trace.Add("new explicit #3");
            const string fresh="Cloud S01E03.mkv";
            File.WriteAllText(PathOf(fresh),"unrelated fresh cut");
            await Import(PathOf(fresh),Other());
            Equal("fresh number without foreign offset",3d,Other().Episodes.Single(e=>e.Files.Any(f=>f.Path==PathOf(fresh))).Number);
            Protect("fresh",Other(),3,fresh,9);
            Save();Reopen();
        }
        trace.Add("detach A");
        Edit().Detach(Active());current="";Reopen();
        File.WriteAllText(PathOf(shared),second);
        state.FolderRules.Add(new(Path.Combine(root,"."),Other().Id,6));
        if(reverse)state.FolderRules.Reverse();
        Save();
        await Repeat();
        trace.Add("explicit B, conflict");
        await Import(PathOf(shared));
        pending=Active().Id;
        reviewId=state.Seasons.Single(LibraryScanner.IsFolderReview).Id;
        Equal("different cut",true,Active().Fingerprint!=cuts[0].Fingerprint);
        Reopen();
        void Rebind(){
            Edit().Unbind(root);
            Equal("rules forgotten",0,state.FolderRules.Count);
            Reopen();
            Edit().Reassign(Plan(Main(),Slot(Main(),14),Main(),14));
            Equal("offset",12d,state.FolderRules.Single().Offset);
            Reopen();
        }
        if(route==Route.ExplicitOther){trace.Add("rebind +12");Rebind();}
        trace.Add("confirm B, fail/retry");
        int number=route==Route.Manual?4:1;
        var scan=await LibraryScanner.ScanAsync(state,[PathOf(shared)]);
        void Confirm(Action save){
            if(route==Route.Manual){
                var temp=state.Seasons.Single(LibraryScanner.IsFolderReview);
                new MediaEdits(state,save).Reassign(Plan(temp,temp.Episodes.Single(),Other(),number));
            }else LibraryImport.Apply(state,scan,[PathOf(shared)],Other(),save);
        }
        Rollback(Confirm);
        Confirm(Save);
        Equal("B original or manual number",number,Other().Episodes.Single(e=>e.Files.Contains(Active())).Number);
        Equal("rules after confirmation",route==Route.ExplicitConflict?2:1,state.FolderRules.Count);
        if(route==Route.Manual)Equal("manual rule",true,state.FolderRules.Single()==new FolderBinding(root,Other().Id,3){FileSeason=new("Cloud",1)});
        Equal("B identity",true,Active().Id==pending&&!Active().Pending);
        Protect("B",Other(),number,shared,18);
        current="B";pending=null;Save();Reopen();
        trace.Add("forget/rebind + twin");
        Rebind();
        var twin=Path.Combine("twin","Twin S03E05.mkv");
        Directory.CreateDirectory(Path.GetDirectoryName(PathOf(twin))!);
        File.Copy(PathOf(shared),PathOf(twin));
        await Import(PathOf(twin));
        Protect("twin",state.Seasons.Single(s=>s.Series=="Twin"),5,twin,8);
        Equal("same fingerprint distinct cut",true,cuts[^1].Fingerprint==cuts[^2].Fingerprint);
        Save();await Repeat();
        foreach(var dest in new[]{mirror,original}){
            trace.Add(dest==mirror?"move forward":"move back");
            foreach(var name in cuts.Select(c=>c.Name).Distinct()){
                var path=Path.Combine(dest,name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.Copy(PathOf(name),path,true);
            }
            Rollback(save=>new MediaEdits(state,save).MoveRoot(root,dest));
            Edit().MoveRoot(root,dest);root=dest;
            Equal("remapped rule",true,state.FolderRules.Single().Folder==root);
            await Repeat();
            trace.Add("detach B, reattach A/B");
            foreach(var (version,bytes) in new[]{("A",first),("B",second)}){
                Edit().Detach(Active());current="";Reopen();
                File.WriteAllText(PathOf(shared),bytes);
                await Repeat();
                await Import(PathOf(shared));current=version;Reopen();
                Equal(version+" playable",true,await LibraryScanner.CanResumeAsync(Active()));
            }
            await Repeat();
        }
    }
}
