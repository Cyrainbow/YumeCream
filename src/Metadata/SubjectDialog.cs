using System.Windows;
using System.Windows.Controls;
using static AnimeDesk.Ui;
using static AnimeDesk.MetadataVisuals;

namespace AnimeDesk;

internal sealed class SubjectDialog(Window owner,LibraryState state,ProfileImages images,
    MetadataWriter writer,Action<Season> open)
{
    internal void Show(BangumiSnapshot data)
    {
        var local=state.Seasons.FirstOrDefault(s=>s.BangumiId==data.Id&&!s.IsReviewOwner);
        var win=Dialog(owner,"番剧资料",620,520);
        var message=Hint(state.Prefs.Offline?"完全离线 · 使用本地已保存资料。":"");
        var actions=new WrapPanel();
        if(local!=null)actions.Children.Add(Btn("查看本地档案",()=>{win.Close();open(local);},"","primary"));
        else actions.Children.Add(Btn("加入想看",()=>{
            Season? added;
            try{added=writer.AddWish(data);}
            catch(Exception){message.Text="暂时无法保存想看，请检查磁盘空间和权限。";message.Visibility=Visibility.Visible;return;}
            win.Close();
            if(added!=null)open(added);
        },"\uE710","primary"));
        var info=Stack(Title(data.Name));
        if(Caption(data) is { Length:>0 } subtitle)info.Children.Add(Hint(subtitle));
        if(!string.IsNullOrWhiteSpace(data.Original)&&data.Original!=data.Name)info.Children.Add(Txt(data.Original,14,"Muted",false,true).Pad(0,0,0,8));
        info.Children.Add(actions);
        if(message.Text=="")message.Visibility=Visibility.Collapsed;
        var panel=new DockPanel();
        var poster=Poster(images,data,114).Pad(0,0,22,0);
        DockPanel.SetDock(poster,Dock.Left);panel.Children.Add(poster);panel.Children.Add(info);
        win.Content=Scroll(Stack(panel,message,Txt(data.Summary,15,"Text",false,true).Pad(0,16,0,6),
            Hint((data.Id>0?$"Bangumi  #{data.Id}    ·    ":"")+"加入想看后可在资料页补全详情。")).Pad(24,3,24,22));
        DialogFrame.ShowFlyout(win);
    }
}
