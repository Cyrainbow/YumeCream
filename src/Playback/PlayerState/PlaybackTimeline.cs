namespace AnimeDesk;

// One normal player, one confirmed position. A seek preview or an inspected
// frame never becomes the resume point just because the decoder restarted.
internal sealed class PlaybackTimeline
{
    internal readonly record struct Segment(double From,double Position,double Elapsed);
    internal FrameInspection Inspection {get;}=new();
    internal double Current {get;private set;}
    internal bool HasSample {get;private set;}
    internal double? SeekTarget {get;private set;}
    double reportedAt,flushedAt,seekAt;
    double? previewAt;
    bool discontinuity,completed;
    internal double? ResumePoint=>!HasSample?null:completed?0:Math.Max(0,Current-5);

    internal void Reset(double now=0)
    {
        Inspection.Reset();
        Current=0;
        HasSample=discontinuity=completed=false;
        SeekTarget=previewAt=null;
        reportedAt=flushedAt=now;
    }

    // Freeze only the elapsed-time clock. No synthetic pause/resume reports,
    // and closing the player can still flush the last real interval.
    internal void BeginPreview(double now)=>previewAt??=now;
    internal void EndPreview(double now)
    {
        if(previewAt is not {} pausedAt)return;
        reportedAt+=Math.Max(0,now-pausedAt);
        previewAt=null;
    }

    internal bool FlushDue(double now)=>now-flushedAt>=5;
    internal bool Due(double now)=>previewAt==null&&(now-reportedAt>=.86||FlushDue(now));
    internal bool Positioning(bool dragging,bool seeking)=>dragging||SeekTarget!=null||seeking;

    internal void Seek(double target,double now)
    {
        Inspection.Reset();
        SeekTarget=target;
        seekAt=now;
        discontinuity=true;
        reportedAt=previewAt??now;
    }

    internal void SettleSeek(double now,double position,bool seeking)
    {
        if(SeekTarget!=null&&!seeking&&now-seekAt>=.35)Restart(now,position);
    }

    internal void MarkSeek()
    {
        if(!Inspection.Active)discontinuity=true;
    }

    internal void Restart(double now,double position)
    {
        if(!discontinuity||Inspection.Active||position<0||!double.IsFinite(position))return;
        Current=position;
        completed=false;
        HasSample=true;
        SeekTarget=null;
        reportedAt=previewAt??now;
        discontinuity=false;
    }

    internal void Resume(double now,double position)
    {
        Inspection.Reset();
        Current=position;
        reportedAt=now;
        discontinuity=false;
    }

    internal Segment? Sample(double now,double position,double speed,double duration,bool seeking,bool flush,bool ended)
    {
        if(Inspection.Active||(previewAt!=null&&(!flush||ended)))return null;
        if(!ended&&(SeekTarget!=null||seeking||position<0)){
            if(!flush||!HasSample)return null;
            position=Current;
        }
        if(ended&&duration>0)position=duration;
        position=Math.Max(0,position);
        var measuredAt=previewAt??now;
        var dt=Math.Max(0,measuredAt-reportedAt);
        var delta=position-Current;
        bool contiguous=!discontinuity&&delta>0&&delta<=dt*speed+.45&&dt<3;
        var elapsed=contiguous?Math.Min(dt,delta/Math.Max(.1,speed)):0;
        var from=contiguous?Current:position;
        Current=position;
        completed=ended;
        HasSample=true;
        reportedAt=measuredAt;
        if(flush)flushedAt=now;
        return new(from,position,elapsed);
    }
}
