using System.IO;
using System.Windows;
using System.Windows.Controls;
using static AnimeDesk.Ui;
namespace AnimeDesk;

public sealed partial class MetadataHub
{
    // Only restore the chosen field from the last known snapshot. No network or file deletion.
    void RestoreFields(Season s)
    {
        var dialog=Dialog("管理手动修改",595,555);
        var entries=Stack();
        var hint=Hint("已锁定的项目不会被联网更新覆盖。选中要恢复的项目，保存后仅替换这些内容。");
        var m=s.Metadata;
        var choices=new HashSet<string>();
        void Add(string key,string title,string caption,string photo="")
        {
            if(!s.Locked.Contains(key))return;
            var content=Stack(Txt(title,16,"Text",true),Hint(caption==""?"暂无网络原值，保留当前设置。":caption));
            if(photo!="" && images.Picture(photo,200) is {} img)
                content.Children.Add(new SoftBorder{Width=79,Height=116,CornerRadius=new(Design.Action),Background=Fill(img)}.LeftAlign());
            var slot=new ContentControl{VerticalAlignment=VerticalAlignment.Center};
            void Draw()
            {
                var selected=choices.Contains(key);
                slot.Content=Btn(selected?"撤回":"选中",()=>{
                    if(!choices.Remove(key))choices.Add(key);
                    Draw();
                },"",selected?"selected":"");
                slot.IsEnabled=caption!="";
            }
            Draw();
            entries.Children.Add(Panel(Pair(content,slot.Pad(10,2,0,0)),Design.Card,16).Pad(0,4,0,4));
        }
        Add(nameof(s.Name),"显示名称",m.Name);
        Add(nameof(s.Year),"年份",m.Year>0?m.Year.ToString():"");
        Add(nameof(s.Total),"正片总集数",m.Total>0?m.Total.ToString():"");
        Add(nameof(s.Finished),"完结状态",m.End==""?"":m.Finished?"已完结":"尚未结束");
        Add(nameof(s.Summary),"简介",m.Summary);
        Add(nameof(s.Aliases),"别名",string.Join("、",m.Aliases));
        Add(nameof(s.Genres),"类型",string.Join("、",m.Genres));
        Add(nameof(s.Cover),"封面",File.Exists(Path.Combine(root,m.CachedImage))?"恢复上次缓存的封面":"",m.CachedImage);
        Add(nameof(s.Background),"详情背景","清除指定图片，恢复默认背景。原始文件会保留。");
        var apply=Btn("应用所选",()=>{
            if(choices.Count==0){hint.Text="请先选择一项。";return;}
            try{writer.RestoreFields(s,m,choices);}
            catch(Exception){hint.Text="资料已变化或暂时无法保存，请重新核对。";return;}
            dialog.Close();refresh();toast($"已恢复 {choices.Count} 项。");
        },"","primary");
        var layout=new DockPanel{Margin=new Thickness(24,0,24,18)};
        var footer=Options(apply,Btn("取消",()=>dialog.Close()));
        DockPanel.SetDock(hint,Dock.Top);DockPanel.SetDock(footer,Dock.Bottom);
        layout.Children.Add(hint);layout.Children.Add(footer);
        layout.Children.Add(Scroll(entries));
        dialog.Content=layout;
        dialog.ShowDialog();
    }
}
