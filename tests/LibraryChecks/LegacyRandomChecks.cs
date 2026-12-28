using AnimeDesk;
using System.Text.Json;

// A legacy size or timestamp cannot establish the identity of a cut. The
// old manual episode number, watched flag and preferred version stay together.
internal static class LegacyRandomChecks
{
    sealed class Difference(string reason):Exception(reason);
    static void Require(bool ok,string field)
    {
        if(!ok)throw new Difference(field+" expected=true actual=false");
    }

    internal static async Task Run(string tmp,Action<bool,string> check,int seed,int rounds)
    {
        int total=0,passed=0,steps=0;
        for(int i=0;i<rounds;i++)
        foreach(bool direct in new[]{false,true}){
            int replay=unchecked(seed+i);
            string id=$"legacy-{++total}-{(direct?"link":"review")}";
            var trace=new List<string>();
            try{
                await Sequence(Path.Combine(tmp,id),replay,direct,trace);
                passed++;check(true,id);
            }catch(Exception ex){
                var why=ex is Difference?ex.Message:"expected=success actual="+ex.GetType().Name;
                check(false,$"{id} replay --seed {replay} --rounds 1 | {string.Join(" > ",trace)} | {why}");
            }
            steps+=trace.Count;
        }
        Console.WriteLine($"Legacy random seed={seed} rounds={rounds} sequences={passed}/{total} steps={steps}");
    }

    static async Task Sequence(string home,int seed,bool direct,List<string> trace)
    {
        var rng=new Random(seed);
        string root=Directory.CreateDirectory(Path.Combine(home,"source")).FullName;
        string path=Path.Combine(root,"Hill S01E04.mkv"),alias=@"\\?\"+path;
        string db=Path.Combine(home,"store");
        File.WriteAllText(path,"new cut");
        long size=new FileInfo(path).Length;
        var length=((uint)seed%3) switch{0=>0,1=>size,_=>size+23};
        trace.Add(length==0?"seed-unknown":length==size?"seed-equal":"seed-different");
        var old=new MediaFile{Path=direct?alias:path,Size=length,ModifiedTicks=File.GetLastWriteTimeUtc(path).Ticks};
        var ep=new Episode{Number=14,Files=[old],PreferredFileId=old.Id,Watched=true};
        var first=new Season{Name="Hill",Series="Hill",Episodes=[ep],Manual=true,Favorite=true,Status="看完"};
        var second=new Season{Name="Hill",Series="Hill",Number=2};
        var state=new LibraryState{Roots=[root],Seasons=[first,second]};
        var history=new WatchSession();
        Watch.Update(state,first,ep,old,history,0,84,180,84);
        state.Captures.Add(new(){SeasonId=first.Id,EpisodeId=ep.Id,FileId=old.Id,Path="first.png",Position=84,Favorite=true});
        void Save(){using var store=new Store(db);store.Save(state);}
        void Reopen(){using var store=new Store(db);state=store.Load();}
        Save();Reopen();
        Season Target()=>state.Seasons.Single(s=>s.Id==second.Id);
        MediaFile Fresh()=>state.Seasons.SelectMany(s=>s.Episodes).SelectMany(e=>e.Files).Single();
        int number=direct?4:rng.Next(6,11);
        string? freshId=null,signature=null;
        bool confirmed=false;
        void Verify()
        {
            var owner=state.Seasons.Single(s=>s.Id==first.Id);
            var slot=owner.Episodes.Single(e=>e.Id==ep.Id);
            var prior=Watch.AllVersions(slot).Single(f=>f.Id==old.Id);
            Require(prior.Fingerprint=="","old signature stays empty");
            Require(prior.Size==length&&prior.Position==84&&
                prior.Played.SequenceEqual([new Coverage(0,84)]),"old identity and progress");
            Require(slot.Number==14&&slot.Watched&&owner.Manual&&owner.Favorite&&owner.Status=="看完","old episode");
            Require(state.History.Single(h=>h.Id==history.Id) is {Position:84,Seconds:84} h&&h.FileId==old.Id&&
                h.EpisodeId==ep.Id&&h.SeasonId==first.Id,"old history");
            Require(state.Captures.Single() is {Position:84,Favorite:true,Path:"first.png"} shot&&
                shot.SeasonId==first.Id&&shot.EpisodeId==ep.Id&&shot.FileId==old.Id,"old screenshot");
            Require(state.Seasons.Count==2&&state.Seasons.Sum(s=>s.Episodes.Count)==2&&
                state.Seasons.SelectMany(s=>s.Episodes).SelectMany(Watch.AllVersions).Count()==2,"no duplicate rows");
            Require(slot.PreferredFileId==""&&slot.DetachedVersions?.Single() is {Preferred:true} parked&&
                parked.File==prior&&prior.Path==""&&prior.Overwritten is {Fingerprint:""} proof&&
                (proof.Path==path||proof.Path==alias),"archived default");
            var file=Fresh();
            freshId??=file.Id;signature??=file.Fingerprint;
            Require(file.Id!=old.Id&&file.Id==freshId&&file.Fingerprint==signature&&signature!=""&&
                file.Size==size&&file.Pending!=confirmed&&file.Position==(confirmed?11:0),"new cut independent");
            if(confirmed){
                var target=Target().Episodes.Single();
                Require(target.Number==number&&!target.Watched&&target.Files.Single()==file&&
                    state.History.Count==2&&state.History.Any(x=>x.FileId==file.Id&&x.SeasonId==second.Id&&
                    x.EpisodeId==target.Id&&x.Position==11&&x.Seconds==11),"new ownership");
            }else Require(state.History.Count==1&&Target().Episodes.Count==0,"no premature link");
        }

        async Task Confirm(bool retry)
        {
            string before=JsonSerializer.Serialize(state);
            if(direct||retry){
                string[] paths=retry?[alias,path]:rng.Next(2)==0?[path]:[alias];
                var session=new ImportSession(state,Save);
                trace.Add(retry?"retry-preview":"preview/cancel");
                await session.PreviewLink(paths,Target());
                var preview=await session.PreviewLink(paths,Target());
                Require(before==JsonSerializer.Serialize(state),"preview isolation");
                var row=preview.Files.Single();
                if(row.Number!=number)throw new Difference($"fresh number expected={number} actual={row.Number}");
                trace.Add("link");
                await session.Run(paths,false,Target(),false,preview);
                if(retry)return;
            }else{
                var file=Fresh();
                var source=state.Seasons.Single(s=>s.Episodes.Any(e=>e.Files.Contains(file)));
                var slot=source.Episodes.Single(e=>e.Files.Contains(file));
                var plan=new CorrectionPlan(state,new(source,slot,file,"Hill",2,"正片",number,false,false));
                Require(before==JsonSerializer.Serialize(state)&&plan.Moves.Single().Number==number,"manual preview");
                trace.Add("correct-"+number);
                new MediaEdits(state,Save).Reassign(plan);
            }
            var live=Fresh();
            Require(live.Id!=old.Id&&live.Position==0&&live.Played.Count==0&&await LibraryScanner.CanResumeAsync(live),"usable new cut");
            Watch.Update(state,Target(),Target().Episodes.Single(),live,new(),0,11,180,11);
            Save();confirmed=true;
        }

        string[] ops=["plain","extended","auto","rescan","reopen","auto","rescan","reopen"];
        rng.Shuffle(ops);
        var plan=ops.ToList();
        int index=direct?0:rng.Next(3,7);
        plan.Insert(index,"confirm");
        plan.Insert(rng.Next(index+1,plan.Count+1),"retry");
        plan.Add("reopen");
        foreach(string op in plan){
            if(op is "confirm" or "retry")await Confirm(op=="retry");
            else{
                trace.Add(op);
                if(op=="reopen")Reopen();
                else{
                    var paths=op switch{"plain"=>new[]{path},"extended"=>[alias],"auto"=>[root],_=>[]};
                    await new ImportSession(state,Save).Run(paths,op=="auto",null,op=="rescan");
                }
            }
            if(freshId!=null||op!="reopen")Verify();
        }
        Require(await LibraryScanner.CanResumeAsync(Fresh()),"reopened cut resumes");
    }
}
