using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace AnimeDesk;

/// <summary>All measurements are device-independent units. Only icon glyphs use a symbol font.</summary>
public static class Design
{
    // Keep private font files out of the application resources. Every package
    // has the same offline baseline, independent of the Windows font catalog.
    static readonly FontFamily bundled=new(new Uri("pack://application:,,,/"),"./Fonts/#Source Han Sans CN");
    static FontFamily? imported=LocalMiSans.Current.Load();
    public static FontFamily Font => imported??bundled;
    internal static bool UsesLocalMiSans => imported!=null;
    internal static bool UsesMiSans => UsesLocalMiSans;
    internal static bool UsesSourceHanSans => imported==null;
    internal static string FontNotice => UsesMiSans ? "界面使用小米 MiSans 4.009 字体。" :
        "界面使用内置思源黑体（Source Han Sans CN）。";

    internal static bool IsUiFace(GlyphTypeface face)
    {
        if(UsesMiSans)return LocalMiSans.Current.IsFace(face);
        if(face.StyleSimulations!=StyleSimulations.None || face.FontUri.Scheme!="pack")return false;
        string path=face.FontUri.AbsolutePath;
        return face.Weight.ToOpenTypeWeight() switch{
            400=>path.Equals("/Fonts/SourceHanSansCN-Regular.otf",StringComparison.OrdinalIgnoreCase),
            500=>path.Equals("/Fonts/SourceHanSansCN-Medium.otf",StringComparison.OrdinalIgnoreCase),
            700=>path.Equals("/Fonts/SourceHanSansCN-Bold.otf",StringComparison.OrdinalIgnoreCase),
            _=>false
        };
    }
    public static FontFamily Icons {get;} = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    public static FontWeight Regular => UsesMiSans ? FontWeight.FromOpenTypeWeight(330) : FontWeights.Normal;
    public static FontWeight Emphasis => UsesMiSans ? FontWeight.FromOpenTypeWeight(450) : FontWeights.Medium;
    public static FontWeight Heading => UsesMiSans ? FontWeight.FromOpenTypeWeight(520) : FontWeights.Bold;

    // Update dynamic resources on the UI thread. Do not reconstruct a page,
    // interrupt playback, or lose focus and unsaved edits in an open form.
    internal static void PublishFonts()
    {
        if(Application.Current?.Resources is not {} resources)return;
        if(ReferenceEquals(resources["UiFont"],Font) && resources.Contains("UiHeading"))return;
        resources["UiFont"]=Font;
        resources["UiRegular"]=Regular;
        resources["UiEmphasis"]=Emphasis;
        resources["UiHeading"]=Heading;
    }
    internal static bool ReloadFont()
    {
        Application.Current?.Dispatcher.VerifyAccess();
        var next=LocalMiSans.Current.Load();
        if((next!=null)!=UsesMiSans){
            imported=next;
            TextRaster.Clear();
            PublishFonts();
        }
        return UsesMiSans;
    }
    internal static void ApplyWeight(FrameworkElement label,double size,bool emphasized)
    {
        if(Application.Current==null)label.SetValue(TextElement.FontWeightProperty,Weight(size,emphasized));
        else label.SetResourceReference(TextElement.FontWeightProperty,
            !emphasized?"UiRegular":size>=PageTitle?"UiHeading":"UiEmphasis");
    }

    public const double Small = 8, Standard = 10, Field = 11, Action = 12,
        Tile = 13, Group = 14, Poster = 15, Card = 16, Rail = 20,
        Sheet = 18, Dialog = 22, Window = 26;
    public const double PageTitle = 26, SectionTitle = 19;

    // Scale the client surface, never the window bounds or the video surface.
    // The inherited factor also invalidates existing text when only zoom changes.
    static double zoom=1;
    public static event Action? ZoomChanged;
    public static double Zoom {
        get=>zoom;
        set {
            var next=double.IsFinite(value)?Math.Clamp(value,.8,1.5):1;
            if(zoom==next)return;
            zoom=next;
            ZoomChanged?.Invoke();
        }
    }
    public static readonly DependencyProperty ZoomFactorProperty=DependencyProperty.RegisterAttached(
        "ZoomFactor",typeof(double),typeof(Design),new FrameworkPropertyMetadata(1d,
            FrameworkPropertyMetadataOptions.Inherits|FrameworkPropertyMetadataOptions.AffectsRender));
    public static double GetZoom(DependencyObject obj)=>(double)obj.GetValue(ZoomFactorProperty);
    public static void ApplyZoom(FrameworkElement root,double? zoom=null)
    {
        double factor=zoom??Zoom;
        root.SetValue(ZoomFactorProperty,factor);
        Transform transform=factor==1?Transform.Identity:new ScaleTransform(factor,factor);
        if(!transform.IsFrozen)transform.Freeze();
        root.LayoutTransform=transform;
    }
    // Standalone tooltips and tray menus have their own presentation source.
    public static readonly DependencyProperty ScalePopupProperty=DependencyProperty.RegisterAttached(
        "ScalePopup",typeof(bool),typeof(Design),new PropertyMetadata(false,(d,e)=>{
            if(d is not FrameworkElement root)return;
            if((bool)e.NewValue){ApplyZoom(root);root.Loaded+=PopupLoaded;}
            else root.Loaded-=PopupLoaded;
        }));
    public static bool GetScalePopup(DependencyObject obj)=>(bool)obj.GetValue(ScalePopupProperty);
    public static void SetScalePopup(DependencyObject obj,bool value)=>obj.SetValue(ScalePopupProperty,value);
    static void PopupLoaded(object sender,RoutedEventArgs args)
    {
        if(sender is FrameworkElement root && GetZoom(root)!=Zoom)ApplyZoom(root);
    }

    static Duration Timing(int ms) => new(TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation?ms:0));
    // A single interruptible transition for buttons, menus and player controls.
    public static readonly DependencyProperty TintProperty=DependencyProperty.RegisterAttached(
        "Tint",typeof(double),typeof(Design),new PropertyMetadata(0d,OnTint));
    public static double GetTint(UIElement element)=>(double)element.GetValue(TintProperty);
    public static void SetTint(UIElement element,double value)=>element.SetValue(TintProperty,value);
    static void OnTint(DependencyObject sender,DependencyPropertyChangedEventArgs args)
    {
        if(sender is not FrameworkElement layer)return;
        bool pressed=layer.Name is "Pressed" or "Press";
        double target=(double)args.NewValue;
        Fade(layer,target,pressed?(target>0?65:115):(target>0?105:145));
    }
    public static void Fade(UIElement element,double target,int ms)
    {
        double from=element.Opacity;
        element.BeginAnimation(UIElement.OpacityProperty,null);
        // Template triggers reapply the initial Opacity setter. Keep the
        // selected endpoint local after the transient animation clock stops.
        element.Opacity=target;
        if(!SystemParameters.ClientAreaAnimation||Math.Abs(target-from)<.001)return;
        element.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(from,target,Timing(ms)){
            DecelerationRatio=.8,FillBehavior=FillBehavior.Stop
        });
    }

    // Keep text and controls at their final pixel positions. A rapid change
    // reuses the running fade on the host instead of dimming the page again.
    public static void RevealContent(UIElement view,bool section=false)
    {
        if(!SystemParameters.ClientAreaAnimation||view.Opacity<1)return;
        // WPF starts an animation on its next timing tick. Set the first
        // value synchronously so even the first layout never flashes at 100%.
        double from=section ? .90 : .82;
        view.Opacity=from;
        var fade=new DoubleAnimation(from,1,Timing(section?150:180)){
            AccelerationRatio=.16,DecelerationRatio=.76
        };
        fade.Completed+=(_,_)=>{
            view.Opacity=1;
            view.BeginAnimation(UIElement.OpacityProperty,null);
        };
        view.BeginAnimation(UIElement.OpacityProperty,fade);
    }

    // Animate the existing composition layer, never the HWND or its saved bounds.
    // The target values are already final, so an interrupted entrance cannot
    // leave the surface hidden or delay input, playback or background work.
    public static void RevealWindow(FrameworkElement view,int ms,double from,double offset)
    {
        if(!SystemParameters.ClientAreaAnimation)return;
        DoubleAnimation Ease(double start,double end)=>new(start,end,Timing(ms)){
            DecelerationRatio=.88,FillBehavior=FillBehavior.Stop
        };
        view.BeginAnimation(UIElement.OpacityProperty,Ease(from,1));
        if(offset==0)return;
        var shift=new TranslateTransform();
        view.RenderTransform=shift;
        shift.BeginAnimation(TranslateTransform.YProperty,Ease(offset,0));
    }

    internal static ImageSource? ApplicationMark {get;set;}
    public static void Apply(FrameworkElement root)
    {
        if(root is Window window && ApplicationMark!=null)window.Icon=ApplicationMark;
        PublishFonts();
        if(Application.Current==null)root.SetValue(TextElement.FontFamilyProperty,Font);
        else root.SetResourceReference(TextElement.FontFamilyProperty,"UiFont");
        ApplyWeight(root,0,false);
        root.UseLayoutRounding=true;
        root.SnapsToDevicePixels=true;
        TextOptions.SetTextFormattingMode(root,TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(root,TextRenderingMode.Grayscale);
        TextOptions.SetTextHintingMode(root,TextHintingMode.Fixed);
    }

    public static FontWeight Weight(double size,bool emphasized) =>
        !emphasized ? Regular : size>=PageTitle ? Heading : Emphasis;

    public static double Leading(double size,bool paragraph) =>
        Math.Ceiling(size*(paragraph?1.62:size>=23?1.30:1.43));
}
