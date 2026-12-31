using System.IO.Compression;
using AnimeDesk;
using Microsoft.Data.Sqlite;

internal static class GalleryFileChecks
{
    static readonly byte[] Png=Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

    internal static async Task Run(string tmp,Action<bool,string> check)
    {
        string folder=Directory.CreateDirectory(Path.Combine(tmp,"gallery-files")).FullName;
        string profile=Path.Combine(folder,"profile"),external=Directory.CreateDirectory(Path.Combine(folder,"chosen")).FullName;
        string input=Path.Combine(folder,"source.png"),bad=Path.Combine(folder,"bad.png");
        File.WriteAllBytes(input,Png);
        File.WriteAllText(bad,"not a picture");
        void Verify(bool ok,string name)=>check(ok,"gallery files "+name);
        async Task Fails<T>(Func<Task> work,string name) where T:Exception
        {
            try{await work();Verify(false,name);}
            catch(T){Verify(true,name);}
        }
        using var db=new Store(profile);
        var state=new LibraryState();
        db.Save(state);
        var archive=new GalleryArchive(state.Captures,()=>db.Save(state),state.Gallery);
        var files=new GalleryFiles(profile,archive);
        string Location(GalleryItem item)=>GalleryPaths.Resolve(profile,item.StorageRoot,item.Path);
        string[] Pictures()=>Directory.Exists(Path.Combine(profile,"shots"))
            ?Directory.GetFiles(Path.Combine(profile,"shots"),"*",SearchOption.AllDirectories):[];
        foreach(var path in new[]{"../source.png","shots/../source.png","images/a.png","shots/CON.png","shots/a.mkv",
            "shots/a.png:stream.png","shots/folder./a.png","shots//a.png",input,@"\\server\share\a.png"})
            Verify(GalleryPaths.TryResolve(profile,"",path)==null,"unsafe path denied");
        Verify(GalleryPaths.Resolve(profile,"",@"shots\old.png")==Path.Combine(profile,"shots","old.png"),"legacy path");
        Verify(GalleryPaths.Shots(profile,external)==Path.Combine(external,"YumeCream","shots"),"dedicated directory");

        var scratch=Directory.CreateDirectory(Path.Combine(folder,"independent")).FullName;
        var pending=new GalleryCopies(scratch,"",CancellationToken.None);
        var changed=GalleryPaths.Resolve(scratch,"",pending.Publish(input));
        File.WriteAllText(changed,"external change");
        await Fails<IOException>(()=>Task.Run(pending.Rollback),"rollback detects changed copy");
        Verify(File.ReadAllText(changed)=="external change","rollback never deletes modified copy");
        await Fails<InvalidDataException>(()=>files.ImportAsync([input,bad]),"bad input aborts batch");
        await Fails<OperationCanceledException>(()=>files.ImportAsync([input],new(true)),"cancel import");
        using(var cancel=new CancellationTokenSource()){
            var interrupted=new GalleryFiles(profile,archive,_=>cancel.Cancel());
            await Fails<OperationCanceledException>(()=>interrupted.ImportAsync([input],cancel.Token),
                "cancel before publishing staged bytes");
        }
        var noSpace=new GalleryFiles(profile,archive,_=>throw new IOException("simulated disk full",unchecked((int)0x80070070)));
        await Fails<IOException>(()=>noSpace.ImportAsync([input]),"disk fault after staging");
        Verify(Pictures().Length==0&&state.Captures.Count==0&&!files.Busy,"failed imports do not leak files");
        await files.ImportAsync([input]);
        var local=archive.All().Single();
        string old=Location(local);
        Verify(local.Imported&&old!=input&&File.ReadAllBytes(old).SequenceEqual(Png),"copy external picture");
        using(var held=File.Open(old,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
            await Fails<IOException>(()=>files.MoveAsync(external,true),"locked source aborts migration");
            Verify(archive.StorageRoot==""&&Location(archive.All().Single())==old,"lock does not change settings");
        }
        void FailSaves(bool fail)
        {
            using var conn=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=Path.Combine(profile,"library.sqlite3"),Pooling=false}.ToString());
            conn.Open();
            using var cmd=conn.CreateCommand();
            cmd.CommandText=fail
                ?"CREATE TRIGGER gallery_fault BEFORE UPDATE ON records BEGIN SELECT RAISE(ABORT,'gallery fault'); END"
                :"DROP TRIGGER gallery_fault";
            cmd.ExecuteNonQuery();
        }
        FailSaves(true);
        await Fails<SqliteException>(()=>files.MoveAsync(external,true),"SQLite failure aborts migration");
        FailSaves(false);
        state.Prefs.Offline=true;
        db.Save(state);
        using(var other=new Store(profile)){
            var read=other.Load();
            Verify(read.Gallery.StorageRoot==""&&read.Gallery.RetainedCopies.Count==0&&
                read.Captures.Single().StorageRoot==""&&File.Exists(old),
                "migration rollback survives unrelated save and restart");
        }
        await files.MoveAsync(external,true);
        var moved=archive.All().Single();
        string current=Location(moved);
        Verify(moved.Id==local.Id&&archive.StorageRoot==external&&current!=old&&File.Exists(old)&&
            File.ReadAllBytes(current).SequenceEqual(Png),"migration verifies copy and retains original");
        string unmanaged=Path.Combine(Path.GetDirectoryName(current)!,"unmanaged.png");
        File.WriteAllBytes(unmanaged,[9]);
        await VerifyBackup(folder,external,current,db,state,Verify);

        File.Move(current,current+".gone");
        await Fails<InvalidOperationException>(()=>files.RelinkAsync(moved,input),"reject stale selection after changes");
        await files.RelinkAsync(archive.All().Single(),input);
        var replacement=archive.All().Single();
        Verify(replacement.Id==moved.Id&&File.ReadAllBytes(Location(replacement)).SequenceEqual(Png),
            "relocation keeps identity and copies, never claims the source");
        await files.ImportAsync([input]);
        var both=archive.All();
        using(var held=File.Open(Location(both[1]),FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
            int count=Pictures().Length;
            await Fails<IOException>(()=>files.MoveAsync("",true),"interruption after the first file");
            Verify(archive.StorageRoot==external&&Pictures().Length==count&&both.All(archive.IsCurrent),
                "partial migration removes unpublished copies");
        }
        var unavailable=new GalleryFiles(profile,archive,_=>{},_=>throw new IOException("no bin"));
        await Fails<IOException>(()=>unavailable.DeleteAsync(both),"no permanent deletion fallback");
        Verify(both.All(i=>File.ReadAllBytes(Location(i)).SequenceEqual(Png))&&archive.All().Count==2,
            "unavailable bin preserves every file and record");
        // No real Recycle Bin interaction. Model a successful shell move followed by failure.
        int recycled=0;
        bool stop=true;
        var bin=new GalleryFiles(profile,archive,_=>{},path=>{
            if(++recycled==2&&stop)throw new IOException("simulated unavailable bin");
            File.Move(path,Path.Combine(folder,"trash-"+recycled));
        });
        await Fails<IOException>(()=>bin.DeleteAsync(both),"partial recycle failure");
        Verify(both.All(i=>File.ReadAllBytes(Location(i)).SequenceEqual(Png))&&archive.All().Count==2,
            "partial recycle restores files, keeps records");
        stop=false;
        using(var conn=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=Path.Combine(profile,"library.sqlite3"),Pooling=false}.ToString())){
            conn.Open();
            using var cmd=conn.CreateCommand();
            cmd.CommandText="CREATE TRIGGER no_delete BEFORE DELETE ON records BEGIN SELECT RAISE(ABORT,'delete fault'); END";
            cmd.ExecuteNonQuery();
            await Fails<SqliteException>(()=>bin.DeleteAsync(both),"save fault after recycle");
            cmd.CommandText="DROP TRIGGER no_delete";
            cmd.ExecuteNonQuery();
        }
        state.Prefs.Offline=false;
        db.Save(state);
        using(var other=new Store(profile))Verify(other.Load().Captures.Count==2&&both.All(i=>File.Exists(Location(i))),
            "failed deletion restored files and rows after restart");
        await bin.DeleteAsync([both[0]]);
        Verify(!File.Exists(Location(both[0]))&&archive.All().Count==1&&File.Exists(unmanaged),
            "recycle removes selected record only");
        archive.Relocate([(both[1],both[1].StorageRoot,"shots/gallery/absent.png")]);
        await files.ForgetMissingAsync(archive.All().Single());
        Verify(archive.All().Count==0&&File.Exists(unmanaged)&&File.Exists(Location(both[1]))&&File.ReadAllBytes(input).SequenceEqual(Png),
            "forget missing never deletes the source");
        await MultipleRoots(folder,Verify);
        await MissingOriginals(folder,Verify);
        await GalleryMigrationChecks.Run(folder,Png,Verify);
        Console.WriteLine("PASS gallery paths, import, relocation, simulated recycling, SQLite rollback and backup");
    }

    static async Task MissingOriginals(string folder,Action<bool,string> check)
    {
        string root=Path.Combine(folder,"local-originals");
        string target=Directory.CreateDirectory(Path.Combine(folder,"protected")).FullName;
        string original=Path.Combine(Directory.CreateDirectory(Path.Combine(root,"shots")).FullName,"art.png");
        string complete=Path.Combine(folder,"complete.zip");
        using var db=new Store(root);
        var shot=new Capture{Path=@"shots\Art.png",Favorite=true};
        var state=new LibraryState{Captures=[shot]};
        db.Save(state);
        File.WriteAllBytes(original,Png);
        db.Backup(complete);
        await db.BackupBeforeChangeAsync(target,true);
        string protectedCopy=Directory.GetFiles(target,"*.zip").Single();
        var before=File.ReadAllBytes(complete);
        var registered=shot.Path;
        shot.Path=@"shots\Missing.png";
        db.Save(state);
        bool refused=false;
        try{db.Backup(complete);}catch(IOException){refused=true;}
        check(refused&&before.SequenceEqual(File.ReadAllBytes(complete)),"missing local original cannot replace a complete backup");
        string partial=Path.Combine(folder,"partial.zip");
        check(!db.Backup(partial,beforeExtras:false),"incomplete manual backup signals a warning");
        check(db.Preview(partial).Contains("1 张失联"),"new snapshot discloses missing local originals");
        // The old manifest had neither a gallery bucket nor a list of gaps.
        using(var zip=ZipFile.Open(partial,ZipArchiveMode.Update)){
            var entry=zip.GetEntry("manifest.json")!;
            System.Text.Json.Nodes.JsonObject manifest;
            using(var input=entry.Open())manifest=System.Text.Json.Nodes.JsonNode.Parse(input)!.AsObject();
            check(manifest["MissingPictures"]?.AsArray().Count==1,"record the missing asset only once");
            manifest.Remove("MissingPictures");
            manifest.Remove("GalleryBucket");
            entry.Delete();
            using var output=zip.CreateEntry("manifest.json").Open();
            System.Text.Json.JsonSerializer.Serialize(output,manifest);
        }
        check(db.Preview(partial).Contains("1 张失联"),"legacy archive preview infers missing local original");
        using(var other=new Store(Path.Combine(folder,"partial-read"))){
            var row=other.Restore(partial).Captures.Single();
            check(row.Id==shot.Id&&row.Favorite&&row.Path==shot.Path,"missing local original retains its identity");
        }
        for(int i=0;i<4;i++)await db.BackupBeforeChangeAsync(target,true);
        check(File.Exists(protectedCopy)&&Directory.GetFiles(target,"*.zip").Length==4,
            "bounded incomplete recovery points never evict the last complete one");
        bool dailyRefused=false;
        string daily=Path.Combine(folder,"daily");
        try{db.AutoBackup(daily);}catch(IOException){dailyRefused=true;}
        check(dailyRefused&&Directory.GetFiles(daily,"*.zip").Length==0,"no partial daily backup blocks a later retry");
        shot.Path=registered;
        db.Save(state);
        db.AutoBackup(daily);
        check(!db.Preview(Directory.GetFiles(daily,"*.zip").Single()).Contains("失联"),"complete daily retry uses normalized path");
    }

    static async Task MultipleRoots(string folder,Action<bool,string> check)
    {
        string home=Path.Combine(folder,"mixed");
        using var db=new Store(home);
        var state=new LibraryState();
        const string relative="shots/same.png";
        string[] roots=["",Path.Combine(folder,"A"),Path.Combine(folder,"B")];
        for(int i=0;i<roots.Length;i++){
            string path=GalleryPaths.Resolve(home,roots[i],relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path,[..Png,(byte)i]);
            state.Captures.Add(new(){Path=relative,StorageRoot=roots[i],SeasonId="s",EpisodeId="e",FileId="f"});
        }
        var gallery=new GalleryArchive(state.Captures,()=>db.Save(state),state.Gallery);
        var files=new GalleryFiles(home,gallery);
        await files.MoveAsync(roots[2],false);
        check(roots.SequenceEqual(state.Captures.Select(x=>x.StorageRoot)),"new location alone never reassigns old files");
        var thumbs=Directory.CreateDirectory(Path.Combine(home,"gallery-thumbnails")).FullName;
        File.WriteAllBytes(Path.Combine(thumbs,"v1-test.thumb"),Png);
        string zip=Path.Combine(folder,"mixed.zip");
        db.Backup(zip);
        using(var read=ZipFile.OpenRead(zip))check(read.Entries.Count(e=>e.Name.EndsWith(".png"))==3&&
            !read.Entries.Any(e=>e.Name.EndsWith(".thumb")),"three roots backed up once each, no thumbnails");
        var target=Path.Combine(folder,"combined");
        using var restored=new Store(target);
        var data=restored.Restore(zip);
        check(data.Captures.Count==3&&data.Captures.All(c=>c.StorageRoot=="")&&data.Captures.Select(c=>c.Path).Distinct().Count()==3,
            "same names on different roots do not collide");
        for(int i=0;i<roots.Length;i++){
            var shot=data.Captures.Single(c=>c.Id==state.Captures[i].Id);
            check(File.ReadAllBytes(GalleryPaths.Resolve(target,"",shot.Path))[^1]==i,"same-name restored by ID");
        }
    }

    static async Task VerifyBackup(string folder,string external,string current,Store db,
        LibraryState state,Action<bool,string> check)
    {
        state.Gallery.Albums.Add(new(){Id="album",Name="Test"});
        var row=state.Captures.Single();
        row.AlbumIds=["album"];
        row.Favorite=true;
        row.GroupId="group";
        row.SeasonId="series";
        db.Save(state);
        string zip=Path.Combine(folder,"gallery.zip");
        await Task.Run(()=>db.Backup(zip));
        using(var read=ZipFile.OpenRead(zip))check(!read.Entries.Any(e=>e.Name=="unmanaged.png"),
            "backup reads only registered external assets");
        string target=Path.Combine(folder,"restored");
        string offline=external+"-offline";
        Directory.Move(external,offline);
        try{
            var snapshot=File.ReadAllBytes(zip);
            bool failed=false;
            try{db.Backup(zip);}catch(IOException){failed=true;}
            check(failed&&File.ReadAllBytes(zip).SequenceEqual(snapshot),"offline backup cannot replace a complete copy");
            string protection=Path.Combine(folder,"offline-protection");
            await db.BackupBeforeChangeAsync(protection,false);
            check(db.Preview(Directory.GetFiles(protection,"*.zip").Single()).Contains("1 张失联"),
                "offline original permits an explicitly incomplete recovery point before editing");
            using(var restored=new Store(target)){
                restored.Save(state);
                var result=restored.Restore(zip);
                check(!Directory.Exists(external)&&result.Gallery.StorageRoot==""&&result.Gallery.RestoredRoot==external,
                    "restore resets location without touching disconnected storage");
                var beforeOffline=Directory.GetFiles(Path.Combine(target,"backups"),"恢复前-*.zip").Single();
                using var fallback=new Store(Path.Combine(folder,"offline-fallback"));
                check(fallback.Preview(beforeOffline).Contains("失联")&&fallback.Restore(beforeOffline).Captures.Single().Id==row.Id,
                    "unavailable originals remain explicitly missing in pre-restore snapshot");
            }
            using var reopened=new Store(target);
            var data=reopened.Load();
            var picture=data.Captures.Single();
            check(data.Gallery.Albums.Single().Id=="album"&&picture.Id==row.Id&&picture.Imported&&
                picture.StorageRoot==""&&picture.AlbumIds.SequenceEqual(["album"])&&picture.Favorite&&
                picture.GroupId=="group"&&picture.SeasonId=="series"&&
                File.ReadAllBytes(GalleryPaths.Resolve(target,"",picture.Path)).SequenceEqual(Png),
                "restore preserves group, album, original bytes and identity across restart");
        }finally{Directory.Move(offline,external);}
        string before=Path.Combine(folder,"before.zip");
        string alternate=Path.Combine(folder,"alternate");
        using var beforeStore=new Store(alternate);
        beforeStore.Save(state);
        beforeStore.Restore(zip);
        File.Copy(Directory.GetFiles(Path.Combine(alternate,"backups"),"恢复前-*.zip").Single(),before);
        check(File.Exists(current)&&beforeStore.Preview(before).Contains("1 张截图"),"restore snapshot preserves custom directory");
    }
}
