using System.IO;
using System.Text.Json;
using AnimeDesk;

static class SeasonLinkChecks
{
    public static void Run(string root,Action<bool,string> check)
    {
        static Season Local(string title)=>new(){Name=title,Series=title,Favorite=true,
            Episodes=[new(){Number=1,Files=[new(){Position=36}]}]};
        static void Bind(Season season,int id,string title,int year,params BgmLink[] links){
            season.BangumiId=id;
            season.Metadata=new(){Id=id,Platform="TV",Name=title,Original=title,Date=year+"-04-01",Related=[..links]};
        }
        static BgmLink After(int id,string name="后作")=>new(id,name,"续集",true);
        static BgmLink Before(int id)=>new(id,"前作","前传",true);
        static LibraryState Library(params Season[] series)=>new(){Seasons=[..series]};
        static void Save(){}
        var a=Local("青空列车");
        var b=Local("青空列车R");
        var c=Local("青空列车Z");
        var state=Library(a,b,c);
        var review=new Season{Name=b.Name,Series=b.Series,FolderReviewSource=new("Unknown",1),Favorite=true};
        check(SeasonLinks.Find(Library(a,review)).Count==0&&SeasonLinks.Find(Library(a,b,review)).Single().Next==b&&
            !SeasonLinks.Occupied(Library(a,review),a,b.Series,1),"empty review neither suggests a sequel nor masks the real title");
        var reviews=Library(review);
        reviews.Prefs.AutoMetadata=true;
        var planner=new MetadataBatchPlanner(reviews,root);
        check(!BgmMerge.BatchEligible(review)&&BgmMerge.BatchQuery(review)==""&&planner.Scheduled(DateTime.UtcNow).Count==0&&
            !SeasonLinks.AllowsAutomatic(reviews,review,new(){Id=100}),"empty renamed review never becomes a metadata search");
        bool blocked=false;
        try{BgmMerge.Apply(review,new(){Id=100,Name="Other"},root,true);}
        catch(InvalidOperationException){blocked=true;}
        check(blocked&&review.BangumiId==0&&review.Name==b.Name&&review.IsReviewOwner,"direct merge cannot convert a review");
        review.BangumiId=100;
        check(!BgmMerge.BatchEligible(review)&&planner.BeginBatch([review]).Count==0,
            "a review with a stale remote ID cannot reenter a refresh batch");
        var writer=new MetadataWriter(reviews,root,Save);
        var genuine=writer.AddWish(new(){Id=100,Name=b.Name});
        check(genuine is {BangumiId:100,IsReviewOwner:false}&&review.IsReviewOwner&&
            reviews.Seasons.Count==2&&writer.AddWish(new(){Id=100,Name=b.Name})==null,
            "a stale review ID cannot block adding a real wish, but a genuine duplicate still does");
        var saved=JsonSerializer.Serialize(state);
        var offline=SeasonLinks.Find(state);
        check(offline.Count==2 && offline.All(x=>!x.FromBangumi && x.ProposedNumber==null)
            && JsonSerializer.Serialize(state)==saved,"unranked letters are not an ordering or an implicit write");
        check(SeasonLinks.Find(Library(a,Local("青空列车 Ⅲ"))).Single().ProposedNumber==3 &&
            SeasonLinks.Find(Library(a,Local("青空列车 Third Season"))).Single().ProposedNumber==3 &&
            SeasonLinks.Find(Library(a,Local("青空列车 続"))).Single().Next.Name.EndsWith("続"),
            "roman numerals, spelled-out seasons and sequel markers");
        check(!SeasonLinks.Find(Library(a,Local("青空列车 Movie"),Local("青空列车 OVA"),Local("青空列车外传R"),
            Local("青空列车 Part 2"),Local("青空列车的日常"))).Any(),"titles with extra words, films and parts are not seasons");
        b.Episodes[0].Files[0].Pending=true;
        check(SeasonLinks.Find(Library(a,b)).Count==0,"pending files alone do not establish a series");
        b.Episodes[0].Files[0].Pending=false;
        Bind(a,10,"青空列车",2017,After(20,"青空列车R"),new(40,"别篇","番外篇",true));
        check(SeasonLinks.LookupHint(state,b)?.Id==20 && SeasonLinks.LookupHint(state,c)==null,
            "manual ID lookup suggests only the matching title suffix");
        check(SeasonLinks.Find(Library(a,c)).Single().ProposedNumber==null,
            "disagreeing public sequel title does not propose the next slot");
        var wish=Local("青空列车R");
        wish.Episodes.Clear();
        var watchlist=Library(a,wish);
        check(SeasonLinks.Decide(watchlist,SeasonLinks.Find(watchlist).Single(),2,Save)=="" &&
            wish.ImportSource==new SeasonSource("青空列车R",1) && SeasonLinks.LookupHint(watchlist,wish)?.Id==20,
            "an explicitly grouped wishlist remembers the key before any video arrives");
        Bind(b,20,"青空列车R",2019,Before(10),After(30,"青空列车Z"));
        Bind(c,30,"青空列车Z",2022,Before(20));
        check(SeasonLinks.Find(Library(a,c)).Count==0,"a missing middle season cannot be skipped by title similarity");
        check(SeasonLinks.Find(Library(b,c)).Single().ProposedNumber==null,"do not assign season two from a middle season alone");
        var first=SeasonLinks.Find(state).Single();
        check(first.Next==b && first.Previous==a && first.FromBangumi && first.ProposedNumber==2,"resolve a linked TV chain from its root");
        b.Name="新名字";
        check(SeasonLinks.Decide(state,first,2,Save)!="" && b.Number==1,"reject a stale confirmation");
        b.Name=b.Series;
        check(SeasonLinks.Decide(state,first,1,Save)!="" && SeasonLinks.Decide(state,first,100,Save)!="","reject invalid order");
        check(SeasonLinks.Decide(state,first,2,()=>throw new IOException())!="" && b.ImportSource==null && b.SeasonDecision==null &&
            b.Series=="青空列车R" && b.Number==1,"rollback failed persistence including source identity");
        var episode=b.Episodes.Single();
        check(SeasonLinks.Decide(state,first,2,Save)=="" && b.Number==2 && b.Series==a.Series && b.Name=="青空列车R" &&
            b.ImportSource?.Series==b.Name && b.Favorite && b.Episodes.Single()==episode && episode.Files[0].Position==36,
            "group without moving files, progress, title or favorite");
        check(BgmMerge.Query(b)=="青空列车R" && BgmMerge.Exact(b,[a.Metadata])==0 && BgmMerge.Exact(b,[b.Metadata])==20,
            "grouped matching uses original release name and rejects the predecessor");
        check(SeasonLinks.AllowsAutomatic(state,b,b.Metadata) &&
            !SeasonLinks.AllowsAutomatic(state,b,new(){Id=21,Name=b.Name,Platform="TV",Related=[Before(10)]}) &&
            !SeasonLinks.AllowsAutomatic(state,b,new(){Id=20,Name=b.Name,Platform="TV",Related=[Before(50)]}) &&
            !SeasonLinks.AllowsAutomatic(state,b,new(){Id=20,Name=b.Name,Platform="剧场版",Related=[Before(10)]}),
            "a grouped batch rejects conflicting IDs, conflicting prequels and films");
        var unbound=Local("青空列车Z");
        var pending=Library(a,b,unbound);
        check(SeasonLinks.Find(pending).Single() is {ProposedNumber:3,FromBangumi:true} hint && hint.Previous==b &&
            SeasonLinks.LookupHint(pending,unbound)?.Id==30,"the last confirmed season can supply a third-season lookup by suffix");
        var original=Local("The Blue Train");
        Bind(original,10,"青空列车",2017,After(20,"青空列车R"));
        var translated=Local("青空列车R");
        check(SeasonLinks.LookupHint(Library(original,translated),translated)?.Id==20,
            "a matching translated title anchors a release after the source language changes");
        var third=SeasonLinks.Find(state).Single();
        check(third.Previous==b && third.Next==c && third.ProposedNumber==3 &&
            SeasonLinks.Decide(state,third,3,Save)=="" && c.Number==3 && c.Series==a.Series,"third linked season after confirmation");
        check(SeasonLinks.Undo(state,b,Save)!="" && SeasonLinks.Undo(state,c,Save)=="" &&
            SeasonLinks.Undo(state,b,Save)=="" && b.Number==1 && b.Series==b.Name,"undo in reverse dependency order");
        b.Metadata.Related.Add(Before(99));
        check(!SeasonLinks.Find(state).Any(x=>x.Next==b),"ambiguous incoming branches have no default parent");
        b.Metadata.Related.RemoveAt(2);
        a.Metadata.Related.Add(After(66));
        check(SeasonLinks.Find(state).Single().ProposedNumber==null,"multiple sequels do not prefill a number");
        a.Metadata.Related.RemoveAt(2);
        b.Metadata.Platform="剧场版";
        check(!SeasonLinks.Find(state).Any(),"films between TV seasons never bridge a gap");
        b.Metadata.Platform="TV";
        b.Metadata.Related.Clear();
        check(SeasonLinks.Find(Library(a,b)).Single().ProposedNumber==null,"one-sided prequel requires a hand-entered season");
        a.Metadata.Related=[new(20,b.Name,"相同世界观",true),new(20,b.Name,"续集",false)];
        check(SeasonLinks.Find(Library(a,b)).Count==0,"unrelated works and non-animation links block title fallback");
        var old=Local("Orbit Project Blue");var next=Local("Orbit Project Red");
        var other=Library(old,next);
        check(!SeasonLinks.Find(other).Any(),"shared franchise words alone are insufficient");
        Bind(old,100,old.Name,2020,After(200));
        Bind(next,200,next.Name,2021,Before(100));
        var uncertain=SeasonLinks.Find(other).Single();
        check(uncertain.FromBangumi && uncertain.ProposedNumber==null,"different titles need a manual number even with reciprocal links");
        check(SeasonLinks.Decide(other,uncertain,null,Save)=="" &&
            !SeasonLinks.Find(JsonSerializer.Deserialize<LibraryState>(JsonSerializer.Serialize(other))!).Any() &&
            next.Series==next.Name && next.Number==1,"keep separate survives serialization");
        check(SeasonLinks.Undo(other,next,Save)=="" && SeasonLinks.Find(other).Count==1,"reopen a dismissed suggestion");
        var taken=Local(old.Series);taken.Number=2;other.Seasons.Add(taken);
        check(SeasonLinks.Decide(other,SeasonLinks.Find(other).Single(),2,Save)!="" && next.Number==1,
            "existing season slots never get overwritten");
        check(SeasonLinks.Decide(other,SeasonLinks.Find(other).Single(),3,Save)=="" && next.Number==3,
            "explicit season choice may fill a later slot");
        BgmMerge.Apply(next,new(){Id=200,Name="赤色轨道"},root,false);
        check(next.Name=="赤色轨道" && next.Number==3 && next.Series==old.Series,"refresh updates the release title but keeps confirmed order");
    }
}
