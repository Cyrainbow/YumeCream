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

    Window Dialog(string title,FrameworkElement content,double width=520)
    {
        var owner=Application.Current.Windows.OfType<Window>().FirstOrDefault(x=>x.IsActive)??this;
        var dlg=new Window{Title=title,Owner=owner,Background=B("Raised"),Foreground=B("Text"),FontFamily=FontFamily,FontSize=15,
            Width=width,SizeToContent=SizeToContent.Height,
            MaxHeight=820,WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false,ResizeMode=ResizeMode.NoResize};
        var main=Stack(content).Pad(24,3,24,22);
        dlg.Content=Scroll(main);
        DialogFrame.Apply(dlg);
        return dlg;
    }
    void Choose(string title,IEnumerable<(string text,Action fn)> items){
        var p=Stack();var d=Dialog(title,p,390);
        foreach(var item in items){
            var b=Btn(item.text,()=>{d.Close();item.fn();},"","plain");b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            b.Content=Txt(item.text,15,"Text",false,true);
            b.Padding=new(13,9,13,9);
            p.Children.Add(b.Pad(0,2,0,2));
        }
        DialogFrame.ShowFlyout(d);
    }
    static bool Confirm(string msg)=>DialogFrame.Confirm(null,msg);
    static void Warn(string msg)=>DialogFrame.Alert(null,msg);
    void Status(Season s)
    {
        var options=Statuses.Select(t=>(t+(s.Status==t?"     ✓":""),(Action)(()=>{if(!TryCommit(()=>edits.Status(s,t)))return;Render(true);Toast("已由你指定，重播不会改动此状态");}))).ToList();
        options.Add(("恢复自动管理",()=>{if(!TryCommit(()=>edits.Status(s,null)))return;Render(true);Toast("已恢复自动管理");}));
        options.Add(("重新追番",()=>{if(player!=null||mini!=null||switchingPlayer){Toast("请先关闭播放窗口。");return;}if(Confirm("开始新一轮，重置单集进度并恢复自动管理？历史和评价会保留。"))WithSnapshot(()=>{if(TryCommit(()=>edits.Rewatch(s)))Render(true);});}));
        Choose("观看状态",options);
    }
    void Options(Season s)
    {
        var opts=new List<(string,Action)>{
            ("编辑资料、标签与收藏夹",()=>Edit(s)),("设置观看状态",()=>Status(s)),("个人评分与长评",()=>OpenDetail(s,"我的评价")),
            ("使用 Bangumi 匹配资料",()=>hub.Match(s)),("更换封面",()=>ImageChoice(s,false)),("更换详情背景",()=>ImageChoice(s,true)),
            ("文件与版本",()=>ManageFiles(s)),("用静音小窗播放",()=>Play(s,miniOnly:true)),("用外部播放器打开",()=>External(s)),("删除个人档案",()=>Delete(s))};
        if(s.SeasonDecision is {} decision)
            opts.Insert(1,(decision.Grouped?"还原季度分组":"重新确认季度",()=>ResetSeason(s)));
        else if(SeasonLinks.Find(state).FirstOrDefault(x=>x.Next==s) is {} item)
            opts.Insert(1,("确认季度",()=>ReviewSeason(item)));
        Choose(s.Name,opts);
    }
    void Delete(Season s){
        if(player!=null||mini!=null||switchingPlayer||scanning){Toast("请先停止播放和扫描。");return;}
        if(!Confirm($"将删除「{s.Name}」本季的档案、评价和历史，保留硬盘上的视频文件。操作前会自动备份。确定删除？"))return;
        WithSnapshot(()=>{if(TryCommit(()=>archive.Delete(s)))Navigate(Library);});
    }
    string? NewImage(bool portrait=false)
    {
        var d=new OpenFileDialog{Title="选择图片",Filter="图片|*.png;*.jpg;*.jpeg;*.bmp;*.webp"};
        return d.ShowDialog(this)==true?CopyArt(d.FileName,portrait):null;
    }
    string? CopyArt(string path,bool portrait)
    {
        if(!File.Exists(path))return null;
        try{
            var dir=Local("images");Directory.CreateDirectory(dir);
            var rel="images/"+Guid.NewGuid().ToString("N")+".png";
            var bm=new BitmapImage();bm.BeginInit();bm.CacheOption=BitmapCacheOption.OnLoad;bm.UriSource=new(path);bm.DecodePixelWidth=portrait?900:1920;bm.EndInit();bm.Freeze();
            BitmapSource src=bm;
            if(portrait){
                if(bm.PixelWidth<2||bm.PixelHeight<2)throw new InvalidOperationException();
                int w=Math.Min(bm.PixelWidth,bm.PixelHeight*2/3),h=Math.Min(bm.PixelHeight,w*3/2);
                var slider=new Slider{Minimum=0,Maximum=1,Value=.5,Margin=new(10,16,10,16)};
                AutomationProperties.SetName(slider,"调整封面位置");
                var preview=new Image{Width=190,Height=285,Source=bm,Stretch=Stretch.UniformToFill};
                preview.SizeChanged+=(_,_)=>preview.Clip=SoftBorder.Outline(preview.RenderSize,Design.Poster);
                RenderOptions.SetBitmapScalingMode(preview,BitmapScalingMode.HighQuality);
                void Crop(){src=new CroppedBitmap(bm,new((int)((bm.PixelWidth-w)*slider.Value),(int)((bm.PixelHeight-h)*slider.Value),w,h));preview.Source=src;}
                Crop();slider.ValueChanged+=(_,_)=>Crop();
                var p=Stack(preview,slider);var dialog=Dialog("调整封面位置",p,360);
                p.Children.Add(Btn("使用封面",()=>DialogFrame.Answer(dialog,true),"","primary"));
                if(!DialogFrame.ShowDecision(dialog))return null;
            }
            var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(src));
            var output=Local(rel);
            var fs=new FileStream(output,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            try{using(fs)enc.Save(fs);return rel;}
            catch{DiscardNewImage(rel);throw;}
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException
            or ArgumentException or System.Runtime.InteropServices.COMException){
            Toast("无法读取或保存这张图片，请检查图片格式和磁盘空间。");
            return null;
        }
    }
    // Only newly encoded copies belong to this command, never the input file.
    void DiscardNewImage(string relative)
    {
        try{File.Delete(Local(relative));}
        catch(IOException){}
        catch(UnauthorizedAccessException){}
    }
    bool CommitImage(string image,Action<string> persist)
    {
        if(TryCommit(()=>persist(image)))return true;
        DiscardNewImage(image);
        return false;
    }
    void ImageChoice(Season s,bool background,string? file=null){
        var img=file==null?NewImage(!background):CopyArt(file,!background);if(img==null)return;
        if(CommitImage(img,path=>archive.SetArtwork(s,path,background)))Render(true);
    }
    void Edit(Season? existing=null){
        var s=existing??new Season();
        var name=Field(s.Name);var series=Field(s.Series);var number=Field(s.Number.ToString());var total=Field(s.Total.ToString());var year=Field(s.Year.ToString());
        var summary=Field(s.Summary);summary.VerticalContentAlignment=VerticalAlignment.Top;summary.TextWrapping=TextWrapping.Wrap;summary.Height=90;summary.AcceptsReturn=true;summary.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        var finished=Check("确认已完结",s.Finished);
        var aliases=Field(string.Join("，",s.Aliases));var tags=Field(string.Join("，",s.Tags));var groups=Field(string.Join("，",s.Collections));var genres=Field(string.Join("，",s.Genres));
        var panel=Stack(Line("显示名称",name),Line("所属系列",series),Line("季度",number),Line("年份",year),Line("正片总集数",total),
            finished,Line("简介",summary),Line("别名",aliases),Line("类型",genres),Line("个人标签",tags),Line("收藏夹",groups),
            Txt("多项用逗号分开。年份和集数未知可填 0。手改的资料优先保留。",13,"Muted",false,true).Pad(0,4,0,10));
        SeasonDetails Form(int n,int t,int y)=>new(name.Text.Trim(),series.Text.Trim()==""?name.Text.Trim():series.Text.Trim(),
            n,t,y,finished.IsChecked==true,summary.Text,[..Split(aliases.Text)],[..Split(genres.Text)],[..Split(tags.Text)],[..Split(groups.Text)]);
        var initial=Form(s.Number,s.Total,s.Year);
        var dlg=Dialog(existing==null?"新建番剧档案":"编辑资料",panel,590);
        panel.Children.Add(Btn("保存",()=>{
            if(name.Text.Trim()==""||!int.TryParse(number.Text,out var n)||n<0||!int.TryParse(total.Text,out var t)||t<0||!int.TryParse(year.Text,out var y)||y<0){Warn("请检查名称、年份、季度和总集数。");return;}
            var details=Form(n,t,y);
            if(existing!=null)details=details.Merge(initial,existing);
            if(!TryCommit(()=>s=archive.Edit(existing,details),dialog:true))return;
            dlg.Close();OpenDetail(s);
        },"","primary"));
        dlg.ShowDialog();
    }
    (Season Season,TextBox Editor,SharpText Status)? currentReview;
    bool ReviewActive(Season season,TextBox editor,SharpText status)
    {
        if(currentReview?.Editor==editor&&currentReview?.Season==season&&writes.Owns(season))return true;
        status.Text="评价页已更新，请重新打开详情。";
        return false;
    }
    void CommitReview(Season s,TextBox text,SharpText status){
        if(!ReviewActive(s,text,status))return;
        var model=new ReviewViewModel(s,SaveSoon,FlushEdits);
        if(model.Commit(text.Text)){status.Text="评价已保存";return;}
        status.Text="未能写入，草稿已留在窗口中";
        Toast("请检查磁盘空间和权限，再保存评价。");
    }
    FrameworkElement Review(Season s){
        var model=new ReviewViewModel(s,SaveSoon,FlushEdits);
        var rating=Choice(Enumerable.Range(0,11).Select(x=>x==0?"未评分":x.ToString()),s.Rating==0?"未评分":s.Rating.ToString(),x=>{
            try{edits.Rate(s,int.TryParse(x,out var n)?n:0);}
            catch{Render(true);Toast("评分未能保存，已保留原评分。");}
        });
        bool draft=model.HasDraft;
        var text=Field(model.Text);text.AcceptsReturn=true;text.TextWrapping=TextWrapping.Wrap;text.VerticalContentAlignment=VerticalAlignment.Top;text.Height=Math.Clamp(viewHeight-480,106,260);text.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        var status=Txt(draft?(writes.Pending(s)?"草稿尚未写入":"已恢复草稿"):s.ReviewUtc==default?"写下你对这一季的感想":s.ReviewUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),13,"Muted");
        currentReview=(s,text,status);
        text.TextChanged+=(_,_)=>{
            if(!ReviewActive(s,text,status))return;
            model.Edit(text.Text);status.Text="正在保存草稿…";
        };
        text.PreviewKeyDown+=(_,e)=>{
            if(e.Key!=Key.S||Keyboard.Modifiers!=ModifierKeys.Control)return;
            e.Handled=true;
            if(!e.IsRepeat)CommitReview(s,text,status);
        };
        return Panel(Stack(Row(Txt("个人评分").Pad(0,0,12,0),rating).Pad(0,0,0,12),text,Pair(status,Btn("保存评价",()=>CommitReview(s,text,status),"","primary","保存评价   Ctrl+S")).Pad(0,12,0,0)),Design.Sheet,18,"Raised");
    }
    FrameworkElement Gallery(Season s)
    {
        string? Caption(string id)=>s.Episodes.Find(e=>e.Id==id) is {} ep?Label(ep):null;
        void Replay(GalleryItem item){
            if(CaptureRegistry.ResolveReplay(state.Seasons,gallery,item) is not {} source){Toast("原视频不可用");return;}
            Play(source.Season,source.Episode,source.File,item.Position);
        }
        void Artwork(string path,bool home){
            if(!home)ImageChoice(s,true,Local(path));
            else if(TryCommit(()=>archive.SetArtwork(s,path,true,home:true)))Navigate("首页");
        }
        return new GalleryView(gallery,images,pref.Private,Choose,Toast).Build(s.Id,Caption,Replay,Artwork,()=>Render(true));
    }
}
