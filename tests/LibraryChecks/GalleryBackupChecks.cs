using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using AnimeDesk;

internal static class GalleryBackupChecks
{
    static readonly byte[] Png=Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

    internal static async Task Run(string tmp,Action<bool,string> check)
    {
        CheckFormats(check);
        foreach(bool custom in new[]{false,true})
            await Exercise(Path.Combine(tmp,"gallery-zip-"+custom),custom,check);
        Console.WriteLine("PASS damaged gallery assets, protected ZIP, snapshot rotation, legacy daily retry and rollback");
    }

    static void CheckFormats(Action<bool,string> check)
    {
        // A 1x1 gray WPF JPEG inside APP1 must not terminate the main image.
        byte[] jpeg=Convert.FromBase64String("/9j/4AAQSkZJRgABAQEAYABgAAD/2wBDAAMCAgMCAgMDAwMEAwMEBQgFBQQEBQoHBwYIDAoMDAsKCwsNDhIQDQ4RDgsLEBYQERMUFRUVDA8XGBYUGBIUFRT/wAALCAABAAEBAREA/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/9oACAEBAAA/APlSv//Z");
        int size=jpeg.Length+2;
        byte[] pair=[0xff,0xd8,0xff,0xe1,(byte)(size>>8),(byte)size,..jpeg,..jpeg[2..]];
        bool Valid(string name,byte[] data,int block)
        {
            var probe=new GalleryImageProbe(name,data.Length);
            for(int offset=0;offset<data.Length;offset+=block)
                probe.Append(data.AsSpan(offset,Math.Min(block,data.Length-offset)));
            return probe.Complete;
        }
        foreach(int block in new[]{1,7,65536}){
            check(Valid("shot.jpeg",pair,block)&&!Valid("shot.jpg",pair[..^2],block),
                "embedded JPEG end marker cannot hide a truncated main image "+block);
            check(Valid("shot.PNG",[..Png,42],block)&&!Valid("shot.png",Png[..^1],block),
                "PNG chunk and trailer across buffers "+block);
        }
    }

    static async Task Exercise(string folder,bool custom,Action<bool,string> check)
    {
        string root=Path.Combine(folder,"profile");
        string external=Directory.CreateDirectory(Path.Combine(folder,"disk")).FullName;
        string raw=Path.Combine(folder,"source.png");
        File.WriteAllBytes(raw,Png);
        using var store=new Store(root);
        var data=new LibraryState{Seasons=[new(){Name="Archive",Rating=9}]};
        var archive=new GalleryArchive(data.Captures,()=>store.Save(data),data.Gallery);
        var files=new GalleryFiles(root,archive);
        await files.ImportAsync([raw]);
        var original=archive.All().Single();
        archive.SetFavorite([original],true);
        if(custom)await files.MoveAsync(external,true);
        var current=archive.All().Single();
        string full=GalleryPaths.Resolve(root,current.StorageRoot,current.Path);
        void Expect(bool ok,string text)=>check(ok,$"gallery backup custom={custom} {text}");
        bool Refused(Action write)
        {
            try{write();return false;}catch(IOException){return true;}
        }
        string manual=Path.Combine(folder,"manual.zip");
        string prior=Path.Combine(folder,"before");
        string daily=Path.Combine(folder,"daily");
        string oldDaily=Path.Combine(folder,"old-daily");
        Expect(store.Backup(manual,false)&&!store.Preview(manual).Contains("损坏"),"complete");
        byte[] good=File.ReadAllBytes(manual);
        await store.BackupBeforeChangeAsync(prior,true);
        string protectedCopy=Directory.GetFiles(prior,"*.zip").Single();
        store.AutoBackup(oldDaily);
        var today=Directory.GetFiles(oldDaily,"*.zip").Single();
        string name=Path.GetFileName(today);
        File.Move(full,full+".missing");
        Expect(Refused(()=>store.Backup(manual))&&File.ReadAllBytes(manual).SequenceEqual(good),"missing original");
        File.Move(full+".missing",full);
        foreach(int size in new[]{0,8,64}){
            File.WriteAllBytes(full,Png[..size]);
            Expect(files.Inspect(current)==GalleryPicture.Damaged,"gallery can relink the damaged asset "+size);
            Expect(Refused(()=>store.Backup(manual))&&File.ReadAllBytes(manual).SequenceEqual(good),"preserve good ZIP "+size);
            string salvage=Path.Combine(folder,$"partial-{size}.zip");
            Expect(!store.Backup(salvage,false)&&store.Preview(salvage).Contains("1 张损坏"),"visible partial "+size);
            using var target=new Store(Path.Combine(folder,"restore-"+size));
            var restored=target.Restore(salvage);
            var image=restored.Captures.Single();
            Expect(image.Id==current.Id&&image.Favorite&&image.StorageRoot==""&&restored.Seasons.Single().Rating==9&&
                File.ReadAllBytes(Path.Combine(folder,"restore-"+size,image.Path)).SequenceEqual(Png[..size]),"partial salvage "+size);
            var backups=Path.Combine(folder,"restore-"+size,"backups");
            var before=Directory.GetFiles(backups,"恢复前-*.zip");
            target.Restore(manual);
            string rollback=Directory.GetFiles(backups,"恢复前-*.zip").Except(before).Single();
            Expect(target.Preview(rollback).Contains("1 张损坏")&&target.Restore(rollback).Captures.Single().Id==current.Id&&
                File.ReadAllBytes(Path.Combine(folder,"restore-"+size,image.Path)).SequenceEqual(Png[..size]),"complete safety snapshot "+size);
            await store.BackupBeforeChangeAsync(prior,true);
        }
        Expect(File.Exists(protectedCopy)&&Directory.GetFiles(prior,"*.zip").Length==4,"bad snapshots cannot evict a good one");
        Expect(Refused(()=>store.AutoBackup(daily))&&Directory.GetFiles(daily,"*.zip").Length==0,"no broken daily");
        byte[] healthy=File.ReadAllBytes(today);
        store.AutoBackup(oldDaily);
        Expect(File.ReadAllBytes(today).SequenceEqual(healthy),"healthy daily protected while live image is damaged");
        // An older writer produced a consistent checksum for an incomplete
        // image. Remove any modern warning so validation must inspect the bytes.
        File.Copy(Path.Combine(folder,"partial-8.zip"),today,true);
        using(var zip=ZipFile.Open(today,ZipArchiveMode.Update)){
            var entry=zip.GetEntry("manifest.json")!;
            JsonNode manifest;
            using(var input=entry.Open())manifest=JsonNode.Parse(input)!;
            manifest.AsObject().Remove("DamagedPictures");
            manifest["ManagedSnapshot"]=name;
            entry.Delete();
            using var output=zip.CreateEntry("manifest.json").Open();
            JsonSerializer.Serialize(output,manifest);
        }
        var previous=File.ReadAllBytes(today);
        Expect(store.Preview(today).Contains("1 张损坏")&&Refused(()=>store.AutoBackup(oldDaily))&&
            File.ReadAllBytes(today).SequenceEqual(previous),"legacy broken daily is not verified or destroyed");
        var draft=Path.Combine(folder,"draft.zip");
        File.WriteAllBytes(draft,good);
        File.WriteAllBytes(today,healthy); // Another writer changed the destination during repair.
        Expect(Refused(()=>Store.PublishDailyRepair(draft,today,System.Security.Cryptography.SHA256.HashData(previous)))&&
            File.ReadAllBytes(today).SequenceEqual(healthy)&&File.Exists(draft),"late replacement cannot be overwritten");
        File.WriteAllBytes(today,previous);
        File.WriteAllBytes(full,Png);
        await store.BackupBeforeChangeAsync(prior,true);
        Expect(File.Exists(protectedCopy)&&Directory.GetFiles(prior,"*.zip").Length==3,
            "partial backups cannot displace healthy history after repair");
        store.AutoBackup(daily);
        store.AutoBackup(oldDaily);
        foreach(string zip in new[]{today,Path.Combine(daily,name)}){
            using var file=ZipFile.OpenRead(zip);
            Expect(file.Entries.Single(e=>e.Name.EndsWith(".png")).Length==Png.Length&&
                !store.Preview(zip).Contains("损坏"),"daily repair on the same date");
        }
        Expect(Directory.GetFiles(oldDaily,"*.zip").Any(p=>File.ReadAllBytes(p).SequenceEqual(previous)),
            "old daily remains recoverable after replacement");
        Expect(File.ReadAllBytes(raw).SequenceEqual(Png)&&File.ReadAllBytes(full).SequenceEqual(Png)&&
            File.ReadAllBytes(GalleryPaths.Resolve(root,original.StorageRoot,original.Path)).SequenceEqual(Png),
            "external source, current picture and retained migration copy untouched");
    }
}
