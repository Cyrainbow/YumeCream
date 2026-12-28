namespace AnimeDesk;

// Forward steps briefly unpause. Reaching the last frame settles the picture
// without ending the inspection or authorizing natural playback.
internal sealed class FrameInspection
{
    const double StepTimeout=1.2;
    double origin,started;
    internal bool Active {get;private set;}

    internal void Begin(double position,double now)
    {
        origin=position;
        started=now;
        Active=true;
    }

    internal bool Pending(double now,double position,bool paused,bool eof)=>
        Active&&(!paused||(now-started<StepTimeout&&position==origin&&!eof));

    internal bool NeedsPause(double now,bool paused)=>Active&&!paused&&now-started>StepTimeout;
    internal void Reset()=>Active=false;
}
