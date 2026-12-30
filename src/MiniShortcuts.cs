using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using static AnimeDesk.Ui;

namespace AnimeDesk;

internal sealed partial class Shell
{
    const int BossId=0x5911,PassId=0x5912;
    [DllImport("user32",SetLastError=true)]static extern bool RegisterHotKey(nint hwnd,int id,uint mods,uint key);
    [DllImport("user32")]static extern bool UnregisterHotKey(nint hwnd,int id);
    HwndSource? keySource;
    readonly List<Window> covered=new();
    bool bossUnavailable,passUnavailable,quietExit,exitAfterHide;
    void SetupMiniKeys()
    {
        if(profile.Test)return;
        keySource=HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        keySource?.AddHook(ProcessMiniKey);
        RegisterMiniKeys();
    }
    nint ProcessMiniKey(nint hwnd,int msg,nint id,nint data,ref bool handled)
    {
        if(msg!=0x312||ending||(id!=BossId&&id!=PassId))return 0;
        handled=true;
        // Do not close WPF windows from inside the native message hook.
        _=Dispatcher.InvokeAsync(()=>{
            if(ending)return;
            if(id==PassId){mini?.Send(new("pass"));return;}
            if(bossHidden)RestorePrivacy();else BossHide();
        },DispatcherPriority.Send);
        return 0;
    }
    void RemoveMiniKeys()
    {
        if(keySource==null)return;
        UnregisterHotKey(keySource.Handle,BossId);
        UnregisterHotKey(keySource.Handle,PassId);
    }
    void RegisterMiniKeys()
    {
        if(keySource==null)return;
        RemoveMiniKeys();
        bool Bind(int id,string name){
            try{
                if(new KeyGestureConverter().ConvertFromInvariantString(name) is not KeyGesture g ||
                   g.Modifiers==ModifierKeys.None||g.Key==Key.None)return false;
                return RegisterHotKey(keySource.Handle,id,(uint)g.Modifiers|0x4000,(uint)KeyInterop.VirtualKeyFromKey(g.Key));
            }catch(Exception){return false;}
        }
        bossUnavailable=!Bind(BossId,miniOptions.BossKey);
        passUnavailable=mini!=null&&!Bind(PassId,miniOptions.PassKey);
        if(bossUnavailable&&!bossHidden)Toast("老板键被占用，请在设置中更换快捷键。",5500);
    }
    void BossHide()
    {
        if(bossHidden||ending)return;
        bossHidden=true;
        DialogFrame.SetPrivacy(this,true);
        if(ActiveFlyout is {} flyout)flyout.Close();
        navigation.NextIntent();
        trayIcon.CloseMenu();
        if(mini!=null)mini.Send(new("hide"));
        if(player is { } active){
            var back=bossReturn;
            var paused=Detach(active);
            if(back!=null&&paused!=null){
                string mode=!miniOptions.ResumeOnShow||!paused.Playing?"pause":paused.Muted?"mute":"play";
                resumeWindow=()=>back(paused,mode);
            }
        }
        foreach(var target in Application.Current.Windows.Cast<Window>().Reverse()){
            if(target==this||!target.IsVisible||DialogFrame.CancelDecision(target))continue;
            covered.Add(target);
            target.Hide();
        }
        Hide();
        var guarded=BlockAutoplay();
        EnsureTray();
        if(miniOptions.ExitOnBoss&&guarded){
            if(mini==null)ExitQuietly();
            else {exitAfterHide=true;mini.Send(new("shutdown"));}
        }
    }
    void RestorePrivacy()
    {
        if(ending||exitAfterHide)return;
        bossHidden=false;quietExit=false;
        DialogFrame.SetPrivacy(this,false);
        if(mini!=null){mini.Send(new("show"));return;}
        var back=resumeWindow;resumeWindow=null;
        if(back!=null){
            try{back();}catch(Exception){Toast("上次播放无法恢复。");}
        }
        if(player==null){
            Show();if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;
            Activate();folders.Resume();
        }
        // Restore owners before children. Keep pending entries until actually
        // shown so a second boss key can suppress a queued restore.
        foreach(var w in covered.AsEnumerable().Reverse().ToArray()){
            _=Dispatcher.InvokeAsync(()=>{
                if(ending||bossHidden||!covered.Remove(w)||!w.IsLoaded||w.IsVisible)return;
                w.ShowDialog();
            });
        }
        if(!pref.ToTray)RemoveTray();
    }
    void ExitQuietly()
    {
        exitAfterHide=false;quietExit=true;bossHidden=true;forceQuit=true;
        Hide();Close();
    }
    Button MiniBinding(bool pass)
    {
        var value=pass?miniOptions.PassKey:miniOptions.BossKey;
        var label=Txt(value,14);
        var btn=Btn(value,()=>{},"","plain");
        btn.Content=label;
        bool capture=false;
        btn.Click+=(_,_)=>{btn.Focus();capture=true;label.Text="请按组合键";};
        btn.LostKeyboardFocus+=(_,_)=>{capture=false;label.Text=value;};
        btn.PreviewKeyDown+=(_,e)=>{
            if(!capture)return;
            e.Handled=true;
            var key=e.Key==Key.System?e.SystemKey:e.Key;
            if(key==Key.Escape){capture=false;label.Text=value;return;}
            if(key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)return;
            var mods=Keyboard.Modifiers;
            if((mods&(ModifierKeys.Control|ModifierKeys.Alt))==0){Toast("请同时按下 Ctrl 或 Alt。");return;}
            string name;
            try{name=new KeyGestureConverter().ConvertToInvariantString(new KeyGesture(key,mods))!;}
            catch{Toast("请换一个组合键。");return;}
            if(name is "Ctrl+O" or "Ctrl+K"||PlayerPrefs.Read(profile.Root).Keys.ContainsValue(name)){
                Toast("这个组合键已用于其他操作，请换一个。");return;
            }
            if(name==(pass?miniOptions.BossKey:miniOptions.PassKey)){Toast("两个快捷键不能相同。");return;}
            if(name==value){label.Text=value;capture=false;return;}
            if(keySource!=null){
                const int probe=0x5913;
                if(!RegisterHotKey(keySource.Handle,probe,(uint)mods|0x4000,(uint)KeyInterop.VirtualKeyFromKey(key))){
                    Toast("这个快捷键已被占用。");return;
                }
                UnregisterHotKey(keySource.Handle,probe);
            }
            var updated=pass?miniOptions with{PassKey=name}:miniOptions with{BossKey=name};
            if(!TryWriteMiniOptions(updated)){label.Text=value;capture=false;return;}
            if(pass)miniOptions.PassKey=name;else miniOptions.BossKey=name;
            value=label.Text=name;capture=false;
            RegisterMiniKeys();
        };
        return btn;
    }
}
