using AnimeDesk;

static class QueryChecks
{
    static readonly DateTime Noon=new(2024,2,29,12,0,0,DateTimeKind.Local);

    internal static void Run(Action<bool,string> check)
    {
        Shelf(check);
        History(check);
        PageQueryChecks.Run(check);
    }

    static void Shelf(Action<bool,string> check)
    {
        var day=Noon.ToUniversalTime();
        var file=new MediaFile{UpdatedUtc=day,Resolution="1080p"};
        var absent=new MediaFile{UpdatedUtc=day.AddDays(2),Problem="失联"};
        var pending=new MediaFile{UpdatedUtc=day.AddDays(1),Pending=true,Resolution="2160p"};
        var one=new Season{Name="C",Series="青空",Aliases=["Original-VOD"],Number=1,AddedUtc=day,Year=2020,Favorite=true,Rating=6,Score=9,
            Episodes=[new(){Number=1,Files=[absent,pending]}]};
        var two=new Season{Name="B",Series="青空",Number=2,AddedUtc=day.AddDays(-2),Year=2023,Status="在看",
            Collections=["夏夜"],Aliases=["Skyline"],Tags=["清新"],Genres=["日常"],Rating=8,Score=7.5,Finished=true,Total=2,
            Episodes=[new(){Number=1,Files=[file]},new(){Kind="OVA",Files=[new()]}]};
        var other=new Season{Name="A",AddedUtc=day.AddDays(-1),Year=2021,Favorite=true,Collections=["夏夜"],Rating=10,Score=7};
        Season[] source=[one,two,other];
        var settings=new Settings{Group=false};
        var all=new ShelfQuery(false,"夏夜",s=>s==other?1:0);
        var hearts=new ShelfQuery(true,"",_=>0);
        var folder=new ShelfQuery(true,"夏夜",_=>0);
        string Matches(ShelfQuery shelf,string text="")=>string.Concat(shelf.Select(source,text,settings).Select(s=>s.Name));

        foreach(var (sort,expected) in new[]{("名称","ABC"),("最近添加","CAB"),("个人评分","ABC"),("Bangumi 评分","CBA"),
            ("上映年份","BAC"),("最近观看","BCA")}){
            settings.Sort=sort;
            check(Matches(all)==expected,"shelf sort "+sort);
        }
        check(SeasonQuery.PendingCount(source)==1&&!SeasonQuery.Available(one)&&SeasonQuery.CountLocal(two)==1,
            "pending and missing cuts excluded, OVA not counted as main");
        check(SeasonQuery.QuickFind(source,"").SequenceEqual([two])&&SeasonQuery.QuickFind(source,"  清新  ").SequenceEqual([two]),
            "quick search ranks active files and uses tag matcher");
        settings.Sort="最近添加";
        settings.Group=true;
        check(Matches(all)=="BA"&&Matches(all,"originalvod")=="C","group picks playable after filtering, keeps first series slot");
        check(Matches(hearts)=="CA"&&Matches(folder)=="AB","hearts and named folders filter before grouping");
        var options=folder.FilterOptions([..source,new(){Year=2021},new()],["在看"])
            .ToDictionary(x=>x.Key,x=>x.Values.Where(v=>v!="").ToArray());
        check(options["年份"].SequenceEqual(["2023","2021","2020"])&&options["类型"].Single()=="日常"&&
            options["标签"].Single()=="清新"&&options["清晰度"].SequenceEqual(["2160p","1080p"]),
            "filter choices include hidden cuts and retain source order except distinct years");
        check(options.ContainsKey("收藏")&&!hearts.FilterOptions(source,[]).Any(f=>f.Key=="收藏"),
            "heart view hides favorite selector without changing folder choices");
        check(all.Select(source.Reverse(),"",settings).SequenceEqual([two,other]),
            "playable representative survives reversed input");
        settings.Filters=new(){["收藏"]="未收藏"};
        check(Matches(hearts)=="CA"&&Matches(folder)=="B"&&Matches(all)=="B","heart view masks saved favorite filter only");
        settings.Filters["状态"]="在看";
        var cleared=hearts.Cleared(settings.Filters);
        check(cleared.Count==1&&cleared["收藏"]=="未收藏"&&settings.Filters.Count==2&&all.Cleared(settings.Filters).Count==0,
            "clearing visible filters leaves saved library restriction and editor input intact");
        settings.Filters=new(){["状态"]="在看",["年份"]="2023",["类型"]="日常",["标签"]="清新",["个人评分"]="8",
            ["公共评分"]="7.5",["清晰度"]="1080p",["收藏"]="未收藏",["完结"]="已完结",["本地视频"]="可播放"};
        check(Matches(all,"sky-line")=="B","all shelf predicates and aliases intersect");
        settings.Filters["公共评分"]="8";
        check(Matches(all)=="","score lower bound");
        settings.Group=false;
        foreach(var (filter,expected) in new[]{("缺集","AB"),("待确认","C"),("可播放","B"),("无可用文件","CA")}){
            settings.Filters=new(){["本地视频"]=filter};
            check(Matches(all)==expected,"local filter "+filter);
        }
        file.UpdatedUtc=DateTime.MinValue;
        one.Episodes[0].Files.Add(new());
        settings.Group=true;settings.Filters.Clear();
        check(Matches(all)=="CA","equally playable seasons prefer lower number");
        file.UpdatedUtc=day;
        check(Matches(all)=="BA","recent cut wins over lower number");
        int saves=0;
        var edits=new ShelfPreferences(settings,()=>saves++);
        edits.Sort("名称");
        edits.ToggleGroup();
        edits.SetFilters(cleared);
        check(saves==3&&!settings.Group&&settings.Sort=="名称"&&Matches(all)=="B","deferred shelf preferences save once per action");
        check(source.SequenceEqual([one,two,other])&&one.Favorite&&two.Status=="在看","queries do not mutate source");
    }

    static void History(Action<bool,string> check)
    {
        HistoryReplayChecks.Run(check);
        var cut=new MediaFile{Position=35,Path="original.mkv",Fingerprint="original"};
        var ep=new Episode{Number=1,Files=[cut]};
        var first=new Season{Name="青空",Aliases=["Skyline"],Episodes=[ep],Genres=["旅行","校园"],Rating=9,Status="看完",Manual=true};
        var other=new Season{Name="海岸",Genres=["校园"],Rating=7};
        WatchSession Session(Season s,DateTime local,double seconds,int round=1)=>new(){
            SeasonId=s.Id,EpisodeId=s==first?ep.Id:"legacy",FileId=cut.Id,Round=round,
            StartedUtc=local.ToUniversalTime(),Seconds=seconds,Position=20};
        var legacy=Session(other,Noon.AddDays(1),12);
        var state=new LibraryState{Seasons=[first,other],History=[
            Session(first,Noon.AddYears(-1),100),Session(first,Noon,30,2),
            Session(first,Noon.AddHours(1),60,2),legacy,
            Session(new(),Noon.AddDays(2),18)]};
        var page=HistoryQuery.Read(state,"",2,0);
        check(page.More&&page.Shown==2&&page.Rows[0].Session==legacy&&page.Rows[0].Episode==null,
            "history skips orphan seasons and allows missing episodes");
        var next=HistoryQuery.Read(state,"",4,page.Shown);
        check(!next.More&&next.Shown==4&&next.Rows.Length==2&&next.Rows[0].Started==Noon,"history page appends by local date");
        var filtered=HistoryQuery.Read(state,"  skyline ",40,0);
        var row=filtered.Rows[0];
        check(filtered.Rows.Length==3&&row.CurrentFile(state)==cut&&row.ResumePosition==15,"history resolves exact cut with a five second rewind");
        var duplicate=new MediaFile{Id=cut.Id,Path="wrong.mkv",Fingerprint="other"};
        ep.Files.Add(duplicate);
        check(row.CurrentFile(state)==null,"history refuses duplicate playable cuts even when the first is correct");
        ep.Files.Reverse();
        check(row.CurrentFile(state)==null,"reversing duplicate cuts must not redirect history");
        ep.Files.Remove(duplicate);
        cut.Pending=true;
        check(row.CurrentFile(state)==null,"pending media cannot authorize a history replay");
        cut.Pending=false;
        state.History.Remove(row.Session);
        check(row.CurrentFile(state)==null,"removed history row cannot authorize replay");
        state.History.Insert(2,row.Session);
        ep.Files.Insert(0,new(){Id=cut.Id,Problem="失联"});
        check(row.CurrentFile(state)==null,"legacy duplicate ID does not bypass an unavailable first match");
        ep.Files.Clear();
        check(row.CurrentFile(state)==null,"stale history action does not substitute another cut");
        var year=new YearStatistics(state,2024,2026);
        check(year.Years.SequenceEqual([2026,2024,2023])&&year.LifetimeSeconds==220&&year.Seconds==120,
            "local year selection and session wall time");
        check(year.Seasons==2&&year.Completed==1&&year.Episodes==2&&year.Rewatches==1,"series, episode and rewatch deduplication");
        check(year.Days.Count==3&&year.Days[Noon.Date]==90&&year.MonthHours[1]==90d/3600&&year.MonthHours[2]==30d/3600,
            "leap day and month totals include legacy sessions");
        check(year.Genres.SequenceEqual(["校园","旅行"])&&year.Ratings.SequenceEqual([(9,1),(7,1)]),"seen seasons drive genre and rating groups");
        new ArchiveEdits(state,()=>{}).ClearHistory();
        var empty=new YearStatistics(state,2024,2026);
        check(empty.Days.Count==0&&empty.Seconds==0&&empty.MonthHours.All(v=>v==0)&&empty.Completed==1&&cut.Position==35,
            "clearing history recomputes totals without clearing manual status or position");
    }
}
