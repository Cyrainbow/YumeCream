using static AnimeDesk.PlaybackSelection;
using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
    readonly ImportSession imports;
    readonly FolderSchedule folders;
    bool scanning=>imports.Busy;
    void ResetWatchers()
    {
        if(!ending&&!profile.Test)folders.Reset();
    }
    bool ShowImportedShelf=>page=="首页"||page==Library;
    void SaveManualImport()
    {
        if(ShowImportedShelf)ShelfEdits.SaveImport(Save);
        else Save();
    }
    Task RescanLibraryAsync()=>Import([],rescan:true);
    async Task Import(string[] paths,bool auto=false,Season? link=null,bool rescan=false,SeasonFileLink.Preview? approved=null)
    {
        if(ending||restore)return;
        if(preparingChange||scanning){if(!auto)Toast("正在处理资料，请稍后再添加。");return;}
        if(link!=null&&(approved==null||!CanLink()))return;
        if(!rescan&&paths.Length==0){if(!auto)SelectFolder();return;}
        if(!auto){
            toastTimer.Stop();message.Visibility=Visibility.Visible;
            message.Child=Row(Txt("正在识别本地文件…",14,"#FFFFFF"),Btn("停止",imports.Cancel,"","ghost").Pad(8,0,0,0));
        }
        try{
            var result=await imports.Run(paths,auto,link,rescan,approved);
            if(ending)return;
            ResetWatchers();
            if(!profile.Test)folders.RetryWrites(imports.PendingWrites,auto||rescan);
            if(result==null)return;
            var (report,added,firstImport)=result.Value;
            if(detail is {} previous&&!writes.Owns(previous)&&link==null){
                Back();
                Toast(auto?"文件归属已更新，请重新打开番剧详情。":report);
            }else if(!auto){
                if(link!=null)OpenDetail(link);
                else if(ShowImportedShelf){query="";shelfLimit=0;Navigate(Library);}
                else Render(true);
                Toast(report);
            }else if(IsVisible && page!="设置"&&page!="发现"&&tab!="我的评价"&&Keyboard.FocusedElement is not TextBox)Render(true);
            if(added.Count>0&&(!profile.Test||hub.EnableImportTests)){
                _=warmup.Prepare(state.Seasons.Count,added);
                if(firstImport)_=RunAutoBackup();
                _=hub.OnImportedAsync(added,invite:!auto&&!rescan&&link==null);
            }
        }catch(OperationCanceledException){Toast("已停止扫描");}catch(Exception e){Toast("扫描未完成。"+e.Message);}
    }
    bool CanLink()
    {
        if(ending||restore)return false;
        if(player!=null||mini!=null||switchingPlayer){Toast("请先关闭播放窗口，再调整视频归属。");return false;}
        if(preparingChange||scanning){Toast("正在处理资料，请稍后再添加。");return false;}
        return true;
    }
    void LinkFile(Season s)
    {
        if(LibraryScanner.IsFolderReview(s)){Toast("请先通过「调整归属」指定目标番剧。");return;}
        if(!CanLink())return;
        var d=new OpenFileDialog{Filter=MovieFilter,Title="选择要关联到本季度的视频",Multiselect=true};
        if(d.ShowDialog(this)==true)_=PreviewLink(s,d.FileNames);
    }
    async Task PreviewLink(Season s,string[] paths)
    {
        if(!CanLink())return;
        var progress=Row(Txt("正在核对视频…",14,"#FFFFFF"),Btn("停止",imports.Cancel,"","ghost").Pad(8,0,0,0));
        toastTimer.Stop();message.Child=progress;message.Visibility=Visibility.Visible;
        SeasonFileLink.Preview preview;
        try{
            preview=await imports.PreviewLink(paths,s);
        }catch(OperationCanceledException){Toast("已停止核对");return;}
        catch(InvalidOperationException e){Toast(e.Message);return;}
        catch(Exception){Toast("无法核对视频，请检查文件是否可读取。");return;}
        finally{
            if(message.Child==progress){message.Child=null;message.Visibility=Visibility.Collapsed;}
        }
        if(CanLink()&&ConfirmLink(preview))
            WithSnapshot(()=>_=Import(paths,false,s,approved:preview));
    }
    static bool ConfirmLink(SeasonFileLink.Preview preview)
    {
        var lines=new List<string>{$"将 {preview.Files.Count} 个视频关联到 {preview.Target}"};
        if(preview.Files.Any(f=>f.IgnoredRule))lines.Add("其他季度或有冲突的目录规则不会用于本次编号。");
        if(preview.Files.Any(f=>f.Merging))lines.Add("同一集将保留多个版本，已有默认版本不变。");
        if(preview.Files.Any(f=>f.Unverified))lines.Add("旧档案没有足够的内容记录。确认后将单独添加新版本，原来的进度、历史和截图都会保留。");
        if(preview.Files.Any(f=>f.Replacement&&!f.Unverified))lines.Add("同一路径的视频内容已更换，旧版本的记录仍会保留。");
        if(preview.Files.Any(f=>f.Legacy))lines.Add("旧档案未记录集号来源，暂保留原集号。若不正确，请取消后用「调整归属」修正。");
        lines.Add("");
        var names=preview.Files.ToLookup(f=>Path.GetFileName(f.Path),StringComparer.OrdinalIgnoreCase);
        foreach(var f in preview.Files){
            var name=Path.GetFileName(f.Path);
            string detail=f.Merging?$" · 合并为 {f.Versions} 个版本":"";
            if(f.Watched)detail+=" · 已看";
            if(f.Legacy)detail+=" · 请核对旧集号";
            if(f.Unverified)detail+=" · 作为新版本添加";
            else if(f.Replacement)detail+=" · 换版";
            else if(f.Pending)detail+=" · 确认归属";
            if(f.From!="")detail+="\n原归属　"+f.From;
            if(f.ReplacedOwner!="")detail+="\n旧版归属　"+f.ReplacedOwner;
            lines.Add($"{(names[name].Count()>1?f.Path:name)} → {f.Kind} {f.Number}{detail}");
        }
        return Confirm(string.Join("\n",lines));
    }
    async void External(Season s)
    {
        var episode=Next(s);
        var f=Best(episode);if(f==null){Toast("没有可播放的视频");return;}
        var queue=PlaybackQueue.Create(s,episode,f,Label,out var error);
        if(queue==null){Toast(error);return;}
        var item=queue.Items[queue.Index];
        if(pref.Private){Toast("外部播放器可能保留记录，请先退出隐私模式。");return;}
        if(!Confirm("仅向所选播放器传递本地文件路径。外部播放不记录进度，是否继续？"))return;
        if(!File.Exists(pref.External)&&!ChooseExternal())return;
        var executable=pref.External;
        int intent=navigation.NextIntent();
        bool Current()=>!ending&&!restore&&!bossHidden&&IsVisible&&!switchingPlayer&&player==null&&mini==null&&
            navigation.Intent==intent&&!pref.Private&&pref.External==executable;
        try{
            using var lease=await AcquireVideo(queue,item,default);
            if(!Current()||Best(Next(s))!=f)return;
            var pi=new ProcessStartInfo(executable){UseShellExecute=false};
            pi.ArgumentList.Add(item.Path);Process.Start(pi);
        }catch(InvalidOperationException e){if(Current())Toast(e.Message);}
        catch(Exception){if(Current())Toast("未能打开外部播放器，请检查所选程序。");}
    }
    bool ChooseExternal(){
        var d=new OpenFileDialog{Title="选择你信任的本地播放器",Filter="播放器程序|*.exe"};
        return d.ShowDialog(this)==true&&TryCommit(()=>preferences.External(d.FileName));
    }
    void ManageFiles(Season? s,Episode? chosen=null)
    {
        var p=Stack();
        var win=Dialog(s==null?"待确认的文件":"文件与版本",p,690);
        if(s!=null&&!LibraryScanner.IsFolderReview(s))
            p.Children.Add(Btn("添加本季视频",()=>{win.Close();LinkFile(s);},"\uE710").LeftAlign().Pad(0,0,0,10));
        foreach(var season in s==null?state.Seasons.ToArray():new[]{s})
        foreach(var e in season.Episodes.OrderBy(e=>e.Number).Where(e=>chosen==null||chosen==e))
        foreach(var f in e.Files.Where(x=>s!=null||x.Pending)){
            var title=Txt($"{Label(e)}   {f.Resolution}   {f.Size/1048576d:0.#} MB    "+(e.PreferredFileId==f.Id?"默认版本":"")+f.Problem,14,"Text",true);
            var line=Stack(title,Txt(f.Path,13,"Muted",false,true).Pad(0,5,0,6));
            if(f.Pending)line.Children.Add(Txt(f.Reason,14,"Text",false,true).Pad(0,2,0,6));
            var row=new WrapPanel();
            void Add(string t,Action a){row.Children.Add(Btn(t,()=>{win.Close();a();}).Pad(0,4,5,0));}
            if(f.Problem=="")Add("播放",()=>Play(season,e,f));
            if(e.Files.Count>1)Add("设为默认",()=>{if(TryCommit(()=>mediaEdits.SetDefault(e,f)))Render(true);});
            Add("调整归属",()=>{if(player==null)Correct(season,e,f);else Toast("请先关闭播放窗口。");});
            Add("定位文件",()=>{if(File.Exists(f.Path))Process.Start("explorer.exe","/select,\""+f.Path+"\"");else Toast("文件暂不可用");});
            Add("解除关联",()=>DetachVideo(season,e,f));
            line.Children.Add(row);p.Children.Add(Panel(line).Pad(0,0,0,9));
        }
        if(s==null&&p.Children.Count==0)p.Children.Add(Txt("没有需要确认的文件。",15,"Muted"));
        DialogFrame.ShowFlyout(win);
    }
    void DetachVideo(Season season,Episode episode,MediaFile file)
    {
        if(!CanLink())return;
        string path=file.Path;
        bool duplicate=MediaPathClaims.Duplicate(state,path);
        var prompt=duplicate
            ?$"同一视频关联了多个档案。只解除以下关联？\n{SeasonLabel(season)} · {Label(episode)}\n\n保留进度、历史和截图，不删除视频。\n此记录不会自动重新关联。"
            :"只解除档案与此视频的关联，硬盘文件不会删除。再次手动导入可恢复关联。";
        if(!Confirm(prompt))return;
        WithSnapshot(()=>{
            if(!CanLink())return;
            if(!state.Seasons.Contains(season)||!season.Episodes.Contains(episode)||!episode.Files.Contains(file)||
                file.Path!=path||duplicate!=MediaPathClaims.Duplicate(state,path)){
                Toast("文件归属已变化，请重新核对。");return;
            }
            if(!TryCommit(()=>mediaEdits.Detach(file)))return;
            Render(true);
            if(duplicate)_=CheckRetained(path);
        });
    }
    async Task CheckRetained(string path)
    {
        try{
            await mediaEdits.VerifyRetainedAsync(path,()=>ending||restore);
            if(ending||restore)return;
            Render(true);
            if(MediaPathClaims.Duplicate(state,path))Toast("仍有重复关联，请继续核对其他档案。");
            else if(state.Seasons.SelectMany(s=>s.Episodes).SelectMany(e=>e.Files)
                .Any(f=>LibraryScanner.SameFolder(f.Path,path)&&f.Problem!=""))
                Toast("已解除错误关联。请核对保留的视频，再重新扫描。");
        }catch(Exception){if(!ending&&!restore)Toast("已解除错误关联，未能核对保留的视频，请重新扫描。");}
    }
    static string CorrectionSummary(CorrectionPlan plan)
    {
        var edit=plan.Input;
        var target=plan.Target==null?$"新建《{edit.Series}》第 {edit.SeasonNumber} 季":SeasonLabel(plan.Target);
        var heading=plan.Target==edit.Source?$"把 {plan.Moves.Count} 个文件归到 {target}":
            $"移动 {plan.Moves.Count} 个文件\n从 {SeasonLabel(edit.Source)}\n到 {target}";
        var lines=new List<string>{heading};
        if(edit.Batch)lines.Add("仅调整本季同目录的同类视频，跳过其他待确认文件。");
        if(edit.RememberFolder)lines.Add("将替换此目录的识别规则，今后新视频会按目标季度和偏移归档。");
        var merges=plan.Moves.Where(m=>m.Merges).Select(m=>m.Number).Distinct().Count();
        if(merges>0)lines.Add($"有 {merges} 个集号会合并版本，保留已有的默认选择。");
        else if(plan.Moves.Count>plan.Moves.Select(m=>m.Number).Distinct().Count())lines.Add("同一集的不同版本都会保留。");
        lines.Add("");
        lines.AddRange(plan.Moves.Select(m=>$"{Path.GetFileName(m.Path)} → {edit.Kind} {m.Number}"+(m.Merges?"（合并版本）":"")));
        return string.Join("\n",lines);
    }

    void Correct(Season s,Episode e,MediaFile f)
    {
        bool review=LibraryScanner.IsFolderReview(s);
        bool noName=DeferredName.IsPlaceholder(s);
        var series=Field(review?"":s.Series);var season=Field(noName||review&&s.Number==0?"":s.Number.ToString());var num=Field(noName?"":e.Number.ToString());
        var cat=Choice(Kinds,e.Kind);var bind=Check("记住此目录与集数偏移，用于以后导入",false);
        var batch=Check("同时调整本季同目录的同类视频",false);
        var form=Stack(Txt(f.Path,13,"Muted",false,true));
        if(noName)form.Children.Add(Txt(DeferredName.Hint(f),14,"Muted",false,true).Pad(0,8,0,4));
        else if(review)form.Children.Add(Txt($"识别为《{LibraryScanner.ReviewTitle(s)}》。{f.Reason}。请填写已有或新建的系列名。",14,"Muted",false,true).Pad(0,8,0,4));
        form.Children.Add(Line("系列名",series));
        form.Children.Add(Line("第几季",season));
        form.Children.Add(Line("集号",num));
        form.Children.Add(Line("类型",cat));
        form.Children.Add(bind);
        if(!review)form.Children.Add(batch);
        var win=Dialog("修正识别",form);
        form.Children.Add(Btn("预览并确认",()=>{
            if(!int.TryParse(season.Text,out var n)||!double.TryParse(num.Text,out var v)){Warn("请填写有效的季度与集数。");return;}
            if(review&&string.IsNullOrWhiteSpace(series.Text)){Warn("请先填写目标系列名，待确认档案不能作为正式归属。");return;}
            CorrectionPlan? plan=null;
            if(!TryCommit(()=>plan=new CorrectionPlan(state,new(s,e,f,series.Text,n,(string)cat.SelectedItem,
                v,batch.IsChecked==true,bind.IsChecked==true)),dialog:true)||plan==null)return;
            if(!Confirm(CorrectionSummary(plan)))return;
            WithSnapshot(()=>{
                Season dest=s;
                if(!TryCommit(()=>dest=mediaEdits.Reassign(plan),dialog:true))return;
                win.Close();OpenDetail(dest);
            },form);
        },"","primary").Pad(0,12,0,0));win.ShowDialog();
    }
}
