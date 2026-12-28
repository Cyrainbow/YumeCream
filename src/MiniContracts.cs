namespace YumeCream.Mini;

// Wire data only. The library owns its database, playback policy and user settings.
// No inherited window state, arbitrary mpv commands, credentials or profile paths.
internal sealed record MiniSettings
{
    public double? Left { get; set; }
    public double? Top { get; set; }
    public double Width { get; set; } = 384;
    public double Opacity { get; set; } = 1;
    public double SubtitleScale { get; set; } = 1;
    public bool Snap { get; set; } = true;
    public string Edge { get; set; } = "off";
    public bool PauseEdge { get; set; } = true;
    public bool Pass { get; set; }
    public string PassKey { get; set; } = "Ctrl+Alt+T";
    public string BossKey { get; set; } = "Ctrl+Alt+H";
    public bool ExitOnBoss { get; set; }
    public bool ResumeOnShow { get; set; }
    public bool ExitOnClose { get; set; }
    public string ReturnMode { get; set; } = "pause";
    public string EndMode { get; set; } = "stay";
    public void Normalize()
    {
        Width=Math.Clamp(Width,160,8192);
        Opacity=Math.Clamp(Opacity,.2,1);
        SubtitleScale=Math.Clamp(SubtitleScale,.5,3);
        if(Edge is not ("strip" or "full"))Edge="off";
        if(ReturnMode is not ("play" or "mute"))ReturnMode="pause";
        if(EndMode is not ("detail" or "tray"))EndMode="stay";
        if(string.IsNullOrWhiteSpace(BossKey))BossKey="Ctrl+Alt+H";
        if(string.IsNullOrWhiteSpace(PassKey))PassKey="Ctrl+Alt+T";
    }
}
internal sealed record MiniClip(int Index, string Path, double Start, bool Playing, double Speed,
    bool Software, bool AutoNext, bool HasNext, string[] Subtitles, string Preferred, bool SubHidden, double Delay, string Language="");
internal sealed record MiniCommand(string Kind, MiniClip? Clip=null, MiniSettings? Settings=null, bool Hidden=false, int Version=1, bool UseMiSans=false, long HideRequest=0);
internal sealed record MiniEvent(string Kind, int Index, double Position=0, double Duration=0, bool Playing=false,
    bool Ended=false, double Speed=1, MiniSettings? Settings=null, string Preferred="", bool SubHidden=false, long HideRequest=0);
