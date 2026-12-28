namespace AnimeDesk;

internal static class PlaybackTime
{
    internal static string Clock(double seconds)
    {
        var n=(long)Math.Max(0,seconds);
        return n>=3600?$"{n/3600}:{n/60%60:00}:{n%60:00}":$"{n/60:00}:{n%60:00}";
    }
}
