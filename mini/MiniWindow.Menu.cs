using AnimeDesk;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Animation;

namespace YumeCream.Mini;

internal sealed partial class MiniWindow
{
    int activePage;
    Action<int>? turnPage;
    void CloseMenu()
    {
        turnPage=null;
        ui.Panel.Visibility=Visibility.Collapsed;
    }
    void Menu(string page="")
    {
        if(!IsVisible||tucked)return;
        ShowControls(false,true);
        ui.LabelBox.Visibility=Visibility.Collapsed;
        var rows=new List<Button>();
        void Row(string label,Action run,string detail="",bool selected=false)
        {
            var grid=new DockPanel();
            if(selected||detail!=""){
                var right=new SharpText{Text=selected?"✓":detail,Opacity=.72,Margin=new(8,0,0,0)};
                DockPanel.SetDock(right,Dock.Right);grid.Children.Add(right);
            }
            grid.Children.Add(new SharpText{Text=label,TextTrimming=TextTrimming.CharacterEllipsis});
            var button=new Button{Content=grid,Style=(Style)ui.FindResource("Action"),
                HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new(9,0,9,0),Height=29};
            button.Click+=(_,_)=>{CloseMenu();run();};
            rows.Add(button);
        }
        void Save()=>act("settings",0);
        if(page!="")Row("‹   "+page,()=>Menu());
        switch(page){
            case "字幕":
                Row("字幕大小",()=>Menu("字幕大小"),$"{settings.SubtitleScale*100:0}%  ›");
                Row("关闭字幕",()=>act("subtitle",-1),selected:view.SubtitleId=="no");
                foreach(var (id,name) in view.Tracks){
                    if(int.TryParse(id,out var sid))Row(name,()=>act("subtitle",sid),selected:id==view.SubtitleId);
                }
                break;
            case "字幕大小":
                foreach(var n in new[]{75,90,100,115,130,150,175,200}){
                    Row(n+"%",()=>{settings.SubtitleScale=n/100d;FitSubtitles(true);Save();},
                        selected:Math.Abs(settings.SubtitleScale*100-n)<.1);
                }
                break;
            case "播放速度":
                foreach(var speed in new[]{.5,.75,1,1.25,1.5,1.75,2,2.5,3})
                    Row(speed+"×",()=>act("speed",speed),selected:Math.Abs(view.Speed-speed)<.001);
                break;
            case "不透明度":
                foreach(var amount in new[]{100,90,80,70,60,50,40,30,20}){
                    Row(amount+"%",()=>{settings.Opacity=amount/100d;WindowEffects();Save();},
                        selected:Math.Abs(settings.Opacity*100-amount)<.1);
                }
                break;
            case "屏幕边缘":
                Row("自动吸附",()=>{settings.Snap=!settings.Snap;Save();},selected:settings.Snap);
                foreach(var (mode,text) in new[]{("off","不隐藏"),("strip","隐藏并保留提示条"),("full","完全隐藏")})
                    Row(text,()=>{settings.Edge=mode;Save();},selected:settings.Edge==mode);
                Row("隐藏时暂停",()=>{settings.PauseEdge=!settings.PauseEdge;Save();},selected:settings.PauseEdge);
                break;
            default:
                Row("字幕",()=>Menu("字幕"),view.SubtitleId=="no"?"关闭  ›":"›");
                Row("播放速度",()=>Menu("播放速度"),view.Speed+"×  ›");
                Row("不透明度",()=>Menu("不透明度"),$"{settings.Opacity*100:0}%  ›");
                Row(prior.IsEmpty?"快速缩小":"还原大小",Shrink);
                Row(settings.Pass?"关闭鼠标穿透":"鼠标穿透",()=>SetPass(!settings.Pass),settings.PassKey);
                Row("屏幕边缘",()=>Menu("屏幕边缘"),"›");
                break;
        }
        // The menu stays inside the overlay so it always vanishes with the video.
        // Reserve a full row for page controls when the current window is very small.
        var available=Math.Max(3,(int)((ui.ActualHeight-26)/29));
        var pageSize=rows.Count<=available?available:available-1;
        int count=(rows.Count+pageSize-1)/pageSize;
        void ShowPage(int index)
        {
            activePage=Math.Clamp(index,0,count-1);
            ui.Entries.Children.Clear();
            foreach(var b in rows.Skip(activePage*pageSize).Take(pageSize))ui.Entries.Children.Add(b);
            if(count<=1)return;
            var footer=new UniformGrid{Rows=1,Columns=3,Height=29};
            Button Jump(string label,int target)
            {
                var b=new Button{Content=new SharpText{Text=label,FontSize=15},Style=(Style)ui.FindResource("Action"),
                    IsEnabled=target>=0&&target<count};
                b.Click+=(_,_)=>ShowPage(target);
                return b;
            }
            footer.Children.Add(Jump("‹",activePage-1));
            footer.Children.Add(new SharpText{Text=$"{activePage+1} / {count}",HorizontalAlignment=HorizontalAlignment.Center,
                VerticalAlignment=VerticalAlignment.Center,Opacity=.7});
            footer.Children.Add(Jump("›",activePage+1));
            ui.Entries.Children.Add(footer);
        }
        turnPage=ShowPage;
        ShowPage(0);
        ui.Panel.Visibility=Visibility.Visible;
        if(SystemParameters.ClientAreaAnimation)
            ui.Panel.BeginAnimation(OpacityProperty,new DoubleAnimation(.3,1,TimeSpan.FromMilliseconds(115)));
    }
}
