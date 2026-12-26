#if !EMBED_MISANS
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace AnimeDesk;

internal sealed partial class LocalMiSans
{
    internal const string Website="https://hyperos.mi.com/font/zh/download/";
    internal const string AgreementUrl="https://hyperos.mi.com/font-download/"+OfficialAgreement;
    internal const string ArchiveUrl="https://hyperos.mi.com/font-download/MiSans.zip";
    const int ArchiveBytes=227880072;

    // Offsets of the raw DEFLATE payloads in Xiaomi's 4.009 ZIP, in Faces order.
    // Validate each compressed range before decoding, then verify the original
    // TTFs exactly as for a local archive. Do not accept a changed upstream ZIP.
    static readonly (int Start,int Length,string Hash)[] Parts=[
        (64827007,5441042,"947246B1ADC64C6416D1FA3C689AC5FAD5B243D18DDDFC532002C4DDD1A823B2"),
        (70268374,5463230,"76DD35B530AFCBCD40F4A22EB27A5A2413B05EB3D4B9E334C4883932FF606B62"),
        (92086870,5459682,"C245386270B61B002844250A6050107A2FD6DB9A0188CEF5B47062E1834CB89A")
    ];

    internal static HttpClient Connect(Settings settings)
    {
        if(settings.Offline||settings.ProxyMode is not ("系统" or "自定义" or "直连")||
            settings.ProxyMode=="自定义"&&!BangumiClient.ValidProxy(settings.ProxyEndpoint))
            throw new InvalidOperationException();
        var handler=new SocketsHttpHandler{
            AllowAutoRedirect=false,UseCookies=false,MaxResponseDrainSize=0,
            ConnectTimeout=TimeSpan.FromSeconds(10),UseProxy=settings.ProxyMode!="直连"
        };
        if(settings.ProxyMode=="自定义")handler.Proxy=new WebProxy(new Uri(settings.ProxyEndpoint),false);
        return new HttpClient(handler){Timeout=TimeSpan.FromSeconds(20)};
    }

    internal async Task AcquireAsync(HttpClient? client,string? archive,string? license,
        IProgress<int>? progress,CancellationToken token)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromMinutes(3));
        var ct=limit.Token;
        ct.ThrowIfCancellationRequested();
        if(!SafeRoot(true)||Directory.Exists(folder))throw new IOException();
        if(client==null&&(archive==null||license==null))throw new InvalidOperationException();
        int done=0,total=(archive==null?Parts.Sum(x=>x.Length):0)+(license==null?AgreementBytes:0),last=-1;
        async Task Read(Stream source,Memory<byte> target)
        {
            using var idle=CancellationTokenSource.CreateLinkedTokenSource(ct);
            while(!target.IsEmpty){
                idle.CancelAfter(TimeSpan.FromSeconds(20));
                int n=await source.ReadAsync(target[..Math.Min(target.Length,65536)],idle.Token).ConfigureAwait(false);
                if(n==0)throw new EndOfStreamException();
                target=target[n..];
                done+=n;
                int percent=(int)(done*100L/total);
                if(percent>last){last=percent;progress?.Report(percent);}
            }
        }

        var agreement=new byte[AgreementBytes];
        if(license!=null){
            using var file=File.OpenRead(license);
            if(file.Length!=AgreementBytes)throw new InvalidDataException();
            await file.ReadExactlyAsync(agreement,ct).ConfigureAwait(false);
        }else{
            using var response=await client!.GetAsync(AgreementUrl,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if(response.StatusCode!=HttpStatusCode.OK||response.Content.Headers.ContentLength is long length&&length!=AgreementBytes)
                throw new InvalidDataException();
            using var body=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await Read(body,agreement).ConfigureAwait(false);
        }
        VerifyAgreement(agreement);
        if(archive!=null){Import(archive,agreement,ct);return;}

        var compressed=Parts.Select(p=>new byte[p.Length]).ToArray();
        for(int i=0;i<Parts.Length;i++){
            var part=Parts[i];
            using var request=new HttpRequestMessage(HttpMethod.Get,ArchiveUrl);
            request.Headers.Range=new RangeHeaderValue(part.Start,part.Start+part.Length-1);
            using var response=await client!.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var body=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var headers=response.Content.Headers;
            if(response.StatusCode==HttpStatusCode.PartialContent){
                var range=headers.ContentRange;
                if(range?.Unit!="bytes"||range.From!=part.Start||range.To!=part.Start+part.Length-1||
                    range.Length!=ArchiveBytes||headers.ContentLength is long length&&length!=part.Length)
                    throw new InvalidDataException();
                await Read(body,compressed[i]).ConfigureAwait(false);
            }else if(response.StatusCode==HttpStatusCode.OK&&i==0){
                // Some proxies ignore Range. Read only as far as the final
                // required entry, discarding gaps without caching other fonts.
                if(headers.ContentLength is long length&&length!=ArchiveBytes)throw new InvalidDataException();
                total=done+Parts[^1].Start+Parts[^1].Length;
                byte[] scratch=new byte[65536];
                int position=0;
                for(int j=0;j<Parts.Length;j++){
                    while(position<Parts[j].Start){
                        int count=Math.Min(scratch.Length,Parts[j].Start-position);
                        await Read(body,scratch.AsMemory(0,count)).ConfigureAwait(false);
                        position+=count;
                    }
                    await Read(body,compressed[j]).ConfigureAwait(false);
                    position+=compressed[j].Length;
                }
                break;
            }else throw new InvalidDataException();
        }
        Install(i=>{
            if(Convert.ToHexString(SHA256.HashData(compressed[i]))!=Parts[i].Hash)throw new InvalidDataException();
            return new DeflateStream(new MemoryStream(compressed[i],false),CompressionMode.Decompress);
        },agreement,ct);
    }
}
#endif
