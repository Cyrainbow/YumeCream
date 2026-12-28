using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static AnimeDesk.Ui;
using static AnimeDesk.MetadataVisuals;

namespace AnimeDesk;

internal sealed class MatchDialog(Window owner,ProfileImages images,Action refresh,Action<string> toast,Action openNetwork)
{
    internal void Show(ManualMatch match)
    {
        if(match.Blocked is {} reason){match.Dispose();toast(reason);return;}
        var win=Dialog(owner,$"匹配资料    ·    第 {match.Number} 季",690,620);
        var input=Field(match.Input);input.MaxLength=128;
        if(match.BangumiId>0)input.ToolTip="现有 Bangumi 编号 #"+match.BangumiId;
        var message=Hint(match.Message);
        var results=Stack();
        var back=Stack();
        var shown=match.Candidates;
        ManualMatch.Candidate? preview=null;
        Button? shortcut=null;

        void Render()
        {
            if(!win.IsVisible)return;
            if(match.Completion is {} success){win.Close();refresh();toast(success);return;}
            message.Text=match.Message;
            if(shortcut!=null)shortcut.Visibility=match.Shortcut==null?Visibility.Collapsed:Visibility.Visible;
            if(shown!=match.Candidates){
                shown=match.Candidates;
                results.Children.Clear();
                foreach(var choice in shown)
                    results.Children.Add(Card(choice,()=>{match.View(choice);Render();}));
            }
            if(preview==match.Preview)return;
            preview=match.Preview;
            back.Children.Clear();
            results.Visibility=preview==null?Visibility.Visible:Visibility.Collapsed;
            if(preview is {} selected){
                var item=selected.Item;
                var yes=Btn("确认并获取资料",()=>_=Display(match.ConfirmAsync(selected)),"","primary");
                var row=Stack(Title(item.Name),Hint($"#{selected.Id}   ·   "+Caption(item)),
                    Hint($"将关联「{match.Name}」第 {match.Number} 季。保留个人状态、进度、评价与锁定字段。"),
                    Hint($"当前集数 {match.Total}    →    网络集数 {(item.Total>0?item.Total:"未知")}"),
                    Options(yes,Btn("返回候选",()=>{match.Back();Render();})),
                    Txt(item.Summary,14,"Text",false,true).Pad(0,14,0,0));
                back.Children.Add(Panel(row));
            }
        }

        async Task Display(Task operation)
        {
            Render();
            await operation;
            Render();
        }

        void Search()=>_=Display(match.SearchAsync());
        input.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;Search();}};
        var heading=Stack(
            Pair(input,Btn("联网搜索",Search,"\uE721","primary").Pad(10,0,0,0)),message.Pad(0,12,0,14));
        if(match.Shortcut is {} hint){
            shortcut=Btn("查看前作关联的续集 · "+hint.Name,()=>{
                if(match.ShortcutQuery() is not {} query){Render();return;}
                input.Text=query;
                Search();
            },"\uE71B","plain").LeftAlign().Pad(0,0,0,10);
            heading.Children.Add(shortcut);
        }
        input.TextChanged+=(_,_)=>{match.Edit(input.Text);Render();};
        var layout=new DockPanel{Margin=new(24,3,24,18)};
        DockPanel.SetDock(heading,Dock.Top);layout.Children.Add(heading);
        var foot=Options(Btn("取消并关闭",()=>win.Close()),Btn("网络设置",()=>{win.Close();openNetwork();},"","plain"));
        DockPanel.SetDock(foot,Dock.Bottom);layout.Children.Add(foot);
        layout.Children.Add(Scroll(Stack(results,back)));
        win.Content=layout;
        win.Closed+=(_,_)=>match.Dispose();
        win.Loaded+=(_,_)=>{input.Focus();input.SelectAll();};
        win.ShowDialog();
    }

    Button Card(ManualMatch.Candidate choice,Action view)
    {
        var item=choice.Item;
        var art=Poster(images,item,68).Pad(0,0,18,0);
        var info=Stack(Txt(item.Name,16,"Text",true,true),Hint(Caption(item)),
            Txt($"#{choice.Id}   "+choice.Note+(item.Original==item.Name?"":"   "+item.Original),13,"Muted"));
        var card=new DockPanel();
        DockPanel.SetDock(art,Dock.Left);card.Children.Add(art);card.Children.Add(info);
        var btn=Btn("",view,"","",item.Name);
        btn.Resources["ControlRadius"]=new CornerRadius(Design.Card);
        btn.Padding=new(10);
        btn.Content=card;btn.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        return btn.Pad(0,2,0,6);
    }
}
