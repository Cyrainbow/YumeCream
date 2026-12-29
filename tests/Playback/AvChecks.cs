using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace AnimeDesk;

partial class PlayerWindow
{
    delegate bool VisitDisplay(nint display,nint dc,nint bounds,nint data);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(nint dc,nint clip,VisitDisplay visit,nint data);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint hwnd,out MonitorRect rect);

    // Standalone interactive hardware test. Never change OS sound, HDR or display settings.
    static int RunAv(Application app,string path,string output,int seconds,bool device)
    {
        path=Path.GetFullPath(path);
        if(!File.Exists(path)||seconds<5)return 2;
        var dir=Directory.CreateDirectory(Path.Combine(Path.GetFullPath(output),"AV-"+Guid.NewGuid().ToString("N")));
        Directory.SetCurrentDirectory(dir.FullName);
        Console.WriteLine(dir.FullName);
        var player=new PlayerWindow(new([new PlayerItem("av",path,"音画测试","测试")],0,
            dir.FullName,Path.GetFullPath("captures"),Silent:!device));
        // Also mute this disposable player before any media opens. Never
        // manipulate the Windows volume, default endpoint or mute state.
        player._prefs.Muted=true;
        player._prefs.Volume=0;
        PlaceTestWindow(player);
        player.Width=540;player.Height=320;
        player.Loaded+=async (_,_)=>{
            int result=0;
            try{await player.ExerciseAv(seconds,device);}
            catch(Exception ex){Log("FAIL "+ex);result=1;}
            finally{player.Close();await player.ClosedTask;app.Shutdown(result);}
        };
        return app.Run(player);
    }

    async Task ExerciseAv(int seconds,bool device)
    {
        await WaitFor(()=>_loaded && Position>.4,"playing with a real video output");
        Log($"duration={_duration:F2} decoder={Core.Get("hwdec-current")} vo={Core.Get("current-vo")} ao={Core.Get("current-ao")} primaries={Core.Get("video-params/primaries")} transfer={Core.Get("video-params/gamma")} peak={Core.Get("video-params/sig-peak")}");
        Check(Core.Get("video-params/primaries")=="bt.2020" && Core.Get("video-params/gamma")=="pq" &&
            Core.Get("current-vo")=="gpu-next","HDR10 input and GPU output");
        Check(Core.Get("current-ao")== (device?"wasapi":"null") && Core.Get("mute")=="yes",
            device?"muted WASAPI playback":"silent audio clock");
        Check(Math.Abs(_duration-5400)<1,"90 minute fixture");
        var displays=new List<MonitorInfo>();
        EnumDisplayMonitors(0,0,(handle,_,_,_)=>{
            var display=new MonitorInfo{cbSize=Marshal.SizeOf<MonitorInfo>()};
            if(GetMonitorInfo(handle,ref display))displays.Add(display);
            return true;
        },0);
        Log($"displays={displays.Count}");
        var main=new WindowInteropHelper(this).Handle;
        var controls=new WindowInteropHelper(_ui).Handle;
        var ordered=displays.OrderByDescending(d=>d.Monitor.Left).ToList();
        foreach(var display in ordered){
            var work=display.Work;
            Check(SetWindowPos(main,1,work.Left+50,work.Top+55,680,405,0x10),"move player without activation");
            await Task.Delay(650);
            Check(GetWindowRect(main,out var video)&&video.Left>=work.Left&&video.Right<=work.Right&&
                  video.Top>=work.Top&&video.Bottom<=work.Bottom,"video stays on destination display");
            Check(GetWindowRect(controls,out var bar),"control bounds available");
            var dpi=VisualTreeHelper.GetDpi(this).DpiScaleX;
            var pad=(int)Math.Round(5*dpi);
            Log($"display left={work.Left} scale={dpi} insets={bar.Left-video.Left},{bar.Top-video.Top},{video.Right-bar.Right},{video.Bottom-bar.Bottom}");
            Check(new[]{bar.Left-video.Left,bar.Top-video.Top,video.Right-bar.Right,video.Bottom-bar.Bottom}
                .All(v=>Math.Abs(v-pad)<=2),"controls follow the video across displays");
        }
        if(displays.Count<2)Log("SKIP cross-monitor check: single display");
        async Task SampleClock(int duration)
        {
            var start=Position;
            var clock=Stopwatch.StartNew();
            var offsets=new List<double>();
            while(clock.Elapsed.TotalSeconds<duration){
                await Task.Delay(250);
                if(_closed || !_loaded || _ended)throw new Exception("Playback stopped unexpectedly");
                var offset=Math.Abs(Core.Number("avsync",double.NaN));
                if(double.IsFinite(offset))offsets.Add(offset);
            }
            var played=Position-start;
            Check(offsets.Count>=duration*2 && Math.Abs(played-clock.Elapsed.TotalSeconds)<1.5,"continuous media and audio clock samples");
            offsets.Sort();
            var p95=offsets[(int)(offsets.Count*.95)];
            Log($"start={start:F2}s played={played:F2}s samples={offsets.Count} avsync absolute p95={p95*1000:F1}ms max={offsets.Last()*1000:F1}ms drops={Core.Get("frame-drop-count")}");
            Check(p95<.1,"sustained absolute A/V offset below 100 ms at p95");
        }
        foreach(var target in new[]{2700,5310,60}){
            Jump(target);
            await WaitFor(()=>_seekTarget is null && Math.Abs(Position-target)<3,"settled seek at "+target);
            await Task.Delay(800);
            await SampleClock(target==60?seconds:5);
        }
    }
}
