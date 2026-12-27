using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using System.Windows.Automation;
using System.Windows.Shapes;

namespace AnimeDesk;
internal static class Ui
{
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string,SolidColorBrush> inks=new(StringComparer.Ordinal);
    public static SolidColorBrush Ink(string value) => inks.GetOrAdd(value,static key=>CreateInk(key));
    static SolidColorBrush CreateInk(string value)
    {
        var b=new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));b.Freeze();return b;
    }
    public static Brush B(string key) => key[0]=='#'?Ink(key):(Brush)Application.Current.Resources[key];
    public static bool Dark;
    public static void Palette(string mode)
    {
        Dark=mode=="深灰" || mode=="跟随系统" && Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1) is 0;
        var a=Application.Current.Resources;
        Design.PublishFonts();
        void Put(string name,string day,string night) => a[name]=Ink(Dark?night:day);
        Put("Text","#232326","#F3F3F4"); Put("Muted","#66666D","#AFAFB6");
        Put("Panel","#FFFFFF","#2B2B2E");Put("Stroke","#0B121216","#0EFFFFFF");
        Put("Base","#F6F6F7","#1C1C1E");Put("Hover","#1010141A","#16FFFFFF");
        Put("Press","#0910141A","#0BFFFFFF");
        Put("Focus","#78454B56","#99A7ACB6");
        Put("Selected","#17141922","#23FFFFFF");
        Put("FieldEdge","#14121821","#1EFFFFFF");
        Put("Subtle","#1C131A21","#26FFFFFF");
        Put("ScrollThumb","#4D20242E","#55EEF3FB");
        Put("Accent","#242427","#F2F2F3"); Put("Inverse","#FFFFFF","#1C1C1E");
        Put("Raised","#FCFCFD","#28282B");Put("Rail","#EAEAEC","#252527");
        Put("Track","#B4B4BB","#646469");Put("WindowEdge","#2612151A","#24FFFFFF");
        Put("Cover","#E6E6E9","#303033");Put("CoverInk","#777981","#ABABB3");
    }
    public static SharpText Txt(string text,double size=15,string color="Text",bool bold=false,bool wrap=false)
    {
        var b=new SharpText{Text=text,FontSize=size,Foreground=B(color),
            LineStackingStrategy=LineStackingStrategy.BlockLineHeight,LineHeight=Design.Leading(size,wrap),
            VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis,
            TextWrapping=wrap?TextWrapping.Wrap:TextWrapping.NoWrap};
        if(Application.Current!=null)b.SetResourceReference(SharpText.FontFamilyProperty,"UiFont");
        Design.ApplyWeight(b,size,bold);
        if(size>=23)TextOptions.SetTextFormattingMode(b,TextFormattingMode.Ideal);
        return b;
    }
    public static TextBlock Glyph(string code,double size=18,string color="Text")
    {
        return new TextBlock {Text=code,FontFamily=Design.Icons,FontSize=size,Foreground=B(color),
            FontWeight=FontWeights.Normal,VerticalAlignment=VerticalAlignment.Center,TextAlignment=TextAlignment.Center};
    }
    public static StackPanel Stack(params UIElement[] children)
    {
        var p=new StackPanel();foreach(var c in children)p.Children.Add(c);return p;
    }
    public static StackPanel Row(params UIElement[] children){var p=Stack(children);p.Orientation=Orientation.Horizontal;p.VerticalAlignment=VerticalAlignment.Center;return p;}
    public static DockPanel Pair(UIElement left,UIElement right)
    {
        var p=new DockPanel{LastChildFill=true};DockPanel.SetDock(right,Dock.Right);p.Children.Add(right);p.Children.Add(left);return p;
    }
    public static Button Btn(string label,Action click,string icon="",string look="",string? tip=null)
    {
        string col=look=="primary"?"Inverse":look is "white"?"#141519":look is "ghost" or "glass" or "selectedGlass"?"#FFFFFF":"Text";
        var content=Row();
        if(icon!="")content.Children.Add(Glyph(icon,17,col));
        if(!string.IsNullOrEmpty(label))content.Children.Add(Txt(label,14,col,look is "primary" or "white" or "selected" or "selectedGlass").Pad(icon!=""?9:0,0,0,0));
        var b=new Button{Style=(Style)Application.Current.FindResource("ActionButton"),Content=content,ToolTip=tip,MinHeight=36,MinWidth=36,Foreground=B(col)};
        if(look is "glass" or "ghost" or "selectedGlass"){
            b.Resources["Hover"]=Ink("#18FFFFFF");b.Resources["Press"]=Ink("#0CFFFFFF");
        }
        if(look=="white" || (look=="primary"&&Dark)){
            b.Resources["Hover"]=Ink("#120B1220");b.Resources["Press"]=Ink("#0A0B1220");
        }else if(look=="primary"){
            b.Resources["Hover"]=Ink("#1CFFFFFF");b.Resources["Press"]=Ink("#0CFFFFFF");
        }
        switch(look){
            case "plain":case "ghost":b.Background=b.BorderBrush=Brushes.Transparent;break;
            case "selected":
                b.Background=B("Selected");b.BorderBrush=Brushes.Transparent;
                b.Resources["Hover"]=Ink(Dark?"#0BFFFFFF":"#070B1220");break;
            case "selectedGlass":b.Background=Ink("#33FFFFFF");b.BorderBrush=Brushes.Transparent;break;
            case "primary":b.Background=B("Accent");b.BorderBrush=Brushes.Transparent;break;
            case "white":b.Background=Ink("#F5FFFFFF");b.BorderBrush=Brushes.Transparent;break;
            case "glass":b.Background=Ink("#713F4955");b.BorderBrush=Ink("#54FFFFFF");break;
        }
        if(label=="")b.Padding=new(9);
        b.Click+=(_,_)=>click();
        AutomationProperties.SetName(b,tip??label);
        return b;
    }
    internal static CheckBox SwitchControl(string title,bool value,Action<bool>? changed=null)
    {
        var cb=new CheckBox{Style=(Style)Application.Current.FindResource("Switch"),Content=Txt(title,14,"Text",false,true),Foreground=B("Text"),VerticalContentAlignment=VerticalAlignment.Center,
            Margin=new(2,8,0,8),Cursor=Cursors.Hand,IsChecked=value};
        cb.Click+=(_,_)=>
        {
            var on=cb.IsChecked==true;
            if(SystemParameters.ClientAreaAnimation&&cb.Template.FindName("Thumb",cb) is FrameworkElement knob){
                var slide=new TranslateTransform();
                knob.RenderTransform=slide;
                slide.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(on?-16:16,0,TimeSpan.FromMilliseconds(130)){
                    DecelerationRatio=.8,FillBehavior=FillBehavior.Stop});
            }
            changed?.Invoke(on);
        };
        return cb;
    }
    public static TextBox Field(string value="",double width=0)
    {
        var b=new TextBox{Style=(Style)Application.Current.FindResource("Field"),Text=value,VerticalContentAlignment=VerticalAlignment.Center,MinHeight=38};
        if(width>0)b.Width=width;return b;
    }
    public static T Pad<T>(this T e,double l,double t,double r,double b) where T:FrameworkElement {e.Margin=new Thickness(l,t,r,b);return e;}
    public static T LeftAlign<T>(this T e) where T: FrameworkElement{e.HorizontalAlignment=HorizontalAlignment.Left;return e;}
    public static Border Panel(UIElement child,double radius=Design.Card,double padding=16,string bg="Panel")
        =>new SoftBorder{Child=child,CornerRadius=new(radius),Padding=new(padding),Background=B(bg),BorderBrush=B("Stroke"),BorderThickness=new(1)};
    public static ScrollViewer Scroll(UIElement e)=>new(){Content=e,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,PanningMode=PanningMode.VerticalOnly};
    public static void Fade(UIElement el,double to,int ms=145)=>Design.Fade(el,to,ms);
    public static string Time(double s) => s>=3600?TimeSpan.FromSeconds(s).ToString(@"h\:mm\:ss"):TimeSpan.FromSeconds(Math.Max(0,s)).ToString(@"mm\:ss");
    public static string Local(string path) => System.IO.Path.Combine(App.Root,path);
    static readonly Dictionary<string,(long Size,long Stamp,WeakReference<BitmapImage> Image)> bitmaps = new();
    public static BitmapImage? Picture(string? path,int width=480)
    {
        if(string.IsNullOrWhiteSpace(path))return null;
        var k=path+":"+width;
        try
        {
            var real=System.IO.Path.GetFullPath(Local(path));
            if(!real.StartsWith(App.Root+System.IO.Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))return null;
            var file=new FileInfo(real);
            if(!file.Exists){bitmaps.Remove(k);return null;}
            var stamp=file.LastWriteTimeUtc.Ticks;
            if(bitmaps.TryGetValue(k,out var entry)&&entry.Size==file.Length&&entry.Stamp==stamp
                &&entry.Image.TryGetTarget(out var pic))return pic;
            var img=new BitmapImage();
            img.BeginInit();img.CacheOption=BitmapCacheOption.OnLoad;img.DecodePixelWidth=width;
            using var stream=new FileStream(real,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            img.StreamSource=stream;img.EndInit();
            img.Freeze();
            if(bitmaps.Count>=320){
                foreach(var key in bitmaps.Keys.Where(n=>!bitmaps[n].Image.TryGetTarget(out _)).ToArray())bitmaps.Remove(key);
                if(bitmaps.Count>=320)bitmaps.Remove(bitmaps.Keys.First());
            }
            bitmaps[k]=(file.Length,stamp,new(img));return img;
        }catch{return null;}
    }
    public static ImageBrush Fill(ImageSource src)=>new(src){Stretch=Stretch.UniformToFill,AlignmentY=AlignmentY.Center};
    public static string[] Split(string value)=>value.Split([',','，','、',';','；','\n'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Distinct().ToArray();
}
