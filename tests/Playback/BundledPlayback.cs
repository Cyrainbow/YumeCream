#if VERIFY
// BundledPlayback.ps1 links this file as the verification entry point in its
// disposable copy. The application, its SQLite store and libmpv are real.
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static AnimeDesk.Ui;

namespace AnimeDesk;

static class PlaybackProbe
{
    internal static void Require(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        File.AppendAllText(Path.Combine(Environment.GetEnvironmentVariable("ANIME_TEST_ROOT")!, "verify.log"), "OK " + name + "\n");
    }

    internal static async Task Wait(Func<bool> condition, string name)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed.TotalSeconds > 20) throw new TimeoutException(name);
            await Task.Delay(50);
        }
        Require(true, name);
    }
}

internal sealed partial class Shell
{
    static void CheckPlaybackEvents()
    {
        var events=new PlaybackEvents();
        var loaded=new MpvClient.Signal(MpvClient.Event.FileLoaded);
        var seek=new MpvClient.Signal(MpvClient.Event.Seek);
        var error=new MpvClient.Signal(MpvClient.Event.EndFile,MpvClient.EndReason.Error,-15,7);
        events.Expect(7);
        events.Route(new(MpvClient.Event.StartFile,Entry:7),true,false,true);
        events.Expect(8);
        PlaybackProbe.Require(events.Route(loaded,true,false,true)==PlaybackEvents.Step.Ignore&&
            events.Route(error,true,false,true)==PlaybackEvents.Step.Ignore,"late load and end do not reopen the old entry");
        events.Route(new(MpvClient.Event.StartFile,Entry:8),true,false,true);
        PlaybackProbe.Require(events.Route(loaded,true,false,true)==PlaybackEvents.Step.Ready&&
            events.Route(seek,false,true,true)==PlaybackEvents.Step.Seek,"current load and seek reach active entry");
        error=error with{Entry=8};
        PlaybackProbe.Require(events.Route(error,true,false,true)==PlaybackEvents.Step.RetrySoftware&&
            events.Route(error,true,false,false)==PlaybackEvents.Step.Failed&&
            events.Route(error,false,true,true)==PlaybackEvents.Step.Failed,"only one opening recovery for video errors");
    }

    async Task VerifyContendedCheckpoint(PlayerWindow active,MediaFile file)
    {
        // Hold a real writer until the dispatcher services an input callback.
        // The watchdog only releases a stalled test; it must never win.
        var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writer=Task.Run(async ()=>{
            using var db=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{
                DataSource=Path.Combine(profile.Root,"library.sqlite3"),Pooling=false,
                Mode=Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite}.ToString());
            db.Open();
            using var hold=db.BeginTransaction();
            ready.SetResult();
            bool pump=await Task.WhenAny(release.Task,Task.Delay(3200))==release.Task;
            hold.Rollback();
            return pump;
        });
        double position;
        try{
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(6));
            active.FlushProbe();
            position=file.Position;
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Input);
        }finally{release.TrySetResult();}
        PlaybackProbe.Require(await writer,"input serviced before the independent SQLite writer released");
        using var reader=new Store(profile.Root);
        await PlaybackProbe.Wait(()=>reader.Load().History.Any(h=>h.FileId==file.Id&&h.Position>=position),
            "deferred checkpoint reaches disk after contention");
    }

    async Task VerifyInterruptedStart(MediaFile file)
    {
        var request=new PlayerRequest([new(file.Id,file.Path,"Start probe","02")],0,
            profile.Root,Local("shots"),Silent:true,Hold:true);
        var settings=Local("player.json");
        var saved=File.ReadAllBytes(settings);
        var processMode=RenderOptions.ProcessRenderMode;
        bool Clean()=>!Application.Current.Windows.Cast<Window>().Any(w=>w is PlayerWindow or PlaybackOverlay)
            && saved.SequenceEqual(File.ReadAllBytes(settings));
        foreach(bool createHandle in new[]{false,true})
        {
            var probe=new PlayerWindow(request){Width=681};
            if(createHandle){
                var handle=new System.Windows.Interop.WindowInteropHelper(probe).EnsureHandle();
                var source=System.Windows.Interop.HwndSource.FromHwnd(handle);
                PlaybackProbe.Require(source?.CompositionTarget?.RenderMode==System.Windows.Interop.RenderMode.SoftwareOnly&&
                    RenderOptions.ProcessRenderMode==processMode,"only the empty WPF video host skips its own GPU surface");
            }
            probe.Close();
            PlaybackProbe.Require(probe.Released&&Clean(),createHandle
                ?"close before Loaded releases the HWND and overlay without saving"
                :"close before Show releases the unowned overlay without saving");
        }

        // Deliberately bypass the shell's preload. The real DLL resolver refuses
        // the unverified core. Show must unwind before the failure closes WPF.
        var failed=new PlayerWindow(request){Width=681};
        int notices=0;
        var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(80)};
        timer.Tick+=(_,_)=>{
            var alert=Application.Current.Windows.OfType<Window>().FirstOrDefault(w=>
                w.IsVisible&&w.Title=="无法播放"&&(w.Owner==failed||w.Owner==null));
            if(alert==null)return;
            notices++;
            alert.Close();
        };
        timer.Start();
        try{
            failed.Show();
            await PlaybackProbe.Wait(()=>failed.Released,"uninitialized core closes without a secondary Show error");
        }finally{timer.Stop();}
        PlaybackProbe.Require(failed.StartFailed&&notices==1&&Clean()&&IsVisible&&!LocalPlayerCore.IsLoaded,
            "failed startup reports once and keeps the library, settings and lazy core intact");
    }

    async Task Verify()
    {
        var log = Local("verify.log");
        try
        {
            var phase = Environment.GetEnvironmentVariable("YC_TEST_PHASE");
            bool identity=phase=="identity";
            var media = Path.Combine(AppContext.BaseDirectory, identity?"identity-fixture":"fixture");
            PlaybackProbe.Require(profile.Test && profile.Portable && profile.Root == Path.Combine(AppContext.BaseDirectory, identity?"identity-profile":"profile") &&
                phase is "first" or "restart" or "mini" or "mini-restart" or "identity", "isolated verification build");
            if (phase=="first"||identity)
            {
                if(!identity){
                    CheckPlaybackEvents();
                    PlaybackProbe.Require(SubtitleChecks.Run() == 0, "subtitle names, priorities and ambiguous matches");
                }
                PlaybackProbe.Require(state.Seasons.Count == 0, "fresh local library");
                pref.Offline = true;
                pref.WatchFolders = false;
                await Import([media]);
                new PlayerPrefs {
                    Software = true, Width = 720, Height = 405,
                    Left = SystemParameters.VirtualScreenLeft + 30, Top = SystemParameters.VirtualScreenTop + 30
                }.Save(profile.Root);
            }
            PlaybackProbe.Require(File.Exists(Path.Combine(AppContext.BaseDirectory,"libmpv-2.dll")) && !LocalPlayerCore.IsLoaded, "bundled core present and lazy");
            if (state.Seasons.Count != 1)
            {
                // Keep identifiers, titles and paths out of Actions logs.
                var files = state.Seasons.SelectMany(s => s.Episodes).SelectMany(e => e.Files).ToArray();
                int timeouts = files.Count(f => f.Reason == "名称复杂，请确认");
                throw new InvalidOperationException($"Expected one fixture season, found {state.Seasons.Count}. " +
                    $"Files {files.Length}, pending {files.Count(f => f.Pending)}, parse timeouts {timeouts}.");
            }
            var season = state.Seasons.Single();
            var intro = season.Episodes.Single(e => e.Number == 1);
            var episode = season.Episodes.Single(e => e.Number == 2);
            var file = episode.Files.Single();
            PlaybackProbe.Require(season.Episodes.Count == 2 && intro.Kind == "正片" && episode.Kind == "正片" &&
                !file.Pending && file.Problem == "" && pref.Offline, "consecutive episodes recognized in offline library");
            if(identity){
                await VerifyChangedQueue(season,intro,episode,file);
                await VerifyLegacyCut(season,episode,file);
                File.AppendAllText(log,"PASS identity\n");
                Close();
                return;
            }
            if(phase=="first")await VerifyInterruptedStart(file);
            if (phase == "mini")
            {
                await VerifyMini(season,intro,episode,file);
                if(Environment.GetEnvironmentVariable("YC_HANDOFF_ROUNDS") is {Length:>0} requested)
                {
                    if(!int.TryParse(requested,out int rounds)||rounds is <1 or >30)
                        throw new ArgumentOutOfRangeException("YC_HANDOFF_ROUNDS","Expected 1 through 30.");
                    await VerifyHandoffRounds(season,episode,file,rounds,log);
                }
                // Exercise the exit policy through the same message handler as the
                // global hotkey. This test never takes over the user's keyboard.
                pref.Resume=true;
                miniOptions.ExitOnBoss=true;
                Play(season,episode,file,at:14,silent:true,miniOnly:true);
                await PlaybackProbe.Wait(()=>mini?.Latest is {Playing:true,Position:>14.4},"mini playing before exit");
                Closed+=(_,_)=>{
                    if(quietExit&&bossHidden&&mini==null&&File.Exists(GuardFile))
                        File.AppendAllText(log,"PASS mini\n");
                };
                bool handled=false;
                ProcessMiniKey(0,0x312,BossId,0,ref handled);
                PlaybackProbe.Require(handled,"boss key dispatched to save and exit");
                return;
            }
            if (phase == "mini-restart")
            {
                PlaybackProbe.Require(pref.Resume&&File.Exists(GuardFile)&&file.Position>14.4,
                    "saved mini position and persistent guard with startup resume enabled");
                await ResumeOnStartup();
                PlaybackProbe.Require(player==null&&mini==null&&!LocalPlayerCore.IsLoaded,
                    "startup resume stays blocked after boss-key exit");
                File.AppendAllText(log, "PASS mini-restart\n");
                Close();
                return;
            }
            if (phase == "restart")
            {
                var history = state.History.Single();
                PlaybackProbe.Require(history.FileId == file.Id && history.Seconds > 0 &&
                    Math.Abs(history.Position - 12) < .1 && Math.Abs(file.Position - 12) < .1,
                    "history and position restored from SQLite");
                CheckPictures(file.Id);
            }

            // Open episode 2 directly on the first launch. On restart, let the
            // same code as the library's Continue button select it.
            Play(season, phase == "first" ? episode : null, silent:true);
            await PlaybackProbe.Wait(() => player != null, "real player opened");
            PlaybackProbe.Require(LocalPlayerCore.IsLoaded, "verified bundled player loaded");
            var active = player!;
            if (phase == "first")
            {
                await active.VerifyDecoding(0);
                await PlaybackProbe.Wait(() => state.History.Any(h => h.Seconds > 0), "watch time recorded");
                await VerifyContendedCheckpoint(active,file);
                await active.VerifyMinimizeDuringClick();
                await active.VerifySubtitles();
                var history=state.History.Single();
                var before=(file.Position,history.Position,history.Seconds);
                await active.VerifyCapturePreview();
                PlaybackProbe.Require(state.History.Single()==history&&before==(file.Position,history.Position,history.Seconds),
                    "paused capture, preview and favorite leave the watch session unchanged");
                await PlaybackProbe.Wait(() => state.Captures.Count == 2, "two captures in library");
                CheckPictures(file.Id);
            }
            else
            {
                await active.VerifyDecoding(7);
                await active.PauseAtTwelve();
                await active.VerifyRememberedLanguage();
            }
            active.Close();
            PlaybackProbe.Require(player == null, "player closed");
            if (phase == "restart")
            {
                PlaybackProbe.Require(Math.Abs(file.Position - 12) < .1, "resume point before replay");
                Play(season, intro, silent:true);
                await PlaybackProbe.Wait(() => player != null, "episode 1 reopened");
                var replay = player!;
                await replay.VerifyAutoNext(file.Id);
                replay.Close();
                PlaybackProbe.Require(file.Position > 7, "automatic transition does not reset episode 2 progress");
            }
            File.AppendAllText(log, $"PASS {phase}\n");
            Close();
        }
        catch (Exception ex)
        {
            File.AppendAllText(log, "FAIL " + ex + "\n");
            Application.Current.Shutdown(4);
        }
    }

    async Task VerifyChangedQueue(Season season,Episode intro,Episode episode,MediaFile file)
    {
        var first=intro.Files.Single();
        var original=File.ReadAllBytes(file.Path);
        var other=File.ReadAllBytes(first.Path);
        var stamp=File.GetLastWriteTimeUtc(file.Path);
        PlaybackProbe.Require(original.Length==other.Length&&first.Fingerprint!=file.Fingerprint&&
            stamp.Ticks==file.ModifiedTicks,"queue fixture has two distinct same-size videos");
        void Replace(byte[] bytes){
            File.WriteAllBytes(file.Path,bytes);
            File.SetLastWriteTimeUtc(file.Path,stamp);
        }
        var history=new WatchSession();
        Watch.Update(state,season,episode,file,history,0,9,20,9);
        Save();
        bool Unchanged(LibraryState library){
            var saved=library.Seasons.Single().Episodes.Single(e=>e.Id==episode.Id).Files.Single();
            var rows=library.History.Where(h=>h.FileId==file.Id).ToArray();
            return saved.Id==file.Id&&saved.Position==9&&!saved.EndedNaturally&&
                rows.Length==1&&rows[0].Id==history.Id&&rows[0].Position==9&&rows[0].Seconds==9;
        }

        Replace(other);
        Play(season,episode,file,silent:true,miniOnly:true);
        var rejected=mini;
        PlaybackProbe.Require(rejected!=null,"direct mini entered its own startup path");
        await PlaybackProbe.Wait(()=>mini==null&&IsVisible&&rejected!.PipesClosed,
            "changed direct mini clip closes the child and returns to library");
        PlaybackProbe.Require(message.Child is SharpText hint&&hint.Text.Contains("内容已变化")&&
            player==null&&!LocalPlayerCore.IsLoaded&&Unchanged(state),
            "mini refusal never opens the normal core or changes the queued cut");

        PlaybackProbe.Require(File.Exists(GuardFile),"failed mini open keeps the autoplay guard");
        Play(season,episode,file,silent:true);
        await PlaybackProbe.Wait(()=>player?.RefusedContent==true,"manual resume rejects the wrong bytes");
        player!.Close();
        PlaybackProbe.Require(File.Exists(GuardFile)&&Unchanged(state),"failed normal open retains autoplay guard and history");
        Replace(original);
        await Import([file.Path]);
        PlaybackProbe.Require(await LibraryScanner.CanResumeAsync(file),"restored second episode matches its original signature");
        Play(season,intro,first,silent:true);
        player!.Close();
        PlaybackProbe.Require(File.Exists(GuardFile),"cancelled open retains autoplay guard");
        Play(season,intro,first,silent:true);
        await PlaybackProbe.Wait(()=>player?.CanSwitch==true&&state.History.Any(h=>h.FileId==first.Id&&h.Seconds>0),
            "first queued video decoded and recorded by the real player");
        var active=player!;
        PlaybackProbe.Require(!File.Exists(GuardFile),"successful manual playback clears the autoplay guard");
        var spelling=first.Path;
        await new ImportSession(state,Save).Run([@"\\?\"+spelling],false,null,false);
        PlaybackProbe.Require(first.Path==spelling&&state.Seasons.SelectMany(s=>s.Episodes).Sum(e=>e.Files.Count)==2,
            "an equivalent path does not invalidate a running queue");
        Replace(other);
        PlaybackProbe.Require(File.GetLastWriteTimeUtc(file.Path)==stamp&&new FileInfo(file.Path).Length==file.Size,
            "queued episode replaced without changing its size or timestamp");
        await active.VerifyRefusedNext(file.Id);
        active.Close();
        using var disk=new Store(profile.Root);
        PlaybackProbe.Require(player==null&&Unchanged(state)&&Unchanged(disk.Load()),
            "rejected next episode leaves original progress and history intact in memory and SQLite");
    }

    // After the same-stamp swap, simulate a saved cut predating content samples.
    // Decode the new AVI, close the player and read the checkpoint independently.
    async Task VerifyLegacyCut(Season season,Episode episode,MediaFile old)
    {
        var path=old.Path;
        var history=state.History.Single(h=>h.FileId==old.Id);
        Watch.Update(state,season,episode,old,history,9,84,240,75);
        old.Fingerprint="";old.Size=104857600;
        episode.PreferredFileId=old.Id;
        Save();
        var preview=await imports.PreviewLink([path],season);
        PlaybackProbe.Require(preview.Files.Single() is {Replacement:true,Unverified:true}&&old.Position==84,
            "missing sample warns and preserves the old 84s before confirmation");
        await imports.Run([path],false,season,false,preview);
        var ep=season.Episodes.Single(e=>e.Files.Any(f=>f.Path==path));
        var current=ep.Files.Single(f=>f.Path==path);
        PlaybackProbe.Require(current.Id!=old.Id&&current.Position==0&&!current.Pending,
            "confirmed replacement has a fresh identity at 0s");
        Play(season,ep,current,silent:true);
        await PlaybackProbe.Wait(()=>player?.CanSwitch==true&&state.History.Any(h=>h.FileId==current.Id&&h.Seconds>0),
            "actual playback of replacement writes its own session");
        PlaybackProbe.Require(player!.ResumeTarget==0,"replacement never seeks to the prior 79s resume point");
        player.Close();
        using var disk=new Store(profile.Root);
        var reopened=disk.Load();
        var archived=reopened.Seasons.Single().Episodes.SelectMany(e=>e.DetachedVersions??[]).Single(v=>v.File.Id==old.Id);
        PlaybackProbe.Require(archived is {Preferred:true,File.Position:84,File.Fingerprint:""}&&
            reopened.History.Single(h=>h.Id==history.Id).Position==84&&
            reopened.History.Any(h=>h.FileId==current.Id&&h.Seconds>0),
            "real playback checkpoint leaves legacy history and preferred archive at 84s after reopen");
    }

    async Task VerifyMini(Season season, Episode intro, Episode episode, MediaFile file)
    {
        var oldPosition=file.Position;
        var oldCount=state.History.Count;
        pref.Private=true;
        Play(season,episode,file,at:2,silent:true,miniOnly:true);
        await PlaybackProbe.Wait(()=>mini?.Latest is {Playing:true,Position:>2.5},"direct launch from library");
        PlaybackProbe.Require(!LocalPlayerCore.IsLoaded&&player==null&&!IsVisible,
            "direct mini never initializes the main playback core");
        PlaybackProbe.Require(mini!.Latest!.Preferred.EndsWith(".en.srt",StringComparison.OrdinalIgnoreCase),
            "direct launch honors explicit season subtitle");
        mini.Send(new("return"));
        await PlaybackProbe.Wait(()=>mini==null&&player?.CanSwitch==true,"return from cold direct start");
        await player!.VerifyHeld(player.ResumeTarget);
        var settings=Local("player.json");
        var before=File.ReadAllBytes(settings);
        var extra=Local("manual.cht.srt");
        File.WriteAllText(extra,"1\n00:00:00,000 --> 00:00:29,900\nPrivate sidecar\n");
        await player.VerifyPrivateSubtitle(extra,select:true);
        player.ClickMini();
        await PlaybackProbe.Wait(()=>mini?.Latest is {Duration:>0},"hidden private subtitle handed to mini");
        PlaybackProbe.Require(mini!.Latest is {SubHidden:true} report&&report.Preferred==extra,
            "mini keeps the hidden external track identity");
        mini.Send(new("return"));
        await PlaybackProbe.Wait(()=>mini==null&&player?.CanSwitch==true,"hidden subtitle return");
        await player!.VerifyPrivateSubtitle(extra,select:false);
        await VerifyPrivacyDuringHandoff();
        player!.Close();
        PlaybackProbe.Require(before.SequenceEqual(File.ReadAllBytes(settings)),"private subtitle overrides stay out of saved preferences");
        PlaybackProbe.Require(file.Position==oldPosition&&state.History.Count==oldCount,"private viewing leaves progress alone");
        pref.Private=false;
        Play(season,intro,at:0,silent:true);
        await PlaybackProbe.Wait(()=>player?.CanSwitch==true,"normal player ready for silent handoff");
        var original=player!;
        original.ClickMini();
        await PlaybackProbe.Wait(()=>mini?.Latest is {Index:0, Playing:true},"standalone silent player started");
        var child=mini!;
        PlaybackProbe.Require(child.Pid!=Environment.ProcessId&&player==null&&original.Released&&
            !IsVisible&&File.Exists(GuardFile),"old player disposed, shell hidden, autoplay guard persisted");
        await PlaybackProbe.Wait(()=>child.Latest is {Index:1, Playing:true, Position:>7.3},
            "mini auto-next and resume on episode 2");
        await PlaybackProbe.Wait(()=>file.Position>7.3&&file.Position<12,"mini progress in library");
        for(int i=1;i<=3;i++)
        {
            BossHide();
            await PlaybackProbe.Wait(()=>child.HiddenCount>=i,"child acknowledged hide");
            PlaybackProbe.Require(!IsVisible&&bossHidden&&child.Latest?.Playing==false,"boss key pauses before restore");
            var at=child.Latest!.Position;
            RestorePrivacy();
            await PlaybackProbe.Wait(()=>child.Latest?.Kind=="progress","mini restored");
            PlaybackProbe.Require(!bossHidden&&!IsVisible&&child.Latest is {Playing:false} &&
                Math.Abs(child.Latest.Position-at)<.2,"restored mini stays paused");
        }
        BossHide();RestorePrivacy();BossHide();
        await PlaybackProbe.Wait(()=>child.HiddenCount==4&&child.Latest is {Kind:"hidden",Playing:false},
            "rapid hide show hide acknowledges only the latest request");
        await Task.Delay(950);
        PlaybackProbe.Require(mini==child&&bossHidden&&!IsVisible,"matching reply prevents spurious watchdog exit");
        RestorePrivacy();
        await PlaybackProbe.Wait(()=>child.Latest?.Kind=="progress","mini restores after rapid hide");
        var historyBeforeReturn=state.History.Count;
        var last=child.Latest!.Position;
        child.Send(new("return"));
        await PlaybackProbe.Wait(()=>mini==null&&player?.CanSwitch==true,"return opens fresh normal player");
        var back=player!;
        await back.VerifyHeld(last);
        back.TogglePause();
        await PlaybackProbe.Wait(()=>back.NormalRunning,"explicit play re-enables normal tracks");
        await PlaybackProbe.Wait(()=>file.Position>last+.4,"progress continues after switch");
        PlaybackProbe.Require(state.History.Count==historyBeforeReturn,"switch does not duplicate the history row");
        BossHide();
        PlaybackProbe.Require(!IsVisible&&bossHidden&&player==null&&back.Released,"ordinary boss key disposes player");
        RestorePrivacy();
        await PlaybackProbe.Wait(()=>player?.CanSwitch==true,"normal restored");
        await player!.VerifyHeld(file.Position);
        player.QueueCaptureAndSwitch();
        await PlaybackProbe.Wait(()=>mini?.Latest is {Index:1, Playing:false},"paused handoff remains paused");
        PlaybackProbe.Require(state.Captures.Count==2&&
            Directory.EnumerateFiles(Local("shots"),"*",SearchOption.AllDirectories).Count()==2,
            "handoff cancels a capture waiting on the seek without publishing a PNG or a gallery entry");
        var interrupted=mini!;
        using(var disposable=Process.GetProcessById(interrupted.Pid))
        {
            disposable.Kill();
            await disposable.WaitForExitAsync();
        }
        await PlaybackProbe.Wait(()=>mini==null&&IsVisible,"killed child returns to library");
        await PlaybackProbe.Wait(()=>interrupted.PipesClosed,"killed child releases both pipes");
        PlaybackProbe.Require(player==null&&File.Exists(GuardFile),"no audible fallback or startup resume");
        Play(season,episode,file,at:9,silent:true,miniOnly:true);
        BossHide();
        await PlaybackProbe.Wait(()=>bossHidden&&mini?.Latest is {Index:1, Duration:>0,Playing:false},
            "hidden before child startup stays paused");
        RestorePrivacy();
        miniOptions.ReturnMode="mute";
        mini!.Send(new("return"));
        await PlaybackProbe.Wait(()=>player?.MutedRunning==true,"opt-in muted return starts muted");
        player!.Close();
        await closingPlayer;

        // Pipe order is deterministic: the child will exit on return before
        // processing hide or show. The host must remember the newer intent.
        miniOptions.ReturnMode="play";
        miniOptions.ResumeOnShow=false;
        Play(season,episode,file,at:6,silent:true,miniOnly:true);
        await PlaybackProbe.Wait(()=>mini?.Latest is {Playing:true,Position:>6.2},"mini before interrupted return");
        mini!.Send(new("return"));
        BossHide();
        RestorePrivacy();
        await PlaybackProbe.Wait(()=>mini==null&&player?.CanSwitch==true,"interrupted return reached normal player");
        var restored=player!;
        PlaybackProbe.Require(File.Exists(GuardFile)&&!restored.NormalRunning,
            "rapid hide and show during return cannot clear the autoplay guard or start audio");
        await restored.VerifyHeld(restored.ResumeTarget);
        restored.TogglePause();
        await PlaybackProbe.Wait(()=>restored.NormalRunning,"deliberate play still enables audio after interruption");
        restored.Close();
        await closingPlayer;
    }

    async Task VerifyPrivacyDuringHandoff()
    {
        var shots=state.Captures.Count;
        foreach(bool resume in new[]{false,true}){
            // Start held after a mini return, then after an ordinary boss restore.
            var owner=player!;
            await owner.VerifyFramePlay(forward:!resume);
            miniOptions.ResumeOnShow=resume;
            owner.ClickMini();
            // Shutdown yields to the dispatcher before closing the old renderer.
            // Hide and show synchronously in this gap, before the pipe exists.
            PlaybackProbe.Require(switchingPlayer&&mini==null&&player==null&&!closingPlayer.IsCompleted,
                "privacy interruption falls between renderers");
            BossHide();
            RestorePrivacy();
            await PlaybackProbe.Wait(()=>mini?.Latest is {Duration:>0},"interrupted mini startup completes");
            PlaybackProbe.Require(mini!.Latest!.Playing==resume&&!IsVisible&&File.Exists(GuardFile),
                $"interrupted mini startup respects resume={resume}");
            miniOptions.ResumeOnShow=false;
            mini.Send(new("return"));
            await PlaybackProbe.Wait(()=>mini==null&&player?.CanSwitch==true,"private return to normal");
            var held=player!;
            await held.VerifyHeld(held.ResumeTarget);

            // Schedule the click separately so this probe can observe the nested
            // ShowDialog loop and check that the entire click stack unwinds.
            var click=Dispatcher.InvokeAsync(held.ClickPrivateCapture);
            await PlaybackProbe.Wait(()=>held.ConfirmingCapture&&System.Windows.Interop.ComponentDispatcher.IsThreadModal,
                "private capture is awaiting a decision");
            BossHide();
            await PlaybackProbe.Wait(()=>click.Task.IsCompleted,"boss hide returns the private capture click");
            await click.Task;
            PlaybackProbe.Require(!System.Windows.Interop.ComponentDispatcher.IsThreadModal&&bossHidden&&
                held.Released&&state.Captures.Count==shots,"no nested decision or capture survives boss hide");
            RestorePrivacy();
            await PlaybackProbe.Wait(()=>player?.CanSwitch==true,"private player restored after cancelling capture");
            await player!.VerifyHeld(player.ResumeTarget);
        }
    }

    // Opt-in only. Device-level session detection is a separate VerifySilence check.
    // Handle/memory samples are regression evidence, never a machine-specific threshold.
    async Task VerifyHandoffRounds(Season season,Episode episode,MediaFile file,int rounds,string log)
    {
        var previous=(pref.Private,miniOptions.ReturnMode);
        var before=(file.Position,state.History.Count);
        var weak=new List<WeakReference>();
        using var process=Process.GetCurrentProcess();
        async Task Sample(int round,bool collect)
        {
            await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if(collect){GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();}
            process.Refresh();
            File.AppendAllText(log,$"HANDOFF round={round} gc={collect} handles={process.HandleCount} "+
                $"privateBytes={process.PrivateMemorySize64} workingSet={process.WorkingSet64} managedBytes={GC.GetTotalMemory(false)} "+
                $"liveWeak={weak.Count(x=>x.IsAlive)} tracked={weak.Count}\n");
        }
        try{
            pref.Private=true;
            miniOptions.ReturnMode="pause";
            await Sample(0,true);
            for(int n=1;n<=rounds;n++){
                var watch=Stopwatch.StartNew();
                await HandoffRound(season,episode,file,n%2==0,weak);
                PlaybackProbe.Require(player==null&&mini==null&&IsVisible&&
                    !Application.Current.Windows.OfType<PlayerWindow>().Any()&&
                    before==(file.Position,state.History.Count),$"handoff {n} closed, private state intact, ms={watch.ElapsedMilliseconds}");
                await Sample(n,false);
            }
            await Sample(rounds,true);
            File.AppendAllText(log,$"PASS HANDOFF {rounds} rounds\n");
        }
        finally{(pref.Private,miniOptions.ReturnMode)=previous;}
    }

    async Task HandoffRound(Season season,Episode episode,MediaFile file,bool held,List<WeakReference> weak)
    {
        Play(season,episode,file,at:8,silent:true,hold:held);
        await PlaybackProbe.Wait(()=>player?.CanSwitch==true,"handoff normal ready");
        var normal=player!;
        weak.Add(new(normal));
        if(held)await normal.VerifyHeld(8);
        else await PlaybackProbe.Wait(()=>normal.NormalRunning,"handoff advancing with null audio output");
        normal.ClickMini();
        await PlaybackProbe.Wait(()=>mini?.Latest is {Index:1,Duration:>0} sample&&sample.Playing!=held,
            "handoff mini loaded with expected playback state");
        var session=mini!;
        weak.Add(new(session));
        using var child=Process.GetProcessById(session.Pid);
        PlaybackProbe.Require(!child.HasExited&&normal.Released&&normal.ClosedTask.IsCompletedSuccessfully&&
            player==null&&!IsVisible&&File.Exists(GuardFile),
            "handoff released previous player before mini");
        session.Send(new("return"));
        await PlaybackProbe.Wait(()=>mini==null&&player?.CanSwitch==true&&child.HasExited,
            "handoff child exited before restored player");
        await PlaybackProbe.Wait(()=>session.PipesClosed,"handoff pipes closed before next launch");
        PlaybackProbe.Require(session.VerifiedExitCode==0,"handoff child exited normally");
        var restored=player!;
        weak.Add(new(restored));
        await restored.VerifyHeld(restored.ResumeTarget);
        restored.Close();
        PlaybackProbe.Require(restored.Released,"handoff released restored player");
        await restored.ClosedTask;
    }

    void CheckPictures(string fileId)
    {
        byte[] Pixels(bool subtitles)
        {
            var shot = state.Captures.Single(c => c.Subtitles == subtitles);
            using var stream = File.OpenRead(Local(shot.Path));
            var image = new PngBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            PlaybackProbe.Require(shot.FileId == fileId && Math.Abs(shot.Position - 12) < .1 &&
                image.PixelWidth == 960 && image.PixelHeight == 540, "source-size PNG at 12s");
            var pixels = new byte[960 * 540];
            new FormatConvertedBitmap(image, PixelFormats.Gray8, null, 0).CopyPixels(pixels, 960, 0);
            return pixels;
        }
        var clean = Pixels(false);
        var withSubs = Pixels(true);
        PlaybackProbe.Require(state.Captures.Count==2&&state.Captures.All(c=>c.Favorite&&c.GroupId!="")&&
            state.Captures[0].GroupId==state.Captures[1].GroupId&&state.Captures[0].Id!=state.Captures[1].Id,
            "a paired favorite retains two distinct images with the same frame token");
        // The fixture has a moving pattern above an entirely black lower band.
        const int split = 960 * 320;
        PlaybackProbe.Require(clean.AsSpan(0, split).SequenceEqual(withSubs.AsSpan(0, split)) &&
            clean.Take(split).Count(p => p > 160) > 1000 && !clean.Skip(split).Any(p => p > 120) &&
            withSubs.Skip(split).Count(p => p > 160) > 100, "same decoded frame and distinct subtitle pixels");
    }
}

public sealed partial class PlayerWindow
{
    internal void FlushProbe()=>Sample(true);
    internal double ResumeTarget=>_start;
    internal bool RefusedContent=>!_opening&&!_loaded&&_ui.Elapsed.Text=="无法播放"&&_ui.Notice.Text.Contains("内容已变化");
    internal bool CanSwitch=>_loaded&&_seekTarget==null&&_hasVideo;
    internal bool MutedRunning=>NormalRunning&&Core.Flag("mute");
    internal bool NormalRunning=>CanSwitch&&!Core.Flag("pause")&&Core.Number("aid")>0;
    internal bool Released=>_closed&&_mpv==null;
    internal void ClickMini()=>_ui.MiniButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    internal bool ConfirmingCapture=>_ui.OwnedWindows.OfType<Window>().Any(w=>w.IsVisible);
    internal void ClickPrivateCapture()=>_ui.CaptureButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    internal async Task VerifyFramePlay(bool forward)
    {
        await PlaybackProbe.Wait(()=>!FramePositionPending&&_holdForReturn,"held player ready for frame selection");
        var before=Position;
        (forward?_ui.NextFrameButton:_ui.PrevFrameButton).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await PlaybackProbe.Wait(()=>_inspection.Active&&!FrameStepPending&&(forward?Position>before:Position<before),
            $"frame settled, forward={forward}");
        PlaybackProbe.Require(Core.Flag("pause")&&Core.Get("aid")=="no","inspection keeps audio disabled");
        var selected=Position;
        _ui.PlayButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await PlaybackProbe.Wait(()=>!_holdForReturn&&NormalRunning&&Position>selected+.2,
            "first explicit play after inspection selects audio and advances");
    }
    internal async Task VerifyPrivateSubtitle(string path,bool select)
    {
        await PlaybackProbe.Wait(()=>_handoff==null&&_subReplies==0&&_pendingSubs.Count==0,"subtitle discovery complete");
        if(select){AddSubtitle(path);ToggleSub();}
        var chosen=Tracks(false).Single(t=>string.Equals(t.File,path,StringComparison.OrdinalIgnoreCase));
        PlaybackProbe.Require(!Core.Flag("sub-visibility")&&Core.Get("sid")==chosen.Id.ToString(),
            "hidden selection stays separate from the saved season default");
        if(select)return;
        ToggleSub();
        await PlaybackProbe.Wait(()=>Core.Flag("sub-visibility")&&Core.Get("sub-text").Contains("Private sidecar"),
            "re-enabling subtitles displays the hand-selected track");
    }
    internal void QueueCaptureAndSwitch()
    {
        Jump(15);
        PlaybackProbe.Require(_seekTarget!=null&&_ui.CaptureButton.IsVisible&&_ui.CaptureButton.IsEnabled,
            "paused capture is available during the seek");
        _ui.CaptureButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ClickMini();
    }
    internal async Task VerifyHeld(double at)
    {
        await PlaybackProbe.Wait(()=>_holdForReturn&&Core.Flag("pause")&&Core.Number("aid")<=0&&
            Math.Abs(Position-at)<.35,"restored normal player paused without audio track at last position");
    }

    internal async Task VerifyDecoding(double start)
    {
        await PlaybackProbe.Wait(() => _loaded && _seekTarget == null, "initial seek settled");
        var host=PresentationSource.FromVisual(this) as System.Windows.Interop.HwndSource;
        var overlay=PresentationSource.FromVisual(_ui) as System.Windows.Interop.HwndSource;
        PlaybackProbe.Require(host?.CompositionTarget?.RenderMode==System.Windows.Interop.RenderMode.SoftwareOnly&&
            overlay?.CompositionTarget?.RenderMode==System.Windows.Interop.RenderMode.Default&&
            Core.Get("current-vo")=="gpu-next","video output and independent controls retain their own renderers");
        PlaybackProbe.Require(Math.Abs(_start - start) < .1, $"target {_start:F2}s, expected {start:F2}s");
        await PlaybackProbe.Wait(() => _loaded && _seekTarget == null && Core.Number("time-pos") >= start + .2,
            $"decoder advancing from {start}s");
        PlaybackProbe.Require(_hasVideo && Core.Number("vid") > 0 && Core.Number("aid") > 0 &&
            Math.Abs(_duration - 30) < .2 && Core.Number("time-pos") < start + 4,
            "video and audio selected at expected resume position");
    }

    internal async Task VerifyMinimizeDuringClick()
    {
        var original=_prefs.PauseMin;
        _prefs.PauseMin=true;
        try{
            // The single click is waiting for a possible second click. The
            // minimize action must supersede it, even on an immediate restore.
            foreach(bool restoreEarly in new[]{false,true}){
                _mouseTimer.Start();
                _ui.MinButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                PlaybackProbe.Require(WindowState==WindowState.Minimized&&!_mouseTimer.IsEnabled,
                    "minimize cancels delayed click from playing or paused state");
                if(restoreEarly)WindowState=WindowState.Normal;
                await Task.Delay(_mouseTimer.Interval+TimeSpan.FromMilliseconds(100));
                PlaybackProbe.Require(Core.Flag("pause")&&_paused,"stale click never resumes playback");
                WindowState=WindowState.Normal;
            }
            TogglePause();
            await PlaybackProbe.Wait(()=>NormalRunning,"explicit play works after minimizing");
        }finally{_prefs.PauseMin=original;}
    }

    internal async Task VerifyRefusedNext(string secondId)
    {
        PlaybackProbe.Require(_index==0&&_ui.NextButton.IsEnabled&&_request.Items[1].Id==secondId,
            "changed episode was already in the active queue");
        _ui.NextButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await PlaybackProbe.Wait(()=>Current.Id==secondId&&!_opening&&(_loaded||_ui.Elapsed.Text=="无法播放"),
            "next episode content verification completed");
        PlaybackProbe.Require(RefusedContent&&!_ui.Seek.IsEnabled&&_mediaLease==null,
            "changed episode is blocked before decoding and shows the playback error");
    }

    internal async Task VerifyAutoNext(string secondId)
    {
        await PlaybackProbe.Wait(() => _loaded && _index == 0 && Position > 0, "episode 1 playing");
        PlaybackProbe.Require(!Tracks(false).Any(), "no leaked subtitles from episode 2");
        await PlaybackProbe.Wait(() => _loaded && _index == 1 && Current.Id == secondId,
            "episode 1 ended and episode 2 started automatically");
        await VerifyDecoding(7);
        await VerifyRememberedLanguage();
    }

    internal async Task VerifyRememberedLanguage() =>
        await PlaybackProbe.Wait(() => Core.Get("sub-text").Contains("SECOND") && Core.Flag("sub-visibility"),
            "manual language wins over automatic bilingual preference");

    internal async Task PauseAtTwelve()
    {
        TogglePause();
        Jump(12);
        await PlaybackProbe.Wait(() => _seekTarget == null && Core.Flag("pause") &&
            Math.Abs(Position - 12) < .1, "paused on the frame at 12s");
    }

    internal async Task VerifySubtitles()
    {
        await PauseAtTwelve();
        await PlaybackProbe.Wait(() => Core.Get("sub-text").Contains("FIRST"), "bilingual sidecar wins at paused frame");
        var subtitles = Tracks(false);
        PlaybackProbe.Require(subtitles.Count == 4 && subtitles.All(t =>
            !t.File.Contains(".SP01.") && !t.File.Contains(".剧场版.") && !t.File.Contains(".总集篇.")),
            "only episode 2 sidecars loaded, excluding special, movie and recap");
        ToggleSub();
        PlaybackProbe.Require(!Core.Flag("sub-visibility"), "subtitle off");
        ToggleSub();
        PlaybackProbe.Require(Core.Flag("sub-visibility") && _track.Subtitle=="", "visibility toggle leaves default automatic");
        var alternate = Tracks(false).Single(t => t.External && t.File.EndsWith(".en.srt", StringComparison.OrdinalIgnoreCase));
        Menu("字幕", true);
        var button = _ui.Options.Children.OfType<Button>().Single(b => b.ToolTip as string == alternate.File);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await PlaybackProbe.Wait(() => Core.Get("sub-text").Contains("SECOND") && Core.Flag("sub-visibility"),
            "second subtitle selected through menu");
    }

    internal async Task VerifyCapturePreview()
    {
        static void Click(Button button)
        {
            if(!button.IsEnabled||!button.IsVisible)
                throw new InvalidOperationException($"Unavailable control: {button.Name} {AutomationProperties.GetName(button)}");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Click(_ui.CaptureOptionsButton);
        var pair=_ui.Options.Children.OfType<Button>().Single(b=>AutomationProperties.GetName(b)=="两种都保存");
        await PlaybackProbe.Wait(()=>pair.IsVisible,"capture menu is laid out");
        bool published=false;
        void Recorded(PlayerCapture _)=>published=true;
        Captured+=Recorded;
        try{
            Click(pair);
            PlaybackProbe.Require(!published,"pair returns to the input dispatcher before PNG publication");
        }finally{Captured-=Recorded;}
        await PlaybackProbe.Wait(()=>_ui.CaptureThumb.IsVisible&&_ui.ThumbImage.Source!=null,
            "capture menu publishes a preview thumbnail");
        Click(_ui.CaptureThumb);
        PlaybackProbe.Require(_ui.ShotViewer.IsVisible&&!_ui.Bar.IsEnabled&&!_ui.Header.IsEnabled&&
            _ui.ShotImage.Source is BitmapSource {PixelWidth:960,PixelHeight:540},
            "source-size preview disables playback controls");
        Click(_ui.ShotVariant);
        Click(_ui.ShotFavorite);
        PlaybackProbe.Require(_ui.ShotFavorite.Content as string=="已收藏","favorite acknowledged by the host");
        Click(_ui.ShotClose);
        PlaybackProbe.Require(!_ui.ShotViewer.IsVisible&&_ui.ShotImage.Source==null&&_ui.ThumbImage.Source==null&&
            _ui.Bar.IsEnabled&&_ui.Header.IsEnabled&&Core.Flag("pause")&&Math.Abs(Position-12)<.1,
            "preview releases both images, restores controls and preserves pause");
    }
}
#endif
