using System.Windows;
using System.Windows.Media;

namespace AnimeDesk;

// Run after layout/render. A declared FontFamily can still produce a mixture of faces.
// Read every drawing, including template-generated labels and TextBox line visuals.
internal sealed class GlyphAudit
{
    public int Regular { get; private set; }
    public int Emphasis { get; private set; }
    public int Heading { get; private set; }
    public int Icons { get; private set; }
    public int TextRuns => Regular + Emphasis + Heading;
    public int DoubleLabels { get; private set; }
    public int QuadLabels { get; private set; }
    public int Glyphs { get; private set; }
    public double Scale { get; private init; }

    public override string ToString() =>
        $"dpi={96*Scale:0.#} {Design.Font.Source} runs={TextRuns} (Regular={Regular} Emphasis={Emphasis} Heading={Heading}) icons={Icons} glyphs={Glyphs} sampled2={DoubleLabels} sampled4={QuadLabels}";

    public static GlyphAudit Check(Visual root, string context, double? scale=null)
    {
        var audit=new GlyphAudit { Scale=scale??VisualTreeHelper.GetDpi(root).DpiScaleX };
        void Visit(Visual visual)
        {
            // IsVisible is always false for unhosted WPF trees.
            if(visual is UIElement e && e.Visibility!=Visibility.Visible)return;
            // A transparent TextBlock still reports native glyphs. Check the visible ink too.
            if(visual is SharpText label && !string.IsNullOrWhiteSpace(label.Text) &&
               label.RenderSize.Width>0 && label.RenderSize.Height>0 &&
               VisualTreeHelper.GetDrawing(label.Child)?.Bounds is {IsEmpty:false} raw && raw.Width>0){
                int expected=label.FontSize>=26?4:2;
                var painted=VisualTreeHelper.GetDrawing(label);
                if(label.RenderedSamples!=expected || Math.Abs(label.RenderedScale-audit.Scale*Design.GetZoom(label))>.001 ||
                    label.Child.Opacity!=0 || painted==null||painted.Bounds.IsEmpty)
                    throw new InvalidOperationException($"{context} ‘{label.Text}’ expected {expected}x; actual {label.RenderedSamples}x at {label.RenderedScale}, child opacity {label.Child.Opacity}, foreground {label.Foreground}");
                if(expected==4)audit.QuadLabels++;else audit.DoubleLabels++;
            }
            Read(VisualTreeHelper.GetDrawing(visual),visual);
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(visual);i++)
                if(VisualTreeHelper.GetChild(visual,i) is Visual child)Visit(child);
        }
        void Read(Drawing? drawing,Visual owner)
        {
            if(drawing is DrawingGroup group)foreach(var child in group.Children)Read(child,owner);
            if(drawing is not GlyphRunDrawing { GlyphRun: {} run })return;
            var face=run.GlyphTypeface;
            var dpi=VisualTreeHelper.GetDpi(owner);
            int weight=face.Weight.ToOpenTypeWeight();
            string text=string.Concat(run.Characters??[]);
            Exception Error(string reason)=>new InvalidOperationException(
                $"{context}: {reason} in {owner.GetType().Name} ‘{text}’ ({face.FontUri}, weight={weight}, simulation={face.StyleSimulations}).");
            if(Math.Abs(run.PixelsPerDip-audit.Scale)>.001 || Math.Abs(dpi.DpiScaleX-audit.Scale)>.001 || Math.Abs(dpi.DpiScaleY-audit.Scale)>.001)
                throw Error($"Expected {audit.Scale} pixels per DIP, got {run.PixelsPerDip} on {dpi.DpiScaleX}×{dpi.DpiScaleY}");
            if(run.GlyphIndices.Contains((ushort)0))throw Error("Missing glyph");
            audit.Glyphs+=run.GlyphIndices.Count;
            if(face.FamilyNames.Values.Any(n=>n is "Segoe Fluent Icons" or "Segoe MDL2 Assets")
                && text.Length>0 && text.All(c=>c is >= '\uE000' and <= '\uF8FF')){
                audit.Icons++;
                return;
            }
            if(face.StyleSimulations!=StyleSimulations.None)throw Error("Simulated face");
#if EMBED_MISANS
            string file=weight switch {330=>"Regular",450=>"Demibold",520=>"Semibold",_=>throw Error("Unexpected weight")};
            if(!face.FontUri.AbsoluteUri.Equals($"pack://application:,,,/Fonts/MiSans-{file}.ttf",StringComparison.OrdinalIgnoreCase)
                || !face.FamilyNames.Values.Contains("MiSans"))throw Error("Unexpected embedded font");
#else
            if(Design.UsesLocalMiSans){
                string file=weight switch {330=>"Regular",450=>"Demibold",520=>"Semibold",_=>throw Error("Unexpected local weight")};
                if(!Design.IsUiFace(face)||!face.FamilyNames.Values.Contains("MiSans")||
                   !System.IO.Path.GetFileName(face.FontUri.LocalPath).Equals($"MiSans-{file}.ttf",StringComparison.OrdinalIgnoreCase))
                    throw Error("Unexpected local font");
            }else if(!face.FontUri.IsFile || !face.FamilyNames.Values.Contains(Design.Font.Source,StringComparer.OrdinalIgnoreCase))
                throw Error("Unexpected installed font");
#endif
            if(face.Weight==Design.Regular)audit.Regular++;
            else if(face.Weight==Design.Emphasis)audit.Emphasis++;
            else if(face.Weight==Design.Heading)audit.Heading++;
            else throw Error("Unexpected weight");
        }
        Visit(root);
        if(audit.TextRuns==0)throw new InvalidOperationException($"{context}: no rendered UI text.");
        return audit;
    }

    // The crop and gallery tests must not rely on any in-app illustration.
    internal static string Fixture(string name,int width,int height)
    {
        var image=new DrawingVisual();
        using(var context=image.RenderOpen()){
            context.DrawRectangle(new LinearGradientBrush(Color.FromRgb(50,73,96),Color.FromRgb(174,196,201),50),null,new Rect(0,0,width,height));
            context.DrawEllipse(Brushes.WhiteSmoke,null,new Point(.67*width,.35*height),height*.11,height*.11);
        }
        var source=new System.Windows.Media.Imaging.RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        source.Render(image);
        var png=new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(source));
        using var stream=System.IO.File.Create(name);png.Save(stream);
        return name;
    }
}
