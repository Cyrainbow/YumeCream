using System.Windows;
using System.Windows.Media;

namespace AnimeDesk;

internal sealed partial class PlaybackOverlay : Window
{
    double radius;
    bool full,pip,frames,camera;
    public void SetCaptureState(bool showFrames,bool showCamera)
    {
        if(frames==showFrames && camera==showCamera)return;
        var reveal=!camera && showCamera;
        frames=showFrames;
        camera=showCamera;
        LayoutControls();
        if(reveal && IsVisible)Design.RevealContent(CaptureTools);
    }
    public PlaybackOverlay()
    {
        InitializeComponent();
        Design.Apply(this);
        Design.ApplyZoom(Scene);
        Scene.SizeChanged+=(_,_)=>{ClipScene();LayoutControls();};
        Panel.IsVisibleChanged+=(_,_)=>LayoutControls();
        Frame.SizeChanged+=(_,_)=>Frame.Clip=SoftBorder.Outline(Frame.RenderSize,7);
        ThumbImage.SizeChanged+=(_,_)=>ThumbImage.Clip=SoftBorder.Outline(ThumbImage.RenderSize,9);
    }

    public void SetMode(bool fullscreen,bool picture)
    {
        if(full==fullscreen && pip==picture)return;
        full=fullscreen;pip=picture;
        LayoutControls();
    }

    // All overlay measurements, including hit testing, use the unscaled
    // coordinate space of Scene. The native video window keeps its own bounds.
    public double MenuBottom=>Scene.ActualHeight<230?72:Scene.ActualHeight<265?98:122;
    void LayoutControls()
    {
        var w=Scene.ActualWidth;
        var h=Scene.ActualHeight;
        if(w<=0 || h<=0)return;
        bool compact=h<265;
        static Visibility Is(bool value)=>value?Visibility.Visible:Visibility.Collapsed;
        CaptureTools.Visibility=Is(camera&&!pip);
        FrameActions.Visibility=Is(frames);
        bool narrow=w<455;
        bool tiny=w<380;
        PrevFrameButton.Width=NextFrameButton.Width=CaptureButton.Width=tiny?28:narrow?32:w<850?35:40;
        CaptureOptionsButton.Width=narrow?23:26;
        FrameDivider.Margin=new Thickness(narrow?1:w<850?4:7,0,narrow?1:w<850?4:7,0);
        // Reserve space for the actual time readout. Compact playback keeps
        // access to subtitles and settings even at 480 x 285 with 150% zoom.
        OptionsButton.Width=FullButton.Width=tiny?32:40;
        SubButton.Padding=new Thickness(tiny?6:13,6,tiny?6:13,6);
        Elapsed.Visibility=Is(!camera||!frames||!narrow);
        Elapsed.MaxWidth=!camera?double.PositiveInfinity:w<400?62:w<530?94:w<815?108:158;
        CaptureThumb.Margin=new Thickness(w<680?9:24,0,0,pip?8:MenuBottom);
        ThumbImage.Width=pip||compact?104:w<650?130:166;
        ThumbImage.MaxHeight=Math.Max(26,Math.Min(96,h-(pip?50:MenuBottom+42)));
        foreach(var b in new[]{ShotVariant,ShotCopy,ShotFavorite,ShotSave})
            b.Padding=w<410?new Thickness(6,5,6,5):new Thickness(13,6,13,6);
        ShotClose.Width=w<410?32:40;
        AudioButton.Visibility=Is(w>=700);
        SpeedButton.Visibility=Is(w>=730);
        ListButton.Visibility=Is(w>=770);
        VolumeButton.Visibility=Is(w>=560);
        NextButton.Visibility=Is(w>=530);
        Bar.Margin=new Thickness(w<680?8:24,0,w<680?8:24,compact?8:16);
        Bar.Padding=compact?new Thickness(8,4,8,6):new Thickness(w<400?8:16,8,w<400?8:16,12);
        // An enlarged menu can take the space normally used by the title.
        // The transport and menu buttons stay reachable even at 480 x 285.
        Header.Visibility=Is(!pip && !(compact && Panel.IsVisible));
        Seek.Visibility=Is(!(h<230 && Panel.IsVisible));
        MinButton.Visibility=MaxButton.Visibility=CloseButton.Visibility=Is(!full);
        Bar.Visibility=Is(!pip);
        PipBar.Visibility=Is(pip);
        PipBar.Margin=new Thickness(w<150?2:8);
        FullButton.Content=full?"\uE73F":"\uE740";
        Panel.MaxHeight=Math.Max(1,h-MenuBottom-(compact?8:full?33:68));
        Panel.Width=Math.Clamp(w-24,1,308);
    }
    public string TimeLabel(string elapsed,string duration)
    {
        var w=Scene.ActualWidth;
        if(camera && w<400)return elapsed;
        if(w<385 || (camera && w<815))
            return duration.Length>5?elapsed:elapsed+"/"+duration;
        return elapsed+"   /   "+duration;
    }
    public void SetRadius(double value)
    {
        if(value==radius)return;
        radius=value;
        ClipScene();
    }
    // This separate transparent HWND sits five logical pixels inside the
    // resizable player window. Keep its gradient inside the native silhouette.
    void ClipScene()=>Scene.Clip=radius>0?SoftBorder.Outline(Scene.RenderSize,radius/Design.GetZoom(Scene)):null;
}
