using Microsoft.Win32;
using System.IO;

namespace AnimeDesk;

// Only this executable and its same-directory legacy name belong to this installation.
internal sealed class WindowsStartup
{
    const string Run=@"Software\Microsoft\Windows\CurrentVersion\Run";
    readonly string? exe=string.IsNullOrWhiteSpace(Environment.ProcessPath)?null:"\""+Environment.ProcessPath+"\"";
    static bool Same(object? value,string path)=>string.Equals(value as string,path,StringComparison.OrdinalIgnoreCase);

    internal bool Enabled()
    {
        if(exe==null)return false;
        using var key=Registry.CurrentUser.OpenSubKey(Run);
        return Same(key?.GetValue(AppProfile.ProductName),exe);
    }

    internal void Set(bool enabled)
    {
        if(enabled&&exe==null)throw new InvalidOperationException("无法确定当前程序路径。");
        using var key=Registry.CurrentUser.CreateSubKey(Run);
        if(enabled)key.SetValue(AppProfile.ProductName,exe!);
        else if(exe!=null&&Same(key.GetValue(AppProfile.ProductName),exe))key.DeleteValue(AppProfile.ProductName,false);
        string legacy="\""+Path.Combine(AppContext.BaseDirectory,"AnimeDesk.exe")+"\"";
        if(Same(key.GetValue("AnimeDesk"),legacy))key.DeleteValue("AnimeDesk",false);
    }
}
