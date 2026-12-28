using AnimeDesk;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;

internal static class DiscoveryChecks
{
    sealed class Handler : HttpMessageHandler
    {
        internal int Hits;
        internal Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> Response=
            (_,_)=>throw new InvalidOperationException("unexpected discovery request");
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Interlocked.Increment(ref Hits);
            return Response(request,token);
        }
    }

    static HttpResponseMessage Rows(int id,string cover="")=>new(HttpStatusCode.OK){
        Content=new StringContent(JsonSerializer.Serialize(new{data=new[]{new{id,type=2,name="测试",images=new{small=cover}}}}))
    };

    internal static async Task Run(string root,Action<bool,string> check)
    {
        root=Path.Combine(root,"discovery");
        var library=new LibraryState{Seasons=[
            new(){BangumiId=1,Status="在看"},new(){BangumiId=2,Status="想看"},
            new(){BangumiId=3,Status="在看",FolderReviewSource=new("测试",1)}
        ]};
        var handler=new Handler();
        using var client=new BangumiClient(root,library.Prefs,()=>handler);
        var catalog=new BangumiCatalog(client,root);
        using var jobs=new MetadataJobs(library,root,client,catalog,new(library,root,()=>{}),()=>{},_=>{});
        DiscoverySession Open()=>new(jobs,catalog,()=>library.Prefs,()=>library.Seasons,_=>false);
        var cache=Directory.CreateDirectory(Path.Combine(root,"cache","bgm"));
        void Save(string key,int id,int count=1)
        {
            var items=Enumerable.Range(id,count).Select(n=>new BangumiSnapshot{
                Id=n,Name="测试"+n,Weekday=n==4?"星期二":"星期一"
            }).ToList();
            File.WriteAllBytes(Path.Combine(cache.FullName,BangumiImageCache.CacheKey(key)+".json"),
                JsonSerializer.SerializeToUtf8Bytes(new BgmBoard(DateTime.UtcNow,items)));
        }
        Save(MetadataJobs.CurrentKey,100);
        Save("排行榜-0",200,24);
        Save("高评分-0",300);
        Save("filter-2020-2-测试-0",400);
        Save("calendar",1,4);
        library.Prefs.Offline=true;
        using var page=Open();
        int First()=>page.Cards.First().Item.Id;
        page.Select("当季新番");
        check(First()==100&&!page.CanLoad,"offline discovery opens current cached quarter");
        page.Select("放送日历",weekday:0);
        check(page.Cards.Select(x=>x.Item.Id).SequenceEqual([1,2,3]),"calendar weekday from cached board");
        page.Select("放送日历",following:true);
        check(page.Cards.Count==1&&First()==1&&page.Cards[0].Status=="在看","calendar following excludes unconfirmed owners");
        page.Select("放送日历",weekday:1);
        check(page.Cards.Count==0&&!page.HasNext,"calendar does not page or leak other days");
        page.EditFilter(" 2020 "," 测试 ");
        page.Select("分类",period:2);
        await page.RefreshAsync();
        check(First()==400&&handler.Hits==0&&page.Message.Contains("离线"),"offline tag and season cache without requests");
        library.Prefs.Offline=false;
        page.EditFilter("1899","");
        await page.RefreshAsync();
        check(handler.Hits==0&&page.Message.Contains("年份"),"discovery rejects invalid year locally");
        page.EditFilter("",@"D:\示例.mkv");
        await page.RefreshAsync();
        page.EditSearch("示例.mkv");
        await page.SearchAsync();
        check(handler.Hits==0&&page.Message.Contains("路径"),"discovery rejects file and path inputs before dispatch");

        page.Select("排行榜");
        check(First()==200&&page.HasNext&&!page.HasPrevious,"cached rank starts on first page");
        var offsets=new List<string>();
        handler.Response=(req,_)=>{
            offsets.Add(req.RequestUri!.Query);
            return Task.FromResult(offsets.Count==2?Rows(500):new(HttpStatusCode.NotFound));
        };
        await page.RefreshAsync(1);
        check(First()==200&&page.HasNext&&!page.HasPrevious&&page.Message.Contains("已保存"),"failed next page retains board and cursor");
        await page.RefreshAsync(1);
        check(First()==500&&page.HasPrevious&&!page.HasNext,"retry advances once and short last page hides next");
        await page.RefreshAsync(-1);
        check(First()==500&&page.HasPrevious&&offsets.Count==3&&offsets[0].EndsWith("offset=24")&&offsets[1]==offsets[0]&&
            offsets[2].EndsWith("offset=0"),"failed previous page keeps second page and uses exact offsets");

        var began=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending=new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.Response=(_,ct)=>{
            ct.Register(()=>cancelled.TrySetResult());
            began.SetResult();
            return pending.Task;
        };
        page.Select("高评分");
        page.Select("排行榜");
        var work=page.RefreshAsync();
        await began.Task.WaitAsync(TimeSpan.FromSeconds(5));
        page.Select("高评分");
        page.Select("排行榜");
        pending.SetResult(Rows(600));
        await work;
        check(cancelled.Task.IsCompleted&&First()==200&&!page.HasPrevious&&!page.Active,"switch away and back rejects late rank response");

        var cover=new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var loading=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int painted=0;
        page.CoversChanged+=()=>painted++;
        handler.Response=(req,_)=>{
            if(req.RequestUri!.Host=="api.bgm.tv")return Task.FromResult(Rows(700,"https://lain.bgm.tv/pic/cover/discovery.jpg"));
            loading.SetResult();return cover.Task;
        };
        page.EditSearch("测试");
        var images=page.SearchAsync();
        await loading.Task.WaitAsync(TimeSpan.FromSeconds(5));
        check(First()==700&&page.Active,"new discovery board is usable while covers load");
        page.EditSearch("新测试");
        var before=page.Message;
        cover.SetResult(new(HttpStatusCode.OK){Content=new ByteArrayContent(Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="))});
        await images;
        check(painted==0&&page.Message==before&&page.Cards.Count==0&&!page.Active,"editing a keyword suppresses stale covers and messages");

        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool otherCancelled=false;
        var batch=jobs.RunAsync(async ct=>{await release.Task;otherCancelled=ct.IsCancellationRequested;return "";});
        page.Cancel();
        page.Dispose();
        using var reopened=Open();
        reopened.Select("高评分");
        await reopened.RefreshAsync();
        check(!reopened.Active&&!reopened.CanLoad&&reopened.Cards.Single().Item.Id==300,"reopened discovery cannot claim a busy job");
        reopened.Cancel();
        release.SetResult();
        await batch;
        check(!otherCancelled&&reopened.CanLoad,"leaving discovery cannot cancel another metadata operation");

        var tags=new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reading=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.Response=(_,_)=>{reading.SetResult();return tags.Task;};
        reopened.EditFilter("2020","测试");
        reopened.Select("分类",period:2);
        var refresh=reopened.RefreshAsync();
        await reading.Task.WaitAsync(TimeSpan.FromSeconds(5));
        reopened.EditFilter("2021","测试");
        tags.SetResult(Rows(800));
        await refresh;
        check(!reopened.Active&&reopened.Cards.Count==0,"editing an active classification invalidates its response");

        var selected=new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.Response=(_,_)=>{started.SetResult();return selected.Task;};
        reopened.Select("高评分");
        refresh=reopened.RefreshAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        library.Prefs=new Settings();
        selected.SetResult(Rows(900));
        await refresh;
        check(!reopened.CanLoad&&reopened.Cards.Single().Item.Id==300,"replaced profile rejects a pending score board");
    }
}
