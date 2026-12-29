using System.Windows;
using System.Windows.Controls;
using static AnimeDesk.Ui;

namespace AnimeDesk;
internal sealed partial class Shell
{

    void ConfirmRootMove(string root,string next)
    {
        string preview="";
        if(!TryCommit(()=>preview=LibraryScanner.PreviewRoot(state,root,next),dialog:true)||!Confirm(preview))return;
        WithSnapshot(()=>{
            if(!TryCommit(()=>mediaEdits.MoveRoot(root,next),dialog:true))return;
            ResetWatchers();Render();_=Import([next]);
        });
    }

    (Button smaller,SharpText value,Button larger,Button reset)? zoomControls;
    void SetPrivacy(bool enabled)
    {
        if(player!=null||mini!=null||switchingPlayer){
            Warn("请先关闭当前播放窗口，避免本次会话混入隐私记录。");Render(true);return;
        }
        if(TryCommit(()=>preferences.Privacy(enabled))){
            if(enabled)hub.Cancel();
            fontRetry.ConnectionChanged();
        }
        Render(true);
    }
    void RefreshZoomControl()
    {
        if(zoomControls is not { } controls)return;
        int percent=pref.UiZoomPercent;
        controls.value.Text=percent+"%";
        controls.smaller.IsEnabled=percent>80;
        controls.larger.IsEnabled=percent<150;
        controls.reset.IsEnabled=percent!=100;
    }
    FrameworkElement ZoomControl()
    {
        var minus=Btn("",()=>ChangeZoom(pref.UiZoomPercent-ZoomStep),"\uE738","plain","缩小界面");
        var plus=Btn("",()=>ChangeZoom(pref.UiZoomPercent+ZoomStep),"\uE710","plain","放大界面");
        var value=Txt("",14,"Text",true);
        value.TextAlignment=TextAlignment.Center;
        value.Width=60;
        var reset=Btn("还原",()=>ChangeZoom(100),"","plain","还原为 100%");
        var group=Panel(Row(minus,value,plus),Design.Field,1);
        zoomControls=(minus,value,plus,reset);
        RefreshZoomControl();
        return Row(group,reset.Pad(4,0,0,0));
    }

    FrameworkElement Preferences(out UIElement section)
    {
        var tabs=new WrapPanel();
        foreach(var k in new[]{"常规","外观与首页","媒体库","播放与字幕","网络与资料","数据与备份","关于"})
            tabs.Children.Add(Btn(k,()=>{if(settingsTab!=k){settingsTab=k;Render();}},"",k==settingsTab||k=="播放与字幕"&&settingsTab=="摸鱼小窗"?"selected":"plain").Pad(0,2,5,4));
        var cards=Stack();
        section=cards;
        var pageContent=Stack(TitleLine("设置"),tabs.Pad(0,0,0,18),cards);
        if(settingsTab=="网络与资料"){cards.Children.Add(hub.NetworkSettings());return pageContent;}
        void Refresh()=>Render();
        void Select(string tabName){settingsTab=tabName;Render();}
        void Failure(){Render(true);Toast("设置未能保存，已保留原值。");}
        var form=new SettingsForm(cards,()=>FlushEdits(),Failure);
        switch(settingsTab)
        {
            case "常规":
                GeneralSettingsView.Build(form,pref,profile.Test,v=>{if(v)EnsureTray();else RemoveTray();},SetPrivacy);
                break;
            case "外观与首页":
                collapseOption=Check("收起左侧导航",pref.Collapsed,SetRailCollapsed);
                var rows=new HomeRowSettings(pref,form.Change(pref.HomeRows,v=>pref.HomeRows=v,_=>Render()));
                string title=pref.Hero=="指定作品"?state.Seasons.Find(x=>x.Id==pref.HeroId)?.Name??"选择作品":"";
                void PickTitle()=>Choose("选择作品",state.Seasons.Select(s=>(SeasonLabel(s),
                    (Action)(()=>form.Change(pref.HeroId,x=>pref.HeroId=x,_=>Render())(s.Id)))));
                void PickImage(){
                    var path=NewImage();
                    if(path!=null&&CommitImage(path,preferences.HomeImage))Toast("已设置首页图片");
                }
                void Reset(){
                    if(!TryCommit(preferences.ResetAppearance))return;
                    ApplyZoom(pref.UiZoomPercent);Palette(pref.Theme);Render();
                }
                AppearanceSettingsView.Build(form,pref,rows,ZoomControl(),collapseOption,title,PickTitle,PickImage,Reset,Refresh);
                break;
            case "媒体库":
                LibrarySettingsView.Build(form,pref,state.Roots,state.FolderRules,SelectFolder,()=>_=RescanLibraryAsync(),
                    ()=>ManageFiles(null),ResetWatchers,MoveFolder,RemoveFolder,ForgetRule);
                break;
            case "播放与字幕":
                PlaybackSettingsView.Playback(form,pref,PlayerPrefs.Read(profile.Root).Keys["画中画"],
                    ()=>Select("摸鱼小窗"),()=>{if(ChooseExternal())Render();});
                break;
            case "摸鱼小窗":
                PlaybackSettingsView.Mini(form,miniOptions,()=>miniPreferences.Write(miniOptions),
                    ()=>Select("播放与字幕"),MiniBinding,bossUnavailable);
                break;
            case "数据与备份":
                var backupView=new BackupSettingsView(this,backups,
                    ()=>!ending&&!restore&&!scanning&&!preparingChange&&player==null&&mini==null&&!switchingPlayer&&ActiveFlyout==null,
                    ()=>navigation.Intent,
                    ()=>{navigation.NextIntent();hub.Cancel();},()=>{forceQuit=true;Close();},Toast);
                void ChangeFolder(string path){if(TryCommit(()=>preferences.BackupFolder(path)))Render();}
                backupView.Build(form,BackupDirectory(),()=>{
                    if(Folder("选择自动备份位置") is string path)ChangeFolder(path);
                },()=>ChangeFolder(""),path=>Store.Export(state,path));
                break;
            default:
                new FontSettingsView(this,profile,pref,fontRetry,file=>MiSansSetup.Show(this,pref,fontRetry,file),
                    link=>MiSansSetup.Open(link,this),()=>Render(true),Toast).Build(form,ApplicationLogo(42));
                break;
        }
        return pageContent;
    }

    void MoveFolder(string root)
    {
        if(scanning){Toast("请等本轮扫描结束。");return;}
        if(Folder("选择移动后的文件夹") is string next)ConfirmRootMove(root,next);
    }
    void RemoveFolder(string root)
    {
        if(scanning){Toast("请等本轮扫描结束。");return;}
        if(!Confirm("停止监控这个文件夹？")||!TryCommit(()=>mediaEdits.RemoveRoot(root)))return;
        ResetWatchers();Render();
    }
    void ForgetRule(string folder)
    {
        if(scanning){Toast("请等本轮扫描结束。");return;}
        if(TryCommit(()=>mediaEdits.Unbind(folder)))Render();
    }
}
