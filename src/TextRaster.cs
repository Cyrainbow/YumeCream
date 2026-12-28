using System.Buffers;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AnimeDesk;

/// <summary>Bounded, per-UI-thread coverage cache. No strings, colours, media paths or controls.</summary>
internal static class TextRaster
{
    const int MaxMasks=8192, MaxBytes=8*1024*1024, MaxPixels=1024*1024;
    readonly record struct Key(GlyphTypeface Face,ushort Index,double Size,double Dpi,int Samples,int PhaseX,int PhaseY);
    sealed record Mask(int Left,int Top,int Width,int Height,byte[] Alpha);
    sealed class Store {
        internal readonly Dictionary<Key,LinkedListNode<(Key key,Mask mask)>> Entries=new();
        readonly LinkedList<(Key key,Mask mask)> order=new();
        internal long Hits,Misses;
        internal int Bytes;
        public Mask Get(Key key) {
            if(Entries.TryGetValue(key,out var node)){
                Hits++;
                order.Remove(node);order.AddFirst(node);
                return node.Value.mask;
            }
            Misses++;
            var mask=Rasterize(key.Face,key);
            while(order.Last is { } last && (Entries.Count>=MaxMasks || Bytes+mask.Alpha.Length>MaxBytes)){
                Bytes-=last.Value.mask.Alpha.Length;Entries.Remove(last.Value.key);order.RemoveLast();
            }
            Entries[key]=order.AddFirst((key,mask));Bytes+=mask.Alpha.Length;
            return mask;
        }
    }
    [ThreadStatic] static Store? local;
    internal static void Clear()=>local=null;
    static Store Cache=>local??=new Store();
    internal static (long Hits,long Misses,int Count,int Bytes) Stats=>(Cache.Hits,Cache.Misses,Cache.Entries.Count,Cache.Bytes);

    // Rasterize once for a given font, subpixel origin and physical pixel size.
    // Each high resolution pixel integrates horizontal coverage on four scanlines.
    // The final box filter sees alpha only, never the window's background colour.
    readonly record struct Edge(double Y1,double Y2,double X,double Slope,int Winding);
    readonly record struct Cut(double X,int Winding):IComparable<Cut>{
        public int CompareTo(Cut other)=>X.CompareTo(other.X);
    }
    static Mask Rasterize(GlyphTypeface face,Key key) {
        int n=key.Samples;
        double pixelSize=key.Size*key.Dpi;
        var shape=face.GetGlyphOutline(key.Index,pixelSize*n,pixelSize*n);
        if(shape.IsEmpty())return new(0,0,0,0,[]);
        var outline=shape.GetFlattenedPathGeometry(.06,ToleranceType.Absolute);
        var box=outline.Bounds;
        if(box.IsEmpty)return new(0,0,0,0,[]);
        double fx=key.PhaseX/8d,fy=key.PhaseY/8d;
        int left=(int)Math.Floor(box.Left/n+fx),top=(int)Math.Floor(box.Top/n+fy);
        int width=(int)Math.Ceiling(box.Right/n+fx)-left,height=(int)Math.Ceiling(box.Bottom/n+fy)-top;
        if(width<=0||height<=0)return new(0,0,0,0,[]);
        if(width>512||height>512)throw new NotSupportedException("Glyph too large");
        var edges=new List<Edge>();
        var matrix=outline.Transform?.Value??Matrix.Identity;
        var translate=new Vector((fx-left)*n,(fy-top)*n);
        foreach(var figure in outline.Figures){
            if(!figure.IsFilled)continue;
            Point prev=matrix.Transform(figure.StartPoint)+translate;
            void Step(Point next){
                var p=matrix.Transform(next)+translate;
                if(Math.Abs(p.Y-prev.Y)>1e-8){
                    bool up=prev.Y<p.Y;
                    edges.Add(new(Math.Min(prev.Y,p.Y),Math.Max(prev.Y,p.Y),up?prev.X:p.X,
                        (p.X-prev.X)/(p.Y-prev.Y),up?1:-1));
                }
                prev=p;
            }
            foreach(var s in figure.Segments){
                if(s is PolyLineSegment poly)foreach(var p in poly.Points)Step(p);
                else if(s is LineSegment line)Step(line.Point);
                else throw new NotSupportedException("Nonlinear segment after flattening");
            }
            Step(figure.StartPoint);
        }
        var alpha=new byte[width*height];
        int w=width*n;
        Span<double> row=stackalloc double[w];
        Span<Cut> crossings=edges.Count<=128 ? stackalloc Cut[edges.Count] : new Cut[edges.Count];
        bool evenOdd=outline.FillRule==FillRule.EvenOdd;
        for(int y=0;y<height;y++){
            row.Clear();
            for(int sub=0;sub<n*4;sub++){
                double sample=y*n+(sub+.5)*.25;
                int count=0;
                foreach(var edge in edges){
                    if(sample>=edge.Y1 && sample<edge.Y2)
                        crossings[count++]=new(edge.X+(sample-edge.Y1)*edge.Slope,edge.Winding);
                }
                crossings[..count].Sort();
                int winding=0;
                double start=0;
                for(int i=0;i<count;i++){
                    var cut=crossings[i];
                    if(evenOdd?(winding&1)!=0:winding!=0){
                        double end=Math.Clamp(cut.X,0,w);
                        for(int x=(int)start;x<end;x++)row[x]+=Math.Min(end,x+1)-Math.Max(start,x);
                    }
                    winding+=cut.Winding;
                    start=Math.Clamp(cut.X,0,w);
                }
            }
            for(int x=0;x<width;x++){
                double a=0;
                for(int j=0;j<n;j++)a+=row[x*n+j];
                a=Math.Clamp(a/(n*n*4),0,1);
                // Modest contrast boost for thin stems, with no blur or halo beyond the outline.
                if(pixelSize<=20)a+=.76*a*(1-a)*(a-.31);
                alpha[y*width+x]=(byte)Math.Round(a*255);
            }
        }
        return new(left,top,width,height,alpha);
    }

    readonly record struct Stamp(Mask Mask,int Left,int Top);
    static bool DrawRun(GlyphRunDrawing d,DrawingContext ctx,double dpi,int samples) {
        var run=d.GlyphRun;
        var font=run.GlyphTypeface;
        if(run.IsSideways || run.BidiLevel%2!=0 || font.StyleSimulations!=StyleSimulations.None ||
            run.FontRenderingEmSize*dpi>256 || d.ForegroundBrush is not SolidColorBrush brush ||
            !UiTypeface.IsUiFace(font))return false;
        var glyphs=run.GlyphIndices;
        if(glyphs.Count>4096)return false;
        var buffer=ArrayPool<Stamp>.Shared.Rent(glyphs.Count);
        int left=int.MaxValue,right=int.MinValue,top=int.MaxValue,bottom=int.MinValue,count=0;
        try{
            double pen=run.BaselineOrigin.X;
            var offsets=run.GlyphOffsets;
            for(int i=0;i<glyphs.Count;i++){
                var off=offsets==null?default:offsets[i];
                double x=(pen+off.X)*dpi,y=(run.BaselineOrigin.Y-off.Y)*dpi;
                pen+=run.AdvanceWidths[i];
                // Snap the baseline for small UI labels, retain fractional advances.
                if(run.FontRenderingEmSize*dpi<=20&&off.Y==0)y=Math.Round(y);
                int px=(int)Math.Round(x*8),py=(int)Math.Round(y*8);
                var mask=Cache.Get(new(font,glyphs[i],run.FontRenderingEmSize,dpi,samples,px&7,py&7));
                if(mask.Width==0)continue;
                int l=(px>>3)+mask.Left,t=(py>>3)+mask.Top;
                left=Math.Min(left,l);right=Math.Max(right,l+mask.Width);
                top=Math.Min(top,t);bottom=Math.Max(bottom,t+mask.Height);
                buffer[count++]=new(mask,l,t);
            }
            if(count==0)return true;
            int width=right-left,height=bottom-top;
            if(width<=0||width>16384||height<=0||height>1024||(long)width*height>MaxPixels)return false;
            var pixels=ArrayPool<byte>.Shared.Rent(width*height*4);
            try{
                Array.Clear(pixels,0,width*height*4);
                var color=brush.Color;
                int opacity=(int)Math.Round(brush.Opacity*color.A);
                for(int i=0;i<count;i++){
                    var item=buffer[i];var glyph=item.Mask;
                    for(int row=0;row<glyph.Height;row++){
                        int dest=((row+item.Top-top)*width+item.Left-left)*4;
                        int src=row*glyph.Width;
                        for(int j=0;j<glyph.Width;j++,dest+=4){
                            int a=glyph.Alpha[src+j];
                            if(a==0)continue;
                            a=(a*opacity+127)/255;
                            a+=(pixels[dest+3]*(255-a)+127)/255;
                            pixels[dest]=(byte)((color.B*a+127)/255);
                            pixels[dest+1]=(byte)((color.G*a+127)/255);
                            pixels[dest+2]=(byte)((color.R*a+127)/255);
                            pixels[dest+3]=(byte)a;
                        }
                    }
                }
                var image=BitmapSource.Create(width,height,96*dpi,96*dpi,PixelFormats.Pbgra32,null,pixels,width*4);
                image.Freeze();
                ctx.DrawImage(image,new Rect(left/dpi,top/dpi,width/dpi,height/dpi));
            }finally{ArrayPool<byte>.Shared.Return(pixels,true);}
            return true;
        }finally{ArrayPool<Stamp>.Shared.Return(buffer,true);}
    }
    internal static bool TryRender(DrawingGroup source,double dpi,int samples,out DrawingGroup ink) {
        ink=new DrawingGroup();
        try{
            using var dc=ink.Open();
            bool Visit(Drawing node){
                if(node is GlyphRunDrawing run)return DrawRun(run,dc,dpi,samples);
                if(node is not DrawingGroup group||group.Opacity!=1||group.OpacityMask!=null||
                    group.Transform is {Value.IsIdentity:false})return false;
                if(group.ClipGeometry!=null)dc.PushClip(group.ClipGeometry);
                foreach(var child in group.Children)if(!Visit(child))return false;
                if(group.ClipGeometry!=null)dc.Pop();
                return true;
            }
            return source.Children.Count>0 && Visit(source);
        }catch(Exception ex) when(ex is ArgumentException or InvalidOperationException or NotSupportedException or
            System.Runtime.InteropServices.COMException or OverflowException){
            return false;
        }
    }
}
