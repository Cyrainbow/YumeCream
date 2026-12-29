using System.IO;
using System.Net;
using AnimeDesk;

internal static class MetadataBoundaryChecks
{
    internal static async Task Run(string root,Action<bool,string> check)
    {
        SettingsAndCache(root,check);
        Writes(root,check);
        await InFlight(root,check);
    }

    static void SettingsAndCache(string root,Action<bool,string> check)
    {
        using var system=ProxyOptions.From("系统","").CreateHandler(TimeSpan.FromSeconds(5));
        using var direct=ProxyOptions.From("直连","").CreateHandler(TimeSpan.FromSeconds(10));
        using var custom=ProxyOptions.From("自定义","socks5://127.0.0.1:7890").CreateHandler(TimeSpan.FromSeconds(7));
        check(system.UseProxy&&system.Proxy==null&&!direct.UseProxy&&custom.UseProxy&&
            custom.Proxy is WebProxy{Address.Scheme:"socks5",Address.Port:7890}&&
            !custom.UseCookies&&!custom.AllowAutoRedirect&&direct.ConnectTimeout.TotalSeconds==10,
            "proxy routing shared, handler lifetimes and policies independent");
        check(new[]{"file:///tmp/test","https://host:7890/path","http://example.org:8080?query",
            "http:"+"//name:secret@localhost:8080","http://localhost:0","socks5://localhost:7890#x"}
            .All(uri=>!ProxyOptions.ValidProxy(uri)),"malformed proxy authority and non-endpoint data rejected");
        var path=Path.Combine("cache","bgm","art","FAF50C67FBFC18759D058EFBFAB5B316C08B47EF65025201C2D5083679B8C119.jpg");
        check(new BangumiSnapshot{Cover="http://lain.bgm.tv/pic/cover/example.jpg"}.CachedImage==path&&
            BangumiImageCache.PathFor("https://lain.bgm.tv/pic/cover/example.jpg")==path,
            "legacy artwork normalized to existing HTTPS cache key");
        check(new[]{"file:///tmp/picture.jpg","https://lain.bgm.tv.invalid/1","https://lain.bgm.tv:444/1",
            "https://user@lain.bgm.tv/1"}.All(url=>new BangumiSnapshot{Cover=url}.CachedImage==""),
            "cache resolution rejects unsupported authorities without filesystem or network access");

        var state=new LibraryState();
        int notifications=0,cancelled=0;
        bool fail=true;
        var vm=new NetworkSettingsViewModel(state,root,()=>{if(fail)throw new IOException();},()=>cancelled++,_=>{});
        vm.ConnectionChanged=()=>notifications++;
        check(!vm.ChooseMode("完全离线")&&state.Prefs.Offline&&notifications==1&&cancelled==1,
            "offline request takes effect even with failed preference save");
        check(!vm.ChooseMode("直连")&&state.Prefs.Offline&&notifications==1,
            "failed save cannot enable connectivity");
        fail=false;
        check(vm.ChooseMode("自定义")&&vm.ShowProxy&&vm.ApplyProxy("127.0.0.1:7890")&&
            vm.ProxyAddress=="http://127.0.0.1:7890"&&!vm.ApplyProxy("http://user@localhost:8080"),
            "network model normalizes a bare endpoint and rejects embedded login");
        int calls=cancelled,events=notifications;
        check(vm.ChooseMode("自定义")&&vm.ApplyProxy("http://127.0.0.1:7890")&&calls==cancelled&&events==notifications,
            "unchanged network settings retain the active client and request queue");
        fail=true;
        check(!vm.ApplyProxy("localhost:8888")&&vm.ProxyAddress=="http://127.0.0.1:7890"&&
            !vm.SetOption(MetadataOption.Discovery,true,false)&&!state.Prefs.AutoDiscovery,
            "failed settings write restores proxy and no implicit opt-in");
        state.Seasons=[new(){Name="first",NeedsMatch=true},new(){Name="second",NeedsMatch=true},
            new(){Name="disc",NeedsMatch=true,Episodes=[new(){Kind="附加"}]}];
        check(vm.PendingPage(1) is {Pending.Count:1,More:true}&&vm.Preview(false).Count==2,
            "preview and pending page share eligibility and paging");
    }

    static void Writes(string root,Action<bool,string> check)
    {
        var episode=new Episode{Number=1,Name="old",OnlineName="old"};
        var local=new Season{Name="local",Series="local",Locked=[nameof(Season.Name)],Summary="old summary",
            Episodes=[episode],NeedsMatch=true,Status="看完",Rating=8};
        var state=new LibraryState{Seasons=[local]};
        var original=local.Metadata;
        var writer=new MetadataWriter(state,root,()=>throw new IOException());
        var incoming=new BangumiSnapshot{Id=14,Name="remote",Summary="new summary",Chapters=[new(1,1,"new","","")]};
        void Failed(Action write)
        {
            try{write();throw new InvalidOperationException("write should have failed");}
            catch(IOException){}
        }
        Failed(()=>writer.Merge(local,incoming,true,true));
        check(local.Metadata==original&&local.Summary=="old summary"&&episode.Name=="old"&&episode.OnlineName=="old"&&
            local.NeedsMatch&&local.BangumiId==0&&local.Status=="看完"&&local.Rating==8,
            "failed metadata write preserves original instance, online fields, title and local data");
        Failed(()=>writer.AddWish(incoming));
        check(state.Seasons.Count==1&&!incoming.Incomplete,"failed wish creation leaves no ghost season or cache mutation");
        writer.SaveSeason=_=>{};
        writer.Merge(local,incoming,true,true);
        check(local.Name=="local"&&local.BangumiId==14&&!local.NeedsMatch&&episode.Name=="new",
            "successful retry applies chapters and respects manual lock");
        Failed(()=>writer.RestoreFields(local,local.Metadata,[nameof(Season.Name)]));
        check(local.Name=="local"&&local.Locked.Contains(nameof(Season.Name)),"failed field restore rolls back lock");
        local.Status="在看";
        state.Prefs.NotifyAiring=true;
        var monday=new DateTime(2026,1,5);
        var board=new BgmBoard(monday,[new(){Id=14,Weekday="星期一"}]);
        Failed(()=>writer.RecordNotices(board,monday));
        check(local.LastCalendarNotice=="","failed calendar commit leaves notification retryable");
        int saves=0;
        var retry=new MetadataWriter(state,root,()=>saves++);
        check(retry.RecordNotices(board,monday).Count==1&&retry.RecordNotices(board,monday).Count==0&&saves==1,
            "calendar retry notifies once only after persistence");
    }

    static async Task InFlight(string root,Action<bool,string> check)
    {
        var season=new Season{BangumiId=11,Name="old"};
        var next=new Season{BangumiId=12,Name="next"};
        var state=new LibraryState{Seasons=[season,next]};
        int writes=0,loads=0;
        var writer=new MetadataWriter(state,root,()=>writes++);
        Func<int,Task<BangumiSnapshot>> response=_=>throw new InvalidOperationException();
        var runner=new MetadataBatchRunner(state,new(state,root),writer,
            (_,_)=>throw new InvalidOperationException("should not search"),(id,_,_)=>{loads++;return response(id);},_=>{});

        var gate=new TaskCompletionSource<BangumiSnapshot>();
        response=_=>gate.Task;
        var active=runner.RunAsync([season,next],false,false,false,default);
        season.Series="changed while waiting";
        state.Seasons.Remove(next);
        gate.SetResult(new(){Id=11,Name="wrong target"});
        await active;
        check(loads==1&&writes==0&&season.Metadata.Id==0&&runner.Version==0,
            "stale association and removed next season ignored before lookup or commit");

        using var stop=new CancellationTokenSource();
        response=id=>{stop.Cancel();return Task.FromResult(new BangumiSnapshot{Id=id});};
        try{await runner.RunAsync([season],true,false,false,stop.Token);throw new Exception("missing cancellation");}
        catch(OperationCanceledException){check(writes==0,"transport ignoring cancellation still cannot publish a result");}
        state.Prefs.ImportMetadata=true;
        response=id=>{state.Prefs.ImportMetadata=false;return Task.FromResult(new BangumiSnapshot{Id=id});};
        try{await runner.RunAsync([season],false,true,true,default);throw new Exception("missing consent revocation");}
        catch(OperationCanceledException){check(writes==0,"withdrawn import consent invalidates a late response");}

        state.Seasons.Add(next);
        int backups=0;
        response=id=>Task.FromResult(new BangumiSnapshot{Id=id,Name="new"});
        runner.BackupBeforeChanges=(_,_)=>{backups++;state.Prefs=new Settings();return Task.CompletedTask;};
        try{await runner.RunAsync([season,next],false,false,false,default);throw new Exception("missing guard");}
        catch(OperationCanceledException){check(backups==1&&writes==0,"library reset during backup invalidates pending results");}
    }
}
