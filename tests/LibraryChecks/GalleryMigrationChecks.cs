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
        await Pair(folder,png,check);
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
        state.Gallery.RetainedCopies.Clear();
        db.Save(state);
        string legacy=SaveCount("legacy migration without evidence keeps both local assets",4);
        string other=Path.Combine(folder,"restored-pair");
        using(var target=new Store(other))target.Restore(packed);
        using(var target=new Store(other)){
            var restored=target.Load();
            check(restored.Gallery.RetainedCopies.Count==0&&restored.Gallery.DeleteReceipt!=""&&
                restored.Gallery.DeleteReceipt!=receipt,"restore forgets exclusions and invalidates the previous deletion journal");
            var joined=new GalleryArchive(restored.Captures,()=>{},restored.Gallery).Groups(restored.Seasons).Single();
            check(joined.Id==group&&joined.Items.Select(i=>i.Id).SequenceEqual([plain.Id,sub.Id])&&
                joined.CanReplay&&joined.Items.All(i=>i.SeasonId==season.Id&&i.EpisodeId==episode.Id&&i.FileId==file.Id&&
                    i.Position==48&&i.Favorite&&i.AlbumIds.Single()==restored.Gallery.Albums.Single().Id&&
                    File.ReadAllBytes(GalleryPaths.Resolve(other,"",i.Path)).SequenceEqual(png)),
                "both images, IDs, star, album, source and group survive restart");
            target.Restore(legacy);
            check(Directory.GetFiles(Path.Combine(other,"shots"),"*.png",SearchOption.AllDirectories).Length==4,
                "unknown assets survive recovery of a legacy archive");
        }
    }
}
