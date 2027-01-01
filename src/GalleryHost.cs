using System.IO;
using System.Windows;
using System.Windows.Shell;
using static AnimeDesk.Ui;

namespace AnimeDesk;

internal sealed partial class Shell
{
    const string GalleryRoute="截图库";
    GalleryPage? galleryPage;
    GalleryPreview? galleryOverlay;
    bool galleryFullScreen;
    WindowState previousState;
    bool recoveringGallery;
    bool GalleryBusy=>recoveringGallery||galleryPage?.Busy==true;

    async Task RecoverGallery()
    {
        recoveringGallery=true;
        try{
            var recovery=GalleryFiles.RecoverAsync(profile.Root,gallery);
            if(!recovery.IsCompleted)pageHost.IsEnabled=false;
            var result=await recovery;
            if(result!=GalleryRecoveryResult.None)galleryPage?.Refresh();
            if(result==GalleryRecoveryResult.PartialCopyRetained)Toast(GalleryCommands.RetainedCopyNotice,6000);
        }catch(Exception e){
            Toast(e is IOException?e.Message:"上次删除尚未核实，请检查磁盘后从图库选项中重试。",6000);
        }finally{
            recoveringGallery=false;
            pageHost.IsEnabled=!preparingChange&&galleryOverlay==null;
        }
    }

    string GalleryPath(GalleryItem item)=>GalleryPaths.TryResolve(profile.Root,item.StorageRoot,item.Path)??"";

    GalleryPage OpenGallery()
    {
        if(galleryPage!=null){galleryPage.Refresh();return galleryPage;}
        var root=profile.Root;
        var dialogs=new GalleryDialogs(Dialog,Choose,Toast);
        string Resolve(GalleryItem item)=>GalleryPaths.TryResolve(root,item.StorageRoot,item.Path)??"";
        var files=new GalleryFiles(root,gallery,path=>{
            using var stream=File.OpenRead(path);
            GalleryBitmap.CheckBackup(stream);
        },()=>GalleryPaths.Artwork(root,state.Seasons,pref.HeroImage));
        var actions=new GalleryCommands(gallery,files,dialogs,Resolve,
            ()=>!ending&&!restore&&!backups.Busy&&!preparingChange&&!scanning&&player==null&&mini==null&&!switchingPlayer,
            ()=>pref.Private,GallerySources,ReplayGallery,GalleryArtwork);
        var cache=Path.Combine(root,"gallery-thumbnails");
        galleryPage=new(gallery,filter=>gallery.Groups(state.Seasons,filter),dialogs,actions,Resolve,cache);
        galleryPage.Present+=PresentGallery;
        galleryPage.FullScreen+=SetGalleryFullScreen;
        return galleryPage;
    }

    IReadOnlyList<GallerySource> GallerySources()
    {
        var sources=new List<GallerySource>();
        foreach(var season in state.Seasons.OrderBy(s=>s.Name).ThenBy(s=>s.Number)){
            string title=season.Name+" · 第 "+season.Number+" 季";
            sources.Add(new(season.Id,title,"","","",""));
            foreach(var ep in season.Episodes.OrderBy(e=>e.Kind!="正片").ThenBy(e=>e.Number)){
                var source=new GallerySource(season.Id,title,ep.Id,Label(ep),"","");
                sources.Add(source);
                foreach(var file in ep.Files.Where(f=>!f.Pending&&f.Problem==""&&f.Path!=""))
                    sources.Add(source with{FileId=file.Id,File=Path.GetFileName(file.Path)});
            }
        }
        return sources;
    }

    string? GalleryVideo(GalleryItem item)=>CaptureRegistry.ResolveReplay(state.Seasons,gallery,item)?.File.Path;

    void ReplayGallery(GalleryItem item)
    {
        if(CaptureRegistry.ResolveReplay(state.Seasons,gallery,item) is not {} source){
            Toast("原视频已失联或归属有变化，请先在番剧库确认。");return;
        }
        Play(source.Season,source.Episode,source.File,item.StartPosition,sourceCurrent:()=>
            CaptureRegistry.ResolveReplay(state.Seasons,gallery,item)==source);
    }

    void GalleryArtwork(GalleryItem item,bool home)
    {
        if(!gallery.IsCurrent(item)||state.Seasons.Where(s=>s.Id==item.SeasonId).Take(2).ToArray() is not [var season]){
            Toast("图片归属已变化，请重新选择。");return;
        }
        // Artwork must survive removal or relocation of the managed photo.
        if(CopyArt(GalleryPath(item),false,fromGallery:true) is not {} copy){Toast("原图暂时不可用");return;}
        if(!CommitImage(copy,path=>archive.SetArtwork(season,path,true,home)))return;
        if(home)Navigate("首页");else{Render(true);Toast("已设为本季背景");}
    }

    void PresentGallery(GalleryPreview? next)
    {
        if(galleryOverlay!=null)surface.Children.Remove(galleryOverlay);
        galleryOverlay=next;
        foreground.Visibility=next==null?Visibility.Visible:Visibility.Hidden;
        pageHost.IsEnabled=next==null&&!preparingChange;
        if(next==null)return;
        WindowChrome.SetIsHitTestVisibleInChrome(next,true);
        surface.Children.Insert(surface.Children.IndexOf(message),next);
    }

    void SetGalleryFullScreen(bool full)
    {
        if(galleryFullScreen==full)return;
        if(full)previousState=WindowState;
        galleryFullScreen=full;
        WindowState=WindowState.Normal;
        WindowState=full?WindowState.Maximized:previousState;
    }
}
