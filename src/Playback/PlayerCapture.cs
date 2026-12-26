using System.IO;
using System.Windows;

namespace AnimeDesk;

internal enum CaptureMode { Clean, Subtitles, Both }

public sealed partial class PlayerWindow
{
    bool _capturing;
    internal bool CanCaptureSubtitles => _loaded && !_closed && _mpv!=null && Core.Number("sid")>0;
    internal string CaptureFolder => Path.Combine(_request.ScreenshotDirectory,CaptureName(Current.Title));
    partial void ShowCapturePreview(IReadOnlyList<PlayerCapture> shots);

    static string CaptureName(string name)
    {
        var bad=Path.GetInvalidFileNameChars();
        var clean=string.Concat(name.Take(60).Select(c=>bad.Contains(c)?' ':c)).Trim(' ','.');
        if(clean.Length>0 && char.IsHighSurrogate(clean[^1]))clean=clean[..^1];
        if(clean.Length==0)return "未命名";
        var stem=clean.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "AUX" or "NUL" or "PRN" or "CONIN$" or "CONOUT$" ||
            (stem.Length==4 && (stem.StartsWith("COM")||stem.StartsWith("LPT")) && "0123456789¹²³".Contains(stem[3]))
            ? "_"+clean : clean;
    }

    internal void Capture(bool clipboard)=>Capture(clipboard,_prefs.ScreenshotSubs?CaptureMode.Subtitles:CaptureMode.Clean);
    internal void Capture(bool clipboard,CaptureMode mode)
    {
        if(_capturing||_closed||!_loaded||_mpv==null)return;
        if(!_hasVideo){Notify("这段媒体没有可截取的画面");return;}
        _=CaptureWhenReady(clipboard,mode,_load.Token);
    }

    async Task CaptureWhenReady(bool clipboard,CaptureMode mode,CancellationToken cancel)
    {
        _capturing=true;
        try {
            if(_request.Private && !DialogFrame.Confirm(_ui,clipboard?"复制后图片会进入系统剪贴板，仍要继续吗？":"截图会保存在本地，仍要继续吗？","隐私播放"))return;
            // Seeks and frame steps complete asynchronously. Do not capture the
            // old picture or carry this request into the next episode.
            var deadline=Now+1.8;
            while(!cancel.IsCancellationRequested && !_closed && _loaded && _mpv!=null){
                if(!FrameStepPending && !_dragSeek && _seekTarget==null && !Core.Flag("seeking")){
                    CaptureFrame(clipboard,mode);
                    return;
                }
                if(Now>=deadline){Notify("画面还在定位，请稍后再截");return;}
                await Task.Delay(24,cancel);
            }
        }
        catch(OperationCanceledException) when(cancel.IsCancellationRequested){}
        catch(Exception) {
            if(!_closed)Notify(clipboard?"未能复制画面，请稍后再试":"截图未能保存，请检查保存目录和剩余空间");
        }
        finally {_capturing=false;}
    }

    void CaptureFrame(bool clipboard,CaptureMode mode)
    {
        // The clipboard carries a single image. A pair is a file-only operation.
        if(clipboard && mode==CaptureMode.Both)mode=CaptureMode.Clean;
        bool subs=mode!=CaptureMode.Clean && CanCaptureSubtitles;
        bool clean=mode!=CaptureMode.Subtitles || !subs;
        var folder=clipboard?Path.GetTempPath():CaptureFolder;
        Directory.CreateDirectory(folder);
        var temp=Path.Combine(folder,".capture-"+Guid.NewGuid().ToString("N"));
        var plain=temp+"-0.png";
        var captioned=temp+"-1.png";
        var shots=new List<PlayerCapture>(2);
        try {
            // Keep the decoder on one frame for a pair, even when the capture
            // button is used during playback. Do not toggle the user's pause state.
            bool resume=clean && subs && !Core.Flag("pause");
            double position;
            try {
                if(resume && Core.Command("set","pause","yes")<0)throw new InvalidOperationException();
                position=Core.Number("time-pos",_current);
                if(clean)WriteFrame(plain,false);
                if(subs)WriteFrame(captioned,true);
            }
            finally {if(resume)Core.Set("pause",false);}
            // A track may be selected during a gap between lines. Compare the
            // encoded images, since bitmap and ASS drawing cues may have no text.
            if(clean && subs && SamePng(plain,captioned))subs=false;
            if(clipboard){
                Clipboard.SetImage(ReadPicture(subs?captioned:plain));
                Notify(mode!=CaptureMode.Clean && !subs?"没有可用字幕，已复制原画":"已复制画面");
                return;
            }
            string stamp=$"{CaptureName(Current.Title)} {CaptureName(Current.EpisodeLabel)} {Clock(position).Replace(':','-')} {DateTime.Now:yyyyMMdd-HHmmss-fff}";
            void Publish(string staged,bool subtitles){
                var path=Path.Combine(folder,stamp+(subtitles?" 带字幕.png":" 原画.png"));
                File.Move(staged,path); // Never overwrite an existing image.
                shots.Add(new(Current,position,path,subtitles));
            }
            if(clean)Publish(plain,false);
            if(subs)Publish(captioned,true);
        }
        finally {
            foreach(var path in new[]{plain,captioned}){
                try{File.Delete(path);}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
            }
            // Keep a successfully published first image discoverable even if
            // the second move failed (e.g. another process locked its path).
            foreach(var shot in shots){
                try{Captured?.Invoke(shot);}
                catch(Exception){Notify("图片已保存，但未能写入截图记录");}
            }
        }
        ShowCapturePreview(shots);
        if(mode!=CaptureMode.Clean && !subs)Notify("这一帧没有可用字幕，已保存原画");
    }

    void WriteFrame(string path,bool subtitles)
    {
        bool reveal=subtitles && !Core.Flag("sub-visibility");
        double pos=subtitles?Core.Number("sub-pos",_track.Position):_track.Position;
        try {
            // Restore the normal subtitle position for the file: the controls
            // temporarily lift plain-text cues to keep them readable on screen.
            if(pos!=_track.Position)Core.Set("sub-pos",_track.Position);
            if(reveal)Core.Set("sub-visibility",true);
            if(Core.Command("screenshot-to-file",path,subtitles?"subtitles":"video")<0 ||
               !File.Exists(path) || new FileInfo(path).Length==0)throw new IOException();
        }
        finally {
            if(reveal)Core.Set("sub-visibility",false);
            if(pos!=_track.Position)Core.Set("sub-pos",pos);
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
