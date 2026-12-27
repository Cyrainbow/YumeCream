using AnimeDesk;

static class SeasonSourceChecks
{
    static async Task Import(LibraryState state,params string[] paths) =>
        LibraryScanner.Apply(state,await LibraryScanner.ScanAsync(state,paths));
    static IEnumerable<MediaFile> Files(Season season) => season.Episodes.SelectMany(e=>e.Files);

    public static async Task Run(string tmp,Action<bool,string> assert)
    {
        var home=Directory.CreateDirectory(Path.Combine(tmp,"season-source")).FullName;
        string Video(string name,string folder="series"){
            var path=Path.Combine(Directory.CreateDirectory(Path.Combine(home,folder)).FullName,name+".mkv");
            File.WriteAllText(path,Guid.NewGuid().ToString());
            return path;
        }
        var state=new LibraryState();
        var first=Video("Coast Chronicle - 01");
        var second=Video("Coast Chronicle S - 01");
        var third=Video("风中的约定 - 01");
        await Import(state,first,second,third);
        var db=Path.Combine(tmp,"season-source-db");
        using(var store=new Store(db)){store.Save(state);state=store.Load();}
        assert(state.Seasons.Count==3&&state.Seasons.All(s=>s.ImportSource==null),"legacy seasons load without assuming a grouping");
        var main=state.Seasons.Single(s=>s.Series=="Coast Chronicle");
        var sequel=state.Seasons.Single(s=>s.Series=="Coast Chronicle S");
        var finale=state.Seasons.Single(s=>s.Series=="风中的约定");
        var episode=sequel.Episodes.Single();
        var cut=episode.Files.Single();
        episode.PreferredFileId=cut.Id;
        episode.Watched=true;
        Watch.Update(state,sequel,episode,cut,new(),0,80,125,80);
        state.Captures.Add(new(){SeasonId=sequel.Id,EpisodeId=episode.Id,FileId=cut.Id,Position=37,Path="shots/test.png"});
        sequel.Name="海岸纪事 续章";
        sequel.CaptureImportSource();
        sequel.Series="海岸纪事";
        sequel.Number=2;
        sequel.CaptureImportSource();
        sequel.Series=main.Series;
        finale.CaptureImportSource();
        finale.Name="海岸纪事 终章";
        finale.Series=main.Series;
        finale.Number=3;
        using(var store=new Store(db)){store.Save(state);state=store.Load();}
        var restored=state.Seasons.Single(s=>s.Id==sequel.Id);
        var last=state.Seasons.Single(s=>s.Id==finale.Id);
        assert(restored.ImportSource==new SeasonSource("Coast Chronicle S",1)&&
            last.ImportSource==new SeasonSource("风中的约定",1),"first local keys survive metadata edits, regrouping and restart");
        assert(LibraryScanner.Matches(last,"风中的约定"),"search still finds the original release title");

        var part2=Video("[Group] Coast Chronicle S - 02 [1080p]");
        var ending=Video("风中的约定 - 02");
        var alternative=Video("Coast Chronicle S - 01 [720p]","alternate");
        await Import(state,home);
        LibraryScanner.Apply(state,await LibraryScanner.RescanAsync(state));
        assert(state.Seasons.Count==3&&Files(restored).Count()==3&&Files(restored).Any(f=>f.Path==part2&&!f.Pending)&&
            Files(last).Count()==2&&Files(last).Any(f=>f.Path==ending&&!f.Pending),"new releases and repeated scans find the original grouped season once");
        var ep=restored.Episodes.Single(e=>e.Id==episode.Id);
        var preferred=ep.Files.Single(f=>f.Id==cut.Id);
        assert(ep.Files.Any(f=>f.Path==alternative&&!f.Pending)&&ep.PreferredFileId==preferred.Id&&ep.Watched&&preferred.Position==80&&
            state.History.Single().FileId==preferred.Id&&state.Captures.Single().EpisodeId==ep.Id,"alternate versions preserve progress, default cut and history");
        LibraryScanner.Reassign(state,preferred,restored.Series,2,1,"正片",target:restored);
        assert(ep.PreferredFileId==preferred.Id,"confirming an unchanged file keeps the preferred cut");

        var numeric=Video("Coast Chronicle S02E01","numeric");
        var alias=Video("海岸纪事 续章 S02E01","numeric");
        await Import(state,numeric,alias);
        var pending=Files(restored).Where(f=>f.Pending).ToArray();
        assert(pending.Length==2&&pending.All(f=>!ep.Files.Contains(f))&&ep.Files.Count==2&&ep.PreferredFileId==preferred.Id,
            "display-only and translated matches stay separate from confirmed versions");
        var manual=state.Seasons.Single(s=>s.Id==main.Id);
        var correction=pending.Single(f=>f.Path==numeric);
        LibraryScanner.Reassign(state,correction,manual.Series,1,5,"正片",rememberFolder:true,target:manual);
        var numeric2=Video("Coast Chronicle S02E02","numeric");
        await Import(state,numeric2);
        assert(manual.Episodes.Single(e=>e.Number==6).Files.Single() is {Pending:false} corrected&&corrected.Path==numeric2,
            "a manual directory and offset take precedence over season grouping");

        var other=new Season{Name="另一部作品",Series="另一部作品",Number=2,ImportSource=restored.ImportSource};
        state.Seasons.Add(other);
        var conflict=Video("Coast Chronicle S - 03");
        await Import(state,conflict);
        var unresolved=state.Seasons.SelectMany(Files).Single(f=>f.Path==conflict);
        assert(unresolved.Pending&&restored.Episodes.Count(e=>e.Files.Any(f=>!f.Pending))==2&&Files(other).All(f=>f.Pending),
            "a source shared by different groups is never accepted silently");
        var duplicate=new Season{Series=main.Series,Name="同名新作",Number=2};
        state.Seasons.Add(duplicate);
        var numeric3=Video("Coast Chronicle S02E03","unknown");
        await Import(state,numeric3);
        var uncertain=state.Seasons.SelectMany(Files).Single(f=>f.Path==numeric3);
        assert(uncertain.Pending&&LibraryScanner.AmbiguousTarget(state,main.Series,2),
            "a numeric season already in the library cannot silently absorb or displace a grouped season");
        bool blocked=false;
        try{LibraryScanner.Reassign(state,uncertain,main.Series,2,3,"正片",rememberFolder:true);}
        catch(ArgumentException){blocked=true;}
        assert(blocked&&uncertain.Pending&&state.FolderRules.Count==1,"an ambiguous correction cannot change the file or directory binding");
        LibraryScanner.Reassign(state,uncertain,main.Series,2,3,"正片",target:duplicate);
        assert(!uncertain.Pending&&Files(duplicate).Single()==uncertain,"an explicit target resolves the conflict");

        var detached=new Season{Series="旧版已解绑",Episodes=[new(){DetachedVersions=[new(new(),true)]}]};
        detached.CaptureImportSource();
        assert(detached.ImportSource==new SeasonSource("旧版已解绑",1),"temporarily detached versions retain the release title");
        var wishlist=new Season{Series="尚未导入"};
        wishlist.CaptureImportSource();
        assert(wishlist.ImportSource==null,"a wishlist entry does not reserve a release key");

        var parent=new Season{Series="Sea Letters",Name="海上来信"};
        var linked=new Season{Series=parent.Series,Name="海上来信 R",Number=2,ImportSource=new("Sea Letters R",1),
            Aliases=["海上书简 R","海上来信","海上来信 R","Sea Letters","约定之章"]};
        var next=new Season{Series=parent.Series,Name="海上来信 Z",Number=3,ImportSource=new("Sea Letters Z",1),
            Aliases=["约定之章","Sea Letters R"]};
        var translated=new LibraryState{Seasons=[linked,next,parent]};
        var localized=Video("海上来信 R - 02","translations");
        var aliasOnly=Video("海上书简 R - 02","translations");
        var ambiguous=Video("约定之章 - 03","translations");
        var explicitFirst=Video("海上来信 S01E01","translations");
        var source=Video("Sea Letters R - 02","translations");
        var bound=Video("海上来信 R - 04","fixed");
        translated.FolderRules.Add(new(Path.GetDirectoryName(bound)!,next.Id,1));
        await Import(translated,localized,aliasOnly,ambiguous,explicitFirst,source,bound);
        await Import(translated,localized,aliasOnly,ambiguous,explicitFirst,source,bound);
        assert(translated.Seasons.Count==3 && translated.Seasons.SelectMany(Files).Count()==6,
            "translated release names do not duplicate a grouped season or files on rescan");
        assert(Files(linked).Count(f=>(f.Path==localized||f.Path==aliasOnly)&&f.Pending)==2&&
            linked.Episodes.Single(e=>e.Files.Any(f=>f.Path==source)).Files.Single() is {Pending:false},
            "name and alias hints only create isolated pending files while an original release key wins");
        assert(translated.Seasons.SelectMany(Files).Single(f=>f.Path==ambiguous) is {Pending:true} shared&&shared.Reason.Contains("多个季度"),
            "a shared translation requires explicit confirmation");
        assert(Files(parent).Single() is {Pending:false} baseFile&&baseFile.Path==explicitFirst,
            "a localized first season takes precedence over a grouped sequel's generic alias");
        assert(next.Episodes.Single(e=>e.Number==5).Files.Single() is {Pending:false} fixedFile&&fixedFile.Path==bound,
            "a user-specified folder and offset override translated hints");

        // Simulate edits saved by a build with no import identity or folder rule.
        var oldPath=Video("Legacy Story T - 01","legacy");
        var oldState=new LibraryState();
        await Import(oldState,oldPath);
        var oldSeason=oldState.Seasons.Single();
        oldSeason.Series="Legacy Story";
        oldSeason.Name="旧作终章";
        oldSeason.Number=3;
        var oldEpisode=oldSeason.Episodes.Single();
        oldEpisode.PreferredFileId=oldEpisode.Files.Single().Id;
        var old2=Video("Legacy Story T - 02","legacy");
        var old3=Video("[Group] Legacy Story T - 03","legacy");
        await Import(oldState,old2,old3);
        await Import(oldState,old2,old3);
        assert(oldState.Seasons.Count==1&&Files(oldSeason).Count(f=>f.Pending&&f.Reason.Contains("旧档案"))==2&&
            oldSeason.Number==3&&oldSeason.Series=="Legacy Story"&&oldSeason.ImportSource==null&&
            oldEpisode.Files.Single().Id==oldEpisode.PreferredFileId&&oldState.FolderRules.Count==0,
            "legacy edits only offer a review hint for matching releases in the same directory");
        var otherPath=Video("Legacy Story T - 04","elsewhere");
        await Import(oldState,otherPath);
        assert(oldState.Seasons.Count==2&&!Files(oldSeason).Any(f=>f.Path==otherPath),
            "a legacy title in a different directory is not a binding");
        var unrelated=Video("Moon Garden - 01","legacy");
        await Import(oldState,unrelated);
        assert(oldState.Seasons.Count==3&&!Files(oldSeason).Any(f=>f.Path==unrelated),
            "sharing a directory alone cannot link unrelated releases");
        var pendingOnly=new Season{Series="未确认",Number=2,Episodes=[new(){Files=[new(){Path=oldPath,Pending=true}]}]};
        var pendingState=new LibraryState{Seasons=[pendingOnly]};
        await Import(pendingState,old2);
        assert(pendingState.Seasons.Count==2&&Files(pendingOnly).Count()==1,"a pending file never establishes a legacy key");
        var duplicateLegacy=new Season{Series="另一档案",Number=2,Episodes=[new(){Files=[new(){Path=old2}]}]};
        var oldOnly=new Season{Series="旧档案",Number=3,Episodes=[new(){Files=[new(){Path=oldPath}]}]};
        var twoLegacy=new LibraryState{Seasons=[duplicateLegacy,oldOnly]};
        await Import(twoLegacy,old3);
        assert(twoLegacy.Seasons.Count==2&&twoLegacy.Seasons.SelectMany(Files).Single(f=>f.Path==old3) is {Pending:true} collision&&
            collision.Reason.Contains("多个"),"conflicting legacy examples cannot silently choose a season");
    }
}
