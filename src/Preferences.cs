using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using static AnimeDesk.Ui;

namespace AnimeDesk;
internal sealed partial class Shell
{

    Task? backupTask;
    async Task RunAutoBackup()
    {
        if(backupTask?.IsCompleted==false||restore||state.Seasons.Count==0)return;
        try{
            FlushEdits();string? dir=pref.BackupFolder==""?null:pref.BackupFolder;
            await (backupTask=Task.Run(()=>db.AutoBackup(dir)));
        }catch(Exception ex){Toast("自动备份未完成，原档案仍在。"+ex.Message);}
    }
    (Button smaller,SharpText value,Button larger,Button reset)? zoomControls;
    void RefreshZoomControl()
    {
        if(zoomControls is not { } controls)return;
        int percent=pref.UiZoomPercent;
        controls.value.Text=percent+"%";
        controls.smaller.IsEnabled=percent>80;
        controls.larger.IsEnabled=percent<150;
        controls.reset.IsEnabled=percent!=100;
    }
    FrameworkElement ZoomControl()
    {
        var minus=Btn("",()=>ChangeZoom(pref.UiZoomPercent-ZoomStep),"\uE738","plain","缩小界面");
        var plus=Btn("",()=>ChangeZoom(pref.UiZoomPercent+ZoomStep),"\uE710","plain","放大界面");
        var value=Txt("",14,"Text",true);
        value.TextAlignment=TextAlignment.Center;
        value.Width=60;
        var reset=Btn("还原",()=>ChangeZoom(100),"","plain","还原为 100%");
        var group=Panel(Row(minus,value,plus),Design.Field,1);
        zoomControls=(minus,value,plus,reset);
        RefreshZoomControl();
        return Row(group,reset.Pad(4,0,0,0));
    }

    FrameworkElement Preferences(out UIElement section)
    {
        var tabs=new WrapPanel();
        foreach(var k in new[]{"常规","外观与首页","媒体库","播放与字幕","网络与资料","数据与备份","关于"})
            tabs.Children.Add(Btn(k,()=>{if(settingsTab!=k){settingsTab=k;Render();}},"",k==settingsTab?"selected":"plain").Pad(0,2,5,4));
        var cards=Stack();
        section=cards;
        var pageContent=Stack(TitleLine("设置"),tabs.Pad(0,0,0,18),cards);
        if(settingsTab=="网络与资料"){cards.Children.Add(hub.NetworkSettings());return pageContent;}
        var p=Stack();
        void Add(UIElement e)=>p.Children.Add(e);
        void Help(string t)=>Add(Txt(t,13,"Muted",false,true).Pad(0,5,0,12));
        void Heading(string t){
            p=Stack(Txt(t,17,"Text",true).Pad(0,0,0,8));
            cards.Children.Add(Panel(p,Design.Sheet,18).Pad(0,0,12,12));
        }
        void Toggle(string t,bool current,Action<bool> apply)=>Add(Check(t,current,x=>{apply(x);FlushEdits();}));
        void Selector(string label,string[] options,string selected,Action<string> apply){
            var choice=Choice(options,selected,x=>{apply(x);FlushEdits();});
            choice.Width=196;
            choice.HorizontalAlignment=HorizontalAlignment.Left;
            Add(Line(label,choice));
        }
        void ActionButton(string label,Action fn)=>Add(Btn(label,fn).LeftAlign().Pad(0,3,0,4));
        switch(settingsTab)
        {
            case "常规":
                Heading("启动与退出");
                Selector("启动时打开",["首页",Library,"上次页面"],pref.StartupPage,v=>pref.StartupPage=v);
                Toggle("记住上次所在的显示器和窗口位置",pref.RememberScreen,v=>pref.RememberScreen=v);
                Toggle("启动后自动续播最近一部",pref.Resume,v=>pref.Resume=v);
                Toggle("点击关闭时留在系统托盘",pref.ToTray,v=>{pref.ToTray=v;if(v)EnsureTray();else RemoveTray();});
                if(!App.Test){
                    const string run=@"Software\Microsoft\Windows\CurrentVersion\Run";
                    string exe="\""+Environment.ProcessPath+"\"";
                    using var rk=Registry.CurrentUser.OpenSubKey(run);
                    string legacy="\""+Path.Combine(AppContext.BaseDirectory,"AnimeDesk.exe")+"\"";
                    bool Same(object? value,string path)=>string.Equals(value as string,path,StringComparison.OrdinalIgnoreCase);
                    var enabled=Same(rk?.GetValue(App.ProductName),exe);
                    Toggle("登录 Windows 后自动启动",enabled,v=>{
                        using var key=Registry.CurrentUser.CreateSubKey(run);
                        if(v)key.SetValue(App.ProductName,exe);
                        else if(Same(key.GetValue(App.ProductName),exe))key.DeleteValue(App.ProductName,false);
                        // Only retire an old entry for this very same program directory.
                        if(Same(key.GetValue("AnimeDesk"),legacy))key.DeleteValue("AnimeDesk",false);
                    });
                }
                Heading("隐私");
                Toggle("隐私观看模式",pref.Private,v=>{if(player!=null){Warn("请先关闭当前播放窗口，避免本次会话混入隐私记录。");Render();return;}pref.Private=v;if(v)hub.Cancel();Render();});
                Help("保留已有记录，不更新进度、历史、状态和统计。手动截图仍会保存到本机。");
                Heading("观看状态");
                Toggle("首次有效观看满一分钟后自动设为在看",pref.AutoStart,v=>pref.AutoStart=v);
                Toggle("完结且全部正片看完时自动设为看完",pref.AutoFinish,v=>pref.AutoFinish=v);
                Selector("单集算作已看",["75%","80%","85%","90%","95%","100%"],pref.WatchedPercent+"%",v=>pref.WatchedPercent=int.Parse(v.TrimEnd('%')));
                Help("按实际播放覆盖的百分比计算。手动指定的状态优先，重播不会覆盖。");
                break;
            case "外观与首页":
                Heading("窗口外观");
                Selector("明暗主题",["跟随系统","深灰","浅灰"],pref.Theme,v=>{pref.Theme=v;Palette(v);Render();});
                Add(Line("界面缩放",ZoomControl()));
                Help("按住 Ctrl 滚动鼠标滚轮调整大小，按 Ctrl + 0 还原。");
                collapseOption=Check("收起左侧导航",pref.Collapsed,SetRailCollapsed);
                Add(collapseOption);
                Heading("首页焦点");
                Selector("展示来源",["最近观看","正在观看","我的收藏","指定作品","指定图片","关闭"],pref.Hero,v=>{pref.Hero=v;Render();});
                if(pref.Hero=="指定作品")ActionButton(state.Seasons.Find(x=>x.Id==pref.HeroId)?.Name??"选择作品",()=>Choose("选择作品",state.Seasons.Select(s=>(SeasonLabel(s),(Action)(()=>{pref.HeroId=s.Id;Save();Render();})))));
                if(pref.Hero=="指定图片")ActionButton("选择本地图片",()=>{var path=NewImage();if(path!=null){pref.HeroImage=path;Save();Toast("已设置首页图片");}});
                Heading("首页栏目");
                foreach(var k in pref.HomeRows.Concat(new[]{"继续观看","最近添加","正在追番","我的收藏"}).Distinct().ToArray()){
                    int i=pref.HomeRows.IndexOf(k);
                    void Move(int delta){var j=i+delta;if(j<0||j>=pref.HomeRows.Count)return;pref.HomeRows.RemoveAt(i);pref.HomeRows.Insert(j,k);Save();Render();}
                    var buttons=Row();
                    if(i>=0){
                        var up=Btn("",()=>Move(-1),"\uE74A","plain","上移");
                        var down=Btn("",()=>Move(1),"\uE74B","plain","下移");
                        up.IsEnabled=i>0;down.IsEnabled=i+1<pref.HomeRows.Count;
                        buttons=Row(up,down);
                    }
                    Add(Pair(Check(k,i>=0,v=>{if(v)pref.HomeRows.Add(k);else pref.HomeRows.Remove(k);Save();Render();}),buttons));
                }
                ActionButton("恢复默认外观",()=>{pref.Theme="跟随系统";pref.Hero="最近观看";pref.HomeRows=["继续观看","最近添加"];pref.Collapsed=false;ApplyZoom(100);Palette(pref.Theme);Save();Render();});
                break;
            case "媒体库":
                Heading("视频文件夹");
                Add(Row(Btn("添加文件夹",SelectFolder,"\uE710","primary"),Btn("重新扫描",()=>_=RescanLibraryAsync()).Pad(8,0,0,0),Btn("待确认",()=>ManageFiles(null)).Pad(8,0,0,0)));
                Toggle("启动时检查新增视频，并监控文件夹变化",pref.WatchFolders,v=>{pref.WatchFolders=v;ResetWatchers();});
                Toggle("窗口隐藏后继续自动扫描",pref.BackgroundScan,v=>pref.BackgroundScan=v);
                Help("移除目录会停止扫描，保留视频文件与个人档案。移动了整个文件夹时请使用“迁移”。");
                foreach(var root in state.Roots.ToList()){
                    void Move(){
                        if(scanning){Toast("请等本轮扫描结束。");return;}
                        if(Folder("选择移动后的文件夹") is not string next)return;
                        if(!Confirm(LibraryScanner.PreviewRoot(state,root,next)))return;
                        WithSnapshot(()=>{LibraryScanner.MoveRoot(state,root,next);Save();Render();_=Import([next]);});
                    }
                    Add(Pair(Txt(root,14,"Text",false,true),Row(Btn("迁移",Move,"","plain"),Btn("移除",()=>{if(scanning){Toast("请等本轮扫描结束。");return;}if(Confirm("停止监控这个文件夹？")){state.Roots.Remove(root);Save();ResetWatchers();Render();}},"","plain"))).Pad(0,6,0,6));
                }
                if(state.FolderRules.Count>0)Heading("已记住的文件夹识别规则");
                foreach(var rule in state.FolderRules.ToArray())Add(Pair(Txt(rule.Folder,14,"Muted",false,true),Btn("忘记规则",()=>{LibraryScanner.Unbind(state,rule.Folder);Save();Render();})));
                break;
            case "播放与字幕":
                Heading("内置播放器");
                Help("底栏可以切换字幕、音轨、倍速和剧集。点齿轮调整硬件解码、连播、截图和操作偏好。");
                Heading("默认快捷键");
                foreach(var (key,action) in new[]{("空格","播放或暂停"),("左右方向键","快退或快进，按住右方向键临时加速"),("S","开关字幕"),("F","全屏"),("Esc","先收起菜单，再退出全屏"),("Ctrl + P","画中画"),("逗号 ,  /  句号 .","上一帧 / 下一帧"),("Ctrl + S","保存截图"),("Ctrl + K","搜索番剧"),("Ctrl + O","导入文件")})
                    Add(Line(key,Txt(action,14,"Text",false,true)).Pad(0,2,0,2));
                Heading("外部播放器");Help(pref.External==""?"未指定。使用外部播放器时无法保证同步进度。":pref.External);
                ActionButton("选择播放器",()=>{if(ChooseExternal())Render();});
                break;
            case "数据与备份":
                Heading("备份与恢复");
                Help("备份包含本地档案、长评、设置、图片、截图与文件路径，不含视频。恢复前会保留当前档案的快照。备份可能包含隐私信息，请妥善保管。");
                Add(Row(Btn("创建完整备份",BackupNow,"\uE74E","primary"),Btn("从备份恢复",RestoreData).Pad(10,0,0,0)));
                var health=Txt("",13,"Muted",false,true).Pad(0,4,0,0);
                health.Visibility=Visibility.Collapsed;
                Add(Btn("检查本地档案",()=>CheckRecords(health),"","plain").LeftAlign().Pad(0,8,0,0));
                Add(health);
                Heading("自动备份");
                Help("保留最近 7 个备份日、4 周和 12 个月的快照。另保留最多 5 份操作前、3 份自动更新前的备份。可选择第二块磁盘上的文件夹。");
                var dir=pref.BackupFolder==""?Local("backups"):pref.BackupFolder;
                Add(Txt(dir,14,"Muted",false,true));
                Add(Row(Btn("打开目录",()=>OpenFolder(dir)),Btn("更换位置",()=>{if(Folder("选择自动备份位置") is string folder){pref.BackupFolder=folder;Save();Render();}}).Pad(8,0,0,0),Btn("使用默认",()=>{pref.BackupFolder="";Save();Render();},"","plain")).Pad(0,10,0,0));
                Heading("导出");
                Help("分享片单省略本地路径和历史。跨设备完整恢复请使用 ZIP 备份。");
                var exports=new WrapPanel();
                foreach(var (label,ext) in new[]{("Excel 表格","xlsx"),("CSV","csv"),("JSON 数据","json"),("长评 Markdown","md"),("分享片单","txt")})
                    exports.Children.Add(Btn(label,()=>{var d=new SaveFileDialog{FileName=App.ProductName+"-番剧库."+ext,Filter=$"{label}|*.{ext}"};if(d.ShowDialog(this)==true){Store.Export(state,d.FileName);Toast("已导出 "+label);}}).Pad(0,4,8,0));
                Add(exports);break;
            default:
                var version=Txt(App.ProductName+"   "+typeof(App).Assembly.GetName().Version!.ToString(3),17,"Text",true);
                version.VerticalAlignment=VerticalAlignment.Center;
                p=Stack(Row(ApplicationLogo(42).Pad(0,0,10,0),version).Pad(0,0,0,8));
                cards.Children.Add(Panel(p,Design.Sheet,18).Pad(0,0,12,12));
                Help($"Windows x64   ·   {(App.Portable?"便携版":"安装版")}\n\n{Design.FontNotice}\n使用 .NET 10、WPF 和 SQLite。内置播放界面使用 libmpv。可选番剧资料来自 Bangumi 番组计划。");
                Help("© 2026 YumeCream contributors · GPL-3.0-only\n可按许可修改和再分发本程序，不提供担保。许可和第三方声明见程序目录中的 LICENSE 和 THIRD-PARTY.md。");
                ActionButton("打开本地数据目录",()=>OpenFolder(App.Root));ActionButton("打开程序目录",()=>OpenFolder(AppContext.BaseDirectory));
                Heading("本机字体");
                var fonts=LocalMiSans.Current;
                bool waiting=fontRetry.Pending;
                Help(fonts.PendingRemoval ? "已恢复思源黑体，重新启动后移除导入的副本。" :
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
                            if(!fontRetry.Stop())Toast("无法取消自动下载，请检查本机文件夹权限。");
                            Render(true);
                        }).Pad(0,0,6,4));
                        if(!pref.Offline)fontActions.Children.Add(Btn(waiting?"立即重试":"下载 MiSans",()=>SetupFont(null)).Pad(0,0,6,4));
                        fontActions.Children.Add(Btn("导入本机 MiSans",ImportLocalFont).Pad(0,0,6,4));
                    }
                }
                if(!pref.Offline)
                    fontActions.Children.Add(Btn("小米官网",()=>MiSansSetup.Open(LocalMiSans.Website,this),"","plain"));
                if(!pref.Offline||fonts.SavedAgreement()!=null)
                    fontActions.Children.Add(Btn("字体许可协议",()=>{
                        if(fonts.SavedAgreement() is string path)MiSansSetup.Open(path,this);
                        else if(!pref.Offline)MiSansSetup.Open(LocalMiSans.AgreementUrl,this);
                        else Toast("暂时无法读取本机许可协议。");
                    },"","plain"));
                Add(fontActions);
                Help("MiSans 4.009  ·  Copyright © 2020-2025 Beijing Xiaomi Mobile Software Co.,Ltd. All Rights Reserved.");
                break;
        }
        return pageContent;
    }
    void SetupFont(string? archive)
    {
        if(fontRetry.Busy){Toast("正在下载 MiSans，完成后会自动切换。");return;}
        bool before=fontRetry.Pending;
        bool? result;
        fontRetry.Pause();
        try{result=MiSansSetup.Show(this,pref,fontRetry,archive);}
        finally{fontRetry.Refresh();}
        if(result!=true){
            if(before!=fontRetry.Pending)Render(true);
            if(fontRetry.Pending&&!before)Toast("暂用思源黑体，联网后会自动重试。");
            return;
        }
        bool applied=Design.ReloadFont();
        Render(true);
        Toast(applied?"已切换到 MiSans。":"暂用思源黑体，重启后将重新检查字体。");
    }
    void ImportLocalFont()
    {
        var dialog=new OpenFileDialog{Title="选择小米官方 MiSans.zip",Filter="小米字体包|*.zip",CheckFileExists=true};
        if(dialog.ShowDialog(this)==true)SetupFont(dialog.FileName);
    }
    void RestoreSystemFont()
    {
        if(!Confirm("切换回思源黑体？重新启动后会移除 YumeCream 导入的字体和协议副本。原始文件和系统字体会保留。"))return;
        try{
            if(!fontRetry.Stop())throw new IOException();
            LocalMiSans.Current.RestoreSystem();
            Design.ReloadFont();
            Render(true);
            Toast("已恢复思源黑体。");
        }catch(Exception ex) when(LocalMiSans.Recoverable(ex)){Toast("无法切换字体，请检查本机目录权限。");}
    }
    static void OpenFolder(string dir){Directory.CreateDirectory(dir);Process.Start(new ProcessStartInfo(dir){UseShellExecute=true});}
    async void CheckRecords(SharpText result){
        if(backupTask?.IsCompleted==false){Toast("请等待当前检查或备份完成。");return;}
        result.Visibility=Visibility.Visible;
        result.Text="正在检查已保存的档案…";
        try{
            var checking=Task.Run(db.CheckRecords);
            backupTask=checking;
            var counts=await checking;
            result.Text=$"数据库检查通过，已保存 {counts.Seasons} 季、{counts.History} 条历史。上次扫描有 {counts.Pending} 个待确认、{counts.Unavailable} 个不可用的视频。";
        }catch(Exception){result.Text="本次检查未通过，档案未改动。请保留现有备份，检查磁盘空间和权限后再试。";}
    }
    async void BackupNow(){
        if(backupTask?.IsCompleted==false){Toast("请等待当前检查或备份完成。");return;}
        var d=new SaveFileDialog{FileName=$"{App.ProductName}-番剧库-{DateTime.Now:yyyyMMdd-HHmmss}.zip",Filter="完整备份|*.zip"};
        if(d.ShowDialog(this)!=true)return;Save();var dest=d.FileName;
        try{Toast("正在备份…");await (backupTask=Task.Run(()=>db.Backup(dest)));Toast("备份已保存");}
        catch(Exception ex){Warn("备份未完成。"+ex.Message);}
    }
    void RestoreData(){
        if(backupTask?.IsCompleted==false||scanning||player!=null){Toast("请先结束档案检查、备份、扫描和播放。");return;}
        var d=new OpenFileDialog{Title="仅打开可信的个人备份",Filter="番剧库备份|*.zip"};
        if(d.ShowDialog(this)!=true)return;
        if(!Confirm(db.Preview(d.FileName)+"\n恢复完成后本次程序将退出，请重新打开。"))return;
        if(backupTask?.IsCompleted==false||scanning||player!=null||preparingChange){Toast("正在处理资料，请稍后重试。");return;}
        hub.Cancel();Save();db.Restore(d.FileName);restore=true;forceQuit=true;Close();
    }
}
