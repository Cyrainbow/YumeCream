using System.Net;
using System.Net.Http;

namespace AnimeDesk;

public partial class Settings
{
    public string ProxyMode { get; set; } = "系统";
    public string ProxyEndpoint { get; set; } = "";
}

// A connection snapshot, not a shared HTTP client. Consumers retain their own
// consent, host allowlist, timeouts, response limits and retry policy.
internal sealed class ProxyOptions
{
    readonly bool useProxy;
    readonly Uri? address;
    ProxyOptions(bool useProxy,Uri? address=null)=>(this.useProxy,this.address)=(useProxy,address);

    static Uri? Parse(string value) =>
        Uri.TryCreate(value,UriKind.Absolute,out var u)
        && u.Scheme is "http" or "https" or "socks5"
        && !string.IsNullOrEmpty(u.Host) && u.Port>0
        && u.UserInfo=="" && u.Query=="" && u.Fragment=="" && u.AbsolutePath is "/" or "" ? u : null;

    internal static bool ValidProxy(string value)=>Parse(value)!=null;

    internal static ProxyOptions From(string mode,string endpoint)
    {
        return mode switch{
            "直连"=>new(false),
            "系统"=>new(true),
            "自定义"=>new(true,Parse(endpoint)??throw new InvalidOperationException("请先填写有效的代理地址。")),
            _=>throw new InvalidOperationException("请重新选择连接方式。")
        };
    }

    internal SocketsHttpHandler CreateHandler(TimeSpan connectTimeout)=>new(){
        UseCookies=false,AllowAutoRedirect=false,
        UseProxy=useProxy,Proxy=address==null?null:new WebProxy(address,false),
        ConnectTimeout=connectTimeout
    };
}
