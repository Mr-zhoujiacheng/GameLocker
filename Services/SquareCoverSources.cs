using System.Text.Json;

namespace GameLocker.Services;

internal static class SquareCoverSources
{
    internal sealed record Match(string Id, Uri? BoxArt, Uri? Logo);

    // 只接受完全同名的游戏。搜索结果中的 DLC、合集和同名前缀不应被选中。
    internal static Match? FindGame(JsonElement root, string title)
    {
        static string Key(string value) => string.Concat(value.Where(char.IsLetterOrDigit));
        var key = Key(title);
        if (key.Length == 0 || !root.TryGetProperty("Results", out var results)) return null;
        foreach (var group in results.EnumerateArray())
        {
            if (!group.TryGetProperty("Products", out var products)) continue;
            foreach (var item in products.EnumerateArray())
            {
                if (Text(item, "Type") != "Game" || !Key(Text(item, "Title")).Equals(key, StringComparison.OrdinalIgnoreCase))
                    continue;
                var id = Text(item, "ProductId");
                if (id.Length != 12 || !id.All(char.IsAsciiLetterOrDigit)) continue;
                var image = SquareImage(item, "Icon");
                return new(id, Text(item, "ImageType") == "BoxArt" ? image : null,
                    Text(item, "ImageType") == "Logo" ? image : null);
            }
        }
        return null;
    }

    // 有些搜索结果只带 300px 的 Logo，完整商品资料里另有 1:1 的正式封面。
    internal static Uri? FindBoxArt(JsonElement root, string id)
    {
        if (!root.TryGetProperty("Products", out var products)) return null;
        foreach (var product in products.EnumerateArray())
        {
            if (Text(product, "ProductId") != id || !product.TryGetProperty("LocalizedProperties", out var locales)) continue;
            foreach (var locale in locales.EnumerateArray())
            {
                if (!locale.TryGetProperty("Images", out var images)) continue;
                foreach (var image in images.EnumerateArray())
                    if (Text(image, "ImagePurpose") == "BoxArt" && SquareImage(image, "Uri") is { } uri) return uri;
            }
        }
        return null;
    }

    private static string Text(JsonElement item, string property) =>
        item.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";

    private static Uri? SquareImage(JsonElement image, string property)
    {
        if (!image.TryGetProperty("Width", out var w) || !w.TryGetInt32(out var width) || width < 256
            || !image.TryGetProperty("Height", out var h) || !h.TryGetInt32(out var height) || width != height) return null;
        var url = Text(image, property);
        if (url.StartsWith("//", StringComparison.Ordinal)) url = "https:" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.IsDefaultPort
            || uri.Host != "store-images.s-microsoft.com" || !uri.AbsolutePath.StartsWith("/image/", StringComparison.Ordinal)) return null;
        return new UriBuilder(uri) { Query = "w=600" }.Uri;
    }

    // 只取 Steam 快捷方式中的应用 ID 和图标哈希，绝不跟随快捷方式中的任意文件路径。
    internal static (string Id, string Hash)? SteamIcon(IEnumerable<string> lines)
    {
        const string prefix = "URL=steam://rungameid/";
        string? id = null, hash = null;
        foreach (var line in lines)
        {
            if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                id = line[prefix.Length..].Trim();
            if (line.StartsWith("IconFile=", StringComparison.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(line[9..].Trim().Trim('"'));
                if (name.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)) hash = name[..^4];
            }
        }
        return id is not null && uint.TryParse(id, out _) && hash is { Length: 40 } && hash.All(char.IsAsciiHexDigit)
            ? (id, hash) : null;
    }
}
