using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using static AnimeDesk.Ui;

namespace AnimeDesk;

// A dialog borrows a catalog projection for one interaction. Disk work
// operates on snapshots, then the archive revalidates the affected rows.
internal sealed class GalleryCommands(GalleryArchive archive,GalleryFiles files,GalleryDialogs dialogs,
    Func<GalleryItem,string> resolve,Func<bool> canWrite,Func<bool> privacy,
    Func<IReadOnlyList<GallerySource>> sources,Action<GalleryItem> play,Action<GalleryItem,bool> artwork)
{
    const string Types="图片|*.png;*.jpg;*.jpeg;*.bmp";
    readonly GallerySharing share=new(archive,resolve,privacy,dialogs.Notify);
    CancellationTokenSource? operation;
    int menuIntent;
    internal GalleryPicture Inspect(GalleryItem item)=>files.Inspect(item);

    internal static string Explain(GalleryPicture state)=>state switch{
        GalleryPicture.Damaged=>"图片已损坏，可以从更多操作中重新定位原图。",
        GalleryPicture.Missing=>"图片已失联，可以从更多操作中重新定位原图。",
        GalleryPicture.Offline=>"图片磁盘未连接，请连接后重试。",
        GalleryPicture.Locked=>"图片正被占用，请稍后重试。",
        GalleryPicture.Denied=>"没有读取图片的权限，请检查访问权限。",
        _=>"图片暂时无法读取，请检查磁盘后重试。"
    };
    internal event Action? Changed,Imported;
    internal event Action<bool>? Activity;
    internal bool Busy=>operation!=null;
    internal void Cancel()=>operation?.Cancel();
    internal bool RecoveryPending=>files.RecoveryPending;
    internal const string RetainedCopyNotice="原图已核验。残缺副本和 .review 记录已保留，可继续使用图库。";
    internal void Recover(CancellationToken token)=>_=Run(async t=>{
        GalleryRecoveryResult result;
        try{result=await files.RecoverAsync();}
        catch(GalleryDetachedReview review){
            if(t.IsCancellationRequested||!DialogFrame.Confirm(null,
                $"有 {review.Count} 张截图已没有档案登记。将保留现有原图和安全副本，留下核对记录，不重建登记。继续恢复其余截图吗？",
                "核对上次删除")||t.IsCancellationRequested)return;
            result=await files.RecoverAsync(review);
        }
        if(!t.IsCancellationRequested)dialogs.Notify(result switch{
            GalleryRecoveryResult.PartialCopyRetained=>RetainedCopyNotice,
            GalleryRecoveryResult.DetachedRetained=>"未登记的图片已保留，请按资料目录中的 .review 记录核对原图和 .recover 副本。",
            _=>"已核对上次删除的图片"
        });
    },"",token);

    void Error(Exception ex)
    {
        var message=ex switch {
            InvalidOperationException or ArgumentException or IOException or InvalidDataException
                when ex.Message.Length<120&&!privacy()=>ex.Message,
            _=>"操作未完成，请检查文件、权限和剩余空间。"
        };
        dialogs.Notify(message);
    }
    internal bool Save(Action edit)
    {
        try{edit();return true;}
        catch(Exception ex){Error(ex);return false;}
    }
    void Change(Action edit){if(!Busy&&Save(edit))Changed?.Invoke();}
    async Task Run(Func<CancellationToken,Task> action,string success,CancellationToken lifetime,bool imported=false)
    {
        if(lifetime.IsCancellationRequested||Busy)return;
        if(!canWrite()){dialogs.Notify("请等待备份或片库操作完成后再试。");return;}
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        operation=stop;
        Activity?.Invoke(true);
        bool done=false;
        try{await action(stop.Token);done=true;}
        catch(GalleryCleanupPending ex){
            if(!lifetime.IsCancellationRequested){Changed?.Invoke();dialogs.Notify(ex.Message);}
        }
        catch(OperationCanceledException){if(!lifetime.IsCancellationRequested)dialogs.Notify("操作已取消");}
        catch(Exception ex){if(!lifetime.IsCancellationRequested)Error(ex);}
        finally{operation=null;Activity?.Invoke(false);}
        if(lifetime.IsCancellationRequested||!done)return;
        if(imported)Imported?.Invoke();else Changed?.Invoke();
        if(success!="")dialogs.Notify(success);
    }

    internal void Replay(GalleryItem item)=>play(item);
    internal void Star(IReadOnlyList<GalleryItem> items,bool favorite)=>Change(()=>archive.SetFavorite(items,favorite));
    internal void RemoveFromAlbum(IReadOnlyList<GalleryItem> items,string id)=>Change(()=>archive.SetAlbum(items,id,false));
    internal void AddToAlbum(IReadOnlyList<GalleryItem> items)
    {
        var options=new List<(string,Action)>();
        foreach(var album in archive.Albums)
            options.Add((album.Name,()=>Change(()=>archive.SetAlbum(items,album.Id,true))));
        options.Add(("新建相册",()=>{
            if(dialogs.AlbumName() is {} name)Change(()=>archive.CreateAlbum(name,items));
        }));
        dialogs.Menu("加入相册",options);
    }
    internal async void More(GalleryGroup group,GalleryItem item,string album,CancellationToken token,Func<bool>? current=null)
    {
        if(Busy||token.IsCancellationRequested)return;
        int intent=++menuIntent;
        var (status,playable)=await Task.Run(()=>(files.Inspect(item),group.CanReplay&&File.Exists(group.VideoPath)));
        if(token.IsCancellationRequested||Busy||intent!=menuIntent||current?.Invoke()==false)return;
        if(!archive.IsCurrent(item)){dialogs.Notify("图片已变化，请重新打开。");return;}
        var list=new List<(string,Action)>{
            (group.Favorite?"取消收藏":"收藏画面",()=>Star([item],!group.Favorite)),
            ("加入相册",()=>AddToAlbum([item]))
        };
        if(album!="")list.Add(("从相册移除",()=>RemoveFromAlbum([item],album)));
        if(status==GalleryPicture.Available){
            list.Add(("复制图片",()=>_ = share.Copy(item,token)));
            list.Add(("另存原图",()=>share.SaveAs(item)));
            list.Add(("在文件夹中显示",()=>Save(()=>share.Locate(item))));
            if(playable)list.Add((item.ReplayLabel,()=>Replay(item)));
            if(item.SeasonId!=""){
                list.Add(("设为本季背景",()=>artwork(item,false)));
                list.Add(("设为首页大图",()=>artwork(item,true)));
            }
            if(item.Imported)list.Add(("关联到番剧",()=>Link(item)));
            list.Add((group.Items.Count==1?"删除图片":"删除当前版本",()=>Delete([item],token)));
            if(group.Items.Count>1)list.Add(("删除整组",()=>Delete(group.Items,token)));
        }else if(status is GalleryPicture.Missing or GalleryPicture.Damaged){
            list.Add(("重新定位原图",()=>Relink(item,token)));
            list.Add(("仅移除记录",()=>{
                if(DialogFrame.Confirm(null,"只移除当前版本的图库记录，保留磁盘文件。若只是磁盘未连接，建议先取消。"))
                    _=Run(t=>files.ForgetMissingAsync(item,t),"已移除记录",token);
            }));
        }else list.Add(("检查图片状态",()=>dialogs.Notify(Explain(status))));
        string title=status switch{
            GalleryPicture.Missing=>"图片失联",GalleryPicture.Damaged=>"图片损坏",
            GalleryPicture.Available=>group.Items.Count>1?item.Subtitles?"带字幕版本":"无字幕版本":"图片选项",
            _=>"图片暂时不可用"
        };
        dialogs.Menu(title,list);
    }
    void Link(GalleryItem item)
    {
        var link=dialogs.Source(sources());
        if(link==null)return;
        if(sources().Count(x=>x.SeasonId==link.SeasonId&&x.EpisodeId==link.EpisodeId&&x.FileId==link.FileId)!=1){dialogs.Notify("番剧资料已变更，请重新选择。");return;}
        Change(()=>archive.Link(item,link.SeasonId,link.EpisodeId,link.FileId));
    }
    internal void PickImages(CancellationToken token)
    {
        var select=new OpenFileDialog{Title="导入图片",Filter=Types,Multiselect=true,AddToRecent=!privacy()};
        if(select.ShowDialog()==true)Import(select.FileNames,token);
    }
    internal void Import(string[] paths,CancellationToken token)
    {
        if(paths.Length==0){dialogs.Notify("请选择 PNG、JPEG 或 BMP 图片");return;}
        _=Run(t=>files.ImportAsync(paths,t),"已复制到截图库，原文件保留",token,true);
    }
    void Relink(GalleryItem item,CancellationToken token)
    {
        var select=new OpenFileDialog{Title="重新定位原图",Filter=Types,AddToRecent=!privacy()};
        if(select.ShowDialog()==true&&DialogFrame.Confirm(null,"将所选图片复制到图库，保留收藏、相册和来源。请确认这是同一张图片。"))
            _=Run(t=>files.RelinkAsync(item,select.FileName,t),"已恢复图片",token);
    }
    internal void Delete(IReadOnlyList<GalleryItem> items,CancellationToken token)
    {
        string scope=items.Count>1?"包含整组的所有版本，即使另一版本被筛选隐藏。":"只删除当前版本。";
        if(items.Count==0||!DialogFrame.Confirm(null,$"从截图库和相册中删除 {items.Count} 张图片？{scope}仍用作封面、背景或其他截图的文件会保留，其余图库文件移入 Windows 回收站。原视频和外部原图不受影响。","删除图片"))return;
        _=Run(t=>files.DeleteAsync(items,t),"已从截图库移除",token);
    }
    internal void Storage(CancellationToken token)
    {
        var old=archive.StorageRoot;
        var description=Txt(old==""?"默认资料目录":Path.Combine(old,"YumeCream","shots"),14,"Muted",false,true);
        var selected=old;
        var migrate=Check("同时复制已有图片，保留旧位置副本",false);
        var panel=Stack(Txt("截图和导入图片的存储位置",15,"Text",true),description.Pad(0,8,0,14));
        if(old==""&&archive.RestoredRoot!=""&&!privacy())
            panel.Children.Add(Txt("恢复前位置，仅供参考\n"+archive.RestoredRoot,13,"Muted",false,true).Pad(0,0,0,12));
        panel.Children.Add(Row(Btn("选择文件夹",()=>{
            var pick=new OpenFolderDialog{Title="选择截图存储位置",AddToRecent=!privacy()};
            if(pick.ShowDialog()!=true)return;
            selected=pick.FolderName;description.Text=Path.Combine(selected,"YumeCream","shots");
        },"\uE8B7"),Btn("使用默认位置",()=>{selected="";description.Text="默认资料目录";},"","plain")));
        panel.Children.Add(migrate.Pad(0,18,0,12));
        panel.Children.Add(Txt("不勾选时只改变今后的保存位置。已有图片继续从原位置读取。",13,"Muted",false,true));
        var dialog=dialogs.StorageDialog(panel);
        panel.Children.Add(Btn("保存",()=>DialogFrame.Answer(dialog,true),"","primary").Pad(0,16,0,0));
        if(DialogFrame.ShowDecision(dialog))
            _=Run(t=>files.MoveAsync(selected,migrate.IsChecked==true,t),"已保存图库位置",token);
    }
    internal void ClearCache(Func<Task> clear,CancellationToken token)=>
        _=Run(_=>clear(),"已清理缩略图缓存",token);

    internal void Export(IReadOnlyList<GalleryItem> items,CancellationToken token)
    {
        var select=new OpenFolderDialog{Title="导出原图到文件夹",AddToRecent=!privacy()};
        if(select.ShowDialog()!=true)return;
        string folder=select.FolderName;
        _=Run(t=>share.Export(items,folder,t),$"已导出 {items.Count} 张原图",token);
    }
}
