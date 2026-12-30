using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using AnimeDesk;

namespace YumeCream.Mini;

// The mini process has no access to the library model. Its sole transport is
// the pair of anonymous pipes inherited from the launcher, never an open port.
internal sealed class Program
{
    readonly Application app = new() { ShutdownMode=ShutdownMode.OnExplicitShutdown };
    readonly DispatcherTimer timer=new() { Interval=TimeSpan.FromMilliseconds(90) };
    readonly StreamWriter output=new(Console.OpenStandardOutput(),new UTF8Encoding(false)){AutoFlush=true};
    MiniWindow? window;
    SilentVideo? video;
    MiniSettings options=new();
    MiniClip? clip;
    bool pauseNextOpen,hidden,edge,wasRunning,edgeRunning,started,closing,ending,nextPending,playOnReady;
    double speed=1,subPos=100;
    long lastUpdate,loadTime;
    [STAThread] static int Main(string[] args)
    {
        if(args is not ["--stdio-v1"] || !Console.IsInputRedirected || !Console.IsOutputRedirected)return 2;
        try{return new Program().Run();}catch{return 1;}
    }
    int Run()
    {
        app.DispatcherUnhandledException+=(_,e)=>{e.Handled=true;Finish("error");};
        timer.Tick+=(_,_)=>Poll();
        app.Startup+=async (_,_)=>{
            _=Task.Run(ReadCommands);
            var loaded=await LocalPlayerCore.LoadAsync();
            if(!loaded.Loaded)Finish("error");else if(!closing)Send("ready");
        };
        return app.Run();
    }
    async Task ReadCommands()
    {
        try {
            using var input=new StreamReader(Console.OpenStandardInput(),new UTF8Encoding(false,true));
            while(await input.ReadLineAsync() is {Length:>0 and <=524288} line){
                var data=JsonSerializer.Deserialize<MiniCommand>(line);
                if(data==null||data.Version!=1)break;
                if(await app.Dispatcher.InvokeAsync(()=>{
                    try{Receive(data);}catch{Finish("error");}
                    return closing;
                },DispatcherPriority.Send))return;
            }
        }catch(Exception){ /* EOF or malformed input must not leave an orphaned viewer. */ }
        if(!app.Dispatcher.HasShutdownStarted)_=app.Dispatcher.BeginInvoke(()=>Finish("orphan"),DispatcherPriority.Send);
    }
    void Receive(MiniCommand cmd)
    {
        if(closing)return;
        switch(cmd.Kind){
            case "open" when cmd.Clip!=null:
                if(!LocalPlayerCore.IsLoaded){Finish("error");return;}
                if(window==null){
                    options=cmd.Settings??new();
                    options.Normalize();options.Pass=false;
                    // One process, one face selection. Never pass a font path through IPC.
                    UiTypeface.SelectOverlayFont(cmd.UseMiSans);
                    window=new MiniWindow(options,Action);
                    window.Closing+=(_,e)=>{if(!closing){e.Cancel=true;app.Dispatcher.BeginInvoke(()=>Action("close",0));}};
                    var handle=new WindowInteropHelper(window).EnsureHandle();
                    video=new SilentVideo(handle,cmd.Clip.Software);
                }
                hidden|=cmd.Hidden;
                Start(cmd.Clip);
                break;
            case "hide": Conceal(cmd.HideRequest);break;
            case "show":
                if(!hidden){window?.RevealFromTray();return;}
                hidden=false;
                playOnReady=options.ResumeOnShow&&wasRunning;
                if(clip==null||nextPending)pauseNextOpen=!options.ResumeOnShow;
                if(started&&video!=null&&!nextPending){
                    video.Play(playOnReady&&!edge&&!ending);
                    window!.Show();
                    Send("progress");
                }
                break;
            case "pass": if(!hidden)window?.SetPass(!options.Pass); break;
            case "release": window?.SetPass(false);break;
            case "return" when !hidden&&started&&!nextPending:Action("return",0);break;
            case "shutdown": Finish("shutdown");break;
        }
    }
    void Start(MiniClip item)
    {
        clip=item;
        started=ending=nextPending=false;
        speed=Math.Clamp(item.Speed,.25,4);
        playOnReady=item.Playing&&!pauseNextOpen&&!hidden&&!edge;
        pauseNextOpen=false;
        loadTime=Environment.TickCount64;
        // libmpv schedules the first frame during load. Applying the rate on
        // Ready would already have timed that frame at the previous speed.
        video!.Speed(speed);
        video.Load(item.Path,item.Start,item.Subtitles,item.Preferred,item.SubHidden,item.Delay,item.Language);
        timer.Start();
    }
    void Conceal(long request=0)
    {
        if(hidden){Send("hidden",hideRequest:request);return;}
        hidden=true;
        wasRunning=started?video?.Playing==true:playOnReady;
        playOnReady=edge=edgeRunning=false;
        window?.Hide();
        video?.Play(false);
        Send("hidden",hideRequest:request);
    }
    void Action(string op,double value)
    {
        if(closing)return;
        if(op=="boss"){
            if(!hidden){Conceal();Send("boss");}
            return;
        }
        if(op=="settings"){if(started)video?.Layout(options.SubtitleScale*(window?.SubtitleFactor??1),subPos);Send("settings",true);return;}
        if(op=="layout"){subPos=Math.Clamp(value,0,100);if(started)video?.Layout(options.SubtitleScale*(window?.SubtitleFactor??1),subPos);return;}
        if(op=="close"){Finish(options.ExitOnClose?"exit":"detail");return;}
        if(op=="return"&&!hidden){Finish("return");return;}
        if(!started||hidden||nextPending||video==null||clip==null)return;
        switch(op){
            case "toggle":
                if(ending){Start(clip with {Start=0,Playing=true});return;}
                video.Play(!video.Playing);break;
            case "seek":
                ending=false;
                video.Seek(Math.Clamp(value,0,Math.Max(0,video.Duration-.04)));break;
            case "speed":speed=Math.Clamp(value,.25,4);video.Speed(speed);break;
            case "next" when clip.HasNext:Next();return;
            case "subtitle": video.Subtitle(value<0?"no":((int)value).ToString(CultureInfo.InvariantCulture));break;
            case "edge":
                if(value>0&&options.PauseEdge&&!edge){edge=true;edgeRunning=video.Playing;video.Play(false);}
                else if(value<=0&&edge){edge=false;if(edgeRunning&&!ending)video.Play(true);edgeRunning=false;}
                break;
        }
        Send(op=="seek"?"seek":"progress");
    }
    void Next(){
        if(nextPending||hidden)return;
        video!.Play(false);nextPending=true;
        Send("next");
    }
    void Poll()
    {
        if(closing||video==null||clip==null||window==null||nextPending)return;
        video.Tick();
        if(!video.Ready){
            if(Environment.TickCount64-loadTime>30000)Finish("error");
            return;
        }
        if(!started){
            started=true;
            video.Layout(options.SubtitleScale*window.SubtitleFactor,subPos);
            video.Play(playOnReady&&!hidden&&!edge);
            window.Update(View());
            if(!hidden)window.Show();
            Send("loaded");
        }
        if(video.Ended&&!ending&&!hidden){
            ending=true;video.Play(false);Send("ended");
            if(clip.AutoNext&&clip.HasNext){Next();return;}
            if(!clip.HasNext&&options.EndMode is "detail" or "tray"){Finish(options.EndMode);return;}
        }
        if(!hidden)window.Update(View());
        if(Environment.TickCount64-lastUpdate>=850)Send("progress");

        MiniView View()=>new(video.Ready,video.Playing,ending,clip.HasNext,video.Position,video.Duration,
            video.Aspect,speed,video.SubtitleId,video.Tracks);
    }
    void Send(string kind,bool withSettings=false,long hideRequest=0)
    {
        lastUpdate=Environment.TickCount64;
        var pos=started?video!.Position:clip?.Start??0;
        var duration=started?video!.Duration:0;
        var msg=new MiniEvent(kind,clip?.Index??-1,pos,duration,started&&video!.Playing,ending,speed,
            withSettings?options:null,started?video!.PreferredSubtitle:"",started?video!.SubtitleHidden:clip?.SubHidden==true,hideRequest);
        output.WriteLine(JsonSerializer.Serialize(msg));
    }
    void Finish(string kind)
    {
        if(closing)return;
        closing=true;
        timer.Stop();
        try {
            window?.Hide();
            try{video?.Play(false);}catch{kind="error";}
            if(kind!="orphan")Send(kind,true);
        }catch{kind="error";}
        finally{
            var old=video;video=null;
            int code=kind=="error"?1:0;
            if(old!=null&&!app.Dispatcher.HasShutdownStarted)_=FinishShutdownAsync(old,code);
            else{try{old?.Dispose();}finally{app.Shutdown(code);}}
        }
    }
    async Task FinishShutdownAsync(SilentVideo old,int code)
    {
        try{await Task.WhenAny(Task.Run(old.Dispose),Task.Delay(3000));}
        finally{app.Shutdown(code);}
    }
}
