using AnimeDesk;
using Microsoft.Data.Sqlite;

internal static class GalleryPictureChecks
{
    static readonly byte[] Png=Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

    internal static async Task Run(string tmp,Action<bool,string> check)
    {
        string folder=Directory.CreateDirectory(Path.Combine(tmp,"gallery-picture")).FullName;
        string profile=Path.Combine(folder,"profile");
        string source=Path.Combine(folder,"source.png");
        File.WriteAllBytes(source,Png);
        var row=new Capture{Path="shots/managed.png",Imported=true,SeasonId="series",EpisodeId="episode",
            FileId="version",Favorite=true,AlbumIds=["album"]};
        var item=GalleryItem.Of(row);
        string original=GalleryPaths.Resolve(profile,"",item.Path);
        string shots=Directory.CreateDirectory(Path.GetDirectoryName(original)!).FullName;
        void Verify(bool ok,string name)=>check(ok,"gallery picture "+name);
        bool OnlyOriginal()=>Directory.GetFiles(shots,"*",SearchOption.AllDirectories).SequenceEqual([original]);
        async Task Reject<T>(Func<Task> action,string name) where T:Exception
        {
            try{await action();Verify(false,name);}
            catch(T){Verify(true,name);}
        }
        using(var db=new Store(profile)){
            var state=new LibraryState{Captures=[row]};
            state.Gallery.Albums.Add(new("album","Test"));
            db.Save(state);
            var archive=new GalleryArchive(state.Captures,()=>db.Save(state),state.Gallery);
            var files=new GalleryFiles(profile,archive);
            Verify(files.Inspect(item)==GalleryPicture.Missing,"absent");
            foreach(byte[] bytes in new[]{Array.Empty<byte>(),Png[..24]}){
                File.WriteAllBytes(original,bytes);
                Verify(files.Inspect(item)==GalleryPicture.Damaged,"empty or truncated PNG length "+bytes.Length);
            }
            File.WriteAllBytes(original,Png);
            var broken=new GalleryFiles(profile,archive,_=>throw new FormatException("decoder rejected image"));
            Verify(broken.Inspect(item)==GalleryPicture.Damaged,"decoder failure after valid header");
            async Task Protected(GalleryFiles reader,GalleryPicture expected)
            {
                Verify(reader.Inspect(item)==expected,"inspect "+expected);
                await Reject<IOException>(()=>reader.RelinkAsync(item,source),"relink denied "+expected);
                await Reject<IOException>(()=>reader.ForgetMissingAsync(item),"forget denied "+expected);
                Verify(!reader.Busy&&archive.IsCurrent(item)&&OnlyOriginal(),"protected "+expected);
            }
            using(var held=File.Open(original,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                await Protected(files,GalleryPicture.Locked);
            await Protected(new(profile,archive,_=>throw new UnauthorizedAccessException()),GalleryPicture.Denied);
            await Protected(new(profile,archive,_=>throw new IOException()),GalleryPicture.Unreadable);
            await Protected(files,GalleryPicture.Available);

            File.Delete(original);
            var restored=new GalleryFiles(profile,archive,_=>{
                if(!File.Exists(original))File.WriteAllBytes(original,Png);
            });
            await Reject<IOException>(()=>restored.RelinkAsync(item,source),"original returns while validating new copy");
            Verify(OnlyOriginal()&&archive.IsCurrent(item)&&files.Inspect(item)==GalleryPicture.Available,
                "original retained and draft rolled back");
            File.WriteAllBytes(original,[]);
            using(var cancel=new CancellationTokenSource()){
                var stopped=new GalleryFiles(profile,archive,_=>cancel.Cancel());
                await Reject<OperationCanceledException>(()=>stopped.RelinkAsync(item,source,cancel.Token),"cancel after copy");
                await Reject<OperationCanceledException>(()=>files.ForgetMissingAsync(item,cancel.Token),"cancel removal");
                Verify(!stopped.Busy&&!files.Busy&&OnlyOriginal()&&archive.IsCurrent(item),"cancel releases staged files");
            }
            using(var sql=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=Path.Combine(profile,"library.sqlite3"),Pooling=false}.ToString())){
                sql.Open();
                using var command=sql.CreateCommand();
                command.CommandText="CREATE TRIGGER refuse_relink BEFORE UPDATE ON records WHEN NEW.kind='capture' "+
                    "BEGIN SELECT RAISE(ABORT,'relink failed'); END";
                command.ExecuteNonQuery();
                await Reject<SqliteException>(()=>files.RelinkAsync(item,source),"SQLite transaction interrupted");
                command.CommandText="DROP TRIGGER refuse_relink";
                command.ExecuteNonQuery();
            }
            Verify(OnlyOriginal()&&archive.IsCurrent(item)&&!files.Busy,"rollback restored location");
            state.Prefs.Offline=true;
            db.Save(state);
        }
        using(var db=new Store(profile)){
            var state=db.Load();
            var archive=new GalleryArchive(state.Captures,()=>db.Save(state),state.Gallery);
            var files=new GalleryFiles(profile,archive);
            Verify(state.Prefs.Offline&&archive.IsCurrent(item)&&files.Inspect(item)==GalleryPicture.Damaged,
                "unrelated save and reopen do not revive rejected relink");
            await files.RelinkAsync(item,source);
        }
        using(var db=new Store(profile)){
            var state=db.Load();
            var archive=new GalleryArchive(state.Captures,()=>db.Save(state),state.Gallery);
            var files=new GalleryFiles(profile,archive);
            var current=archive.All().Single();
            string resolved=GalleryPaths.Resolve(profile,current.StorageRoot,current.Path);
            Verify(current.Id==item.Id&&current.Path!=item.Path&&current.Favorite&&current.Imported&&
                current.AlbumIds.SequenceEqual(item.AlbumIds)&&current.SeasonId==item.SeasonId&&
                current.EpisodeId==item.EpisodeId&&current.FileId==item.FileId&&
                files.Inspect(current)==GalleryPicture.Available&&File.ReadAllBytes(resolved).SequenceEqual(Png),
                "retry restores one original and preserves links");
            await files.ImportAsync([source]);
            var other=archive.All().Single(i=>i.Id!=current.Id);
            File.WriteAllBytes(resolved,Png[..24]);
            await files.ForgetMissingAsync(current);
            using var reopened=new Store(profile);
            Verify(reopened.Load().Captures.Single().Id==other.Id&&files.Inspect(other)==GalleryPicture.Available&&
                File.ReadAllBytes(resolved).SequenceEqual(Png[..24])&&new FileInfo(original).Length==0&&
                File.ReadAllBytes(source).SequenceEqual(Png),"forget only the damaged row and preserve every file");
        }
        Console.WriteLine("PASS gallery picture inspection, relink, cancellation and SQLite recovery");
    }
}
