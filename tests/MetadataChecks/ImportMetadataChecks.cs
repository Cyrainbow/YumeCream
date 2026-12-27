using AnimeDesk;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

internal static class ImportMetadataChecks
{
    sealed class Local(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)=>reply(req,ct);
    }

    static void Check(bool yes,string label)
    {
        if(!yes)throw new InvalidDataException("FAILED "+label);
        Console.WriteLine("PASS "+label);
    }

    public static void Run(Window window,string root)
    {
        var frame=new DispatcherFrame();
        var work=window.Dispatcher.InvokeAsync(async ()=>{
            try{await Exercise(window,root);}
            finally{frame.Continue=false;}
        }).Task.Unwrap();
        Dispatcher.PushFrame(frame);
        work.GetAwaiter().GetResult();
    }

    static async Task Exercise(Window window,string root)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var stop=timeout.Token;
        static Season New(string title)=>new(){Name=title,Series=title,Episodes=[new(){Number=1,Files=[new()]}]};
        var one=New("海岸来信");
        var two=New("天空来信");
        var state=new LibraryState{Seasons=[one,two]};
        var p=state.Prefs;
        int sends=0,changes=0;
        var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        HttpResponseMessage Empty()=>new(HttpStatusCode.OK){Content=new StringContent("""{"data":[]}""")};
        async Task<HttpResponseMessage> Search(HttpRequestMessage req,CancellationToken ct)
        {
            Interlocked.Increment(ref sends);
            await gate.Task.WaitAsync(ct);
            return Empty();
        }
        MetadataHub Hub(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> reply)=>
            new(window,state,root,()=>changes++,()=>{},_=>{},_=>{},()=>new Local(reply));
        async Task Idle(MetadataHub hub){
            while(hub.Busy)await Task.Delay(10,stop);
        }

        using(var hub=Hub(Search)){
            await hub.OnStartupAsync();
            await hub.OnImportedAsync([one]);
            p.Private=true;
            await hub.OnImportedAsync([one],true);
            p.Private=false;p.Offline=true;
            await hub.OnImportedAsync([one],true);
            Check(!hub.OfferImport && sends==0,"startup, passive scans, offline and privacy do not opt in or ask");
            p.Offline=false;
            await hub.OnImportedAsync([one],true);
            Check(hub.OfferImport && sends==0,"invitation waits for a choice");
            hub.SavePreferences=()=>throw new IOException();
            Check(!hub.ChooseImportMode(1) && p.ImportMetadata==null && sends==0,"failed consent save cannot start a request");
            hub.SavePreferences=null;
            Check(hub.ChooseImportMode(0) && !hub.OfferImport && p.ImportMetadata==false,"decline persists a manual choice");
            await hub.OnImportedAsync([two],true);
            Check(!hub.OfferImport && sends==0,"manual mode stays quiet after more imports");
            hub.ChooseImportMode(1);
            await hub.OnStartupAsync();
            Check(!p.AutoMetadata && p.ImportMetadata==true && sends==0,"import-only mode has no scheduled refresh");
            var first=hub.OnImportedAsync([one,one]);
            for(int n=0;n<24;n++)await hub.OnImportedAsync([one,two,two]);
            Check(hub.Busy && sends==1,"repeated additions during an active request share one queue");
            gate.SetResult();
            await first.WaitAsync(stop);
            await Idle(hub);
            await hub.OnImportedAsync([one,two]);
            Check(sends==2 && one.NeedsMatch && two.NeedsMatch && !hub.CoolingDown,
                "queued seasons drain once and ambiguous results never retry automatically");
        }
        one.NeedsMatch=two.NeedsMatch=false;
        sends=0;
        var snapshots=new List<string>();
        Action? retry=null;
        using(var hub=Hub((req,ct)=>{
            if(++sends==1)throw new HttpRequestException("test proxy unreachable");
            return Task.FromResult(Empty());
        })){
            hub.ImportRetry=(_,again)=>retry=again;
            hub.SavePreferences=()=>snapshots.Add(JsonSerializer.Serialize(state.Prefs));
            await hub.OnImportedAsync([one,two]);
            await hub.OnImportedAsync([one,two]);
            Check(sends==1 && !one.NeedsMatch && !two.NeedsMatch && retry!=null && hub.CoolingDown &&
                JsonSerializer.Deserialize<Settings>(snapshots.Single())!.ImportPauseUntil>DateTimeOffset.UtcNow.AddMinutes(29),
                "network failure pauses the whole batch, stored for 30 minutes");
            retry!();
            await Idle(hub);
            Check(sends==3 && !hub.CoolingDown && one.NeedsMatch && two.NeedsMatch,"explicit retry can clear ordinary backoff");
        }
        one.NeedsMatch=two.NeedsMatch=false;
        sends=0;
        Task<HttpResponseMessage> Limited(HttpRequestMessage request,CancellationToken token){
            sends++;
            var response=new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter=new RetryConditionHeaderValue(TimeSpan.FromHours(1));
            return Task.FromResult(response);
        }
        using(var hub=Hub(Limited)){
            await hub.OnImportedAsync([one,two]);
            Check(hub.CoolingDown && sends==1 && p.BangumiRetryUntil>DateTimeOffset.UtcNow.AddMinutes(58),
                "server deadline is stored even when longer than the automatic pause");
        }
        state.Prefs=JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(p))!;
        state.Prefs.ImportPauseUntil=default;
        using(var reopened=Hub(Limited)){
            await reopened.OnImportedAsync([two]);
            Check(reopened.CoolingDown && sends==1,"restart respects server deadline independently of the local cooldown");
        }
        state.Prefs=new Settings{AutoMetadata=true};
        sends=0;
        using(var legacy=Hub((req,ct)=>{sends++;return Task.FromResult(Empty());})){
            await legacy.OnImportedAsync([one],true);
            Check(!legacy.OfferImport && sends==1 && one.NeedsMatch,"legacy scheduled opt-in still applies to imports");
        }
    }
}
