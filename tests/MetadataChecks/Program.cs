using System.IO;
using AnimeDesk;
using System.Net.Http;

static void Check(bool pass, string label)
{
    if (!pass) throw new InvalidDataException("FAILED "+label);
    Console.WriteLine("PASS "+label);
}

var root=Path.Combine(Path.GetTempPath(), "AnimeDesk-MetadataChecks-"+Guid.NewGuid().ToString("N"));
var p = new Settings();
using var api=new BangumiClient(root,p);
var catalog = new BangumiCatalog(api,root);
Check(!p.AutoMetadata && !p.AutoCalendar && !p.AutoDiscovery && !p.NotifyLocal && !p.NotifyAiring &&
      !p.NotifyFinale && p.ProxyMode=="系统","network actions and notifications disabled by default");
Check(ProxyOptions.ValidProxy("socks5://127.0.0.1:7890") && ProxyOptions.ValidProxy("http://127.0.0.1:7890") &&
      !ProxyOptions.ValidProxy("http:"+"//private:token@example.com:80"),"supported explicit proxies; no embedded credentials");
p.Offline=true;
try{await catalog.SearchAsync("葬送的芙莉莲",default);throw new Exception("offline request succeeded");}
catch(OperationCanceledException){Check(true,"offline blocked");}
var s=new Season {Series="葬送的芙莉莲",Status="看完",Manual=true,Rating=10,Name="手写",Summary="自定义简介",Cover="images/custom.jpg",
    Tags=["个人"],Locked=[nameof(Season.Name),nameof(Season.Summary)],Episodes=[new Episode {Number=1}]};
Check(BgmMerge.Query(new Season{Series=@"C:\private\media.mkv"})=="","no full path queries");
var a=new BangumiSnapshot{Id=123,Name=s.Series};
var wish=BgmMerge.Wish(new() {Name=s.Series+" 第二季"});
Check(wish.Series==s.Series && wish.Number==2 && wish.Status=="想看","explicit season suffix in discovery");
Check(BgmMerge.Exact(new Season{Series=s.Series,Episodes=[new(){Kind="剧场版"}]},[a])==0,"no automatic series match for a movie");
Check(BgmMerge.Exact(s,[a,new(){Id=456,Name=s.Series}])==0 && BgmMerge.Exact(s,[a])==123,"exact only; reject same-name ties");
Check(BgmMerge.Exact(s,[new(){Id=7,Name=s.Series+" 第二季",Aliases=[s.Series]}])==0,"reject conflicting season despite base alias");
s.Episodes.Add(new(){Number=999,Files=[new(){Pending=true}]});
Check(BgmMerge.Exact(s,[new(){Id=7,Name=s.Series,Total=12}])==7,"unassigned files not used for episode bound");
s.Episodes.RemoveAt(1);
MetadataBatchPlannerChecks.Run(root,Check);
await SequelMatchChecks.Run(root,Check);
await MetadataBoundaryChecks.Run(root,Check);
await RequestChecks.Run(root,Check);
await DetailChecks.Run(root,Check);
await ManualMatchChecks.Run(root,Check);
await DiscoveryChecks.Run(root,Check);
await MetadataFailures.Run(root,Check);
await BangumiThrottleChecks.Run(root,Check);
MetadataExtras.Run(root,Check);
SeasonLinkChecks.Run(root,Check);
BgmMerge.Apply(s,a,root,true);
Check(s.Name=="手写" && s.Summary=="自定义简介" && s.Cover=="images/custom.jpg" && s.Rating==10 && s.Status=="看完","manual metadata intact");
void UiChecks()
{
    Exception? failed=null;
    var th=new Thread(()=>{
        try { MetadataUi.Test(root,s); }
        catch(Exception ex){failed=ex;}
    });
    th.SetApartmentState(ApartmentState.STA);
    th.Start();th.Join();
    if(failed!=null)throw failed;
    Check(true,"WPF discovery, filters, network settings and tabs");
}
if(!args.Contains("--live"))UiChecks();
if(!args.Contains("--live"))return;
p.Offline=false;
p.ProxyMode="自定义";
p.ProxyEndpoint="http://127.0.0.1:1";
api.Reset();
var bad=await api.ProbeAsync(false,default);
Check(bad.Contains("暂不可用"),"unavailable proxy not bypassed");
p.ProxyMode="系统";
api.Reset();api.ClearNetworkFailure();
if(args.Contains("--custom"))
{
    var endpoint=HttpClient.DefaultProxy.GetProxy(new Uri("https://api.bgm.tv/"));
    if(endpoint is { IsLoopback:true, UserInfo:"" } && ProxyOptions.ValidProxy(endpoint.AbsoluteUri))
    {
        p.ProxyEndpoint=endpoint.AbsoluteUri;
        p.ProxyMode="自定义";api.Reset();
        Check((await api.ProbeAsync(false,default)).Contains("资料可用") && (await api.ProbeAsync(true,default)).Contains("图片可用"),"explicit existing loopback proxy");
        p.ProxyMode="系统";api.Reset();
    }
    else Console.WriteLine("SKIP no eligible system loopback proxy");
}
foreach(bool img in new[]{false,true})
{
    var result=await api.ProbeAsync(img,default);
    Check(result.Contains("可用")&&!result.Contains("暂不可用"),"test public endpoint "+result);
}
var matches=await catalog.SearchAsync(s.Series,default);
Console.WriteLine("Candidates "+matches.Count);
Check(BgmMerge.Exact(s,matches)==400602, "season 1 public search");
s.Number=2;
Check(BgmMerge.Exact(s,matches)==515759, "season 2 public search");
s.Number=1;
var snap=await catalog.LoadAsync(400602,default);
BgmMerge.Apply(s,snap,root,true);
Console.WriteLine($"Loaded id={snap.Id} eps={snap.Total} chapters={snap.Chapters.Count} cast={snap.Cast.Count} links={snap.Related.Count}");
Check(snap.Total==28 && snap.Chapters.Count>=28 && snap.Cast.Count>0 && snap.Related.Count>0 && !snap.Incomplete && File.Exists(Path.Combine(root,snap.CachedImage)),"real metadata + image cache");
Check(s.Episodes[0].Name!="" && s.Name=="手写" && s.Summary=="自定义简介" && s.Cover=="images/custom.jpg" && s.Status=="看完","episode title and locked fields");
var board=await catalog.BoardAsync("calendar",default);
var rank=await catalog.BoardAsync("rank",default,"rank");
var season=await catalog.BoardAsync("season",default,"heat",2023,4);
Check(board.Items.Count>0 && rank.Items[0].Rank>0 && season.Items.All(i=>i.Year==2023) && season.Items.Count>0,"calendar, ranking, quarterly discovery");
p.ProxyMode="自定义";p.ProxyEndpoint="http://127.0.0.1:1";api.Reset();
try {await catalog.BoardAsync("calendar",default);throw new InvalidDataException("unexpected connection");}
catch(HttpRequestException){Check(catalog.Cached("calendar")?.UpdatedUtc==board.UpdatedUtc,"failed refresh retained last calendar");}
p.ProxyMode="系统";api.Reset();api.ClearNetworkFailure();
using(var cancel=new CancellationTokenSource())
{
    var task=catalog.LoadAsync(400602,cancel.Token);
    cancel.Cancel();
    try {await task;throw new InvalidDataException("failed to cancel");}
    catch(OperationCanceledException){Check(true,"cancel in progress");}
}
Check((await api.ProbeAsync(false,default)).Contains("资料可用"),"retry after cancellation");
p.Offline=true;
api.Reset();
Check(new BangumiCatalog(api,root).Cached("calendar")?.Items.Count==board.Items.Count && await api.PictureAsync(snap.Cover,default)==snap.CachedImage,"offline replay after reopen");
UiChecks();
if(args.Contains("--direct")){
    p.Offline=false;p.ProxyMode="直连";api.Reset();
    Console.WriteLine("Explicit direct test   "+string.Join("  /  ",await Task.WhenAll(api.ProbeAsync(false,default),api.ProbeAsync(true,default))));
}
