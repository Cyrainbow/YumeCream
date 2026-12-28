using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AnimeDesk;
using Screen = System.Windows.Forms.Screen;

namespace YumeCream.Mini;

// Compiled only in a disposable copy. Exercise the same overlay, pagination
// and window movement as the product without creating a player or a library.
internal sealed partial class MiniWindow
{
    [STAThread]
    static int Main(string[] args)
    {
        if(args is not ["fallback" or "optional" or "rejected"])return 2;
#if !VERIFY
        throw new InvalidOperationException("Run the overlay checks only in an isolated verification build.");
#else
        var output=Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,args[0])).FullName;
        using var log=new StreamWriter(Path.Combine(output,"verify.txt")){AutoFlush=true};
        Application app=new(){ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Startup+=async (_,_)=>{
            try{
                var watch=Stopwatch.StartNew();
                UiTypeface.SelectOverlayFont(args[0]!="fallback");
                log.WriteLine($"font selection {watch.Elapsed.TotalMilliseconds:F1} ms");
                if(UiTypeface.UsesMiSans!=(args[0]=="optional"))throw new InvalidOperationException("Wrong font");
                if(args[0]=="fallback"&&LocalMiSans.Current.Selected)throw new InvalidOperationException("Host did not opt in");
                if(args[0]=="rejected"&&!LocalMiSans.Current.Rejected)throw new InvalidOperationException("Invalid font was not checked");
                var window=new MiniWindow(new MiniSettings(),(action,_)=>{
                    if(action=="boss")throw new InvalidOperationException("Unexpected edge protection failure");
                });
                await window.CheckOverlay(log,output);
                window.Close();
                log.WriteLine("PASS independent overlay");
                app.Shutdown(0);
            }catch(Exception ex){log.WriteLine(ex);app.Shutdown(1);}
        };
        return app.Run();
#endif
    }

    [DllImport("user32")] static extern int GetWindowRgn(nint hwnd,nint region);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(nint hwnd,uint attribute,out int value,int size);
    void CheckFrame(bool hidden)
    {
        var region=CreateRectRgn(0,0,1,1);
        if(region==0)throw new InvalidOperationException("Cannot allocate region probe");
        try{
            var kind=GetWindowRgn(host,region);
            const int noRegion=0,empty=1,polygon=3;
            if(kind!=(hidden?empty:systemCorners?noRegion:polygon))
                throw new InvalidOperationException($"Unexpected video region {kind} while hidden={hidden}");
            if(systemCorners && (DwmGetWindowAttribute(host,CornerPreference,out var hint,sizeof(int))!=0 ||
                hint!=(hidden?DefaultCorners:RoundSmall)))
                throw new InvalidOperationException("Unexpected DWM outline or shadow hint");
            if(!hidden && (ui.Surface.Clip is RectangleGeometry)!=systemCorners)
                throw new InvalidOperationException("Control clip does not match the video host");
        }finally{DeleteObject(region);}
    }

    async Task CheckOverlay(TextWriter log,string output)
    {
        Show();
        tick.Stop();
        int display=0;
        var monitors=Screen.AllScreens.OrderBy(s=>s.Bounds.Left).ToList();
        if(monitors.Count>1)monitors.Add(monitors[0]);
        foreach(var screen in monitors){
            var area=screen.WorkingArea;
            double dpi=Scale(area);
            var target=Fit(area,384*dpi,area.Left+40,area.Top+50);
            ApplyBounds(target);
            log.WriteLine($"requested={target} immediate={Read(host)}");
            await Task.Delay(220);
            if(Read(host)!=target)throw new InvalidOperationException($"Cross-screen size changed to {Read(host)}");
            CheckFrame(false);
            foreach(var edge in new[]{"full","strip"}){
                settings.Edge=edge;
                ConcealEdge(true);
                CheckFrame(true);
                if(ui.Surface.IsVisible || ui.EdgeTab.IsVisible!=(edge=="strip"))
                    throw new InvalidOperationException("Edge cue leaked controls or was hidden");
                RevealFromTray();
                CheckFrame(false);
                if(!ui.Surface.IsVisible || ui.EdgeTab.IsVisible || Read(host)!=target)
                    throw new InvalidOperationException("Mini player did not restore at its original size");
            }
            settings.Edge="off";
            log.WriteLine($"PASS mini frame native={systemCorners}, DPI={dpi}, hide and reveal both edge modes");
            Menu();
            await Task.Delay(220);
            if(!area.Contains(Read(host))||Read(host)!=Read(layer))throw new InvalidOperationException("Misaligned video and controls");
            CheckAndSave((FrameworkElement)ui.Content,dpi,$"display-{++display}");
            CloseMenu();
            Hint("继续播放 · 01:25");
            await Task.Delay(100);
            CheckAndSave((FrameworkElement)ui.Content,dpi,$"hint-{display}");
        }

        // For DPIs that have no physical monitor, use the production menu
        // detached from its Window. Both backgrounds are synthetic video fields.
        var narrow=Screen.FromHandle(host).WorkingArea;
        ApplyBounds(Fit(narrow,208*Scale(narrow),narrow.Left+40,narrow.Top+50));
        await Task.Delay(200);
        Menu("播放速度");
        await Task.Delay(200);
        if(turnPage==null)throw new InvalidOperationException("No menu pager");
        turnPage(1);
        await Task.Delay(150);
        CheckAndSave((FrameworkElement)ui.Content,Scale(narrow),"small-paged");
        var content=(FrameworkElement)ui.Content;
        ui.Content=null;
        foreach(var factor in new[]{1d,1.25,1.5}){
            foreach(bool light in new[]{false,true}){
                var stage=new Grid{Background=light?Brushes.WhiteSmoke:Brushes.Black};
                TextElement.SetFontFamily(stage,ui.FontFamily);
                TextElement.SetFontWeight(stage,ui.FontWeight);
                TextElement.SetFontSize(stage,ui.FontSize);
                TextElement.SetForeground(stage,ui.Foreground);
                VisualTreeHelper.SetRootDpi(stage,new DpiScale(factor,factor));
                stage.Children.Add(content);
                var size=new Size(208,117);
                stage.Measure(size);
                stage.Arrange(new Rect(size));
                stage.UpdateLayout();
                CheckAndSave(stage,factor,$"offscreen-{factor*100:F0}-{(light?"light":"dark")}");
                stage.Children.Clear();
            }
        }

        void CheckAndSave(FrameworkElement root,double scale,string name)
        {
            var image=new RenderTargetBitmap(Round(root.ActualWidth*scale),Round(root.ActualHeight*scale),
                96*scale,96*scale,PixelFormats.Pbgra32);
            image.Render(root);
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using var stream=File.Create(Path.Combine(output,name+".png"));
            png.Save(stream);
            var audit=GlyphAudit.Check(root,name,scale);
            if(audit.DoubleLabels==0||audit.Regular!=audit.TextRuns)throw new InvalidOperationException("Unexpected sampling or weight");
            if(ui.Panel.Visibility==Visibility.Visible&&ui.Entries.ActualHeight+10>ui.Panel.ActualHeight+1)
                throw new InvalidOperationException("Menu clipped");
            log.WriteLine($"{name} {audit}");
        }
    }
}
