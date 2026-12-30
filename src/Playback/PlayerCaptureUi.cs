using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace AnimeDesk;

// Only the immediate WPF preview. It borrows the overlay and asks its owner
// to pause/return, without owning the player, a decoder, or a library.
internal sealed class PlayerCaptureUi : IDisposable
{
    readonly PlaybackOverlay ui;
    readonly CaptureSession session;
    readonly CapturePreview preview=new();
    readonly Action<string> notify;
    readonly Func<bool> pause;
    readonly Action<bool> returned;
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(3.5)};
    readonly List<(Button Button,RoutedEventHandler Click)> bindings=[];
    CancellationTokenSource? thumbnail;
    bool disposed;

    internal Func<PlayerCapture,bool>? ToggleFavorite { get; set; }
    internal bool Viewing=>preview.Open;
    internal bool Hovering=>ui.CaptureThumb.IsMouseOver;
    internal int PendingCount=>session.PendingCount;
    internal Task Drained {get;private set;}=Task.CompletedTask;
    internal void Retry()=>session.Retry();

    internal PlayerCaptureUi(PlaybackOverlay overlay,CaptureSession session,Action<string> notify,
        Func<bool> pause,Action<bool> returned)
    {
        ui=overlay;
        this.session=session;
        this.notify=notify;
        this.pause=pause;
        this.returned=returned;
        Bind(ui.CaptureThumb,OpenShot);
        Bind(ui.ShotClose,()=>Dismiss());
        Bind(ui.ShotVariant,SwitchVariant);
        Bind(ui.ShotCopy,CopyShot);
        Bind(ui.ShotSave,ExportShot);
        Bind(ui.ShotFavorite,FavoriteShot);
        ui.CaptureThumb.MouseEnter+=Hold;
        ui.CaptureThumb.MouseLeave+=Restart;
        ui.ShotViewer.MouseLeftButtonDown+=Backdrop;
        timer.Tick+=Fade;
        ui.Closed+=Closed;
    }

    internal void BindTools(Action<int> step,Action take,Action options)
    {
        Bind(ui.PrevFrameButton,()=>step(-1));
        Bind(ui.NextFrameButton,()=>step(1));
        Bind(ui.CaptureButton,take);
        Bind(ui.CaptureOptionsButton,options);
    }

    void Bind(Button button,Action action)
    {
        void Click(object sender,RoutedEventArgs args)=>action();
        button.Click+=Click;
        bindings.Add((button,Click));
    }

    internal void Hints(bool subtitles,Func<string,string> key)
    {
        string Hint(string text,string action)=>key(action) is {Length:>0} hint?text+"   "+hint:text;
        ui.PrevFrameButton.ToolTip=Hint("上一帧","上一帧");
        ui.NextFrameButton.ToolTip=Hint("下一帧","下一帧");
        ui.CaptureButton.ToolTip=Hint(subtitles?"截图 · 带字幕":"截图 · 无字幕","截图");
    }

    internal void Refresh(bool video,bool paused,bool alwaysShow)=>
        ui.SetCaptureState(video&&paused,video&&(paused||alwaysShow));

    void Closed(object? sender,EventArgs args)=>Dispose();

    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        Reset();
        timer.Tick-=Fade;
        foreach(var (button,click) in bindings)button.Click-=click;
        bindings.Clear();
        ui.CaptureThumb.MouseEnter-=Hold;
        ui.CaptureThumb.MouseLeave-=Restart;
        ui.ShotViewer.MouseLeftButtonDown-=Backdrop;
        ui.Closed-=Closed;
        ToggleFavorite=null;
    }

    internal void Reset()
    {
        session.Cancel();
        // Closing the overlay first can destroy an owned privacy prompt
        // without ending its WPF ShowDialog loop. Explicitly cancel it here.
        if(session.Private)
            foreach(var prompt in ui.OwnedWindows.OfType<Window>())DialogFrame.CancelDecision(prompt);
        preview.Reset();
        HideThumbnail();
        ClearViewer();
    }

    void ClearViewer()
    {
        ui.ShotViewer.Visibility=Visibility.Collapsed;
        ui.ShotImage.Source=null;
        ui.Header.IsEnabled=ui.Bar.IsEnabled=true;
    }

    void Hold(object sender,MouseEventArgs e)=>timer.Stop();
    void Restart(object sender,MouseEventArgs e){if(ui.CaptureThumb.IsVisible)timer.Start();}
    void Backdrop(object sender,MouseButtonEventArgs e)
    {
        if(e.OriginalSource==ui.ShotViewer)Dismiss();
        e.Handled=true;
    }

    internal void HideThumbnail()
    {
        timer.Stop();
        var old=thumbnail;
        thumbnail=null;
        old?.Cancel();
        old?.Dispose();
        ui.CaptureThumb.BeginAnimation(UIElement.OpacityProperty,null);
        ui.CaptureThumb.Visibility=Visibility.Collapsed;
        ui.ThumbImage.Source=null;
    }

    async void Fade(object? sender,EventArgs e)
    {
        timer.Stop();
        if(thumbnail==null || Hovering)return;
        var cancel=thumbnail.Token;
        Design.Fade(ui.CaptureThumb,0,155);
        try{
            if(SystemParameters.ClientAreaAnimation)await Task.Delay(165,cancel);
            if(!cancel.IsCancellationRequested)HideThumbnail();
        }catch(OperationCanceledException) when(cancel.IsCancellationRequested){}
    }

    bool Confirm(bool copy)=>DialogFrame.Confirm(ui,
        copy?"复制后图片会进入系统剪贴板，仍要继续吗？":"隐私播放不会记录观看进度，但确认截图会保存到本地并记入本季截图库，仍要继续吗？","隐私播放");

    internal async Task TakeAsync(CaptureSource source,CaptureMode mode,bool clipboard)
    {
        if(disposed||Viewing)return;
        var request=session.TakeAsync(source,mode,clipboard,Confirm,path=>Clipboard.SetImage(FrameImage.Read(path)));
        if(!request.IsCompleted)Drained=Drained.IsCompleted?request:Task.WhenAll(Drained,request);
        var shots=await request;
        if(disposed || source.Lifetime.IsCancellationRequested || shots.Count==0 || Viewing)return;
        HideThumbnail();
        preview.Replace(shots,session.NeedsRegistration);
        var shot=preview.Selected!;
        thumbnail=new();
        var cancel=thumbnail.Token;
        try{
            var small=await Task.Run(()=>FrameImage.Read(shot.Path,400),cancel);
            if(cancel.IsCancellationRequested)return;
            ui.ThumbImage.Source=small;
            ui.ThumbLabel.Text=session.NeedsRegistration(shot)?"点开重试登记":preview.HasPair?"已保存 2 张":shot.Subtitles?"已保存 · 带字幕":"已保存 · 无字幕";
            ui.CaptureThumb.Opacity=.08;
            ui.CaptureThumb.Visibility=Visibility.Visible;
            Design.Fade(ui.CaptureThumb,1,145);
            timer.Start();
        }catch(Exception){
            if(!cancel.IsCancellationRequested)notify(session.NeedsRegistration(shot)?"图片已保存，可在截图菜单重试登记":"截图已保存，可在「我的截图」查看");
        }
    }

    void OpenShot()
    {
        if(Viewing || preview.Selected is not {} shot || !Display(shot))return;
        preview.Show(pause());
        HideThumbnail();
        ui.Preview.Visibility=Visibility.Collapsed;
        ui.Header.IsEnabled=ui.Bar.IsEnabled=false;
        ui.ShotViewer.Visibility=Visibility.Visible;
        Design.RevealContent(ui.ShotViewer);
        ui.ShotClose.Focus();
    }

    void SwitchVariant()
    {
        if(preview.Other is {} other && Display(other))preview.SelectOther();
    }

    bool Display(PlayerCapture shot)
    {
        try{ui.ShotImage.Source=FrameImage.Read(shot.Path);}
        catch(Exception){notify("无法打开原图，请检查文件是否还在");return false;}
        ui.ShotVariant.Visibility=preview.HasPair?Visibility.Visible:Visibility.Collapsed;
        ui.ShotVariant.Content=shot.Subtitles?"看原画":"看字幕版";
        ui.ShotVariant.ToolTip=shot.Subtitles?"查看无字幕原图":"查看带字幕原图";
        ShowFavorite(shot);
        return true;
    }

    void ShowFavorite(PlayerCapture shot)
    {
        bool pending=session.NeedsRegistration(shot);
        ui.ShotFavorite.Content=pending?"重试登记":preview.Starred(shot)?"已收藏":"收藏";
        ui.ShotFavorite.IsEnabled=pending||ToggleFavorite!=null;
    }

    internal bool Dismiss()
    {
        if(!Viewing)return false;
        ClearViewer();
        returned(preview.Dismiss());
        ui.PlayButton.Focus();
        return true;
    }

    internal bool HandleKey(KeyEventArgs e)
    {
        if(!Viewing)return false;
        if(e.Key is Key.Tab or Key.Enter or Key.Space)return true;
        e.Handled=true;
        if(e.IsRepeat)return true;
        if(e.Key is Key.Left or Key.Right)SwitchVariant();
        else if(Keyboard.Modifiers==ModifierKeys.Control && e.Key==Key.C)CopyShot();
        return true;
    }

    void CopyShot()
    {
        if(ui.ShotImage.Source is not BitmapSource image)return;
        if(session.Private && !Confirm(true))return;
        if(!Viewing || ui.ShotImage.Source!=image)return;
        try{Clipboard.SetImage(image);notify("已复制原图");}
        catch(Exception){notify("剪贴板暂时不可用，请稍后再试");}
    }

    void FavoriteShot()
    {
        if(preview.Selected is not {} shot)return;
        if(session.NeedsRegistration(shot)){
            if(!File.Exists(shot.Path)){notify("截图文件已移走");return;}
            if(session.TryRegister(shot)){
                ShowFavorite(shot);
                notify("已登记到我的截图");
            }else notify("图片已保存，点开预览可重试登记");
            return;
        }
        if(ToggleFavorite==null)return;
        try{
            preview.SetFavorite(shot,ToggleFavorite(shot));
            ShowFavorite(shot);
        }catch(Exception){notify("收藏未保存，请在「我的截图」中重试");}
    }

    void ExportShot()
    {
        if(preview.Selected is not {} shot)return;
        var save=new SaveFileDialog{FileName=Path.GetFileName(shot.Path),DefaultExt=".png",Filter="PNG 图片|*.png",AddToRecent=!session.Private};
        try{
            if(save.ShowDialog(ui)!=true || !Viewing || preview.Selected!=shot)return;
            notify(CaptureExport.Copy(shot.Path,save.FileName)?"已另存原图":"原图已在这里");
        }catch(Exception){notify("未能另存原图，请检查文件和保存位置");}
    }

    internal void OpenFolder(string folder)
    {
        try{
            if(!Directory.Exists(folder)){
                if(session.Private){notify("本集还没有截图");return;}
                Directory.CreateDirectory(folder);
            }
            Process.Start(new ProcessStartInfo(folder){UseShellExecute=true});
        }catch(Exception){notify("无法打开截图文件夹");}
    }
}
