using AnimeDesk;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Xml.Linq;

internal static class MetadataUi
{
    static IEnumerable<T> Elements<T>(DependencyObject node) where T:DependencyObject
    {
        if (node is T item) yield return item;
        foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            foreach(var element in Elements<T>(child)) yield return element;
    }
    public static void Test(string root, Season season)
    {
        App.Root=root;
        var wpf = new Application();
        var doc=XDocument.Load(Path.Combine(AppContext.BaseDirectory,"ShellStyles.xaml")).Root!;
        XNamespace ui="http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var dict=new XElement(ui+"ResourceDictionary",
            new XAttribute(XNamespace.Xmlns+"x","http://schemas.microsoft.com/winfx/2006/xaml"),
            doc.Element(ui+"Application.Resources")!.Elements());
        XNamespace local="clr-namespace:AnimeDesk";
        XNamespace testTypes="clr-namespace:AnimeDesk;assembly="+typeof(SoftBorder).Assembly.GetName().Name;
        dict.SetAttributeValue(XNamespace.Xmlns+"local",testTypes.NamespaceName);
        foreach(var tag in dict.Descendants().Where(t=>t.Name.Namespace==local).ToList())
            tag.Name=testTypes+tag.Name.LocalName;
        wpf.Resources=(ResourceDictionary)XamlReader.Parse(dict.ToString());
        var extra=new Season{Name="隐藏的花絮",NeedsMatch=true,Episodes=[new(){Kind="附加"}]};
        var state = new LibraryState{ Seasons=[season,extra] };
        var w=new Window();
        using var hub=new MetadataHub(w,state,root,()=>{},()=>{},_=>{},_=>{});
        hub.OnStartupAsync().GetAwaiter().GetResult();
        static void Draw(FrameworkElement x)
        {
            x.Measure(new Size(760,900));
            x.Arrange(new Rect(0,0,760,900));
            x.UpdateLayout();
        }
        static void Click(FrameworkElement root,string name)
        {
            var selected=Elements<Button>(root).First(x=>AutomationProperties.GetName(x)==name);
            selected.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Draw(root);
        }
        foreach(string skin in new[]{"深灰","浅灰"})
        {
            Ui.Palette(skin);
            var settings=hub.NetworkSettings();
            Draw(settings);
            if(Elements<Button>(settings).Any(x=>AutomationProperties.GetName(x)=="手动匹配"))
                throw new InvalidOperationException("bonus-only record offered for batch matching");
            Click(settings,"自定义代理");
            Click(settings,"完全离线");
            if(!state.Prefs.Offline) throw new InvalidOperationException();
            var view=hub.Discovery();
            Draw(view);
            if(Elements<Button>(view).Any(b=>AutomationProperties.GetName(b) is "联网搜索" or "联网刷新" && b.IsEnabled))
                throw new InvalidOperationException("network actions enabled while offline");
            foreach(var name in new[]{"分类","冬","春","秋","排行榜","当季新番","放送日历","周一","全部放送","仅看在看","周日","高评分","分类"})
                Click(view,name);
            foreach(var t in new[]{"角色与声优","关联作品","资料"})
                Draw(hub.Info(season,t));
            var links=new Season{Metadata=new(){Related=[new(1,"BONUS CD","原声",false),new(2,"独立动画","续集",true)]}};
            var related=hub.Info(links,"关联作品");
            Draw(related);
            var titles=Elements<SharpText>(related).Select(t=>t.Text).ToList();
            if(titles.Contains("BONUS CD") || !titles.Contains("独立动画") || links.Metadata.Related.Count!=2)
                throw new InvalidOperationException("related animation filtering or cache retention");
            var unavailable=new Season{Metadata=new(){Chapters=[new(1,1,"第一章","","")]},
                Episodes=[new(){Number=1,Files=[new(){Path=@"D:\动画\01.mkv",Problem="缺失"},
                    new(){Path=@"D:\动画\menu\[menu][01].mkv"}]}]};
            var info=hub.Info(unavailable);
            Draw(info);
            if(!Elements<SharpText>(info).Any(t=>t.Text.Contains("本地可用 0 集")))
                throw new InvalidOperationException("a disc menu cannot replace a missing main episode");
            Click(settings,"跟随系统");
            if(state.Prefs.Offline)throw new InvalidOperationException();
        }
        w.Close();
    }
}
