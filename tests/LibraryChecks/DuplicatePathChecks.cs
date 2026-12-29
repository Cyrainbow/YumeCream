using System.Text.Json;
using AnimeDesk;
using Microsoft.Data.Sqlite;

internal static class DuplicatePathChecks
{
    static string Alias(string path)=>Path.Combine(Path.GetDirectoryName(path)!,".",Path.GetFileName(path))
        .ToUpperInvariant().Replace('\\','/');

    static bool Refused(Action action)
    {
        try{action();return false;}
        catch(InvalidOperationException){return true;}
    }

    internal static async Task Run(string tmp,Action<bool,string> check)
    {
        var root=Directory.CreateDirectory(Path.Combine(tmp,"duplicate-path")).FullName;
        foreach(string kind in new[]{"exact","alias","three","legacy"})
        foreach(bool reverse in new[]{false,true})
            await Correct(Path.Combine(root,kind+(reverse?"-reverse":"-forward")),kind,reverse,check);
        string folder=Directory.CreateDirectory(Path.Combine(root,"delete")).FullName;
        string path=Path.Combine(folder,"Shared S01E01.mkv");
        File.WriteAllText(path,"shared");
        var state=new LibraryState();
        LibraryScanner.Apply(state,await LibraryScanner.ScanAsync(state,[path]));
        var keep=state.Seasons.Single().Episodes.Single().Files.Single();
        var duplicate=new Season{Episodes=[new(){Files=[new(){Path=Alias(path)}]}]};
        state.Seasons.Add(duplicate);
        MediaPathClaims.MarkConflicts(state);
        new ArchiveEdits(state,()=>{}).Delete(duplicate);
        check(state.IgnoredPaths.Count==0,"deleting duplicate owner must not ignore survivor");
        LibraryScanner.Apply(state,await LibraryScanner.ScanAsync(state,[folder]));
        check(state.Seasons.Single().Episodes.Single().Files.Single()==keep&&keep.Problem==""&&!keep.Pending,
            "survivor playable after folder scan");
        Protection(root,check);
        Console.WriteLine("Duplicate active paths: eight correction/restart cases plus ID and reservation checks.");
    }

    static async Task Correct(string home,string kind,bool reverse,Action<bool,string> check)
    {
        string dir=Directory.CreateDirectory(Path.Combine(home,"files")).FullName;
        string db=Path.Combine(home,"store");
        string path=Path.Combine(dir,"Example S01E01.mkv");
        File.WriteAllText(path,"same bytes");
        string alias=kind=="exact"?path:Alias(path);
        var state=new LibraryState{Roots=[dir]};
        LibraryScanner.Apply(state,await LibraryScanner.ScanAsync(state,[path]));
        var a=state.Seasons.Single();
        a.Id="A";
        var first=a.Episodes.Single();
        var keep=first.Files.Single();
        keep.Path=reverse?alias:path;
        keep.Position=31;keep.Duration=600;keep.UpdatedUtc=DateTime.UtcNow;
        first.PreferredFileId=keep.Id;
        var wrong=new MediaFile{Path=reverse?path:alias,Position=85,Fingerprint=kind=="legacy"?"":keep.Fingerprint,
            Pending=kind=="legacy",Played=[new(0,85)]};
        var second=new Episode{Number=4,Files=[wrong],Watched=true,PreferredFileId=wrong.Id};
        var b=new Season{Id="B",Series="Other",Name="Other",Episodes=[second],Rating=8};
        state.Seasons.Add(b);
        if(kind=="three")state.Seasons.Add(new(){Id="C",Episodes=[new(){Files=[new(){Path=path,Fingerprint=keep.Fingerprint}]}]});
        if(reverse)state.Seasons.Reverse();
        foreach(var (owner,episode,file) in new[]{(a,first,keep),(b,second,wrong)}){
            state.History.Add(new(){SeasonId=owner.Id,EpisodeId=episode.Id,FileId=file.Id,Seconds=file.Position});
            state.Captures.Add(new(){SeasonId=owner.Id,EpisodeId=episode.Id,FileId=file.Id,Path=owner.Id+".png"});
        }
        string associations=JsonSerializer.Serialize(new{state.History,state.Captures});
        string label=$"duplicate {kind} {(reverse?"reverse":"forward")} ";
        using(var seed=new Store(db))seed.Save(state);
        using(var store=new Store(db)){
            state=store.Load();
            var live=state.Seasons.Single(s=>s.Id=="A");
            var bad=state.Seasons.Single(s=>s.Id=="B");
            var good=live.Episodes.Single().Files.Single();
            var rejected=bad.Episodes.Single().Files.Single();
            check(MediaPathClaims.Duplicate(state,alias)&&good.Problem==MediaPathClaims.Problem&&rejected.Problem==MediaPathClaims.Problem&&
                PlaybackSelection.StartupTarget(state)==null&&!await LibraryScanner.CanResumeAsync(good),
                label+"legacy load blocks continuation");
            await Guards(state,live,bad,path,dir,label,check);
            var before=JsonSerializer.Serialize(state);
            void Unchanged(string fault)=>check(before==JsonSerializer.Serialize(state)&&live.Episodes.Single().Files.Single()==good&&
                bad.Episodes.Single().Files.Single()==rejected,label+fault+" restores live references, associations and flags");
            try{new MediaEdits(state,()=>throw new IOException()).Detach(rejected);throw new Exception("missing IO fault");}
            catch(IOException){}
            Unchanged("IO");
            using var connection=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=Path.Combine(db,"library.sqlite3"),Pooling=false}.ToString());
            connection.Open();
            using var cmd=connection.CreateCommand();
            cmd.CommandText="CREATE TRIGGER fail_choice BEFORE INSERT ON records WHEN NEW.kind='season' AND NEW.id='B' "+
                "BEGIN SELECT RAISE(ABORT,'choice fault'); END";
            cmd.ExecuteNonQuery();
            try{new MediaEdits(state,()=>store.Save(state)).Detach(rejected);throw new Exception("missing SQLite fault");}
            catch(SqliteException e)when(e.Message.Contains("choice fault")){}
            Unchanged("SQL");
            cmd.CommandText="DROP TRIGGER fail_choice";
            cmd.ExecuteNonQuery();
            state.Prefs.Offline=true;
            store.Save(state);
        }
        using(var store=new Store(db)){
            state=store.Load();
            var edits=new MediaEdits(state,()=>store.Save(state));
            var bad=state.Seasons.Single(s=>s.Id=="B").Episodes.Single();
            check(state.Prefs.Offline&&bad.Files.Single().Id==wrong.Id&&bad.DetachedVersions==null&&
                new MediaPathClaims(state).Conflicted(path),label+"unrelated save cannot replay the failed correction");
            edits.Detach(bad.Files.Single());
            if(kind=="three"){
                check(new MediaPathClaims(state).Conflicted(alias),label+"two remaining owners still blocked");
                edits.Detach(state.Seasons.Single(s=>s.Id=="C").Episodes.Single().Files.Single());
            }
            check(!MediaPathClaims.Duplicate(state,path)&&!new MediaPathClaims(state).Conflicted(path)&&state.IgnoredPaths.Count==0,
                label+"a rejected association does not blacklist the physical path");
        }
        using(var store=new Store(db)){
            state=store.Load();
            LibraryImport.Apply(state,await LibraryScanner.RescanAsync(state),[dir],null,()=>store.Save(state));
            var remaining=state.Seasons.Single(s=>s.Id=="A").Episodes.Single();
            var cut=remaining.Files.Single();
            check(PlaybackSelection.Confirmed(remaining)==cut&&cut.Id==keep.Id&&cut.Position==31&&
                remaining.PreferredFileId==keep.Id&&await LibraryScanner.CanResumeAsync(cut),label+"chosen version is usable");
            // A later normal detach/reimport must restore the chosen version
            // even when the rejected candidate had the very same fingerprint.
            new MediaEdits(state,()=>store.Save(state)).Detach(cut);
            await new ImportSession(state,()=>store.Save(state)).Run([path],false,null,false);
        }
        using var reopened=new Store(db);
        state=reopened.Load();
        var restored=state.Seasons.Single(s=>s.Id=="A").Episodes.Single();
        var archive=state.Seasons.Single(s=>s.Id=="B").Episodes.Single();
        var parked=archive.DetachedVersions?.SingleOrDefault();
        check(restored.Files.Single().Id==keep.Id&&restored.Files.Single().Position==31&&archive.Files.Count==0&&
            archive.Watched&&parked is {Preferred:true,File.ExcludedDuplicate:true}&&parked.File.Id==wrong.Id&&parked.File.Position==85&&
            parked.File.Played.Single()==new Coverage(0,85)&&parked.File.Path==wrong.Path&&
            parked.File.Fingerprint==wrong.Fingerprint&&File.ReadAllText(path)=="same bytes"&&
            associations==JsonSerializer.Serialize(new{state.History,state.Captures}),
            label+"reimport and second restart keep both identities, history, captures and media");
    }

    static async Task Guards(LibraryState state,Season a,Season b,string path,string dir,string label,Action<bool,string> check)
    {
        var file=a.Episodes.Single().Files.Single();
        var edits=new MediaEdits(state,()=>throw new Exception("unexpected save"));
        var scan=await LibraryScanner.ScanAsync(state,[path]);
        var before=JsonSerializer.Serialize(state);
        check(Refused(()=>LibraryScanner.Apply(state,scan))&&Refused(()=>LibraryImport.PreviewLink(state,scan,[path],b))&&
            Refused(()=>LibraryImport.Apply(state,scan,[path],b))&&Refused(()=>edits.SetDefault(a.Episodes.Single(),file))&&
            Refused(()=>edits.Reassign(a,file,[(file,3)],b.Series,1,"正片",false))&&
            Refused(()=>LibraryScanner.PreviewRoot(state,dir,dir+"-new"))&&before==JsonSerializer.Serialize(state),
            label+"explicit import, assignment, default and root migration refuse ambiguity");
        var healthy=Path.Combine(dir,"Another S01E08.mkv");
        File.WriteAllText(healthy,"different bytes");
        var report=LibraryScanner.Apply(state,await LibraryScanner.RescanAsync(state));
        await LibraryScanner.RefreshFilesAsync(state);
        var files=state.Seasons.SelectMany(s=>s.Episodes).SelectMany(e=>e.Files).ToArray();
        check(report.Contains("路径冲突")&&files.Count(f=>f.Problem==MediaPathClaims.Problem)==files.Length-1&&
            files.Single(f=>f.Path==healthy).Problem==""&&file.Position==31,label+"rescan preserves ambiguity and permits healthy paths");
    }

    static void Protection(string root,Action<bool,string> check)
    {
        var path=Path.Combine(root,"Known S01E01.mkv");
        foreach(var mode in new[]{"same-id","missing-id","ignored","parked","normal"}){
            var a=new MediaFile{Path=path,Fingerprint="same"};
            var b=new MediaFile{Path=Alias(path),Fingerprint="same"};
            if(mode=="same-id")b.Id=a.Id;
            if(mode=="missing-id")b.Id="";
            var ep=new Episode{Number=1,Files=[a,b]};
            var state=new LibraryState{Seasons=[new(){Episodes=[ep]}]};
            if(mode=="ignored")state.IgnoredPaths.Add(path);
            if(mode=="parked")ep.DetachedVersions=[new(new(){Path=path,Fingerprint="same"},false)];
            var before=JsonSerializer.Serialize(state);
            if(mode is "same-id" or "missing-id"){
                check(Refused(()=>LibraryScanner.Detach(state,b))&&before==JsonSerializer.Serialize(state),
                    "duplicate path rejects ambiguous identity "+mode);
                continue;
            }
            LibraryScanner.Detach(state,b);
            check(ep.Files.Single()==a&&new MediaPathClaims(state).Conflicted(path)==(mode!="normal"),
                "duplicate path respects other reservations "+mode);
        }
        var empty=new LibraryState{Seasons=[new(){Episodes=[new(){Files=[new(),new()]}]}]};
        check(!MediaPathClaims.Duplicate(empty,"")&&MediaPathClaims.MarkConflicts(empty)==0,
            "empty historical paths are not duplicate owners");
    }
}
