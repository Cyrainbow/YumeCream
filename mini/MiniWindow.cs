using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AnimeDesk;

namespace YumeCream.Mini;

internal sealed partial class MiniOverlay : Window
{
    bool systemCorners;
    internal static double FallbackRadius(double width)=>width<300?4:width<500?7:width<800?9:12;
    internal void MatchVideoCorners(bool native)
    {
        if(systemCorners==native)return;
        systemCorners=native;
        ClipSurface();
    }
    // This gradient shares the video bounds. A larger clip exposes bright video at the corners.
    void ClipSurface()=>Surface.Clip=systemCorners
        ?new RectangleGeometry(new Rect(Surface.RenderSize),4,4)
        :SoftBorder.Outline(Surface.RenderSize,FallbackRadius(Surface.ActualWidth));

    internal MiniOverlay()
    {
        InitializeComponent();
        FontFamily=UiTypeface.Font;
        FontWeight=UiTypeface.Regular;
        Surface.SizeChanged+=(_,_)=>{
            double width=Surface.ActualWidth;
            ClipSurface();
            Header.Height=Footer.Height=Math.Clamp(Surface.ActualHeight*.33,42,72);
            Panel.MaxHeight=Math.Max(1,Surface.ActualHeight-16);
            Panel.Width=Math.Clamp(width-16,1,196);
            LabelBox.MaxWidth=Math.Max(1,width-24);
        };
    }
}

internal sealed partial class MiniWindow : Window
{
    readonly MiniOverlay ui=new();
    readonly MiniSettings settings;
    readonly Action<string,double> act;
    readonly DispatcherTimer tick=new(){Interval=TimeSpan.FromMilliseconds(70)};
    readonly DispatcherTimer click=new(){Interval=TimeSpan.FromMilliseconds(GetDoubleClickTime()+1)};
    MiniView view=new(false,false,false,false,0,0,16d/9,1,"no",[]);
    bool visibleControls,tucked,passActive,scrubbing;
    long lastMove,showLabelUntil,awaySince;
    double currentSubPos=100,currentSubtitleFactor=1;
    // A 720-line subtitle layout becomes illegible when scaled to 120 pixels.
    // Preserve the user's multiplier separately so repeated resizes never compound.
    internal double SubtitleFactor=>ActualHeight>0?Math.Clamp(260/ActualHeight,1,2.2):1;
    static long Now=>Environment.TickCount64;
    bool InMenu=>ui.Panel.Visibility==Visibility.Visible;
    internal MiniWindow(MiniSettings settings,Action<string,double> action)
    {
        this.settings=settings;
        act=action;
        Title="YumeCream";
        WindowStyle=WindowStyle.None;
        ResizeMode=ResizeMode.NoResize;
        Width=settings.Width;Height=Width/aspect;
        ShowInTaskbar=ShowActivated=false;
        Topmost=true;
        Background=Brushes.Black;
        ui.Closing+=(_,e)=>{
            // Alt+F4 may target the control layer. Route it through the same exit
            // policy as the close button instead of leaving a headless player.
            if(!IsVisible||Dispatcher.HasShutdownStarted)return;
            e.Cancel=true;
            Dispatcher.BeginInvoke(()=>{if(IsVisible)act("close",0);});
        };
        SourceInitialized+=(_,_)=>{
            host=new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(host)?.AddHook(NativeMessage);
            RestoreMiniBounds();
        };
        LocationChanged+=(_,_)=>Align();
        SizeChanged+=(_,_)=>{Align();FitSubtitles();};
        IsVisibleChanged+=(_,_)=>{
            if(IsVisible){
                if(layer==0){
                    ui.Owner=this;
                    layer=new WindowInteropHelper(ui).EnsureHandle();
                }
                Align();
                ui.Show();
                Align();WindowEffects();
                awaySince=0;tick.Start();
                Dispatcher.BeginInvoke(Align);
            }else{
                tick.Stop();CancelGestures();
                ui.Hide();
                CloseMenu();ui.LabelBox.Visibility=Visibility.Collapsed;
                ShowControls(false,true);
                if(tucked)ConcealEdge(false,false);
            }
        };
        Closed+=(_,_)=>{click.Stop();tick.Stop();host=layer=0;};
        tick.Tick+=(_,_)=>OnTick();
        click.Tick+=(_,_)=>{
            click.Stop();
            if(IsVisible&&!passActive&&!tucked&&!InMenu&&!dragging)act("toggle",0);
        };
        BindInput();
    }

    internal void Update(MiniView state)
    {
        view=state;
        if(double.IsFinite(state.Aspect)&&state.Aspect>0){
            var value=Math.Clamp(state.Aspect,.35,4);
            if(Math.Abs(aspect-value)>.001){aspect=value;Refit();}
        }
        ui.Next.IsEnabled=state.Ready&&state.HasNext;
        ui.Play.IsEnabled=state.Ready;
        ui.Scrub.IsEnabled=state.Ready&&state.Duration>0;
        ui.Triangle.Visibility=!state.Playing&&!state.Ended?Visibility.Visible:Visibility.Collapsed;
        ui.PauseMark.Visibility=state.Playing&&!state.Ended?Visibility.Visible:Visibility.Collapsed;
        ui.Repeat.Visibility=state.Ended?Visibility.Visible:Visibility.Collapsed;
        if(!scrubbing)PaintSeek(state.Position);
        if(state.Ended&&!tucked&&!passActive&&!InMenu&&IsVisible)ShowControls(true);
    }
    void PaintSeek(double t)
    {
        double ratio=view.Duration>0?Math.Clamp(t/view.Duration,0,1):0;
        double x=ui.Scrub.ActualWidth*ratio;
        ui.Progress.Width=x;ui.Knob.X=x-4;
    }
    void ShowControls(bool enabled,bool instant=false)
    {
        if(enabled==visibleControls&&!instant)return;
        visibleControls=enabled;
        ui.Controls.IsHitTestVisible=enabled;
        double old=ui.Controls.Opacity;
        ui.Controls.BeginAnimation(OpacityProperty,null);
        ui.Controls.Opacity=enabled?1:0;
        if(!instant&&SystemParameters.ClientAreaAnimation)
            ui.Controls.BeginAnimation(OpacityProperty,new DoubleAnimation(old,ui.Controls.Opacity,
                TimeSpan.FromMilliseconds(enabled?140:170)){FillBehavior=FillBehavior.Stop});
        FitSubtitles();
    }
    void FitSubtitles(bool force=false)
    {
        var value=visibleControls?Math.Round(Math.Max(55,100-3900/Math.Max(1,ActualHeight))):100;
        if(!force&&currentSubPos==value&&Math.Abs(SubtitleFactor-currentSubtitleFactor)<.005)return;
        currentSubPos=value;
        currentSubtitleFactor=SubtitleFactor;
        act("layout",value);
    }
    void Hint(string text,int duration=1800)
    {
        ui.LabelText.Text=text;
        ui.LabelBox.Visibility=Visibility.Visible;
        showLabelUntil=Now+duration;
    }
    internal void RevealFromTray()
    {
        if(tucked)ConcealEdge(false);
        awaySince=0;
        lastMove=Now;
        if(IsVisible&&!passActive)ShowControls(true);
    }
    internal void SetPass(bool enabled)
    {
        settings.Pass=enabled;
        if(tucked)ConcealEdge(false);
        ApplyPass();
        if(IsVisible&&enabled)Hint("已开启穿透，按住 Ctrl 可操作小窗",2600);
        else if(!enabled)ui.LabelBox.Visibility=Visibility.Collapsed;
    }
    void ApplyPass()
    {
        bool enable=settings.Pass&&!Down(0x11);
        if(enable==passActive)return;
        passActive=enable;
        CancelGestures();CloseMenu();ShowControls(false);
        WindowEffects();
    }

    void OnTick()
    {
        if(!IsVisible)return;
        ApplyPass();
        if(Now>=showLabelUntil)ui.LabelBox.Visibility=Visibility.Collapsed;
        if(!GetCursorPos(out var p))return;
        var r=Read(host);
        if(tucked){
            bool hit=dock switch{
                West=>p.X-r.Left<5, East=>r.Right-p.X<=5,
                North=>p.Y-r.Top<5, South=>r.Bottom-p.Y<=5,_=>true};
            if(hit&&r.Contains(p))ConcealEdge(false);
            return;
        }
        bool engaged=r.Contains(p)||dragging||scrubbing||InMenu||click.IsEnabled;
        if(engaged)awaySince=0;
        else if(awaySince==0)awaySince=Now;
        if(!view.Ended&&!scrubbing&&!dragging&&
           (awaySince>0&&Now-awaySince>120||Now-lastMove>2600&&!ui.Transport.IsMouseOver&&!ui.TopButtons.IsMouseOver))
            ShowControls(false);
        if(awaySince>0&&Now-awaySince>750&&dock!=0&&!settings.Pass&&settings.Edge!="off"&&view.Ready)
            ConcealEdge(true);
    }

    // A zero-area host region does not leak video onto an adjacent monitor.
    // Only the edge cue remains hit-testable. Re-entry is detected by screen position.
    void ConcealEdge(bool enable,bool notify=true)
    {
        if(tucked==enable)return;
        tucked=enable;
        awaySince=0;
        CancelGestures();CloseMenu();ShowControls(false,true);
        ui.Surface.Visibility=enable?Visibility.Hidden:Visibility.Visible;
        ui.EdgeTab.Visibility=enable&&settings.Edge=="strip"?Visibility.Visible:Visibility.Collapsed;
        var tab=ui.EdgeTab;
        tab.Width=dock is West or East?4:46;tab.Height=dock is West or East?46:4;
        tab.HorizontalAlignment=dock==West?HorizontalAlignment.Left:dock==East?HorizontalAlignment.Right:HorizontalAlignment.Center;
        tab.VerticalAlignment=dock==North?VerticalAlignment.Top:dock==South?VerticalAlignment.Bottom:VerticalAlignment.Center;
        Align();
        if(notify)act("edge",enable?1:0);
    }
}
