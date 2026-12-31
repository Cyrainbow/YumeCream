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
    }
}
