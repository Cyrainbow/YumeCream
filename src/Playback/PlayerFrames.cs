namespace AnimeDesk;

public sealed partial class PlayerWindow
{
    FrameInspection _inspection=>_timeline.Inspection;
    bool FrameStepPending=>_inspection.Active&&!_closed&&_loaded&&_mpv!=null&&FramePositionPending;
    bool FramePositionPending=>_timeline.Positioning(_dragSeek,Core.Flag("seeking"))||
        (_inspection.Active&&_inspection.Pending(Now,Core.Number("time-pos",-1),Core.Flag("pause"),Core.Flag("eof-reached")));

    void StepFrame(int direction)
    {
        if(direction is not (-1 or 1) || _closed || !_loaded || _mpv==null || _dragSeek)return;
        if(AfterSnapshot(()=>StepFrame(direction)))return;
        if(!_hasVideo || Core.Get("vid")=="no"){Notify("当前没有可选取的视频画面");return;}
        if(FramePositionPending)return;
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
        _inspection.Begin(from,Now);
        _ended=false;
        _paused=true;
        PaintProgress();
    }

    void UpdateFrameChoice(bool paused)
    {
        // A stalled forward step must never leave the video playing silently.
        if(_inspection.NeedsPause(Now,paused))Core.Set("pause",true);
    }

    void ResumeFrameChoice()
    {
        if(FrameStepPending)return;
        ResumeSoundIfRequested();
        // Keep inspection active through Play's final flush of the old session.
        if(Core.Flag("eof-reached")){Play(_index,0);return;}
        _timeline.Resume(Now,Core.Number("time-pos",_current));
        _paused=false;
        Core.Set("pause",false);
        PaintProgress();
        ShowControls();
    }
}
