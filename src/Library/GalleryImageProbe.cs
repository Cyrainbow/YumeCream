using System.Buffers.Binary;
using System.IO;

namespace AnimeDesk;

// Inspect the bytes already flowing through the archive. Memory is independent
// of the file size and the input need not be seekable (ZIP entries). This is
// a structural check, not a substitute for decoding pixels in the viewer.
internal sealed class GalleryImageProbe(string name,long length)
{
    readonly string extension=Path.GetExtension(name).ToLowerInvariant();
    readonly byte[] field=new byte[26];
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
            if(!Recognized(extension,field.AsSpan(0,8),length)){invalid=true;return;}
            if(extension is ".jpg" or ".jpeg")Jpeg(field.AsSpan(2,6));
            if(extension==".bmp")filled=8;
        }
        if(extension==".png")Png(bytes);
        else if(extension==".bmp")Bitmap(bytes);
        else Jpeg(bytes);
    }

    void Bitmap(ReadOnlySpan<byte> bytes)
    {
        if(!Fill(ref bytes,26))return;
        uint size=BinaryPrimitives.ReadUInt32LittleEndian(field.AsSpan(2));
        uint start=BinaryPrimitives.ReadUInt32LittleEndian(field.AsSpan(10));
        uint dib=BinaryPrimitives.ReadUInt32LittleEndian(field.AsSpan(14));
        // OS/2 core uses 16-bit dimensions. Windows permits top-down bitmaps.
        bool dimensions=dib==12
            ? BinaryPrimitives.ReadUInt16LittleEndian(field.AsSpan(18))!=0&&BinaryPrimitives.ReadUInt16LittleEndian(field.AsSpan(20))!=0
            : dib>=16&&BinaryPrimitives.ReadInt32LittleEndian(field.AsSpan(18))>0&&
                BinaryPrimitives.ReadInt32LittleEndian(field.AsSpan(22)) is not (0 or int.MinValue);
        ended=dimensions&&start>=14L+dib&&start<size&&size<=length;
        invalid=!ended;
    }

    // Skip length-delimited segments, including EXIF thumbnails. After SOS,
    // escaped bytes and restart markers belong to the compressed scan.
    bool segment,scan,frameHeader,frame,needsLines,lineCount;
    void Jpeg(ReadOnlySpan<byte> bytes)
    {
        while(!bytes.IsEmpty&&!invalid&&!ended){
            if(segment){
                if(!Fill(ref bytes,2))return;
                remaining=BinaryPrimitives.ReadUInt16BigEndian(field)-2;
                if(remaining<0){invalid=true;return;}
                segment=false;
            }
            if(frameHeader){
                if(remaining<9){invalid=true;return;}
                if(!Fill(ref bytes,6))return;
                // Width is required in SOF. Height may be supplied later by DNL.
                if(BinaryPrimitives.ReadUInt16BigEndian(field.AsSpan(3))==0||remaining!=6+3*field[5]){
                    invalid=true;return;
                }
                needsLines=BinaryPrimitives.ReadUInt16BigEndian(field.AsSpan(1))==0;
                remaining-=6;
                frameHeader=false;
                frame=true;
            }
            if(lineCount){
                if(!scan||remaining!=2){invalid=true;return;}
                if(!Fill(ref bytes,2))return;
                if(BinaryPrimitives.ReadUInt16BigEndian(field)==0){invalid=true;return;}
                remaining=0;
                needsLines=lineCount=false;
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
            if(marker==0xd9){ended=scan&&!needsLines;invalid=!ended;return;}
            lineCount=marker==0xdc;
            frameHeader=marker is >=0xc0 and <=0xcf and not (0xc4 or 0xc8 or 0xcc);
            if(marker==0xda){
                if(!frame){invalid=true;return;}
                scan=true;
            }
            segment=true;
        }
    }

    // Respect chunk boundaries. A marker in compressed pixels or a truncated
    // chunk with a valid signature must not count as the end of a PNG.
    long remaining;
    bool inChunk,palette,last,idat,dataClosed;
    int color=-1,depth,compressionHeader;
    long compressed;
    uint crc;

    bool BeginChunk()
    {
        remaining=BinaryPrimitives.ReadUInt32BigEndian(field);
        if(remaining>int.MaxValue)return false;
        var kind=field.AsSpan(4,4);
        crc=PngCrc.Update(uint.MaxValue,kind);
        if(color<0)return kind.SequenceEqual("IHDR"u8)&&remaining==13;
        if(idat&&!kind.SequenceEqual("IDAT"u8))dataClosed=true;
        idat=kind.SequenceEqual("IDAT"u8);
        if(idat)return !dataClosed&&(color!=3||palette);
        if(kind.SequenceEqual("PLTE"u8)){
            if(palette||dataClosed||color is 0 or 4||remaining is 0 or >768||remaining%3!=0)return false;
            palette=true;
            return color!=3||remaining/3<=1<<depth;
        }
        last=kind.SequenceEqual("IEND"u8);
        if(last)return compressed>=8&&remaining==0;
        // Unknown ancillary chunks may be skipped, unlike a second IHDR
        // or an unsupported critical chunk.
        return kind[0] is >=(byte)'a' and <=(byte)'z';
    }

    bool ReadHeader()
    {
        if(BinaryPrimitives.ReadInt32BigEndian(field)<=0||BinaryPrimitives.ReadInt32BigEndian(field.AsSpan(4))<=0||
            field[10]!=0||field[11]!=0||field[12]>1)return false;
        depth=field[8];
        color=field[9];
        return color switch{
            0=>depth is 1 or 2 or 4 or 8 or 16,
            3=>depth is 1 or 2 or 4 or 8,
            2 or 4 or 6=>depth is 8 or 16,
            _=>false
        };
    }

    bool ImageData(ReadOnlySpan<byte> payload)
    {
        // All IDATs share one zlib stream. Its two-byte header may itself
        // straddle chunks. No preset dictionary is allowed in PNG.
        for(int i=0;compressed+i<2&&i<payload.Length;i++){
            compressionHeader=(compressionHeader<<8)|payload[i];
            if(compressed+i==1&&((compressionHeader&0x8f20)!=0x0800||compressionHeader%31!=0))return false;
        }
        compressed+=payload.Length;
        return true;
    }

    void Png(ReadOnlySpan<byte> bytes)
    {
        while(!bytes.IsEmpty){
            if(!inChunk){
                if(!Fill(ref bytes,8))return;
                if(!BeginChunk()){invalid=true;return;}
                inChunk=true;
            }
            if(color<0){
                if(!Fill(ref bytes,13))return;
                if(!ReadHeader()){invalid=true;return;}
                crc=PngCrc.Update(crc,field.AsSpan(0,13));
                remaining=0;
            }else if(remaining>0){
                int take=(int)Math.Min(remaining,bytes.Length);
                if(idat&&!ImageData(bytes[..take])){invalid=true;return;}
                crc=PngCrc.Update(crc,bytes[..take]);
                bytes=bytes[take..];
                remaining-=take;
                if(remaining>0)return;
            }
            if(!Fill(ref bytes,4))return;
            if(BinaryPrimitives.ReadUInt32BigEndian(field)!=~crc){invalid=true;return;}
            if(last){ended=true;return;}
            inChunk=false;
        }
    }

    // PNG uses IEEE CRC-32 (not CRC-32C). Slicing by eight bounds the
    // common large IDAT cost to a single pass with a fixed 8 KiB table.
    static class PngCrc
    {
        static readonly uint[] Table=BuildTable();

        static uint[] BuildTable()
        {
            var table=new uint[8*256];
            for(uint i=0;i<256;i++){
                uint c=i;
                for(int bit=0;bit<8;bit++)c=(c>>1)^((c&1)==0?0:0xedb88320u);
                table[i]=c;
            }
            for(int i=256;i<table.Length;i++){
                uint c=table[i-256];
                table[i]=(c>>8)^table[(byte)c];
            }
            return table;
        }

        internal static uint Update(uint value,ReadOnlySpan<byte> bytes)
        {
            var t=Table;
            while(bytes.Length>=8){
                uint low=value^BinaryPrimitives.ReadUInt32LittleEndian(bytes);
                uint high=BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]);
                value=t[7*256+(byte)low]^t[6*256+(byte)(low>>8)]^t[5*256+(byte)(low>>16)]^t[4*256+(byte)(low>>24)]^
                    t[3*256+(byte)high]^t[2*256+(byte)(high>>8)]^t[256+(byte)(high>>16)]^t[(byte)(high>>24)];
                bytes=bytes[8..];
            }
            foreach(byte b in bytes)value=(value>>8)^t[(byte)(value^b)];
            return value;
        }
    }
}
