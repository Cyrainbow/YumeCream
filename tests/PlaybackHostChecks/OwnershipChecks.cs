using AnimeDesk;

static class OwnershipChecks
{
    public static void Run(Action<bool,string> check)
    {
        var state=new LibraryState();
        var file=new MediaFile{Path="01.mkv"};
        var episode=new Episode{Number=1,Files=[file]};
        var season=new Season{Episodes=[episode]};
        state.Seasons.Add(season);
        PlaybackQueue Queue()=>PlaybackQueue.Create(season,episode,file,_=>"",out _)!;
        var queue=Queue();
        var root=Path.GetFullPath("test-profile");
        bool fail=true;
        int writes=0;
        void Save(){if(fail)throw new IOException();writes++;}
        var registry=new CaptureRegistry(state,queue,root,new GalleryArchive(state.Captures,Save));
        var frame=new PlayerCapture(queue.Items[0],2,Path.Combine(root,"shots","one.png"),false);
        try{registry.Register(frame);throw new Exception("missing failure");}catch(IOException){}
        bool clean=state.Captures.Count==0;
        fail=false;
        registry.Register(frame);
        int afterRetry=state.Captures.Count;
        var progress=new PlayerProgress(queue.Items[0],1,100,1,0,1,true,false,"old");
        int checkpoints=0;
        WatchRecorder Recorder(PlaybackQueue q)=>new(state,q,false,null,(_,_)=>checkpoints++,()=>checkpoints++);
        var stale=Recorder(queue);
        stale.Report(progress);
        Watch.Rewatch(season);
        stale.Report(progress with {Ended=true,Position=100,To=100});
        Console.WriteLine($"Rollback={clean}, after retry={afterRetry}, stale end={file.EndedNaturally}, checkpoints={checkpoints}");
        check(clean&&afterRetry==1,"capture atomicity and retry");
        check(!file.EndedNaturally&&file.Position==0&&checkpoints==1,"late end after rewatch");
        stale.Report(progress with{SessionId="late-first",Ended=true});
        check(file.Position==0&&!file.EndedNaturally&&checkpoints==1,"reject late first sample from previous round");
        var current=Queue();
        var fresh=Recorder(current);
        fresh.Report(progress with{Item=current.Items[0]});
        check(file.Position==0&&checkpoints==1,"old session cannot be reopened in a fresh queue");
        fresh.Report(progress with{Item=current.Items[0],SessionId="new"});
        check(file.Position==1&&checkpoints==2&&state.History.Count==2&&state.History.Last().Round==season.Round,
            "new round is writable without changing old history");
        registry.Register(frame);
        check(state.Captures.Count==1&&writes==1,"successful repeat is a no-op");
        var sub=frame with{Path=Path.Combine(root,"shots","two.png"),Subtitles=true};
        fail=true;
        try{registry.Register(sub);throw new Exception("missing failure");}catch(IOException){}
        check(state.Captures.Count==1&&state.Captures[0].Path.EndsWith("one.png"),"pair second registration rollback");
        fail=false;
        registry.Register(sub);
        registry.Register(sub);
        check(state.Captures.Count==2&&registry.ToggleFavorite(sub),"pair retry and favorite");
        var original=state.Captures[0];
        state.Captures.Add(new(){SeasonId=season.Id,EpisodeId=episode.Id,FileId=file.Id,Path="SHOTS/ONE.PNG",Favorite=true,Position=2});
        check(!registry.ToggleFavorite(frame)&&state.Captures.Count==2,"legacy duplicate favorite coalesced");
        check(file.Position==1&&state.History.Count==2&&checkpoints==2,"capture independent of playback");
    }
}
