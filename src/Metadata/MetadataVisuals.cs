using System.Windows;
using System.Windows.Controls;
using static AnimeDesk.Ui;

namespace AnimeDesk;

internal static class MetadataVisuals
{
    internal static SharpText Hint(string text) => Txt(text,13,"Muted",false,true).Pad(0,5,0,6);
    internal static SharpText Title(string text) => Txt(text,19,"Text",true).Pad(0,10,0,12);

    internal static WrapPanel Options(params UIElement[] buttons)
    {
        var p=new WrapPanel();
        foreach(var b in buttons)
        {
            if(b is FrameworkElement f) f.Margin=new Thickness(0,4,8,4);
            p.Children.Add(b);
        }
        return p;
    }

    internal static Window Dialog(Window owner,string title,double width=670,double height=570,bool compact=false)
    {
        var win=new Window
        {
            Owner=owner,Title=title,ShowInTaskbar=false,Background=B("Base"),Foreground=B("Text"),
            Width=width,Height=height,
            MinWidth=380,MinHeight=280,WindowStartupLocation=WindowStartupLocation.CenterOwner
        };
        if(compact){
            win.MinHeight=0;
            win.SizeToContent=SizeToContent.Height;
            win.ResizeMode=ResizeMode.NoResize;
        }
        DialogFrame.Apply(win);
        return win;
    }

    internal static string Caption(BangumiSnapshot row) => string.Join("  ·  ",new[]{
        row.Date,row.Platform,row.Score>0?$"{row.Score:0.0} 分":"",row.Rank>0?$"#{row.Rank}":""
    }.Where(x=>x!=""));
    internal static Border Poster(ProfileImages images,BangumiSnapshot item, double width)
    {
        var b = new SoftBorder
        {
            Width=width,Height=width*1.48,Background=B("Cover"),CornerRadius=new(Math.Clamp(width/7,Design.Standard,Design.Poster)),
            BorderThickness=new(1),BorderBrush=B("Stroke")
        };
        var image=images.Picture(item.CachedImage,Math.Max(160,(int)(width*2)));
        if(image!=null)b.Background=Fill(image);
        else b.Child=Txt(item.Name,14,"Muted",false,true).Pad(14,10,14,10);
        return b;
    }
}
