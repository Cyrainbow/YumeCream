using System.IO;

namespace AnimeDesk;

// Each operation snapshots its source and lifetime. No native handle or mutable
// playback settings leave the player. The caller's synchronization context
// must be preserved across the wait for a seek or frame step.
internal readonly record struct CaptureSource(PlayerItem Item,CancellationToken Lifetime,
    Func<bool> Ready,CaptureWriter Write);

internal sealed class CaptureSession(string root,bool privacy,Action<PlayerCapture> register,
    Action<string> notify)
{
    readonly Dictionary<string,PlayerCapture> pending=new(StringComparer.OrdinalIgnoreCase);
    CancellationTokenSource? active;

    internal bool Private=>privacy;
    internal int PendingCount=>pending.Count;
    internal bool NeedsRegistration(PlayerCapture shot)=>pending.ContainsKey(shot.Path);

    internal bool TryRegister(PlayerCapture shot)
    {
        try{
            register(shot);
            pending.Remove(shot.Path);
            return true;
        }catch(Exception){
            pending[shot.Path]=shot;
            return false;
        }
    }

    // Failed references survive episode changes, but never cross player windows.
    internal void Retry()
    {
        foreach(var shot in pending.Values.ToArray())
            if(File.Exists(shot.Path))TryRegister(shot);
        notify(pending.Count==0?"截图已登记":$"还有 {pending.Count} 张未登记，请检查文件和存储空间");
    }

    internal void Cancel()
    {
        var old=active;
        active=null;
        old?.Cancel();
    }

    internal async Task<IReadOnlyList<PlayerCapture>> TakeAsync(CaptureSource source,CaptureMode mode,
        bool clipboard,Func<bool,bool> confirm,Action<string> copy)
    {
        if(active!=null || source.Lifetime.IsCancellationRequested)return [];
        using var operation=CancellationTokenSource.CreateLinkedTokenSource(source.Lifetime);
        active=operation;
        var cancel=operation.Token;
        try {
            if(privacy && !confirm(clipboard))return [];
            cancel.ThrowIfCancellationRequested();
            // Bound the wait, not encoding. A slow disk must not discard an
            // already captured image or a completed first half of a pair.
            var started=System.Diagnostics.Stopwatch.GetTimestamp();
            while(!source.Ready()){
                if(System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds>=1.8){
                    notify("画面还在定位，请稍后再截");
                    return [];
                }
                await Task.Delay(24,cancel);
                cancel.ThrowIfCancellationRequested();
            }
            if(clipboard && mode==CaptureMode.Both)mode=CaptureMode.Clean;
            var folder=clipboard?Path.GetTempPath():CaptureFiles.Folder(root,source.Item);
            var batch=await CaptureFiles.WriteAsync(source.Item,folder,mode,source.Write,clipboard?copy:null,cancel);
            bool fallback=mode!=CaptureMode.Clean && !batch.Captioned;
            if(clipboard){
                if(!cancel.IsCancellationRequested)notify(fallback?"没有可用字幕，已复制原画":"已复制画面");
                return [];
            }
            bool registered=true;
            foreach(var shot in batch.Saved)registered&=TryRegister(shot);
            if(cancel.IsCancellationRequested)return [];
            if(!registered)notify(batch.Incomplete?"原画已保存，字幕版未能写入，点开预览可重试登记原画":"图片已保存，点开预览可重试登记");
            else if(batch.Incomplete)notify("已保存原画，字幕版未能写入");
            else if(fallback)notify("这一帧没有可用字幕，已保存原画");
            return batch.Saved;
        }
        catch(OperationCanceledException) when(cancel.IsCancellationRequested){}
        catch(Exception) {
            if(!cancel.IsCancellationRequested)notify(clipboard?"未能复制画面，请稍后再试":"截图未能保存，请检查保存目录和剩余空间");
        }
        finally {if(active==operation)active=null;}
        return [];
    }
}
