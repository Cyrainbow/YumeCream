using AnimeDesk;

// Join real queue, host checkpoint and disk code without a renderer or WPF.
internal static class PlaybackOwnershipChecks
{
    static PlaybackQueue Queue(Season season,Episode ep,MediaFile file)=>
        PlaybackQueue.Create(season,ep,file,_=>"episode",out _)??throw new Exception("missing selected cut");

    static Task<IDisposable> Open(PlaybackQueue queue,LibraryState state,CancellationToken token=default)=>
        queue.AcquireAsync(state,queue.Items[queue.Index],token,(f,ct)=>MediaContent.OpenForPlaybackAsync(state,f,ct),
            file=>!MediaPathClaims.IsConflicted(state,file));

    internal static async Task Run(string tmp,Action<bool,string> check)
    {
        await StaleBusyScan(tmp,check);
        var folder=Directory.CreateDirectory(Path.Combine(tmp,"old-queue")).FullName;
        var path=Path.Combine(folder,"Queue S01E01.avi");
        File.WriteAllBytes(path,new byte[5541122]);
        var db=Path.Combine(tmp,"old-queue-db");
        var old=new MediaFile{Path=path,Size=104857600};
        var ep=new Episode{Number=1,Files=[old],PreferredFileId=old.Id,Watched=true};
        var owner=new Season{Series="Queue",Name="Queue",Number=1,Episodes=[ep]};
        var state=new LibraryState{Roots=[folder],Seasons=[owner]};
        Watch.Update(state,owner,ep,old,new(),0,84,240,84);
        state.Captures.Add(new(){Path="shots/legacy.png",SeasonId=owner.Id,EpisodeId=ep.Id,FileId=old.Id,Position=77});
        using(var store=new Store(db))store.Save(state);
        using(var store=new Store(db)){
            state=store.Load();
            owner=state.Seasons.Single();ep=owner.Episodes.Single();old=ep.Files.Single();
            var stale=Queue(owner,ep,old);
            var session=new ImportSession(state,()=>store.Save(state));
            var preview=await session.PreviewLink([path],owner);
            check(preview.Files.Single().Replacement&&old.Position==84&&ep.Files.Single()==old,
                "legacy 84s: preview warns before splitting");
            await session.Run([path],false,owner,false,preview);
            var current=owner.Episodes.SelectMany(e=>e.Files).Single();
            var queue=Queue(owner,owner.Episodes.Single(e=>e.Files.Contains(current)),current);
            check(current.Id!=old.Id&&queue.Items[queue.Index].ResumeSeconds==0,
                $"legacy 84s: new video expected resume=0 actual={queue.Items[queue.Index].ResumeSeconds}");
            var blocked=false;
            try{using var lease=await Open(stale,state);}
            catch(InvalidOperationException){blocked=true;}
            check(blocked,"legacy 84s: old queue refused after confirmation");
            void Record(PlaybackQueue q,string id,double position){
                var recorder=new WatchRecorder(state,q,false,null,store.SavePlayback,()=>store.Save(state));
                recorder.Report(new(q.Items[q.Index],position,240,position,0,position,true,false,id));
            }
            using(var lease=await Open(queue,state))Record(queue,"new-cut",7);
            Record(stale,"late",9);
            check(current.Position==7&&old.Position==84&&state.History.Count==2,
                $"late checkpoint expected 84/7/2 actual {old.Position}/{current.Position}/{state.History.Count}");
        }
        using(var reopened=new Store(db)){
            state=reopened.Load();
            var saved=state.Seasons.Single().Episodes.SelectMany(e=>e.Files).Single();
            var archive=state.Seasons.Single().Episodes.SelectMany(e=>e.DetachedVersions??[]).SingleOrDefault();
            check(archive is {Preferred:true,File.Position:84}&&archive.File.Id==old.Id&&saved.Position==7&&
                saved.Id!=old.Id&&state.History.Count==2&&state.History.Single(h=>h.FileId==old.Id).Position==84&&
                state.History.Single(h=>h.FileId==saved.Id).Position==7&&state.Captures.Single().FileId==old.Id,
                "real SQLite checkpoint preserves 84 seconds, original default, history and screenshot");
            check(await LibraryScanner.CanResumeAsync(saved),"verified replacement remains usable after restart");
            await VerifyRaces(state,saved,check);
        }
    }

    static async Task StaleBusyScan(string tmp,Action<bool,string> check)
    {
        foreach(var mode in new[]{"folder","standalone","duplicate"}){
            var root=Path.Combine(tmp,"busy-"+mode);
            var folder=Directory.CreateDirectory(Path.Combine(root,"media")).FullName;
            var path=Path.Combine(folder,"Sample S01E01.mkv");
            File.WriteAllText(path,"stable media");
            var db=Path.Combine(root,"profile");
            using var store=new Store(db);
            var state=store.Load();
            void Save()=>store.Save(state);
            await new ImportSession(state,Save).Run([mode=="standalone"?path:folder],false,null,false);
            var season=state.Seasons.Single();
            var episode=season.Episodes.Single();
            var file=episode.Files.Single();
            var queue=Queue(season,episode,file);
            LibraryScan stale;
            using(var writer=File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
                stale=await LibraryScanner.RescanAsync(state);
                check(stale.Entries[path].Error=="文件正在写入或占用中","observed real sharing violation "+mode);
            }
            using(var lease=await Open(queue,state)){
                var overlapping=await Open(queue,state);
                overlapping.Dispose();overlapping.Dispose();
                var sample=file.Fingerprint;
                file.Fingerprint="different";
                check(!MediaContent.IsOpen(state,file),"proof is scoped to the exact sampled cut "+mode);
                file.Fingerprint=sample;
                check(MediaContent.IsOpen(state,file),"releasing a handoff lease keeps the other read "+mode);
                if(mode=="duplicate")state.Seasons.Add(new(){Episodes=[new(){Files=[new(){Path=path}]}]});
                LibraryImport.Apply(state,stale,[],null,Save);
                var recorder=new WatchRecorder(state,queue,false,null,store.SavePlayback,Save);
                recorder.Report(new(queue.Items[0],5,90,5,0,5,true,false,"reading"));
                if(mode=="duplicate"){
                    check(file.Problem==MediaPathClaims.Problem&&state.History.Count==0&&file.Position==0,
                        "a current path conflict outranks the verified open");
                    continue;
                }
                check(file.Problem==""&&file.Position==5&&state.History.Count==1,
                    "a late sharing violation cannot suppress current playback "+mode);
                using var reader=new Store(db);
                var saved=reader.Load();
                check(!MediaContent.IsOpen(saved,saved.Seasons.Single().Episodes.Single().Files.Single()),
                    "read evidence is local to the open profile "+mode);
                check(saved.History.SingleOrDefault()?.FileId==file.Id&&
                    saved.Seasons.Single().Episodes.Single().Files.Single() is {Problem:"",Position:5},
                    "verified playback survives independent SQLite read "+mode);
            }
            check(!MediaContent.IsOpen(state,file),"final close releases verification "+mode);
            using(var writer=File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
                await new ImportSession(state,Save).Run([],false,null,true);
                check(file.Problem=="文件正在写入或占用中","a new lock after playback is still observed "+mode);
            }
        }
    }

    static async Task VerifyRaces(LibraryState state,MediaFile file,Action<bool,string> check)
    {
        var owner=state.Seasons.Single();
        var ep=owner.Episodes.Single(e=>e.Files.Contains(file));
        var queue=Queue(owner,ep,file);
        var other=new Season{Episodes=[new(){Files=[new(){Path=@"\\?\"+file.Path}]}]};
        foreach(string name in new[]{"duplicate","removed","unrelated","move","round","cancel","content"}){
            var signature=file.Fingerprint;
            int round=owner.Round;
            using var token=new CancellationTokenSource();
            var ready=new TaskCompletionSource<IDisposable>(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending=queue.AcquireAsync(state,queue.Items[queue.Index],token.Token,(_,_)=>ready.Task,
                f=>!MediaPathClaims.IsConflicted(state,f));
            using var handle=new MemoryStream();
            switch(name){
                case "duplicate":state.Seasons.Add(other);break;
                case "removed":state.Seasons.Add(other);state.Seasons.Remove(other);break;
                case "unrelated":owner.Rating=7;break;
                case "move":owner.Episodes.Remove(ep);break;
                case "round":owner.Round++;break;
                case "cancel":token.Cancel();break;
                case "content":file.Fingerprint="replacement";break;
            }
            ready.SetResult(handle);
            bool accepted=false;
            try{using var lease=await pending;accepted=true;}
            catch(InvalidOperationException){}
            catch(OperationCanceledException)when(token.IsCancellationRequested){}
            check(!handle.CanRead&&accepted==(name is "unrelated" or "removed"),"disk wait: "+name);
            if(name=="duplicate"){
                bool invoked=false,denied=false;
                try{using var ignored=await queue.AcquireAsync(state,queue.Items[queue.Index],default,(_,_)=>{
                    invoked=true;return Task.FromResult<IDisposable>(new MemoryStream());
                },f=>!MediaPathClaims.IsConflicted(state,f));}
                catch(InvalidOperationException){denied=true;}
                check(denied&&!invoked,"duplicate alias refused before opening");
            }
            state.Seasons.Remove(other);
            file.Fingerprint=signature;owner.Round=round;
            if(!owner.Episodes.Contains(ep))owner.Episodes.Add(ep);
        }
    }
}
