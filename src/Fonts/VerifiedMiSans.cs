using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;

namespace AnimeDesk;

// Only this read-only portion is linked into the silent overlay. It cannot
// download or install fonts, finish removal or discover a profile from IPC.
internal sealed partial class LocalMiSans
{
    internal static readonly LocalMiSans Current = new(
#if VERIFY
        Path.Combine(AppContext.BaseDirectory,"verification-local")
#else
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
#endif
    );
    // Accept only the original Xiaomi files from the supported release.
    static readonly (string Name,int Weight,int Bytes,string Hash)[] Faces = [
        ("MiSans-Regular.ttf",330,8122324,"9C120F0A849BC0AA5048DAAE2A3C0F6EECD828B5B33FCE682A9622833F5FEEA6"),
        ("MiSans-Demibold.ttf",450,8066052,"209BC982DDA59DC05F6DDA1C6145B91DEA8FD24A28F903FE7F009313B06DC8E3"),
        ("MiSans-Semibold.ttf",520,8034980,"77C23F31AE124867778344970155A0C8D34A89897DEDAAB81AEEE82FF00A4CE6")
    ];
    const string Active="YumeCream.active", Remove="YumeCream.remove";
    internal const string Agreement="MiSans-Agreement.pdf", OfficialAgreement="MiSans字体知识产权许可协议.pdf";
    const int AgreementBytes=79535;
    const string AgreementHash="4A93A27CD2BD81B3B5ECFD0A853144A876FA26938A93A68443C67D74172FCB86";
    static ReadOnlySpan<byte> Marker => "YumeCream local MiSans 4.009 v2"u8;
    static ReadOnlySpan<byte> LegacyMarker => "YumeCream local MiSans 4.009 v1"u8;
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
    bool CheckRoot(Action<string>? ensureParent=null,bool parentOnly=false)
    {
        if(!Path.IsPathFullyQualified(local)||local.StartsWith(@"\\")||new DriveInfo(local).DriveType==DriveType.Network)return false;
        string path=local;
        foreach(string part in new[]{"YumeCream","LocalFonts","4.009"}){
            if(parentOnly&&part=="4.009")return true;
            path=Path.Combine(path,part);
            if(part!="4.009")ensureParent?.Invoke(path);
            if(!Directory.Exists(path))return ensureParent!=null&&part=="4.009";
            if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))return false;
        }
        return true;
    }
    static bool Regular(string path,int bytes)
    {
        var info=new FileInfo(path);
        return info.Exists&&!info.Attributes.HasFlag(FileAttributes.ReparsePoint)&&info.Length==bytes;
    }
    bool OwnMarker(string name,out bool legacy)
    {
        legacy=false;
        string path=Path.Combine(folder,name);
        if(!Regular(path,Marker.Length))return false;
        byte[] marker=File.ReadAllBytes(path);
        legacy=LegacyMarker.SequenceEqual(marker);
        return legacy||Marker.SequenceEqual(marker);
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
    internal FontFamily? ReadVerified(Action<bool>? cleanup=null)
    {
        try{
            // A live window may still hold a glyph cache for these files.
            // Switch faces immediately, remove the files on next launch.
            if(PendingRemoval)return null;
            if(!CheckRoot())return null;
            if(OwnMarker(Remove,out bool prior)){cleanup?.Invoke(prior);return null;}
            if(!OwnMarker(Active,out bool legacy))return null;
            Selected=true;
            Rejected=true;
            // WPF scans the complete directory. Never present additional or
            // unauthenticated files to the font parser.
            int count=Faces.Length+(legacy?1:2);
            if(Directory.EnumerateFileSystemEntries(folder).Take(count+1).Count()!=count||
                (!legacy&&!Verified(Path.Combine(folder,Agreement),AgreementBytes,AgreementHash))||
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
}
