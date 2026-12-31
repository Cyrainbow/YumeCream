using System.IO.Compression;
using AnimeDesk;
using Microsoft.Data.Sqlite;

internal static class GalleryArtworkChecks
{
    static readonly byte[] Png=Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

    internal static async Task Run(string tmp,Action<bool,string> check)
    {
        foreach(string role in new[]{"background","cover","home","modern"})
            await Single(Path.Combine(tmp,"artwork-"+role),role,check);
        await Batch(Path.Combine(tmp,"artwork-batch"),check);
        await LateReference(Path.Combine(tmp,"artwork-late"),check);
        Console.WriteLine("PASS gallery artwork references, group deletion, backup and rollback");
    }

    static GalleryFiles Files(string profile,LibraryState state,GalleryArchive archive,Action<string> recycle)=>
        new(profile,archive,_=>{},recycle,()=>GalleryPaths.Artwork(profile,state.Seasons,state.Prefs.HeroImage));

    static void Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path,Png);
    }

    static bool Packed(string zip,string name)
    {
        using var input=ZipFile.OpenRead(zip);
        if(input.GetEntry(name) is not {} entry)return false;
        using var bytes=entry.Open();
        using var data=new MemoryStream();
        bytes.CopyTo(data);
        return data.ToArray().SequenceEqual(Png);
    }

    static async Task Single(string profile,string role,Action<bool,string> check)
    {
        var owner=new Season{Name="Same"};
        var other=new Season{Name="Same"};
        var capture=new Capture{SeasonId=owner.Id,Path="shots/art/frame.png",Favorite=true};
        string shot=GalleryPaths.Resolve(profile,"",capture.Path);
        string reference=role switch{
            "cover"=>@"SHOTS\art\FRAME.png",
            "home"=>"shots/ART/frame.png",
            "modern"=>"images/gallery-copy.png",
            _=>capture.Path
        };
        bool modern=role=="modern";
        string artwork=modern?Path.Combine(profile,reference):shot;
        Write(shot);
        if(modern)Write(artwork);
        int recycled=0;
        using(var db=new Store(profile)){
            var state=new LibraryState{Seasons=[owner,other],Captures=[capture]};
            void Save()=>db.Save(state);
            var gallery=new GalleryArchive(state.Captures,Save,state.Gallery);
            var edits=new ArchiveEdits(state,Save);
            var files=Files(profile,state,gallery,file=>{recycled++;File.Move(file,file+".mock-bin");});
            if(role=="home"){
                state.Prefs.Hero="指定图片";
                new ProfilePreferences(state.Prefs,Save).HomeImage(reference);
            }else if(role=="cover")edits.SetArtwork(other,reference,false);
            else edits.SetArtwork(owner,reference,true,true);
            await files.DeleteAsync(gallery.All());
        }
        using(var db=new Store(profile)){
            var data=db.Load();
            string referenceAfter=role switch{
                "cover"=>data.Seasons.Single(s=>s.Id==other.Id).Cover,
                "home"=>data.Prefs.HeroImage,
                _=>data.Seasons.Single(s=>s.Id==owner.Id).Background
            };
            check(data.Captures.Count==0&&referenceAfter==reference&&
                (role is "cover" or "home"||data.Prefs.HeroId==owner.Id),"artwork reference survives "+role);
            string zip=Path.Combine(profile,"ordinary.zip");
            db.Backup(zip);
            bool present=File.Exists(artwork)&&File.ReadAllBytes(artwork).SequenceEqual(Png);
            bool packed=Packed(zip,modern?reference:capture.Path);
            check(present&&packed&&recycled==(modern?1:0)&&File.Exists(shot)!=modern,
                $"artwork {role} present={present} packed={packed} recycled={recycled}");
        }
    }

    static async Task Batch(string folder,Action<bool,string> check)
    {
        string profile=Path.Combine(folder,"profile");
        string external=Path.Combine(folder,"disk");
        var season=new Season();
        string token=Guid.NewGuid().ToString("N");
        Capture Frame(bool subtitles)=>new(){
            GroupId=token,FileId="video",EpisodeId="episode",SeasonId=season.Id,Subtitles=subtitles,
            Path=subtitles?"shots/captioned.png":"shots/frame.png",Position=12,Favorite=true,AlbumIds=["album"]};
        var plain=Frame(false);
        var captions=Frame(true);
        var remote=new Capture{StorageRoot=external,Path=plain.Path,Imported=true};
        var spare=new Capture{Path="shots/other.png",Imported=true};
        var shared=new Capture{Path=@"SHOTS\other.png",Imported=true};
        string PathOf(Capture row)=>GalleryPaths.Resolve(profile,row.StorageRoot,row.Path);
        var state=new LibraryState{Seasons=[season],Captures=[plain,captions,remote,spare,shared]};
        state.Gallery.Albums.Add(new("album","Scenes"));
        foreach(var row in state.Captures)Write(PathOf(row));
        var bin=new List<string>();
        void Recycle(string source){bin.Add(source);File.Move(source,source+"."+Guid.NewGuid().ToString("N")+".mock-bin");}
        GalleryItem[] Selection(GalleryArchive archive,LibraryState data)
        {
            var pair=archive.Groups(data.Seasons).Single(g=>g.Id==token);
            return [..pair.Items,..archive.All().Where(item=>item.Id==remote.Id||item.Id==spare.Id)];
        }
        using(var db=new Store(profile)){
            void Save()=>db.Save(state);
            var gallery=new GalleryArchive(state.Captures,Save,state.Gallery);
            var files=Files(profile,state,gallery,Recycle);
            var selection=Selection(gallery,state);
            check(selection.Length==4,"artwork two frame versions and two other selected images");
            // The host may already be open when the user changes a cover.
            new ArchiveEdits(state,Save).SetArtwork(season,@"SHOTS\FRAME.png",false);
            using var sql=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=Path.Combine(profile,"library.sqlite3"),Pooling=false}.ToString());
            sql.Open();
            using var command=sql.CreateCommand();
            command.CommandText="CREATE TRIGGER refuse_delete BEFORE DELETE ON records WHEN OLD.kind='capture' "+
                "BEGIN SELECT RAISE(ABORT,'artwork failure'); END";
            command.ExecuteNonQuery();
            bool failed=false;
            try{await files.DeleteAsync(selection);}catch(SqliteException){failed=true;}
            check(failed&&!files.RecoveryPending&&state.Captures.Count==5&&
                state.Captures.All(row=>File.ReadAllBytes(PathOf(row)).SequenceEqual(Png))&&
                bin.Count==2&&bin.Contains(PathOf(captions))&&bin.Contains(PathOf(remote)),
                "artwork rollback protects the local cover and unselected duplicate throughout recycling");
            command.CommandText="DROP TRIGGER refuse_delete";
            command.ExecuteNonQuery();
            state.Prefs.Offline=true;
            Save();
        }
        using(var db=new Store(profile)){
            var data=db.Load();
            var gallery=new GalleryArchive(data.Captures,()=>db.Save(data),data.Gallery);
            var selected=Selection(gallery,data);
            check(data.Prefs.Offline&&data.Captures.Count==5&&selected.Count(item=>item.GroupId==token&&
                item.Favorite&&item.AlbumIds.SequenceEqual(["album"]))==2,"artwork group survives unrelated save and restart");
            bin.Clear();
            await Files(profile,data,gallery,Recycle).DeleteAsync(selected);
            check(bin.Count==2&&bin.Contains(PathOf(remote))&&bin.Contains(PathOf(captions))&&
                !File.Exists(PathOf(remote))&&!File.Exists(PathOf(captions))&&File.Exists(PathOf(plain))&&File.Exists(PathOf(shared)),
                "artwork batch distinguishes identical names and bytes on separate roots");
        }
        using(var db=new Store(profile)){
            var data=db.Load();
            string zip=Path.Combine(folder,"after.zip");
            db.Backup(zip);
            check(data.Captures.Single().Id==shared.Id&&data.Seasons.Single().Cover==season.Cover&&
                Packed(zip,plain.Path)&&Packed(zip,spare.Path)&&!Packed(zip,captions.Path),
                "artwork after retry retains only the referenced files in the archive");
            string destination=Path.Combine(folder,"restored");
            using var restored=new Store(destination);
            var cover=restored.Restore(zip).Seasons.Single().Cover;
            check(File.ReadAllBytes(Path.Combine(destination,cover)).SequenceEqual(Png),
                "artwork backup restores the exact legacy cover");
        }
    }

    static async Task LateReference(string profile,Action<bool,string> check)
    {
        var row=new Capture{Path="shots/late.png"};
        string path=GalleryPaths.Resolve(profile,"",row.Path);
        Write(path);
        using var db=new Store(profile);
        var state=new LibraryState{Captures=[row]};
        var archive=new GalleryArchive(state.Captures,()=>db.Save(state),state.Gallery);
        // Introduce a reference between the immutable selection and commit.
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume=new ManualResetEventSlim();
        var files=Files(profile,state,archive,file=>{
            File.Move(file,file+".mock-bin");
            started.SetResult();
            if(!resume.Wait(TimeSpan.FromSeconds(15)))throw new TimeoutException();
        });
        var deleting=files.DeleteAsync(archive.All());
        try{
            await started.Task.WaitAsync(TimeSpan.FromSeconds(15));
            new ProfilePreferences(state.Prefs,()=>db.Save(state)).HomeImage(row.Path);
        }finally{resume.Set();}
        bool stopped=false;
        try{await deleting;}catch(InvalidOperationException){stopped=true;}
        using var reopened=new Store(profile);
        var data=reopened.Load();
        check(stopped&&!files.RecoveryPending&&data.Captures.Single().Id==row.Id&&data.Prefs.HeroImage==row.Path&&
            File.ReadAllBytes(path).SequenceEqual(Png),"artwork new reference before commit rolls back recycling");
    }
}
