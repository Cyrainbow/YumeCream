using static AnimeDesk.Ui;

namespace AnimeDesk;

internal static class GeneralSettingsView
{
    internal static void Build(SettingsForm f,Settings pref,bool test,Action<bool> tray,Action<bool> privacy)
    {
        f.Heading("启动与退出");
        f.Selector("启动时打开",["首页","番剧库","上次页面"],pref.StartupPage,v=>pref.StartupPage=v);
        f.Toggle("记住上次所在的显示器和窗口位置",pref.RememberScreen,v=>pref.RememberScreen=v);
        f.Toggle("启动后自动续播最近一部",pref.Resume,v=>pref.Resume=v);
        f.Toggle("点击关闭时留在系统托盘",pref.ToTray,v=>pref.ToTray=v,tray);
        if(!test){
            var startup=new WindowsStartup();
            bool enabled;
            try{enabled=startup.Enabled();}
            catch(Exception ex) when(ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException){enabled=false;}
            f.Toggle("登录 Windows 后自动启动",enabled,v=>enabled=v,save:()=>startup.Set(enabled));
        }
        f.Heading("隐私");
        f.Add(Check("隐私观看模式",pref.Private,privacy));
        f.Help("保留已有记录，不更新进度、历史、状态和统计。手动截图经确认后仍会保存到本机并记入截图库。");
        f.Heading("观看状态");
        f.Toggle("首次有效观看满一分钟后自动设为在看",pref.AutoStart,v=>pref.AutoStart=v);
        f.Toggle("完结且全部正片看完时自动设为看完",pref.AutoFinish,v=>pref.AutoFinish=v);
        f.Selector("单集算作已看",["75%","80%","85%","90%","95%","100%"],pref.WatchedPercent+"%",v=>pref.WatchedPercent=int.Parse(v.TrimEnd('%')));
        f.Help("按实际播放覆盖的百分比计算。手动指定的状态优先，重播不会覆盖。");
    }
}
