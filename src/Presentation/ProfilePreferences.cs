namespace AnimeDesk;

// Multi-field reset is one preference write. Windows, themes and file watchers
// are updated by the UI only after the write succeeds.
internal sealed class ProfilePreferences(Settings prefs,Action persist)
{
    void Change<T>(T before,T value,Action<T> apply)=>new PreferenceChange<T>(before,apply,persist).Apply(value);
    internal void Privacy(bool value)=>Change(prefs.Private,value,v=>prefs.Private=v);
    internal void External(string path)=>Change(prefs.External,path,v=>prefs.External=v);
    internal void BackupFolder(string path)=>Change(prefs.BackupFolder,path,v=>prefs.BackupFolder=v);
    internal void HomeImage(string path)=>Change(prefs.HeroImage,path,v=>prefs.HeroImage=v);

    internal void ResetAppearance()
    {
        var previous=(prefs.Theme,prefs.Hero,prefs.HomeRows,prefs.Collapsed,prefs.UiZoomPercent);
        Change(previous,("跟随系统","最近观看",new List<string>{"继续观看","最近添加"},false,100),
            value=>(prefs.Theme,prefs.Hero,prefs.HomeRows,prefs.Collapsed,prefs.UiZoomPercent)=value);
    }
}
