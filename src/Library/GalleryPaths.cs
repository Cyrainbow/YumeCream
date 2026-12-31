using System.IO;

namespace AnimeDesk;

// Only a local, application-managed subtree can be addressed by a capture.
// Both old Windows separators and the portable form used by backups are valid.
internal static class GalleryPaths
{
    internal static bool Disconnected(string root)
    {
        if(!Path.IsPathFullyQualified(root)||root[1]!=':'||!char.IsAsciiLetter(root[0]))return false;
        var drive=new DriveInfo(root[..1]);
        return drive.DriveType==DriveType.NoRootDirectory||drive.DriveType==DriveType.Removable&&!drive.IsReady;
    }

    internal static bool ValidPart(string part)
    {
        if(part.Length==0||part.EndsWith('.')||part.EndsWith(' ')||part.IndexOfAny(Path.GetInvalidFileNameChars())>=0)return false;
        var dot=part.IndexOf('.');
        var first=(dot<0?part:part[..dot]).TrimEnd(' ').ToUpperInvariant();
        if(first is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$")return false;
        return first.Length!=4||first[..3] is not ("COM" or "LPT")||!"0123456789¹²³".Contains(first[3]);
    }

    internal static void CheckLocal(string path)
    {
        if(!Path.IsPathFullyQualified(path)||path[1]!=':'||!char.IsAsciiLetter(path[0])||
            new DriveInfo(path[..1]).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException("请使用已连接的本地磁盘。");
        var current=Path.GetPathRoot(path)!;
        foreach(var part in Path.TrimEndingDirectorySeparator(path)[current.Length..].Split(['\\','/'])){
            if(part.Length==0&&path.Length==current.Length)break;
            if(!ValidPart(part))throw new InvalidDataException("图片路径无效。");
            current=Path.Combine(current,part);
            try{
                if(File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("图片路径包含链接，请选择其他位置。");
            }catch(FileNotFoundException){}
            catch(DirectoryNotFoundException){}
        }
    }

    internal static string Shots(string profile,string storageRoot)
    {
        string target=string.IsNullOrEmpty(storageRoot)?Path.Combine(profile,"shots"):
            Path.Combine(storageRoot,"YumeCream","shots");
        CheckLocal(target);
        return target;
    }

    // Compare managed locations without probing a possibly disconnected volume.
    internal static string Key(string profile,string storageRoot,string path)=>
        Path.GetFullPath(Path.Combine(string.IsNullOrEmpty(storageRoot)?profile:Path.Combine(storageRoot,"YumeCream"),path));

    // Comparison only. Match old artwork references as displayed by the
    // profile, never use these names to admit a managed file or ZIP entry.
    internal static string? ArtworkName(string directory,string? path)
    {
        if(string.IsNullOrWhiteSpace(path)||Path.IsPathRooted(path)||path.Contains('\0'))return null;
        var name=Path.GetRelativePath(directory,Path.GetFullPath(path,directory)).Replace('\\','/');
        return Path.IsPathRooted(name)||name is "." or ".."||name.StartsWith("../",StringComparison.Ordinal)?null:name;
    }

    // Artwork is always relative to the profile, even when new captures go
    // to a different disk. No file probes or mutable rows cross this boundary.
    internal static IReadOnlySet<string> Artwork(string profile,IEnumerable<Season> seasons,string? heroImage)
    {
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string directory=Path.GetFullPath(profile);
        void Keep(string? relative)
        {
            if(ArtworkName(directory,relative) is {} name)paths.Add(Key(directory,"",name));
        }
        Keep(heroImage);
        foreach(var season in seasons){Keep(season.Cover);Keep(season.Background);}
        return paths;
    }

    internal static string Resolve(string profile,string storageRoot,string path)
    {
        var parts=path.Split(['\\','/']);
        if(parts.Length<2||!parts[0].Equals("shots",StringComparison.OrdinalIgnoreCase)||!parts.All(ValidPart)||
            Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".bmp"))
            throw new InvalidDataException("图片不在截图库管理范围内。");
        string target=Path.Combine(string.IsNullOrEmpty(storageRoot)?profile:Path.Combine(storageRoot,"YumeCream"),
            Path.Combine(parts));
        CheckLocal(target);
        return target;
    }

    internal static string? TryResolve(string profile,string storageRoot,string path)
    {
        try{return Resolve(profile,storageRoot,path);}
        catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException){
            return null;
        }
    }
}
