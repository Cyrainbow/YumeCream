namespace AnimeDesk;

public sealed partial class PlayerWindow
{
    internal event Action? MiniRequested;
    bool _holdForReturn;
    PlaybackPoint? _handoff;
    internal void ResumeSubtitle(PlaybackPoint point)=>_handoff=point;
    void RequestMini()
    {
        if(_closed||_mpv==null||_opening||!_loaded||!_hasVideo||_inspection.Active||_capture.Viewing){
            if(!_closed&&_mpv!=null)Notify("请等视频准备好再进入小窗");
            return;
        }
        ClosePanel();
        MiniRequested?.Invoke();
    }

    internal PlaybackPoint SuspendForHandoff()
    {
        bool playing=_loaded&&!_paused&&!_ended;
        _tick.Stop();_mouseTimer.Stop();_holdTimer.Stop();
        _load.Cancel();
        _capture.Reset();
        bool muted=_mpv!=null?Core.Flag("mute"):(_request.StartMuted||_prefs.Muted);
        if(_mpv!=null){
            // A failed command is never permission to leave an old stream running.
            // The coordinator closes and joins the renderer before starting a replacement.
            var mute=Core.Command("set","mute","yes");
            var pause=Core.Command("set","pause","yes");
            if(mute<0||pause<0||!Core.Flag("mute")||!Core.Flag("pause"))
                throw new InvalidOperationException("无法暂停原播放会话");
        }
        _ui.Hide(); Hide();
        var tracks=_loaded?Tracks(false):[];
        var sub=tracks.FirstOrDefault(t=>t.Id.ToString()==_mpv?.Get("sid"));
        string preferred=sub==null?"":sub.External?sub.File:"@"+sub.Id;
        var position=!_loaded?_start:_inspection.Active?_current:Position;
        var snapshot=new PlaybackPoint(_index,Math.Max(0,position),playing,_speed,preferred,
            _track.SubtitleHidden,_track.Delay,_prefs.AutoNext,_prefs.Software,
            tracks.Where(t=>t.External).Select(t=>t.File).ToArray(),Current.Id,_session,Muted:muted);
        if(_mpv!=null)Core.Command("set","aid","no");
        return snapshot;
    }
    void ResumeSoundIfRequested()
    {
        if(!_holdForReturn)return;
        _holdForReturn=false;
        Core.Set("aid","auto");
        SelectPreferred(true);
    }
}
