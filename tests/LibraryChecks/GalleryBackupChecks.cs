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
            foreach(bool equalLength in new[]{false,true})
                await Exercise(Path.Combine(tmp,$"gallery-zip-{custom}-{equalLength}"),custom,equalLength,check);
        Console.WriteLine("PASS damaged gallery assets, protected ZIP, snapshot rotation, legacy daily retry and rollback");
    }

    static byte[] Flip(int offset)
    {
        var changed=Png.ToArray();
        changed[offset]^=1;
        return changed;
    }

    static void CheckFormats(Action<bool,string> check)
    {
        // A 1x1 gray WPF JPEG inside APP1 must not terminate the main image.
        byte[] jpeg=Convert.FromBase64String("/9j/4AAQSkZJRgABAQEAYABgAAD/2wBDAAMCAgMCAgMDAwMEAwMEBQgFBQQEBQoHBwYIDAoMDAsKCwsNDhIQDQ4RDgsLEBYQERMUFRUVDA8XGBYUGBIUFRT/wAALCAABAAEBAREA/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/9oACAEBAAA/APlSv//Z");
        int size=jpeg.Length+2;
        byte[] pair=[0xff,0xd8,0xff,0xe1,(byte)(size>>8),(byte)size,..jpeg,..jpeg[2..]];
        int frame=jpeg.AsSpan().IndexOf(new byte[]{0xff,0xc0});
        byte[] badWidth=jpeg.ToArray(),noHeight=jpeg.ToArray();
        badWidth[frame+8]=0;
        noHeight[frame+6]=0;
        byte[] withLines=[..noHeight[..^2],0xff,0xdc,0,4,0,1,0xff,0xd9];
        // 1x1, 24-bit bitmap and the same file with no image width.
        byte[] bmp=Convert.FromHexString("424D3A000000000000003600000028000000010000000100000001001800"+
            "000000000400000000000000000000000000000000000000FFFFFF00");
        byte[] badBitmap=bmp.ToArray();
        badBitmap[18]=0;
        // Identical pixels split into two consecutive IDATs. CRCs in these
        // fixtures are independent constants, not supplied by the probe.
        byte[] split=[..Png[..33],..Convert.FromHexString(
            "000000044944415478DA6364C0B942B70000000749444154F80F00010501013FFAB916"),..Png[56..]];
        byte[] indexed=Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAMAAAAoyzS7AAAAA1BMVEUBAgMNh2TVAAAACklEQVR4nGNgAAAAAgABSK+kcQAAAABJRU5ErkJggg==");
        byte[] badPalette=indexed.ToArray();
        badPalette[42]^=1;
        byte[] badCompression=[..Png[..41],..new byte[11],0x6c,0x29,0x3e,0x42,..Png[56..]];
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
            check(Valid("shot.png",split,block),"PNG consecutive data chunks "+block);
            check(Valid("shot.png",indexed,block)&&!Valid("shot.png",badPalette,block),"PNG indexed palette and CRC "+block);
            check(!Valid("shot.png",badCompression,block),"PNG invalid zlib header with valid chunk CRC "+block);
            foreach(int offset in new[]{19,29,45,54,67})
                check(!Valid("shot.png",Flip(offset),block),$"PNG same-size damage at {offset}, buffer {block}");
            foreach(var (offset,value,crc) in new[]{
                (19,0,"5ADE673C"),(23,0,"7E40DFA7"),(24,1,"B80C6E73"),(25,3,"28CB34BB"),
                (26,1,"B4DE6635"),(27,1,"AC073D43"),(28,2,"5B126D2E")}){
                var malformed=Png.ToArray();
                malformed[offset]=(byte)value;
                Convert.FromHexString(crc).CopyTo(malformed,29);
                check(!Valid("shot.png",malformed,block),$"PNG invalid header or absent palette with valid CRC at {offset}, buffer {block}");
            }
            check(!Valid("shot.png",[..Png[..33],..Png[8..]],block),"PNG repeated header "+block);
            check(!Valid("shot.jpg",badWidth,block),"JPEG zero width "+block);
            check(!Valid("shot.jpg",noHeight,block)&&Valid("shot.jpg",withLines,block),
                "JPEG zero frame height requires a valid line count "+block);
            check(Valid("shot.bmp",bmp,block)&&!Valid("shot.bmp",badBitmap,block),"BMP width "+block);
        }
    }

    static async Task Exercise(string folder,bool custom,bool equalLength,Action<bool,string> check)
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
        void Expect(bool ok,string text)=>check(ok,$"gallery backup custom={custom} equalLength={equalLength} {text}");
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
        byte[][] examples=equalLength?[Flip(45),Flip(19),Flip(54)]:[[],Png[..8],Png[..64]];
        for(int sample=0;sample<examples.Length;sample++){
            byte[] damaged=examples[sample];
            File.WriteAllBytes(full,damaged);
            Expect(files.Inspect(current)==GalleryPicture.Damaged,"gallery can relink the damaged asset "+sample);
            Expect(Refused(()=>store.Backup(manual))&&File.ReadAllBytes(manual).SequenceEqual(good),"preserve good ZIP "+sample);
            string salvage=Path.Combine(folder,$"partial-{sample}.zip");
            Expect(!store.Backup(salvage,false)&&store.Preview(salvage).Contains("1 张损坏"),"visible partial "+sample);
            string destination=Path.Combine(folder,"restore-"+sample);
            using var target=new Store(destination);
            var restored=target.Restore(salvage);
            var image=restored.Captures.Single();
            Expect(image.Id==current.Id&&image.Favorite&&image.StorageRoot==""&&restored.Seasons.Single().Rating==9&&
                File.ReadAllBytes(Path.Combine(destination,image.Path)).SequenceEqual(damaged),"partial salvage "+sample);
            var backups=Path.Combine(destination,"backups");
            var before=Directory.GetFiles(backups,"恢复前-*.zip");
            target.Restore(manual);
            string rollback=Directory.GetFiles(backups,"恢复前-*.zip").Except(before).Single();
            Expect(target.Preview(rollback).Contains("1 张损坏")&&target.Restore(rollback).Captures.Single().Id==current.Id&&
                File.ReadAllBytes(Path.Combine(destination,image.Path)).SequenceEqual(damaged),"complete safety snapshot "+sample);
            await store.BackupBeforeChangeAsync(prior,true);
        }
        Expect(File.Exists(protectedCopy)&&Directory.GetFiles(prior,"*.zip").Length==4,"bad snapshots cannot evict a good one");
        Expect(Refused(()=>store.AutoBackup(daily))&&Directory.GetFiles(daily,"*.zip").Length==0,"no broken daily");
        byte[] healthy=File.ReadAllBytes(today);
        store.AutoBackup(oldDaily);
        Expect(File.ReadAllBytes(today).SequenceEqual(healthy),"healthy daily protected while live image is damaged");
        // An older writer produced a consistent checksum for an incomplete
        // image. Remove any modern warning so validation must inspect the bytes.
        File.Copy(Path.Combine(folder,"partial-1.zip"),today,true);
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
            using var input=file.Entries.Single(e=>e.Name.EndsWith(".png")).Open();
            var contents=new byte[Png.Length];
            Expect(input.ReadAtLeast(contents,contents.Length,false)==Png.Length&&contents.SequenceEqual(Png)&&input.ReadByte()==-1&&
                !store.Preview(zip).Contains("损坏"),"daily repair on the same date");
        }
        Expect(Directory.GetFiles(oldDaily,"*.zip").Any(p=>File.ReadAllBytes(p).SequenceEqual(previous)),
            "old daily remains recoverable after replacement");
        Expect(File.ReadAllBytes(raw).SequenceEqual(Png)&&File.ReadAllBytes(full).SequenceEqual(Png)&&
            File.ReadAllBytes(GalleryPaths.Resolve(root,original.StorageRoot,original.Path)).SequenceEqual(Png),
            "external source, current picture and retained migration copy untouched");
    }
}
