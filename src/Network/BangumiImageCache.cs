using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace AnimeDesk;

// Keep the existing relative cache paths, including the HTTPS-normalized key.
// Computing a path has no file, transport, UI or consent side effects.
internal static class BangumiImageCache
{
    internal const string PictureHost = "lain.bgm.tv";
    // The legacy calendar may return http links. Only the official picture
    // host is accepted; never pass arbitrary remote URIs to WPF's image loader.
    internal static Uri PictureUri(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var u)
            || u.Host != PictureHost || u.Scheme is not ("https" or "http")
            || u.UserInfo.Length > 0 || !u.IsDefaultPort)
            throw new InvalidDataException("缺少可用封面。");
        return new UriBuilder(u) { Scheme = "https", Port = -1 }.Uri;
    }

    internal static string CacheKey(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    internal static string PathFor(string value) =>
        Path.Combine("cache", "bgm", "art", CacheKey(PictureUri(value).AbsoluteUri) + ".jpg");
}
