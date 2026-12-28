using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace AnimeDesk;

/// <summary>
/// Keep WPF shaping, culture, wrapping, trimming, automation and measurement intact.
/// Only the final ink of a non-editable label is replaced. The native text remains
/// available whenever a script, brush or layout cannot be drawn by the sampler.
/// </summary>
public sealed class SharpText : Decorator
{
    readonly TextBlock layout = new();
    const FrameworkPropertyMetadataOptions Paint = FrameworkPropertyMetadataOptions.AffectsRender;
    const FrameworkPropertyMetadataOptions Inherit = FrameworkPropertyMetadataOptions.Inherits | Paint;
    public static readonly DependencyProperty FontFamilyProperty=TextElement.FontFamilyProperty.AddOwner(typeof(SharpText),
        new FrameworkPropertyMetadata(UiTypeface.Font,Inherit|FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty FontWeightProperty=TextElement.FontWeightProperty.AddOwner(typeof(SharpText),
        new FrameworkPropertyMetadata(UiTypeface.Regular,Inherit|FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty FontSizeProperty=TextElement.FontSizeProperty.AddOwner(typeof(SharpText),
        new FrameworkPropertyMetadata(14d,Inherit|FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty ForegroundProperty=TextElement.ForegroundProperty.AddOwner(typeof(SharpText),
        new FrameworkPropertyMetadata(Brushes.Black,Inherit));
    public FontFamily FontFamily { get=>(FontFamily)GetValue(FontFamilyProperty);set=>SetValue(FontFamilyProperty,value); }
    public FontWeight FontWeight { get=>(FontWeight)GetValue(FontWeightProperty);set=>SetValue(FontWeightProperty,value); }
    public double FontSize { get=>(double)GetValue(FontSizeProperty);set=>SetValue(FontSizeProperty,value); }
    public Brush Foreground { get=>(Brush)GetValue(ForegroundProperty);set=>SetValue(ForegroundProperty,value); }

    static DependencyProperty Mirror(DependencyProperty source) =>
        DependencyProperty.Register(source.Name,source.PropertyType,typeof(SharpText),
            new FrameworkPropertyMetadata(source.GetMetadata(typeof(TextBlock)).DefaultValue,
                Paint|FrameworkPropertyMetadataOptions.AffectsMeasure,
                (obj,change)=>((SharpText)obj).layout.SetValue(source,change.NewValue)));
    public static readonly DependencyProperty TextProperty=Mirror(TextBlock.TextProperty);
    public static readonly DependencyProperty TextAlignmentProperty=Mirror(TextBlock.TextAlignmentProperty);
    public static readonly DependencyProperty TextWrappingProperty=Mirror(TextBlock.TextWrappingProperty);
    public static readonly DependencyProperty TextTrimmingProperty=Mirror(TextBlock.TextTrimmingProperty);
    public static readonly DependencyProperty LineStackingStrategyProperty=Mirror(TextBlock.LineStackingStrategyProperty);
    public static readonly DependencyProperty LineHeightProperty=Mirror(TextBlock.LineHeightProperty);
    public string Text {get=>(string)GetValue(TextProperty)??"";set=>SetValue(TextProperty,value);}
    public TextAlignment TextAlignment {get=>(TextAlignment)GetValue(TextAlignmentProperty);set=>SetValue(TextAlignmentProperty,value);}
    public TextWrapping TextWrapping {get=>(TextWrapping)GetValue(TextWrappingProperty);set=>SetValue(TextWrappingProperty,value);}
    public TextTrimming TextTrimming {get=>(TextTrimming)GetValue(TextTrimmingProperty);set=>SetValue(TextTrimmingProperty,value);}
    public LineStackingStrategy LineStackingStrategy {get=>(LineStackingStrategy)GetValue(LineStackingStrategyProperty);set=>SetValue(LineStackingStrategyProperty,value);}
    public double LineHeight {get=>(double)GetValue(LineHeightProperty);set=>SetValue(LineHeightProperty,value);}

    public SharpText()
    {
        // A template can supply a font equal to this owner's default. In that case
        // WPF does not propagate a change into a TextBlock with a different default.
        layout.FontFamily=FontFamily;
        layout.FontWeight=FontWeight;
        layout.FontSize=FontSize;
        layout.Foreground=Foreground;
        Child=layout;
        UseLayoutRounding=true;
        SnapsToDevicePixels=true;
        RenderOptions.SetBitmapScalingMode(this,BitmapScalingMode.NearestNeighbor);
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if(layout!=null && (e.Property==FontFamilyProperty || e.Property==FontWeightProperty ||
           e.Property==FontSizeProperty || e.Property==ForegroundProperty))
            layout.SetValue(e.Property,e.NewValue);
    }

    internal int RenderedSamples {get;private set;}
    internal double RenderedScale {get;private set;}
    protected override void OnDpiChanged(DpiScale oldDpi,DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi,newDpi);
        layout.InvalidateMeasure();
        InvalidateMeasure();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        RenderedSamples=0;
        var dpi=VisualTreeHelper.GetDpi(this);
        RenderedScale=dpi.DpiScaleX*UiTypeface.GetZoom(this);
        int n=FontSize>=UiTypeface.PageTitle ? 4 : 2;
        if(Text.Length>0 && dpi.DpiScaleX==dpi.DpiScaleY && FlowDirection==FlowDirection.LeftToRight &&
           VisualTreeHelper.GetDrawing(layout) is {} drawing &&
           TextRaster.TryRender(drawing,RenderedScale,n,out var ink)){
            var clip=VisualTreeHelper.GetClip(layout);
            if(clip!=null)dc.PushClip(clip);
            dc.DrawDrawing(ink);
            if(clip!=null)dc.Pop();
            layout.Opacity=0;
            RenderedSamples=n;
        }else layout.Opacity=1;
    }
}
