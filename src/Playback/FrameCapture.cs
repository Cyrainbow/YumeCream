using System.IO;

namespace AnimeDesk;

// Borrow the caller's decoder synchronously on its owner thread. The caller
// owns the two staging paths and publishes only the variants returned here.
internal static class FrameCapture
{
    internal static bool HasSubtitles(MpvClient core)=>core.Number("sid")>0;

    internal static (double Position,bool Clean,bool Subtitles) Write(MpvClient core,CaptureMode mode,
        double fallbackPosition,double subtitlePosition,string plain,string captioned)
    {
        bool subs=mode!=CaptureMode.Clean && HasSubtitles(core);
        bool clean=mode!=CaptureMode.Subtitles || !subs;
        // Freeze a pair on one decoded frame. Leave a previously paused player paused.
        bool resume=clean && subs && !core.Flag("pause");
        double position;
        try {
            if(resume && core.Command("set","pause","yes")<0)throw new InvalidOperationException();
            position=core.Number("time-pos",fallbackPosition);
            if(clean)WriteFrame(core,plain,false,subtitlePosition);
            if(subs){
                try { WriteFrame(core,captioned,true,subtitlePosition); }
                catch(Exception ex) when(clean && ex is IOException or UnauthorizedAccessException){
                    throw new CaptionWriteFailed(position,ex);
                }
            }
        }
        finally {if(resume)core.Set("pause",false);}
        // A track may be selected during a gap between lines. Compare the
        // encoded images, since bitmap and ASS drawing cues may have no text.
        if(clean && subs){
            try { if(SamePng(plain,captioned))subs=false; }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){
                throw new CaptionWriteFailed(position,ex);
            }
        }
        return (position,clean,subs);
    }

    static void WriteFrame(MpvClient core,string path,bool subtitles,double subtitlePosition)
    {
        bool reveal=subtitles && !core.Flag("sub-visibility");
        double pos=subtitles?core.Number("sub-pos",subtitlePosition):subtitlePosition;
        try {
            // Restore the normal subtitle position for the file: the controls
            // temporarily lift plain-text cues to keep them readable on screen.
            if(pos!=subtitlePosition)core.Set("sub-pos",subtitlePosition);
            if(reveal)core.Set("sub-visibility",true);
            if(core.Command("screenshot-to-file",path,subtitles?"subtitles":"video")<0 ||
               !File.Exists(path) || new FileInfo(path).Length==0)throw new IOException();
        }
        finally {
            if(reveal)core.Set("sub-visibility",false);
            if(pos!=subtitlePosition)core.Set("sub-pos",pos);
        }
    }

    static bool SamePng(string a,string b)
    {
        using var first=File.OpenRead(a);
        using var second=File.OpenRead(b);
        if(first.Length!=second.Length)return false;
        Span<byte> left=stackalloc byte[8192];
        Span<byte> right=stackalloc byte[left.Length];
        while(first.Read(left) is int n && n>0){
            second.ReadExactly(right[..n]);
            if(!left[..n].SequenceEqual(right[..n]))return false;
        }
        return true;
    }
}
