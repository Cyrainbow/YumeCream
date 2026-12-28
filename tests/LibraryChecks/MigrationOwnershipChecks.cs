using AnimeDesk;
using System.Text.Json;

internal static class MigrationOwnershipChecks
{
    enum Reserve { Ignore,Detached,Both }

    static string Alias(string path)=>path.Replace('\\','/').ToUpperInvariant().Replace("/SUB/","/SUB/./");
    static string Clip(string dir)=>Path.Combine(dir,"Sub","Files S01E01.mkv");
    static IEnumerable<MediaFile> Files(LibraryState state)=>state.Seasons.SelectMany(s=>s.Episodes).SelectMany(e=>e.Files);
    static bool Reject(Action action)
    {
        try{action();return false;}
        catch(InvalidOperationException e){return e.Message.Contains("冲突");}
    }

    internal static async Task Run(string tmp,Action<bool,string> check)
    {
        string root=Directory.CreateDirectory(Path.Combine(tmp,"protected-paths")).FullName;
        var a=Path.Combine(root,"First");
        var b=Path.Combine(root,"Next");
        foreach(var kind in Enum.GetValues<Reserve>()){
            foreach(bool reverse in new[]{false,true}){
                var live=new MediaFile{Path=Clip(reverse?b:a),Position=24,Fingerprint="active"};
                var parked=new MediaFile{Path=Alias(Clip(reverse?a:b)),Position=92,Fingerprint="parked"};
                var episode=new Episode{Number=1,Watched=true,Files=[live],PreferredFileId=live.Id};
                var season=new Season{Name="First",Series="First",Episodes=[episode]};
                var library=new LibraryState{Seasons=[season],Roots=[a],FolderRules=[new(a,season.Id,0)]};
                if(kind!=Reserve.Ignore)episode.DetachedVersions=[new(parked,false)];
                if(kind!=Reserve.Detached)library.IgnoredPaths.Add(parked.Path);
                string before=JsonSerializer.Serialize(library);
                var editor=new MediaEdits(library,()=>throw new Exception("unexpected migration commit"));
                check(Reject(()=>LibraryScanner.PreviewRoot(library,Alias(a),b))&&
                    Reject(()=>editor.MoveRoot(a,Alias(b))),$"{kind} protects nested path in both phases reverse={reverse}");
                check(JsonSerializer.Serialize(library)==before&&episode.Files.Single()==live&&
                    (kind==Reserve.Ignore||episode.DetachedVersions!.Single().File==parked),
                    $"{kind} refusal keeps memberships and identities reverse={reverse}");
            }
            await Legacy(Path.Combine(root,kind.ToString()),kind,check);
        }
        CheckCleanMove(root,a,b,check);
        DuplicateActive(root,a,b,check);
        await DuplicateDetached(root,check);
        await ConfirmedReplacement(root,check);
        Console.WriteLine("PASS protected migration paths, legacy collisions, manual recovery and restart");
    }

    static async Task ConfirmedReplacement(string root,Action<bool,string> check)
    {
        string folder=Directory.CreateDirectory(Path.Combine(root,"replaced")).FullName;
        string path=Path.Combine(folder,"Replace S01E01.mkv");
        string db=Path.Combine(root,"replaced-db");
        File.WriteAllText(path,"first cut");
        var state=new LibraryState{Roots=[folder]};
        LibraryScanner.Apply(state,await LibraryScanner.ScanAsync(state,[path]));
        var old=Files(state).Single();
        old.Position=48;
        LibraryScanner.Detach(state,old);
        File.WriteAllText(path,"different content");
        LibraryScanner.Apply(state,await LibraryScanner.ScanAsync(state,[path]));
        var pending=Files(state).Single();
        check(pending.Pending&&pending.ConfirmedReplacementPath==null&&
            !JsonSerializer.Serialize(pending).Contains("ConfirmedReplacementPath"),
            "a changed fingerprint alone never authorises a replacement");
        using(var store=new Store(db))store.Save(state);
        using(var store=new Store(db)){
            state=store.Load();
            var season=state.Seasons.Single();
            pending=Files(state).Single();
            void Assign(Action save)=>new MediaEdits(state,save).Reassign(season,pending,[(pending,1d)],
                season.Series,1,"正片",false,season);
            bool failed=false;
            try{Assign(()=>throw new IOException());}catch(IOException){failed=true;}
            check(failed&&pending.Pending&&pending.ConfirmedReplacementPath==null&&pending.Reason==MediaPathClaims.Replacement,
                "failed confirmation restores the legacy pending version and its reason");
            Assign(()=>store.Save(state));
            check(!pending.Pending&&pending.ConfirmedReplacementPath==path&&!MediaPathClaims.IsConflicted(state,pending),
                "explicit user confirmation authorises only the new cut at its own path");
        }
        using(var store=new Store(db))state=store.Load();
        var active=Files(state).Single();
        var parked=state.Seasons.Single().Episodes.SelectMany(e=>e.DetachedVersions??[]).Single().File;
        check(MediaPathClaims.MarkConflicts(state)==0&&await LibraryScanner.CanResumeAsync(active)&&
            active.Id==pending.Id&&active.Position==0&&parked.Path==path&&parked.Id==old.Id&&parked.Position==48,
            "confirmed replacement survives restart without adopting or erasing the parked version");
        var alias=Alias(path);
        state.IgnoredPaths.Add(alias);
        check(MediaPathClaims.IsConflicted(state,active)&&Reject(()=>LibraryScanner.MoveRoot(state,folder,Path.Combine(root,"other")))&&
            state.IgnoredPaths.Contains(alias),"a later ignore always overrides an earlier confirmation");
        state.IgnoredPaths.Remove(alias);
        File.WriteAllText(path,"first cut");
        LibraryScanner.Apply(state,await LibraryScanner.RescanAsync(state));
        check(active.Problem.Contains("重新导入")&&Files(state).Single()==active&&parked.Position==48,
            "ordinary scans cannot reattach a returned original over the confirmed cut");
        File.WriteAllText(path,"different content");
        LibraryScanner.Apply(state,await LibraryScanner.RescanAsync(state));
        check(active.Problem==""&&active.Position==0,"a returned confirmed replacement resumes without old progress");
        string moved=Path.Combine(root,"transferred");
        LibraryScanner.MoveRoot(state,folder,moved);
        check(active.ConfirmedReplacementPath==Path.Combine(moved,Path.GetFileName(path))&&
            parked.Path==active.Path&&MediaPathClaims.MarkConflicts(state)==0,"a confirmed pair moves intact to a free path");
    }

    static void DuplicateActive(string root,string from,string to,Action<bool,string> check)
    {
        var first=new MediaFile{Path=Clip(from),Position=14};
        var second=new MediaFile{Path=Alias(first.Path),Position=21};
        string other=Path.Combine(root,"Other");
        var safe=new MediaFile{Path=Clip(other),Position=7};
        var state=new LibraryState{Roots=[from,other],Seasons=[new(){Episodes=[new(){Files=[first,second,safe]}]}]};
        string before=JsonSerializer.Serialize(state);
        check(Reject(()=>LibraryScanner.PreviewRoot(state,from,to))&&Reject(()=>LibraryScanner.MoveRoot(state,from,to))&&
            before==JsonSerializer.Serialize(state),"duplicate active aliases block affected preview and migration");
        LibraryScanner.MoveRoot(state,other,to);
        check(first.Path==Clip(from)&&second.Path==Alias(first.Path)&&safe.Path==Clip(to)&&safe.Position==7,
            "unrelated aliases do not block a healthy migration");
    }

    static async Task DuplicateDetached(string root,Action<bool,string> check)
    {
        string path=Path.Combine(root,"Duplicate S01E01.mkv");
        File.WriteAllText(path,"same content");
        var state=new LibraryState();
        LibraryScanner.Apply(state,await LibraryScanner.ScanAsync(state,[path]));
        var episode=state.Seasons.Single().Episodes.Single();
        var archived=episode.Files.Single();
        archived.Position=39;
        LibraryScanner.Detach(state,archived);
        archived.Path=Alias(path);
        var live=new MediaFile{Path=path,Fingerprint=archived.Fingerprint,Position=12};
        episode.Files.Add(live);
        check(MediaPathClaims.MarkConflicts(state)==1,"matching signatures do not override a protected path");
        LibraryScanner.Detach(state,live);
        string before=JsonSerializer.Serialize(state);
        var scan=await LibraryScanner.ScanAsync(state,[path]);
        check(Reject(()=>LibraryScanner.Apply(state,scan))&&before==JsonSerializer.Serialize(state)&&
            state.IgnoredPaths.Contains(path)&&episode.DetachedVersions!.Count==2,
            "identical detached versions on one path keep their ownership and ignored state");
        var copy=Path.Combine(root,"Duplicate S01E02.mkv");
        File.Copy(path,copy);
        LibraryScanner.Apply(state,await LibraryScanner.ScanAsync(state,[copy]));
        check(Files(state).Single() is {Pending:true,Position:0}&&
            state.IgnoredPaths.Contains(path)&&episode.DetachedVersions!.Count==2,
            "ambiguous signature at a different path still allows explicit pending review");
    }

    static void CheckCleanMove(string directory,string from,string to,Action<bool,string> check)
    {
        var live=new MediaFile{Path=Path.Combine(from,"active.mkv"),Position=17,Fingerprint="live"};
        var hidden=new MediaFile{Path=Clip(from),Position=53,Fingerprint="parked"};
        var episode=new Episode{Number=1,Files=[live],DetachedVersions=[new(hidden,true)]};
        var state=new LibraryState{Roots=[from],IgnoredPaths=[hidden.Path],Seasons=[new(){Episodes=[episode]}]};
        _=LibraryScanner.PreviewRoot(state,from,to);
        string added=Path.Combine(to,"ACTIVE.MKV");
        state.IgnoredPaths.Add(added);
        check(Reject(()=>LibraryScanner.MoveRoot(state,from,to)),"changed ignore list is checked again on commit");
        state.IgnoredPaths.Remove(added);
        var roots=state.Roots;
        var ignored=state.IgnoredPaths;
        var original=JsonSerializer.Serialize(state);
        try{new MediaEdits(state,()=>throw new IOException()).MoveRoot(from,to);}
        catch(IOException){}
        check(original==JsonSerializer.Serialize(state)&&roots==state.Roots&&ignored==state.IgnoredPaths&&
            episode.Files.Single()==live&&episode.DetachedVersions!.Single().File==hidden,"write failure restores all three path owners");
        string db=Path.Combine(directory,"clean-db");
        using(var store=new Store(db)){
            state.Prefs.Offline=true;
            store.Save(state);
        }
        using(var store=new Store(db)){
            state=store.Load();
            check(state.Prefs.Offline&&state.Roots.Single()==from&&state.IgnoredPaths.Contains(Clip(from)),
                "unrelated save and restart do not leak the failed migration");
            new MediaEdits(state,()=>store.Save(state)).MoveRoot(from,to);
        }
        using(var store=new Store(db)){
            state=store.Load();
            var cut=state.Seasons.Single().Episodes.Single().DetachedVersions!.Single();
            check(state.Roots.Single()==to&&state.IgnoredPaths.SetEquals([Clip(to)])&&cut.File.Id==hidden.Id&&
                cut.File.Path==Clip(to)&&cut.File.Position==53&&cut.Preferred&&Files(state).Single().Path==Path.Combine(to,"active.mkv"),
                "noncolliding ignored and detached pair migrates together exactly once");
        }
    }

    static async Task Legacy(string directory,Reserve kind,Action<bool,string> check)
    {
        string folder=Directory.CreateDirectory(Path.Combine(directory,"videos")).FullName;
        string sub=Directory.CreateDirectory(Path.Combine(folder,"Sub")).FullName;
        string path=Clip(folder);
        string db=Path.Combine(directory,"profile");
        File.WriteAllText(path,"parked video");
        var state=new LibraryState{Roots=[folder]};
        LibraryScanner.Apply(state,await LibraryScanner.ScanAsync(state,[path]));
        var archived=Files(state).Single();
        var episode=state.Seasons.Single().Episodes.Single();
        archived.Position=53;
        episode.PreferredFileId=archived.Id;
        LibraryScanner.Detach(state,archived);
        if(kind==Reserve.Ignore)episode.DetachedVersions=null;
        archived.Path=Alias(path);
        state.IgnoredPaths=kind==Reserve.Detached?[]:[archived.Path];
        var live=new MediaFile{Path=path,Position=24,Fingerprint="previous cut",Problem="待重新扫描"};
        episode.Files.Add(live);
        var season=state.Seasons.Single();
        state.History.Add(new(){SeasonId=season.Id,EpisodeId=episode.Id,FileId=live.Id,Seconds=24});
        state.Captures.Add(new(){SeasonId=season.Id,EpisodeId=episode.Id,FileId=live.Id,Path="shots/one.png"});
        var before=JsonSerializer.Serialize(state);
        using(var store=new Store(db)){
            store.Save(state);
            check(MediaPathClaims.IsConflicted(state,live),kind+" playback guard detects old conflicting active item");
            var scan=await LibraryScanner.ScanAsync(state,[folder]);
            check(!LibraryScanner.Unchanged(state,scan),kind+" folder monitor must surface stale conflict");
            bool failed=false;
            try{LibraryImport.Apply(state,scan,[folder],null,()=>throw new IOException());}
            catch(IOException){failed=true;}
            check(failed&&before==JsonSerializer.Serialize(state)&&episode.Files.Single()==live,
                kind+" failed diagnostic save preserves current objects and progress");
            string healthy=Path.Combine(sub,"Safe S01E05.mkv");
            File.WriteAllText(healthy,"healthy video");
            string report=LibraryScanner.Apply(state,await LibraryScanner.RescanAsync(state));
            check(report.Contains("路径冲突")&&report.Contains("解除错误关联")&&live.Problem.Contains("冲突")&&
                Files(state).Any(f=>f.Path==healthy&&f.Problem==""&&!f.Pending),kind+" conflict explains recovery without blocking healthy scans");
            var explicitScan=await LibraryScanner.ScanAsync(state,[path]);
            string protectedState=JsonSerializer.Serialize(state);
            check(Reject(()=>LibraryScanner.Apply(state,explicitScan))&&
                Reject(()=>LibraryImport.Apply(state,new LibraryScan(),[path],season))&&
                JsonSerializer.Serialize(state)==protectedState,kind+" explicit reimport or link cannot clear ignore or reattach");
            state.Prefs.WatchFolders=false;
            await LibraryScanner.RefreshFilesAsync(state);
            check(live.Problem.Contains("冲突")&&live.Path==path&&live.Position==24,kind+" lightweight availability probe keeps conflict visible");
            if(kind!=Reserve.Ignore){
                var copy=Path.Combine(sub,"Files S01E03.mkv");
                File.Copy(path,copy);
                LibraryScanner.Apply(state,await LibraryScanner.ScanAsync(state,[copy]));
                var pending=Files(state).Single(f=>f.Path==copy);
                check(pending.Pending&&pending.Position==0&&pending.Id!=archived.Id&&episode.DetachedVersions!.Single().File==archived,
                    kind+" fingerprint-only copy cannot claim a protected detached version");
            }
            season.Rating=7;
            store.Save(state);
        }
        using(var store=new Store(db)){
            state=store.Load();
            var active=Files(state).Single(f=>f.Id==live.Id);
            active.Problem="";
            check(MediaPathClaims.MarkConflicts(state)==1&&active.Problem.Contains("解除错误关联")&&active.Position==24&&
                state.Seasons.Single(s=>s.Id==season.Id).Rating==7&&state.IgnoredPaths.Count==(kind==Reserve.Detached?0:1)&&
                state.History.Single().FileId==active.Id&&state.Captures.Single().FileId==active.Id,
                kind+" startup guard protects ownership and associated rows after restart");
            new MediaEdits(state,()=>store.Save(state)).Detach(active);
            await new ImportSession(state,()=>store.Save(state)).Run([path],false,null,false);
        }
        using(var store=new Store(db)){
            state=store.Load();
            var recovered=Files(state).Single(f=>f.Path==path);
            check(state.IgnoredPaths.Count==0&&recovered.Id!=live.Id&&
                (kind==Reserve.Ignore?recovered.Position==0:recovered.Id==archived.Id&&recovered.Position==53)&&
                File.ReadAllText(path)=="parked video",kind+" explicit recovery after unlink preserves the original file and selected identity");
        }
    }
}
