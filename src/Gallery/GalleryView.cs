using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using static AnimeDesk.Ui;

namespace AnimeDesk;

// This is the detail tab. Playback and artwork changes are requests to the
// host, not calls into the player, the episode editor or the database.
internal sealed class GalleryView(GalleryArchive gallery,ProfileImages images,bool privateMode,
    Action<string,IEnumerable<(string,Action)>> choose,Action<string> toast)
{
    internal FrameworkElement Build(string seasonId,Func<string,string?> episodeLabel,
        Action<GalleryItem> replay,Action<string,bool> artwork,Action refresh)
    {
        var panel=new WrapPanel();
        foreach(var item in gallery.ForSeason(seasonId)){
            var preview=images.Picture(item.Path,600);
            var tile=new SoftBorder{Width=250,Height=141,CornerRadius=new(Design.Poster),Background=preview==null?B("Panel"):Fill(preview),Cursor=Cursors.Hand};
            void Jump()=>replay(item);
            void Star(){
                try{gallery.ToggleFavorite(item);}
                catch(Exception){toast("未能保存截图收藏，请检查存储空间。");return;}
                refresh();
            }
            void Background(bool home){
                if(!gallery.IsCurrent(item)){toast("截图已变化，请重新打开。");return;}
                artwork(item.Path,home);
            }
            tile.MouseLeftButtonUp+=(_,_)=>Jump();
            var menu=Btn("",()=>choose("截图",[
                ("跳到此处",Jump),(item.Favorite?"取消收藏":"收藏画面",Star),
                ("设为本季背景",()=>Background(false)),("设为首页大图",()=>Background(true)),
                ("另存原图",()=>Export(Window.GetWindow(tile),item))
            ]),"\uE712","plain","截图选项");
            var caption=(item.Favorite?"★  ":"")+(episodeLabel(item.EpisodeId)??"截图")+
                "    "+Time(item.Position)+(item.Subtitles?"  ·  带字幕":"");
            panel.Children.Add(Stack(tile,Pair(Txt(caption),menu)).Pad(0,0,14,14));
        }
        return panel;
    }

    void Export(Window owner,GalleryItem item)
    {
        try{
            var dialog=new SaveFileDialog{FileName=Path.GetFileName(item.Path),Filter="原始图片|*.*",AddToRecent=!privateMode};
            if(dialog.ShowDialog(owner)!=true)return;
            if(!gallery.IsCurrent(item)){toast("截图已变化，请重新打开。");return;}
            if(!CaptureExport.Copy(images.Local(item.Path),dialog.FileName))toast("原图已在这里");
        }catch(Exception){toast("未能另存原图，请检查文件和保存位置");}
    }
}
