using System.Windows;
using System.Windows.Controls;
using static AnimeDesk.Ui;
using Microsoft.Win32;
using System.IO;

namespace AnimeDesk;

internal sealed class FontSettingsView(Window owner,AppProfile profile,Settings pref,FontRetry fontRetry,
    Func<string?,bool?> setup,Action<string> open,Action refresh,Action<string> notify)
{
    internal void Build(SettingsForm f,Image logo)
    {
        var version=Txt(AppProfile.ProductName+"   "+typeof(AppProfile).Assembly.GetName().Version!.ToString(3),17,"Text",true);
        version.VerticalAlignment=VerticalAlignment.Center;
        f.Start(Row(logo.Pad(0,0,10,0),version).Pad(0,0,0,8));
        f.Help($"Windows x64   ·   {(profile.Portable?"便携版":"安装版")}\n\n{Design.FontNotice}\n使用 .NET 10、WPF 和 SQLite。内置播放界面使用 libmpv。可选番剧资料来自 Bangumi 番组计划。");
        f.Help("© 2026 YumeCream contributors · GPL-3.0-only\n可按许可修改和再分发本程序，不提供担保。许可和第三方声明见程序目录中的 LICENSE 和 THIRD-PARTY.md。");
        f.ActionButton("打开本地数据目录",()=>SettingsForm.OpenFolder(profile.Root));f.ActionButton("打开程序目录",()=>SettingsForm.OpenFolder(AppContext.BaseDirectory));
        f.Heading("本机字体");
        var fonts=LocalMiSans.Current;
        bool waiting=fontRetry.Pending;
        f.Help(fonts.PendingRemoval ? "已恢复思源黑体，重新启动后移除导入的副本。" :
            fonts.Rejected ? "本机字体未通过校验，已使用思源黑体。可先恢复默认字体，再重新导入。" :
            fonts.Selected&&!Design.UsesLocalMiSans ? "已导入小米 MiSans 4.009，完全退出后重新打开即可使用。" :
            fonts.Selected ? "已启用小米官方原版字体，仅当前 Windows 用户可用，不随备份或便携版迁移。" :
            waiting ? (pref.Offline?"完全离线，已暂停 MiSans 自动下载。":"暂用思源黑体，MiSans 下载成功后自动切换。") :
            pref.Offline ? "完全离线时，把小米原版 ZIP 和许可协议 PDF 放在同一目录即可导入。" :
            "可直接从小米官网下载原版字体，仅供本机使用，不随备份或便携版迁移。");
        var fontActions=new WrapPanel();
        if(!fonts.PendingRemoval){
            if(fonts.Selected)fontActions.Children.Add(Btn("恢复默认字体",RestoreSystemFont));
            else{
                if(waiting)fontActions.Children.Add(Btn("取消自动下载",()=>{
                    if(!fontRetry.Stop())notify("无法取消自动下载，请检查本机文件夹权限。");
                    refresh();
                }).Pad(0,0,6,4));
                if(!pref.Offline)fontActions.Children.Add(Btn(waiting?"立即重试":"下载 MiSans",()=>SetupFont(null)).Pad(0,0,6,4));
                fontActions.Children.Add(Btn("导入本机 MiSans",ImportLocalFont).Pad(0,0,6,4));
            }
        }
        if(!pref.Offline)
            fontActions.Children.Add(Btn("小米官网",()=>open(LocalMiSans.Website),"","plain"));
        if(!pref.Offline||fonts.SavedAgreement()!=null)
            fontActions.Children.Add(Btn("字体许可协议",()=>{
                if(fonts.SavedAgreement() is string path)open(path);
                else if(!pref.Offline)open(LocalMiSans.AgreementUrl);
                else notify("暂时无法读取本机许可协议。");
            },"","plain"));
        f.Add(fontActions);
        f.Help("MiSans 4.009  ·  Copyright © 2020-2025 Beijing Xiaomi Mobile Software Co.,Ltd. All Rights Reserved.");
    }
    void SetupFont(string? archive)
    {
        if(fontRetry.Busy){notify("正在下载 MiSans，完成后会自动切换。");return;}
        bool before=fontRetry.Pending;
        bool? result;
        fontRetry.Pause();
        try{result=setup(archive);}
        finally{fontRetry.Refresh();}
        if(result!=true){
            if(before!=fontRetry.Pending)refresh();
            if(fontRetry.Pending&&!before)notify("暂用思源黑体，联网后会自动重试。");
            return;
        }
        bool applied=Design.ReloadFont();
        refresh();
        notify(applied?"已切换到 MiSans。":"暂用思源黑体，重启后将重新检查字体。");
    }
    void ImportLocalFont()
    {
        var dialog=new OpenFileDialog{Title="选择小米官方 MiSans.zip",Filter="小米字体包|*.zip",CheckFileExists=true};
        if(dialog.ShowDialog(owner)==true)SetupFont(dialog.FileName);
    }
    void RestoreSystemFont()
    {
        if(!DialogFrame.Confirm(owner,"切换回思源黑体？重新启动后会移除 YumeCream 导入的字体和协议副本。原始文件和系统字体会保留。"))return;
        try{
            if(!fontRetry.Stop())throw new IOException();
            LocalMiSans.Current.RestoreSystem();
            Design.ReloadFont();
            refresh();
            notify("已恢复思源黑体。");
        }catch(Exception ex) when(LocalMiSans.Recoverable(ex)){notify("无法切换字体，请检查本机目录权限。");}
    }
}
