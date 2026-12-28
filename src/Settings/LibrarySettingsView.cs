using System.Windows;
using System.Windows.Controls;
using static AnimeDesk.Ui;

namespace AnimeDesk;

internal static class LibrarySettingsView
{
    internal static void Build(SettingsForm f,Settings pref,IReadOnlyList<string> roots,IReadOnlyList<FolderBinding> rules,
        Action selectFolder,Action scan,Action pending,Action watchChanged,Action<string> move,Action<string> remove,Action<string> forget)
    {
        f.Heading("视频文件夹");
        f.Add(Row(Btn("添加文件夹",selectFolder,"\uE710","primary"),Btn("重新扫描",scan).Pad(8,0,0,0),Btn("待确认",pending).Pad(8,0,0,0)));
        f.Toggle("启动时检查新增视频，并监控文件夹变化",pref.WatchFolders,v=>pref.WatchFolders=v,_=>watchChanged());
        f.Toggle("窗口隐藏后继续自动扫描",pref.BackgroundScan,v=>pref.BackgroundScan=v);
        f.Help("移除目录会停止扫描，保留视频文件与个人档案。移动了整个文件夹时请使用“迁移”。");
        foreach(var root in roots.ToArray()){
            var buttons=Row(Btn("迁移",()=>move(root),"","plain"),Btn("移除",()=>remove(root),"","plain"));
            f.Add(Pair(Txt(root,14,"Text",false,true),buttons).Pad(0,6,0,6));
        }
        if(rules.Count>0)f.Heading("已记住的文件夹识别规则");
        foreach(var rule in rules.ToArray())
            f.Add(Pair(Txt(rule.Folder,14,"Muted",false,true),Btn("忘记规则",()=>forget(rule.Folder))));
    }
}
