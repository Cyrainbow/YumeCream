using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Windows.Threading;

namespace AnimeDesk;

static class VerifyRetry
{
    static void Check(bool ok,string name)
    {
        if(!ok)throw new InvalidOperationException(name);
        Console.WriteLine("PASS "+name);
    }
    [STAThread]
    static int Main(string[] args)
    {
        var dispatcher=Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        var tests=Verify(args);
        _=tests.ContinueWith(_=>dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal),TaskScheduler.Default);
        Dispatcher.Run();
        tests.GetAwaiter().GetResult();
        return 0;
    }

    static async Task Verify(string[] args)
    {
        var sandbox=Directory.CreateTempSubdirectory("YumeCream-FontRetry-");
        try{
            var font=new LocalMiSans(sandbox.FullName);
            var settings=new Settings();
            static bool Blocked(Settings config)
            {
                try{using var unused=LocalMiSans.Connect(config);return false;}
                catch(InvalidOperationException){return true;}
            }
            Check(Blocked(new(){Offline=true})&&Blocked(new(){ProxyMode="自定义",ProxyEndpoint="http://user@localhost:7890"})&&
                Blocked(new(){ProxyMode="unknown"}),"font connection rejects offline and invalid proxy before creating a client");
            using(var direct=LocalMiSans.Connect(new(){ProxyMode="直连"}))
                Check(direct.Timeout==TimeSpan.FromSeconds(20),"font timeout stays independent without a metadata client");
            var time=DateTimeOffset.FromUnixTimeSeconds(1800000000);
            bool online=true;
            using var network=new OfflineReplay();
            FontRetry Make()=>new(font,settings,connect:p=>new HttpClient(network,false),clock:()=>time,available:()=>online);
            using var first=Make();
            Check(await first.ResumeAsync()==FontAttempt.Skipped&&!first.Pending&&network.Calls==0&&
                !sandbox.EnumerateFileSystemInfos().Any(),"no consent, no files or requests");
            settings.Offline=true;
            Check(await first.AcquireAsync(null,null,null,default)==FontAttempt.Skipped&&network.Calls==0&&!first.Pending,
                "offline mode blocks manual download");
            settings.Offline=false;
            online=false;
            var parent=Directory.CreateDirectory(Path.Combine(sandbox.FullName,"YumeCream","LocalFonts"));
            string stale=Path.Combine(parent.FullName,"MiSans.retry.lock");
            File.WriteAllText(stale,"");
            Check(await first.AcquireAsync(null,null,null,default)==FontAttempt.Deferred&&first.Pending&&network.Calls==0,
                "consent while disconnected is remembered locally");
            Check(!File.Exists(stale),"stale download lock is reclaimed and released");
            first.Dispose();
            using var next=Make();
            Check(await next.ResumeAsync()==FontAttempt.Skipped&&network.Calls==0,"no probe while disconnected");
            online=true;
            settings.Offline=true;
            next.ConnectionChanged();
            Check(await next.ResumeAsync()==FontAttempt.Skipped&&network.Calls==0,"offline survives connectivity recovery");
            settings.Offline=false;
            var due=font.ReadRetry();
            settings.Private=true;
            next.ConnectionChanged();
            Check(await next.ResumeAsync()==FontAttempt.Skipped&&network.Calls==0&&font.ReadRetry()==due,
                "privacy pauses automatic download without changing consent");
            settings.Private=false;
            settings.ProxyMode="自定义";
            next.ConnectionChanged();
            Check(await next.ResumeAsync()==FontAttempt.Skipped&&network.Calls==0&&font.ReadRetry()==due,
                "unfinished custom proxy preserves pending retry");
            settings.ProxyMode="系统";
            next.ConnectionChanged();
            foreach(int minutes in new[]{30,120,720,720}){
                int before=network.Calls;
                Check(await next.ResumeAsync()==FontAttempt.Deferred&&network.Calls==before+1&&
                    font.ReadRetry()?.At==time.AddMinutes(minutes),"network failure delays "+minutes+" minutes");
                using var restart=Make();
                time=time.AddMinutes(minutes).AddSeconds(-1);
                Check(await restart.ResumeAsync()==FontAttempt.Skipped&&network.Calls==before+1,
                    "restart and mode changes cannot reset the deadline");
                time=time.AddSeconds(1);
            }
            network.Mode="wait";
            var task=next.ResumeAsync();
            await network.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(next.Busy&&await next.ResumeAsync()==FontAttempt.Skipped,"one transfer at a time");
            settings.Offline=true;next.ConnectionChanged();
            Check(await task==FontAttempt.Skipped&&next.Pending&&!next.Busy,"offline cancels an active request");
            settings.Offline=false;
            time=font.ReadRetry()!.Value.At;
            network.Waiting=new();
            task=next.ResumeAsync();
            await network.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
            settings.Private=true;next.ConnectionChanged();
            Check(await task==FontAttempt.Skipped&&next.Pending&&!next.Busy,"privacy cancels an active retry");
            settings.Private=false;next.ConnectionChanged();
            Check(next.Stop()&&!next.Pending&&await next.ResumeAsync()==FontAttempt.Skipped,
                "revocation stops background retries");
            settings.Private=true;
            network.Mode="damaged";
            try{await next.AcquireAsync(null,null,null,default);throw new Exception("Accepted modified license");}
            catch(InvalidDataException){}
            Check(!next.Pending&&!font.Selected,"manual download in privacy mode still validates the response");
            settings.Private=false;
            network.Mode="wait";
            network.Waiting=new();
            using var stop=new CancellationTokenSource();
            var manual=next.AcquireAsync(null,null,null,stop.Token);
            await network.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
            stop.Cancel();
            try{await manual;throw new Exception("Ignored cancellation");}catch(OperationCanceledException){}
            Check(!next.Pending,"manual cancellation does not grant consent");
            network.Mode="failure";
            await next.AcquireAsync(null,null,null,default);
            time=time.AddMinutes(30);
            network.Mode="damaged";
            Check(await next.ResumeAsync()==FontAttempt.Failed&&!next.Pending,"invalid data clears pending retry");
            if(args.Length==2){
                network.Mode="replay";network.Archive=args[0];network.License=args[1];
                online=false;
                await next.AcquireAsync(null,null,null,default);
                online=true;
                int start=network.Calls;
                Check(await next.ResumeAsync()==FontAttempt.Saved&&network.Calls==start+4&&
                    !next.Pending&&font.Selected&&font.Load()!=null,"recovered network verifies and installs the three original faces");
                font.RestoreSystem();
                Check(font.Load()==null&&!next.Pending,"restore does not reactivate download");
            }
            string removalRoot=Path.Combine(sandbox.FullName,"cleanup");
            var folder=Directory.CreateDirectory(Path.Combine(removalRoot,"YumeCream","LocalFonts","4.009"));
            string marker=Path.Combine(folder.FullName,"YumeCream.remove");
            string modified=Path.Combine(folder.FullName,"MiSans-Regular.ttf");
            File.WriteAllText(marker,"YumeCream local MiSans 4.009 v2");
            File.WriteAllText(modified,"modified");
            var cleanup=new LocalMiSans(removalRoot);
            Check(cleanup.Load()==null&&cleanup.PendingRemoval&&File.Exists(marker)&&File.ReadAllText(modified)=="modified",
                "modified face keeps removal pending across launches");
        }finally{
            if(sandbox.Name.StartsWith("YumeCream-FontRetry-",StringComparison.Ordinal)&&
                Path.GetFullPath(Path.GetTempPath())==Path.GetFullPath(sandbox.Parent!.FullName+Path.DirectorySeparatorChar))
                sandbox.Delete(true);
        }
    }

    // Every request goes to this in-process handler. Optional replay uses only
    // the unmodified local ZIP and license and never contacts a real server.
    sealed class OfflineReplay:HttpMessageHandler
    {
        internal string Mode="failure",Archive="",License="";
        internal int Calls;
        internal TaskCompletionSource Waiting=new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            if(Mode=="wait"){Waiting.TrySetResult();await Task.Delay(Timeout.Infinite,token);}
            if(Mode=="failure")throw new HttpRequestException("Disconnected");
            if(request.RequestUri==new Uri(LocalMiSans.AgreementUrl)){
                byte[] bytes=Mode=="damaged"?[1,2,3]:File.ReadAllBytes(License);
                return new(HttpStatusCode.OK){Content=new ByteArrayContent(bytes)};
            }
            if(request.RequestUri!=new Uri(LocalMiSans.ArchiveUrl))throw new Exception("Unknown destination");
            var range=request.Headers.Range!.Ranges.Single();
            long a=range.From!.Value,b=range.To!.Value;
            using var file=File.OpenRead(Archive);
            var data=new byte[b-a+1];
            file.Position=a;
            await file.ReadExactlyAsync(data,token);
            var content=new ByteArrayContent(data);
            content.Headers.ContentRange=new ContentRangeHeaderValue(a,b,file.Length);
            return new(HttpStatusCode.PartialContent){Content=content};
        }
    }
}
