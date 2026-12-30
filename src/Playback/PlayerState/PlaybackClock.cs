namespace AnimeDesk;

// One clock per uninterrupted stream. Timestamps can be several samples
// apart even in nominal 24 fps media. Neither the wall clock nor a new
// timestamp alone proves that a whole interval was played.
internal sealed class PlaybackClock
{
    const double MaxFrameWait=5,MaxResidual=1.25;
    double rate,waiting,wallLeft,videoLeft;

    internal void Reset()=>waiting=wallLeft=videoLeft=0;

    internal double Measure(double wall,double media,double speed)
    {
        if(!(wall>0&&wall<3&&speed>0&&double.IsFinite(speed)&&media>=0&&double.IsFinite(media))){
            Reset();
            return 0;
        }
        if(rate!=speed)Reset();
        rate=speed;
        if(media==0){
            // Keep observing, without publishing time or coverage. A long
            // stall cannot turn an eventual jump into continuous playback.
            if(waiting<=MaxFrameWait)waiting+=wall;
            return 0;
        }
        if(waiting>MaxFrameWait)Reset();
        wall+=waiting;
        waiting=0;
        if(media>(wall+Math.Max(0,wallLeft-videoLeft))*speed+.45){
            Reset();
            return 0;
        }
        wallLeft+=wall;
        videoLeft+=media/speed;
        double earned=Math.Min(wallLeft,videoLeft);
        // A lagging stream must catch up to within one ordinary frame or
        // advance by more than frame jitter before we repay a shortfall.
        double jitter=1/(12*Math.Clamp(speed,.25,1));
        if(wallLeft-videoLeft>jitter&&videoLeft-wall<=jitter)earned=Math.Min(earned,wall);
        wallLeft-=earned;
        videoLeft-=earned;
        // Allow one reporting interval of phase error between sparse frames.
        if(Math.Max(wallLeft,videoLeft)>MaxResidual)Reset();
        return earned;
    }
}
