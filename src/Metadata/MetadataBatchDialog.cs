using System.Windows;
using System.Windows.Controls;
using static AnimeDesk.Ui;
using static AnimeDesk.MetadataVisuals;

namespace AnimeDesk;

internal sealed class MetadataBatchDialog(Window owner,NetworkSettingsViewModel network,MetadataJobs jobs,Action<string> toast)
{
    internal void Show(bool force,bool fromLibrary=false)
    {
        if(network.Offline){toast("当前为完全离线，可在网络设置中切换。");return;}
        var targets=network.Preview(force).Select(MetadataTarget.Capture).ToArray();
        if(targets.Length==0){var note=force?"还没有匹配的季度。":"没有需要补全的番剧。";jobs.SetStatus(note);if(fromLibrary)toast(note);return;}
        var prompt=Dialog(owner,force?"刷新已有资料":"补全缺失资料",535,450);
        var list=Stack();
        int shown=0;
        void ShowPage(){
            if(shown>0)list.Children.RemoveAt(list.Children.Count-1);
            foreach(var target in targets.Skip(shown).Take(50))
            {
                var s=target.Season;
                var title=s.BangumiId>0?"":BgmMerge.BatchQuery(s);
                var label=s.BangumiId>0?$"#{s.BangumiId}":title==""?"需手动匹配":"按片名";
                var item=Stack(Txt(s.Name,15,"Text",false,true));
                if(title!="" && title!=s.Name)item.Children.Add(Hint($"将搜索「{title}」"));
                list.Children.Add(Pair(item,Txt(label,13,"Muted").Pad(12,0,0,0)).Pad(0,7,0,7));
            }
            shown+=50;
            if(shown<targets.Length)list.Children.Add(Btn("查看更多",ShowPage,"","plain"));
        }
        ShowPage();
        var ok=Btn("开始更新",()=>DialogFrame.Answer(prompt,true),"","primary");
        var top=Stack(Title($"将处理 {targets.Length} 季"),Hint("只向 Bangumi 发送片名或条目编号。"+
            (force?"刷新已有资料，保留手动锁定的内容。":"保留手动修改，无法确定的条目需手动匹配。")));
        var footer=Options(ok,Btn("取消",()=>prompt.Close()));
        var outer=new DockPanel{Margin=new Thickness(24,0,24,18)};
        DockPanel.SetDock(top,Dock.Top);DockPanel.SetDock(footer,Dock.Bottom);
        outer.Children.Add(top);outer.Children.Add(footer);outer.Children.Add(Scroll(list));
        prompt.Content=outer;
        if(DialogFrame.ShowDecision(prompt))
            _=jobs.ConfirmedBatchAsync(targets,force);
    }
}
