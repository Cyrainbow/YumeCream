using System.Windows;
using System.Windows.Controls;

namespace AnimeDesk;

internal sealed partial class Shell
{
    // Exercise the public navigation seam, without inspecting GalleryPage internals.
    async Task CheckGalleryEntry(Action<string> report)
    {
        var before=(state.History.Count,state.History.Sum(h=>h.Seconds));
        foreach(var destination in new[]{"截图库","首页","截图库"}){
            Navigate(destination);
            await Task.Delay(260);
            UpdateLayout();
            if(page!=destination||pageHost.Content is not FrameworkElement { IsVisible:true })
                throw new InvalidOperationException("Navigation did not activate "+destination);
        }
        if(before!=(state.History.Count,state.History.Sum(h=>h.Seconds)))
            throw new InvalidOperationException("Browsing changed watch history");
        report("PASS gallery navigation and watch isolation");
        CheckSourceChoices();
        report("PASS gallery season and identical episode labels");
    }

    void CheckSourceChoices()
    {
        GallerySource[] sources=[
            new("a","第一季","","","",""),new("a","第一季","1a","第 1 集","",""),
            new("b","第二季","","","",""),new("b","第二季","1b","第 1 集","",""),
            new("b","第二季","1b","第 1 集","v2","高清")
        ];
        foreach(bool chooseFile in new[]{false,true}){
            Window Open(string title,FrameworkElement form,double width){
                var d=Dialog(title,form,width);
                d.ContentRendered+=(_,_)=>{
                    var boxes=Find(form).ToArray();
                    if(chooseFile)boxes[1].SelectedIndex=1;
                    boxes[0].SelectedIndex=1;
                    if(chooseFile){boxes[1].SelectedIndex=1;boxes[2].SelectedIndex=1;}
                    DialogFrame.Answer(d,true);
                };
                return d;
            }
            var result=new GalleryDialogs(Open,Choose,Toast).Source(sources);
            if(result?.SeasonId!="b"||result.EpisodeId!=(chooseFile?"1b":"")||result.FileId!=(chooseFile?"v2":""))
                throw new InvalidOperationException("Old gallery source after changing season");
        }

        static IEnumerable<ComboBox> Find(DependencyObject node)
        {
            if(node is ComboBox box){yield return box;yield break;}
            for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);i++)
                foreach(var child in Find(System.Windows.Media.VisualTreeHelper.GetChild(node,i)))yield return child;
        }
    }
}
