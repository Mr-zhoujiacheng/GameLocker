namespace GameLocker.Services;

internal static class SteamNewsImages
{
    internal const string BaseUrl = "https://clan.fastly.steamstatic.com/images/";
    private const string AlternateUrl = "https://clan.akamai.steamstatic.com/images/";
    private const string LegacyPath = "/steamcommunity/public/images/clans/";

    // 旧新闻缓存和正文里的完整链接仍可能指向已失效的通用 CDN 路径。
    internal static Uri? Normalize(Uri? uri)
    {
        if (uri is null || !uri.IsDefaultPort || uri.UserInfo.Length != 0) return uri;
        var path = uri.PathAndQuery;
        if (uri.Host is "cdn.fastly.steamstatic.com" or "cdn.akamai.steamstatic.com" or "steamcdn-a.akamaihd.net"
            && path.StartsWith(LegacyPath, StringComparison.OrdinalIgnoreCase))
            return new Uri(BaseUrl + path[LegacyPath.Length..]);
        if (uri.Host is "clan.steamstatic.com" or "clan.cloudflare.steamstatic.com" or "clan.akamai.steamstatic.com"
            && path.StartsWith("/images/", StringComparison.OrdinalIgnoreCase))
            return new Uri(BaseUrl + path["/images/".Length..]);
        return uri;
    }

    internal static IEnumerable<Uri> Sources(Uri uri)
    {
        yield return uri;
        if (uri.AbsoluteUri.StartsWith(BaseUrl, StringComparison.OrdinalIgnoreCase))
            yield return new Uri(AlternateUrl + uri.AbsoluteUri[BaseUrl.Length..]);
    }
}
