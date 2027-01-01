using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using static AnimeDesk.Ui;

namespace AnimeDesk;

// The view owns pickers and feedback. The profile coordinator owns all file work.
internal sealed class BackupSettingsView(Window owner,BackupCoordinator backups,Func<bool> canRestore,Func<int> intent,
    Action retire,Action restored,Action<string> notify)
{
    internal void Build(SettingsForm form,string directory,Action chooseFolder,Action resetFolder,Action<string> export)
    {
        form.Heading("备份与恢复");
        form.Help("备份包含本地档案、长评、设置、图片、截图与文件路径，不含视频。恢复前会保留当前档案的快照。备份可能包含隐私信息，请妥善保管。");
        var health=Txt("",13,"Muted",false,true).Pad(0,4,0,0);
        health.Visibility=Visibility.Collapsed;
        form.Add(Row(Btn("创建完整备份",BackupNow,"\uE74E","primary"),Btn("从备份恢复",()=>RestoreData(health)).Pad(10,0,0,0)));
        form.Add(Btn("检查本地档案",()=>CheckRecords(health),"","plain").LeftAlign().Pad(0,8,0,0));
        form.Add(health);
        form.Heading("自动备份");
        form.Help("保留最近 7 个备份日、4 周和 12 个月的快照。另保留最多 5 份操作前、3 份自动更新前的备份。可选择第二块磁盘上的文件夹。");
        form.Add(Txt(directory,14,"Muted",false,true));
        form.Add(Row(Btn("打开目录",()=>SettingsForm.OpenFolder(directory)),Btn("更换位置",chooseFolder).Pad(8,0,0,0),
            Btn("使用默认",resetFolder,"","plain")).Pad(0,10,0,0));
        form.Heading("导出");
        form.Help("分享片单省略本地路径和历史。跨设备完整恢复请使用 ZIP 备份。");
        var exports=new WrapPanel();
        foreach(var (label,ext) in new[]{("Excel 表格","xlsx"),("CSV","csv"),("JSON 数据","json"),("长评 Markdown","md"),("分享片单","txt")})
            exports.Children.Add(Btn(label,()=>{
                var d=new SaveFileDialog{FileName=AppProfile.ProductName+"-番剧库."+ext,Filter=$"{label}|*.{ext}"};
                if(d.ShowDialog(owner)!=true)return;
                try{export(d.FileName);}
                catch(Exception ex){
                    if(owner.IsVisible&&owner.IsEnabled)DialogFrame.Alert(owner,"导出未完成。"+ex.Message);
                    return;
                }
                notify("已导出 "+label);
            }).Pad(0,4,8,0));
        form.Add(exports);
    }

    bool Busy()
    {
        if(!backups.Busy)return false;
        notify("请等待当前检查或备份完成。");
        return true;
    }

    async void CheckRecords(SharpText result)
    {
        if(Busy())return;
        result.Visibility=Visibility.Visible;
        result.Text="正在检查已保存的档案…";
        try{
            var counts=await backups.Check();
            if(result.IsLoaded)result.Text=$"数据库检查通过，已保存 {counts.Seasons} 季、{counts.History} 条历史。上次扫描有 {counts.Pending} 个待确认、{counts.Unavailable} 个不可用的视频。";
        }catch(Exception){
            if(result.IsLoaded)result.Text="本次检查未通过，档案未改动。请保留现有备份，检查磁盘空间和权限后再试。";
        }
    }

    async void BackupNow()
    {
        if(Busy())return;
        var d=new SaveFileDialog{FileName=$"{AppProfile.ProductName}-番剧库-{DateTime.Now:yyyyMMdd-HHmmss}.zip",Filter="完整备份|*.zip"};
        if(d.ShowDialog(owner)!=true||Busy())return;
        try{
            notify("正在备份…");
            if(await backups.Manual(d.FileName))notify("备份已保存");
            else if(owner.IsVisible&&owner.IsEnabled)
                DialogFrame.Alert(owner,"备份已另存，但有图片失联、损坏或无法核验。已保留登记和能读取的文件，请重新连接磁盘或定位原图后再备份。");
        }
        catch(Exception ex){if(owner.IsVisible&&owner.IsEnabled)DialogFrame.Alert(owner,"备份未完成。"+ex.Message);}
    }

    async void RestoreData(FrameworkElement page)
    {
        int original=intent();
        bool Current()=>page.IsLoaded&&owner.IsVisible&&owner.IsEnabled&&original==intent()&&canRestore();
        if(backups.Busy||!Current()){notify("请先结束档案检查、备份、扫描和播放。");return;}
        var d=new OpenFileDialog{Title="仅打开可信的个人备份",Filter="番剧库备份|*.zip"};
        if(d.ShowDialog(owner)!=true)return;
        original=intent();
        try{
            if(await backups.RestoreAsync(d.FileName,Current,
                text=>DialogFrame.Confirm(owner,text+"\n恢复完成后本次程序将退出，请重新打开。"),()=>{
                    // Retiring old tasks advances this page's own intent. A save
                    // or restore error still belongs to the current dialog.
                    retire();
                    original=intent();
                }))
                restored();
            else if(page.IsLoaded&&!canRestore())notify("正在处理资料，请稍后重试。");
        }catch(Exception ex){
            if(Current())DialogFrame.Alert(owner,"恢复未完成。"+ex.Message);
        }
    }
}
