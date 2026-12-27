using System.Windows;
using System.Windows.Automation;
using static AnimeDesk.Ui;

namespace AnimeDesk;

internal sealed partial class Shell
{
    void ReviewSeasons()
    {
        var deferred=new HashSet<Season>();
        while(!ending && !restore)
        {
            var open=SeasonLinks.Find(state).Where(x=>!deferred.Contains(x.Next)).ToList();
            if(open.Count==0)return;
            var current=open[0];
            if(!ReviewSeason(current,open.Count))return;
            deferred.Add(current.Next);
        }
    }

    bool ReviewSeason(SeasonSuggestion item,int remaining=1)
    {
        var a=item.Previous;
        var b=item.Next;
        var entry=Field(item.ProposedNumber?.ToString()??"",78);
        entry.MaxLength=2;
        AutomationProperties.SetName(entry,"后作季号");
        var note=Txt(item.Reason,14,"Muted",false,true);
        var form=Stack(
            Txt((item.FromBangumi?"Bangumi 关联作品":"本地片名")+(remaining>1?$"    ·    待确认 {remaining} 项":""),13,"Muted"),
            Txt(b.Name,20,"Text",true,true).Pad(0,5,0,14),
            Panel(Stack(Txt($"前作    ·    第 {a.Number} 季",13,"Muted"),Txt(a.Name,16,"Text",false,true).Pad(0,4,0,12),
                Row(Txt("将后作归为第",14),entry.Pad(10,0,10,0),Txt("季",14))),bg:"Base"),
            note.Pad(0,14,0,5),
            Txt("只调整系列和季号。各季的文件、进度和评价分别保留。",13,"Muted",false,true));
        var dialog=Dialog("确认季度",form,520);
        bool advance=false;
        void Next(){advance=true;dialog.Close();}
        void Decide(int? number)
        {
            if(scanning || preparingChange){note.Text="正在整理片库，请稍后再试。";return;}
            void Apply(){
                var error=SeasonLinks.Decide(state,item,number,()=>FlushEdits(b));
                if(error!=""){note.Text=error;return;}
                Next();
                Render(true);
            }
            if(number.HasValue)WithSnapshot(Apply,form);else Apply();
        }
        var apply=Btn("确认归组",()=>{
            if(int.TryParse(entry.Text,out var n))Decide(n);
        },"","primary");
        void Validate(){
            bool valid=int.TryParse(entry.Text,out var value) && value>a.Number && value<=99;
            bool taken=valid && SeasonLinks.Occupied(state,b,SeasonKey(a),value);
            apply.IsEnabled=valid && !taken;
            note.Text=taken?"该季号已有档案，请核对后再试。":
                entry.Text.Length>0 && !valid?$"季号应大于 {a.Number}，最大为 99。":item.Reason;
        }
        entry.TextChanged+=(_,_)=>Validate();
        Validate();
        var later=Btn("稍后",()=>dialog.Close(),"","plain");
        later.IsCancel=true;
        var left=Row(later);
        if(remaining>1)left.Children.Add(Btn("下一条",Next,"","plain"));
        form.Children.Add(Pair(left,Row(Btn("保持独立",()=>Decide(null)).Pad(0,0,8,0),apply)).Pad(0,22,0,0));
        dialog.ShowDialog();
        return advance;
    }

    void ResetSeason(Season season)
    {
        if(season.SeasonDecision is not {} decision)return;
        if(decision.Grouped && !Confirm($"将「{season.Name}」还原为「{decision.Series}」第 {decision.Number} 季？各季的文件、进度和评价都会保留。"))return;
        void Reset(){
            var error=SeasonLinks.Undo(state,season,()=>FlushEdits(season));
            if(error!=""){Warn(error);return;}
            Render(true);
            if(!decision.Grouped && SeasonLinks.Find(state).FirstOrDefault(x=>x.Next==season) is {} item)ReviewSeason(item);
            else Toast(decision.Grouped?"已还原季度分组。":"已取消保持独立。");
        }
        if(decision.Grouped)WithSnapshot(Reset);else Reset();
    }
}
