#if !EMBED_MISANS
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;

namespace AnimeDesk;

/// <summary>User-provided, unchanged Xiaomi fonts. Never use a portable profile or an archive path as the target.</summary>
internal sealed class LocalMiSans
{
    internal static readonly LocalMiSans Current = new(
#if VERIFY
        Path.Combine(AppContext.BaseDirectory,"verification-local")
#else
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
#endif
    );
    // Same original faces and SHA-256 values as build/MiSans.Resources.ps1.
    static readonly (string Name,int Weight,int Bytes,string Hash)[] Faces = [
        ("MiSans-Regular.ttf",330,8122324,"9C120F0A849BC0AA5048DAAE2A3C0F6EECD828B5B33FCE682A9622833F5FEEA6"),
        ("MiSans-Demibold.ttf",450,8066052,"209BC982DDA59DC05F6DDA1C6145B91DEA8FD24A28F903FE7F009313B06DC8E3"),
        ("MiSans-Semibold.ttf",520,8034980,"77C23F31AE124867778344970155A0C8D34A89897DEDAAB81AEEE82FF00A4CE6")
    ];
    const string Active="YumeCream.active", Remove="YumeCream.remove";
    static ReadOnlySpan<byte> Marker => "YumeCream local MiSans 4.009 v1"u8;
    readonly string local,folder;
    internal bool Selected {get;private set;}
    internal bool PendingRemoval {get;private set;}
    internal bool Rejected {get;private set;}

    internal LocalMiSans(string applicationData)
    {
        local=applicationData;
        folder=Path.Combine(local,"YumeCream","LocalFonts","4.009");
    }

    internal static bool Recoverable(Exception e) => e is IOException or UnauthorizedAccessException or InvalidDataException
        or ArgumentException or NotSupportedException or FormatException or InvalidOperationException
        or System.Runtime.InteropServices.COMException or System.Security.SecurityException;

    // Reject redirected app folders, junctions and file links before enumerating
    // a WPF font collection, writing files, or acting on a removal marker.
    bool SafeRoot(bool create)
    {
        if(!Path.IsPathFullyQualified(local)||local.StartsWith(@"\\")||new DriveInfo(local).DriveType==DriveType.Network)return false;
        string path=local;
        foreach(string part in new[]{"YumeCream","LocalFonts","4.009"}){
            path=Path.Combine(path,part);
            if(create&&part!="4.009")Directory.CreateDirectory(path);
            if(!Directory.Exists(path))return create&&part=="4.009";
            if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))return false;
        }
        return true;
    }
    static bool Regular(string path,int bytes)
    {
        var info=new FileInfo(path);
        return info.Exists&&!info.Attributes.HasFlag(FileAttributes.ReparsePoint)&&info.Length==bytes;
    }
    bool OwnMarker(string name)
    {
        string path=Path.Combine(folder,name);
        return Regular(path,Marker.Length)&&Marker.SequenceEqual(File.ReadAllBytes(path));
    }
    static bool Verified(string file,int bytes,string hash)
    {
        if(!Regular(file,bytes))return false;
        using var input=File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(input))==hash;
    }
    internal bool IsFace(GlyphTypeface face)
    {
        if(!face.FontUri.IsFile||face.StyleSimulations!=StyleSimulations.None)return false;
        foreach(var f in Faces)
            if(f.Weight==face.Weight.ToOpenTypeWeight())
                return string.Equals(face.FontUri.LocalPath,Path.Combine(folder,f.Name),StringComparison.OrdinalIgnoreCase);
        return false;
    }
    internal FontFamily? Load()
    {
        try{
            if(!SafeRoot(false))return null;
            if(OwnMarker(Remove)){FinishRemoval();return null;}
            if(!OwnMarker(Active))return null;
            Selected=true;
            Rejected=true;
            // WPF scans the complete directory. Never present additional or
            // unauthenticated files to the font parser.
            if(Directory.EnumerateFileSystemEntries(folder).Take(Faces.Length+2).Count()!=Faces.Length+1||
                !Faces.All(f=>Verified(Path.Combine(folder,f.Name),f.Bytes,f.Hash)))return null;
            var family=new FontFamily(new Uri(folder+Path.DirectorySeparatorChar,UriKind.Absolute),"./#MiSans");
            foreach(var f in Faces){
                var type=new Typeface(family,FontStyles.Normal,FontWeight.FromOpenTypeWeight(f.Weight),FontStretches.Normal);
                if(!type.TryGetGlyphTypeface(out var face)||!IsFace(face)||face.Weight.ToOpenTypeWeight()!=f.Weight||
                   !"番剧播放".All(c=>face.CharacterToGlyphMap.TryGetValue(c,out var glyph)&&glyph!=0))return null;
            }
            Rejected=false;
            return family;
        }catch(Exception ex) when(Recoverable(ex)){return null;}
    }

    internal void Import(string archive)
    {
        if(!SafeRoot(true)||Directory.Exists(folder))throw new IOException("字体目录已存在或不可用。");
        using var input=File.OpenRead(archive);
        if(input.Length>512L*1024*1024)throw new InvalidDataException();
        using var zip=new ZipArchive(input,ZipArchiveMode.Read);
        if(zip.Entries.Count>1024)throw new InvalidDataException();
        string stage=Path.Combine(Path.GetDirectoryName(folder)!,".import-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        var written=new List<string>();
        void Write(string name,ReadOnlySpan<byte> data)
        {
            string target=Path.Combine(stage,name);
            using var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            written.Add(target);
            output.Write(data);
        }
        try{
            foreach(var f in Faces){
                var matches=zip.Entries.Where(e=>e.FullName=="MiSans/ttf/"+f.Name).Take(2).ToArray();
                if(matches.Length!=1||matches[0].Length!=f.Bytes)throw new InvalidDataException();
                using var entry=matches[0].Open();
                byte[] data=new byte[f.Bytes];
                entry.ReadExactly(data);
                if(entry.ReadByte()!=-1||Convert.ToHexString(SHA256.HashData(data))!=f.Hash)throw new InvalidDataException();
                Write(f.Name,data);
            }
            Write(Active,Marker);
            Directory.Move(stage,folder); // A concurrent import may win. Never replace an existing directory.
            Selected=true;
        }catch{
            try{
                foreach(var file in written)File.Delete(file);
                Directory.Delete(stage,false);
            }catch(Exception ex) when(Recoverable(ex)){}
            throw;
        }
    }

    internal void RestoreSystem()
    {
        if(!SafeRoot(false)||!OwnMarker(Active))throw new IOException();
        File.Move(Path.Combine(folder,Active),Path.Combine(folder,Remove));
        PendingRemoval=true;
        Selected=false;
    }
    // A user explicitly chose removal. Retry on next launch if another
    // instance still holds a file, and leave foreign or modified files alone.
    void FinishRemoval()
    {
        foreach(var f in Faces){
            string file=Path.Combine(folder,f.Name);
            if(Verified(file,f.Bytes,f.Hash))File.Delete(file);
        }
        File.Delete(Path.Combine(folder,Remove));
        Directory.Delete(folder,false);
    }
}
#endif
