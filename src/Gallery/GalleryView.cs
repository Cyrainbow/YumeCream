using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using static AnimeDesk.Ui;

namespace AnimeDesk;

// This is the detail tab. Playback and artwork changes are requests to the
// host, not calls into the player, the episode editor or the database.
internal sealed class GalleryView(GalleryArchive gallery,Func<GalleryItem,string> resolve,bool privateMode,
    Action<string,IEnumerable<(string,Action)>> choose,Action<string> toast,string cache)
{
    internal static bool ManagedArtwork(string? path)
    {
        var key=path?.Replace('\\','/')??"";
        return key.StartsWith("shots/",StringComparison.OrdinalIgnoreCase)
            ||key.StartsWith("images/gallery-",StringComparison.OrdinalIgnoreCase);
    }

    internal static System.Windows.Media.Imaging.BitmapImage? ImageAt(string path,int size)
    {
        try{
            using var stream=File.OpenRead(path);
            return GalleryBitmap.Read(stream,size).Pixels as System.Windows.Media.Imaging.BitmapImage;
        }catch(Exception){return null;}
    }

    internal FrameworkElement Build(string seasonId,Func<string,string?> episodeLabel,
        Func<GalleryItem,string?> videoPath,Action<GalleryItem> replay,Action<GalleryItem,bool> artwork,Action refresh)
    {
        const int pageSize=24;
        var shots=gallery.ForSeason(seasonId).ToArray();
        var host=new ContentControl();
        void Page(int start)
        {
            var panel=new WrapPanel();
            var targets=new List<(SoftBorder Tile,GalleryItem Shot)>();
            foreach(var item in shots.Skip(start).Take(pageSize)){
                var tile=new SoftBorder{Width=250,Height=141,CornerRadius=new(Design.Poster),Background=B("Panel"),Cursor=Cursors.Hand};
                targets.Add((tile,item));
                void Jump()=>replay(item);
                void Star(){
                    try{gallery.ToggleFavorite(item);}
                    catch(Exception){toast("未能保存截图收藏，请检查存储空间。");return;}
                    refresh();
                }
                void Background(bool home){
                    if(!gallery.IsCurrent(item)){toast("截图已变化，请重新打开。");return;}
                    artwork(item,home);
                }
                async void Open(bool menuOnly)
                {
                    var path=videoPath(item);
                    bool available=path!=null&&await Task.Run(()=>File.Exists(path));
                    if(!tile.IsLoaded||!tile.IsVisible||!gallery.IsCurrent(item))return;
                    List<(string,Action)> options=[
                        (item.Favorite?"取消收藏":"收藏画面",Star),
                        ("设为本季背景",()=>Background(false)),("设为首页大图",()=>Background(true)),
                        ("另存原图",()=>Export(Window.GetWindow(tile),item))
                    ];
                    if(available&&videoPath(item)==path){
                        if(!menuOnly){Jump();return;}
                        options.Insert(0,(item.ReplayLabel,Jump));
                    }
                    choose("截图",options);
                }
                tile.MouseLeftButtonUp+=(_,_)=>Open(false);
                var menu=Btn("",()=>Open(true),"\uE712","plain","截图选项");
                var caption=(item.Favorite?"★  ":"")+(episodeLabel(item.EpisodeId)??(item.Imported?"导入图片":"截图"))+
                    (item.Imported?"":"    "+Time(item.Position)+(item.Subtitles?"  ·  带字幕":""));
                panel.Children.Add(Stack(tile,Pair(Txt(caption),menu)).Pad(0,0,14,14));
            }
            // Keep the detail tab lightweight even when one season owns thousands of pictures.
            CancellationTokenSource? generation=null;
            panel.Loaded+=async(_,_)=>{
                if(generation!=null)return;
                using var request=generation=new CancellationTokenSource();
                using var thumbnails=new GalleryThumbnails(cache);
                try{
                    var blur=gallery.Blur;
                    await Task.WhenAll(targets.Select(async target=>{
                        var (tile,item)=target;
                        var photo=new GalleryPhoto(item.Id,()=>resolve(item),"","",item.Subtitles,false);
                        var bitmap=await thumbnails.LoadAsync(photo,blur,request.Token);
                        if(bitmap!=null&&!request.IsCancellationRequested&&blur==gallery.Blur)
                            tile.Background=new System.Windows.Media.ImageBrush(bitmap.Pixels){Stretch=System.Windows.Media.Stretch.Uniform};
                    }));
                }finally{if(generation==request)generation=null;}
            };
            panel.Unloaded+=(_,_)=>{generation?.Cancel();generation=null;};
            if(shots.Length<=pageSize){host.Content=panel;return;}
            var prev=Btn("上一页",()=>Page(start-pageSize),"","plain");
            var next=Btn("下一页",()=>Page(start+pageSize),"","plain");
            prev.IsEnabled=start>0;next.IsEnabled=start+pageSize<shots.Length;
            host.Content=Stack(Row(prev,Txt($"{start/pageSize+1}  /  {(shots.Length+pageSize-1)/pageSize}",14,"Muted"),next).Pad(0,0,0,8),panel);
        }
        Page(0);
        return host;
    }

    void Export(Window owner,GalleryItem item)
    {
        try{
            var dialog=new SaveFileDialog{FileName=Path.GetFileName(item.Path),Filter="原始图片|*.*",AddToRecent=!privateMode};
            if(dialog.ShowDialog(owner)!=true)return;
            if(!gallery.IsCurrent(item)){toast("截图已变化，请重新打开。");return;}
            if(!CaptureExport.Copy(resolve(item),dialog.FileName))toast("原图已在这里");
        }catch(Exception){toast("未能另存原图，请检查文件和保存位置");}
    }
}
