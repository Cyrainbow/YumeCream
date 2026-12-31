using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static AnimeDesk.Ui;

namespace AnimeDesk;

internal sealed record GallerySource(string SeasonId,string Season,string EpisodeId,string Episode,string FileId,string File);

// Dialogs edit transient fields. No live row is mutated until the user accepts.
internal sealed class GalleryDialogs(Func<string,FrameworkElement,double,Window> dialog,
    Action<string,IEnumerable<(string,Action)>> menu,Action<string> notify)
{
    internal Window StorageDialog(StackPanel content)=>dialog("截图存储位置",content,490);
    internal void Menu(string title,IEnumerable<(string,Action)> items)=>menu(title,items);
    internal void Notify(string text)=>notify(text);

    bool Edit(string title,StackPanel panel,Func<bool> valid,string ok="确定")
    {
        var d=dialog(title,panel,440);
        void Submit(){if(valid())DialogFrame.Answer(d,true);}
        var accept=Btn(ok,Submit,"","primary");
        accept.IsDefault=true;
        panel.Children.Add(Row(Btn("取消",()=>DialogFrame.Answer(d,false),"","plain"),
            accept.Pad(8,0,0,0)).Pad(0,18,0,0));
        return DialogFrame.ShowDecision(d);
    }

    internal string? AlbumName(string? current=null)
    {
        var field=Field(current??"");
        field.MaxLength=60;
        AutomationProperties.SetName(field,"相册名称");
        field.Loaded+=(_,_)=>{field.Focus();field.SelectAll();};
        var error=Txt("",13,"Muted");
        bool Valid(){
            if(field.Text.Trim()!="")return true;
            error.Text="请输入相册名称";return false;
        }
        return Edit(current==null?"新建相册":"重命名相册",Stack(field,error),Valid)?field.Text.Trim():null;
    }

    internal GalleryFilter? Filters(GalleryFilter original,IEnumerable<string> formats)
    {
        var season=Field(original.Season?.ToString()??"");
        var episode=Field(original.Episode?.ToString("G",CultureInfo.InvariantCulture)??"");
        var date=Field(original.Date?.ToString("yyyy-MM-dd")??"");
        var track=Choice(["不限","带字幕","无字幕"],original.Subtitles switch{true=>"带字幕",false=>"无字幕",_=>"不限"});
        var star=Choice(["不限","已收藏","未收藏"],original.Favorite switch{true=>"已收藏",false=>"未收藏",_=>"不限"});
        var types=formats.Where(s=>s!="").Distinct().Order().ToArray();
        var format=Choice(["全部格式",..types],original.Format);
        var error=Txt("",13,"Muted",false,true);
        var rows=Stack(Line("季度",season),Line("集号",episode),Line("日期",date),
            Txt("日期格式为 2026-01-31，留空表示不限",13,"Muted").Pad(0,0,0,10),
            Line("字幕",track),Line("收藏",star));
        if(types.Length>1)rows.Children.Add(Line("图片格式",format));
        GalleryFilter? result=null;
        bool Read(){
            var s=season.Text.Trim();var ep=episode.Text.Trim();var day=date.Text.Trim();
            if(s!=""&&(!int.TryParse(s,out var n)||n<0)||
               ep!=""&&(!double.TryParse(ep,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var num)||!double.IsFinite(num)||num<0)||
               day!=""&&!DateTime.TryParseExact(day,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _)){
                error.Text="请检查季号、集号和日期";return false;
            }
            result=original with{
                Season=s==""?null:int.Parse(s),Episode=ep==""?null:double.Parse(ep,CultureInfo.InvariantCulture),
                Date=day==""?null:DateTime.ParseExact(day,"yyyy-MM-dd",CultureInfo.InvariantCulture),
                Subtitles=track.SelectedIndex==0?null:track.SelectedIndex==1,
                Favorite=star.SelectedIndex==0?null:star.SelectedIndex==1,
                Format=format.SelectedIndex<=0?"":(string)format.SelectedItem
            };
            return true;
        }
        rows.Children.Add(error);
        return Edit("筛选截图",rows,Read,"应用")?result:null;
    }

    internal GallerySource? Source(IReadOnlyList<GallerySource> sources)
    {
        if(sources.Count==0){Notify("请先在番剧库添加番剧");return null;}
        var seasons=sources.DistinctBy(s=>s.SeasonId).ToArray();
        var select=Choice([],"");
        var episode=Choice([],"");var file=Choice([],"");
        void Set(ComboBox combo,IEnumerable<GallerySource> items,string member){
            var choices=items.ToArray();
            // Equal labels in another season do not necessarily raise SelectionChanged.
            combo.SelectedIndex=-1;
            combo.Tag=choices;
            combo.ItemsSource=choices.Select(x=>member switch{
                nameof(GallerySource.Season)=>x.Season,nameof(GallerySource.Episode)=>x.Episode,_=>x.File}).ToArray();
            combo.SelectedIndex=0;
        }
        static GallerySource? Selected(ComboBox combo)=>combo.SelectedIndex>=0?((GallerySource[])combo.Tag)[combo.SelectedIndex]:null;
        episode.SelectionChanged+=(_,_)=>{
            if(Selected(episode) is not {} e)return;
            var files=sources.Where(s=>s.SeasonId==e.SeasonId&&s.EpisodeId==e.EpisodeId&&s.FileId!="");
            Set(file,files.Prepend(e with{FileId="",File="仅关联，不指定版本"}),nameof(GallerySource.File));
        };
        select.SelectionChanged+=(_,_)=>{
            if(Selected(select) is not {} s)return;
            var entries=sources.Where(x=>x.SeasonId==s.SeasonId&&x.EpisodeId!="").DistinctBy(x=>x.EpisodeId);
            Set(episode,entries.Prepend(s with{EpisodeId="",Episode="仅关联到本季",FileId=""}),nameof(GallerySource.Episode));
        };
        Set(select,seasons,nameof(GallerySource.Season));
        return Edit("关联到番剧",Stack(Line("番剧与季度",select),Line("剧集",episode),Line("文件版本",file),
            Txt("选择具体视频后，可以从该视频开头播放。",13,"Muted",false,true)),()=>Selected(file) is {} choice&&Selected(episode) is {} current&&
            choice.SeasonId==Selected(select)?.SeasonId&&choice.SeasonId==current.SeasonId&&choice.EpisodeId==current.EpisodeId)
            ?Selected(file):null;
    }
}
