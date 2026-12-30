using System.IO;

namespace AnimeDesk;

// Both commands run on native workers. Keep the same frame and subtitle
// placement until both snapshots are taken, without blocking the dispatcher.
internal sealed class FrameCapture
{
    Action<bool>? release;
    bool resumeAfter;
    internal bool Holding=>release!=null;
    internal static bool HasSubtitles(MpvClient core)=>core.Number("sid")>0;

    // Pause immediately, even during a capture. A play request must not
    // advance one of the two frames while the other is still being read.
    internal void SetPaused(MpvClient core,bool paused)
    {
        if(Holding){
            resumeAfter=!paused;
            if(!paused)return;
        }
        core.Set("pause",paused);
    }

    // Explicit input takes priority over temporary screenshot settings.
    // A handoff or shutdown must never resume the outgoing decoder.
    void Release(bool resume)
    {
        var restore=release;
        release=null;
        restore?.Invoke(resume);
    }

    internal async Task<(double Position,bool Clean,bool Subtitles)> WriteAsync(MpvClient core,CaptureMode mode,
        double fallbackPosition,double subtitlePosition,string plain,string captioned,CancellationToken lifetime)
    {
        lifetime.ThrowIfCancellationRequested();
        bool subs=mode!=CaptureMode.Clean && HasSubtitles(core);
        bool clean=mode!=CaptureMode.Subtitles || !subs;
        bool freeze=clean && subs && !core.Flag("pause");
        bool reveal=subs && !core.Flag("sub-visibility");
        double pos=subs?core.Number("sub-pos",subtitlePosition):subtitlePosition;
        double position;
        int first,second;
        void Restore(bool resume){
            if(reveal)core.Set("sub-visibility",false);
            if(pos!=subtitlePosition)core.Set("sub-pos",pos);
            if(resume&&resumeAfter)core.Set("pause",false);
        }
        if(Holding)throw new InvalidOperationException();
        resumeAfter=freeze;
        release=Restore;
        // The player cancels the load on the owner thread before changing
        // source or relinquishing its decoder. Only that owner touches mpv.
        using var retired=lifetime.Register(()=>Release(false));
        try{
            if(freeze && core.Command("set","pause","yes")<0)throw new InvalidOperationException();
            position=core.Number("time-pos",fallbackPosition);
            if(pos!=subtitlePosition)core.Set("sub-pos",subtitlePosition);
            if(reveal)core.Set("sub-visibility",true);
            var original=clean?core.CommandWithReplyAsync("screenshot-to-file",plain,"video"):null;
            var overlay=subs?core.CommandWithReplyAsync("screenshot-to-file",captioned,"subtitles"):null;
            // Drain both replies before the caller removes either staging path.
            first=original==null?0:await original;
            second=overlay==null?0:await overlay;
        }finally{
            if(release==Restore)Release(true);
        }
        lifetime.ThrowIfCancellationRequested();
        if(clean)CheckFrame(first,plain);
        if(subs){
            try {
                CheckFrame(second,captioned);
                // A selected ASS or bitmap track may be between cues.
                if(clean && await Task.Run(()=>SamePng(plain,captioned)))subs=false;
            }
            catch(Exception ex) when(clean && ex is IOException or UnauthorizedAccessException){
                throw new CaptionWriteFailed(position,ex);
            }
        }
        return (position,clean,subs);
    }

    static void CheckFrame(int status,string path)
    {
        if(status<0 || !File.Exists(path) || new FileInfo(path).Length==0)throw new IOException();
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
