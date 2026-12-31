using System.Buffers.Binary;
using System.IO;

namespace AnimeDesk;

// Inspect the bytes already flowing through the archive. Memory is independent
// of the file size and the input need not be seekable (ZIP entries). This is
// a structural check, not a substitute for decoding pixels in the viewer.
internal sealed class GalleryImageProbe(string name,long length)
{
    readonly string extension=Path.GetExtension(name).ToLowerInvariant();
    byte[] field=new byte[34];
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

    // Read only the DIB fields needed to relate the pixel offset, plane
    // count, row layout and compression to the declared size.
    void Bitmap(ReadOnlySpan<byte> bytes)
    {
        if(filled<18){
            if(!Fill(ref bytes,18))return;
            filled=18;
        }
        uint dib=BinaryPrimitives.ReadUInt32LittleEndian(field.AsSpan(14));
        bool core=dib==12;
        if(!core&&dib<16){invalid=true;return;}
        if(!Fill(ref bytes,core?26:dib<20?30:34))return;
        uint size=BinaryPrimitives.ReadUInt32LittleEndian(field.AsSpan(2));
        uint start=BinaryPrimitives.ReadUInt32LittleEndian(field.AsSpan(10));
        int width=core?BinaryPrimitives.ReadUInt16LittleEndian(field.AsSpan(18)):BinaryPrimitives.ReadInt32LittleEndian(field.AsSpan(18));
        int height=core?BinaryPrimitives.ReadUInt16LittleEndian(field.AsSpan(20)):BinaryPrimitives.ReadInt32LittleEndian(field.AsSpan(22));
        ushort planes=BinaryPrimitives.ReadUInt16LittleEndian(field.AsSpan(core?22:26));
        ushort bits=BinaryPrimitives.ReadUInt16LittleEndian(field.AsSpan(core?24:28));
        uint compression=dib<20?0:BinaryPrimitives.ReadUInt32LittleEndian(field.AsSpan(30));
        ended=start>=14L+dib&&start<size&&size<=length&&planes==1&&width>0&&height is not (0 or int.MinValue)&&
            FitsBitmap(dib,compression,width,height,bits,start,size-start);
        invalid=!ended;
    }

    static bool FitsBitmap(uint dib,uint compression,int width,int height,int bits,uint start,uint available)
    {
        // OS/2 2.x uses different codes for Huffman 1D and 24-bit RLE.
        if(dib==64&&compression is 3 or 4)return height>0&&bits==(compression==3?1:24);
        if(compression is 1 or 2)return height>0&&bits==(compression==1?8:4);
        if(compression is 4 or 5)return height>0&&bits==0; // embedded JPEG or PNG
        if(compression is 3 or 6){
            if(bits is not (16 or 32)||start<14+(compression==3?52:56))return false;
        }else if(compression!=0||bits is not (1 or 2 or 4 or 8 or 16 or 24 or 32))return false;
        // Rows are DWORD-aligned. Divide before comparing so even extreme
        // dimensions cannot overflow and turn an invalid image into a match.
        long stride=((long)width*bits+31)/32*4;
        return Math.Abs(height)<=available/stride;
    }

    // Only SOF, SOS and DNL payloads need a bounded buffer. Skip other
    // length-delimited segments, including embedded EXIF thumbnails.
    bool segment,scan,needsLines;
    byte marker,frame;
    byte[] components=[];
    int componentCount;

    bool JpegFrame(ReadOnlySpan<byte> data)
    {
        if(data.Length<9||data.Length!=6+3*data[5]||BinaryPrimitives.ReadUInt16BigEndian(data[3..])==0)return false;
        bool precision=marker switch{
            0xc0=>data[0]==8,
            0xc3 or 0xc7 or 0xcb or 0xcf=>data[0] is >=2 and <=16,
            _=>data[0] is 8 or 12
        };
        if(!precision)return false;
        componentCount=data[5];
        if(components.Length<componentCount)components=new byte[componentCount];
        for(int i=0;i<componentCount;i++){
            var c=data[(6+3*i)..];
            if(components.AsSpan(0,i).Contains(c[0])||(c[1]>>4) is 0 or >4||(c[1]&15) is 0 or >4||c[2]>3)
                return false;
            components[i]=c[0];
        }
        needsLines=BinaryPrimitives.ReadUInt16BigEndian(data[1..])==0;
        frame=marker;
        scan=false;
        return true;
    }

    bool JpegScan(ReadOnlySpan<byte> data)
    {
        if(data.Length<6||data[0] is 0 or >4||data.Length!=4+2*data[0]||data[0]>componentCount)return false;
        int maxTable=frame==0xc0?1:3;
        for(int i=1;i<1+2*data[0];i+=2){
            if(!components.AsSpan(0,componentCount).Contains(data[i])||(data[i+1]>>4)>maxTable||(data[i+1]&15)>maxTable)return false;
            for(int j=1;j<i;j+=2)if(data[j]==data[i])return false;
        }
        scan=true;
        return true;
    }

    bool JpegHeader(ReadOnlySpan<byte> data)
    {
        if(marker==0xda)return JpegScan(data);
        if(marker!=0xdc)return JpegFrame(data);
        // A zero SOF height is valid if DNL supplies the number of lines.
        if(!scan||data.Length!=2||BinaryPrimitives.ReadUInt16BigEndian(data)==0)return false;
        needsLines=false;
        return true;
    }

    void Jpeg(ReadOnlySpan<byte> bytes)
    {
        while(!bytes.IsEmpty&&!invalid&&!ended){
            if(segment){
                if(!Fill(ref bytes,2))return;
                remaining=BinaryPrimitives.ReadUInt16BigEndian(field)-2;
                if(remaining<0){invalid=true;return;}
                segment=false;
            }
            if(marker!=0){
                // The largest frame header has 255 three-byte components.
                const int maxFrame=6+3*255;
                if(remaining>maxFrame){invalid=true;return;}
                if(remaining>field.Length)field=new byte[maxFrame];
                if(!Fill(ref bytes,(int)remaining))return;
                if(!JpegHeader(field.AsSpan(0,(int)remaining))){invalid=true;return;}
                remaining=0;
                marker=0;
                continue;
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
            byte code=bytes[0];
            bytes=bytes[1..];
            if(code==0xff)continue;
            ff=false;
            if(code is 0 or 1 or >=0xd0 and <=0xd7)continue;
            if(code==0xd9){ended=scan&&!needsLines;invalid=!ended;return;}
            if(code is 0xda or 0xdc or (>=0xc0 and <=0xcf and not (0xc4 or 0xc8 or 0xcc)))marker=code;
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
