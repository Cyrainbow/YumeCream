using AnimeDesk;
using System.IO;

static class SequelMatchChecks
{
    static Season Local(string text)=>new(){
        Series=text,Name=text,Manual=true,Status="看完",Rating=9,Favorite=true,
        Episodes=[..Enumerable.Range(1,24).Select(i=>new Episode{Number=i,Files=[new(){Position=i}]}),
            new(){Kind="NCED",Number=99},new(){Number=111,Files=[new(){Pending=true}]}]};

    // Neither the search results nor the detail payload contains the sequel's
    // transliteration. The unrelated third season and OVA must stay out.
    sealed class Fixture
    {
        internal readonly Season First=Local("Hoshi no Michi"),Next=Local("Hoshi no Michi R");
        internal readonly BangumiSnapshot Base=new(){Id=101,Name="星之路",Original="星の道",Aliases=["Hoshi no Michi"],
            Date="2010-03-01",Platform="TV",Total=24,Related=[new(202,"星之路R","续集",true),new(505,"星之路 OVA","番外篇",true)]};
        internal readonly BangumiSnapshot Detail=new(){Id=202,Name="星之路R",Original="星の道R",Date="2013-04-10",Platform="TV",
            Total=24,Related=[new(101,"星之路","前传",true),new(303,"星之路Z","续集",true),new(505,"星之路 OVA","番外篇",true)]};
        internal readonly LibraryState State;
        internal readonly List<string> Terms=[];
        internal readonly List<int> Loads=[];
        internal List<BangumiSnapshot> Results;
        internal Action? OnLoad;
        internal bool FailSave;
        internal int Writes;
        internal Fixture(bool bound=true){
            State=new(){Seasons=[Next,First]};
            if(bound){First.BangumiId=Base.Id;First.Metadata=Base;}
            Results=[Base,new(){Id=303,Name="星之路Z",Aliases=["Hoshi no Michi Z"]},new(){Id=505,Name="星之路 OVA",Platform="OVA"}];
        }
        internal Task<List<BangumiSnapshot>> Search(string term,CancellationToken ct){
            Terms.Add(term);return Task.FromResult(Results.ToList());
        }
        internal Task<BangumiSnapshot> Load(int id,CancellationToken ct,bool force){
            Loads.Add(id);OnLoad?.Invoke();
            return Task.FromResult(id==101?Base:Detail);
        }
        internal MetadataBatchRunner Runner(string root)=>new(State,new(State,root),
            new(State,root,()=>{if(FailSave)throw new IOException();Writes++;}),Search,Load,_=>{});
        internal MetadataLookup Lookup()=>new(State,Search,Load);
    }

    internal static async Task Run(string root,Action<bool,string> check)
    {
        var f=new Fixture();
        f.Next.NeedsMatch=true;
        check(BgmMerge.Exact(f.Next,f.Results)==0&&BgmMerge.Exact(f.Next,[f.Detail])==0,
            "missing transliteration fails both traditional exact checks");
        await f.Runner(root).RunAsync([f.Next],false,false,false,default);
        check(f.Next.BangumiId==202&&f.Next.Name=="星之路R"&&!f.Next.NeedsMatch&&f.Next.Manual&&
            f.Next.Status=="看完"&&f.Next.Rating==9&&f.Next.Favorite&&f.Next.Episodes[0].Files[0].Position==1&&
            f.Next.Number==1&&f.Next.Series=="Hoshi no Michi R"&&f.Next.SeasonDecision==null&&
            f.First.BangumiId==101&&f.Loads.SequenceEqual([202])&&f.Writes==1,
            "reciprocal links resolve missing search result and missing alias without regrouping");
        foreach(bool reverse in new[]{false,true}){
            f=new(false);
            if(reverse)f.State.Seasons.Reverse();
            await f.Runner(root).RunAsync(f.State.Seasons,false,false,false,default);
            check(f.First.BangumiId==101&&f.Next.BangumiId==202&&f.Loads.SequenceEqual([101,202])&&
                f.Terms.SequenceEqual(["Hoshi no Michi","Hoshi no Michi R"]),"base and sequel, reverse="+reverse);
        }
        await Chain(root,check);
        f=new();
        f.State.Prefs.ImportMetadata=true;
        f.Next.Locked.Add(nameof(Season.Name));
        f.Next.Name="自定标题";
        await f.Runner(root).RunAsync([f.Next],false,true,true,default);
        check(f.Next.Name=="自定标题"&&f.Next.BangumiId==202&&f.Next.Metadata.Name==f.Detail.Name,
            "opted-in import keeps the local title lock");
        f=new();
        f.Next.Series=f.Next.Name="Hoshi no Michi Ⅱ";
        f.Base.Related=[new(202,"星之路II","续集",true)];
        f.Detail.Name="星之路Ⅱ";f.Detail.Original="星の道 II";
        await f.Runner(root).RunAsync([f.Next],false,false,false,default);
        check(f.Next.BangumiId==202&&f.Next.Number==1,"roman suffix crosses scripts without assigning a season number");
        await Reject(root,check);
        await Queries(root,check);
        await Changes(root,check);
    }

    static async Task Chain(string root,Action<bool,string> check)
    {
        var f=new Fixture(false);
        var last=Local("Hoshi no Michi Z");
        f.State.Seasons.Insert(0,last);
        f.Results=[f.Base];
        var detail=new BangumiSnapshot{Id=303,Name="星之路Z",Original="星の道Z",Date="2020-01-01",
            Platform="TV",Total=24,Related=[new(202,"星之路R","前传",true)]};
        var order=new List<int>();
        var runner=new MetadataBatchRunner(f.State,new(f.State,root),new(f.State,root,()=>{}),
            f.Search,(id,_,_)=>{
                order.Add(id);
                return Task.FromResult(id switch{101=>f.Base,202=>f.Detail,303=>detail,_=>throw new Exception("unrequested ID")});
            },_=>{});
        await runner.RunAsync(f.State.Seasons,false,false,false,default);
        check(order.SequenceEqual([101,202,303])&&f.Terms.Count==3&&last.BangumiId==303&&f.Next.BangumiId==202&&
            f.State.Seasons.All(s=>s.Number==1&&s.SeasonDecision==null),
            "three local releases in reverse order use a single lookup each with no graph traversal");
    }

    static async Task Reject(string root,Action<bool,string> check)
    {
        async Task Case(string label,Action<Fixture> change){
            var f=new Fixture();
            change(f);
            await f.Runner(root).RunAsync([f.Next],false,false,false,default);
            check(f.Next.BangumiId==0&&f.Next.NeedsMatch&&f.Next.Number==1&&f.Next.Episodes[0].Files[0].Position==1&&
                f.Loads.Count<=1,"pending "+label);
        }
        await Case("absent predecessor",f=>f.State.Seasons.Remove(f.First));
        await Case("multiple sequel IDs",f=>f.Base.Related.Add(new(303,"星之路Z","续集",true)));
        await Case("duplicate predecessor ID",f=>f.State.Seasons.Add(new(){BangumiId=101}));
        await Case("already owned ID",f=>f.State.Seasons.Add(new(){BangumiId=202}));
        await Case("non-animation",f=>f.Base.Related=[new(202,"星之路R","续集",false)]);
        await Case("side story",f=>f.Base.Related=[new(202,"星之路R","番外篇",true)]);
        await Case("no prequel",f=>f.Detail.Related=[]);
        await Case("unrelated prequel",f=>f.Detail.Related=[new(303,"Other","前传",true)]);
        await Case("ambiguous prequel",f=>f.Detail.Related.Add(new(303,"Other","前传",true)));
        await Case("reversed edge",f=>f.Detail.Related.Add(new(101,"星之路","续集",true)));
        await Case("OVA platform",f=>f.Detail.Platform="OVA");
        await Case("recap",f=>f.Detail.Original+=" 総集編");
        await Case("wrong release",f=>{f.Detail.Name="星之路Z";f.Detail.Original="星の道Z";});
        await Case("conflicting original",f=>f.Detail.Original="星の道Z");
        await Case("wrong year",f=>f.Next.Year=2014);
        await Case("prior date",f=>f.Detail.Date="2009-01-01");
        await Case("too few episodes",f=>f.Detail.Total=12);
        await Case("explicit total",f=>f.Next.Total=26);
        await Case("explicit separation",f=>f.Next.SeasonDecision=new(f.First.Id,f.Next.Series,1,false));
        await Case("locked release",f=>f.Next.Locked.Add(nameof(Season.Series)));
        await Case("same title across two local releases",f=>f.State.Seasons.Add(Local(f.Next.Series)));
        await Case("competing exact ID",f=>f.Results.Add(new(){Id=404,Name=f.Next.Series}));
        await Case("duplicate exact results",f=>f.Results.AddRange([new(){Id=202,Name=f.Next.Series},new(){Id=404,Name=f.Next.Series}]));
        await Case("false exact OVA",f=>{
            f.State.Seasons.Remove(f.First);
            f.Results=[new(){Id=202,Name=f.Next.Series,Platform="OVA"}];
            f.Detail.Aliases=[f.Next.Series];f.Detail.Platform="OVA";
        });
        await Case("other release uses same alias",f=>{
            f.State.Seasons.Remove(f.First);
            f.Detail.Name="星之路Z";f.Detail.Original="星の道Z";f.Detail.Aliases=[f.Next.Series];
            f.Results=[f.Detail];
        });
        await Case("corrected identity must not revert to prior label",f=>{
            f.State.Seasons.Remove(f.First);
            f.Next.ImportSource=new(f.Next.Series,1);
            f.Next.Series="New Work R";f.Detail.Aliases=[f.Next.Name];
            f.Results=[f.Detail];
        });
    }

    static async Task Queries(string root,Action<bool,string> check)
    {
        var f=new Fixture();
        var manual=f.Lookup();
        var different=await manual.ManualAsync(f.Next,"Different work",default);
        check(different.Selected==null&&!different.Items.Contains(f.Detail)&&f.Loads.Count==0&&f.Terms.SequenceEqual(["Different work"]),
            "editing the query disables suggestions for the old release");
        var suggested=await manual.ManualAsync(f.Next,f.Next.Series,default);
        check(suggested.Selected?.Id==202&&suggested.Items[0]==f.Detail&&f.Next.BangumiId==0&&f.Writes==0,
            "manual candidate validates missing sequel and waits for confirmation");
        var byId=await manual.ManualAsync(f.Next,"#202",default);
        check(byId.Items.Single().Id==202&&f.Terms.Count==2&&f.Writes==0,"direct ID lookup skips keyword search and never commits");
        foreach(var unsafeText in new[]{@"D:\personal","sample.mkv","person@example.invalid","file:///private","album.zip",
            "private.xlsx","movie.mkv (copy)","音轨.mka","notes.json","draft.pdf","歌词.lrc"}){
            try{await manual.ManualAsync(f.Next,unsafeText,default);throw new Exception("unsafe term accepted");}
            catch(ArgumentException){}
        }
        check(f.Terms.Count==2,"manual path, file, address and URL never sent");

        f=new();
        f.Results=[new(){Id=202,Name="星之路R",Platform="TV"}];
        f.Detail.Related=[];
        var uncertain=await f.Lookup().ManualAsync(f.Next,f.Next.Series,default);
        check(uncertain.Selected==null&&uncertain.Items.Count==1&&f.Loads.SequenceEqual([202])&&f.Writes==0,
            "a search hit without a reverse link stays available without a recommendation");
        f.Results[0].Platform="OVA";
        var extra=await f.Lookup().ManualAsync(f.Next,f.Next.Series,default);
        check(extra.Selected==null&&f.Loads.Count==1,"a conflicting OVA summary cannot be promoted by a link");

        f=new();
        f.State.Seasons.Remove(f.First);
        f.Next.Aliases=[@"D:\folder","clip.mkv","me@example.invalid","HOSHI NO MICHI R","星之路R","星の道R"];
        var lookup=new MetadataLookup(f.State,(term,ct)=>{
            f.Terms.Add(term);
            return Task.FromResult<List<BangumiSnapshot>>(term=="星之路R"?[f.Detail]:[]);
        },f.Load);
        var match=await lookup.ResolveAsync(f.Next,default,()=>{});
        check(match.Selected?.Id==202&&lookup.Verify(f.Next,match,f.Detail)&&f.Terms.SequenceEqual([f.Next.Series,"星之路R"]),
            "one safe localized fallback after normalized duplicate and unsafe aliases");
        f.Terms.Clear();
        f.Next.Locked.Add(nameof(Season.Aliases));
        await lookup.ResolveAsync(f.Next,default,()=>{});
        check(f.Terms.SequenceEqual([f.Next.Series]),"locked personal aliases never become network fallbacks");
        f.Next.Locked.Clear();
        f.Next.Aliases=["星之路R"];
        f.Next.Aliases.Clear();
        check(!lookup.Verify(f.Next,match,f.Detail),"removing an alias invalidates an in-flight match");

        f=new();
        var many=Enumerable.Range(10,14).Select(n=>new Season{Series="Series "+n,Aliases=["匿名片名"+n]}).ToList();
        f.State.Seasons=many;
        f.Results=[];
        await f.Runner(root).RunAsync(many,false,false,false,default);
        check(f.Terms.Count==many.Count+8&&many.All(s=>s.NeedsMatch)&&f.Loads.Count==0,
            "one alternate per release, at most eight extra queries per batch");
    }

    static async Task Changes(string root,Action<bool,string> check)
    {
        var f=new Fixture();
        f.OnLoad=()=>f.Base.Related.Clear();
        await f.Runner(root).RunAsync([f.Next],false,false,false,default);
        check(f.Next.BangumiId==0&&f.Next.NeedsMatch,"prequel removed while waiting for detail");
        f=new();
        var runner=f.Runner(root);
        var other=new Season{Series="Another Z"};
        f.State.Seasons.Add(other);
        runner.BackupBeforeChanges=(_,_)=>{f.First.BangumiId=888;return Task.CompletedTask;};
        await runner.RunAsync([f.Next,other],false,false,false,default);
        check(f.Next.BangumiId==0&&f.Loads.SequenceEqual([202]),"backup-time rebind cannot transfer the original proof");
        f=new();
        using var stop=new CancellationTokenSource();
        f.OnLoad=stop.Cancel;
        try{await f.Runner(root).RunAsync([f.Next],false,false,false,stop.Token);throw new Exception("cancel ignored");}
        catch(OperationCanceledException){check(f.Writes==0&&!f.Next.NeedsMatch&&f.Next.BangumiId==0,"cancel before matching commit");}
        f=new();
        f.Next.NeedsMatch=true;
        f.FailSave=true;
        try{await f.Runner(root).RunAsync([f.Next],false,false,false,default);throw new Exception("failure ignored");}
        catch(IOException){check(f.Next.NeedsMatch&&f.Next.Name==f.Next.Series&&f.Next.BangumiId==0&&f.Next.Metadata.Id==0&&
            f.Next.Episodes[0].Files[0].Position==1,"failed sequel commit restores metadata and leaves progress intact");}
        f.FailSave=false;
        await f.Runner(root).RunAsync([f.Next],false,false,false,default);
        check(f.Next.BangumiId==202&&f.Writes==1,"explicit retry commits exactly once");
    }
}
