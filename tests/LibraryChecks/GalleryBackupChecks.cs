using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using AnimeDesk;

internal static class GalleryBackupChecks
{
    static readonly byte[] Png=Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

    static readonly byte[] Gray=Convert.FromBase64String("/9j/4AAQSkZJRgABAQEAYABgAAD/2wBDAAMCAgMCAgMDAwMEAwMEBQgFBQQEBQoHBwYIDAoMDAsKCwsNDhIQDQ4RDgsLEBYQERMUFRUVDA8XGBYUGBIUFRT/wAALCAABAAEBAREA/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/9oACAEBAAA/APlSv//Z");
    static readonly byte[] Bitmap=Convert.FromHexString("424D3A000000000000003600000028000000010000000100000001001800"+
            "000000000400000000000000000000000000000000000000FFFFFF00");

    internal static async Task Run(string tmp,Action<bool,string> check)
    {
        CheckFormats(check);
        int frame=Gray.AsSpan().IndexOf(new byte[]{0xff,0xc0});
        int scan=Gray.AsSpan().IndexOf(new byte[]{0xff,0xda});
        foreach(bool custom in new[]{false,true}){
            Task Verify(string label,string extension,byte[] valid,byte[][] malformed)=>
                Exercise(Path.Combine(tmp,$"gallery-zip-{custom}-{label}"),custom,extension,valid,malformed,check);
            await Verify("truncated",".png",Png,[[],Png[..8],Png[..64]]);
            await Verify("same-length",".png",Png,[Flip(45),Flip(19),Flip(54)]);
            await Verify("jpeg",".jpg",Gray,[Set(Gray,scan+4,2),Set(Gray,frame+4,9),Set(Gray,scan+5,42)]);
            await Verify("bmp",".bmp",Bitmap,[Set(Bitmap,26,2),Set(Bitmap,28,25),Set(Bitmap,28,0)]);
        }
        Console.WriteLine("PASS damaged gallery assets, protected ZIP, snapshot rotation, legacy daily retry and rollback");
    }

    static byte[] Flip(int offset)=>Set(Png,offset,(byte)(Png[offset]^1));

    static byte[] Set(byte[] original,int offset,byte value)
    {
        var changed=original.ToArray();
        changed[offset]=value;
        return changed;
    }

    static void CheckFormats(Action<bool,string> check)
    {
        // A 1x1 gray WPF JPEG inside APP1 must not terminate the main image.
        var jpeg=Gray;
        int size=jpeg.Length+2;
        byte[] pair=[0xff,0xd8,0xff,0xe1,(byte)(size>>8),(byte)size,..jpeg,..jpeg[2..]];
        int frame=jpeg.AsSpan().IndexOf(new byte[]{0xff,0xc0});
        int scan=jpeg.AsSpan().IndexOf(new byte[]{0xff,0xda});
        byte[] badWidth=jpeg.ToArray(),noHeight=jpeg.ToArray();
        badWidth[frame+8]=0;
        noHeight[frame+6]=0;
        byte[] withLines=[..noHeight[..^2],0xff,0xdc,0,4,0,1,0xff,0xd9];
        // A 1x1 RGB progressive image has ten scans, including scans of
        // individual components and successive approximation passes.
        byte[] progressive=Convert.FromBase64String(
            "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRofHh0aHBwgJC4nICIsIxwcKDcpLDAxNDQ0Hyc5PTgyPC4zNDL/2wBDAQkJCQwLDBgNDRgyIRwhMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjL/wgARCAABAAEDASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAAb/xAAUAQEAAAAAAAAAAAAAAAAAAAAD/9oADAMBAAIQAxAAAAGdDh//xAAUEAEAAAAAAAAAAAAAAAAAAAAA/9oACAEBAAEFAn//xAAUEQEAAAAAAAAAAAAAAAAAAAAA/9oACAEDAQE/AX//xAAUEQEAAAAAAAAAAAAAAAAAAAAA/9oACAECAQE/AX//xAAUEAEAAAAAAAAAAAAAAAAAAAAA/9oACAEBAAY/An//xAAUEAEAAAAAAAAAAAAAAAAAAAAA/9oACAEBAAE/IX//2gAMAwEAAgADAAAAEA//xAAUEQEAAAAAAAAAAAAAAAAAAAAA/9oACAEDAQE/EH//xAAUEQEAAAAAAAAAAAAAAAAAAAAA/9oACAECAQE/EH//xAAUEAEAAAAAAAAAAAAAAAAAAAAA/9oACAEBAAE/EH//2Q==");
        int colorFrame=progressive.AsSpan().IndexOf(new byte[]{0xff,0xc2});
        int firstScan=progressive.AsSpan().IndexOf(new byte[]{0xff,0xda});
        int lastScan=progressive.AsSpan().LastIndexOf(new byte[]{0xff,0xda});
        // 1x1, 24-bit bitmap and the same file with no image width.
        var bmp=Bitmap;
        byte[] badBitmap=bmp.ToArray();
        badBitmap[18]=0;
        byte[] core=Convert.FromHexString("424D1E000000000000001A0000000C0000000100010001001800FFFFFF00");
        byte[] topDown=bmp.ToArray();
        Array.Fill(topDown,(byte)0xff,22,4);
        // Header, two palette entries, one padded monochrome line.
        byte[] mono=[..Set(Set(Set(bmp,2,66),10,62),28,1)[..54],0,0,0,0,255,255,255,0,128,0,0,0];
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
            check(Valid("shot.jpg",progressive,block),"JPEG progressive scans "+block);
            foreach(var (offset,value) in new[]{(frame+4,0),(frame+4,9),(frame+4,12),(frame+11,0),(scan+3,7),
                (scan+4,0),(scan+4,2),(scan+4,5),(scan+5,42),(scan+6,0xff)}){
                check(!Valid("shot.jpg",Set(jpeg,offset,(byte)value),block),
                    $"JPEG malformed frame or scan at {offset}={value}, buffer {block}");
            }
            foreach(var (offset,value) in new[]{(colorFrame+13,1),(firstScan+4,2),(firstScan+7,1),(lastScan+4,0)})
                check(!Valid("shot.jpg",Set(progressive,offset,(byte)value),block),
                    $"JPEG progressive malformed component at {offset}, buffer {block}");
            check(Valid("shot.bmp",bmp,block)&&!Valid("shot.bmp",badBitmap,block),"BMP width "+block);
            check(Valid("shot.bmp",core,block)&&Valid("shot.bmp",topDown,block)&&Valid("shot.bmp",mono,block),
                "BMP core, top-down and indexed "+block);
            foreach(var (offset,value) in new[]{(26,0),(26,2),(28,0),(28,3),(28,17),(28,25),(28,255),(30,1),(18,2),(22,2)})
                check(!Valid("shot.bmp",Set(bmp,offset,(byte)value),block),
                    $"BMP malformed layout at {offset}={value}, buffer {block}");
        }
    }

    static void CreateSample(string path,byte[] contents)
    {
        using var output=File.Open(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        output.Write(contents);
    }

    static async Task Exercise(string folder,bool custom,string extension,byte[] originalImage,byte[][] examples,Action<bool,string> check)
    {
        string root=Path.Combine(folder,"profile");
        string external=Directory.CreateDirectory(Path.Combine(folder,"disk")).FullName;
        string raw=Path.Combine(folder,"source"+extension);
        CreateSample(raw,originalImage);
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
        void Expect(bool ok,string text)=>check(ok,$"gallery backup custom={custom} case={Path.GetFileName(folder)} {text}");
        bool Refused(Action write)
        {
            try{write();return false;}catch(IOException){return true;}
        }
        string manual=Path.Combine(folder,"manual.zip");
        string prior=Path.Combine(folder,"before");
        string daily=Path.Combine(folder,"daily");
        string existingDaily=Path.Combine(folder,"existing-daily");
        Expect(store.Backup(manual,false)&&!store.Preview(manual).Contains("损坏"),"complete");
        byte[] good=File.ReadAllBytes(manual);
        await store.BackupBeforeChangeAsync(prior,true);
        string protectedCopy=Directory.GetFiles(prior,"*.zip").Single();
        store.AutoBackup(existingDaily);
        var healthy=Directory.GetFiles(existingDaily,"*.zip").Single();
        string name=Path.GetFileName(healthy);
        // Keep every fixture immutable. Only the synthetic record changes
        // location, using the same ID and storage root throughout.
        void Select(string relative)=>archive.Relocate([(archive.All().Single(),current.StorageRoot,relative)]);
        Select("shots/gallery/missing"+extension);
        Expect(files.Inspect(archive.All().Single())==GalleryPicture.Missing&&Refused(()=>store.Backup(manual))&&
            File.ReadAllBytes(manual).SequenceEqual(good),"missing original");
        for(int sample=0;sample<examples.Length;sample++){
            byte[] damaged=examples[sample];
            string relative=$"shots/gallery/invalid-{sample}"+extension;
            CreateSample(GalleryPaths.Resolve(root,current.StorageRoot,relative),damaged);
            Select(relative);
            Expect(files.Inspect(archive.All().Single())==GalleryPicture.Damaged,"gallery can relink the damaged asset "+sample);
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
        byte[] healthyBytes=File.ReadAllBytes(healthy);
        store.AutoBackup(existingDaily);
        Expect(File.ReadAllBytes(healthy).SequenceEqual(healthyBytes),"healthy daily protected while live image is damaged");
        // An older writer produced a consistent checksum for an incomplete
        // image. Remove any modern warning so validation must inspect the bytes.
        string oldDaily=Directory.CreateDirectory(Path.Combine(folder,"old-daily")).FullName;
        var today=Path.Combine(oldDaily,name);
        using(var source=ZipFile.OpenRead(Path.Combine(folder,"partial-1.zip")))
        using(var zip=ZipFile.Open(today,ZipArchiveMode.Create)){
            foreach(var entry in source.Entries){
                using var input=entry.Open();
                using var output=zip.CreateEntry(entry.FullName).Open();
                if(entry.FullName!="manifest.json"){input.CopyTo(output);continue;}
                var manifest=JsonNode.Parse(input)!;
                manifest.AsObject().Remove("DamagedPictures");
                manifest["ManagedSnapshot"]=name;
                JsonSerializer.Serialize(output,manifest);
            }
        }
        var previous=File.ReadAllBytes(today);
        Expect(store.Preview(today).Contains("1 张损坏")&&Refused(()=>store.AutoBackup(oldDaily))&&
            File.ReadAllBytes(today).SequenceEqual(previous),"legacy broken daily is not verified or destroyed");
        var draft=Path.Combine(folder,"draft.zip");
        CreateSample(draft,good);
        // The live destination now differs from the archive verified earlier.
        Expect(Refused(()=>Store.PublishDailyRepair(draft,healthy,System.Security.Cryptography.SHA256.HashData(previous)))&&
            File.ReadAllBytes(healthy).SequenceEqual(healthyBytes)&&File.Exists(draft),"late replacement cannot be overwritten");
        Select(current.Path);
        await store.BackupBeforeChangeAsync(prior,true);
        Expect(File.Exists(protectedCopy)&&Directory.GetFiles(prior,"*.zip").Length==3,
            "partial backups cannot displace healthy history after repair");
        store.AutoBackup(daily);
        store.AutoBackup(oldDaily);
        foreach(string zip in new[]{today,Path.Combine(daily,name)}){
            using var file=ZipFile.OpenRead(zip);
            // The local archive also retains unregistered fixtures. A custom
            // disk contributes just the registered image with its packed name.
            using var input=file.Entries.Single(e=>custom?e.Name.EndsWith(extension):e.FullName==current.Path).Open();
            var contents=new byte[originalImage.Length];
            Expect(input.ReadAtLeast(contents,contents.Length,false)==originalImage.Length&&contents.SequenceEqual(originalImage)&&input.ReadByte()==-1&&
                !store.Preview(zip).Contains("损坏"),"daily repair on the same date");
        }
        Expect(Directory.GetFiles(oldDaily,"*.zip").Any(p=>File.ReadAllBytes(p).SequenceEqual(previous)),
            "old daily remains recoverable after replacement");
        Expect(File.ReadAllBytes(raw).SequenceEqual(originalImage)&&File.ReadAllBytes(full).SequenceEqual(originalImage)&&
            File.ReadAllBytes(GalleryPaths.Resolve(root,original.StorageRoot,original.Path)).SequenceEqual(originalImage),
            "external source, current picture and retained migration copy untouched");
    }
}
