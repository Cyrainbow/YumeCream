using System.Windows;
using System.Windows.Controls;
using static AnimeDesk.Ui;
using YumeCream.Mini;

namespace AnimeDesk;

internal static class PlaybackSettingsView
{
    internal static void Playback(SettingsForm f,Settings pref,string miniKey,Action showMini,Action chooseExternal)
    {
        f.Heading("内置播放器");
        f.Help("底栏可以切换字幕、音轨、倍速和剧集。点齿轮调整硬件解码、连播、截图和操作偏好。");
        f.ActionButton("摸鱼小窗与老板键",showMini);
        f.Heading("默认快捷键");
        foreach(var (key,action) in new[]{("空格","播放或暂停"),("左右方向键","快退或快进，按住右方向键临时加速"),("S","开关字幕"),("F","全屏"),("Esc","先收起菜单，再退出全屏"),(miniKey,"摸鱼小窗"),("逗号 ,  /  句号 .","上一帧 / 下一帧"),("Ctrl + S","保存截图"),("Ctrl + K","搜索番剧"),("Ctrl + O","导入文件")})
            f.Add(Line(key,Txt(action,14,"Text",false,true)).Pad(0,2,0,2));
        f.Heading("外部播放器");f.Help(pref.External==""?"未指定。使用外部播放器时无法保证同步进度。":pref.External);
        f.ActionButton("选择播放器",chooseExternal);
    }

    internal static void Mini(SettingsForm f,MiniSettings opt,Action SaveMini,Action back,Func<bool,Button> binding,bool bossUnavailable)
    {
        f.Heading("摸鱼小窗");
        f.ActionButton("返回播放与字幕",back);
        f.Help("小窗始终静音。双击画面立即隐藏，恢复普通播放请用右上角的恢复按钮。按住 Ctrl 可临时解除穿透。");
        void MiniChoice(string name,string[] labels,string[] keys,string current,Action<string> save){
            f.Selector(name,labels,labels[Math.Max(0,Array.IndexOf(keys,current))],label=>save(keys[Array.IndexOf(labels,label)]),save:SaveMini);
        }
        MiniChoice("恢复普通播放器",["暂停，等待手动播放","保持静音并播放","恢复原音量并播放"],["pause","mute","play"],opt.ReturnMode,x=>opt.ReturnMode=x);
        MiniChoice("关闭小窗",["返回番剧详情","退出软件"],["detail","exit"],opt.ExitOnClose?"exit":"detail",x=>opt.ExitOnClose=x=="exit");
        MiniChoice("最后一集结束时",["停留在小窗","返回番剧详情","隐藏到托盘"],["stay","detail","tray"],opt.EndMode,x=>opt.EndMode=x);
        f.Heading("老板键");
        f.Add(Line("全局隐藏与恢复",binding(false)));
        f.Add(Line("切换小窗鼠标穿透",binding(true)));
        f.Help(bossUnavailable?"老板键被占用，点击快捷键可更改。":"点击快捷键后按下新组合，Esc 取消。鼠标穿透期间请用老板键隐藏小窗。");
        MiniChoice("按下老板键或双击小窗",["暂停并隐藏","保存进度并退出"],["hide","exit"],opt.ExitOnBoss?"exit":"hide",x=>opt.ExitOnBoss=x=="exit");
        f.Toggle("恢复隐藏窗口时继续之前的播放",opt.ResumeOnShow,x=>opt.ResumeOnShow=x,save:SaveMini);
        f.Heading("窗口与字幕");
        f.Toggle("吸附屏幕边缘",opt.Snap,x=>opt.Snap=x,save:SaveMini);
        MiniChoice("靠近边缘后",["保持显示","收起并保留提示条","完全隐藏"],["off","strip","full"],opt.Edge,x=>opt.Edge=x);
        f.Toggle("收起到边缘时暂停播放",opt.PauseEdge,x=>opt.PauseEdge=x,save:SaveMini);
        f.Selector("小窗字幕大小",["75%","90%","100%","115%","130%","150%","175%","200%"],$"{opt.SubtitleScale*100:0}%",x=>opt.SubtitleScale=int.Parse(x.TrimEnd('%'))/100d,save:SaveMini);
    }
}
