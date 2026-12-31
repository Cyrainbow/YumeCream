using System.IO;
using System.Windows;
using System.Windows.Threading;
using static AnimeDesk.PlaybackSelection;

namespace AnimeDesk;

// Shell owns WPF lifetimes and the asynchronous startup check. Selection,
// history, screenshot bookkeeping and mini events are independently testable.
internal sealed partial class Shell
{
    // Coalesce busy checkpoints across both renderers. Keep no detached row
    // snapshots: a later edit, removal, or rewatch must win before any retry.
    readonly DispatcherTimer checkpointRetry=new(DispatcherPriority.Background);
    void DeferPlayback()
    {
        if(ending||restore||checkpointRetry.IsEnabled)return;
        checkpointRetry.Interval=TimeSpan.FromMilliseconds(250);
        checkpointRetry.Start();
    }
    void RetryPlayback(object? sender,EventArgs args)
    {
        checkpointRetry.Stop();
        if(ending||restore)return;
        try{Save();return;}
        catch(Store.WriterBusy)when(checkpointRetry.Interval.TotalSeconds<4){
            checkpointRetry.Interval*=2;
            checkpointRetry.Start();
            return;
        }
        catch(Exception){Toast("进度尚未写入磁盘，已保留在窗口中。请检查存储空间。");}
    }

    // The host rechecks only the requested path, before and after the disk
    // read. Never carry a library-wide claim set across the asynchronous open.
    Task<IDisposable> AcquireVideo(PlaybackQueue queue,PlayerItem item,CancellationToken token,Func<bool>? sourceCurrent=null)=>
        queue.AcquireAsync(state,item,token,(file,ct)=>MediaContent.OpenForPlaybackAsync(state,file,ct),
            file=>!ending&&!restore&&!MediaPathClaims.IsConflicted(state,file)&&sourceCurrent?.Invoke()!=false);

    async Task ResumeOnStartup()
    {
        if(navigation.Intent!=0 || !IsActive)return;
        var allowNext=PlayerPrefs.Read(profile.Root).AutoNext;
        if(StartupTarget(state,allowNext) is not {} target)return;
        var (season,ep,file)=target;
        var (intent,path,signature)=(navigation.Intent,file.Path,file.Fingerprint);
        var safe=await LibraryScanner.CanResumeAsync(file);
        if(ending||restore||mini!=null||bossHidden||File.Exists(GuardFile)||!IsVisible||!IsActive||!IsEnabled||!pref.Resume||pref.Private||player!=null||intent!=navigation.Intent||
           !state.Seasons.Contains(season)||!season.Episodes.Contains(ep)||!ep.Files.Contains(file)||
           StartupTarget(state,allowNext)!=target)return;
        if(!safe||path!=file.Path||signature!=file.Fingerprint||file.Problem!=""||file.Pending){
            Toast("上次的视频已变化或暂时不可用，已保留观看进度。");return;
        }
        try{Play(season,ep,file);}catch(Exception ex){Toast("暂时无法续播。"+ex.GetBaseException().Message);}
    }

    void DetachPlayer(PlayerWindow owner)
    {
        if(player!=owner)return;
        player=null;
        closingPlayer=closingPlayer.IsCompleted?owner.ClosedTask:Task.WhenAll(closingPlayer,owner.ClosedTask);
    }

    void Play(Season s,Episode? selected=null,MediaFile? choice=null,double? at=null,bool silent=false,bool hold=false,bool startMuted=false,double rate=1,PlaybackPoint? resume=null,bool miniOnly=false,Func<bool>? sourceCurrent=null)
    {
        if(preparingChange||switchingPlayer||mini!=null||bossHidden)return;
        var intent=navigation.NextIntent();
        if(player!=null){player.Activate();return;}
        var queue=PlaybackQueue.Create(s,selected,choice,Label,out var error);
        if(queue==null){Toast(error);return;}
        // Validate once on first use, before creating a session or changing progress.
        if(!miniOnly&&!LocalPlayerCore.IsLoaded){
            var (ep,target)=queue.Start;
            var path=target.Path;
            var fingerprint=target.Fingerprint;
            var pending=target.Pending;
            bool CurrentRequest()=>intent==navigation.Intent&&!ending&&!restore&&player==null&&IsVisible&&
                WindowState!=WindowState.Minimized&&!Dispatcher.HasShutdownStarted;
            bool CurrentFile()=>state.Seasons.Contains(s)&&s.Episodes.Contains(ep)&&ep.Files.Contains(target)&&
                target.Problem==""&&target.Path==path&&target.Fingerprint==fingerprint&&target.Pending==pending;
            async Task PrepareAndPlay(){
                try{
                    var loading=LocalPlayerCore.LoadAsync();
                    if(!loading.IsCompleted&&await Task.WhenAny(loading,Task.Delay(650))!=loading&&CurrentRequest()&&CurrentFile())
                        Toast("正在准备播放器…",1200);
                    var result=await loading;
                    if(!CurrentRequest())return;
                    if(sourceCurrent?.Invoke()==false){Toast("历史来源已变化，请到番剧详情重新选择。");return;}
                    if(!CurrentFile())return;
                    if(!result.Loaded){Toast(result.Error,5500);return;}
                    Play(s,ep,target,at,silent,hold,startMuted,rate,resume,sourceCurrent:sourceCurrent);
                }catch(Exception){if(!ending&&!restore&&player==null)Toast("暂时无法启动播放器，请重新打开 YumeCream 后再试。");}
            }
            _=PrepareAndPlay();
            return;
        }
        string storageRoot=gallery.StorageRoot;
        string shots="";
        try{
            if(!miniOnly&&GalleryPaths.ValidPart(s.Id))shots=Path.Combine(GalleryPaths.Shots(profile.Root,storageRoot),s.Id);
        }catch(Exception ex)when(ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException){
            // An unavailable image volume should only disable capture for this launch.
        }
        var request=new PlayerRequest(queue.Items,queue.Index,profile.Root,shots,
            pref.Private,at,s.Id,silent,hold,startMuted,rate);
        var recorder=new WatchRecorder(state,queue,request.Private,resume,db.SavePlayback,Save);
        // Revalidate the history selection around the opening read only.
        // Once playback starts, seeking and changing episodes belong to the player.
        Task<IDisposable> Acquire(PlayerItem item,CancellationToken token)=>
            AcquireVideo(queue,item,token,item==queue.Items[queue.Index]?sourceCurrent:null);
        void Report(PlayerProgress data){
            if(restore)return;
            try{recorder.Report(data);}
            catch(Store.WriterBusy){DeferPlayback();}
        }
        void Reopen(PlaybackPoint point,string mode){
            if(s.Round!=queue.Round)throw new InvalidOperationException("已开始新一轮观看。");
            var entry=queue.Resolve(state,point)??throw new InvalidOperationException("视频归属已变化。");
            Play(s,entry.Episode,entry.File,point.Position,silent,mode=="pause",
                startMuted:mode=="mute"||(mode=="pause"&&point.Muted),rate:point.Rate,resume:point);
        }
        // The direct mini path never initializes an ordinary player, even on failure.
        if(miniOnly){EnterMini(null,request,s,Report,Reopen,Acquire);return;}
        var captures=new CaptureRegistry(state,queue,profile.Root,gallery,storageRoot);
        var p=new PlayerWindow(request,Acquire);
        void Ready(){
            p.MediaReady-=Ready;
            sourceCurrent=null;
            if(player==p&&!bossHidden&&!ending&&!switchingPlayer)miniPreferences.ClearGuard();
        }
        if(!hold&&!startMuted)p.MediaReady+=Ready;
        p.Progress+=Report;
        p.Captured+=captures.Register;
        p.ToggleCaptureFavorite=captures.ToggleFavorite;
        if(resume!=null)p.ResumeSubtitle(resume);
        p.MiniRequested+=()=>EnterMini(p,request,s,Report,Reopen,Acquire);
        bossReturn=Reopen;
        p.Closing+=(_,_)=>DetachPlayer(p);
        p.Closed+=(_,_)=>{
            if(bossReturn!=Reopen)return;
            bossReturn=null;
            if(ending||switchingPlayer||bossHidden)return;
            try{Save();}
            catch(Exception ex){Toast("进度尚未写入磁盘，已保留在窗口中。请检查存储空间。"+ex.GetBaseException().Message);}
            finally{Show();Activate();Render(true);folders.Resume();}
        };
        player=p;
        // A failed startup must not hide the library or release the mute guard.
        try{p.Show();if(player==p&&!p.StartFailed){Hide();p.Activate();}}
        catch{Show();p.Close();throw;}
    }
}
