using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace AnimeDesk;

public sealed partial class PlayerWindow
{
    string _menu="", _binding="";
    bool _manualSubtitle;
    ulong _subGeneration;
    int _subReplies;
    readonly Queue<(string Path,string Codepage)> _pendingSubs=new();
    string? _pendingManual;
    static readonly Brush Selection = new SolidColorBrush(Color.FromArgb(38,255,255,255));
    public void OpenSettings() => Menu("播放设置",true);
    void ClosePanel()
    {
        _binding=_menu="";
        _ui.Panel.Visibility=Visibility.Collapsed;
        _ui.Options.Children.Clear();
        _ui.Toast.Margin=new Thickness(14,68,14,0);
        foreach(Button b in Buttons()) b.Background=Brushes.Transparent;
        ShowControls();
    }
    Button[] Buttons()=>[_ui.SubButton,_ui.AudioButton,_ui.ListButton,_ui.SpeedButton,_ui.OptionsButton,_ui.VolumeButton,_ui.CaptureOptionsButton];
    void PositionMenu()
    {
        var anchor=_menu switch
        {
            "字幕" or "字幕同步" or "大小与位置"=>_ui.SubButton,
            "音轨"=>_ui.AudioButton, "选集"=>_ui.ListButton,"倍速"=>_ui.SpeedButton,
            "截取画面"=>_ui.CaptureOptionsButton,"音量"=>_ui.VolumeButton,_=>_ui.OptionsButton
        };
        if(!anchor.IsVisible)anchor=_ui.OptionsButton;
        foreach(var b in Buttons())b.Background=b==anchor?Selection:Brushes.Transparent;
        double at=anchor.TranslatePoint(new Point(anchor.ActualWidth/2,0),_ui.Scene).X;
        double spare=Math.Max(0,_ui.Scene.ActualWidth-_ui.Panel.Width);
        double inset=Math.Min(18,spare/2);
        double right=Math.Clamp(_ui.Scene.ActualWidth-at-_ui.Panel.Width/2,inset,spare-inset);
        _ui.Panel.Margin=new Thickness(0,0,right,_ui.MenuBottom);
        // Leave two scrollable actions visible in very short windows, and
        // keep newly raised notices beside the menu when space permits.
        if(_ui.Options.Children.Count>0 && _ui.Options.Children[0] is SharpText heading)
            heading.Visibility=_ui.Panel.MaxHeight<135?Visibility.Collapsed:Visibility.Visible;
        _ui.Toast.Margin=new Thickness(14,68,spare-right>=190?right+_ui.Panel.Width+12:14,0);
    }
    void Menu(string title,bool force=false)
    {
        if(_closed)return;
        if(_mpv==null){Loaded+=(_,_)=>Dispatcher.InvokeAsync(OpenSettings);return;}
        if(_capture.Viewing)return;
        _capture.HideThumbnail();
        if(title==_menu && !force){ClosePanel();return;}
        var offset=_menu==title?_ui.PanelScroll.VerticalOffset:0;
        if(_menu!=title && _loaded && !_boost)_ui.Toast.Visibility=Visibility.Collapsed;
        ClosePanel();
        _menu=title;
        _ui.Panel.Visibility=Visibility.Visible;
        _ui.PanelScroll.ScrollToVerticalOffset(offset);
        string? parent=title switch{"字幕同步" or "大小与位置"=>"字幕","操作偏好" or "键盘快捷键" or "截图选项"=>"播放设置",_=>null};
        if(parent!=null) Row(title,()=>Menu(parent),close:false,back:true).FontSize=17;
        else Text(title,18);
        switch(title)
        {
            case "音量":
                Row(Core.Flag("mute")?"取消静音":"静音",()=>Core.Set("mute",_prefs.Muted=!Core.Flag("mute")));
                Range(_prefs.Volume,0,100,1,v=>Volume(v),"%");break;
            case "字幕":case "音轨":ShowTracks(title=="音轨");break;
            case "选集":
                for(int i=0;i<_request.Items.Count;i++)
                {
                    int index=i;
                    Row(_request.Items[index].EpisodeLabel,()=>Play(index),i==_index);
                }
                if(offset==0 && _index>3)_ui.PanelScroll.ScrollToVerticalOffset((_index-2)*38);
                break;
            case "倍速":
                Range(_speed,.25,4,.05,v=>SetSpeed(v)," ×");
                foreach(double d in new[]{.5,.75,1,1.25,1.5,1.75,2,2.5,3})
                    Row($"{d:0.##} 倍速",()=>SetSpeed(d),_speed==d);
                break;
            case "字幕同步":
                Text(Math.Abs(_track.Delay)<.01?"正常":$"{(_track.Delay>0?"晚":"早")} {Math.Abs(_track.Delay):0.0} 秒");
                void Delay(double newDelay){Core.Set("sub-delay",_track.Delay=Math.Round(newDelay,1));Menu(title,true);}
                Row("早一点    − 0.1 秒",()=>Delay(_track.Delay-.1),close:false);
                Row("晚一点    + 0.1 秒",()=>Delay(_track.Delay+.1),close:false);
                Row("恢复默认",()=>Delay(0),close:false);
                break;
            case "大小与位置":
                Text("字幕大小");
                Range(_track.Scale,.5,2.5,.05,v=>Core.Set("sub-scale",_track.Scale=v)," ×");
                Text("位置　从顶部到底部");
                Range(_track.Position,0,100,1,v=>Core.Set("sub-pos",_track.Position=v),"%");
                Text("特效字幕可能有固定位置。调整样式可能影响原有排版。",12);
                Row("恢复默认",()=>{Core.Set("sub-scale",_track.Scale=1); Core.Set("sub-pos",_track.Position=100);Menu(title,true);},close:false);
                break;
            case "操作偏好":
                Toggle("单击播放或暂停",()=>_prefs.MousePause,v=>_prefs.MousePause=v);
                Toggle("双击全屏",()=>_prefs.MouseFull,v=>_prefs.MouseFull=v);
                Toggle("滚轮调节音量",()=>_prefs.WheelVolume,v=>_prefs.WheelVolume=v);
                Toggle("悬停预览画面",()=>_prefs.Preview,v=>_prefs.Preview=v);
                Text("快进与后退");
                Range(_prefs.Seek,1,60,1,v=>_prefs.Seek=(int)v," 秒");
                Text("按住快进键临时加速");
                Range(_prefs.Boost,1.25,4,.25,v=>_prefs.Boost=v," ×");
                Row("键盘快捷键",()=>Menu("键盘快捷键"),next:true);break;
            case "键盘快捷键":
                Row("恢复默认快捷键",()=>{_prefs.Keys=PlayerPrefs.DefaultKeys();CaptureHints();Menu(title,true);},close:false);
                foreach(var key in _prefs.Keys)
                    Row(key.Key=="画中画"?"摸鱼小窗":key.Key,()=>{_binding=key.Key;Notify("按下新快捷键，Esc 取消",5);},close:false,hint:ReadableKey(key.Value));
                break;
            case "截取画面":
                bool subtitles=CanCaptureSubtitles;
                Row("无字幕",()=>Capture(false,CaptureMode.Clean),hint:_prefs.ScreenshotSubs?null:"默认");
                Row("带字幕",()=>Capture(false,CaptureMode.Subtitles),hint:_prefs.ScreenshotSubs?"默认":null).IsEnabled=subtitles;
                Row("两种都保存",()=>Capture(false,CaptureMode.Both)).IsEnabled=subtitles;
                if(!subtitles)Text("没有独立字幕，画面内的文字会保留。",13);
                _ui.Options.Children.Add(new SoftBorder{Height=1,Margin=new Thickness(12,6,12,6),Background=Selection});
                Row("复制到剪贴板",()=>Capture(true),hint:_prefs.ScreenshotSubs&&subtitles?"带字幕":"无字幕");
                if(_capture.PendingCount>0)Row("重试登记截图",_capture.Retry,hint:_capture.PendingCount.ToString());
                Row("打开截图文件夹",()=>_capture.OpenFolder(CaptureFolder));
                break;
            case "截图选项":
                Toggle("播放时也显示截图按钮",()=>_prefs.AlwaysShowCapture,v=>{_prefs.AlwaysShowCapture=v;RefreshCaptureUi();SavePreferences();});
                Toggle("默认截图带字幕",()=>_prefs.ScreenshotSubs,v=>{_prefs.ScreenshotSubs=v;CaptureHints();SavePreferences();});
                Text("默认保存原分辨率 PNG。点相机旁的箭头，可单独选择本次截图方式。",13);
                Row("保存原分辨率截图",()=>Capture(false)).IsEnabled=_loaded&&_hasVideo;
                Row("复制到剪贴板",()=>Capture(true)).IsEnabled=_loaded&&_hasVideo;
                Row("打开截图文件夹",()=>_capture.OpenFolder(CaptureFolder));break;
            default:
                if(!_ui.AudioButton.IsVisible) Row("音轨",()=>Menu("音轨"),next:true);
                if(!_ui.SpeedButton.IsVisible)Row("倍速",()=>Menu("倍速"),next:true);
                if(!_ui.ListButton.IsVisible)Row("选集",()=>Menu("选集"),next:true);
                if(!_ui.VolumeButton.IsVisible)Row("音量",()=>Menu("音量"),next:true);
                Row("截图",()=>Menu("截图选项"),next:true);
                Row("摸鱼小窗",RequestMini);
                Row(_cinema?"退出影院":"影院模式",Cinema);
                Toggle("窗口置顶",()=>Topmost,v=>Topmost=v);
                Toggle("连续播放",()=>_prefs.AutoNext,v=>_prefs.AutoNext=v);
                Toggle("最小化时暂停",()=>_prefs.PauseMin,v=>_prefs.PauseMin=v);
                Toggle("播完退出全屏",()=>_prefs.ExitAtEnd,v=>_prefs.ExitAtEnd=v);
                Toggle("只用软件解码",()=>_prefs.Software,v=>{Core.Set("hwdec",v?"no":"auto");_prefs.Software=v;});
                Row("操作偏好",()=>Menu("操作偏好"),next:true);
                Row("键盘快捷键",()=>Menu("键盘快捷键"),next:true);
                var codec=Core.Get("hwdec-current");
                Text($"{Core.Get("width")} × {Core.Get("height")}   {Core.Get("video-format").ToUpperInvariant()}   {(codec is "" or "no"?"软件解码":"硬件解码")}",12);
                break;
        }
        PositionMenu();
    }
    void Text(string text,double size=14)
    {
        var label=new SharpText{Text=text,FontSize=size,
            LineHeight=Design.Leading(size,size<=16),TextWrapping=TextWrapping.Wrap,Foreground=Brushes.White,
            Opacity=size>16?1:.8,Margin=new Thickness(13,8,10,8)};
        Design.ApplyWeight(label,size,size>16);
        _ui.Options.Children.Add(label);
    }
    Button Row(string text,Action click,bool active=false,bool close=true,string? hint=null,bool back=false,bool next=false)
    {
        var row=new DockPanel();
        if(back||next){
            var arrow=new TextBlock{Text=back?"\uE76B":"\uE76C",FontFamily=Design.Icons,FontWeight=FontWeights.Normal,
                FontSize=12,Opacity=.78,VerticalAlignment=VerticalAlignment.Center,Margin=back?new(0,0,10,0):new(10,0,0,0)};
            DockPanel.SetDock(arrow,back?Dock.Left:Dock.Right);row.Children.Add(arrow);
        }
        if(hint!=null){
            var key=new SharpText{Text=hint,FontSize=13,Opacity=.75,Margin=new(12,0,0,0),VerticalAlignment=VerticalAlignment.Center};
            DockPanel.SetDock(key,Dock.Right);row.Children.Add(key);
        }
        if(active)
        {
            var check=new TextBlock{Text="\uE73E",FontFamily=Design.Icons,FontWeight=FontWeights.Normal,Margin=new Thickness(6,0,0,0),VerticalAlignment=VerticalAlignment.Center};
            DockPanel.SetDock(check,Dock.Right);row.Children.Add(check);
        }
        var label=new SharpText{Text=text,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
        Design.ApplyWeight(label,14,active);
        row.Children.Add(label);
        var button=new Button{Content=row,HorizontalContentAlignment=HorizontalAlignment.Stretch,MinHeight=36,
            Margin=new(0,1,0,1),Background=active?Selection:Brushes.Transparent};
        AutomationProperties.SetName(button,text);
        button.Click+=(_,_)=>{if(close)ClosePanel();click();};
        _ui.Options.Children.Add(button);
        return button;
    }
    void Toggle(string text,Func<bool> get,Action<bool> set)
    {
        Row(text,()=>{set(!get());Menu(_menu,true);},get(),false);
    }
    void Range(double start,double min,double max,double step,Action<double> change,string suffix)
    {
        var row=new DockPanel{Margin=new Thickness(12,4,10,8)};
        var value=new SharpText{Foreground=Brushes.White,Width=70,VerticalAlignment=VerticalAlignment.Center,TextAlignment=TextAlignment.Right,Text=start.ToString("0.##")+suffix};
        DockPanel.SetDock(value,Dock.Right);row.Children.Add(value);
        var slider=new Slider{Minimum=min,Maximum=max,TickFrequency=step,IsSnapToTickEnabled=true,Value=start,IsMoveToPointEnabled=true};
        slider.ValueChanged+=(_,_)=>{double x=Math.Round(slider.Value,2);value.Text=x.ToString("0.##")+suffix;change(x);};
        row.Children.Add(slider);_ui.Options.Children.Add(row);
    }
    static string ReadableKey(string key) => string.Join(" + ",key.Split('+').Select(k=>k switch
    {
        "Space"=>"空格", "Left"=>"←", "Right"=>"→", "Up"=>"↑", "Down"=>"↓",
        "Back"=>"退格", "Return"=>"回车", "OemOpenBrackets" or "Oem4"=>"[",
        "OemCloseBrackets" or "Oem6"=>"]", "OemPlus"=>"=", "OemMinus"=>"-",
        "OemPeriod"=>".", "OemComma"=>",", "OemQuestion" or "Oem2"=>"/",
        _ when k.Length==2 && k[0]=='D' && char.IsDigit(k[1]) => k[1..],
        _=>k
    }));
    void BindKey(KeyEventArgs e)
    {
        e.Handled=true;
        if(e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.System or Key.Tab || e.IsRepeat)return;
        var key=KeyText(e);
        if(key is "Ctrl+K" or "Ctrl+O" || _prefs.Keys.Any(x=>x.Key!=_binding && x.Value==key))
        {Notify("快捷键已占用，请选择其它按键");return;}
        _prefs.Keys[_binding]=key;CaptureHints();
        _binding="";Menu("键盘快捷键",true);Notify("已更新快捷键");
    }

    List<MpvTrack> Tracks(bool audio)
    {
        var list=new List<MpvTrack>();
        int n=(int)Core.Number("track-list/count");
        for(int i=0;i<n;i++)
        {
            string property(string name)=>Core.Get($"track-list/{i}/{name}");
            if(property("type")!=(audio?"audio":"sub") || !int.TryParse(property("id"),out var id))continue;
            list.Add(new(id,property("lang"),property("title"),property("codec"),property("external-filename"),property("forced")=="yes"));
        }
        return list;
    }
    void SelectPreferred(bool audio)
    {
        var pick=MpvTrack.Pick(Tracks(audio),audio?_track.Audio:_track.Subtitle,audio);
        if(pick!=null)Core.Set(audio?"aid":"sid",pick.Id);
        if(!audio) FitSubtitles();
    }
    async Task LoadSubtitles(string path,CancellationToken cancel)
    {
        try
        {
            var generation=_subGeneration;
            var sidecars=_handoff?.Sidecars??[];
            var files=await Task.Run(()=>{
                var paths=sidecars.Concat(SubtitleFiles.For(path,cancel)).Distinct(StringComparer.OrdinalIgnoreCase).Take(12);
                return paths.Select(file=>{
                    cancel.ThrowIfCancellationRequested();
                    return (Path:file,Codepage:SubtitleLanguage.DetectCodepage(file));
                }).ToArray();
            },cancel);
            if(cancel.IsCancellationRequested || !_loaded || generation!=_subGeneration)return;
            var existing=Tracks(false).Where(t=>t.External).Select(t=>t.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach(var file in files)
                if(existing.Add(file.Path))_pendingSubs.Enqueue(file);
            ContinueSubtitles();
        }
        catch(Exception) { /* An inaccessible sidecar folder must not interrupt the video. */ }
    }
    void ContinueSubtitles()
    {
        if(AfterSnapshot(ContinueSubtitles))return;
        // mpv checks Unicode first. A fallback can be shared until every command in the batch replies.
        while(_pendingSubs.Count>0){
            var codepage=_pendingSubs.FirstOrDefault(s=>s.Codepage.Length>0).Codepage??"auto";
            Core.Set("sub-codepage",codepage);
            while(_pendingSubs.TryPeek(out var sub) && (sub.Codepage.Length==0 || sub.Codepage==codepage)){
                _pendingSubs.Dequeue();
                if(Core.CommandAsync(_subGeneration,"sub-add",sub.Path,"auto")>=0)_subReplies++;
            }
            if(_subReplies>0)return;
        }
        if(_pendingManual is { } path){
            _pendingManual=null;
            AddSubtitle(path);
        }
        var resume=_handoff;
        _handoff=null;
        if(!_manualSubtitle){
            SelectPreferred(false);
            if(resume!=null){
                var track=Tracks(false).FirstOrDefault(t=>resume.Preferred.Length>0 &&
                    (t.External?string.Equals(t.File,resume.Preferred,StringComparison.OrdinalIgnoreCase):"@"+t.Id==resume.Preferred));
                if(track!=null)Core.Set("sid",track.Id);
                Core.Set("sub-visibility",!resume.SubHidden);
            }
        }
        if(_menu is "字幕" or "截取画面")Menu(_menu,true);
    }
    void AddSubtitle(string path)
    {
        if(_closed || _capture.Viewing || _load.IsCancellationRequested)return;
        if(AfterSnapshot(()=>AddSubtitle(path)))return;
        if(!_loaded){Notify("视频打开后可加载本地字幕");return;}
        if(!SubtitleFiles.IsSub(path) || !Path.IsPathFullyQualified(path)){Notify("请选择本地 SRT、ASS 或 SSA 字幕");return;}
        if(_subReplies>0){_pendingManual=path;return;}
        var existing=Tracks(false).FirstOrDefault(t=>string.Equals(t.File,path,StringComparison.OrdinalIgnoreCase));
        var codepage=SubtitleLanguage.DetectCodepage(path);
        Core.Set("sub-codepage",codepage.Length==0?"auto":codepage);
        // Explicit drag/pick means read the file again. mpv's sub-reload
        // removes the working track first, even if the new file is unreadable.
        if(Core.Command("sub-add",path,"select")<0){Notify("无法读取这份字幕");return;}
        if(existing!=null&&Core.Number("sid")!=existing.Id)
            Core.Command("sub-remove",MpvClient.F(existing.Id));
        ManualSubtitle();
        _track.SubtitleHidden=false;
        Core.Set("sub-visibility",true);
        _track.Subtitle=Tracks(false).FirstOrDefault(t=>t.Id.ToString()==Core.Get("sid"))?.Identity??"";
        FitSubtitles(); Notify("已加载字幕");
        if(_menu is "字幕" or "截取画面")Menu(_menu,true);
    }
    void ManualSubtitle()
    {
        // A newer track or visibility choice supersedes a delayed sub-add.
        _pendingManual=null;
        _manualSubtitle=true;
    }
    void ToggleSub()
    {
        if(AfterSnapshot(ToggleSub))return;
        var tracks=Tracks(false);
        if(tracks.Count==0){ Menu("字幕",true); return; }
        ManualSubtitle();
        bool on=!Core.Flag("sub-visibility") || Core.Get("sid")=="no";
        if(on && Core.Get("sid")=="no") Core.Set("sid",(MpvTrack.Pick(tracks,_track.Subtitle,false)??tracks[0]).Id);
        Core.Set("sub-visibility",on);
        _track.SubtitleHidden=!on;
        // Toggling visibility does not pin an automatically chosen language for the season.
        if(on) FitSubtitles();
        Notify(on?"已显示字幕":"已关闭字幕");
        if(_menu is "字幕" or "截取画面")Menu(_menu,true);
    }
    void ShowTracks(bool audio)
    {
        if(!_loaded)
        {
            Text(_opening?"视频正在打开…":"打开视频后可选择轨道");
            return;
        }
        var tracks=Tracks(audio);
        var prop=audio?"aid":"sid";
        bool on=audio || (Core.Flag("sub-visibility") && Core.Get("sid")!="no");
        var selected=Core.Get(prop);
        if(!audio)
        {
            void Disable(){
                if(AfterSnapshot(Disable))return;
                ManualSubtitle();_track.SubtitleHidden=true;Core.Set("sub-visibility",false);
            }
            Row("关闭字幕",Disable,!on);
            Row("加载本地字幕",()=>{
                var dialog=new OpenFileDialog{Filter="字幕文件|*.ass;*.ssa;*.srt",Title="选择本地字幕",AddToRecent=!_request.Private};
                var token=_load.Token;
                var index=_index;
                if(dialog.ShowDialog(_ui)==true && !_closed && !token.IsCancellationRequested && index==_index)
                    AddSubtitle(dialog.FileName);
            });
        }
        foreach(var t in tracks)
        {
            var title=t.External?Path.GetFileName(t.File):t.Title;
            var label=t.Label;
            if(string.IsNullOrWhiteSpace(label)) label=string.IsNullOrWhiteSpace(title)?(audio?"音轨 ":"字幕 ")+t.Id:title;
            else if(!string.IsNullOrWhiteSpace(title) && title!=label &&
                (!t.External || tracks.Count(x=>x.Label==t.Label)>1)) label+="　"+title;
            else if(tracks.Count(x=>x.Label==t.Label)>1) label+="　"+t.Id;
            var hint=audio?t.Codec.ToUpperInvariant():t.Origin+(t.Forced?" · 强制":"");
            void Select(){
                if(!audio&&AfterSnapshot(Select))return;
                Core.Set(prop,t.Id);
                if(audio)_track.Audio=t.Identity;
                else {ManualSubtitle();_track.Subtitle=t.Identity;_track.SubtitleHidden=false;Core.Set("sub-visibility",true);FitSubtitles();}
            }
            var option=Row(label,Select,on && selected==t.Id.ToString(),hint:hint);
            option.ToolTip=t.External?t.File:$"{label} {t.Codec}".Trim();
        }
        if(audio)
        {
            if(tracks.Count==0)Text("没有可用音轨");
            return;
        }
        if(tracks.Count==0)Text("没有独立字幕轨道。视频画面自带的文字无法关闭。",13);
        _ui.Options.Children.Add(new SoftBorder{Height=1,CornerRadius=new(.5),Margin=new Thickness(12,6,12,6),Background=Selection});
        Row("大小与位置",()=>Menu("大小与位置"),next:true);
        Row("字幕同步",()=>Menu("字幕同步"),next:true);
    }
}
