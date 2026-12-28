using Microsoft.Win32;
using System.IO;

namespace AnimeDesk;

// Only this executable and its same-directory legacy name belong to this installation.
internal sealed class WindowsStartup
{
    const string Run=@"Software\Microsoft\Windows\CurrentVersion\Run";
    readonly string exe="\""+Environment.ProcessPath+"\"";
    static bool Same(object? value,string path)=>string.Equals(value as string,path,StringComparison.OrdinalIgnoreCase);

    internal bool Enabled()
    {
        using var key=Registry.CurrentUser.OpenSubKey(Run);
        return Same(key?.GetValue(AppProfile.ProductName),exe);
    }

    internal void Set(bool enabled)
    {
        using var key=Registry.CurrentUser.CreateSubKey(Run);
        if(enabled)key.SetValue(AppProfile.ProductName,exe);
        else if(Same(key.GetValue(AppProfile.ProductName),exe))key.DeleteValue(AppProfile.ProductName,false);
        string legacy="\""+Path.Combine(AppContext.BaseDirectory,"AnimeDesk.exe")+"\"";
        if(Same(key.GetValue("AnimeDesk"),legacy))key.DeleteValue("AnimeDesk",false);
    }
}
