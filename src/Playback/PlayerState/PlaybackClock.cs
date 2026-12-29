namespace AnimeDesk;

// One clock per uninterrupted stream. A frame timestamp may fall just before
// a tick and catch up at the next one. Carry only the unused side of the two
// bounds, so total credit never exceeds either wall time or media time / rate.
internal sealed class PlaybackClock
{
    double rate,skew;

    internal void Reset()=>skew=0;

    internal double Measure(double wall,double media,double speed)
    {
        if(!(wall>0&&wall<3&&speed>0&&double.IsFinite(speed)&&media>0&&media<=wall*speed+.45)){
            Reset();
            return 0;
        }
        double video=media/speed;
        if(rate!=speed)Reset();
        rate=speed;
        // Allow the timestamp quantization of a 12 fps stream. At slow rates
        // each frame lasts longer. A stall must not be banked for later.
        double limit=1/(12*Math.Clamp(speed,.25,1));
        if(Math.Abs(video-wall)>limit){
            Reset();
            return Math.Min(wall,video);
        }
        double earned=Math.Min(wall+Math.Max(0,-skew),video+Math.Max(0,skew));
        skew=Math.Clamp(skew+(video-wall),-limit,limit);
        return earned;
    }
}
