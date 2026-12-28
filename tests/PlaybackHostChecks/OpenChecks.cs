using AnimeDesk;

internal static class OpenChecks
{
    sealed class Lease:IDisposable
    {
        internal int Closed;
        public void Dispose()=>Closed++;
    }

    internal static async Task Run(Action<bool,string> check)
    {
        var file=new MediaFile{Path="cut.mkv",Size=42,Fingerprint="A",Position=84};
        var episode=new Episode{Number=1,Files=[file]};
        var season=new Season{Episodes=[episode]};
        var state=new LibraryState{Seasons=[season]};
        var queue=PlaybackQueue.Create(season,episode,file,_=>"one",out _)!;
        var item=queue.Items[0];
        var point=new PlaybackPoint(0,84,true,1,"",false,0,true,false,[],file.Id,"active");
        check(item.ResumeSeconds==79,"fixture has a prior resume point");
        foreach(var scenario in new[]{"cancel","replace","move","detach","review","conflict","rewatch","ok"}){
            using var stop=new CancellationTokenSource();
            var gate=new TaskCompletionSource<IDisposable>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool available=true;
            var lease=new Lease();
            int round=season.Round;
            var opening=queue.AcquireAsync(state,item,stop.Token,(_,_)=>gate.Task,_=>available);
            switch(scenario){
                case "cancel":stop.Cancel();break;
                case "replace":file.Fingerprint="B";break;
                case "move":file.Path="different.mkv";break;
                case "detach":episode.Files.Clear();break;
                case "review":file.Pending=true;break;
                case "conflict":available=false;break;
                case "rewatch":season.Round++;break;
            }
            gate.SetResult(lease);
            bool accepted=false;
            try{using var result=await opening;accepted=result==lease&&lease.Closed==0;}
            catch(OperationCanceledException)when(stop.IsCancellationRequested){}
            catch(InvalidOperationException)when(scenario!="ok"){}
            check(accepted==(scenario=="ok")&&lease.Closed==1,"late disk result disposed once: "+scenario);
            if(scenario=="replace"){
                var recorder=new WatchRecorder(state,queue,false,null,(_,_)=>throw new Exception(),()=>throw new Exception());
                recorder.Report(new(item,1,150,1,0,1,true,false,"late"));
                check(state.History.Count==0&&file.Position==84&&queue.Resolve(state,point)==null,
                    "late same-path progress and handoff cannot adopt changed bytes");
            }
            file.Path=item.Path;file.Fingerprint="A";file.Pending=false;season.Round=round;
            if(episode.Files.Count==0)episode.Files.Add(file);
        }

        // A late opening must not let a retired child report, hold a file or issue an open.
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish=new TaskCompletionSource<IDisposable>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stale=new Lease();
        int received=0;
        var child=new MiniHandoff(queue.Items,point,false,_=>received++,(_,_)=>{
            started.SetResult();return finish.Task;});
        var clip=child.PrepareAsync("",(_,_)=>[]);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(4));
        child.Receive(new("progress",0,90,120,true),1000,false);
        child.Dispose();
        finish.SetResult(stale);
        check(await clip==null&&stale.Closed==1&&received==0,"child closed during verification");

        var live=new Lease();
        using(var active=new MiniHandoff(queue.Items,point,false,_=>received++,(_,_)=>Task.FromResult<IDisposable>(live))){
            check(await active.PrepareAsync("",(_,_)=>[])!=null&&live.Closed==0,"active child owns the verified file");
        }
        check(live.Closed==1,"child releases file after session");
    }
}
