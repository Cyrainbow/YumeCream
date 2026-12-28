using System.Windows;
using System.Windows.Media;

namespace AnimeDesk;

// Font identity is shared by the WPF controls and the sampler. Selection is
// local to the UI dispatcher in each process. No renderer/cache callbacks.
internal static class UiTypeface
{
    internal const double PageTitle=26;
    internal static readonly DependencyProperty ZoomFactorProperty=DependencyProperty.RegisterAttached(
        "ZoomFactor",typeof(double),typeof(UiTypeface),new FrameworkPropertyMetadata(1d,
            FrameworkPropertyMetadataOptions.Inherits|FrameworkPropertyMetadataOptions.AffectsRender));
    internal static double GetZoom(DependencyObject obj)=>(double)obj.GetValue(ZoomFactorProperty);

    static readonly FontFamily bundled=new(new Uri("pack://application:,,,/"),"./Fonts/#Source Han Sans CN");
#if SILENT_MINI
    // Cold start and older hosts use only the embedded face. No filesystem probe.
    static FontFamily? imported;
    internal static void SelectOverlayFont(bool requested)
        =>imported=requested?LocalMiSans.Current.ReadVerified():null;
#else
    static FontFamily? imported=LocalMiSans.Current.Load();
    internal static bool Reload()
    {
        var next=LocalMiSans.Current.Load();
        if((next!=null)==UsesMiSans)return false;
        imported=next;
        return true;
    }
#endif
    internal static FontFamily Font=>imported??bundled;
    internal static bool UsesMiSans=>imported!=null;
    internal static FontWeight Regular=>UsesMiSans?FontWeight.FromOpenTypeWeight(330):FontWeights.Normal;

    internal static FontWeight Emphasis=>UsesMiSans?FontWeight.FromOpenTypeWeight(450):FontWeights.Medium;
    internal static FontWeight Heading=>UsesMiSans?FontWeight.FromOpenTypeWeight(520):FontWeights.Bold;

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
}
