using System.Windows;
using System.Windows.Controls;
using static AnimeDesk.Ui;
using static AnimeDesk.MetadataVisuals;

namespace AnimeDesk;

internal sealed class FieldRestoreDialog(Window owner,ProfileImages images,MetadataWriter writer,Action refresh,Action<string> toast)
{
    // Only restore the chosen field from the last known snapshot. No network or file deletion.
    internal void Show(FieldSelection choices)
    {
        var dialog=Dialog(owner,"管理手动修改",595,555);
        var entries=Stack();
        var hint=Hint("已锁定的项目不会被联网更新覆盖。选中要恢复的项目，保存后仅替换这些内容。");
        foreach(var (key,title,caption,photo) in choices.Items)
        {
            var content=Stack(Txt(title,16,"Text",true),Hint(caption==""?"暂无网络原值，保留当前设置。":caption));
            if(photo!="" && images.Picture(photo,200) is {} img)
                content.Children.Add(new SoftBorder{Width=79,Height=116,CornerRadius=new(Design.Action),Background=Fill(img)}.LeftAlign());
            var slot=new ContentControl{VerticalAlignment=VerticalAlignment.Center};
            void Draw()
            {
                var selected=choices.Selected(key);
                slot.Content=Btn(selected?"撤回":"选中",()=>{
                    choices.Toggle(key);
                    Draw();
                },"",selected?"selected":"");
                slot.IsEnabled=caption!="";
            }
            Draw();
            entries.Children.Add(Panel(Pair(content,slot.Pad(10,2,0,0)),Design.Card,16).Pad(0,4,0,4));
        }
        var apply=Btn("应用所选",()=>{
            if(choices.Count==0){hint.Text="请先选择一项。";return;}
            try{choices.Apply(writer);}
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
