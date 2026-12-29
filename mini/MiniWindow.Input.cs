using System.Windows;
using System.Windows.Input;
using Pixel = System.Drawing.Point;
using Box = System.Drawing.Rectangle;
using Screen = System.Windows.Forms.Screen;

namespace YumeCream.Mini;

internal sealed partial class MiniWindow
{
    Pixel? press;
    Box original,prior;
    bool dragging;
    int grip;
    double seek;

    void BindInput()
    {
        ui.Back.Click+=(_,_)=>act("return",0);
        ui.Dismiss.Click+=(_,_)=>act("close",0);
        ui.Play.Click+=(_,_)=>act("toggle",0);
        ui.Next.Click+=(_,_)=>act("next",0);
        ui.Scrub.SizeChanged+=(_,_)=>PaintSeek(view.Position);
        ui.Scrub.MouseLeftButtonDown+=(_,e)=>{
            click.Stop();scrubbing=ui.Scrub.CaptureMouse();PreviewSeek(e);e.Handled=true;
        };
        ui.Scrub.MouseMove+=(_,e)=>{if(scrubbing)PreviewSeek(e);};
        ui.Scrub.MouseLeftButtonUp+=(_,e)=>{
            if(!scrubbing)return;
            PreviewSeek(e);scrubbing=false;ui.Scrub.ReleaseMouseCapture();
            ui.LabelBox.Visibility=Visibility.Collapsed;
            act("seek",seek);e.Handled=true;
        };
        ui.Scrub.LostMouseCapture+=(_,_)=>scrubbing=false;
        ui.PreviewMouseDown+=(_,e)=>{
            // A hover button can fade in between the two presses. Resolve a pending
            // double click before any newly visible control can handle that second press.
            if(e.ChangedButton==MouseButton.Left&&e.ClickCount>1&&click.IsEnabled){
                CancelGestures();e.Handled=true;act("boss",0);return;
            }
            if(ui.Transport.IsMouseOver||ui.TopButtons.IsMouseOver||ui.Panel.IsMouseOver)click.Stop();
        };
        ui.Surface.MouseLeftButtonDown+=(_,e)=>{
            if(InMenu){if(!ui.Panel.IsMouseOver)CloseMenu();return;}
            if(tucked||passActive||ui.TopButtons.IsMouseOver||ui.Transport.IsMouseOver)return;
            click.Stop();
            if(!GetCursorPos(out var p))return;
            grip=HitEdge(e.GetPosition(ui));
            original=Read(host);dragging=false;
            if(ui.Surface.CaptureMouse())press=p;
        };
        ui.Surface.MouseMove+=(_,e)=>{
            if(tucked||passActive)return;
            lastMove=Now;
            if(!InMenu)ShowControls(true);
            if(press.HasValue&&e.LeftButton==MouseButtonState.Pressed){
                MovePointer();return;
            }
            int zone=InMenu||ui.Transport.IsMouseOver||ui.TopButtons.IsMouseOver?0:HitEdge(e.GetPosition(ui));
            ui.Surface.Cursor=zone switch{
                West or East=>Cursors.SizeWE, North or South=>Cursors.SizeNS,
                (West|North) or (East|South)=>Cursors.SizeNWSE,
                (West|South) or (East|North)=>Cursors.SizeNESW,_=>Cursors.Arrow};
        };
        ui.Surface.MouseLeftButtonUp+=(_,_)=>{
            if(!press.HasValue)return;
            bool moved=dragging;
            CancelGestures();
            if(moved){prior=default;Remember();}
            else if(IsVisible&&!tucked&&!passActive)click.Start();
        };
        ui.Surface.LostMouseCapture+=(_,_)=>{press=null;dragging=false;};
        ui.MouseRightButtonUp+=(_,_)=>{
            if(tucked||passActive)return;
            CancelGestures();
            if(InMenu)CloseMenu();else Menu();
        };
        ui.PreviewMouseWheel+=(_,e)=>{
            if(InMenu){turnPage?.Invoke(activePage-Math.Sign(e.Delta));e.Handled=true;return;}
            if(tucked||passActive)return;
            CancelGestures();
            var r=Read(host);var area=Screen.FromRectangle(r).WorkingArea;
            double w=r.Width*Math.Pow(1.09,e.Delta/120d);
            var fit=Fit(area,w,r.Left+(r.Width-w)/2,r.Top+(r.Height-w/aspect)/2);
            ApplyBounds(fit);prior=default;Remember();e.Handled=true;
        };
        ui.Deactivated+=(_,_)=>CloseMenu();
        PreviewKeyDown+=OnKey;ui.PreviewKeyDown+=OnKey;
    }
    void OnKey(object sender, KeyEventArgs e)
    {
        if(!IsVisible||passActive||e.IsRepeat)return;
        if(e.Key==Key.Escape&&InMenu){CloseMenu();e.Handled=true;return;}
        if(Keyboard.Modifiers!=ModifierKeys.None||tucked)return;
        switch(e.Key){
            case Key.Space:act("toggle",0);break;
            case Key.Left:case Key.Right:act("seek",Math.Max(0,view.Position+(e.Key==Key.Left?-5:5)));break;
            default:return;
        }
        e.Handled=true;
    }
    void CancelGestures()
    {
        click.Stop();dragging=scrubbing=false;press=null;
        if(ui.Surface.IsMouseCaptured)ui.Surface.ReleaseMouseCapture();
        if(ui.Scrub.IsMouseCaptured)ui.Scrub.ReleaseMouseCapture();
    }
    void PreviewSeek(MouseEventArgs e)
    {
        seek=view.Duration*Math.Clamp(e.GetPosition(ui.Scrub).X/Math.Max(1,ui.Scrub.ActualWidth),0,1);
        PaintSeek(seek);
        static string Time(double t)=>t>=3600?$"{(int)(t/3600)}:{(int)(t/60%60):00}:{(int)(t%60):00}"
            :$"{(int)(t/60):00}:{(int)(t%60):00}";
        Hint($"{Time(seek)}   /   {Time(view.Duration)}");
    }
    int HitEdge(Point p)=>
        (p.X<6?West:p.X>ui.ActualWidth-6?East:0)|(p.Y<6?North:p.Y>ui.ActualHeight-6?South:0);
    void MovePointer()
    {
        if(!GetCursorPos(out var p)||press is not Pixel start)return;
        int dx=p.X-start.X,dy=p.Y-start.Y;
        if(!dragging&&Math.Abs(dx)<4&&Math.Abs(dy)<4)return;
        dragging=true;
        if(grip!=0){
            var a=Screen.FromRectangle(original).WorkingArea;
            double horizontal=(grip&West)!=0?-dx:dx, vertical=((grip&North)!=0?-dy:dy)*aspect;
            double change=(grip&(West|East))==0||(grip&(North|South))!=0&&Math.Abs(vertical)>Math.Abs(horizontal)?vertical:horizontal;
            ApplyBounds(Fit(a,original.Width+change,original.X,original.Y,grip,original));return;
        }
        var area=Screen.FromPoint(p).WorkingArea;
        var factor=Scale(area)/Scale(Screen.FromRectangle(original).WorkingArea);
        var fit=Fit(area,original.Width*factor,p.X-(start.X-original.Left)*factor,p.Y-(start.Y-original.Top)*factor);
        if(settings.Snap&&!Down(0x10)){
            var gap=12*Scale(area);
            if(fit.Left-area.Left<=gap)fit.X=area.Left;
            if(area.Right-fit.Right<=gap)fit.X=area.Right-fit.Width;
            if(fit.Top-area.Top<=gap)fit.Y=area.Top;
            if(area.Bottom-fit.Bottom<=gap)fit.Y=area.Bottom-fit.Height;
        }
        ApplyBounds(fit);
    }
    void Shrink()
    {
        var r=Read(host);var area=Screen.FromRectangle(r).WorkingArea;
        bool restore=!prior.IsEmpty;
        var fit=restore?Fit(area,prior.Width,prior.X,prior.Y):Fit(area,0,r.Left,r.Top);
        if(!restore){
            if(dock==East)fit.X=r.Right-fit.Width;
            if(dock==South)fit.Y=r.Bottom-fit.Height;
        }
        prior=restore?default:r;ApplyBounds(fit);Remember();
    }
}
