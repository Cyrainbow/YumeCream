using AnimeDesk;
using System.Text.Json;

internal static class NumberOriginChecks
{
    static readonly string[] Cases=["direct","auto","auto-cn","auto-en","plain","target-rule","manual","legacy","renumber","marker-first"];
    internal static async Task Run(string tmp,Action<bool,string> check)
    {
        foreach(var id in Cases){
            try{await Exercise(Directory.CreateDirectory(Path.Combine(tmp,"origin-"+id)).FullName,id,check);}
            catch(Exception e){check(false,$"N-{id} scan/reopen/link expected=complete actual={e.GetType().Name}");}
        }
        Console.WriteLine($"Number origin checks exercised {Cases.Length} scan/link order and correction cases.");
    }

    static async Task Exercise(string dir,string id,Action<bool,string> check)
    {
        var db=Path.Combine(dir,"db");
        string Clip(string name,string bytes){
            var p=Path.Combine(dir,name+".mkv");File.WriteAllText(p,bytes);return p;
        }
        var a=Clip("Show S01E01","first");
        var b=Clip("Show S02E13","second");
        var state=new LibraryState();
        void Save(){using var write=new Store(db);write.Save(state);}
        void Reopen(){using var read=new Store(db);state=read.Load();}
        ImportSession Session()=>new(state,Save);
        Season Main(int n)=>state.Seasons.Single(s=>s.Number==n&&!s.IsReviewOwner);
        await Session().Run([dir],false,null,false);
        var one=Main(1);var two=Main(2);
        var original=one.Episodes.Single().Files.Single();
        var last=two.Episodes.Single();
        var watched=last.Files.Single();
        watched.Position=84;last.PreferredFileId=watched.Id;last.Watched=true;
        two.Manual=true;two.Status="看完";two.Favorite=true;
        state.History.Add(new(){SeasonId=two.Id,FileId=watched.Id,EpisodeId=last.Id,Seconds=84});
        state.Captures.Add(new(){SeasonId=two.Id,FileId=watched.Id,EpisodeId=last.Id,Path="shots/still.png"});
        new MediaEdits(state,Save).Reassign(one,original,[(original,13)],"Show",1,"正片",true,one);
        if(id is "renumber" or "marker-first")state.FolderRules=[new(dir,two.Id,5)];
        if(id=="plain")state.FolderRules.Clear();
        var path=Clip(id switch{
            "auto-cn"=>"Show 第二季 01","auto-en"=>"Show Season 2 E01",
            "target-rule" or "manual" or "plain" or "legacy" or "renumber"=>"Show - 01",
            "marker-first"=>"Show S01E02",_=>"Show S02E01"},"new");
        var legacy=new MediaFile{Path=path,Position=11};
        if(id=="legacy"){
            // The number source is unknown, but the saved release is verified.
            legacy.Fingerprint=(await LibraryScanner.ScanAsync(state,[path])).Entries[path].Fingerprint;
            one.Episodes.Add(new(){Number=7,Kind="OVA",Files=[legacy]});
        }
        Save();Reopen();
        (Season s,Episode ep,MediaFile f) Owner()=>(from s in state.Seasons from ep in s.Episodes
            from f in ep.Files where f.Path==path select (s,ep,f)).Single();
        if(id!="direct"){
            await Session().Run([dir],true,null,false);Reopen();
            var (s,ep,f)=Owner();
            if(id is "auto" or "auto-en" or "auto-cn" or "marker-first"){
                var expected=id=="marker-first"?1:2;
                var number=id=="marker-first"?2:1;
                check((f.Pending||s.Number==expected)&&ep.Number==number&&!ep.Watched&&ep.Files.Count==1,
                    $"N-{id} auto/reopen expected=unmerged S{expected}E{number} or pending actual=S{s.Number}E{ep.Number} pending={f.Pending} watched={ep.Watched} cuts={ep.Files.Count}");
            }
            if(id=="manual")new MediaEdits(state,Save).Reassign(s,f,[(f,4)],"Show",1,"OVA",false,Main(1));
            if(id=="target-rule")state.FolderRules=[new(dir,Main(2).Id,5)];
            if(id=="plain")state.FolderRules=[new(dir,Main(2).Id,-1)];
            if(id=="marker-first"||id=="renumber")state.FolderRules.Clear();
            Save();Reopen();
        }
        var dest=Main(id is "marker-first" or "renumber"?1:2);
        var numberExpected=id switch{"target-rule"=>6,"manual"=>4,"legacy"=>7,"marker-first"=>2,"plain"=>0,_=>1};
        var kindExpected=id is "manual" or "legacy"?"OVA":"正片";
        var before=JsonSerializer.Serialize(state);
        var approved=await Session().PreviewLink([path],dest);
        var row=approved.Files.Single();
        check(row.Legacy==(id=="legacy"),$"N-{id} legacy warning expected={id=="legacy"} actual={row.Legacy}");
        var preview=(row.Number,row.Kind,row.Merging,row.Watched,JsonSerializer.Serialize(state)==before);
        check(preview==(numberExpected,kindExpected,false,false,true),
            $"N-{id} preview/cancel expected=({numberExpected}, {kindExpected}, False, False, True) actual={preview}");
        var rule=state.FolderRules.SingleOrDefault();
        await Session().Run([path],false,dest,false,approved);
        Reopen();await Session().Run([dir],true,null,false);Reopen();
        var current=Owner();
        var result=(current.s.Id==dest.Id,current.ep.Number,current.ep.Kind,current.ep.Watched,current.f.Pending,current.ep.Files.Count);
        check(result==(true,numberExpected,kindExpected,false,false,1),
            $"N-{id} link/reopen/auto/reopen expected=(True, {numberExpected}, {kindExpected}, False, False, 1) actual={result}");
        var kept=Main(2).Episodes.Single(e=>e.Number==13);
        var untouched=(kept.Watched,kept.PreferredFileId==watched.Id,kept.Files.Single().Position,
            Main(2).Manual&&Main(2).Status=="看完"&&Main(2).Favorite,state.History.Single().EpisodeId==last.Id,
            state.Captures.Single().FileId==watched.Id,state.FolderRules.SingleOrDefault()==rule,
            Main(1).Episodes.Single(e=>e.Number==13).Files.Single().Id==original.Id);
        check(untouched==(true,true,84d,true,true,true,true,true),
            $"N-{id} resident watched/default/time/manual/history/shot/rule/first expected=preserved actual={untouched}");
    }
}
