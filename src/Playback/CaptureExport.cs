using System.IO;

namespace AnimeDesk;

// Shared by the immediate preview and the library. Never truncate an existing
// destination until the entire source has been copied to the same volume.
internal static class CaptureExport
{
    internal static bool Copy(string source,string destination,bool overwrite=true)
    {
        var target=Path.GetFullPath(destination);
        if(Path.GetFullPath(source).Equals(target,StringComparison.OrdinalIgnoreCase))return false;
        var temp=Path.Combine(Path.GetDirectoryName(target)!,"."+Guid.NewGuid().ToString("N")+".tmp");
        try{
            File.Copy(source,temp);
            File.Move(temp,target,overwrite);
            return true;
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
}
