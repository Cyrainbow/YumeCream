using System.Buffers.Binary;
using System.IO;

namespace AnimeDesk;

// Inspect the bytes already flowing through the archive. Memory is independent
// of the file size and the input need not be seekable (ZIP entries). This is
// a structural check, not a substitute for decoding pixels in the viewer.
internal sealed class GalleryImageProbe(string name,long length)
{
    readonly string extension=Path.GetExtension(name).ToLowerInvariant();
    readonly byte[] field=new byte[8];
    int filled;
    bool header,ended,invalid,ff;
    internal bool Complete=>ended&&!invalid;

    static bool Recognized(string extension,ReadOnlySpan<byte> bytes,long size)=>extension switch{
        ".png"=>size>=45&&bytes[0]==0x89&&bytes[1..].SequenceEqual("PNG\r\n\u001a\n"u8),
        ".jpg" or ".jpeg"=>size>=16&&bytes[0]==0xff&&bytes[1]==0xd8&&bytes[2]==0xff,
        ".bmp"=>size>=26&&bytes[..2].SequenceEqual("BM"u8),
        _=>false
    };

    bool Fill(ref ReadOnlySpan<byte> bytes,int count)
    {
        int take=Math.Min(count-filled,bytes.Length);
        bytes[..take].CopyTo(field.AsSpan(filled));
        bytes=bytes[take..];
        filled+=take;
        if(filled<count)return false;
        filled=0;
        return true;
    }

    internal void Append(ReadOnlySpan<byte> bytes)
    {
        if(ended||invalid)return;
        if(!header){
            if(!Fill(ref bytes,8))return;
            header=true;
            if(!Recognized(extension,field,length)){invalid=true;return;}
            if(extension is ".jpg" or ".jpeg")Jpeg(field.AsSpan(2));
            if(extension==".bmp"){
                uint size=BinaryPrimitives.ReadUInt32LittleEndian(field.AsSpan(2));
                ended=size>=26&&size<=length;
                invalid=!ended;
                return;
            }
        }
        if(extension==".png")Png(bytes);
        else Jpeg(bytes);
    }

    // Skip length-delimited segments, including EXIF thumbnails. After SOS,
    // escaped bytes and restart markers belong to the compressed scan.
    bool segment,scan;
    void Jpeg(ReadOnlySpan<byte> bytes)
    {
        while(!bytes.IsEmpty&&!invalid&&!ended){
            if(segment){
                if(!Fill(ref bytes,2))return;
                remaining=BinaryPrimitives.ReadUInt16BigEndian(field)-2;
                if(remaining<0){invalid=true;return;}
                segment=false;
            }
            if(remaining>0){
                int take=(int)Math.Min(remaining,bytes.Length);
                bytes=bytes[take..];
                remaining-=take;
                continue;
            }
            if(bytes.IsEmpty)return;
            if(!ff){
                int start=bytes.IndexOf((byte)0xff);
                if(start<0)return;
                bytes=bytes[(start+1)..];
                ff=true;
                continue;
            }
            byte marker=bytes[0];
            bytes=bytes[1..];
            if(marker==0xff)continue;
            ff=false;
            if(marker is 0 or 1 or >=0xd0 and <=0xd7)continue;
            if(marker==0xd9){ended=scan;invalid=!scan;return;}
            scan|=marker==0xda;
            segment=true;
        }
    }

    // Respect chunk boundaries. A marker in compressed pixels or a truncated
    // chunk with a valid signature must not count as the end of a PNG.
    long remaining;
    bool first=true,pixels,last;
    void Png(ReadOnlySpan<byte> bytes)
    {
        while(!bytes.IsEmpty){
            if(remaining==0){
                if(!Fill(ref bytes,8))return;
                uint size=BinaryPrimitives.ReadUInt32BigEndian(field);
                var kind=field.AsSpan(4);
                if(first&&(!kind.SequenceEqual("IHDR"u8)||size!=13)){invalid=true;return;}
                first=false;
                pixels|=kind.SequenceEqual("IDAT"u8)&&size!=0;
                last=kind.SequenceEqual("IEND"u8);
                if(last&&(!pixels||size!=0)){invalid=true;return;}
                remaining=size+4L; // payload and CRC
            }
            int take=(int)Math.Min(remaining,bytes.Length);
            bytes=bytes[take..];
            remaining-=take;
            if(last&&remaining==0){ended=true;return;}
        }
    }
}
