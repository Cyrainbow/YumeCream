using System.IO;

namespace AnimeDesk;

// Distinguish positive evidence of damage from an inconclusive read. Only
// a missing or malformed original may be unlinked without recycling a file.
internal enum GalleryPicture { Available, Missing, Damaged, Offline, Locked, Denied, Unreadable }

internal static class GalleryPictureCheck
{
    internal static GalleryPicture Inspect(string profile,GalleryItem item,Action<string>? decode)
    {
        try{
            if(GalleryPaths.Disconnected(item.StorageRoot))return GalleryPicture.Offline;
            var path=GalleryPaths.Resolve(profile,item.StorageRoot,item.Path);
            using var input=File.OpenRead(path);
            if(input.Length==0)return GalleryPicture.Damaged;
            if(input.Length>256L<<20)return GalleryPicture.Unreadable;
            try{
                var probe=new GalleryImageProbe(path,input.Length);
                Span<byte> block=stackalloc byte[8192];
                int read;
                while((read=input.Read(block))>0)probe.Append(block[..read]);
                if(input.Position!=input.Length)return GalleryPicture.Unreadable;
                if(!probe.Complete)return GalleryPicture.Damaged;
                decode?.Invoke(path);
            }catch(Exception ex)when(ex is InvalidDataException or FormatException or NotSupportedException){
                return GalleryPicture.Damaged;
            }
            return GalleryPicture.Available;
        }catch(FileNotFoundException){return GalleryPicture.Missing;}
        catch(DriveNotFoundException){return GalleryPicture.Offline;}
        catch(DirectoryNotFoundException){return GalleryPicture.Missing;}
        catch(UnauthorizedAccessException){return GalleryPicture.Denied;}
        catch(IOException ex)when((ex.HResult&0xffff) is 32 or 33){return GalleryPicture.Locked;}
        catch(IOException ex)when((ex.HResult&0xffff) is 15 or 21 or 1167){return GalleryPicture.Offline;}
        catch(Exception){return GalleryPicture.Unreadable;}
    }
}
