using AnimeDesk;

static class RelinkChecks
{
    static IEnumerable<MediaFile> Files(LibraryState state) =>
        state.Seasons.SelectMany(s=>s.Episodes).SelectMany(e=>e.Files);

    static async Task Import(LibraryState state,params string[] paths) =>
        LibraryScanner.Apply(state,await LibraryScanner.ScanAsync(state,paths));
    static async Task Rescan(LibraryState state) =>
        LibraryScanner.Apply(state,await LibraryScanner.RescanAsync(state));

    public static async Task Run(string tmp,Action<bool,string> assert)
    {
        await CheckEvidence(tmp,assert);
        var home=Directory.CreateDirectory(Path.Combine(tmp,"relink")).FullName;
        var video=Path.Combine(home,"测试 S01E02.mkv");
        File.WriteAllText(video,"original video");
        var state=new LibraryState();
        await Import(state,video);
        var season=state.Seasons.Single();
        var episode=season.Episodes.Single();
        var cut=episode.Files.Single();
        episode.PreferredFileId=cut.Id;
        Watch.Update(state,season,episode,cut,new(),0,72,120,72);
        state.Captures.Add(new(){SeasonId=season.Id,EpisodeId=episode.Id,FileId=cut.Id,Position=37,Path="shots/test.png"});
        LibraryScanner.Detach(state,cut);
        await Import(state,home);
        assert(!Files(state).Any(),"folder scan respects explicit detach");
        var dbPath=Path.Combine(tmp,"relink-db");
        using(var store=new Store(dbPath))store.Save(state);
        using(var store=new Store(dbPath))state=store.Load();
        await Import(state,video);
        var recovered=Files(state).Single();
        assert(recovered.Id==cut.Id&&recovered.Position==72&&recovered.Duration==120&&
            recovered.Played.SequenceEqual(cut.Played),"reimport restores saved version and coverage after restart");
        assert(state.History.Single().FileId==recovered.Id&&state.Captures.Single().FileId==recovered.Id&&
            state.Seasons.Single().Episodes.Single().PreferredFileId==recovered.Id,"history, screenshot and preferred version survive reimport");

        LibraryScanner.Detach(state,recovered);
        var backup=Path.Combine(tmp,"detached.zip");
        using(var store=new Store(dbPath)){
            store.Save(state);
            store.Backup(backup);
            store.Save(new());
            state=store.Restore(backup);
        }
        var stamp=File.GetLastWriteTimeUtc(video);
        File.WriteAllBytes(video,[]);
        await Import(state,video);
        assert(!Files(state).Any()&&state.IgnoredPaths.Contains(video),"an incomplete explicit import cannot silently undo a detach");
        File.WriteAllText(video,"different film");
        File.SetLastWriteTimeUtc(video,stamp);
        await Import(state,video);
        var other=Files(state).Single();
        assert(other.Id!=cut.Id&&other.Position==0&&other.Played.Count==0&&other.Pending,
            "another video with the same path, length and timestamp cannot inherit detached progress");
        File.WriteAllText(video,"original video");
        File.SetLastWriteTimeUtc(video,stamp);
        await Import(state,video);
        var original=Files(state).Single(f=>f.Path==video);
        assert(original.Id==cut.Id&&original.Position==72&&state.History.Single().FileId==original.Id&&
            state.Captures.Single().FileId==original.Id&&other.Path=="","backup and restore retain the original identity across a path conflict");
        LibraryScanner.Detach(state,original);
        var moved=Path.Combine(home,"完全改名 S05E13.mkv");
        File.Move(video,moved);
        await Import(state,moved);
        assert(original.Path==moved&&original.Position==72&&
            state.Seasons.Single(s=>s.Id==season.Id).Episodes.Single(e=>e.Id==episode.Id).Files.Contains(original),
            "an unambiguous moved version returns to its original episode, ignoring the new filename");

        var duplicate=Path.Combine(home,"重复 S01E04.mkv");
        var renamed=Path.Combine(home,"重命名 S01E04.mkv");
        File.Copy(moved,duplicate);
        LibraryScanner.Detach(state,original);
        File.Move(moved,renamed);
        await Import(state,duplicate,renamed);
        assert(!Files(state).Any(f=>f.Id==original.Id)&&Files(state).Count(f=>f.Pending&&f.Position==0&&f.Path!="")==2,
            "two equally likely copies cannot claim the detached session");
        File.Copy(renamed,moved);
        await Import(state,moved);
        assert(Files(state).Count(f=>f.Id==original.Id)==1&&original.Path==moved&&original.Position==72,
            "an exact path and signature take precedence over another copy");
        LibraryScanner.Detach(state,original);
        var restoredSeason=state.Seasons.Single(s=>s.Id==season.Id);
        var restoredEpisode=restoredSeason.Episodes.Single(e=>e.Id==episode.Id);
        Watch.MarkUnwatched(restoredEpisode);
        assert(original.Played.Count==0,"mark unwatched also resets coverage for detached versions");
        Watch.Rewatch(restoredSeason);
        await Import(state,moved);
        assert(original.Position==0&&original.UpdatedUtc==default&&state.History.Count==1,
            "reattach after starting a new round keeps history but does not restore old progress");

        await VerifyRemoval(tmp,assert);
        var outside=Path.Combine(tmp,"单独文件 S01E03.mkv");
        File.WriteAllText(outside,"standalone");
        await Import(state,outside);
        var single=Files(state).Single(f=>f.Path==outside);
        single.Position=36;
        var savedStamp=File.GetLastWriteTimeUtc(outside);
        File.Delete(outside);
        await Rescan(state);
        assert(single.Problem=="本地视频文件不存在","manual rescan checks standalone videos along with folders");
        state=new LibraryState{Seasons=state.Seasons.Where(s=>s.Episodes.Any(e=>e.Files.Contains(single))).ToList()};
        var sibling=Path.Combine(tmp,"不应导入 S01E04.mkv");
        File.WriteAllText(sibling,"other");
        File.WriteAllText(outside,"standalone");
        var scanned=await LibraryScanner.RescanAsync(state);
        assert(single.Problem!=""&&scanned.Count==1,"standalone scan stages results without reading sibling files or updating records");
        LibraryScanner.Apply(state,scanned);
        assert(single.Problem==""&&single.Position==36&&state.Roots.Count==0&&!Files(state).Any(f=>f.Path==sibling),
            "standalone files become available after reconnect without a restart or adding a folder");
        File.WriteAllText(outside,"substitute");
        File.SetLastWriteTimeUtc(outside,savedStamp);
        await Rescan(state);
        assert(single.Problem.Contains("重新导入")&&single.Position==36,
            "manual rescan isolates same-size replacements even when the timestamp is unchanged");
        File.Delete(outside);
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside,"同名目录 S01E05.mkv"),"other");
        await Rescan(state);
        assert(single.Problem!=""&&state.Roots.Count==0&&!Files(state).Any(f=>f.Path.StartsWith(outside+Path.DirectorySeparatorChar)),
            "a directory replacing a standalone video must never become a watched folder");
        using var cancel=new CancellationTokenSource();
        cancel.Cancel();
        bool stopped=false;
        try{await LibraryScanner.RescanAsync(state,cancel.Token);}
        catch(OperationCanceledException){stopped=true;}
        assert(stopped&&single.Problem!=""&&single.Position==36,"cancelled standalone rescan preserves saved availability and progress");
    }

    enum Route { Original,Missing,Detached }
    enum Evidence { Exact,Contradiction,UnknownSize,NoSample,OtherSample,TwoCandidates,Reversed }

    static async Task CheckEvidence(string tmp,Action<bool,string> assert)
    {
        int cases=0;
        foreach(var route in Enum.GetValues<Route>())
        foreach(var evidence in Enum.GetValues<Evidence>()){
            bool multiple=evidence is Evidence.TwoCandidates or Evidence.Reversed;
            if(multiple&&route==Route.Original)continue;
            string label=$"relink {route}/{evidence}";
            string root=Path.Combine(tmp,"evidence-"+(++cases));
            string folder=Directory.CreateDirectory(Path.Combine(root,"videos")).FullName;
            string path=Path.Combine(folder,"Orbit S01E01.mkv");
            string second=Path.Combine(folder,"Orbit S01E02.mkv");
            string next=route==Route.Original?path:Path.Combine(folder,"Orbit S01E03.mkv");
            string db=Path.Combine(root,"db");
            File.WriteAllText(path,"sample A");
            if(multiple)File.Copy(path,second);
            var state=new LibraryState();
            void Restart(){
                using(var store=new Store(db))store.Save(state);
                using var reader=new Store(db);
                state=reader.Load();
            }
            await Import(state,folder);
            var season=state.Seasons.Single();
            var ep=season.Episodes.Single(e=>e.Number==1);
            var old=ep.Files.Single();
            ep.PreferredFileId=old.Id;
            Watch.Update(state,season,ep,old,new(),0,84,180,84);
            state.Captures.Add(new(){SeasonId=season.Id,EpisodeId=ep.Id,FileId=old.Id,Path="shots/old.png",Position=42});
            long length=old.Size;
            if(multiple||evidence==Evidence.Contradiction)old.Size++;
            if(evidence==Evidence.UnknownSize)old.Size=0;
            if(evidence==Evidence.NoSample)old.Fingerprint="";
            if(evidence==Evidence.Reversed)season.Episodes.Reverse();
            if(route==Route.Detached)
                foreach(var file in Files(state).ToArray())LibraryScanner.Detach(state,file);
            Restart();
            if(multiple)File.Delete(second);
            if(path!=next)File.Move(path,next);
            if(evidence==Evidence.OtherSample)File.WriteAllText(next,"sample B");
            if(route==Route.Detached)await Import(state,next);
            else await Rescan(state);
            Restart();
            var current=Files(state).Single(f=>f.Path==next);
            bool restore=evidence is Evidence.Exact or Evidence.UnknownSize;
            bool review=multiple||evidence==Evidence.Contradiction;
            bool correct=restore?current.Id==old.Id&&current.Position==84&&!current.Pending:
                current.Id!=old.Id&&current.Position==0&&current.Played.Count==0&&(!review||current.Pending);
            assert(correct&&current.Size==length,label+$" expected restored={restore}, review required={review}, actual reused={current.Id==old.Id}, position={current.Position}, pending={current.Pending}");
            if(correct&&review){
                string id=current.Id;
                LibraryScanner.Reassign(state,current,"Orbit",1,3,"正片");
                Restart();
                await Rescan(state);
                Restart();
                current=Files(state).Single(f=>f.Path==next);
                assert(current.Id==id&&current.Position==0&&await LibraryScanner.CanResumeAsync(current),
                    label+" user can confirm separately without reclaiming the old version");
            }
            var episodes=state.Seasons.SelectMany(s=>s.Episodes).ToArray();
            var original=episodes.Single(e=>e.Id==ep.Id);
            var saved=Watch.AllVersions(original).Single(f=>f.Id==old.Id);
            assert(saved.Size==(restore?length:old.Size)&&saved.Fingerprint==old.Fingerprint&&saved.Position==84&&
                   saved.Played is [{Start:0,End:84}]&&state.History.Single().FileId==old.Id&&state.History.Single().Position==84&&
                   state.Captures.Single().FileId==old.Id&&state.Captures.Single().Position==42&&
                   (original.PreferredFileId==old.Id||original.DetachedVersions?.Any(v=>v.File==saved&&v.Preferred)==true)&&
                   episodes.SelectMany(Watch.AllVersions).Count()==(multiple?3:restore?1:2),
                   label+" preserved original size, versions, preference, 84s, history and capture after SQLite reopen");
        }
        Console.WriteLine($"Checked {cases} relink evidence cases including reversed candidates and SQLite reopen");
    }

    static async Task VerifyRemoval(string tmp,Action<bool,string> assert)
    {
        var home=Directory.CreateDirectory(Path.Combine(tmp,"removed")).FullName;
        var video=Path.Combine(home,"已删除 S01E02.mkv");
        var dbPath=Path.Combine(tmp,"removed-db");
        File.WriteAllText(video,"only video");
        var state=new LibraryState();
        await Import(state,home);
        var season=state.Seasons.Single();
        var episode=season.Episodes.Single();
        var cut=episode.Files.Single();
        assert(!System.Text.Json.JsonSerializer.Serialize(episode).Contains("DetachedVersions"),
            "episodes without detached versions retain the original serialized fields");
        Watch.Update(state,season,episode,cut,new(),0,54,120,54);
        LibraryScanner.Detach(state,cut);
        state.History.Clear();
        await Import(state,video);
        assert(state.History.Count==0&&Files(state).Single().Position==54,
            "a relink restores playback position without resurrecting deleted history");

        Watch.Update(state,season,episode,cut,new(),54,60,120,6);
        LibraryScanner.Detach(state,cut);
        using(var store=new Store(dbPath)){
            store.Save(state);
            state.Seasons.Remove(season);
            state.History.RemoveAll(h=>h.SeasonId==season.Id);
            store.Save(state);
        }
        using(var store=new Store(dbPath))state=store.Load();
        await Rescan(state);
        assert(state.Seasons.Count==0&&state.History.Count==0,"removing a season discards its parked versions and keeps the path ignored");
        await Import(state,video);
        var fresh=Files(state).Single();
        assert(fresh.Id!=cut.Id&&fresh.Position==0&&fresh.Played.Count==0&&state.History.Count==0,
            "explicit reimport after season deletion cannot bring back private records");
    }
}
