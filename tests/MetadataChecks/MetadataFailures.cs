using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AnimeDesk;

static class MetadataFailures
{
    sealed class LocalResponse(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)=>reply(req,ct);
    }
    internal static async Task Run(string root,Action<bool,string> check)
    {
        string pic="https://lain.bgm.tv/pic/cover/test.jpg";
        var prefs=new Settings();
        int hits=0;
        var pixels=Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        string? agent=null;
        bool reject=false;
        using var client=new BangumiClient(root,prefs,()=>new LocalResponse((req,_)=>{
            agent=req.Headers.TryGetValues("User-Agent",out var values)?string.Join(" ",values):null;
            Interlocked.Increment(ref hits);
            var response=new HttpResponseMessage(reject?HttpStatusCode.TooManyRequests:HttpStatusCode.OK);
            if(req.RequestUri!.Host=="lain.bgm.tv")response.Content=new ByteArrayContent(pixels);
            else response.Content=new StringContent(req.RequestUri.AbsolutePath=="/v0/subjects/9"?
                """{"id":9,"name_cn":"海岸","type":2}""":"{}",Encoding.UTF8,"application/json");
            return Task.FromResult(response);
        }));
        var catalog=new BangumiCatalog(client,root);
        var art=Path.Combine(root,BangumiImageCache.PathFor(pic));
        Directory.CreateDirectory(Path.GetDirectoryName(art)!);
        File.WriteAllText(art,"damaged");
        await client.PictureAsync(pic,default);
        check(agent==$"Cyrainbow/YumeCream/{typeof(BangumiClient).Assembly.GetName().Version?.ToString(3)} (Windows) (https://github.com/Cyrainbow/YumeCream)",
            "Bangumi user agent identifies app, developer and version");
        check(hits==1 && File.ReadAllBytes(art).SequenceEqual(pixels),"replace corrupted picture only after validation");
        prefs.Offline=true;
        await client.PictureAsync(pic,default);
        check(hits==1,"cached picture read without network");
        prefs.Offline=false;
        var board=Path.Combine(root,"cache","bgm",BangumiImageCache.CacheKey("broken")+".json");
        foreach(var json in new[]{"{","""{"Items":[null]}""","""{"Items":[{"Id":1,"Name":"A","Date":null}]}"""}){
            File.WriteAllText(board,json);
            check(catalog.Cached("broken")==null,"ignore malformed cached board");
        }
        foreach(var text in new[]{@"D:\个人\视频.mkv","file:///D:/secret","../测试.srt","https://example.com"}){
            try{await catalog.SearchAsync(text,default);throw new Exception("local filename sent");}
            catch(ArgumentException){}
        }
        check(hits==1,"block private inputs before sending");
        var original=pixels;
        foreach(var (encoder,width) in new (BitmapEncoder,int)[]{(new BmpBitmapEncoder(),1),(new PngBitmapEncoder(),8193)}){
            using var output=new MemoryStream();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width,1,96,96,PixelFormats.Gray8,null,new byte[width],width)));
            encoder.Save(output);
            pixels=output.ToArray();
            try{await client.PictureAsync(pic,default,true);throw new Exception("unsafe image accepted");}
            catch(InvalidDataException){}
            check(File.ReadAllBytes(art).SequenceEqual(original),"reject image without replacing cache: "+encoder.GetType().Name);
        }
        pixels=original;
        var incoming=await catalog.LoadAsync(9,default);
        var season=new Season{BangumiId=9,Metadata=new(){Id=9,Original="原名",Votes=63,Summary="已保存",Chapters=[new(1,1,"归来","","")]}};
        BgmMerge.Apply(season,incoming,root,true);
        check(incoming.Incomplete && incoming.Chapters.Count==1 && incoming.Votes==63 && incoming.Original=="原名" &&
            incoming.Summary=="已保存","preserve previous snapshot when optional endpoints return invalid JSON shape");
        reject=true;
        var start=hits;
        for(int n=0;n<2;n++){
            try{await client.PictureAsync(pic,default,true);throw new Exception("rate limit ignored");}
            catch(HttpRequestException ex)when(ex.StatusCode==HttpStatusCode.TooManyRequests){}
        }
        check(hits==start+1 && File.ReadAllBytes(art).SequenceEqual(pixels),"rate limit cooldown and keep previous art");
        int active=0;
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var slow=new BangumiClient(root,prefs,()=>new LocalResponse(async (_,ct)=>{
            if(Interlocked.Increment(ref active)==1)started.SetResult();
            await Task.Delay(15000,ct);return new(HttpStatusCode.OK);
        }));
        var pending=Enumerable.Range(0,5).Select(i=>slow.ApiAsync("test/"+i,default)).ToArray();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        prefs.Offline=true;slow.Reset();
        try{await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(2));}
        catch(OperationCanceledException){}
        check(active==1 && pending.All(t=>t.IsCanceled),"offline transition cancels active and queued requests");
    }
}
