using AnimeDesk;
using Microsoft.Data.Sqlite;

internal static class GalleryArchiveDeleteChecks
{
    static readonly byte[] Png=Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

    internal static async Task Run(string tmp,Action<bool,string> check)
    {
        foreach(bool recycled in new[]{true,false})
            await Interrupted(Path.Combine(tmp,"archive-delete-"+recycled),recycled,check);
        await LatePlan(Path.Combine(tmp,"archive-delete-late"),check);
        Console.WriteLine("PASS gallery archive removal during pending recovery and protected edits");
    }

    static bool Blocked(Action attempt)
    {
        try{attempt();return false;}
        catch(InvalidOperationException){return true;}
    }

    static async Task Interrupted(string folder,bool recycled,Action<bool,string> check)
    {
        string profile=Path.Combine(folder,"profile");
        string external=Directory.CreateDirectory(Path.Combine(folder,"disk")).FullName;
        string backups=Path.Combine(folder,"snapshots");
        var a=new Season{Name="Same"};
        var b=new Season{Name="Same"};
        var first=new Capture{SeasonId=a.Id,StorageRoot=external,Path="shots/a.png",Favorite=true,AlbumIds=["album"]};
        var second=new Capture{SeasonId=a.Id,Path="shots/other.png"};
        var unrelated=new Capture{SeasonId=b.Id,Path="shots/b.png"};
        string Location(Capture row)=>GalleryPaths.Resolve(profile,row.StorageRoot,row.Path);
        string path=Location(first);
        var state=new LibraryState{Seasons=[a,b],Captures=[first,second,unrelated],
            History=[new(){SeasonId=a.Id,Position=84},new(){SeasonId=b.Id,Position=17}]};
        state.Gallery.Albums.Add(new("album","Test"));
        foreach(var row in state.Captures){
            Directory.CreateDirectory(Path.GetDirectoryName(Location(row))!);
            File.WriteAllBytes(Location(row),Png);
        }
        using(var db=new Store(profile)){
            var gallery=new GalleryArchive(state.Captures,()=>db.Save(state),state.Gallery);
            gallery.EnsureCaptureIds();
            var copies=new GalleryCopies(profile,"",default);
            copies.Preserve(gallery.ForSeason(a.Id).ToArray(),gallery.DeleteReceipt);
            if(recycled)copies.Recycle(file=>File.Move(file,file+".mock-bin"));
        }
        Directory.Move(external,external+"-offline");
        using(var db=new Store(profile)){
            var current=db.Load();
            var gallery=new GalleryArchive(current.Captures,()=>db.Save(current),current.Gallery);
            int writes=0;
            var edits=new ArchiveEdits(current,()=>{writes++;db.Save(current);},id=>GalleryFiles.RequireRelease(profile,gallery,id));
            var owner=current.Seasons.Single(s=>s.Id==a.Id);
            var other=current.Seasons.Single(s=>s.Id==b.Id);
            bool offline=false;
            try{await GalleryFiles.RecoverAsync(profile,gallery);}catch(IOException){offline=true;}
            check(offline&&GalleryRecovery.Pending(profile)&&File.ReadAllBytes(Location(second)).SequenceEqual(Png),
                "archive offline plan keeps available directory usable");
            check(Blocked(()=>edits.RequireDelete(owner))&&!Directory.Exists(backups),
                "archive owner blocked before protective backup");
            // Even callers with a completed snapshot must revalidate at commit.
            await db.BackupBeforeChangeAsync(backups,false);
            bool blocked=Blocked(()=>edits.Delete(owner));
            check(blocked&&writes==0&&current.Seasons.Count==2&&current.Captures.Count==3&&current.History.Count==2&&
                Directory.GetFiles(backups,"*.zip").Length==1,"archive blocked after incomplete protective snapshot");
            edits.RequireDelete(other);
            await db.BackupBeforeChangeAsync(backups,false);
            edits.Delete(other);
            check(writes==1&&current.Seasons.Single()==owner&&current.History.Single().Position==84&&
                current.Captures.Count==2&&File.Exists(Location(unrelated))&&GalleryRecovery.Pending(profile),
                "archive unrelated namesake can be removed and keeps its picture on disk");
            current.Prefs.Offline=true;
            db.Save(current);
        }
        Directory.Move(external+"-offline",external);
        using(var db=new Store(profile)){
            var current=db.Load();
            var gallery=new GalleryArchive(current.Captures,()=>db.Save(current),current.Gallery);
            var restored=current.Captures.Single(c=>c.Id==first.Id);
            check(current.Prefs.Offline&&current.Seasons.Single().Id==a.Id&&current.Captures.Count==2&&
                restored.Favorite&&restored.AlbumIds.SequenceEqual(["album"])&&restored.SeasonId==a.Id&&
                current.History.Single().SeasonId==a.Id&&current.History.Single().Position==84&&File.Exists(path)!=recycled,
                "archive rejected removal stays rejected across unrelated saves and restart");
            var files=new GalleryFiles(profile,gallery,_=>{},file=>File.Move(file,file+".retry-bin"));
            var result=await files.RecoverAsync();
            check(result==GalleryRecoveryResult.Completed&&File.ReadAllBytes(path).SequenceEqual(Png)&&
                await files.RecoverAsync()==GalleryRecoveryResult.None&&!files.RecoveryPending,
                $"archive interrupted recycled={recycled} recovered={result} original={File.Exists(path)}");
            string source=Path.Combine(folder,"relocated.png");
            File.Move(path,source);
            await files.RelinkAsync(gallery.All().Single(item=>item.Id==first.Id),source);
            await files.MoveAsync(external,true);
            await files.DeleteAsync([gallery.All().Single(item=>item.Id==second.Id)]);
            var active=gallery.All().Single();
            check(active.Id==first.Id&&active.Favorite&&active.StorageRoot==external&&File.ReadAllBytes(source).SequenceEqual(Png)&&
                File.ReadAllBytes(GalleryPaths.Resolve(profile,external,active.Path)).SequenceEqual(Png)&&
                !files.RecoveryPending,"archive recovery unlocks relink, migration and simulated recycling");
            var edits=new ArchiveEdits(current,()=>db.Save(current),id=>GalleryFiles.RequireRelease(profile,gallery,id));
            var owner=current.Seasons.Single();
            edits.RequireDelete(owner);
            await db.BackupBeforeChangeAsync(backups,false);
            edits.Delete(owner);
            using var reopened=new Store(profile);
            var final=reopened.Load();
            check(final.Seasons.Count==0&&final.History.Count==0&&final.Captures.Count==0&&
                File.Exists(GalleryPaths.Resolve(profile,external,active.Path))&&File.Exists(Location(unrelated)),
                "archive explicit retry clears records only");
        }
    }

    static async Task LatePlan(string folder,Action<bool,string> check)
    {
        string profile=Path.Combine(folder,"profile");
        string backups=Path.Combine(folder,"snapshots");
        var season=new Season{Name="Late"};
        var row=new Capture{SeasonId=season.Id,Path="shots/frame.png"};
        string path=GalleryPaths.Resolve(profile,"",row.Path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path,Png);
        using(var db=new Store(profile)){
            var state=new LibraryState{Seasons=[season],Captures=[row],History=[new(){SeasonId=season.Id,Position=84}]};
            var gallery=new GalleryArchive(state.Captures,()=>db.Save(state),state.Gallery);
            gallery.EnsureCaptureIds();
            var edits=new ArchiveEdits(state,()=>db.Save(state),id=>GalleryFiles.RequireRelease(profile,gallery,id));
            check(Blocked(()=>new ArchiveEdits(state,()=>{}).Delete(season))&&state.Captures.Single()==row,
                "archive with picture references requires an explicit release check");
            var duplicate=new Season{Id=season.Id};
            state.Seasons.Add(duplicate);
            check(Blocked(()=>edits.Delete(season))&&state.Captures.Single()==row,
                "archive ambiguous season ID cannot release the other season's pictures");
            state.Seasons.Remove(duplicate);
            edits.RequireDelete(season);
            bool cancelled=false;
            try{await db.BackupBeforeChangeAsync(backups,false,new(true));}catch(OperationCanceledException){cancelled=true;}
            check(cancelled&&!Directory.Exists(backups)&&state.Captures.Single()==row&&!GalleryRecovery.Pending(profile),
                "archive cancelled backup does not remove records or create a plan");
            edits.RequireDelete(season);
            var snapshot=db.BackupBeforeChangeAsync(backups,false);
            _=GalleryRecovery.Begin(profile,gallery.DeleteReceipt,gallery.All(),default);
            await snapshot;
            check(Blocked(()=>edits.Delete(season))&&state.Captures.Single()==row&&state.Seasons.Single()==season,
                "archive commit checks a plan published after preflight");
            var journal=Path.Combine(profile,".gallery-delete.json");
            using(var held=File.Open(journal,FileMode.Open,FileAccess.Read,FileShare.None))
                check(Blocked(()=>edits.RequireDelete(season))&&Blocked(()=>edits.Delete(season)),
                    "archive unreadable journal refuses deletion");
            check(await GalleryFiles.RecoverAsync(profile,gallery)==GalleryRecoveryResult.Completed&&File.Exists(path),
                "archive unreadable journal remains intact and retryable");
            edits.RequireDelete(season);
            await db.BackupBeforeChangeAsync(backups,false);
            using(var sql=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=Path.Combine(profile,"library.sqlite3"),Pooling=false}.ToString())){
                sql.Open();
                using var command=sql.CreateCommand();
                command.CommandText="CREATE TRIGGER archive_fault BEFORE DELETE ON records WHEN OLD.kind='season' "+
                    "BEGIN SELECT RAISE(ABORT,'archive write failed'); END";
                command.ExecuteNonQuery();
                bool failed=false;
                try{edits.Delete(season);}catch(SqliteException){failed=true;}
                check(failed&&state.Seasons.Single()==season&&state.Captures.Single()==row&&state.History.Single().Position==84,
                    "archive write failure restores the same records");
                command.CommandText="DROP TRIGGER archive_fault";
                command.ExecuteNonQuery();
            }
            state.Prefs.Offline=true;
            db.Save(state);
        }
        using(var db=new Store(profile)){
            var state=db.Load();
            check(state.Prefs.Offline&&state.Seasons.Single().Id==season.Id&&state.Captures.Single().Id==row.Id&&
                state.History.Single().Position==84&&!GalleryRecovery.Pending(profile),
                "archive failed write remains rolled back after unrelated save and restart");
            var gallery=new GalleryArchive(state.Captures,()=>db.Save(state),state.Gallery);
            var edits=new ArchiveEdits(state,()=>db.Save(state),id=>GalleryFiles.RequireRelease(profile,gallery,id));
            var retry=state.Seasons.Single();
            edits.RequireDelete(retry);
            await db.BackupBeforeChangeAsync(backups,false);
            edits.Delete(retry);
            check(db.Load().Seasons.Count==0&&File.ReadAllBytes(path).SequenceEqual(Png),
                "archive retry after SQLite rollback changes only the intended records");
        }
    }
}
