using AnimeDesk;
using System.Net;
using System.Net.Http;

internal static class RequestChecks
{
    sealed class Transport(Func<HttpResponseMessage>? respond=null) : HttpMessageHandler
    {
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Calls++;
            return Task.FromResult(respond?.Invoke()??throw new HttpRequestException());
        }
    }

    internal static async Task Run(string root,Action<bool,string> check)
    {
        var review=new Season{Name="review",Number=0};
        var library=new LibraryState{Seasons=[review]};
        library.Prefs.ImportMetadata=true;
        var transport=new Transport();
        var api=new BangumiClient(root,library.Prefs,()=>transport);
        int saves=0;
        var writer=new MetadataWriter(library,root,()=>saves++);
        using var jobs=new MetadataJobs(library,root,api,new(api,root),writer,()=>{},_=>{});
        var gate=new TaskCompletionSource();
        CancellationToken active=default;
        using var dialog=new MetadataRequest(jobs);
        var running=dialog.RunAsync(async ct=>{active=ct;await gate.Task;return "";});
        string late="";
        var other=new MetadataRequest(jobs);
        await other.RunAsync(_=>throw new Exception(),m=>late=m);
        other.Dispose();
        check(late.Contains("更新")&&!active.IsCancellationRequested&&dialog.Active,"busy second dialog cannot stop the current one");
        await jobs.OnImportedAsync([review]);
        dialog.Dispose();
        gate.SetResult();
        await running;
        check(active.IsCancellationRequested&&review.NeedsMatch&&saves==1&&transport.Calls==0,
            "closing one dialog preserves an unrelated opted-in import waiting behind it");
        await dialog.RunAsync(_=>{saves++;return Task.FromResult("");});
        check(saves==1&&!dialog.Active&&!jobs.Busy,"closed surface cannot issue a new request");

        using var page=new MetadataRequest(jobs);
        var delayed=new TaskCompletionSource();
        late="";
        var pending=page.RunAsync(async ct=>{await delayed.Task;return "stale";},m=>late=m);
        page.Cancel();
        delayed.SetResult();
        await pending;
        await page.RunAsync(_=>Task.FromResult("fresh"),m=>late+=m);
        check(late=="fresh"&&!jobs.Busy,"cancel suppresses old messages and allows reuse on the next query");

        review.NeedsMatch=false;
        var stop=new TaskCompletionSource();
        pending=page.RunAsync(async ct=>{await stop.Task;return "";});
        await jobs.OnImportedAsync([review]);
        jobs.Cancel();
        stop.SetResult();
        await pending;
        check(!review.NeedsMatch&&saves==1,"explicit global stop still discards queued imports");
        var done=new TaskCompletionSource();
        pending=page.RunAsync(async ct=>{await done.Task;return "";});
        bool claimed=false;
        jobs.StatusChanged+=()=>{if(jobs.Automatic&&page.Active)claimed=true;};
        await jobs.OnImportedAsync([review]);
        done.SetResult();
        await pending;
        check(!claimed&&review.NeedsMatch,"the next import never appears owned by a completed page");

        var after=new TaskCompletionSource();
        var replaced=jobs.RunAsync(async ct=>{await after.Task;throw new TimeoutException();});
        library.Prefs=new Settings();
        var before=saves;
        after.SetResult();
        await replaced;
        check(saves==before&&library.Prefs.ImportPauseUntil==default,"old request cannot write cooldown in a replacement profile");
        await ProbeChecks(root,check);
    }

    static async Task ProbeChecks(string root,Action<bool,string> check)
    {
        foreach(string mode in new[]{"timeout","proxy","limit"}){
            var library=new LibraryState();
            var transport=new Transport(()=>{
                if(mode=="timeout")throw new TaskCanceledException();
                if(mode=="proxy")throw new HttpRequestException();
                var response=new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                response.Headers.RetryAfter=new(TimeSpan.FromMinutes(50));
                return response;
            });
            var api=new BangumiClient(root,library.Prefs,()=>transport);
            var writer=new MetadataWriter(library,root,()=>{});
            using var jobs=new MetadataJobs(library,root,api,new(api,root),writer,()=>{},_=>{});
            library.Prefs.Offline=true;
            await jobs.TestConnectionAsync(false);
            check(transport.Calls==0,"offline probe sends nothing: "+mode);
            library.Prefs.Offline=false;
            library.Prefs.AutoDiscovery=true;
            await jobs.TestConnectionAsync(true);
            for(int i=0;i<5;i++)await jobs.UpdateAsync();
            if(mode=="limit")await jobs.TestConnectionAsync(false);
            check(transport.Calls==1&&jobs.CoolingDown&&(mode!="limit"||jobs.RetryAfterUtc>DateTimeOffset.UtcNow.AddMinutes(48)),
                "failed probe stops before pictures and suppresses background retries: "+mode);
        }
    }
}
