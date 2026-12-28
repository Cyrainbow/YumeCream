using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace AnimeDesk;

public sealed partial class PlayerWindow
{
    // The shell owns the gallery; no database access is needed by the player.
    internal Func<PlayerCapture,bool>? ToggleCaptureFavorite { get; set; }
    readonly DispatcherTimer _thumbTimer=new(){Interval=TimeSpan.FromSeconds(3.5)};
    IReadOnlyList<PlayerCapture> _shots=[];
    readonly HashSet<string> _starredShots=new(StringComparer.OrdinalIgnoreCase);
    int _shotIndex;
    bool _resumeAfterPreview;
    int _thumbGeneration;

    void WireCaptureUi()
    {
        _ui.PrevFrameButton.Click+=(_,_)=>StepFrame(-1);
        _ui.NextFrameButton.Click+=(_,_)=>StepFrame(1);
        _ui.CaptureButton.Click+=(_,_)=>{ClosePanel();Capture(false);};
        _ui.CaptureOptionsButton.Click+=(_,_)=>Menu("截取画面");
        _ui.CaptureThumb.Click+=(_,_)=>OpenShot();
        _ui.CaptureThumb.MouseEnter+=(_,_)=>_thumbTimer.Stop();
        _ui.CaptureThumb.MouseLeave+=(_,_)=>{
            if(_ui.CaptureThumb.IsVisible)_thumbTimer.Start();
        };
        _thumbTimer.Tick+=(_,_)=>{
            _thumbTimer.Stop();
            if(_ui.CaptureThumb.IsMouseOver)return;
            _=FadeThumbnail(_thumbGeneration);
        };
        _ui.ShotClose.Click+=(_,_)=>DismissCaptureUi();
        _ui.ShotVariant.Click+=(_,_)=>SelectShot(1-_shotIndex);
        _ui.ShotCopy.Click+=(_,_)=>CopyShot();
        _ui.ShotSave.Click+=(_,_)=>ExportShot();
        _ui.ShotFavorite.Click+=(_,_)=>FavoriteShot();
        _ui.ShotViewer.MouseLeftButtonDown+=(_,e)=>{
            if(e.OriginalSource==_ui.ShotViewer)DismissCaptureUi();
            e.Handled=true;
        };
        _ui.Closed+=(_,_)=>ResetCaptureUi();
        CaptureHints();
    }

    void CaptureHints()
    {
        string Hint(string text,string action){
            var key=_prefs.Keys.GetValueOrDefault(action,"");
            return key==""?text:text+"   "+ReadableKey(key);
        }
        _ui.PrevFrameButton.ToolTip=Hint("上一帧","上一帧");
        _ui.NextFrameButton.ToolTip=Hint("下一帧","下一帧");
        _ui.CaptureButton.ToolTip=Hint(_prefs.ScreenshotSubs?"截图 · 带字幕":"截图 · 无字幕","截图");
    }

    void RefreshCaptureUi()
    {
        bool video=_loaded&&_hasVideo&&!_closed;
        _ui.SetCaptureState(video&&_paused,video&&(_paused||_prefs.AlwaysShowCapture));
    }

    void ResetCaptureUi()
    {
        _resumeAfterPreview=false;
        HideCaptureThumb();
        _ui.ShotViewer.Visibility=Visibility.Collapsed;
        _ui.ShotImage.Source=null;
        _ui.Header.IsEnabled=_ui.Bar.IsEnabled=true;
        _shots=[];
        _starredShots.Clear();
    }

    void HideCaptureThumb()
    {
        _thumbGeneration++;
        _thumbTimer.Stop();
        _ui.CaptureThumb.Visibility=Visibility.Collapsed;
        _ui.ThumbImage.Source=null;
    }

    async Task FadeThumbnail(int generation)
    {
        Design.Fade(_ui.CaptureThumb,0,155);
        if(SystemParameters.ClientAreaAnimation)await Task.Delay(165);
        if(generation==_thumbGeneration)HideCaptureThumb();
    }

    partial void ShowCapturePreview(IReadOnlyList<PlayerCapture> shots)
    {
        if(shots.Count==0 || _closed)return;
        HideCaptureThumb();
        _shots=shots;
        _starredShots.Clear();
        _shotIndex=Enumerable.Range(0,shots.Count).FirstOrDefault(i=>NeedsRegistration(shots[i]));
        _=LoadThumbnail(shots[_shotIndex],_thumbGeneration);
    }

    async Task LoadThumbnail(PlayerCapture shot,int generation)
    {
        try{
            var small=await Task.Run(()=>FrameImage.Read(shot.Path,400));
            if(_closed||generation!=_thumbGeneration||_ui.ShotViewer.IsVisible)return;
            _ui.ThumbImage.Source=small;
            _ui.ThumbLabel.Text=NeedsRegistration(shot)?"点开重试登记":_shots.Count>1?"已保存 2 张":shot.Subtitles?"已保存 · 带字幕":"已保存 · 无字幕";
            var button=_ui.CaptureThumb;
            button.BeginAnimation(UIElement.OpacityProperty,null);
            button.Opacity=.08;
            button.Visibility=Visibility.Visible;
            Design.Fade(button,1,145);
            _thumbTimer.Start();
        }catch(Exception){if(!_closed&&generation==_thumbGeneration)Notify(NeedsRegistration(shot)?"图片已保存，可在截图菜单重试登记":"截图已保存，可在「我的截图」查看");}
    }

    void OpenShot()
    {
        if(_closed||!_loaded||_shots.Count==0||_ui.ShotViewer.IsVisible)return;
        _mouseTimer.Stop();
        ClosePanel();
        if(!SelectShot(_shotIndex))return;
        _resumeAfterPreview=!_paused&&!_ended;
        if(_resumeAfterPreview)TogglePause();
        HideCaptureThumb();
        _ui.Preview.Visibility=Visibility.Collapsed;
        _ui.Header.IsEnabled=_ui.Bar.IsEnabled=false;
        _ui.ShotViewer.Visibility=Visibility.Visible;
        Design.RevealContent(_ui.ShotViewer);
        _ui.ShotClose.Focus();
    }

    bool SelectShot(int index)
    {
        if(index<0||index>=_shots.Count)return false;
        var shot=_shots[index];
        try {
            _ui.ShotImage.Source=FrameImage.Read(shot.Path);
        }catch(Exception){Notify("无法打开原图，请检查文件是否还在");return false;}
        _shotIndex=index;
        _ui.ShotVariant.Visibility=_shots.Count>1?Visibility.Visible:Visibility.Collapsed;
        _ui.ShotVariant.Content=shot.Subtitles?"看原画":"看字幕版";
        _ui.ShotVariant.ToolTip=shot.Subtitles?"查看无字幕原图":"查看带字幕原图";
        bool pending=NeedsRegistration(shot);
        _ui.ShotFavorite.Content=pending?"重试登记":_starredShots.Contains(shot.Path)?"已收藏":"收藏";
        _ui.ShotFavorite.IsEnabled=pending||ToggleCaptureFavorite!=null;
        return true;
    }

    bool DismissCaptureUi()
    {
        if(!_ui.ShotViewer.IsVisible)return false;
        _ui.ShotViewer.Visibility=Visibility.Collapsed;
        _ui.ShotImage.Source=null;
        _ui.Header.IsEnabled=_ui.Bar.IsEnabled=true;
        bool resume=_resumeAfterPreview;
        _resumeAfterPreview=false;
        if(resume&&!_closed&&_loaded&&_paused&&!_ended&&WindowState!=WindowState.Minimized)TogglePause();
        ShowControls();
        _ui.PlayButton.Focus();
        return true;
    }

    bool CaptureViewerKey(KeyEventArgs e)
    {
        if(!_ui.ShotViewer.IsVisible)return false;
        if(e.Key is Key.Tab or Key.Enter or Key.Space)return true;
        e.Handled=true;
        if(e.IsRepeat)return true;
        if(e.Key is Key.Left or Key.Right && _shots.Count>1)SelectShot(1-_shotIndex);
        else if(Keyboard.Modifiers==ModifierKeys.Control && e.Key==Key.C)CopyShot();
        return true;
    }

    void CopyShot()
    {
        if(_ui.ShotImage.Source is not BitmapSource image)return;
        if(_request.Private&&!DialogFrame.Confirm(_ui,"复制后图片会进入系统剪贴板，仍要继续吗？","隐私播放"))return;
        try{Clipboard.SetImage(image);Notify("已复制原图");}
        catch(Exception){Notify("剪贴板暂时不可用，请稍后再试");}
    }

    void FavoriteShot()
    {
        if(_shots.Count==0)return;
        var shot=_shots[_shotIndex];
        if(NeedsRegistration(shot)){
            if(!File.Exists(shot.Path)){Notify("截图文件已移走");return;}
            if(TryRegister(shot)){
                _ui.ShotFavorite.Content="收藏";
                _ui.ShotFavorite.IsEnabled=ToggleCaptureFavorite!=null;
                Notify("已登记到我的截图");
            }
            return;
        }
        if(ToggleCaptureFavorite==null)return;
        try{
            bool favorite=ToggleCaptureFavorite(shot);
            if(favorite)_starredShots.Add(shot.Path);else _starredShots.Remove(shot.Path);
            _ui.ShotFavorite.Content=favorite?"已收藏":"收藏";
        }catch(Exception){Notify("收藏未保存，请在「我的截图」中重试");}
    }

    void ExportShot()
    {
        if(_shots.Count==0)return;
        var source=_shots[_shotIndex].Path;
        var save=new SaveFileDialog{FileName=Path.GetFileName(source),DefaultExt=".png",Filter="PNG 图片|*.png",AddToRecent=!_request.Private};
        try{
            if(save.ShowDialog(_ui)!=true || _closed)return;
            Notify(CaptureExport.Copy(source,save.FileName)?"已另存原图":"原图已在这里");
        }catch(Exception){Notify("未能另存原图，请检查文件和保存位置");}
    }

    void OpenCaptureFolder()
    {
        try{
            var folder=CaptureFolder;
            if(!Directory.Exists(folder)){
                if(_request.Private){Notify("本集还没有截图");return;}
                Directory.CreateDirectory(folder);
            }
            Process.Start(new ProcessStartInfo(folder){UseShellExecute=true});
        }catch(Exception){Notify("无法打开截图文件夹");}
    }
}
