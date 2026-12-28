using AnimeDesk;

static class BonusChecks
{
    internal static void Run(string tmp,Action<bool,string> assert)
    {
        const string show="Sora no Post Office";
        var package=Path.Combine(tmp,"光盘合集");
        Episode Clip(string tag,string folder="",string kind="正片")=>new(){
            Number=1,Kind=kind,Files=[new(){
                Path=Path.Combine(package,folder,$"[Group][{show}]{tag}[1080P][BDRip][HEVC-10bit][FLACx2].mkv"),
                Fingerprint="verified-"+tag
            }]
        };
        Season Card(string name,Episode episode)=>new(){Series=name,Name=name,Episodes=[episode]};
        LibraryState Pair()=>new(){Roots=[package],Seasons=[
            Card(show,Clip("[01]")),Card("Tokuten",Clip("[Tokuten][01]","特典映像"))
        ]};
        void Keep(string label,Action<LibraryState,Season,MediaFile> change){
            var state=Pair();var extra=state.Seasons[1];var file=extra.Episodes[0].Files[0];
            change(state,extra,file);
            var expectedFile=extra.Episodes[0].Files[0];
            assert(LibraryScanner.RepairLegacyExtras(state)==0&&state.Seasons.Contains(extra)&&extra.Episodes[0].Files[0]==expectedFile,label);
        }
        Keep("manual watch state",(_,s,_)=>s.Manual=true);
        Keep("favourite",(_,s,_)=>s.Favorite=true);
        Keep("locked field",(_,s,_)=>s.Locked.Add("Name"));
        Keep("matched bonus",(_,s,_)=>s.BangumiId=4);
        Keep("review",(_,s,_)=>s.Draft="retain");
        Keep("seek",(_,_,f)=>f.Position=1);
        Keep("history",(l,s,_)=>l.History.Add(new(){SeasonId=s.Id}));
        Keep("capture",(l,s,_)=>l.Captures.Add(new(){SeasonId=s.Id}));
        Keep("pinned",(l,s,_)=>l.Prefs.HeroId=s.Id);
        Keep("bound folder",(l,_,f)=>l.FolderRules.Add(new(Path.GetDirectoryName(f.Path)!,l.Seasons[0].Id,0)));
        Keep("unconfirmed",(_,_,f)=>f.Pending=true);
        Keep("other import",(_,s,_)=>s.AddedUtc=s.AddedUtc.AddDays(-1));
        Keep("manual import",(l,_,_)=>l.Roots.Clear());
        Keep("unrelated path",(l,_,_)=>l.Seasons[0].Episodes[0].Files[0].Path=Path.Combine(tmp,"other","01.mkv"));
        Keep("duplicate target",(l,_,_)=>l.Seasons.Add(Card(show,Clip("[02]"))));
        Keep("episode collision",(l,_,_)=>l.Seasons[0].Episodes.Add(Clip("[Tokuten][01]","", "特典")));
        Keep("partial move",(_,s,_)=>s.Episodes.Add(Clip("[02]")));
        Keep("OVA main",(_,s,_)=>{s.Series=s.Name=show+" OVA";s.Episodes=[Clip("[OVA]","","OVA")];});

        // A seemingly untouched menu is ineligible for cleanup if it shares
        // its path with the most recently played episode.
        var collision=Pair();
        var menu=Card("menu",Clip("[menu][01]","menu"));
        var copy=Card("Other",Clip("[menu][01]","menu"));
        var latest=copy.Episodes[0].Files[0];
        latest.Path=Path.Combine(Path.GetDirectoryName(latest.Path)!,".",Path.GetFileName(latest.Path));
        latest.Position=84;
        latest.UpdatedUtc=DateTime.UtcNow;
        collision.Seasons.AddRange([menu,copy]);
        void Protected(LibraryState loaded,int passes,int seasons,string label){
            var owners=loaded.Seasons.Where(x=>x.Id==menu.Id||x.Id==copy.Id).SelectMany(s=>s.Episodes).ToArray();
            assert(loaded.FullClaimChecks==passes,$"{label} expected {passes} full checks, got {loaded.FullClaimChecks}");
            assert(loaded.Seasons.Count==seasons&&owners.Length==2&&owners.All(e=>e.Files.Single().Problem==MediaPathClaims.Problem&&
                PlaybackSelection.Confirmed(e)==null)&&PlaybackSelection.StartupTarget(loaded)==null,
                label+" blocks both owners before automatic resume");
        }
        using(var db=new Store(Path.Combine(tmp,"startup-conflicts"))){
            collision.Seasons[1].Manual=true;
            db.Save(collision);
            var untouched=db.LoadForStartup(out bool deferred);
            Protected(untouched,1,4,"no eligible repair");
            assert(!deferred&&untouched.BonusLayoutReviewed,"no-change review succeeds");
            collision.Seasons[1].Manual=false;
            db.Save(collision);
            var backup=Path.Combine(tmp,"before-review.zip");
            db.Backup(backup);
            Protected(db.LoadForStartup(out deferred),2,3,"changed ownership rechecked");
            assert(!deferred,"eligible repair succeeds");
            Protected(db.LoadForStartup(out deferred),1,3,"already reviewed");
            Protected(db.Restore(backup),1,4,"restore raw conflicting paths");
            Protected(db.LoadForStartup(out deferred),2,3,"repair after restore");
        }
        string conflictRoot=Path.Combine(tmp,"startup-blocked");
        using(var db=new Store(conflictRoot)){
            db.Save(collision);
            File.WriteAllText(Path.Combine(conflictRoot,"backups"),"blocked");
            Protected(db.LoadForStartup(out bool deferred),1,4,"fresh snapshot after repair failure");
            assert(deferred,"failed repair deferred");
        }

        var state=Pair();
        state.Seasons.Add(Card("menu",Clip("[menu][01]","menu")));
        state.Seasons.Add(Card("FLACx2",Clip("[OVA]","","OVA")));
        state.Seasons.Add(Card(show+" OVA",Clip("[OVA][NCOP]","NCOP&NCED","NCOP")));
        state.Seasons.Add(Card("MMR",Clip("[MMR][01]")));
        var main=state.Seasons[0];main.Name="天空邮局";main.BangumiId=123;main.Favorite=true;
        main.Episodes[0].Name="晴天";main.Episodes[0].Files[0].Position=37.5;
        state.History.Add(new(){SeasonId=main.Id,EpisodeId=main.Episodes[0].Id,Position=37.5});
        state.Captures.Add(new(){SeasonId=main.Id,EpisodeId=main.Episodes[0].Id,Position=37.5});
        var expected=state.Seasons.Where(s=>s.Name!="menu").SelectMany(s=>s.Episodes)
            .Select(e=>(e.Id,e.Files[0].Id)).ToHashSet();
        string root=Path.Combine(tmp,"before-extras");
        using(var db=new Store(root)){
            db.Save(state);
            var migrated=db.LoadForStartup(out bool deferred);
            assert(!deferred&&migrated.BonusLayoutReviewed&&migrated.Seasons.Count==1,"single safe repair");
            var fixedMain=migrated.Seasons.First();
            assert(fixedMain.Id==main.Id&&fixedMain.Favorite&&fixedMain.BangumiId==123&&fixedMain.Episodes[0].Name=="晴天"&&
                fixedMain.Episodes[0].Files[0].Position==37.5&&migrated.History[0].Position==37.5&&migrated.Captures.Count==1,"retained main fields");
            assert(fixedMain.Episodes.Select(e=>e.Kind).ToHashSet().SetEquals(["正片","特典","OVA","OVA NCOP","MMR"])&&
                expected.SetEquals(fixedMain.Episodes.Select(e=>(e.Id,e.Files[0].Id))),"retained episode and file identities");
            assert(db.LoadForStartup(out deferred).Seasons.Count==1&&!deferred,"second launch stable");
            var zip=Directory.GetFiles(Path.Combine(root,"backups"),"YumeCream-before-extras-*.zip").Single();
            var renamed=Path.Combine(tmp,"renamed.zip");File.Move(zip,renamed);
            assert(db.Restore(renamed).Seasons.Count==6&&db.LoadForStartup(out deferred).Seasons.Count==6,"explicit rollback survives restart");
        }
        var blocked=Path.Combine(tmp,"blocked-extras");
        using(var db=new Store(blocked)){
            db.Save(state);
            File.WriteAllText(Path.Combine(blocked,"backups"),"blocked");
            var unchanged=db.LoadForStartup(out bool deferred);
            assert(deferred&&!unchanged.BonusLayoutReviewed&&unchanged.Seasons.Count==6&&db.Load().Seasons.Count==6,"backup failure leaves old data intact");
        }
    }
}
