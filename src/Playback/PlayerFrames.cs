namespace AnimeDesk;

public sealed partial class PlayerWindow
{
    // Keep frame inspection separate from natural playback. mpv briefly
    // unpauses for a forward step and can report EOF on the final image.
    bool _choosingFrame;
    double _stepOrigin, _stepStarted;

    bool FrameStepPending => _choosingFrame && !_closed && _loaded && _mpv!=null &&
        (Core.Flag("seeking") || !Core.Flag("pause") ||
         (Now-_stepStarted<1.2 && Core.Number("time-pos",-1)==_stepOrigin && !Core.Flag("eof-reached")));

    void StepFrame(int direction)
    {
        if(direction is not (-1 or 1) || _closed || !_loaded || _mpv==null || _dragSeek)return;
        if(!_hasVideo || Core.Get("vid")=="no"){Notify("当前没有可选取的视频画面");return;}
        if(FrameStepPending || _seekTarget!=null || Core.Flag("seeking"))return;
        _mouseTimer.Stop();
        StopBoost();
        ClosePanel();
        if(!_paused&&!_ended)TogglePause();
        ShowControls();
        var from=Core.Number("time-pos",-1);
        if(from<0)return;
        if(direction<0 && from==0){Notify("已是第一帧");return;}
        if(direction>0 && (_ended || Core.Flag("eof-reached"))){Notify("已是最后一帧");return;}

        // Advance one decoded frame (muted) or seek back to the previous
        // presentation timestamp. A fixed 1/fps offset fails on variable-rate video.
        var rc=direction>0 ? Core.Command("frame-step","1","mute") : Core.Command("frame-step","-1","seek");
        if(rc<0){Notify("当前视频暂时无法逐帧移动");return;}
        _stepOrigin=from;
        _stepStarted=Now;
        _choosingFrame=true;
        _ended=false;
        _paused=true;
        PaintProgress();
    }

    void UpdateFrameChoice(bool paused)
    {
        // A stalled forward step must never leave the video playing silently.
        if(!paused && Now-_stepStarted>1.2)Core.Set("pause",true);
    }

    void ResumeFrameChoice()
    {
        if(FrameStepPending)return;
        _choosingFrame=false;
        if(Core.Flag("eof-reached")){Play(_index,0);return;}
        _current=Core.Number("time-pos",_current);
        _reportedAt=Now;
        _discontinuity=false;
        _paused=false;
        Core.Set("pause",false);
        PaintProgress();
        ShowControls();
    }
}
