using System.Buffers.Binary;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AnimeDesk;

// Runs in the disposable GalleryOnly application. Use the viewer's codecs
// on equal-length changes, including a JPEG with intact segment boundaries.
internal static class GalleryCodecChecks
{
    internal static async Task RunAsync(string parent,Action<bool,string> check)
    {
        var pixels=new byte[32*24*3];
        new Random(4391).NextBytes(pixels);
        var image=BitmapSource.Create(32,24,96,96,PixelFormats.Bgr24,null,pixels,32*3);
        byte[] Encode(BitmapEncoder encoder)
        {
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var output=new MemoryStream();
            encoder.Save(output);
            return output.ToArray();
        }
        var bmp=Encode(new BmpBitmapEncoder());
        var jpeg=Encode(new JpegBitmapEncoder());
        var png=Encode(new PngBitmapEncoder());
        await Retention(parent,png,check);
        foreach(bool custom in new[]{false,true}){
            Task Test(string name,string suffix,byte[] valid,byte[] damaged)=>
                Exercise(Path.Combine(parent,"codec-"+name+"-"+custom),suffix,valid,damaged,custom,
                    (ok,text)=>check(ok,$"WPF {name} custom={custom} {text}"));
            await Test("depth",".bmp",bmp,Replace(bmp,28,24,25));
            await Test("scan",".jpg",jpeg,Replace(jpeg,Marker(jpeg,0xda)+4,3,2));
            await Test("precision",".jpg",jpeg,Replace(jpeg,Marker(jpeg,0xc0)+4,8,9));
            // An invalid quantization-table index is invisible to a parser
            // that skips length-delimited tables and reads only SOF/SOS.
            await Test("quantization",".jpg",jpeg,Replace(jpeg,Marker(jpeg,0xdb)+4,0,4));
            await Test("width",".png",png,Replace(png,19,32,0));
        }
    }

    // Exercise the application's injected decoder on a real backup worker.
    // A fresh queue gets a copy with a damaged entry and an intact manifest.
    static async Task Retention(string parent,byte[] png,Action<bool,string> check)
    {
        string root=Directory.CreateDirectory(Path.Combine(parent,"retention")).FullName;
        string source=Path.Combine(root,"source"),queue=Directory.CreateDirectory(Path.Combine(root,"queue")).FullName;
        Directory.CreateDirectory(Path.Combine(root,"shots"));
        CreateSample(Path.Combine(root,"shots","one.png"),png);
        bool unreadable=false;
        int reads=0;
        string? late=null;
        using var db=new Store(root,decodePicture:stream=>{
            if(unreadable)throw new IOException("temporary read failure");
            if(late!=null){CreateSample(late,[7]);late=null;}
            reads++;
            GalleryBitmap.CheckBackup(stream);
        });
        var data=new LibraryState{Captures=[new(){Path="shots/one.png"}],Seasons=[new(){Name="Archive"}]};
        string manual=Path.Combine(root,"manual.zip");
        db.Save(data);
        db.Backup(manual);
        var good=File.ReadAllBytes(manual);
        unreadable=true;
        var partial=Path.Combine(root,"unknown.zip");
        check(Refused(()=>db.Backup(manual))&&good.SequenceEqual(File.ReadAllBytes(manual))&&
            !db.Backup(partial,false)&&db.Preview(partial).Contains("无法核验"),"unverified decoder protects original");
        unreadable=false;
        var item=data.Captures.Single();
        item.Path="../outside.png";
        db.Save(data);
        string invalid=Path.Combine(root,"invalid-record.zip");
        check(Refused(()=>db.Backup(manual))&&good.SequenceEqual(File.ReadAllBytes(manual))&&
            !db.Backup(invalid,false)&&db.Preview(invalid).Contains("无法核验"),"unresolved registration cannot evict a good ZIP");
        item.Path="shots/one.png";
        db.Save(data);
        var conflict=late=Path.Combine(root,"late.zip");
        check(Refused(()=>db.Backup(conflict))&&File.ReadAllBytes(conflict) is [7],"concurrent destination protected");
        db.Backup(manual);
        check(!db.Preview(manual).Contains("损坏"),"verified replacement is readable");
        for(int i=1;i<=3;i++){
            data.Seasons.Single().Rating=i;
            db.Save(data);
            await db.BackupBeforeChangeAsync(source,true);
        }
        var paths=Directory.GetFiles(source,"*.zip").Order(StringComparer.Ordinal).ToArray();
        for(int i=0;i<paths.Length;i++){
            var bytes=File.ReadAllBytes(paths[i]);
            if(i==1){
                int start=bytes.AsSpan().IndexOf(png);
                if(start<0)throw new InvalidDataException("Expected an uncompressed image");
                bytes[start+19]^=1;
            }
            CreateSample(Path.Combine(queue,Path.GetFileName(paths[i])),bytes);
        }
        var oldest=Path.Combine(queue,Path.GetFileName(paths[0]));
        var corrupt=Path.Combine(queue,Path.GetFileName(paths[1]));
        var watch=System.Diagnostics.Stopwatch.StartNew();
        reads=0;
        await db.BackupBeforeChangeAsync(Path.Combine(root,"new-queue"),true);
        check(reads==1,$"no rotation, {reads} decode, {watch.Elapsed.TotalMilliseconds:F2} ms");
        watch.Restart();
        reads=0;
        await db.BackupBeforeChangeAsync(queue,true);
        check(File.Exists(oldest)&&File.Exists(corrupt)&&reads==2&&Directory.GetFiles(queue,"*.zip").Length==4,
            $"rotation ignores corrupt ZIP, {reads} decodes, {watch.Elapsed.TotalMilliseconds:F2} ms");
        await db.BackupBeforeChangeAsync(queue,true);
        check(!File.Exists(oldest)&&File.Exists(corrupt)&&File.Exists(paths[0])&&
            Directory.GetFiles(queue,"*.zip").Length==4,"rotation resumes when enough verified copies exist");
    }

    static int Marker(byte[] jpeg,byte code)
    {
        for(int i=2;i+4<=jpeg.Length&&jpeg[i]==0xff;){
            if(jpeg[i+1]==code)return i;
            if(jpeg[i+1]==0xda)break;
            i+=2+BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(i+2));
        }
        throw new InvalidDataException("Missing JPEG marker "+code);
    }

    static byte[] Replace(byte[] valid,int offset,byte expected,byte value)
    {
        if(valid[offset]!=expected)throw new InvalidDataException("Unexpected WPF encoder output");
        var damaged=valid.ToArray();
        damaged[offset]=value;
        return damaged;
    }

    static void Decode(string path)
    {
        using var input=File.OpenRead(path);
        if(GalleryBitmap.Read(input,256) is not {Width:32,Height:24})throw new InvalidDataException("Image dimensions");
    }

    static bool Decodable(string path)
    {
        try{Decode(path);return true;}
        catch(Exception e)when(e is FormatException or InvalidDataException or NotSupportedException){return false;}
    }

    static bool Refused(Action write)
    {
        try{write();return false;}catch(IOException){return true;}
    }

    static Store Open(string root)=>new Store(root,decodePicture:GalleryBitmap.CheckBackup);

    static void CreateSample(string path,byte[] contents)
    {
        using var output=File.Open(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        output.Write(contents);
    }

    static async Task Exercise(string folder,string suffix,byte[] valid,byte[] damaged,bool custom,Action<bool,string> check)
    {
        string root=Path.Combine(folder,"profile");
        using var db=Open(root);
        var data=new LibraryState();
        var archive=new GalleryArchive(data.Captures,()=>db.Save(data),data.Gallery);
        var files=new GalleryFiles(root,archive,Decode);
        string source=Path.Combine(folder,"input"+suffix);
        CreateSample(source,valid);
        await files.ImportAsync([source]);
        if(custom)await files.MoveAsync(Directory.CreateDirectory(Path.Combine(folder,"disk")).FullName,true);
        var item=archive.All().Single();
        string path=GalleryPaths.Resolve(root,item.StorageRoot,item.Path);
        string manual=Path.Combine(folder,"manual.zip");
        string daily=Path.Combine(folder,"daily");
        bool complete=db.Backup(manual,false);
        check(complete&&files.Inspect(item)==GalleryPicture.Available&&!db.Preview(manual).Contains("损坏"),"valid control");
        var protectedBytes=File.ReadAllBytes(manual);
        // Simulate different contents with two immutable files. Only switch
        // the isolated profile's registration, leaving both images intact.
        string relative="shots/gallery/invalid"+suffix;
        string invalid=GalleryPaths.Resolve(root,item.StorageRoot,relative);
        CreateSample(invalid,damaged);
        archive.Relocate([(item,item.StorageRoot,relative)]);
        var broken=archive.All().Single();
        check(!Decodable(invalid)&&files.Inspect(broken)==GalleryPicture.Damaged,"decoder and gallery reject damaged sample");
        check(Refused(()=>db.Backup(manual))&&protectedBytes.SequenceEqual(File.ReadAllBytes(manual)),"manual ZIP unchanged");
        check(Refused(()=>db.AutoBackup(daily))&&!Directory.EnumerateFiles(daily,"*.zip").Any(),"no damaged daily backup");
        string partial=Path.Combine(folder,"salvage.zip");
        bool partialResult=db.Backup(partial,false);
        string restored=Path.Combine(folder,"restore");
        using var copy=Open(restored);
        var saved=copy.Restore(partial).Captures.Single();
        check(!partialResult&&copy.Preview(partial).Contains("1 张损坏")&&saved.Id==item.Id&&
            File.ReadAllBytes(GalleryPaths.Resolve(restored,saved.StorageRoot,saved.Path)).SequenceEqual(damaged),
            "preview warns and salvage retains original bytes");
        archive.Relocate([(broken,item.StorageRoot,item.Path)]);
        db.AutoBackup(daily);
        foreach(string zip in new[]{manual,Directory.EnumerateFiles(daily,"*.zip").Single()}){
            string location=Path.Combine(folder,zip==manual?"from-manual":"from-daily");
            using var healthy=Open(location);
            var row=healthy.Restore(zip).Captures.Single();
            string file=GalleryPaths.Resolve(location,row.StorageRoot,row.Path);
            check(row.Id==item.Id&&row.StorageRoot==""&&File.ReadAllBytes(file).SequenceEqual(valid)&&Decodable(file),
                (zip==manual?"manual":"repaired daily")+" restores decodable original");
        }
        check(File.ReadAllBytes(source).SequenceEqual(valid)&&File.ReadAllBytes(path).SequenceEqual(valid)&&
            File.ReadAllBytes(invalid).SequenceEqual(damaged),"source and both fixtures unchanged");
    }
}
