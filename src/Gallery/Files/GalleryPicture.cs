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
                CheckHeader(input,path);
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

    internal static void CheckHeader(Stream input,string source)
    {
        Span<byte> header=stackalloc byte[8];
        if(input.Length<header.Length)throw new InvalidDataException("图片文件不完整。");
        input.ReadExactly(header);
        bool recognized=Path.GetExtension(source).ToLowerInvariant() switch{
            ".png"=>header[0]==0x89&&header[1..].SequenceEqual("PNG\r\n\u001a\n"u8)&&input.Length>=45,
            ".jpg" or ".jpeg"=>header[0]==0xff&&header[1]==0xd8&&header[2]==0xff&&input.Length>=16,
            ".bmp"=>header[..2].SequenceEqual("BM"u8)&&input.Length>=26,
            _=>false
        };
        input.Position=0;
        if(!recognized)throw new InvalidDataException("请选择有效的 PNG、JPEG 或 BMP 图片。");
    }
}
