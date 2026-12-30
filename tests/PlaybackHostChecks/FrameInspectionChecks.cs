using AnimeDesk;

internal static class FrameInspectionChecks
{
    internal static int Run()
    {
        int count=0;
        void Check(bool ok,string name)
        {
            if(!ok)throw new InvalidOperationException("frame inspection: "+name);
            count++;
        }

        var timeline=new PlaybackTimeline();
        var step=timeline.Inspection;
        Check(!step.Active&&!step.Pending(0,10,false,false),"ordinary playback permits capture");
        Check(timeline.Positioning(true,false)&&timeline.Positioning(false,true),"drag or native seek delays capture");
        timeline.Seek(10,0);
        Check(timeline.Positioning(false,false)&&timeline.SeekTarget==10,"wait for restart after explicit seek");
        Check(timeline.Sample(.1,4,1,100,false,true,false)==null,"cannot flush an unconfirmed start");
        timeline.Restart(.2,-1);
        Check(timeline.SeekTarget==10&&!timeline.HasSample,"invalid restart cannot settle a seek");
        timeline.Restart(.25,10);
        Check(!timeline.Positioning(false,false)&&timeline.Current==10&&timeline.HasSample,"restart establishes baseline");

        step.Begin(10,1);
        Check(step.Active&&step.Pending(1.1,10,true,false),"original picture while command starts");
        Check(step.Pending(1.1,10.04,false,false),"brief forward unpause is not playback");
        Check(!step.Pending(1.1,10.04,true,false),"paused at another frame");
        Check(!step.Pending(1.1,10,true,true)&&step.Active,"final frame can be captured without leaving inspection");
        Check(step.Pending(2.19,10,true,false)&&!step.Pending(2.21,10,true,false),"stalled paused step eventually releases");
        Check(!step.NeedsPause(2.19,false)&&step.NeedsPause(2.21,false)&&!step.NeedsPause(2.21,true),
            "stalled unpaused step requests pause");
        Check(step.Pending(3,10.04,false,true),"even after timeout the decoder must pause");
        step.Begin(10.04,3);
        Check(step.Pending(3.01,10.04,true,false)&&!step.NeedsPause(3.01,false),"another step restarts its own timer");

        // Backward frame stepping emits seek/restart too. Switching episodes
        // must still resume from the previous real playback sample.
        timeline.MarkSeek();
        timeline.Restart(3.25,9.96);
        Check(timeline.Current==10,"temporary frame never becomes the episode resume point");
        Check(timeline.Sample(3.5,9.96,1,100,false,true,false)==null&&
              timeline.Sample(4,99.99,1,100,false,true,true)==null&&timeline.Current==10,
              "pause, close and EOF cannot publish an inspected position");
        timeline.Resume(4,9.5);
        Check(!step.Active&&!step.NeedsPause(8,false)&&timeline.Current==9.5,"resume at selected timestamp");
        Check(timeline.Sample(4.5,10,1,100,false,false,false) is {From:9.5,Position:10,Elapsed:.5},
            "only real playback after resume earns watch credit");

        step.Begin(10,5);
        timeline.Seek(20,5);
        Check(!step.Active&&timeline.Positioning(false,false),"successful jump supersedes step without unlocking capture");
        Check(timeline.Sample(5.1,16,1,100,false,false,false)==null&&
              timeline.Sample(5.2,16,1,100,true,true,false) is {From:10,Position:10,Elapsed:0},
              "close during seek flushes last confirmed sample only");
        timeline.Seek(30,5.3);
        timeline.Restart(5.5,30);
        Check(timeline.SeekTarget==null&&timeline.Sample(6,31,2,100,false,false,false) is {From:30,Position:31,Elapsed:.5},
            "rapid jump and double speed count wall time only");
        timeline.BeginPreview(6);
        timeline.EndPreview(10);
        Check(!timeline.Due(10.1)&&timeline.Due(10.5)&&timeline.FlushDue(10.5),"preview resets elapsed clock but not checkpoint clock");
        Check(timeline.Sample(10.25,31.5,1,100,false,false,false) is {Elapsed:.25},"preview delay excluded");
        Check(timeline.Sample(14,32,1,100,false,false,false) is {From:32,Elapsed:0},"long gaps are not viewing");
        timeline.MarkSeek();
        Check(timeline.Sample(14.5,32.5,1,100,false,false,false) is {From:32.5,Elapsed:0},
            "a short discontinuity is not viewing");
        timeline.Restart(15,99.5);
        Check(timeline.Sample(15.5,99.96,1,100,false,true,true) is {From:99.5,Position:100,Elapsed:.5},
            "normal EOF still accounts to duration");
        step.Begin(99.96,16);
        timeline.Reset(17);
        Check(!step.Active&&!timeline.HasSample&&timeline.Current==0&&!timeline.Due(17.5)&&timeline.Due(18),
            "episode change discards frame, position and timers");
        timeline.Seek(20,18);
        timeline.Reset(19);
        timeline.Restart(20,20);
        Check(timeline.SeekTarget==null&&!timeline.HasSample&&timeline.Current==0,"stale restart after reset is ignored");
        timeline.Seek(30,20);
        timeline.SettleSeek(20.34,4,false);
        Check(timeline.SeekTarget==30,"allow time for native seeking to start");
        timeline.SettleSeek(20.4,12,true);
        timeline.SettleSeek(20.5,double.NaN,false);
        Check(timeline.SeekTarget==30&&!timeline.HasSample,"wait for a valid position after seeking stops");
        timeline.SettleSeek(20.75,29.5,false);
        Check(timeline.SeekTarget==null&&timeline.Current==29.5&&timeline.HasSample&&
            timeline.Sample(21,29.75,1,100,false,false,false) is {From:29.5,Elapsed:.25},
            "missing restart establishes a baseline without counting the jump");

        // No artificial pause/resume samples. Preserve both sides of the
        // preview even if a checkpoint became due while the image was open.
        timeline.Reset(0);
        timeline.BeginPreview(.75);
        timeline.BeginPreview(9);
        Check(!timeline.Due(20)&&timeline.Sample(20,.75,1,100,false,false,false)==null&&
            timeline.Sample(20,100,1,100,false,true,true)==null,"preview cannot trigger regular progress or EOF");
        timeline.EndPreview(20.75);
        timeline.EndPreview(21);
        Check(timeline.Sample(21.5,1.5,1,100,false,true,false) is {From:0,Position:1.5,Elapsed:1.5},
            "real playback on both sides of a twenty-second preview");
        timeline.BeginPreview(22);
        Check(timeline.Sample(50,2,1,100,false,true,false) is {From:1.5,Position:2,Elapsed:.5},
            "shutdown or handoff while viewing flushes the real interval");
        timeline.Reset(51);
        Check(timeline.Sample(52,1,1,100,false,false,false) is {Elapsed:1},
            "changing episodes without dismissing drops the frozen clock");
        timeline.Seek(10,52);
        timeline.BeginPreview(52.5);
        timeline.Restart(53,10);
        timeline.EndPreview(60);
        Check(timeline.Sample(60.5,10.5,1,100,false,false,false) is {From:10,Elapsed:.5},
            "seek completed during preview starts at its settled position on resume");
        timeline.Reset();
        Check(timeline.ResumePoint==null,"fresh episode retains the supplied resume position");
        timeline.Sample(1,80,1,100,false,true,false);
        step.Begin(80,1);
        timeline.MarkSeek();
        timeline.Restart(2,79.95);
        Check(timeline.ResumePoint==75,"frame inspection leaves the five-second rewind on confirmed progress");
        step.Reset();
        timeline.Sample(3,100,1,100,false,true,true);
        step.Begin(100,3);
        timeline.MarkSeek();
        timeline.Restart(4,99.95);
        Check(timeline.ResumePoint==0,"stepping back from natural end before switching keeps replay at zero");
        QuantizedTime(Check);
        TimingBoundaries(Check);
        return count;
    }

    static void QuantizedTime(Action<bool,string> check)
    {
        var failures=new List<string>();
        int perPlayer=0;
        foreach(bool mini in new[]{false,true})
        foreach(var (fps,rate,wall,mode) in Cases()){
            if(!mini)perPlayer++;
            var file=new MediaFile{Path="clock.mkv"};
            var episode=new Episode{Number=1,Kind="正片",Files=[file]};
            var season=new Season{Episodes=[episode],Status="未标记"};
            var library=new LibraryState{Seasons=[season]};
            library.Prefs.AutoStart=true;
            var queue=PlaybackQueue.Create(season,episode,file,_=>"",out _)!;
            var recorder=new WatchRecorder(library,queue,false,null,(_,_)=>{},()=>{});
            var normal=new PlaybackTimeline();
            var small=new MiniTimeline(queue.Items,new(0,0,true,rate,"",false,0,false,false,[],file.Id,"clock"),false);
            var duration=wall*rate+55;
            small.Receive(new("loaded",0,0,duration,true,Speed:rate),1000,false,out _);
            int ms=0,samples=0;
            bool bounded=true;
            while(ms<wall*1000){
                samples++;
                ms=Math.Min(wall*1000,ms+(mode switch{"aligned"=>1000,"jitter"=>samples%2==1?860:1010,_=>910}));
                double time=ms/1000d;
                double pos=mode is "aligned" or "video"?time*rate:Math.Floor(time*rate*fps+.00001)/fps;
                // Nominal 24 fps, but only one timestamp every four seconds in the middle.
                if(mode=="mixed"&&time is >=12 and <48)pos=4*Math.Floor(time/4);
                if(mini){
                    small.Receive(new("progress",0,pos,duration,true,Speed:rate),1000+ms,false,out var update);
                    if(update!=null)recorder.Report(update);
                }else{
                    var segment=normal.Sample(time,pos,rate,duration,false,normal.FlushDue(time),false)!.Value;
                    recorder.Report(new(queue.Items[0],pos,duration,segment.Elapsed,segment.From,pos,false,false,"clock"));
                }
                var seconds=library.History.SingleOrDefault()?.Seconds??0;
                bounded&=seconds<=Math.Min(time,pos/rate)+1e-8&&(time>=60||season.Status=="未标记");
            }
            var actual=library.History.SingleOrDefault()?.Seconds??0;
            if(!bounded||Math.Abs(actual-wall)>1e-8||season.Status!="在看"||file.Played is not [{ Start:0 } span]||span.End!=wall*rate)
                failures.Add($"{(mini?"mini":"normal")} {fps}fps {rate}x {mode} expected {wall}, got {actual:R} ({season.Status})");
        }
        Console.WriteLine($"Continuous playback timing: normal={perPlayer-failures.Count(s=>s.StartsWith("normal"))}/{perPlayer}, mini={perPlayer-failures.Count(s=>s.StartsWith("mini"))}/{perPlayer}");
        check(failures.Count==0,string.Join(", ",failures.Take(4)));

        static IEnumerable<(int fps,double rate,int wall,string mode)> Cases()
        {
            foreach(int fps in new[]{12,24,25,30,60})
            foreach(double rate in new[]{.25,1,1.25,2,4})
            foreach(int wall in new[]{60,900})
            foreach(string mode in new[]{"aligned","video","delayed","jitter"})
                yield return (fps,rate,wall,mode);
            yield return (24,1,64,"mixed");
            foreach(int fps in new[]{1,2,8})
            foreach(double rate in new[]{.25,1})
            foreach(string mode in new[]{"delayed","jitter"})
                yield return (fps,rate,68,mode);
        }
    }

    static void TimingBoundaries(Action<bool,string> check)
    {
        var timeline=new PlaybackTimeline();
        double Sample(double now,double pos,double rate=1,bool pause=false)=>
            timeline.Sample(now,pos,rate,100,false,true,false,pause)!.Value.Elapsed;
        static bool Near(double x,double y)=>Math.Abs(x-y)<1e-9;
        check(Near(Sample(1,.96),.96)&&Near(Sample(2,2),1.04),"late frame catches up across checkpoints");
        check(Near(Sample(3,3.04),1)&&Near(Sample(4,4),1),"early frame never exceeds elapsed wall time");
        check(Near(Sample(5,4.96,pause:true),.96)&&Sample(5.4,4.98,pause:true)==0&&
            Sample(5.6,5)==0&&Near(Sample(6.6,6.04),1),"paused frame drift earns nothing and cannot carry time");
        timeline.Reset();
        check(Near(Sample(1,.96),.96)&&Near(Sample(2,3.04,2),1),"speed change starts a separate clock");
        timeline.Reset();
        check(Near(Sample(.3,.3)+Sample(.8,2.3,4)+Sample(1,2.5),1),"temporary boost counts both rate edges once");
        timeline.Reset();
        Sample(1,.96);
        check(Sample(2,30,4)==0&&Near(Sample(3,34,4),1),"high-speed discontinuity cannot claim the jump");
        timeline.Reset();
        check(Near(Sample(1,.7),.7)&&Near(Sample(2,1.74),1),"stall cannot be reclaimed by a later frame");
        timeline.Reset();
        Sample(1,.96);
        timeline.MarkSeek();
        timeline.Restart(2,12);
        check(Near(Sample(3,13.04),1),"seek discards the prior shortfall");
        timeline.Reset();
        Sample(1,.96);
        timeline.Reset(2);
        check(Near(Sample(3,1.04),1),"episode change starts without prior credit");
        timeline.Reset(3,paused:true);
        check(Sample(4,.04)==0&&Near(Sample(5,1.04),1),"paused handoff starts timing only on resume");

        var small=new MiniTimeline([new("f","clip.mkv","Title","1")],new(0,0,true,1,"",false,0,false,false,[],"f","mini"),false);
        small.Receive(new("loaded",0,0,100,true),1000,false,out _);
        small.Receive(new("hidden",0,.96,100,false),2000,true,out var hide);
        small.Receive(new("progress",0,.98,100,true),2400,false,out var resume);
        small.Receive(new("return",0,2.02,100,false),3400,false,out var handoff);
        check(hide is {Elapsed:.96}&&resume is {Elapsed:0}&&handoff is {Elapsed:1},"hidden mini discards skew and paused drift");
        timeline.Reset();
        check(Sample(1,0)==0&&Sample(2,0)==0&&Sample(3,0)==0&&Sample(4,4)==4,
            "repeated frames earn nothing until the next timestamp confirms playback");
        check(Sample(5,4)==0&&Sample(6,4)==0&&Sample(7,5)==1&&Near(Sample(8,6.04),1),
            "a stall with ordinary playback afterwards is not a sparse interval");
        timeline.Reset();
        check(Sample(.91,0)==0&&Sample(1.82,1)==1&&Sample(2.73,2,pause:true)==1,
            "stopping between sparse frames retains the full confirmed interval");
        timeline.Reset();
        Sample(1,0);
        Sample(2,0);
        check(Sample(3,8)==0&&Sample(4,9)==1,"discontinuous leap after repeated positions is not credited");
        timeline.Reset();
        Sample(1,0);
        Sample(2,0,pause:true);
        check(Sample(3,0)==0&&Sample(4,4)==0,"pause cancels unconfirmed time");
        timeline.Reset();
        Sample(1,0);
        timeline.BeginPreview(1);
        timeline.EndPreview(2);
        check(Sample(3,2)==0,"preview cancels an unconfirmed gap");
        timeline.Reset();
        Sample(1,0);
        check(Sample(2,4,2)==0,"rate change cancels an unconfirmed gap");
        timeline.Reset();
        for(int i=1;i<30;i++)Sample(i,0);
        check(Sample(30,30)==0,"very long stalls cannot accumulate unbounded time");
        timeline.Reset();
        for(int i=1;i<9;i++)Sample(i,0);
        check(Sample(9,3)==0&&Sample(10,4)==1,"an expired wait cannot restart on the same frozen timestamp");
        small.Receive(new("loaded",0,0,100,true),4000,false,out _);
        small.Receive(new("progress",0,0,100,true),5000,false,out _);
        small.Receive(new("seek",0,2,100,true),6000,false,out var jumped);
        small.Receive(new("progress",0,3,100,true),7000,false,out var resumed);
        check(jumped is {Elapsed:0,From:2,Flush:false}&&resumed is {Elapsed:1,From:2},
            "mini seek even to an expected timestamp earns no time and respects the checkpoint cadence");
        small.Receive(new("seek",0,6,100,true),8200,false,out var due);
        small.Receive(new("seek",0,8,100,false),8300,false,out var pausedSeek);
        check(due is {Elapsed:0,Flush:true}&&pausedSeek is {Elapsed:0,Flush:true},
            "a due or paused mini seek still saves the selected position");
        var cut=new MediaFile();
        var ep=new Episode{Files=[cut]};
        var season=new Season{Episodes=[ep]};
        var library=new LibraryState{Seasons=[season]};
        var watch=new WatchSession();
        const double almost=59.999999;
        Watch.Update(library,season,ep,cut,watch,0,almost,100,almost);
        check(season.Status=="未标记"&&watch.Seconds==almost,"one microsecond short is still below the threshold");
    }
}
