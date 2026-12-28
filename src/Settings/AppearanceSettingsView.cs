using System.Windows;
using System.Windows.Controls;
using static AnimeDesk.Ui;

namespace AnimeDesk;

internal static class AppearanceSettingsView
{
    internal static void Build(SettingsForm f,Settings pref,HomeRowSettings rows,FrameworkElement zoom,
        CheckBox collapse,string title,Action selectTitle,Action selectImage,Action reset,Action refresh)
    {
        f.Heading("窗口外观");
        f.Selector("明暗主题",["跟随系统","深灰","浅灰"],pref.Theme,v=>pref.Theme=v,v=>{Palette(v);refresh();});
        f.Add(Line("界面缩放",zoom));
        f.Help("按住 Ctrl 滚动鼠标滚轮调整大小，按 Ctrl + 0 还原。");
        f.Add(collapse);
        f.Heading("首页焦点");
        f.Selector("展示来源",["最近观看","正在观看","我的收藏","指定作品","指定图片","关闭"],pref.Hero,v=>pref.Hero=v,_=>refresh());
        if(pref.Hero=="指定作品")f.ActionButton(title,selectTitle);
        if(pref.Hero=="指定图片")f.ActionButton("选择本地图片",selectImage);
        f.Heading("首页栏目");
        foreach(var k in rows.Options){
            int i=pref.HomeRows.IndexOf(k);
            void Move(int delta){rows.Move(k,delta);}
            var buttons=Row();
            if(i>=0){
                var up=Btn("",()=>Move(-1),"\uE74A","plain","上移");
                var down=Btn("",()=>Move(1),"\uE74B","plain","下移");
                up.IsEnabled=i>0;down.IsEnabled=i+1<pref.HomeRows.Count;
                buttons=Row(up,down);
            }
            f.Add(Pair(Check(k,i>=0,v=>{rows.Toggle(k,v);}),buttons));
        }
        f.ActionButton("恢复默认外观",reset);
    }
}
