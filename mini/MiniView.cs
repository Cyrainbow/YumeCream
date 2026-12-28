namespace YumeCream.Mini;

internal sealed record MiniView(bool Ready,bool Playing,bool Ended,bool HasNext,double Position,double Duration,
    double Aspect,double Speed,string SubtitleId,(string Id,string Name)[] Tracks);
