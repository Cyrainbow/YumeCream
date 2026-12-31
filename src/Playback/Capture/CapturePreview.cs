namespace AnimeDesk;

// Selection and the one-shot resume decision belong to this preview, not
// to the episode's persistent playback or gallery preferences.
internal sealed class CapturePreview
{
    IReadOnlyList<PlayerCapture> shots=[];
    readonly HashSet<string> starred=new(StringComparer.OrdinalIgnoreCase);
    int index;
    bool resume;
    internal bool Open { get; private set; }
    internal bool HasPair=>shots.Count>1;
    internal PlayerCapture? Selected=>shots.Count==0?null:shots[index];
    internal PlayerCapture? Other=>HasPair?shots[1-index]:null;

    internal void Replace(IReadOnlyList<PlayerCapture> saved,Predicate<PlayerCapture> pending)
    {
        Reset();
        shots=saved;
        if(HasPair && !pending(shots[0]) && pending(shots[1]))index=1;
    }

    internal void Show(bool wasPlaying)
    {
        if(Open || Selected==null)return;
        Open=true;
        resume=wasPlaying;
    }

    internal void SelectOther(){if(Open && HasPair)index=1-index;}
    static string FavoriteKey(PlayerCapture shot)=>shot.GroupId!=""?shot.GroupId:shot.Path;
    internal bool Starred(PlayerCapture shot)=>starred.Contains(FavoriteKey(shot));
    internal void SetFavorite(PlayerCapture shot,bool value)
    {
        if(value)starred.Add(FavoriteKey(shot));else starred.Remove(FavoriteKey(shot));
    }

    internal bool Dismiss()
    {
        bool shouldResume=Open && resume;
        Reset();
        return shouldResume;
    }

    internal void Reset()
    {
        Open=resume=false;
        shots=[];
        starred.Clear();
        index=0;
    }
}
