using AnimeDesk;

static class PageQueryChecks
{
    internal static void Run(Action<bool,string> check)
    {
        MissingEpisodes(check);
        ReplayAtEnd(check);
        var stamp=new DateTime(2025,1,2,12,0,0,DateTimeKind.Utc);
        var preferred=new MediaFile{Duration=90,Position=5,UpdatedUtc=stamp.AddHours(-2)};
        var recent=new MediaFile{Duration=90,Position=45,UpdatedUtc=stamp};
        var main=new Episode{Number=1,PreferredFileId=preferred.Id,Files=[preferred,recent]};
        var missing=new Episode{Number=2,Files=[new(){Pending=true}]};
        var ova=new Episode{Kind="OVA",Number=1,Files=[new(){Resolution="1080p"}]};
        var season=new Season{
            Name="春日",Series="青空",Number=2,Year=2025,AddedUtc=stamp,Manual=true,Status="看完",Favorite=true,
            Total=3,Finished=true,Rating=9,Score=8.2,Cover="poster",Background="wide",
            Episodes=[new(){Kind="NCED",Number=1},ova,missing,main,new(){Kind="NCOP",Number=2},new(){Kind="NCOP",Number=1}]};
        var earlier=new Season{Series=season.Series,Number=1,Name="初夏",AddedUtc=stamp.AddDays(-1),Favorite=true,Status="在看"};
        var newest=new Season{Name="雪",AddedUtc=stamp.AddDays(2),Episodes=[new(){Files=[new(){Pending=true,UpdatedUtc=stamp.AddDays(2)}]}]};
        Season[] library=[earlier,newest,season];
        var prefs=new Settings{HomeRows=["继续观看","我的收藏","正在追番","最近添加"]};
        HomeQuery Home(int seed=1)=>HomeQuery.Read(library,prefs,seed,3,2);
        var home=Home();
        check(home.Hero==season&&home.Rows.Select(r=>r.Title).SequenceEqual(["我的收藏","正在追番","最近添加"]),
            "hero uses latest confirmed date and does not duplicate continue row");
        check(home.Rows[0].Seasons.SequenceEqual([earlier])&&home.Rows[2].Seasons.SequenceEqual([newest,season]),
            "home deduplicates by first visible series in each row");
        prefs.Hero="关闭";
        var hidden=Home();
        check(hidden.Hero==null&&hidden.Rows[0].Wide&&hidden.Rows[0].Seasons.Single()==season,
            "manual completion with current progress remains in continue");
        prefs.Hero="指定作品";prefs.HeroId=earlier.Id;
        check(Home().Hero==earlier,"explicit home season");
        prefs.HeroId="no-longer-present";
        check(Home().Hero==season,"missing explicit home season falls back");
        prefs.Hero="我的收藏";
        check(Home().Hero==season&&Home(0).Hero==earlier,"favorite selection seed stable across redraws");
        prefs.Hero="正在观看";
        check(Home().Hero==earlier,"watching pool honors manual status");
        prefs.Hero="指定图片";prefs.HeroImage="chosen";
        int lookups=0;
        string? Shot(string id){lookups++;return id==season.Id?"favorite":null;}
        var artwork=HomeQuery.Artwork(season,true,prefs,Shot);
        check(artwork.First()==("chosen",1440)&&lookups==0,"chosen image does not eagerly inspect captures");
        check(artwork.SequenceEqual([("chosen",1440),("wide",1440),("favorite",1440),("poster",480)])&&lookups==1,
            "home image fallback order and decode sizes");
        prefs.Private=true;
        check(HomeQuery.Artwork(season,false,prefs,Shot).SequenceEqual([("wide",1440)])&&lookups==1,
            "private details omit favorites, home image and poster fallback");

        var detail=new SeasonDetail(season,true,true,true);
        check(detail.Playback.File==recent&&detail.Playback.Ratio==.5&&detail.Playback.Episode==main,
            "resume card uses the watched cut despite another preferred version");
        check(detail.Tabs.SequenceEqual(["剧集","资料","我的评价","角色与声优","关联作品","我的截图"])&&
            detail.SelectTab("资料")=="资料"&&new SeasonDetail(earlier,false,false,false).SelectTab("我的截图")=="剧集",
            "detail optional sections and safe fallback");
        check(detail.Summary=="青空"&&detail.Metadata.Contains("全 3 集")&&detail.Metadata.Contains("我的评分 9"),
            "detail metadata and alternate series name");
        var episodes=new EpisodeQuery(library,season,"已移除");
        check(episodes.Seasons.SequenceEqual([earlier,season])&&episodes.Kind=="正片"&&
            episodes.Kinds.SequenceEqual(["正片","OVA","附加内容"]),"detail series and tabs preserve kind order");
        check(episodes.Missing.SequenceEqual([2,3])&&episodes.Items[0].File==preferred&&episodes.Items[0].Subtitle=="2 个版本"&&
            episodes.Items[1].Subtitle=="待确认","missing regular episodes exclude pending and extras, cards show default cut");
        var extras=new EpisodeQuery(library,season,"附加内容");
        check(extras.Items.Select(x=>x.Heading).SequenceEqual(["无字幕片头",null,"无字幕片尾"])&&
            extras.Items[0].Episode.Number==1&&extras.Missing.Length==0,"bonus heading and episode sort");
        check(new EpisodeQuery(library,season,"OVA").Items.Single().Subtitle=="1080p","episode resolution fallback");
        var empty=new EpisodeQuery(library,earlier,"OVA");
        check(empty.Kind=="正片"&&empty.Items.Length==0&&empty.Missing.Length==0,"empty detail fallback");
        check(PlaybackSummary.RatioOf(new(){Position=5})==0&&PlaybackSummary.RatioOf(new(){Duration=60,Position=90})==1,
            "unknown duration and bounded progress");
        check(season is {Status:"看完",Manual:true}&&recent.Position==45&&main.PreferredFileId==preferred.Id&&season.Episodes[1]==ova,
            "presentation never mutates order, preferences or progress");
    }

    static void ReplayAtEnd(Action<bool,string> check)
    {
        var now=new DateTime(2025,1,2,12,0,0,DateTimeKind.Utc);
        var s=new Season{Status="看完",Finished=true,Total=3,Round=2};
        for(int i=1;i<=3;i++)s.Episodes.Add(new(){Number=i,Watched=true,Files=[
            new(){Position=90,Duration=90,UpdatedUtc=now.AddMinutes(i),EndedNaturally=true}]});
        var first=s.Episodes[0].Files[0];
        var last=s.Episodes[2].Files[0];
        var prefs=new Settings{Hero="关闭",HomeRows=["继续观看","最近添加"]};
        bool OnContinueRow()=>HomeQuery.Read([s],prefs,0,3,3).Rows.Any(row=>row.Title=="继续观看");
        PlaybackSummary Detail()=>new SeasonDetail(s,false,false,false).Playback;
        var queue=PlaybackQueue.Create(s,null,null,_=>"episode",out _);
        check(Detail().Episode==s.Episodes[0]&&Detail().File==first&&!Detail().Continuing&&
            Detail().Ratio==0&&Detail().ActionText("播放")=="从头播放"&&queue?.Start.File==first&&queue.Items[queue.Index].ResumeSeconds==0,
            "fully finished season offers replay with the same zero start as the queue");
        check(!OnContinueRow()&&PlaybackSummary.RatioOf(first)==1&&s.Episodes.All(e=>e.Watched)&&
            s.Status=="看完"&&s.Round==2&&first.Position==90,"replay does not hide episode completion or change the round");
        s.Status="在看";
        check(!OnContinueRow(),"an end-only position is not a resumable cut even with manual status");
        first.Position=89.5;
        check(!Detail().Continuing&&Detail().Ratio==0,"use the queue end tolerance for rounded timestamps");
        s.Status="看完";s.Manual=true;last.Position=43;last.EndedNaturally=false;
        check(Detail().Continuing&&Detail().File==last&&Detail().ActionText("播放")=="继续观看"&&OnContinueRow()&&s.Manual&&s.Status=="看完",
            "manual completion keeps an active rewatch and its position");
        last.Duration=0;
        check(Detail().Continuing&&Detail().Ratio==0,"unknown duration is not end evidence");
        last.Duration=90;last.UpdatedUtc=default;last.Position=0;s.Episodes[2].Watched=false;
        s.Status="在看";
        check(Detail().File==last&&!Detail().Continuing&&Detail().ActionText("播放")=="播放"&&OnContinueRow(),"fresh next episode still offered on home");
        last.Pending=true;
        check(Detail().File!=last,"a pending next episode cannot be promoted to a playback target");
    }

    static void MissingEpisodes(Action<bool,string> check)
    {
        static Season Finished(params double[] numbers)=>new(){
            Finished=true,Total=3,Episodes=numbers.Select(n=>new Episode{Number=n,Files=[new()]}).ToList()};
        var filter=new Dictionary<string,string>{["本地视频"]="缺集"};
        void Compare(string name,Season s,int[] expected,int aired=0)
        {
            var matches=new ShelfQuery(false,"",_=>aired).Pass(s,filter);
            var detail=new EpisodeQuery([s],s,"正片",_=>aired);
            check(detail.Missing.SequenceEqual(expected)&&matches==(expected.Length>0),
                $"missing episodes {name}: expected [{string.Join(",",expected)}], detail [{string.Join(",",detail.Missing)}], shelf {matches}");
        }
        Compare("extra number",Finished(1,2,4),[3]);
        var fractional=Finished(1,1.5,3);
        Compare("fractional number",fractional,[2]);
        check(SeasonQuery.CountLocal(fractional)==3,"local count still includes playable fractional episodes");
        Compare("complete",Finished(1,2,3),[]);
        Compare("hole",Finished(1,3),[2]);
        Compare("unordered duplicates",Finished(3,1,3,0,-1),[2]);
        Compare("unordered complete",Finished(3,1,2,2,4),[]);
        var variants=Finished(1,3);
        variants.Episodes[0].Files.Add(new());
        variants.Episodes.Add(new(){Kind="OVA",Number=2,Files=[new()]});
        variants.Episodes.Add(new(){Kind="特典",Number=2,Files=[new()]});
        Compare("versions and extras",variants,[2]);
        var invalid=Finished(3,1,2,4,5);
        invalid.Episodes[0].Files[0].Problem="失联";
        invalid.Episodes[1].Files[0].Pending=true;
        invalid.Episodes[2].Files.Clear();
        Compare("missing pending and unlinked",invalid,[1,2,3]);
        invalid.Episodes[0].Files.Add(new());
        Compare("one confirmed version",invalid,[1,2]);

        var ongoing=Finished(1,3,4);
        ongoing.Finished=false;
        ongoing.Total=12;
        Compare("before airing",ongoing,[]);
        Compare("future episodes excluded",ongoing,[],1);
        Compare("aired gap",ongoing,[2],3);
        ongoing.Total=0;
        Compare("unknown duration and schedule",ongoing,[]);
        Compare("unknown total with aired gap",ongoing,[2],3);
        ongoing.Finished=true;
        Compare("finished without known total",ongoing,[]);
        Compare("finished with only aired evidence",ongoing,[2],3);
        Compare("finished total takes precedence",Finished(1,2,3),[],4);

        var shelf=new ShelfQuery(false,"",_=>0);
        var extras=new Season{Episodes=[new(){Kind="特典",Number=1,Files=[new()]}]};
        check(!shelf.Pass(extras,filter),"bonus episodes alone do not imply a regular run");
        extras.Finished=true;
        extras.Total=1;
        var bonusTab=new EpisodeQuery([extras],extras,"正片");
        check(shelf.Pass(extras,filter)&&bonusTab.Kind=="附加内容"&&bonusTab.Missing.Length==0,
            "extras cannot cover known regular episodes and never show their gaps on the bonus tab");
        var large=Finished(1);
        large.Total=5000;
        var boundary=new EpisodeQuery([large],large,"正片");
        check(shelf.Pass(large,filter)&&boundary.Missing is [2,..,5000]&&boundary.Missing.Length==4999,
            "regular gaps listed through the detail limit");
        foreach(var total in new[]{5001,int.MaxValue}){
            large.Total=total;
            check(shelf.Pass(large,filter)&&new EpisodeQuery([large],large,"正片").Missing.Length==0,
                "large expected range remains filterable without enumerating gaps "+total);
        }
    }
}
