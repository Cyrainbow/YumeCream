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
