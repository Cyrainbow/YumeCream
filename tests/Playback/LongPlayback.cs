using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace AnimeDesk;

partial class PlayerWindow
{
    static int RunLong(Application app,string path,string output)
    {
        path=Path.GetFullPath(path);
        if(!File.Exists(path))
        {
            Console.Error.WriteLine("Pass the file produced by samples.ps1 -Long.");
            return 2;
        }
        var evidence=Directory.CreateDirectory(Path.Combine(Path.GetFullPath(output),"AnimeDesk-Long-"+Guid.NewGuid().ToString("N")));
        Directory.SetCurrentDirectory(evidence.FullName);
        Console.WriteLine(evidence.FullName);
        var subtitle=Path.GetFullPath("late-cue.srt");
        File.WriteAllText(subtitle,"1\n01:00:01,000 --> 01:00:03,000\n一小时后的字幕\n");
        var items=new[]
        {
            new PlayerItem("long-1",path,"长片定位","第 1 集",3602,true),
            new PlayerItem("long-2",path,"长片定位","第 2 集",715)
        };
        var player=new PlayerWindow(new(items,0,Path.GetFullPath("player"),Path.GetFullPath("captures"),Silent:true));
        PlaceTestWindow(player);
        var reports=new List<PlayerProgress>();
        player.Progress+=p=>{
            reports.Add(p);
            Log($"sample {p.Item.Id} {p.Position:F2}/{p.Duration:F2} watched={p.From:F2}..{p.To:F2} flush={p.Flush} end={p.Ended}");
        };
        player.Loaded+=async (_,_)=>{
            var result=0;
            try
            {
                await player.ExerciseLong(subtitle,reports);
                player.Close();
                Check(reports.Last() is {Flush:true,Item.Id:"long-2"} && Math.Abs(reports.Last().Position-3602)<1,
                    "closing flushes the one-hour resume point");
                var reopen=new PlayerWindow(new(items,1,Path.GetFullPath("player"),Path.GetFullPath("captures"),
                    StartSeconds:reports.Last().Position,Silent:true));
                try
                {
                    PlaceTestWindow(reopen);
                    reopen.Show();
                    await WaitFor(()=>reopen._loaded && reopen._seekTarget is null && reopen.Position>=3602,"new window resumes beyond one hour");
                    Check(Math.Abs(reopen._track.Delay-2)<.01,"subtitle sync survives reopening the player");
                    Check(Math.Abs(reopen.Core.Number("speed")-1)<.01,"new playback window starts at normal speed");
                }
                finally {reopen.Close();await reopen.ClosedTask;}
            }
            catch(Exception ex) {Log("FAIL "+ex);result=1;}
            finally
            {
                if(!player._closed) player.Close();
                await player.ClosedTask;
                app.Shutdown(result);
            }
        };
        return app.Run(player);
    }

    async Task ExerciseLong(string subtitle,List<PlayerProgress> reports)
    {
        await WaitFor(()=>_loaded && _seekTarget is null && Position>=3602,"initial resume reaches an actual one-hour video position");
        TogglePause();
        Check(Math.Abs(_duration-5400)<1 && _ui.Elapsed.Text.Contains("1:30:00"),"input contains ninety minutes and hour-length labels render");
        AddSubtitle(subtitle);
        Jump(3602);
        await WaitFor(()=>_seekTarget is null && Core.Get("sub-text").Contains("一小时后的字幕"),"external subtitle cue renders after one hour");
        Menu("字幕同步",true);
        for(var i=0;i<20;i++) Click(_ui.Options.Children.OfType<Button>().ElementAt(2));
        Check(Math.Abs(Core.Number("sub-delay")-2)<.01,"subtitle sync menu moves delay by two seconds");
        Jump(3604);
        await WaitFor(()=>_seekTarget is null && Core.Get("sub-text").Contains("一小时后的字幕"),"delayed subtitle renders at the new timestamp");
        Snap("long-seek-sync");
        Capture(false);
        ClosePanel();
        SetSpeed(1.5);
        Jump(5397);
        await WaitFor(()=>_seekTarget is null,"seek just before end");
        TogglePause();
        await WaitFor(()=>_index==1 && _loaded && _seekTarget is null,"natural end starts the consecutive item");
        Check(Position>=714 && Position<720,"automatic next resumes the unfinished cut instead of resetting it");
        await WaitFor(()=>reports.Any(p=>p.Item.Id=="long-2"),"consecutive episode reports progress");
        Check(reports.Where(p=>p.Item.Id=="long-2").All(p=>p.Position>=714),
            "automatic next never overwrites the checkpoint with the start");
        Check(reports.Count(p=>p.Ended && p.Item.Id=="long-1")==1 &&
            reports.Where(p=>p.Item.Id=="long-1").All(p=>p.To-p.From<5),"one end report and no false watched interval between distant seeks");
        Check(Math.Abs(Core.Number("speed")-1.5)<.01,"rate persists across episode loads");
        TogglePause();
        Jump(5397);
        await WaitFor(()=>_seekTarget is null,"seek near the final episode's end");
        TogglePause();
        await WaitFor(()=>_ended,"final episode stays at EOF");
        TogglePause();
        await WaitFor(()=>_loaded && !_ended && Position<2,"replay starts at zero after EOF");
        Check(Math.Abs(Core.Number("speed")-1.5)<.01,"rate persists when replaying in the same player window");
        TogglePause();
        Jump(3602);
        await WaitFor(()=>_seekTarget is null && Math.Abs(Position-3602)<.75,"settled seek before close");
    }

    static void PlaceTestWindow(PlayerWindow player)
    {
        player.ShowActivated=false;
        player._ui.ShowActivated=false;
        if(SystemParameters.VirtualScreenLeft>=0)return;
        player.WindowStartupLocation=WindowStartupLocation.Manual;
        player.Left=SystemParameters.VirtualScreenLeft+70;
        player.Top=75;
        player.Width=870;
        player.Height=520;
    }
}
