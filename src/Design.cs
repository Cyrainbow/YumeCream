using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace AnimeDesk;

/// <summary>All measurements are device-independent units. Only icon glyphs use a symbol font.</summary>
public static class Design
{
#if EMBED_MISANS
    public static FontFamily Font {get;} = new(new Uri("pack://application:,,,/"),"./Fonts/#MiSans");
    internal static bool UsesMiSans => true;
    internal static string FontNotice => "本软件使用小米 MiSans 字体。";
    internal static bool IsUiFace(GlyphTypeface face) =>
        face.FontUri.AbsoluteUri.StartsWith("pack://application:,,,/Fonts/MiSans-",StringComparison.OrdinalIgnoreCase);
#else
    // WPF and TextRaster cache faces by URI. Select once per process, never
    // replace a file beneath a live GlyphTypeface.
    static readonly FontFamily? ImportedFont=LocalMiSans.Current.Load();
    public static FontFamily Font {get;} = ImportedFont??InstalledFont();
    internal static bool UsesLocalMiSans => ImportedFont!=null;
    internal static bool UsesMiSans => UsesLocalMiSans||Font.Source=="MiSans";
    internal static string FontNotice => UsesLocalMiSans ? "本软件使用你在本机导入的小米 MiSans 4.009 字体。" :
        UsesMiSans ? "本软件使用本机安装的小米 MiSans 字体。" :
        $"界面使用系统字体 {Font.Source}。";
    internal static bool IsUiFace(GlyphTypeface face) =>
        UsesLocalMiSans ? LocalMiSans.Current.IsFace(face) :
        face.FontUri.IsFile && face.FamilyNames.Values.Contains(Font.Source,StringComparer.OrdinalIgnoreCase);

    static FontFamily InstalledFont()
    {
        // Resolve by family name only. A partial installation may silently map
        // several requested weights to one face or substitute another family.
        static bool HasFace(FontFamily family,int weight)
        {
            try {
                var type=new Typeface(family,FontStyles.Normal,FontWeight.FromOpenTypeWeight(weight),FontStretches.Normal);
                return type.TryGetGlyphTypeface(out var face) && face.FontUri.IsFile &&
                    face.FamilyNames.Values.Contains(family.Source,StringComparer.OrdinalIgnoreCase) &&
                    face.Weight.ToOpenTypeWeight()==weight && face.StyleSimulations==StyleSimulations.None &&
                    "番剧播放".All(c=>face.CharacterToGlyphMap.TryGetValue(c,out var glyph) && glyph!=0);
            } catch(Exception ex) when(ex is System.IO.IOException or ArgumentException or
                InvalidOperationException or NotSupportedException or System.Runtime.InteropServices.COMException){
                return false;
            }
        }
        var mi=new FontFamily("MiSans");
        if(HasFace(mi,330) && HasFace(mi,450) && HasFace(mi,520))return mi;
        foreach(string name in new[]{"Microsoft YaHei UI","Microsoft YaHei","Microsoft JhengHei UI","Yu Gothic UI"}){
            var family=new FontFamily(name);
            if(HasFace(family,400) && HasFace(family,700))return family;
        }
        return new FontFamily("Segoe UI");
    }
#endif
    public static FontFamily Icons {get;} = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    // Xiaomi MiSans 4.009 uses nonstandard OS/2 weight values. Asking WPF for
    // Normal (400) selects Demibold, and Bold (700) synthesizes a heavier face.
    public static FontWeight Regular {get;} = UsesMiSans ? FontWeight.FromOpenTypeWeight(330) : FontWeights.Normal;
    public static FontWeight Emphasis {get;} = UsesMiSans ? FontWeight.FromOpenTypeWeight(450) : FontWeights.Bold;
    public static FontWeight Heading {get;} = UsesMiSans ? FontWeight.FromOpenTypeWeight(520) : FontWeights.Bold;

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
        root.SetValue(TextElement.FontFamilyProperty,Font);
        root.SetValue(TextElement.FontWeightProperty,Regular);
        root.UseLayoutRounding=true;
        root.SnapsToDevicePixels=true;
        TextOptions.SetTextFormattingMode(root,TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(root,TextRenderingMode.Grayscale);
        TextOptions.SetTextHintingMode(root,TextHintingMode.Fixed);
    }

    public static FontWeight Weight(double size,bool emphasized) =>
        !emphasized ? Regular : size>=27 ? Heading : Emphasis;

    public static double Leading(double size,bool paragraph) =>
        Math.Ceiling(size*(paragraph?1.62:size>=23?1.30:1.43));
}
