using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Windows.Media;

namespace AnimeDesk;

/// <summary>User-provided, unchanged Xiaomi fonts. Never use a portable profile or an archive path as the target.</summary>
internal sealed partial class LocalMiSans
{
    bool SafeRoot(bool create,bool parentOnly=false)
        =>CheckRoot(create?path=>Directory.CreateDirectory(path):null,parentOnly);
    internal FontFamily? Load()=>ReadVerified(FinishRemoval);

    internal static string? FindAgreement(string archive)
    {
        foreach(string name in new[]{OfficialAgreement,Agreement}){
            string path=Path.Combine(Path.GetDirectoryName(archive)!,name);
            if(Verified(path,AgreementBytes,AgreementHash))return path;
        }
        return null;
    }
    internal string? SavedAgreement()
    {
        try{
            string path=Path.Combine(folder,Agreement);
            return SafeRoot(false)&&Verified(path,AgreementBytes,AgreementHash)?path:null;
        }catch(Exception ex) when(Recoverable(ex)){return null;}
    }
    internal void Import(string archive,byte[] agreement,CancellationToken token=default)
    {
        using var input=File.OpenRead(archive);
        if(input.Length>512L*1024*1024)throw new InvalidDataException();
        using var zip=new ZipArchive(input,ZipArchiveMode.Read);
        if(zip.Entries.Count>1024)throw new InvalidDataException();
        Install(i=>{
            var f=Faces[i];
            var matches=zip.Entries.Where(e=>e.FullName=="MiSans/ttf/"+f.Name).Take(2).ToArray();
            if(matches.Length!=1||matches[0].Length!=f.Bytes)throw new InvalidDataException();
            return matches[0].Open();
        },agreement,token);
    }
    static void VerifyAgreement(byte[] data)
    {
        if(data.Length!=AgreementBytes||Convert.ToHexString(SHA256.HashData(data))!=AgreementHash)
            throw new InvalidDataException();
    }
    void Install(Func<int,Stream> open,byte[] agreement,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!SafeRoot(true)||Directory.Exists(folder))throw new IOException("字体目录已存在或不可用。");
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
            for(int i=0;i<Faces.Length;i++){
                token.ThrowIfCancellationRequested();
                var f=Faces[i];
                using var entry=open(i);
                byte[] data=new byte[f.Bytes];
                entry.ReadExactly(data);
                if(entry.ReadByte()!=-1||Convert.ToHexString(SHA256.HashData(data))!=f.Hash)throw new InvalidDataException();
                Write(f.Name,data);
            }
            VerifyAgreement(agreement);
            Write(Agreement,agreement);
            Write(Active,Marker);
            token.ThrowIfCancellationRequested();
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
        if(!SafeRoot(false)||!OwnMarker(Active,out _))throw new IOException();
        File.Move(Path.Combine(folder,Active),Path.Combine(folder,Remove));
        PendingRemoval=true;
        Selected=false;
    }
    // A user explicitly chose removal. Retry on next launch if another
    // instance still holds a file, and leave foreign or modified files alone.
    void FinishRemoval(bool legacy)
    {
        PendingRemoval=true;
        foreach(var f in Faces){
            string file=Path.Combine(folder,f.Name);
            if(Verified(file,f.Bytes,f.Hash))File.Delete(file);
        }
        string agreement=Path.Combine(folder,Agreement);
        if(!legacy&&Verified(agreement,AgreementBytes,AgreementHash))File.Delete(agreement);
        string marker=Path.Combine(folder,Remove);
        if(Directory.EnumerateFileSystemEntries(folder).Any(path=>!string.Equals(path,marker,StringComparison.OrdinalIgnoreCase)))return;
        File.Delete(marker);
        Directory.Delete(folder,false);
        PendingRemoval=false;
    }
}
