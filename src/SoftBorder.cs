using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AnimeDesk;

/// <summary>
/// Symmetric corners shared by the frame, controls and their interaction layers.
/// Avoid an oversized WPF Border radius: it can be clamped differently on X and Y.
/// </summary>
public sealed class SoftBorder : Border
{
    [ThreadStatic] static Dictionary<(Size,double,double),Geometry>? outlines;
    internal static Geometry Outline(Size size, double radius, double inset = 0)
    {
        var w = size.Width - 2 * inset;
        var h = size.Height - 2 * inset;
        if (w <= 0 || h <= 0) return Geometry.Empty;
        var extent = Math.Min(Math.Min(w,h) / 2, (radius - inset) * 1.36);
        if (extent <= 0) {
            var rect = new RectangleGeometry(new Rect(inset,inset,w,h));
            rect.Freeze();
            return rect;
        }
        var cache=outlines??=new();
        var key=(size,radius,inset);
        if(cache.TryGetValue(key,out var known))return known;

        // Mirror two cubic segments at the diagonal. Control points on each
        // straight edge make the curvature at both edge joins equal to zero.
        var path = new StreamGeometry();
        using (var ctx = path.Open())
        {
            Point corner = new(inset + w, inset);
            Vector dx = new(-extent, 0), dy = new(0, extent);
            ctx.BeginFigure(corner + dx, true, true);
            for (int i = 0; i < 4; i++)
            {
                const double d = .215;
                ctx.BezierTo(corner + dx * .71, corner + dx * (2*d), corner + (dx + dy) * d, true, true);
                ctx.BezierTo(corner + dy * (2*d), corner + dy * .71, corner + dy, true, true);
                (dx,dy) = (-dy, dx);
                corner = i switch {
                    0 => new(inset+w,inset+h), 1 => new(inset,inset+h),
                    2 => new(inset,inset), _ => new(inset+w,inset)
                };
                if(i<3)ctx.LineTo(corner + dx, true, true);
            }
        }
        path.Freeze();
        if(cache.Count>=256)cache.Clear();
        return cache[key]=path;
    }

    protected override void OnRender(DrawingContext drawing)
    {
        var radius = CornerRadius.TopLeft;
        if(Background!=null && Background!=Brushes.Transparent)
            drawing.DrawGeometry(Background,null,Outline(RenderSize,radius));
        if(BorderBrush!=null && BorderBrush!=Brushes.Transparent && BorderThickness.Left>0)
        {
            var stroke = new Pen(BorderBrush, BorderThickness.Left);
            drawing.DrawGeometry(null,stroke,Outline(RenderSize,radius,stroke.Thickness/2));
        }
    }
}
