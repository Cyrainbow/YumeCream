using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using AnimeDesk;

namespace YumeCream.Mini;

// Owned exclusively by the mini window dispatcher. Load queues a playlist
// replacement; Tick consumes libmpv events without waiting for I/O or decoding.
internal sealed partial class SilentVideo : IDisposable
{
    internal bool Ready {get;private set;}
    internal bool Playing {get;private set;}
    internal bool Ended {get;private set;}
    internal double Position {get;private set;}
    internal double Duration {get;private set;}
    internal double Aspect {get;private set;}=16d/9;
    internal string SubtitleId {get;private set;}="no";
    internal (string Id,string Name)[] Tracks {get;private set;}=[];
    // "no" is a menu state. Hiding a track must not discard its path or embedded id.
    internal string PreferredSubtitle=>_subHidden?_preference:_preferencesById.GetValueOrDefault(SubtitleId,"");
    internal bool SubtitleHidden=>_subHidden;

    readonly bool _software;
    readonly Dictionary<string,string> _preferencesById=new();
    bool _fallback,_loaded,_restarted,_subHidden,_manual;
    long _entry,_active,_loadStarted;
    ulong _generation;
    string _path="",_preference="",_language="";
    string[] _subtitles=[];
    int _nextSubtitle;
    Task<string>? _codepage;

    static bool IsFilePath(string path)=>!string.IsNullOrWhiteSpace(path) &&
        Path.IsPathFullyQualified(path) && !path.Contains('\0') && !path.Contains("://") &&
        !path.StartsWith(@"\\.\",StringComparison.Ordinal);
    static bool IsSubtitle(string path)=>IsFilePath(path) &&
        Path.GetExtension(path).ToLowerInvariant() is ".srt" or ".ass" or ".ssa";

    internal void Load(string path,double position,string[] subtitles,string preferred,bool subHidden,double delay,string language="")
    {
        if(!IsFilePath(path) || Path.GetExtension(path).ToLowerInvariant() is
            ".m3u" or ".m3u8" or ".pls" or ".cue" or ".asx" or ".xspf" or ".mpd")
            throw new InvalidOperationException("请选择本地视频文件。");
        _path=path;
        _preference=preferred;
        _language=language;
        _subtitles=subtitles.Where(IsSubtitle).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToArray();
        _subHidden=subHidden;
        _fallback=false;
        Duration=0;
        Position=double.IsFinite(position)?Math.Max(0,position):0;
        Set("sub-delay",F(double.IsFinite(delay)?Math.Clamp(delay,-3600,3600):0));
        Begin();
    }

    void Begin()
    {
        Play(false);
        _generation++;
        _nextSubtitle=0;
        _codepage=null;
        Set("sub-codepage","auto");
        _manual=_loaded=_restarted=Ready=Ended=false;
        _preferencesById.Clear();
        Tracks=[];
        SubtitleId="no";
        Set("hwdec",_fallback||_software?"no":"auto");
        Set("sub-visibility","no");
        _loadStarted=Environment.TickCount64;
        _entry=Send("loadfile",_path,"replace");
    }

    void VideoFailed()
    {
        if(_software||_fallback)throw new InvalidOperationException("小窗无法解码这段视频。");
        _fallback=true;
        Begin();
    }

    internal void Play(bool playing)
    {
        // A pending FileLoaded/Restart never grants permission to play.
        // The controller must explicitly request playback after Ready.
        if(playing && !Ready)return;
        VerifySilence();
        if(playing && Ended)Seek(0);
        Set("pause",playing?"no":"yes");
        if(Read("pause")!=(playing?"no":"yes"))
            throw new InvalidOperationException("小窗未能切换播放状态。");
        Playing=playing;
    }

    internal void Seek(double seconds)
    {
        if(!double.IsFinite(seconds))return;
        Position=Math.Max(0,seconds);
        if(!_loaded)return;
        if(Duration>0)Position=Math.Min(Position,Math.Max(0,Duration-.05));
        Ended=false;
        _restarted=false;
        Send("seek",F(Position),"absolute+exact");
    }

    internal void Speed(double factor)
    {
        if(double.IsFinite(factor))Set("speed",F(Math.Clamp(factor,.1,8)));
    }

    internal void Layout(double scale,double position)
    {
        if(double.IsFinite(scale))Set("sub-scale",F(Math.Clamp(scale,.1,10)));
        if(double.IsFinite(position))Set("sub-pos",F(Math.Clamp(position,0,100)));
    }

    void ProbeSubtitle()
    {
        if(_nextSubtitle>=_subtitles.Length)return;
        var path=_subtitles[_nextSubtitle];
        _codepage=Task.Run(()=>SubtitleLanguage.DetectCodepage(path));
    }

    internal void Tick()
    {
        VerifySilence();
        if(_entry==0)return;
        bool captionsChanged=false;
        for(int i=0;i<64;i++)
        {
            var e=Marshal.PtrToStructure<RawEvent>(mpv_wait_event(_handle,0));
            if(e.Id==Event.None)break;
            if(e.Id is Event.Shutdown or Event.Overflow)
                throw new InvalidOperationException("小窗播放服务已停止。");
            if(e.Id==Event.StartFile && e.Data!=0)_active=Marshal.ReadInt64(e.Data);
            if(e.Id==Event.EndFile && e.Data!=0 && Marshal.ReadInt64(e.Data,8)==_entry)
            {
                int reason=Marshal.ReadInt32(e.Data);
                if(reason==4 && Marshal.ReadInt32(e.Data,4) is -15 or -16){VideoFailed();return;}
                if(reason!=0)throw new InvalidOperationException("小窗无法打开这段视频。");
            }
            if(_active!=_entry)continue;
            if(e.Id==Event.FileLoaded)
            {
                VerifySilence();
                _loaded=true;
                Duration=Math.Max(0,Number("duration"));
                if(Duration>0 && Position>=Duration)Position=0;
                if(Position>0)Seek(Position);
                ProbeSubtitle();
                captionsChanged=true;
            }
            // sub-add is abortable on playback end. An old completion must not
            // select a track on the next episode or undo a manual selection.
            if(e.Id==Event.Reply && e.Token==_generation){
                captionsChanged|=e.Error>=0;
                ProbeSubtitle();
            }
            if(e.Id==Event.Restart && _loaded)_restarted=true;
        }
        if(!Ready && Environment.TickCount64-_loadStarted>30000)
            throw new InvalidOperationException("视频加载超时，请检查文件是否可用。");
        if(!_loaded)return;
        if(_codepage is {IsCompleted:true} probe){
            _codepage=null;
            var codepage=probe.IsCompletedSuccessfully?probe.Result:"";
            Set("sub-codepage",codepage.Length==0?"auto":codepage);
            if(Send("sub-add",_subtitles[_nextSubtitle++],"auto")==0)ProbeSubtitle();
        }
        if(captionsChanged)RefreshSubtitles();
        if(!_restarted || Read("seeking")=="yes")return;
        if(Read("vid")=="no" || Read("vo-configured")!="yes"){VideoFailed();return;}
        if(Read("current-vo")!="gpu-next")throw new InvalidOperationException("小窗视频输出不可用。");
        double width=Number("dwidth"),height=Number("dheight");
        if(width>0 && height>0)Aspect=width/height;
        if(Duration<=0)Duration=Math.Max(0,Number("duration"));
        double current=Number("time-pos",-1);
        if(current>=0)Position=current;
        Ready=true;
        Ended=Read("eof-reached")=="yes";
        Playing=!Ended && Read("pause")=="no";
    }

    internal void Subtitle(string id)
    {
        if(!_loaded || (id!="no" && !Tracks.Any(t=>t.Id==id)))return;
        _manual=true;
        if(id!="no")_preference=_preferencesById[id];
        else if(!_subHidden&&SubtitleId!="no")_preference=PreferredSubtitle;
        _subHidden=id=="no";
        Select(id);
    }

    void Select(string id)
    {
        if(id!="no")Set("sid",id);
        Set("sub-visibility",id=="no"?"no":"yes");
        SubtitleId=id;
    }

    void RefreshSubtitles()
    {
        var tracks=new List<(string Id,string Name,int Priority)>();
        _preferencesById.Clear();
        int count=(int)Math.Min(Number("track-list/count"),256);
        for(int i=0;i<count;i++)
        {
            string Field(string name)=>Read($"track-list/{i}/{name}");
            if(Field("type")!="sub" || !int.TryParse(Field("id"),out int value) || value<=0)continue;
            string id=value.ToString(CultureInfo.InvariantCulture);
            string file=Field("external-filename"),title=Field("title");
            bool external=file.Length>0;
            string label=SubtitleLanguage.ForTrack(Field("lang"),title,file);
            string preference="@"+id;
            int priority=SubtitleLanguage.Rank(label)*16;
            if(Field("forced")=="yes" || SubtitleLanguage.IsPartial(external?Path.GetFileName(file):title))priority+=256;
            if(external)
            {
                int index=Array.FindIndex(_subtitles,p=>p.Equals(file,StringComparison.OrdinalIgnoreCase));
                if(index<0)continue;
                priority+=index;
                preference=_subtitles[index];
            }
            _preferencesById[id]=preference;
            if(label.Length>0&&label==_language)priority-=512;
            if(preference.Equals(_preference,StringComparison.OrdinalIgnoreCase))priority=-1024;
            string name=label.Length>0?label:external?Path.GetFileName(file):title.Length>0?title:"字幕 "+id;
            tracks.Add((id,$"{name} · {(external?"外挂":"内嵌")}",priority));
        }
        Tracks=tracks.Select(t=>(t.Id,t.Name)).ToArray();
        if(!_manual)
            Select(_subHidden||tracks.Count==0?"no":tracks.MinBy(t=>t.Priority).Id);
    }
}
