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
        return count;
    }
}
