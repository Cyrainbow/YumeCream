namespace AnimeDesk;

// Plain data shared with the host. Never include views, database entities or native handles.
public sealed record PlayerItem(string Id, string Path, string Title, string EpisodeLabel, double ResumeSeconds = 0, bool CanAutoNext = false);
public sealed record PlayerRequest(IReadOnlyList<PlayerItem> Items, int Index, string DataRoot, string ScreenshotDirectory,
    bool Private = false, double? StartSeconds = null, string SeasonKey = "", bool Silent = false, bool Hold = false, bool StartMuted = false, double Rate = 1);
public sealed record PlayerProgress(PlayerItem Item, double Position, double Duration, double Elapsed,
    double From, double To, bool Flush, bool Ended, string SessionId);
public sealed record PlayerCapture(PlayerItem Item, double Position, string Path, bool Subtitles)
{
    public string GroupId {get;init;} = "";
}

// A snapshot can outlive the normal player. It contains no live renderer, HWND or callbacks.
internal sealed record PlaybackPoint(int Index, double Position, bool Playing, double Rate, string Preferred,
    bool SubHidden, double Delay, bool AutoNext, bool Software, string[] Sidecars, string FileId, string SessionId, bool Muted = false);
