using System.IO;
using System.Windows;
using YumeCream.Mini;

namespace AnimeDesk;

internal sealed partial class Shell
{
    MiniSession? mini;
    MiniSettings miniOptions=new();
    bool switchingPlayer,bossHidden;
    Action<PlaybackPoint,string>? bossReturn;
    Action? resumeWindow;
    readonly MiniPreferences miniPreferences;
    string GuardFile=>miniPreferences.GuardFile;
    bool BlockAutoplay()
    {
        navigation.NextIntent();
        return miniPreferences.BlockAutoplay();
    }
    bool TryWriteMiniOptions(MiniSettings options)
    {
        try{miniPreferences.Write(options);return true;}
        catch(Exception){Toast("小窗设置未保存，请检查存储空间。");return false;}
    }
    PlaybackPoint? Detach(PlayerWindow owner)
    {
        switchingPlayer=true;
        try{
            try{return owner.SuspendForHandoff();}
            finally{
                if(player==owner)bossReturn=null;
                DetachPlayer(owner);
                owner.Close();
            }
        }catch(Exception){return null;}
        finally{switchingPlayer=false;}
    }
    async void EnterMini(PlayerWindow? owner,PlayerRequest request,Season season,
        Action<PlayerProgress> report,Action<PlaybackPoint,string> reopen,Func<PlayerItem,CancellationToken,Task<IDisposable>> acquire)
    {
        if(owner!=player||switchingPlayer||mini!=null||ending||bossHidden)return;
        // Stop sound before touching any settings files or waiting for disk flushes.
        var previousPlayer=owner!=null?Detach(owner):null;
        bool durable=BlockAutoplay();
        var prefs=PlayerPrefs.Read(profile.Root);
        var track=prefs.Seasons.GetValueOrDefault(season.Id)??new();
        var language=track.Subtitle.Split('|')[0];
        var point=owner!=null?previousPlayer:new PlaybackPoint(request.Index,
            request.StartSeconds??request.Items[request.Index].ResumeSeconds,true,request.Rate,"",
            track.SubtitleHidden,track.Delay,prefs.AutoNext,prefs.Software,[],request.Items[request.Index].Id,Guid.NewGuid().ToString("N"));
        int launchIntent=navigation.Intent;
        switchingPlayer=true;
        try{await closingPlayer;}
        finally{switchingPlayer=false;}
        if(ending||bossHidden||mini!=null)return;
        if(!durable||point==null||player!=null){
            Show();Toast("没有成功交接，播放已暂停。请检查本地存储。");
            return;
        }
        // A hide followed by show invalidates the original play intent even
        // before there is a child to receive either command.
        if(launchIntent!=navigation.Intent&&!miniOptions.ResumeOnShow)point=point with{Playing=false};
        using var handoff=new MiniHandoff(request.Items,point,request.Private,report,acquire);
        EnsureTray();
        Hide();
        string action="error";
        string returnMode="pause";
        string? openError=null;
        try{
            var session=mini=new MiniSession();
            RegisterMiniKeys();
            async Task OpenAsync()
            {
                MiniClip? clip;
                try{clip=await handoff.PrepareAsync(language,(path,token)=>SubtitleFiles.For(path,token));}
                catch(Exception ex){
                    if(!ending&&mini==session){
                        openError=ex is InvalidOperationException?ex.Message:"暂时无法核对视频，请稍后再试。";
                        session.Send(new("shutdown"));
                    }
                    return;
                }
                if(ending||mini!=session||clip==null)return;
                var settings=passUnavailable?miniOptions with {PassKey="按住 Ctrl 解锁"}:miniOptions;
                session.Send(new("open",clip,settings,bossHidden,UseMiSans:!profile.Test&&Design.UsesMiSans));
            }
            bool opened=false;
            void Receive(MiniEvent msg)
            {
                if(ending||session!=mini)return;
                if(msg.Kind=="ready"){
                    if(!opened){opened=true;_=OpenAsync();}
                    return;
                }
                if(handoff.Presentation(miniOptions,msg.Settings) is {} updated&&TryWriteMiniOptions(updated))
                    miniOptions=updated;
                if(msg.Kind=="boss"){BossHide();return;}
                if(handoff.Receive(msg,Environment.TickCount64,bossHidden))_=OpenAsync();
            }
            action=await session.ListenAsync(Receive);
            if(action=="return")returnMode=session.ReturnMode(miniOptions);
            if(openError!=null)action="error";
            if(handoff.SaveFailed&&!ending)Toast("部分观看进度未保存，请检查存储空间。");
        }
        catch(Exception){action="error";}
        finally{mini?.Dispose();mini=null;if(!ending)RegisterMiniKeys();}
        if(ending)return;
        if(action=="exit"||exitAfterHide){ExitQuietly();return;}
        if(bossHidden||action=="tray"){
            EnsureTray();
            resumeWindow=()=>ReturnToLibrary(season,action=="error",openError);
            return;
        }
        if(action=="return"){
            try{
                if(!LocalPlayerCore.IsLoaded){
                    int returnIntent=navigation.Intent;
                    var loaded=await LocalPlayerCore.LoadAsync();
                    if(ending||restore||player!=null||mini!=null||returnIntent!=navigation.Intent)return;
                    if(bossHidden){resumeWindow=()=>ReturnToLibrary(season,false);return;}
                    if(!loaded.Loaded)throw new InvalidOperationException();
                }
                if(!pref.ToTray)RemoveTray();
                reopen(handoff.Point,returnMode);
                if(player!=null)return;
            }catch(Exception){ /* Remain paused if the original file disappeared. */ }
            action="error";
        }
        ReturnToLibrary(season,action=="error",openError);
    }

    void ReturnToLibrary(Season season,bool failed,string? openError=null)
    {
        if(ending||bossHidden)return;
        if(!pref.ToTray)RemoveTray();
        Show();
        if(state.Seasons.Contains(season))OpenDetail(season);
        else Render(true);
        Activate();
        if(failed)Toast(openError??"小窗未能继续播放，已停止播放，没有切回有声模式。",5000);
        folders.Resume();
    }
}
