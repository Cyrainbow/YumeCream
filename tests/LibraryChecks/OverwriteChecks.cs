using AnimeDesk;
using System.Text.Json;

internal static class OverwriteChecks
{
    const string A="first version";
    const string B="other version with more footage";

    static LibraryState Restart(string db,LibraryState state)
    {
        using(var store=new Store(db))store.Save(state);
        using(var store=new Store(db))return store.Load();
    }

    static IEnumerable<Episode> Episodes(LibraryState state)=>state.Seasons.SelectMany(s=>s.Episodes);
    static MediaFile At(LibraryState state,string path)=>Episodes(state).SelectMany(e=>e.Files)
        .Single(f=>LibraryScanner.SameFolder(f.Path,path));
    static string Alias(string path)=>Path.Combine(Path.GetDirectoryName(path)!,".",Path.GetFileName(path))
        .Replace('\\','/').ToUpperInvariant();

    internal static async Task Run(string tmp,Action<bool,string> check)
    {
        var cut=new MediaFile{Path=Path.Combine(tmp,"cut.mkv"),Fingerprint="current"};
        var episode=new Episode{Files=[cut],PreferredFileId=cut.Id,DetachedVersions=[new(new(){Fingerprint="old"},true)]};
        var state=new LibraryState{Seasons=[new(){Episodes=[episode]}]};
        MediaChanges.Run(c=>{
            var cuts=new OverwrittenCuts();
            cuts.Displace(cut,cut.Path,c);
            cuts.Finish(state,c);
        });
        check(episode.DetachedVersions.Single(v=>v.Preferred).File==cut,"only latest overwritten default retained");
        foreach(var directed in new[]{false,true})
            await Alternate(Path.Combine(tmp,directed?"overwrite-linked":"overwrite-auto"),directed,check);
        await ManualAndDuplicate(Path.Combine(tmp,"overwrite-manual"),check);
        await ReviewAndMove(Path.Combine(tmp,"overwrite-review"),check);
        await ProtectedMove(Path.Combine(tmp,"overwrite-collision"),check);
        await Legacy(Path.Combine(tmp,"overwrite-legacy"),check);
        Console.WriteLine("Checked direct overwrites, pending and assigned versions across SQLite restarts");
    }

    static async Task Legacy(string dir,Action<bool,string> check)
    {
        string folder=Directory.CreateDirectory(Path.Combine(dir,"legacy")).FullName;
        string path=Path.Combine(folder,"Legacy S01E03.mkv");
        File.WriteAllText(path,A);
        var state=new LibraryState();
        LibraryScanner.Apply(state,await LibraryScanner.ScanAsync(state,[path]));
        var old=At(state,path);
        old.Path="";
        old.Problem="原视频版本已被替换";
        old.Position=79;
        Episodes(state).Single().Watched=true;
        state=Restart(Path.Combine(dir,"db"),state);
        string moved=Path.Combine(folder,"Other S01E04.mkv");
        File.Move(path,moved);
        LibraryScanner.Apply(state,await LibraryScanner.ScanAsync(state,[folder]));
        var fresh=At(state,moved);
        check(fresh.Id!=old.Id&&fresh.Position==0&&fresh.Pending&&
            Episodes(state).SelectMany(Watch.AllVersions).Single(f=>f.Id==old.Id) is {Path:"",Position:79},
            "an unlocated old overwritten record cannot claim another file solely by signature");
    }

    static async Task ProtectedMove(string dir,Action<bool,string> check)
    {
        string a=Directory.CreateDirectory(Path.Combine(dir,"first")).FullName;
        string b=Directory.CreateDirectory(Path.Combine(dir,"second")).FullName;
        string source=Path.Combine(a,"Show S01E01.mkv");
        string target=Path.Combine(b,Path.GetFileName(source));
        string db=Path.Combine(dir,"db");
        var state=new LibraryState();
        async Task Scan()=>LibraryScanner.Apply(state,await LibraryScanner.ScanAsync(state,[a,b]));
        File.WriteAllText(source,A);
        File.WriteAllText(target,B);
        await Scan();
        var old=At(state,target);
        old.Position=92;
        File.WriteAllText(target,"other cut");
        await Scan();
        File.Move(target,Path.Combine(b,"Renamed S01E02.mkv"));
        await Scan();
        state=Restart(db,state);
        check(!Episodes(state).SelectMany(e=>e.Files).Any(f=>LibraryScanner.SameFolder(f.Path,target))&&
            !state.IgnoredPaths.Contains(target)&&Episodes(state).SelectMany(Watch.AllVersions)
                .Single(f=>f.Id==old.Id).Position==92,"only the old overwrite evidence remains after a rename");
        static bool Blocked(Action attempt)
        {
            try{attempt();return false;}
            catch(InvalidOperationException e){return e.Message.Contains("冲突");}
        }
        void AssertBlocked(string from,string to)
        {
            string before=JsonSerializer.Serialize(state);
            check(Blocked(()=>LibraryScanner.PreviewRoot(state,Alias(from),to))&&
                Blocked(()=>LibraryScanner.MoveRoot(state,from,Alias(to)))&&before==JsonSerializer.Serialize(state),
                "a dormant overwrite cannot collide with a different path in either move phase");
        }
        AssertBlocked(a,b);
        AssertBlocked(b,a);
        File.WriteAllText(source,"second replacing cut");
        await Scan();
        File.Move(source,Path.Combine(a,"Elsewhere S01E03.mkv"));
        await Scan();
        state=Restart(db,state);
        AssertBlocked(a,b);
        AssertBlocked(b,a);
    }

    static async Task Alternate(string dir,bool directed,Action<bool,string> check)
    {
        string folder=Directory.CreateDirectory(Path.Combine(dir,"root")).FullName;
        string path=Path.Combine(folder,"Show S01E01.mkv");
        string db=Path.Combine(dir,"profile");
        var state=new LibraryState();
        File.WriteAllText(path,A);
        LibraryScanner.Apply(state,await LibraryScanner.ScanAsync(state,[folder]));
        var s=state.Seasons.Single();
        var e=s.Episodes.Single();
        var first=e.Files.Single();
        e.PreferredFileId=first.Id;
        first.Position=84;
        state.History.Add(new(){SeasonId=s.Id,EpisodeId=e.Id,FileId=first.Id,Position=84});
        state.Captures.Add(new(){SeasonId=s.Id,EpisodeId=e.Id,FileId=first.Id,Path="shots/prior.png"});
        state=Restart(db,state);

        async Task Replace(string bytes,bool rollback)
        {
            File.WriteAllText(path,bytes);
            var owner=directed?state.Seasons.Single(x=>x.Id==s.Id):null;
            var paths=new[]{directed?Alias(path):folder};
            var scan=await LibraryScanner.ScanAsync(state,paths);
            string before=JsonSerializer.Serialize(state);
            var old=At(state,path);
            var preview=owner==null?null:LibraryImport.PreviewLink(state,scan,paths,owner);
            if(rollback){
                bool failed=false;
                try{LibraryImport.Apply(state,scan,paths,owner,()=>throw new IOException(),approved:preview);}
                catch(IOException){failed=true;}
                check(failed&&JsonSerializer.Serialize(state)==before&&At(state,path)==old,
                    "overwrite preview and failed save restore identity and ownership");
                state.Prefs.Offline=true;
                state=Restart(db,state);
                owner=owner==null?null:state.Seasons.Single(x=>x.Id==s.Id);
                check(At(state,path).Id==old.Id,"unrelated save cannot commit failed overwrite");
            }
            LibraryImport.Apply(state,scan,paths,owner,approved:preview);
            state=Restart(db,state);
        }

        await Replace(B,true);
        var second=At(state,path);
        check(second.Id!=first.Id&&second.Position==0&&second.Pending!=directed,
            "new content starts independently and requires assignment unless explicitly linked");
        if(directed){
            second.Position=17;
            var ep=Episodes(state).Single(x=>x.Files.Contains(second));
            ep.PreferredFileId=second.Id;
        }
        state=Restart(db,state);
        for(int round=0;round<2;round++)
        foreach(var item in new[]{(Bytes:A,Cut:first),(Bytes:B,Cut:second)}){
            await Replace(item.Bytes,round==0);
            var live=At(state,path);
            var ep=Episodes(state).Single(x=>x.Files.Contains(live));
            int total=Episodes(state).SelectMany(Watch.AllVersions).Count();
            string detail=$"directed={directed} round={round} wantedPosition={item.Cut.Position} actual={live.Position} versions={total}";
            check(total==2&&live.Id==item.Cut.Id&&live.Pending==item.Cut.Pending&&
                live.Position==item.Cut.Position&&live.Problem==""&&MediaPathClaims.MarkConflicts(state)==0,
                "overwrite round trip retained the verified cut "+detail);
            if(!item.Cut.Pending)check(ep.PreferredFileId==live.Id,"restored default version "+detail);
            check(state.History.Single().FileId==first.Id&&state.Captures.Single().FileId==first.Id&&
                state.IgnoredPaths.Count==0,"overwrite preserves references without adding ignores");
            string before=JsonSerializer.Serialize(state);
            LibraryScanner.Apply(state,await LibraryScanner.RescanAsync(state));
            check(JsonSerializer.Serialize(state)==before,"unchanged rescan is idempotent "+detail);
        }
    }

    static async Task ManualAndDuplicate(string dir,Action<bool,string> check)
    {
        string folder=Directory.CreateDirectory(Path.Combine(dir,"root")).FullName;
        string path=Path.Combine(folder,"Same S01E01.mkv");
        string alternative=Path.Combine(folder,"Same S01E01 [1080p].mkv");
        string copy=Path.Combine(folder,"Different S01E05.mkv");
        string db=Path.Combine(dir,"db");
        File.WriteAllText(path,A);
        File.WriteAllText(alternative,"unrelated active cut");
        var state=new LibraryState();
        LibraryScanner.Apply(state,await LibraryScanner.ScanAsync(state,[folder]));
        var first=At(state,path);
        first.Position=36;
        var ep=Episodes(state).Single();
        ep.PreferredFileId=first.Id;
        File.WriteAllText(path,B);
        LibraryScanner.Apply(state,await LibraryScanner.ScanAsync(state,[folder]));
        var other=At(state,alternative);
        new MediaEdits(state,()=>{}).SetDefault(ep,other);
        File.WriteAllText(copy,A);
        LibraryScanner.Apply(state,await LibraryScanner.ScanAsync(state,[copy]));
        check(At(state,copy).Id!=first.Id&&At(state,copy).Position==0&&
            ep.DetachedVersions?.Single().File.Id==first.Id,"identical bytes at a new path cannot steal a displaced cut");
        var second=At(state,path);
        LibraryScanner.Detach(state,second);
        state=Restart(db,state);
        File.WriteAllText(path,A);
        LibraryScanner.Apply(state,await LibraryScanner.RescanAsync(state));
        check(!Episodes(state).SelectMany(e=>e.Files).Any(f=>f.Path==path)&&state.IgnoredPaths.Contains(path),
            "manual detach blocks even an exact displaced match during discovery");
        LibraryScanner.Apply(state,await LibraryScanner.ScanAsync(state,[Alias(path)]));
        state=Restart(db,state);
        ep=Episodes(state).Single(e=>e.Files.Any(f=>f.Id==first.Id));
        check(At(state,path).Position==36&&ep.PreferredFileId==other.Id&&
            MediaPathClaims.MarkConflicts(state)==0&&Episodes(state).SelectMany(e=>e.DetachedVersions??[])
                .Any(v=>v.File.Id==second.Id&&LibraryScanner.SameFolder(v.File.Path,path)),
            "manual recovery keeps the later default and does not consume another detached version");
    }

    static async Task ReviewAndMove(string dir,Action<bool,string> check)
    {
        string folder=Directory.CreateDirectory(Path.Combine(dir,"old")).FullName;
        string dest=Directory.CreateDirectory(Path.Combine(dir,"new")).FullName;
        string path=Path.Combine(folder,"Review S01E03.mkv");
        string db=Path.Combine(dir,"db");
        var state=new LibraryState();
        File.WriteAllText(path,A);
        LibraryScanner.Apply(state,await LibraryScanner.ScanAsync(state,[folder]));
        var owner=state.Seasons.Single();
        var original=At(state,path);
        original.Position=29;
        state.FolderRules=[new(folder,owner.Id,0),new(folder,owner.Id,8)];
        const string sameSize="other version";
        File.WriteAllText(path,sameSize);
        LibraryScanner.Apply(state,await LibraryScanner.ScanAsync(state,[path]));
        var review=state.Seasons.Single(s=>s.IsReviewOwner);
        var pending=At(state,path);
        state=Restart(db,state);
        var stamp=File.GetLastWriteTimeUtc(path);
        File.WriteAllText(path,A);
        File.SetLastWriteTimeUtc(path,stamp);
        LibraryScanner.Apply(state,await LibraryScanner.RescanAsync(state));
        check(At(state,path).Id==original.Id&&At(state,path).Position==29,
            "a previously displaced cut can return with the same size and timestamp");
        int writes=0;
        var monitor=new ImportSession(state,()=>writes++);
        await monitor.Run([folder],true,null,false);
        await monitor.Run([folder],true,null,false);
        check(writes==0,"unchanged monitored paths with prior overwrites do not trigger writes");
        LibraryScanner.Unbind(state,folder);
        LibraryScanner.MoveRoot(state,folder,dest);
        state=Restart(db,state);
        string moved=Path.Combine(dest,Path.GetFileName(path));
        File.WriteAllText(moved,sameSize);
        LibraryScanner.Apply(state,await LibraryScanner.RescanAsync(state));
        state=Restart(db,state);
        check(At(state,moved).Id==pending.Id&&At(state,moved).Pending&&
            state.Seasons.Single(s=>s.Id==review.Id).Episodes.Single().Files.Single().Id==pending.Id,
            "root remapping retains the same temporary owner and cannot confirm a returning cut");
    }
}
