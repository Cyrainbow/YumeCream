using System.IO;
using System.Windows;

namespace AnimeDesk;

public sealed partial class PlayerWindow
{
    bool _capturing;
    readonly Dictionary<string,PlayerCapture> _pendingRegistration=new(StringComparer.OrdinalIgnoreCase);
    bool NeedsRegistration(PlayerCapture shot)=>_pendingRegistration.ContainsKey(shot.Path);

    // Keep only the failed references for this window's lifetime. A later
    // screenshot must not remove the user's chance to register a previous PNG.
    void RetryRegistration()
    {
        foreach(var shot in _pendingRegistration.Values.ToArray())
            if(File.Exists(shot.Path))TryRegister(shot);
        Notify(_pendingRegistration.Count==0?"截图已登记":$"还有 {_pendingRegistration.Count} 张未登记，请检查文件和存储空间");
    }
    bool TryRegister(PlayerCapture shot)
    {
        try{
            Captured?.Invoke(shot);
            _pendingRegistration.Remove(shot.Path);
            return true;
        }catch(Exception){
            _pendingRegistration[shot.Path]=shot;
            Notify("图片已保存，点开预览可重试登记");
            return false;
        }
    }
    internal bool CanCaptureSubtitles => _loaded && !_closed && _mpv!=null && FrameCapture.HasSubtitles(Core);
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
        var folder=clipboard?Path.GetTempPath():CaptureFolder;
        Directory.CreateDirectory(folder);
        var temp=Path.Combine(folder,".capture-"+Guid.NewGuid().ToString("N"));
        var plain=temp+"-0.png";
        var captioned=temp+"-1.png";
        var shots=new List<PlayerCapture>(2);
        bool incomplete=false;
        try {
            var (position,clean,subs)=FrameCapture.Write(Core,mode,_current,_track.Position,plain,captioned);
            if(clipboard){
                Clipboard.SetImage(FrameImage.Read(subs?captioned:plain));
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
            if(subs){
                try{Publish(captioned,true);}
                catch(Exception ex) when(shots.Count==1&&ex is IOException or UnauthorizedAccessException){
                    incomplete=true;
                }
            }
        }
        finally {
            foreach(var path in new[]{plain,captioned}){
                try{File.Delete(path);}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
            }
            // Keep a successfully published first image discoverable even if
            // the second move failed (e.g. another process locked its path).
            foreach(var shot in shots)TryRegister(shot);
        }
        ShowCapturePreview(shots);
        if(shots.Any(NeedsRegistration))return;
        if(incomplete)Notify("已保存原画，字幕版未能写入");
        else if(mode!=CaptureMode.Clean && !shots.Any(s=>s.Subtitles))Notify("这一帧没有可用字幕，已保存原画");
    }
}
