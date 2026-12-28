using AnimeDesk;
using System.Text.Json;

internal static class ReplacementChecks
{
    static string Alias(string path)=>Path.Combine(Path.GetDirectoryName(path)!,".",Path.GetFileName(path))
        .Replace('\\','/').ToUpperInvariant();
    static MediaFile Active(LibraryState state)=>state.Seasons.SelectMany(s=>s.Episodes).SelectMany(e=>e.Files).Single();
    static MediaFile Parked(LibraryState state)=>state.Seasons.SelectMany(s=>s.Episodes)
        .SelectMany(e=>e.DetachedVersions??[]).Single().File;
    static LibraryState Restart(string db,LibraryState state)
    {
        using(var store=new Store(db))store.Save(state);
        using(var store=new Store(db))return store.Load();
    }
    static void Confirm(LibraryState state,Action save)
    {
        var file=Active(state);
        var source=state.Seasons.Single(s=>s.Episodes.Any(e=>e.Files.Contains(file)));
        var dest=state.Seasons.Single(s=>!s.IsReviewOwner);
        new MediaEdits(state,save).Reassign(source,file,[(file,1d)],dest.Series,dest.Number,"正片",true,dest);
    }

    internal static async Task Run(string tmp,Action<bool,string> check)
    {
        string root=Directory.CreateDirectory(Path.Combine(tmp,"replacement-cuts")).FullName;
        string path=Path.Combine(root,"Review S01E01.mkv");
        string db=Path.Combine(tmp,"replacement-db");
        string other=Path.Combine(root,"unrelated ignored clip.mkv");
        const string a="first version",b="other version";
        var state=new LibraryState{Roots=[root],IgnoredPaths=[other]};
        File.WriteAllText(path,a);
        LibraryScanner.Apply(state,await LibraryScanner.ScanAsync(state,[path]));
        var first=Active(state);
        var season=state.Seasons.Single();
        var episode=season.Episodes.Single();
        first.Position=41;
        state.History.Add(new(){SeasonId=season.Id,EpisodeId=episode.Id,FileId=first.Id,Position=41});
        state.Captures.Add(new(){SeasonId=season.Id,EpisodeId=episode.Id,FileId=first.Id,Path="cut.png"});
        LibraryScanner.Detach(state,first);
        first.Path=Alias(path);
        state.FolderRules=[new(root,season.Id,0),new(root,season.Id,7)];
        File.WriteAllText(path,b);
        LibraryScanner.Apply(state,await LibraryScanner.ScanAsync(state,[Alias(path)]));
        state=Restart(db,state);
        var second=Active(state);
        check(second.Pending&&second.Reason==Season.FolderConflict&&second.PendingReplacement is {} proof&&
            proof.Fingerprint==second.Fingerprint&&LibraryScanner.SameFolder(proof.Path,path)&&
            MediaPathClaims.MarkConflicts(state)==0&&Parked(state).Id==first.Id,
            "directory and replacement conflicts survive together after reopening SQLite");
        CheckLegacy(state,Path.Combine(tmp,"replacement-old-db"),path,check);

        second.Reason="updated display hint";
        LibraryScanner.Detach(state,second);
        state=Restart(db,state);
        LibraryScanner.Apply(state,await LibraryScanner.ScanAsync(state,[path]));
        state=Restart(db,state);
        second=Active(state);
        check(second.Pending&&second.PendingReplacement!=null&&second.ConfirmedReplacementPath==null&&
            MediaPathClaims.MarkConflicts(state)==0&&Parked(state).Id==first.Id,
            "exact reattachment of an unconfirmed cut does not confirm it or depend on its warning text");
        var before=JsonSerializer.Serialize(state);
        bool failed=false;
        try{Confirm(state,()=>throw new IOException());}catch(IOException){failed=true;}
        check(failed&&JsonSerializer.Serialize(state)==before&&Active(state)==second,
            "failed replacement confirmation rolls back evidence, directory binding and temporary ownership");
        Confirm(state,()=>{});
        second.Position=18;
        state=Restart(db,state);
        check(!Active(state).Pending&&Active(state).PendingReplacement==null&&
            LibraryScanner.SameFolder(Active(state).ConfirmedReplacementPath??"",path)&&
            state.FolderRules.Single().SeasonId==season.Id&&MediaPathClaims.MarkConflicts(state)==0,
            "explicit assignment consumes only the pending proof and repairs the selected directory");

        for(int cycle=0;cycle<2;cycle++)
        foreach(var selected in new[]{(Bytes:a,Cut:first),(Bytes:b,Cut:second)}){
            var previous=Active(state);
            LibraryScanner.Detach(state,previous);
            previous.Path=Alias(path);
            state=Restart(db,state);
            File.WriteAllText(path,selected.Bytes);
            LibraryScanner.Apply(state,await LibraryScanner.RescanAsync(state));
            check(state.Seasons.SelectMany(s=>s.Episodes).All(e=>e.Files.Count==0)&&
                state.IgnoredPaths.Contains(other),"folder discovery leaves both cuts parked");
            var scan=await LibraryScanner.ScanAsync(state,[Alias(path),path]);
            if(cycle==0&&selected.Cut==first)CheckDuplicateId(state,scan,check);
            var parked=state.Seasons.Single().Episodes.Single().DetachedVersions!;
            before=JsonSerializer.Serialize(state);
            failed=false;
            try{LibraryImport.Apply(state,scan,[path],null,()=>throw new IOException());}
            catch(IOException){failed=true;}
            check(failed&&JsonSerializer.Serialize(state)==before&&
                state.Seasons.Single().Episodes.Single().DetachedVersions==parked,
                "failed exact relink rolls back the original detached list and path proof");
            state.Prefs.Offline=true;
            state=Restart(db,state);
            LibraryImport.Apply(state,scan,[path],null);
            state=Restart(db,state);
            var live=Active(state);
            check(MediaPathClaims.MarkConflicts(state)==0&&!MediaPathClaims.IsConflicted(state,live)&&
                live.Id==selected.Cut.Id&&live.Position==selected.Cut.Position&&await LibraryScanner.CanResumeAsync(live)&&
                Parked(state).Id==previous.Id&&Parked(state).Position==previous.Position&&
                state.History.Single().FileId==first.Id&&state.Captures.Single().FileId==first.Id&&
                state.IgnoredPaths.SetEquals([other]),"repeated exact reimports retain separate progress and unrelated ignores");
        }
        Console.WriteLine("PASS replacement evidence, legacy repair, two SQLite relink cycles and rollback");
    }

    static void CheckDuplicateId(LibraryState current,LibraryScan scan,Action<bool,string> check)
    {
        var copy=JsonSerializer.Deserialize<LibraryState>(JsonSerializer.Serialize(current))!;
        var parked=copy.Seasons.Single().Episodes.Single().DetachedVersions!;
        parked[0].File.Id=parked[1].File.Id;
        var before=JsonSerializer.Serialize(copy);
        bool blocked=false;
        try{LibraryScanner.Apply(copy,scan);}catch(InvalidOperationException){blocked=true;}
        check(blocked&&before==JsonSerializer.Serialize(copy),
            "a unique fingerprint cannot override a duplicate detached identity or clear the ignore list");
    }

    static void CheckLegacy(LibraryState current,string db,string path,Action<bool,string> check)
    {
        var state=JsonSerializer.Deserialize<LibraryState>(JsonSerializer.Serialize(current))!;
        var live=Active(state);
        live.PendingReplacement=null;
        live.Problem=MediaPathClaims.Problem;
        state=Restart(db,state);
        live=Active(state);
        check(!MediaPathClaims.IsConflicted(state,live)&&live.Pending&&live.Problem!="",
            "an old blocked directory review with one unique parked cut is eligible for explicit repair only");
        void Reject(string label,Action<LibraryState> mutate)
        {
            var test=JsonSerializer.Deserialize<LibraryState>(JsonSerializer.Serialize(state))!;
            mutate(test);
            string before=JsonSerializer.Serialize(test);
            bool rejected=false;
            try{Confirm(test,()=>{});}catch(InvalidOperationException){rejected=true;}
            check(rejected&&JsonSerializer.Serialize(test)==before,"legacy replacement blocks "+label);
        }
        Reject("equal content",s=>Parked(s).Fingerprint=Active(s).Fingerprint);
        Reject("duplicate identity",s=>Parked(s).Id=Active(s).Id);
        Reject("ignored alias",s=>s.IgnoredPaths.Add(Alias(path)));
        Reject("more than one parked version",s=>s.Seasons.Single(x=>!x.IsReviewOwner).Episodes.Single()
            .DetachedVersions!.Add(new(new(){Path=path,Fingerprint="conflicting"},false)));
        Reject("unrelated warning",s=>Active(s).Reason="other");
        Reject("stale proof path",s=>Active(s).PendingReplacement=new(path+".different",Active(s).Fingerprint));
        Reject("stale proof fingerprint",s=>Active(s).PendingReplacement=new(path,"different"));
        Confirm(state,()=>{});
        state=Restart(db,state);
        check(MediaPathClaims.MarkConflicts(state)==0&&Active(state).Id==live.Id&&Active(state).Problem==""&&
            !Active(state).Pending&&Parked(state).Position==41,"old blocked pending cut can be assigned and reopened");
    }
}
