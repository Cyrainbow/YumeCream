using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using AnimeDesk;
using Pixel = System.Drawing.Point;
using Box = System.Drawing.Rectangle;
using Screen = System.Windows.Forms.Screen;

namespace YumeCream.Mini;

// Window positioning and clipping use physical pixels. Settings.Width and all
// control sizes are logical pixels so the window can move across mixed DPI.
internal sealed partial class MiniWindow
{
    [StructLayout(LayoutKind.Sequential)] struct NativeRect { public int Left,Top,Right,Bottom; }
    [DllImport("user32")] static extern bool GetWindowRect(nint h,out NativeRect r);
    [DllImport("user32")] static extern bool SetWindowPos(nint h,nint after,int x,int y,int w,int height,uint flags);
    [DllImport("user32")] static extern bool GetCursorPos(out Pixel point);
    [DllImport("user32")] static extern uint GetDoubleClickTime();
    [DllImport("user32")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] static extern int GetWindowLongW(nint h,int index);
    [DllImport("user32")] static extern int SetWindowLongW(nint h,int index,int value);
    [DllImport("user32")] static extern bool SetLayeredWindowAttributes(nint h,uint color,byte alpha,uint flags);
    [DllImport("user32")] static extern int SetWindowRgn(nint h,nint region,bool redraw);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("dwmapi.dll",ExactSpelling=true)] static extern int DwmSetWindowAttribute(nint h,uint attribute,in int value,int size);
    [DllImport("user32")] static extern nint MonitorFromPoint(Pixel point,int fallback);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("shcore")] static extern int GetDpiForMonitor(nint monitor,int type,out uint x,out uint y);
    [DllImport("gdi32")] static extern nint CreatePolygonRgn(Pixel[] points,int count,int mode);
    [DllImport("gdi32")] static extern nint CreateRectRgn(int left,int top,int right,int bottom);
    [DllImport("gdi32")] static extern bool DeleteObject(nint handle);

    static bool Down(int key) => (GetAsyncKeyState(key)&0x8000)!=0;
    static int Round(double n)=>(int)Math.Round(n);
    static Box Read(nint h)=>GetWindowRect(h,out var r)
        ? Box.FromLTRB(r.Left,r.Top,r.Right,r.Bottom) : Box.Empty;
    static void Place(nint h,Box r)
    {
        // Fit already used the destination DPI. On a monitor crossing WPF may
        // synchronously apply WM_DPICHANGED's suggested size a second time.
        // Once the new DPI has taken effect, correct that rectangle at most once.
        if(h==0||Read(h)==r)return;
        const uint preserveOrder=0x214; // preserve activation, owner and z order
        if(SetWindowPos(h,0,r.Left,r.Top,r.Width,r.Height,preserveOrder)&&Read(h)!=r)
            SetWindowPos(h,0,r.Left,r.Top,r.Width,r.Height,preserveOrder);
    }
    static double Scale(Box area)
    {
        var point=new Pixel(area.Left+area.Width/2,area.Top+area.Height/2);
        return GetDpiForMonitor(MonitorFromPoint(point,2),0,out var x,out _)==0 && x>0?x/96d:1;
    }
    const uint CornerPreference=33,BorderColor=34;
    const int DefaultCorners=0,RoundSmall=3,NoBorder=-2;
    bool SetFrameAttribute(uint attribute,int value)=>DwmSetWindowAttribute(host,attribute,in value,sizeof(int))==0;
    bool systemCorners;
    (int w,int h,double radius,bool tucked) shape;
    void ClipVideo(Box rect,double scale)
    {
        double radius=MiniOverlay.FallbackRadius(rect.Width/scale)*scale;
        var key=(rect.Width,rect.Height,radius,tucked);
        if(shape==key)return;
        if(tucked){
            // Keep the empty region even on DWM. The small-corner hint alone
            // would leave a window-sized shadow behind the edge indicator.
            if(!ApplyRegion(CreateRectRgn(0,0,0,0))){act("boss",0);return;}
            shape=key;
            if(systemCorners&&!SetFrameAttribute(CornerPreference,DefaultCorners))act("boss",0);
            return;
        }
        if(shape.w==0||shape.tucked){
            systemCorners=OperatingSystem.IsWindowsVersionAtLeast(10,0,22000)
                && SetFrameAttribute(BorderColor,NoBorder) && SetFrameAttribute(CornerPreference,RoundSmall);
            if(systemCorners&&shape.tucked&&SetWindowRgn(host,0,true)==0){
                SetFrameAttribute(CornerPreference,DefaultCorners);
                systemCorners=false;
            }
            ui.MatchVideoCorners(systemCorners);
        }
        if(systemCorners||ApplyRegion(VideoRegion(rect,radius)))shape=key;
    }
    bool ApplyRegion(nint region)
    {
        if(region==0)return false;
        if(SetWindowRgn(host,region,true)!=0)return true; // Windows takes ownership.
        DeleteObject(region);
        return false;
    }
    static nint VideoRegion(Box rect,double radius)
    {
        var curve=SoftBorder.Outline(new(rect.Width,rect.Height),radius)
            .GetFlattenedPathGeometry(.15,ToleranceType.Absolute).Figures[0];
        var points=new List<Pixel>();
        void Add(Point p)=>points.Add(new(Round(p.X),Round(p.Y)));
        Add(curve.StartPoint);
        foreach(var part in curve.Segments){
            if(part is LineSegment l)Add(l.Point);
            if(part is PolyLineSegment lines)foreach(var p in lines.Points)Add(p);
        }
        return CreatePolygonRgn(points.ToArray(),points.Count,1);
    }

    const int ExStyle=-20, TransparentInput=0x20, Layered=0x80000;
    bool NeedLayered=>settings.Opacity<1||passActive;
    int WithInputMode(int bits)=>passActive?bits|TransparentInput:bits&~TransparentInput;
    void WindowEffects()
    {
        if(host==0||layer==0)return;
        foreach(var h in new[]{host,layer}){
            int current=GetWindowLongW(h,ExStyle);
            int bits=WithInputMode(current);
            if(h==host)bits=NeedLayered?bits|Layered:bits&~Layered;
            if(bits!=current){
                SetWindowLongW(h,ExStyle,bits);
                SetWindowPos(h,0,0,0,0,0,0x37);
            }
            // WPF owns UpdateLayeredWindow on the overlay; change alpha only on the video host.
            if(h==host&&(bits&Layered)!=0)
                SetLayeredWindowAttributes(h,0,(byte)Math.Clamp(Round(settings.Opacity*255),51,255),2);
        }
    }

    nint host,layer;
    double aspect=16d/9;
    int dock;
    const int West=1, East=2, North=4, South=8;
    Box Fit(Box area,double width,double x,double y,int grip=0,Box origin=default)
    {
        double max=Math.Min(area.Width,area.Height*aspect);
        double min=Math.Min(max,Math.Max(208,112*aspect)*Scale(area));
        int w=Math.Max(1,Round(Math.Clamp(width,min,max))), h=Math.Max(1,Round(w/aspect));
        if((grip&West)!=0)x=origin.Right-w;
        if((grip&North)!=0)y=origin.Bottom-h;
        return new(Math.Clamp(Round(x),area.Left,Math.Max(area.Left,area.Right-w)),
            Math.Clamp(Round(y),area.Top,Math.Max(area.Top,area.Bottom-h)),w,h);
    }
    void RestoreMiniBounds()
    {
        if(host==0)return;
        bool known=settings.Left.HasValue && settings.Top.HasValue;
        var anchor=new Pixel(Round(settings.Left??0),Round(settings.Top??0));
        var area=known?Screen.FromPoint(anchor).WorkingArea:Screen.AllScreens.OrderBy(s=>s.Bounds.Left).First().WorkingArea;
        var scale=Scale(area);
        var width=settings.Width*scale;
        ApplyBounds(Fit(area,width,known?anchor.X:area.Right-width-22*scale,
            known?anchor.Y:area.Bottom-width/aspect-22*scale));
        FindEdge();
    }
    void ApplyBounds(Box rect)
    {
        if(host==0)return;
        Place(host,rect);Align();
    }
    void Align()
    {
        if(host==0 || aligning)return;
        var r=Read(host);
        if(r.Width<2||r.Height<2)return;
        aligning=true;
        try {
            ClipVideo(r,VisualTreeHelper.GetDpi(this).DpiScaleX);
            Place(layer,r);
        } finally {aligning=false;}
    }
    bool aligning;
    void Remember()
    {
        var r=Read(host);
        if(r.Width<2)return;
        settings.Left=r.Left;settings.Top=r.Top;
        settings.Width=r.Width/Scale(Screen.FromRectangle(r).WorkingArea);
        FindEdge();
        act("settings",0);
    }
    void FindEdge()
    {
        var r=Read(host);var a=Screen.FromRectangle(r).WorkingArea;
        dock=r.Left==a.Left?West:r.Right==a.Right?East:r.Top==a.Top?North:r.Bottom==a.Bottom?South:0;
    }
    void Refit()
    {
        if(host==0||dragging)return;
        var r=Read(host);var a=Screen.FromRectangle(r).WorkingArea;
        var fit=Fit(a,r.Width,r.Left,r.Top);
        if(dock==East)fit.X=a.Right-fit.Width;
        if(dock==South)fit.Y=a.Bottom-fit.Height;
        ApplyBounds(fit);FindEdge();
    }
    nint NativeMessage(nint h,int m,nint w,nint l,ref bool handled)
    {
        // An opaque WPF HwndTarget strips WS_EX_LAYERED on WM_STYLECHANGING,
        // including after Show(). Keep the host layered only while needed so
        // input can pass through the native video child as well as the overlay.
        const int StyleChanging=0x007c, StyleNew=sizeof(uint);
        if(m==StyleChanging && w==ExStyle && l!=0 && NeedLayered){
            int requested=Marshal.ReadInt32(l,StyleNew);
            Marshal.WriteInt32(l,StyleNew,WithInputMode(requested)|Layered);
            handled=true;
            return 0;
        }
        if(m is 0x007e or 0x02e0 or 0x001a) // display, DPI or working area changed
            Dispatcher.BeginInvoke(Refit);
        return 0;
    }
}
