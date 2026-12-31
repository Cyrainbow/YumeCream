using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using AnimeDesk;

internal static class GalleryMigrationChecks
{
    static string[] Pictures(string zip)
    {
        using var read=ZipFile.OpenRead(zip);
        using var stream=read.GetEntry("manifest.json")!.Open();
        using var manifest=JsonDocument.Parse(stream);
        var map=manifest.RootElement.GetProperty("Files").Deserialize<Dictionary<string,string>>()!;
        var images=read.Entries.Where(e=>e.Name.EndsWith(".png")).ToArray();
        if(!map.Keys.ToHashSet().SetEquals(read.Entries.Select(e=>e.FullName).Where(n=>n!="manifest.json")))
            throw new Exception("gallery manifest differs from archive");
        foreach(var entry in images){
            using var file=entry.Open();
            if(Convert.ToHexString(SHA256.HashData(file))!=map[entry.FullName])throw new Exception("gallery image digest");
        }
        return images.Select(e=>e.FullName).ToArray();
    }

    internal static async Task Run(string parent,byte[] png,Action<bool,string> check)
    {
        string folder=Directory.CreateDirectory(Path.Combine(parent,"round-trip")).FullName;
        string root=Path.Combine(folder,"profile");
        string external=Directory.CreateDirectory(Path.Combine(folder,"custom")).FullName;
        string input=Path.Combine(folder,"source.png");
        File.WriteAllBytes(input,png);
        using var db=new Store(root);
        var state=new LibraryState();
        var archive=new GalleryArchive(state.Captures,()=>db.Save(state),state.Gallery);
        var files=new GalleryFiles(root,archive);
        await files.ImportAsync([input]);
        var first=archive.All().Single();
        string full=GalleryPaths.Resolve(root,"",first.Path);
        string Save(string label)
        {
            var file=Path.Combine(folder,label+".zip");
            db.Backup(file);
            return file;
        }
        var counts=new List<int>{Pictures(Save("initial")).Length};
        await files.MoveAsync(external,true);
        var moved=Save("out");
        counts.Add(Pictures(moved).Length);
        await files.MoveAsync("",true);
        counts.Add(Pictures(Save("in")).Length);
        string second=GalleryPaths.Resolve(root,"",archive.All().Single().Path);
        await files.MoveAsync(external,true);
        var current=archive.All().Single();
        var final=Save("again");
        counts.Add(Pictures(final).Length);
        check(counts.SequenceEqual([1,1,1,1]),"out/in/out expected 1/1/1/1 images, got "+string.Join('/',counts));
        check(current.Id==first.Id&&File.Exists(full)&&File.Exists(second),"retained originals stay on disk");
        var destination=Path.Combine(folder,"destination");
        using(var other=new Store(destination))other.Restore(final);
        using(var other=new Store(destination)){
            var row=other.Load().Captures.Single();
            check(row.Id==first.Id&&row.StorageRoot==""&&File.ReadAllBytes(GalleryPaths.Resolve(destination,"",row.Path)).SequenceEqual(png)
                &&Directory.GetFiles(Path.Combine(destination,"shots"),"*.png",SearchOption.AllDirectories).Length==1,
                "restore only the active original on another machine");
            // Reusing a former path on this machine cannot revive the prior machine's exclusions.
            string unknown=GalleryPaths.Resolve(destination,"",first.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(unknown)!);
            File.WriteAllBytes(unknown,png);
            var next=Path.Combine(folder,"unknown.zip");
            other.Backup(next);
            check(Pictures(next).Length==2,"restored profile preserves a same-path unknown image");
        }
        File.Move(GalleryPaths.Resolve(root,current.StorageRoot,current.Path),Path.Combine(folder,"elsewhere.png"));
        bool blocked=false;
        try{db.Backup(final);}catch(IOException){blocked=true;}
        check(blocked&&Pictures(final).Length==1,"retained files do not stand in for a missing original");
        await files.ForgetMissingAsync(current);
        using(var reopened=new Store(root)){
            var forgotten=Path.Combine(folder,"forgotten.zip");
            reopened.Backup(forgotten);
            check(reopened.Load().Captures.Count==0&&Pictures(forgotten).Length==0,"forgotten image never returns as a loose copy");
        }
        var edited=png.ToArray();
        edited[^1]^=1;
        File.WriteAllBytes(full,edited);
        var unknownFile=Path.Combine(root,"shots","old.png");
        File.WriteAllBytes(unknownFile,png);
        check(Pictures(Save("edited")).ToHashSet().SetEquals([first.Path.Replace('\\','/'),"shots/old.png"]),
            "modified old copy and unrelated equal content are both preserved");
        db.Restore(moved);
        string snapshot=Directory.GetFiles(Path.Combine(root,"backups"),"恢复前-*.zip").Single();
        check(Pictures(snapshot).Length==3,"pre-restore safety snapshot includes every prior local asset");
        db.Restore(snapshot);
        using(var reopened=new Store(root))
            check(reopened.Load().Captures.Count==0&&File.ReadAllBytes(full).SequenceEqual(edited)&&
                File.ReadAllBytes(second).SequenceEqual(png)&&File.ReadAllBytes(unknownFile).SequenceEqual(png),
                "restoring the safety snapshot returns all loose originals without reviving forgotten rows");
        await Rollback(folder,input,final,check);
        GuardedCopies(folder,png,final,check);
        await ArtworkAliases(folder,png,final,check);
        await Pair(folder,png,check);
    }

    static async Task ArtworkAliases(string parent,byte[] png,string replacement,Action<bool,string> check)
    {
        string folder=Directory.CreateDirectory(Path.Combine(parent,"artwork")).FullName;
        string home=Path.Combine(folder,"profile"),disk=Directory.CreateDirectory(Path.Combine(folder,"disk")).FullName;
        string[] old=["shots/gallery/cover.png","shots/gallery/back.png","shots/gallery/hero.png","shots/gallery/unused.png"];
        string[] aliases=[@"SHOTS\.\gallery\COVER.png","./shots/gallery/back.png","shots//gallery/hero.png"];
        Directory.CreateDirectory(Path.Combine(home,"shots","gallery"));
        var season=new Season();
        var data=new LibraryState{Seasons=[season]};
        foreach(string path in old){
            File.WriteAllBytes(Path.Combine(home,path),png);
            data.Captures.Add(new(){Path=path,SeasonId=season.Id});
        }
        using(var db=new Store(home)){
            void Save()=>db.Save(data);
            var edits=new ArchiveEdits(data,Save);
            edits.SetArtwork(season,aliases[0],false);
            edits.SetArtwork(season,aliases[1],true,true);
            new ProfilePreferences(data.Prefs,Save).HomeImage(aliases[2]);
            var artwork=GalleryPaths.Artwork(home,data.Seasons,data.Prefs.HeroImage);
            check(artwork.SetEquals(old.Take(3).Select(p=>Path.Combine(home,p.Replace('/','\\'))))&&
                !artwork.Contains(GalleryPaths.Key(home,disk,old[0])),"artwork aliases compare only within this profile");
            check(GalleryPaths.Artwork(home,[new(){Cover="../shots/gallery/unused.png",Background=Path.Combine(disk,old[3])}],
                @"\\server\share\image.png").Count==0,"outside artwork cannot claim a profile path");
            var archive=new GalleryArchive(data.Captures,Save,data.Gallery);
            await new GalleryFiles(home,archive).MoveAsync(disk,true);
        }

        void Verify(string root,string stage)
        {
            using var db=new Store(root);
            var restored=db.Load();
            var owner=restored.Seasons.Single();
            string[] refs=[owner.Cover,owner.Background,restored.Prefs.HeroImage];
            check(owner.Id==season.Id&&restored.Prefs.HeroId==owner.Id&&refs.SequenceEqual(aliases),stage+" retains original artwork references");
            bool Intact(string full)=>File.Exists(full)&&File.ReadAllBytes(full).SequenceEqual(png);
            check(restored.Captures.Count==old.Length&&restored.Captures.All(row=>row.StorageRoot==""&&
                Intact(GalleryPaths.Resolve(root,"",row.Path))),stage+" restores active images");
            for(int i=0;i<refs.Length;i++)
                check(Intact(Path.GetFullPath(refs[i],root)),stage+" restores artwork "+old[i]);
        }
        void RoundTrip(string label)
        {
            string zip=Path.Combine(folder,label+".zip");
            using(var db=new Store(home))db.Backup(zip);
            var pictures=Pictures(zip);
            check(pictures.Length==7&&pictures.Intersect(old).ToHashSet().SetEquals(old.Take(3)),
                label+" includes artwork but excludes the unrelated migration copy");
            string root=Path.Combine(folder,label);
            using(var db=new Store(root))db.Restore(zip);
            Verify(root,label);
        }
        RoundTrip("ordinary");
        using(var db=new Store(home))db.Restore(replacement);
        string snapshot=Directory.GetFiles(Path.Combine(home,"backups"),"恢复前-*.zip").Single();
        check(Pictures(snapshot).Length==8,"artwork rollback keeps all local copies");
        using(var db=new Store(home))db.Restore(snapshot);
        Verify(home,"rollback");
        using(var db=new Store(home))
            check(db.Load().Gallery.RetainedCopies is [var receipt]&&receipt.Path==old[3],
                "rollback never reinstates migration exclusions for referenced artwork");
        RoundTrip("after-rollback");
    }

    static async Task Rollback(string folder,string input,string replacement,Action<bool,string> check)
    {
        string root=Path.Combine(folder,"rollback");
        string target=Directory.CreateDirectory(Path.Combine(folder,"another-drive")).FullName;
        string stable;
        using(var db=new Store(root)){
            var data=new LibraryState();
            var archive=new GalleryArchive(data.Captures,()=>db.Save(data),data.Gallery);
            var files=new GalleryFiles(root,archive);
            await files.ImportAsync([input]);
            stable=archive.All().Single().Id;
            await files.MoveAsync(target,true);
            await files.MoveAsync("",true);
            await files.MoveAsync(target,true);
            db.Restore(replacement);
        }
        string snapshot=Directory.GetFiles(Path.Combine(root,"backups"),"恢复前-*.zip").Single();
        check(Pictures(snapshot).Length==3,"rollback snapshot carries two retained copies and the current image");
        using(var db=new Store(root))db.Restore(snapshot);
        int before,after;
        using(var db=new Store(root)){
            var data=db.Load();
            var archive=new GalleryArchive(data.Captures,()=>db.Save(data),data.Gallery);
            var active=archive.All().Single();
            check(active.Id==stable&&active.StorageRoot=="","rollback keeps identity and localizes the active picture");
            string path=Path.Combine(folder,"before-forget.zip");
            db.Backup(path);
            before=Pictures(path).Length;
            File.Move(GalleryPaths.Resolve(root,"",active.Path),Path.Combine(folder,"disconnected.png"));
            await new GalleryFiles(root,archive).ForgetMissingAsync(active);
        }
        using(var db=new Store(root)){
            string path=Path.Combine(folder,"after-forget.zip");
            db.Backup(path);
            after=Pictures(path).Length;
            check(db.Load().Captures.Count==0&&Directory.GetFiles(Path.Combine(root,"shots"),"*.png",SearchOption.AllDirectories).Length==2,
                "rollback keeps both retained files on disk, without reviving a removed row");
        }
        check(before==1&&after==0,$"rollback restart and forget expected 1/0 images, got {before}/{after}");

        string repeat=Path.Combine(folder,"repeat");
        using(var db=new Store(repeat)){
            db.Restore(snapshot);
            db.Restore(replacement);
            var again=Directory.GetFiles(Path.Combine(repeat,"backups"),"恢复前-*.zip")
                .Single(path=>Pictures(path).Length==3);
            db.Restore(again);
            var zip=Path.Combine(folder,"repeated.zip");
            db.Backup(zip);
            check(Pictures(zip).Length==1&&db.Load().Captures.Single().Id==stable,
                "repeated rollback of localized copies preserves the active image only");
            using var normal=ZipFile.OpenRead(zip);
            using var inputStream=normal.GetEntry("manifest.json")!.Open();
            using var manifest=JsonDocument.Parse(inputStream);
            check(!manifest.RootElement.TryGetProperty("BeforeRestore",out _),"ordinary backup has no rollback marker");
        }
        string legacy=Path.Combine(folder,"恢复前-legacy.zip");
        File.Copy(snapshot,legacy);
        using(var old=ZipFile.Open(legacy,ZipArchiveMode.Update)){
            var entry=old.GetEntry("manifest.json")!;
            System.Text.Json.Nodes.JsonObject manifest;
            using(var stream=entry.Open())manifest=System.Text.Json.Nodes.JsonNode.Parse(stream)!.AsObject();
            check(manifest.Remove("BeforeRestore"),"safety snapshot has explicit provenance");
            entry.Delete();
            using var output=old.CreateEntry("manifest.json").Open();
            JsonSerializer.Serialize(output,manifest);
        }
        using(var db=new Store(repeat)){
            db.Restore(legacy);
            var zip=Path.Combine(folder,"legacy-retained.zip");
            db.Backup(zip);
            check(Pictures(zip).Length==3&&db.Load().Gallery.RetainedCopies.Count==0,
                "legacy backup name alone cannot establish exclusions");
        }
    }

    static void GuardedCopies(string folder,byte[] png,string replacement,Action<bool,string> check)
    {
        string root=Path.Combine(folder,"protected-copies");
        Directory.CreateDirectory(Path.Combine(root,"shots"));
        string digest=Convert.ToHexString(SHA256.HashData(png));
        var current=new Capture{Path="shots/current.png"};
        var other=new Capture{Path="shots/independent.png"};
        var changed=new Capture{Path="shots/changed-owner.png"};
        var season=new Season{Cover="shots/cover.png",Background=@"shots\BACKGROUND.png"};
        var state=new LibraryState{Captures=[current,other,changed],Seasons=[season]};
        state.Prefs.HeroImage="shots/hero.png";
        var copies=state.Gallery.RetainedCopies;
        foreach(string name in new[]{"current","independent","changed-owner","unknown","cover","background","hero",
                "changed-copy","original","ambiguous","absent-owner","valid"}){
            string path="shots/"+name+".png";
            byte[] content=name.StartsWith("changed-")?[..png,42]:png;
            File.WriteAllBytes(Path.Combine(root,path),content);
            if(name is "current" or "changed-owner" or "unknown")continue;
            string owner=name switch{"original"=>changed.Id,"absent-owner"=>"missing",_=>current.Id};
            copies.Add(new(owner,path,digest));
        }
        copies.Add(new(other.Id,@"shots\AMBIGUOUS.png",digest));
        copies.Add(new(current.Id,"shots/not-in-zip.png",digest));
        copies.Add(new(current.Id,"shots/../shots/unknown.png",digest));
        using(var db=new Store(root)){
            db.Save(state);
            db.Restore(replacement);
        }
        string snapshot=Directory.GetFiles(Path.Combine(root,"backups"),"恢复前-*.zip").Single();
        using(var db=new Store(root))db.Restore(snapshot);
        using(var db=new Store(root)){
            var data=db.Load();
            check(data.Gallery.RetainedCopies is [{Path:"shots/valid.png"}],
                "reject ambiguous, edited, referenced, absent or unsafe migration evidence");
            File.WriteAllBytes(Path.Combine(root,"shots","not-in-zip.png"),png);
            File.WriteAllBytes(Path.Combine(root,"shots","changed-copy.png"),png);
            string zip=Path.Combine(folder,"protected-copies.zip");
            db.Backup(zip);
            var expected=Pictures(snapshot).ToHashSet();
            expected.Remove("shots/valid.png");
            expected.Add("shots/not-in-zip.png");
            check(expected.SetEquals(Pictures(zip)),"references, independent duplicates and unverified files stay in backup");
        }
    }

    static async Task Pair(string folder,byte[] png,Action<bool,string> check)
    {
        string home=Directory.CreateDirectory(Path.Combine(folder,"pair")).FullName;
        string a=Directory.CreateDirectory(Path.Combine(folder,"a")).FullName;
        string b=Directory.CreateDirectory(Path.Combine(folder,"b")).FullName;
        var file=new MediaFile{Path="clip.mkv"};
        var episode=new Episode{Files=[file]};
        var season=new Season{Episodes=[episode]};
        string group=Guid.NewGuid().ToString("N");
        Capture Create(string path,bool captions)=>new(){
            Path=path,SeasonId=season.Id,EpisodeId=episode.Id,FileId=file.Id,Position=48,
            Favorite=true,AlbumIds=["album"],GroupId=group,Subtitles=captions};
        var plain=Create("shots/original.png",false);
        var sub=Create("shots/captioned.png",true);
        var state=new LibraryState{Seasons=[season],Captures=[plain,sub]};
        state.Gallery.Albums.Add(new("album","Scenes"));
        foreach(var shot in state.Captures){
            string path=GalleryPaths.Resolve(home,"",shot.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path,png);
        }
        using var db=new Store(home);
        var archive=new GalleryArchive(state.Captures,()=>db.Save(state),state.Gallery);
        var files=new GalleryFiles(home,archive);
        archive.EnsureCaptureIds();
        string receipt=archive.DeleteReceipt;
        string old=plain.Path;
        await files.MoveAsync(a,false);
        check(state.Gallery.RetainedCopies.Count==0&&state.Captures.All(c=>c.StorageRoot==""),
            "switching the destination alone does not retire files");
        await files.MoveAsync(a,true);
        await files.MoveAsync(b,true);
        check(state.Gallery.RetainedCopies.Count==2,"only local migration retains backup evidence");
        string SaveCount(string name,int count)
        {
            string zip=Path.Combine(folder,name+".zip");
            db.Backup(zip);
            check(Pictures(zip).Length==count,name);
            return zip;
        }
        string packed=SaveCount("two independent same-content images",2);
        season.Background=old;
        db.Save(state);
        SaveCount("keep legacy screenshot artwork",3);
        season.Background="";
        var local=new Capture{Path=old};
        state.Captures.Add(local);
        db.Save(state);
        SaveCount("keep a newly registered local use",3);
        state.Captures.Remove(local);
        var evidence=state.Gallery.RetainedCopies.ToArray();
        state.Gallery.RetainedCopies.Clear();
        db.Save(state);
        string legacy=SaveCount("legacy migration without evidence keeps both local assets",4);
        void CheckPair(LibraryState restored,string root){
            var joined=new GalleryArchive(restored.Captures,()=>{},restored.Gallery).Groups(restored.Seasons).Single();
            check(joined.Id==group&&joined.Items.Select(i=>i.Id).SequenceEqual([plain.Id,sub.Id])&&
                joined.CanReplay&&joined.Items.All(i=>i.SeasonId==season.Id&&i.EpisodeId==episode.Id&&i.FileId==file.Id&&
                    i.Position==48&&i.Favorite&&i.AlbumIds.Single()==restored.Gallery.Albums.Single().Id&&
                    File.ReadAllBytes(GalleryPaths.Resolve(root,"",i.Path)).SequenceEqual(png)),
                "both images, IDs, star, album, source and group survive restart");
        }
        string other=Path.Combine(folder,"restored-pair");
        using(var target=new Store(other))target.Restore(packed);
        using(var target=new Store(other)){
            var restored=target.Load();
            check(restored.Gallery.RetainedCopies.Count==0&&restored.Gallery.DeleteReceipt!=""&&
                restored.Gallery.DeleteReceipt!=receipt,"restore forgets exclusions and invalidates the previous deletion journal");
            CheckPair(restored,other);
            target.Restore(legacy);
            check(Directory.GetFiles(Path.Combine(other,"shots"),"*.png",SearchOption.AllDirectories).Length==4,
                "unknown assets survive recovery of a legacy archive");
        }
        state.Gallery.RetainedCopies.AddRange(evidence);
        db.Save(state);
        db.Restore(packed);
        string safety=Directory.GetFiles(Path.Combine(home,"backups"),"恢复前-*.zip").Single();
        check(Pictures(safety).Length==4,"safety keeps each member and its migration copy");
        db.Restore(safety);
        using(var reopened=new Store(home)){
            var restored=reopened.Load();
            CheckPair(restored,home);
            check(restored.Gallery.DeleteReceipt!=receipt&&restored.Gallery.RetainedCopies.Count==2,
                "rollback resets deletion receipt but validates both frame members");
            restored.Prefs.Offline=true;
            reopened.Save(restored);
        }
        using(var reopened=new Store(home)){
            CheckPair(reopened.Load(),home);
            string zip=Path.Combine(folder,"paired-rollback.zip");
            reopened.Backup(zip);
            check(Pictures(zip).Length==2,"unrelated save keeps both active versions without their old copies");
        }
    }
}
