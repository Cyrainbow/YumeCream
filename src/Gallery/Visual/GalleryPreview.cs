using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using static AnimeDesk.Ui;

namespace AnimeDesk;

// The viewer has no mutable library references. Every command carries the
// displayed version back to its owner for revalidation before any write.
internal sealed class GalleryPreview : Grid,IDisposable
{
    readonly Func<string,FrameworkElement?> thumbnail;
    readonly bool blurred;
    readonly Grid stage=new(){Background=Brushes.Transparent,ClipToBounds=true};
    readonly Grid controls=new();
    readonly Image image=new(){Stretch=Stretch.Fill,IsHitTestVisible=false};
    readonly ScaleTransform scale=new();
    readonly TranslateTransform offset=new();
    readonly SharpText details=Txt("",14,"#E9E9EB",false,true);
    readonly SharpText status=Txt("",15,"#DBDBDE");
    readonly Border side;
    readonly Button reveal;
    readonly DispatcherTimer idle=new(){Interval=TimeSpan.FromSeconds(2.6)};
    readonly SemaphoreSlim decoder=new(1);
    IReadOnlyList<GalleryTile> tiles;
    CancellationTokenSource? loading;
    bool actualPending;
    int index,version;
    bool disposed,closing,hidden,ready;
    Point? drag;
    double zoom;
    string dimensions="";
    GalleryTile Tile=>tiles[index];
    GalleryPhoto Photo=>Tile.Versions[version];

    internal bool IsFullScreen {get;private set;}
    bool playable;
    internal bool IsShowing(string id)=>!disposed&&!closing&&!hidden&&Photo.Id==id;
    internal ImageSource? CurrentImage=>image.Source;
    internal Task CurrentLoad {get;private set;}=Task.CompletedTask;
    internal event Action? Closed;
    internal event Action<bool>? FullScreen;
    internal event Action<GalleryPhoto>? More,Replay,Favorite;

    internal GalleryPreview(IReadOnlyList<GalleryTile> tiles,string tileId,bool blurred,
        Func<string,FrameworkElement?> thumbnail)
    {
        this.tiles=tiles;
        this.blurred=blurred;
        this.thumbnail=thumbnail;
        index=Find(tileId);
        if(index<0)throw new ArgumentException("截图已变化");
        ClipToBounds=true;
        Background=Ink("#101012");
        Focusable=true;
        KeyboardNavigation.SetTabNavigation(this,KeyboardNavigationMode.Cycle);
        var canvas=new Canvas();
        image.RenderTransform=new TransformGroup{Children={scale,offset}};
        canvas.Children.Add(image);
        stage.Children.Add(canvas);
        stage.Children.Add(status.Center());
        reveal=Btn("显示这张图片",Reveal,"\uE7B3","glass").Center();
        reveal.VerticalAlignment=VerticalAlignment.Center;
        stage.Children.Add(reveal);
        Children.Add(stage);
        Children.Add(controls);
        side=Ui.Panel(Scroll(Stack(Txt("图片信息",Design.SectionTitle,"#FFFFFF",true),details.Pad(0,15,0,0))),
            Design.Sheet,18,"#F02B2B2E");
        side.HorizontalAlignment=HorizontalAlignment.Right;
        side.VerticalAlignment=VerticalAlignment.Stretch;
        side.Margin=new(0,66,12,76);
        side.Visibility=Visibility.Collapsed;
        Children.Add(side);
        idle.Tick+=Hide;
        MouseMove+=(_,_)=>Wake();
        stage.MouseWheel+=Wheel;
        stage.MouseLeftButtonDown+=Down;
        stage.MouseMove+=Pan;
        stage.MouseLeftButtonUp+=(_,_)=>stage.ReleaseMouseCapture();
        stage.LostMouseCapture+=(_,_)=>drag=null;
        stage.SizeChanged+=(_,_)=>{if(!closing)Fit();};
        SizeChanged+=(_,_)=>AdjustSide();
        PreviewKeyDown+=Keys;
        Loaded+=(_,_)=>{
            if(ready||disposed)return;
            ready=true;
            Focus();
            Opacity=0;
            Fade(this,1,230);
            Display(0);
        };
        Unloaded+=(_,_)=>Dispose();
    }

    int Find(string id)
    {
        for(int i=0;i<tiles.Count;i++)if(tiles[i].Id==id)return i;
        return -1;
    }

    internal void Refresh(IReadOnlyList<GalleryTile> tiles)
    {
        if(disposed||closing)return;
        if(tiles.Count==0){Close();return;}
        var prior=Photo;
        string id=Tile.Id;
        this.tiles=tiles;
        int at=Find(id);
        index=at<0?Math.Min(index,tiles.Count-1):at;
        version=0;
        for(int j=0;j<Tile.Versions.Count;j++)if(Tile.Versions[j].Id==prior.Id)version=j;
        if(at<0||Photo.Id!=prior.Id||Photo.Details!=prior.Details||Photo.VideoPath!=prior.VideoPath||image.Source==null)Display(1);
        else UpdateControls();
    }

    void UpdateControls()
    {
        if(controls.IsKeyboardFocusWithin)Focus();
        controls.Children.Clear();
        bool allow=!hidden;
        var title=Txt(allow?Photo.Caption:"已隐藏",15,"#FFFFFF",true);
        var close=Btn("",Close,"\uE72B","ghost","返回截图库");
        var info=Btn("",ToggleInfo,"\uE946","ghost","图片信息");
        var full=Btn("",ToggleFullScreen,IsFullScreen?"\uE73F":"\uE740","ghost",IsFullScreen?"退出全屏":"全屏");
        var actions=Row(info,full);
        var heading=Pair(title.Pad(48,0,10,0),actions);
        var header=new Grid{Background=new LinearGradientBrush(Ink("#A0000000").Color,Colors.Transparent,90)};
        header.Children.Add(heading.Pad(12,10,12,26));
        header.Children.Add(close.LeftAlign().AtTop().Pad(12,10,0,0));
        controls.Children.Add(header.AtTop());
        var bar=Row();
        void Add(Button button)=>bar.Children.Add(button);
        if(allow){
            if(Tile.Versions.Count>1)Add(Btn(Photo.Subtitles?"带字幕":"无字幕",()=>{version=(version+1)%Tile.Versions.Count;Display(1);},
                "","ghost","切换同帧版本"));
            Add(Btn("",()=>Favorite?.Invoke(Photo),Tile.Favorite?"\uEB52":"\uEB51","ghost",Tile.Favorite?"取消收藏":"收藏"));
            if(playable)Add(Btn("",()=>Replay?.Invoke(Photo),"\uE768","ghost",Photo.ReplayLabel));
            Add(Btn("100%",Actual,"","ghost","原始像素"));
            Add(Btn("",()=>{actualPending=false;Fit();},"\uE9A6","ghost","适应窗口"));
            Add(Btn("",()=>More?.Invoke(Photo),"\uE712","ghost","更多操作"));
            controls.Children.Add(Ui.Panel(bar,Design.Sheet,5,"#D1333337").Center().AtBottom().Pad(8,0,8,16));
        }
        info.IsEnabled=allow;
        details.Text=allow?Photo.Details+"\n\n"+dimensions:"";
        void Arrow(int delta,string icon,string hint,HorizontalAlignment align)
        {
            if(index+delta<0||index+delta>=tiles.Count)return;
            var button=Btn("",()=>Step(delta),icon,"glass",hint);
            button.HorizontalAlignment=align;
            button.VerticalAlignment=VerticalAlignment.Center;
            controls.Children.Add(button.Pad(16,0,16,0));
        }
        Arrow(-1,"\uE76B","上一张",HorizontalAlignment.Left);
        Arrow(1,"\uE76C","下一张",HorizontalAlignment.Right);
        Wake();
    }

    void Step(int delta)
    {
        int at=index+delta;
        if(at<0||at>=tiles.Count)return;
        index=at;
        version=0;
        Display(delta);
    }

    void Reveal()
    {
        Focus();
        Display(0,true);
    }

    void Display(int direction,bool consent=false)
    {
        CancelLoad();
        stage.ReleaseMouseCapture();
        image.Source=null;
        dimensions="";
        status.Text="";
        hidden=blurred&&!consent;
        playable=false;
        reveal.Visibility=hidden?Visibility.Visible:Visibility.Collapsed;
        if(hidden)ToggleInfo(false);
        UpdateControls();
        if(hidden)return;
        bool original=version==0;
        if(!blurred&&original&&thumbnail(Tile.Id) is Image {Source:BitmapSource thumb}){
            ShowImage(thumb);
            Animate(direction);
        }
        loading=new();
        CurrentLoad=ReadAsync(Photo,direction,loading.Token);
    }

    async Task ReadAsync(GalleryPhoto photo,int direction,CancellationToken token)
    {
        try{
            await decoder.WaitAsync(token);
            (BitmapSource bitmap,string metadata,bool playable) result;
            try{
                result=await Task.Run(()=>{
                    string path=photo.Resolve();
                    using var file=File.OpenRead(path);
                    var bitmap=GalleryBitmap.Read(file).Pixels;
                    var metadata=$"{bitmap.PixelWidth} × {bitmap.PixelHeight}\n"+
                        $"{file.Length/1024d:N0} KB · {Path.GetExtension(path).TrimStart('.').ToUpperInvariant()}";
                    return (bitmap,metadata,photo.CanReplay&&(photo.VideoPath==null||File.Exists(photo.VideoPath)));
                },token);
            }finally{decoder.Release();}
            if(token.IsCancellationRequested)return;
            bool first=image.Source==null;
            playable=result.playable;
            dimensions=result.metadata;
            UpdateControls();
            details.Text=photo.Details+"\n\n"+dimensions;
            if(first){
                ShowImage(result.bitmap);
                if(!actualPending)Animate(direction);
            }else{
                // Keep a running thumbnail transition and any user zoom. Only
                // replace the pixels when the original arrives.
                image.Source=result.bitmap;
                image.Height=image.Width*result.bitmap.PixelHeight/result.bitmap.PixelWidth;
            }
            if(actualPending){
                actualPending=false;
                CenterOriginal(result.bitmap);
            }
        }catch(Exception){
            if(token.IsCancellationRequested)return;
            image.Source=null;
            var reason=photo.Inspect==null?GalleryPicture.Unreadable:await Task.Run(photo.Inspect);
            if(!token.IsCancellationRequested)status.Text=GalleryCommands.Explain(reason);
        }
    }

    void ShowImage(BitmapSource bitmap)
    {
        image.Source=bitmap;
        image.Width=bitmap.PixelWidth;
        image.Height=bitmap.PixelHeight;
        Fit();
    }

    void Animate(int direction)
    {
        if(!SystemParameters.ClientAreaAnimation)return;
        double fromX=offset.X+direction*45,fromY=offset.Y,fromZoom=zoom;
        if(direction==0&&TryBounds(out var bounds)){
            fromX=bounds.X;fromY=bounds.Y;
            fromZoom=Math.Min(bounds.Width/image.Width,bounds.Height/image.Height);
        }
        AnimateTo(fromX,fromY,fromZoom,offset.X,offset.Y,zoom);
        if(direction!=0){image.Opacity=.5;Fade(image,1,200);}
    }

    bool TryBounds(out Rect bounds)
    {
        bounds=Rect.Empty;
        if(blurred||thumbnail(Tile.Id) is not {ActualWidth:>0,ActualHeight:>0} cell||
            cell.FindCommonVisualAncestor(stage)==null)return false;
        bounds=cell.TransformToVisual(stage).TransformBounds(new(cell.RenderSize));
        return bounds.IntersectsWith(new(stage.RenderSize));
    }

    void AnimateTo(double x,double y,double z,double tx,double ty,double tz)
    {
        DoubleAnimation Ease(double from,double to)=>new(from,to,TimeSpan.FromMilliseconds(230)){
            DecelerationRatio=.84,FillBehavior=FillBehavior.Stop};
        Place(tx,ty,tz);
        offset.BeginAnimation(TranslateTransform.XProperty,Ease(x,tx));
        offset.BeginAnimation(TranslateTransform.YProperty,Ease(y,ty));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty,Ease(z,tz));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty,Ease(z,tz));
    }

    void Place(double x,double y,double z)
    {
        offset.BeginAnimation(TranslateTransform.XProperty,null);
        offset.BeginAnimation(TranslateTransform.YProperty,null);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty,null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty,null);
        scale.ScaleX=scale.ScaleY=zoom=z;
        offset.X=x;offset.Y=y;
    }

    void Fit()
    {
        if(image.Source==null)return;
        CenterImage(Math.Min(stage.ActualWidth/image.Width,stage.ActualHeight/image.Height));
    }

    void Actual()
    {
        // A thumbnail has no reliable original dimensions. Keep the current
        // view until this particular load can honor one pixel per device pixel.
        if(!CurrentLoad.IsCompleted){actualPending=true;return;}
        if(image.Source is BitmapSource bitmap)CenterOriginal(bitmap);
    }

    void CenterOriginal(BitmapSource bitmap)=>
        CenterImage(bitmap.PixelWidth/image.Width/(VisualTreeHelper.GetDpi(stage).DpiScaleX*Design.GetZoom(stage)));

    void CenterImage(double z)=>Place((stage.ActualWidth-image.Width*z)/2,(stage.ActualHeight-image.Height*z)/2,z);

    void MoveTo(double x,double y,double next)
    {
        static double Bound(double value,double view,double picture)=>view>=picture?(view-picture)/2:Math.Clamp(value,view-picture,0);
        Place(Bound(x,stage.ActualWidth,image.Width*next),Bound(y,stage.ActualHeight,image.Height*next),next);
    }

    void Wheel(object sender,MouseWheelEventArgs e)
    {
        actualPending=false;
        if(image.Source==null||zoom<=0)return;
        var p=e.GetPosition(stage);
        double fit=Math.Min(stage.ActualWidth/image.Width,stage.ActualHeight/image.Height);
        double actual=((BitmapSource)image.Source).PixelWidth/image.Width;
        double next=Math.Clamp(zoom*Math.Pow(1.18,e.Delta/120d),Math.Min(1,fit),Math.Max(actual*12,fit*4));
        MoveTo(p.X+(offset.X-p.X)*next/zoom,p.Y+(offset.Y-p.Y)*next/zoom,next);
        e.Handled=true;
        Wake();
    }

    void Down(object sender,MouseButtonEventArgs e)
    {
        if(e.ClickCount==2){ToggleFullScreen();return;}
        if(image.Source==null)return;
        drag=e.GetPosition(stage);
        stage.CaptureMouse();
        Focus();
    }

    void Pan(object sender,MouseEventArgs e)
    {
        if(drag is not Point last)return;
        actualPending=false;
        var current=e.GetPosition(stage);
        MoveTo(offset.X+current.X-last.X,offset.Y+current.Y-last.Y,zoom);
        drag=current;
    }

    void ToggleInfo()=>ToggleInfo(side.Visibility!=Visibility.Visible);
    void ToggleInfo(bool open)
    {
        side.Visibility=open?Visibility.Visible:Visibility.Collapsed;
        AdjustSide();
    }

    void AdjustSide()
    {
        side.Width=Math.Min(290,ActualWidth*.4);
        stage.Margin=controls.Margin=new(0,0,side.Visibility==Visibility.Visible?side.Width+18:0,0);
    }

    void Keys(object sender,KeyEventArgs e)
    {
        if(closing||disposed){e.Handled=true;return;}
        Wake();
        switch(e.Key){
            case Key.Left:Step(-1);break;
            case Key.Right:Step(1);break;
            case Key.Escape:
                if(IsFullScreen)ExitFullScreen();
                else if(side.Visibility==Visibility.Visible)ToggleInfo();
                else Close();
                break;
            default:return;
        }
        e.Handled=true;
    }

    void ToggleFullScreen()
    {
        IsFullScreen=!IsFullScreen;
        FullScreen?.Invoke(IsFullScreen);
        UpdateControls();
    }

    internal void ExitFullScreen(){if(IsFullScreen)ToggleFullScreen();}

    void Wake()
    {
        if(closing||disposed)return;
        idle.Stop();
        if(!controls.IsHitTestVisible){
            controls.IsHitTestVisible=true;
            Fade(controls,1);
        }
        idle.Start();
    }

    void Hide(object? sender,EventArgs args)
    {
        if(controls.IsMouseOver||controls.IsKeyboardFocusWithin||side.IsMouseOver)return;
        idle.Stop();
        controls.IsHitTestVisible=false;
        Fade(controls,0);
    }

    internal void Close()
    {
        if(closing||disposed)return;
        closing=true;
        CancelLoad();
        idle.Stop();
        ExitFullScreen();
        void Finish(){
            if(disposed)return;
            Dispose();
            Closed?.Invoke();
        }
        if(!ready||!SystemParameters.ClientAreaAnimation){Finish();return;}
        controls.IsHitTestVisible=stage.IsHitTestVisible=side.IsHitTestVisible=false;
        if(image.Source!=null&&TryBounds(out var cell))
            AnimateTo(offset.X,offset.Y,scale.ScaleX,cell.X,cell.Y,Math.Min(cell.Width/image.Width,cell.Height/image.Height));
        var fade=new DoubleAnimation(Opacity,0,TimeSpan.FromMilliseconds(230));
        fade.Completed+=(_,_)=>Finish();
        BeginAnimation(OpacityProperty,fade);
    }

    void CancelLoad()
    {
        actualPending=false;
        loading?.Cancel();
        loading?.Dispose();
        loading=null;
    }

    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        CancelLoad();
        idle.Stop();
        idle.Tick-=Hide;
        stage.ReleaseMouseCapture();
        image.Source=null;
        if(IsFullScreen){IsFullScreen=false;FullScreen?.Invoke(false);}
    }
}
