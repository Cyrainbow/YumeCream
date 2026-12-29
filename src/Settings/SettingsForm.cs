using System.Windows;
using System.Diagnostics;
using System.IO;
using System.Windows.Controls;
using static AnimeDesk.Ui;

namespace AnimeDesk;

// One render owns these controls. Changes are committed before any side effect.
internal sealed class SettingsForm(StackPanel cards,Action persist,Action failure)
{
    StackPanel p=Stack();
    internal void Add(UIElement e)=>p.Children.Add(e);
    internal void Help(string t)=>Add(Txt(t,13,"Muted",false,true).Pad(0,5,0,12));
    internal void Heading(string t)=>Start(Txt(t,17,"Text",true).Pad(0,0,0,8));
    internal void Start(UIElement heading){
        p=Stack(heading);
        cards.Children.Add(Panel(p,Design.Sheet,18).Pad(0,0,12,12));
    }
    internal Action<T> Change<T>(T current,Action<T> assign,Action<T>? after=null,Action? save=null)
    {
        var change=new PreferenceChange<T>(current,assign,save??persist);
        return value=>{
            try{change.Apply(value);}
            catch(Exception){failure();return;}
            after?.Invoke(value);
        };
    }
    internal void Toggle(string t,bool current,Action<bool> apply,Action<bool>? after=null,Action? save=null)
        =>Add(Check(t,current,Change(current,apply,after,save)));
    internal void Selector(string label,string[] options,string selected,Action<string> apply,Action<string>? after=null,Action? save=null){
        var choice=Choice(options,selected,Change(selected,apply,after,save));
        choice.Width=196;
        choice.HorizontalAlignment=HorizontalAlignment.Left;
        Add(Line(label,choice));
    }
    internal void ActionButton(string label,Action fn)=>Add(Btn(label,fn).LeftAlign().Pad(0,3,0,4));
    internal static void OpenFolder(string dir)
    {
        try{
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo(dir){UseShellExecute=true});
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException){
            DialogFrame.Alert(null,"无法打开目录，请检查路径是否存在及访问权限。");
        }
    }
}
