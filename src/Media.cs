using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using static AnimeDesk.Ui;

namespace AnimeDesk;
internal sealed partial class Shell
{

    const string MovieFilter="视频文件|*.mkv;*.mp4;*.avi;*.ts;*.webm;*.m2ts;*.mov;*.flv;*.m4v;*.wmv;*.mpg;*.mpeg;*.mts;*.vob;*.ogm;*.rmvb;*.3gp;*.mxf;*.m2v|所有文件|*.*";
    void SelectFiles(){
        var d=new OpenFileDialog{Title="导入本地视频",Multiselect=true,Filter=MovieFilter};
        if(d.ShowDialog(this)==true)_=Import(d.FileNames);
    }
    string? Folder(string text){
        var d=new OpenFolderDialog{Title=text};return d.ShowDialog(this)==true?d.FolderName:null;
    }
    void SelectFolder(){if(Folder("添加番剧文件夹") is string path)_=Import([path]);}
    CancellationTokenSource? cancelScan;
    readonly List<FileSystemWatcher> watchers=[];
    readonly DispatcherTimer watchDelay=new(){Interval=TimeSpan.FromSeconds(4)};
    readonly DispatcherTimer daily=new(){Interval=TimeSpan.FromHours(2)};
    int watchGen;
    bool watchDirty;
    void SetupTimers()
    {
        watchDelay.Tick+=(_,_)=>{
            watchDelay.Stop();
            if(!pref.WatchFolders||ending||state.Roots.Count==0)return;
            if(scanning||preparingChange){QueueScan();return;}
            if(!IsVisible&&!pref.BackgroundScan)return;
            watchDirty=false;_=Import(state.Roots.ToArray(),true);
        };
        daily.Tick+=(_,_)=>{
            if(ending)return;
            _=RunAutoBackup();
            if(pref.WatchFolders)QueueScan();
        };
        daily.Start();
    }
    void QueueScan(){watchDirty=true;watchDelay.Stop();watchDelay.Start();}
    void DisposeWatchers(){watchGen++;foreach(var watcher in watchers)watcher.Dispose();watchers.Clear();}
    async void ResetWatchers()
    {
        DisposeWatchers();if(!pref.WatchFolders||ending||App.Test)return;
        var gen=watchGen;
        foreach(var path in state.Roots.ToArray()){
            try{
                var watcher=await Task.Run(()=>{
                    var w=new FileSystemWatcher(path){IncludeSubdirectories=true,NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.LastWrite|NotifyFilters.Size};
                    void Changed(object? _,FileSystemEventArgs e){
                        if(MediaNames.IsVideo(e.FullPath) || e.ChangeType==WatcherChangeTypes.Renamed || e.ChangeType==WatcherChangeTypes.Deleted || e.ChangeType==WatcherChangeTypes.Created)
                            Dispatcher.InvokeAsync(()=>{if(gen==watchGen&&!ending)QueueScan();});
                    }
                    w.Created+=Changed;w.Renamed+=Changed;w.Deleted+=Changed;w.Changed+=Changed;
                    w.Error+=(_,_)=> Dispatcher.InvokeAsync(()=>{if(gen==watchGen&&!ending)QueueScan();});
                    try{w.EnableRaisingEvents=true;return w;}catch{w.Dispose();throw;}
                });
                if(gen!=watchGen||ending){watcher.Dispose();return;}watchers.Add(watcher);
            }catch(Exception){/* 本地档案保留。掉线根目录由下次重扫重新连接。 */}
        }
    }
    Task RescanLibraryAsync()=>Import([],rescan:true);
    async Task Import(string[] paths,bool auto=false,Season? link=null,bool rescan=false)
    {
        if(preparingChange||scanning){if(!auto)Toast("正在处理资料，请稍后再添加。");return;}
        if(!rescan&&paths.Length==0){if(!auto)SelectFolder();return;}
        scanning=true;using var cts=cancelScan=new();
        if(!auto){
            toastTimer.Stop();message.Visibility=Visibility.Visible;
            message.Child=Row(Txt("正在识别本地文件…",14,"#FFFFFF"),Btn("停止",cts.Cancel,"","ghost").Pad(8,0,0,0));
        }
        try{
            var scan=rescan ? await LibraryScanner.RescanAsync(state,cts.Token)
                            : await LibraryScanner.ScanAsync(state,paths,cts.Token);
            if(ending||cts.IsCancellationRequested)return;
            if(auto && link==null && LibraryScanner.Unchanged(state,scan)){
                ResetWatchers();
                return;
            }
            var known=state.Seasons.ToDictionary(s=>s.Id,s=>s.Episodes.Sum(e=>e.Files.Count));
            var report=LibraryScanner.Apply(state,scan);
            if(link!=null){
                foreach(var pair in state.Seasons.ToArray()){
                    if(!Files(pair).Any(f=>paths.Contains(f.Path,StringComparer.OrdinalIgnoreCase)))continue;
                    foreach(var e in pair.Episodes.ToArray())
                        foreach(var f in e.Files.Where(f=>paths.Contains(f.Path,StringComparer.OrdinalIgnoreCase)).ToArray())
                            LibraryScanner.Reassign(state,f,link.Series,link.Number,e.Number,e.Kind,target:link);
                    if(!known.ContainsKey(pair.Id))RemoveEmpty(pair,link);
                }
            }
            var added=state.Seasons.Where(s=>!known.ContainsKey(s.Id)||s.Episodes.Sum(e=>e.Files.Count)>known[s.Id]).ToList();
            Save(); ResetWatchers();
            if(!auto){
                if(link!=null)OpenDetail(link);
                else if(page=="首页"||page==Library){query="";shelfLimit=0;pref.Filters.Clear();Navigate(Library);}
                else Render(true);
                Toast(report);
            }else if(IsVisible && page!="设置"&&page!="发现"&&tab!="我的评价"&&Keyboard.FocusedElement is not TextBox)Render(true);
            if(added.Count>0&&(!App.Test||hub.EnableImportTests)){
                WarmSearch(added);
                if(known.Count==0)_=RunAutoBackup();
                _=hub.OnImportedAsync(added,invite:!auto&&!rescan&&link==null);
            }
        }catch(OperationCanceledException){Toast("已停止扫描");}catch(Exception e){Toast("扫描未完成。"+e.Message);}
        finally{cancelScan=null;scanning=false;}
    }
    void RemoveEmpty(Season s,Season? keep)
    {
        if(s!=keep&&s.Episodes.Count==0&&s.BangumiId==0&&s.Status=="未标记"&&!s.Favorite&&s.Rating==0&&s.Review==""&&s.Draft==""&&!s.DraftActive&&s.Tags.Count+s.Collections.Count+s.Locked.Count==0&&s.Cover==""&&s.Background==""&&!state.History.Any(h=>h.SeasonId==s.Id)&&!state.Captures.Any(c=>c.SeasonId==s.Id))
            state.Seasons.Remove(s);
    }
    void LinkFile(Season s)
    {
        if(player!=null){Toast("请先关闭播放窗口，再调整视频归属。");return;}
        var d=new OpenFileDialog{Filter=MovieFilter,Title="选择要关联到本季度的视频",Multiselect=true};
        if(d.ShowDialog(this)==true&&Confirm($"将 {d.FileNames.Length} 个文件关联到 {SeasonLabel(s)}？已有文件会随归属一起移动，视频本身不会更改。")){
            WithSnapshot(()=>_=Import(d.FileNames,false,s));
        }
    }
    void Play(Season s,Episode? selected=null,MediaFile? choice=null,double? at=null,bool silent=false)
    {
        if(preparingChange)return;
        var intent=++playbackIntent;
        if(player!=null){player.Activate();return;}
        var ep=selected??Next(s);
        if(ep==null){Toast("没有可播放的视频，请先关联或检查磁盘。");return;}
        if(selected==null)choice??=ResumeCut(ep);
        var entries=s.Episodes.Where(x=>x.Kind==ep.Kind)
            .OrderBy(x=>x.Number).Select(e=>(e,f:e==ep?choice??Best(e):QueueCut(e)))
            .Where(x=>x.f is {Problem:""} && (!x.f.Pending||x.e==ep)).Select(x=>(x.e,f:x.f!)).ToList();
        var index=entries.FindIndex(x=>x.e==ep);
        if(index<0){Toast(choice?.Problem??"本地视频文件不存在");return;}
        // Validate once on first use, before creating a session or changing progress.
        if(!LocalPlayerCore.IsLoaded){
            var target=entries[index].f;
            var path=target.Path;
            var fingerprint=target.Fingerprint;
            var pending=target.Pending;
            bool Current()=>intent==playbackIntent&&!ending&&!restore&&player==null&&IsVisible&&
                WindowState!=WindowState.Minimized&&!Dispatcher.HasShutdownStarted&&
                state.Seasons.Contains(s)&&s.Episodes.Contains(ep)&&ep.Files.Contains(target)&&
                target.Problem==""&&target.Path==path&&target.Fingerprint==fingerprint&&target.Pending==pending;
            async Task PrepareAndPlay(){
                try{
                    var loading=LocalPlayerCore.LoadAsync();
                    if(!loading.IsCompleted&&await Task.WhenAny(loading,Task.Delay(650))!=loading&&Current())
                        Toast("正在准备播放器…",1200);
                    var result=await loading;
                    if(!Current())return;
                    if(!result.Loaded){Toast(result.Error,5500);return;}
                    Play(s,ep,target,at,silent);
                }catch(Exception){if(!ending&&!restore&&player==null)Toast("暂时无法启动播放器，请重新打开 YumeCream 后再试。");}
            }
            _=PrepareAndPlay();
            return;
        }
        var items=entries.Select((x,i)=>new PlayerItem(x.f.Id,x.f.Path,s.Name,Label(x.e),
            AtEnd(x.f)?0:Math.Max(0,x.f.Position-5),
            ep.Kind=="正片" && !x.f.Pending && i+1<entries.Count && !entries[i+1].f.Pending && entries[i+1].e.Number==x.e.Number+1)).ToArray();
        var privacy=pref.Private;
        var sessions=new Dictionary<string,WatchSession>();
        var request=new PlayerRequest(items,index,App.Root,Local(Path.Combine("shots",s.Id)),privacy,at,s.Id,silent);
        var p=new PlayerWindow(request);
        p.Progress+=data=>{
            if(privacy||restore)return;
            var (episode,file)=entries.First(x=>x.f.Id==data.Item.Id);
            if(!sessions.TryGetValue(data.SessionId,out var session))sessions.Add(data.SessionId,session=new(){Id=data.SessionId});
            Watch.Update(state,s,episode,file,session,data.From,data.To,data.Duration,data.Elapsed);
            if(data.Position!=data.To)Watch.Update(state,s,episode,file,session,data.Position,data.Position,data.Duration,0);
            file.EndedNaturally=data.Ended;
            if(data.Flush){
                // Deleting a history entry during picture-in-picture must not
                // bring it back at the next five-second checkpoint.
                if(session.Seconds>0&&!state.History.Contains(session))Save();
                else db.SavePlayback(s,session);
            }
        };
        p.Captured+=data=>{
            var (episode,file)=entries.First(x=>x.f.Id==data.Item.Id);
            state.Captures.Add(new(){SeasonId=s.Id,EpisodeId=episode.Id,FileId=file.Id,Position=data.Position,Path=Path.GetRelativePath(App.Root,data.Path),Subtitles=data.Subtitles});
            Save();
        };
        p.ToggleCaptureFavorite=data=>{
            var path=Path.GetRelativePath(App.Root,data.Path);
            var shot=state.Captures.Single(c=>c.SeasonId==s.Id && c.FileId==data.Item.Id && c.Path==path);
            shot.Favorite=!shot.Favorite;
            try{Save();return shot.Favorite;}
            catch{shot.Favorite=!shot.Favorite;throw;}
        };
        p.PictureInPictureChanged+=active=>{if(ending)return;if(active){Show();Render(true);}else Hide();};
        p.Closed+=(_,_)=>{
            player=null;if(ending)return;
            try{Save();}
            catch(Exception ex){Toast("进度尚未写入磁盘，已保留在窗口中。请检查存储空间。"+ex.GetBaseException().Message);}
            finally{Show();Activate();Render(true);if(watchDirty)QueueScan();}
        };
        player=p;
        // A native initialization error can close the player inside Show().
        // In that case keep the library visible so the user can recover.
        try{p.Show();if(player==p){Hide();p.Activate();}}
        catch{player=null;Show();p.Close();throw;}
    }
    // A continuing episode keeps its own cut. For a fresh start, honour the default.
    static MediaFile? QueueCut(Episode episode) =>
        ResumeCut(episode) is {Position:>0} cut && !AtEnd(cut) ? cut : Best(episode);
    void External(Season s)
    {
        var f=Best(Next(s));if(f==null){Toast("没有可播放的视频");return;}
        if(pref.Private){Toast("外部播放器可能保留记录，请先退出隐私模式。");return;}
        if(!Confirm("仅向所选播放器传递本地文件路径。外部播放不记录进度，是否继续？"))return;
        if(!File.Exists(pref.External)&&!ChooseExternal())return;
        var pi=new ProcessStartInfo(pref.External){UseShellExecute=false};
        pi.ArgumentList.Add(f.Path);Process.Start(pi);
    }
    bool ChooseExternal(){
        var d=new OpenFileDialog{Title="选择你信任的本地播放器",Filter="播放器程序|*.exe"};
        if(d.ShowDialog(this)!=true)return false;pref.External=d.FileName;Save();return true;
    }
    void ManageFiles(Season? s,Episode? chosen=null)
    {
        var p=Stack();
        var win=Dialog(s==null?"待确认的文件":"文件与版本",p,690);
        if(s!=null)p.Children.Add(Btn("添加本季视频",()=>{win.Close();LinkFile(s);},"\uE710").LeftAlign().Pad(0,0,0,10));
        foreach(var season in s==null?state.Seasons.ToArray():new[]{s})
        foreach(var e in season.Episodes.OrderBy(e=>e.Number).Where(e=>chosen==null||chosen==e))
        foreach(var f in e.Files.Where(x=>s!=null||x.Pending)){
            var title=Txt($"{Label(e)}   {f.Resolution}   {f.Size/1048576d:0.#} MB    "+(e.PreferredFileId==f.Id?"默认版本":"")+f.Problem,14,"Text",true);
            var line=Stack(title,Txt(f.Path,13,"Muted",false,true).Pad(0,5,0,6));
            if(f.Pending)line.Children.Add(Txt(f.Reason,14,"Text",false,true).Pad(0,2,0,6));
            var row=new WrapPanel();
            void Add(string t,Action a){row.Children.Add(Btn(t,()=>{win.Close();a();}).Pad(0,4,5,0));}
            if(f.Problem=="")Add("播放",()=>Play(season,e,f));
            if(e.Files.Count>1)Add("设为默认",()=>{e.PreferredFileId=f.Id;Save();Render(true);});
            Add("调整归属",()=>{if(player==null)Correct(season,e,f);else Toast("请先关闭播放窗口。");});
            Add("定位文件",()=>{if(File.Exists(f.Path))Process.Start("explorer.exe","/select,\""+f.Path+"\"");else Toast("文件暂不可用");});
            Add("解除关联",()=>{if(player!=null){Toast("请先关闭播放窗口。");return;}if(Confirm("只解除档案与此视频的关联，硬盘文件不会删除。再次手动导入可恢复关联。"))WithSnapshot(()=>{LibraryScanner.Detach(state,f);Save();Render(true);});});
            line.Children.Add(row);p.Children.Add(Panel(line).Pad(0,0,0,9));
        }
        if(s==null&&p.Children.Count==0)p.Children.Add(Txt("没有需要确认的文件。",15,"Muted"));
        DialogFrame.ShowFlyout(win);
    }
    void Correct(Season s,Episode e,MediaFile f)
    {
        var series=Field(s.Series);var season=Field(s.Number.ToString());var num=Field(e.Number.ToString());
        var cat=Choice(Kinds,e.Kind);var bind=Check("记住此目录与集数偏移，用于以后导入",false);
        var batch=Check("同时调整此目录下已导入的同类视频",false);
        var form=Stack(Txt(f.Path,13,"Muted",false,true),Line("系列名",series),Line("第几季",season),Line("集号",num),Line("类型",cat),bind,batch);
        var win=Dialog("修正识别",form);
        form.Children.Add(Btn("预览并确认",()=>{
            if(!int.TryParse(season.Text,out var n)||n<0||!double.TryParse(num.Text,out var v)||v<0||!double.IsFinite(v)||series.Text.Trim().Length==0){Warn("请填写有效的名称、季度与集数。");return;}
            var path=Path.GetDirectoryName(f.Path);
            var from=MediaNames.Parse(f.Path);
            var group=batch.IsChecked==true?state.Seasons.SelectMany(x=>x.Episodes).Where(x=>x.Kind==e.Kind).SelectMany(x=>x.Files).Where(x=>string.Equals(Path.GetDirectoryName(x.Path),path,StringComparison.OrdinalIgnoreCase)).ToList():[f];
            var plan=group.Select(x=>(file:x,number:v+(MediaNames.Parse(x.Path).Number-from.Number))).ToList();
            if(plan.Any(x=>x.number<0)){Warn("新集数包含负值，请调整起始集数。");return;}
            if(!Confirm($"把 {plan.Count} 个文件归到 {series.Text} 第 {n} 季？\\n".Replace("\\n","\n")+string.Join("\n",plan.Take(8).Select(x=>Path.GetFileName(x.file.Path)+" → "+cat.SelectedItem+" "+x.number))+"\n同一集的不同文件将作为多版本保留。"))return;
            WithSnapshot(()=>{
                if(LibraryScanner.AmbiguousTarget(state,series.Text,n)){
                    Warn("有多个匹配的季度，请先区分系列名，或在目标季度中选择「添加本季视频」。");return;
                }
                foreach(var x in plan)LibraryScanner.Reassign(state,x.file,series.Text,n,x.number,(string)cat.SelectedItem,x.file==f&&bind.IsChecked==true);
                var dest=state.Seasons.First(x=>Files(x).Contains(f));RemoveEmpty(s,dest);Save();win.Close();OpenDetail(dest);
            },form);
        },"","primary").Pad(0,12,0,0));win.ShowDialog();
    }
}
