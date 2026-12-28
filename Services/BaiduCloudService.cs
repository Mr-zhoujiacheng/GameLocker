using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GameLocker.Services;

public sealed record BaiduAccount(string Bduss, string Stoken, string Ptoken, string User);
/// <summary>百度网盘文件条目；Href 为 fsId|sign|timestamp，下载时据此换取直链。</summary>
public sealed record BaiduEntry(string Href, string Name, DateTimeOffset Modified, long Size);

/// <summary>
/// 百度网盘网页版文件操作：列举 / 建目录 / 上传（预创建 + 分片 + 提交）/ 下载 / 删除。
/// 全部走网页接口（pan.baidu.com），凭据为扫码得到的 BDUSS/STOKEN/PTOKEN。
/// </summary>
public static class BaiduCloudService
{
    private const string Pan = "https://pan.baidu.com";
    private const string Common = "channel=chunlei&app_id=250528&web=1&clienttype=0";
    private const long SliceSize = 4L * 1024 * 1024;
    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0 Safari/537.36";

    private static readonly HttpClient Api = new(new HttpClientHandler { UseCookies = false, UseProxy = false })
    { Timeout = TimeSpan.FromMinutes(2) };
    private static readonly HttpClient Transfer = new(new HttpClientHandler { UseCookies = false, UseProxy = false })
    { Timeout = TimeSpan.FromHours(12) };

    private static readonly string AuthFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GameLocker", "baidu.auth");
    private static readonly JsonSerializerOptions AccountJsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly object AccountCacheLock = new();
    private static bool _accountLoaded;
    private static DateTime _cachedAuthWriteUtc;
    private static BaiduAccount? _cachedAccount;

    public static BaiduAccount? CurrentAccount()
    {
        var writeUtc = GetAuthFileWriteUtc();
        lock (AccountCacheLock)
        {
            if (_accountLoaded && writeUtc == _cachedAuthWriteUtc)
                return _cachedAccount;

            BaiduAccount? result = null;
            try
            {
                var secret = SecretProtector.Load("baidu");
                if (!string.IsNullOrWhiteSpace(secret))
                {
                    var account = JsonSerializer.Deserialize<BaiduAccount>(secret, AccountJsonOptions);
                    if (account is not null && !string.IsNullOrWhiteSpace(account.Bduss) &&
                        !string.IsNullOrWhiteSpace(account.Stoken))
                        result = account;
                }
            }
            catch { result = null; }

            _cachedAccount = result;
            _cachedAuthWriteUtc = writeUtc;
            _accountLoaded = true;
            return result;
        }
    }

    public static void SaveAccount(BaiduAccount account)
    {
        lock (AccountCacheLock)
        {
            SecretProtector.Save(JsonSerializer.Serialize(account), "baidu");
            _cachedAccount = !string.IsNullOrWhiteSpace(account.Bduss) &&
                !string.IsNullOrWhiteSpace(account.Stoken) ? account : null;
            _cachedAuthWriteUtc = GetAuthFileWriteUtc();
            _accountLoaded = true;
        }
    }

    public static void ClearAccount()
    {
        lock (AccountCacheLock)
        {
            SecretProtector.Clear("baidu");
            _cachedAccount = null;
            _cachedAuthWriteUtc = GetAuthFileWriteUtc();
            _accountLoaded = true;
        }
    }

    public static void InvalidateAccountCache()
    {
        lock (AccountCacheLock)
        {
            _accountLoaded = false;
            _cachedAccount = null;
        }
    }

    private static DateTime GetAuthFileWriteUtc()
    {
        try { return File.GetLastWriteTimeUtc(AuthFilePath); }
        catch { return DateTime.MinValue; }
    }

    public static async Task<string?> TestAsync(BaiduAccount account)
    {
        try
        {
            _ = await SessionInfoAsync(account);
            _ = await ReadDirAsync(account, "/");
            return null;
        }
        catch (Exception ex)
        {
            return ex is IOException ? "连接百度网盘失败：" + ex.Message : "连接百度网盘失败，请检查网络和登录凭据。";
        }
    }

    public static async Task EnsureFolderAsync(BaiduAccount account, string path)
    {
        var current = "/";
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part is "." or "..") throw new IOException("云端目录路径不能包含 . 或 ..。");
            var listing = await ReadDirAsync(account, current);
            var exists = listing.Folders.Any(f => f.Name.Equals(part, StringComparison.OrdinalIgnoreCase));
            var next = current.TrimEnd('/') + "/" + part;
            if (!exists)
            {
                var token = (await SessionInfoAsync(account)).Token;
                var created = await PostFormRawAsync(account, Pan + "/api/create?a=commit&" + Common + "&bdstoken=" + Uri.EscapeDataString(token),
                    new Dictionary<string, string>
                    {
                        ["path"] = next, ["isdir"] = "1", ["size"] = "0", ["block_list"] = "[]", ["rtype"] = "0"
                    }, "创建百度网盘目录");
                // errno=-8 表示目录已存在（并发创建或大小写同名），视为成功并继续校验
                if (First(created, "errno", "error_code") != "-8")
                    EnsureOk(created, "创建百度网盘目录");
                if (!(await ReadDirAsync(account, current)).Folders.Any(f => f.Name.Equals(part, StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("创建目录后未能确认目录存在。");
            }
            current = next;
        }
    }

    public static async Task<IReadOnlyList<BaiduEntry>> ListAsync(BaiduAccount account, string path) =>
        (await ReadDirAsync(account, Normalize(path))).Files;

    public static async Task UploadAsync(BaiduAccount account, string folder, string fileName, string localPath)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName.IndexOfAny(['/', '\\']) >= 0)
            throw new IOException("上传文件名无效。");
        var dir = Normalize(folder);
        var remote = dir.TrimEnd('/') + "/" + fileName;
        var token = (await SessionInfoAsync(account)).Token;

        await using var input = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var partCount = Math.Max(1L, (input.Length + SliceSize - 1) / SliceSize);
        var buffer = new byte[SliceSize];
        var blocks = new List<string>();
        for (var i = 0; i < partCount; i++)
        {
            var length = (int)Math.Min(SliceSize, input.Length - input.Position);
            await input.ReadExactlyAsync(buffer.AsMemory(0, length));
            // 百度网盘 precreate / superfile2 / create 均要求小写 32 位 MD5
            blocks.Add(Convert.ToHexString(MD5.HashData(buffer.AsSpan(0, length))).ToLowerInvariant());
        }
        var blockList = "[\"" + string.Join("\",\"", blocks) + "\"]";

        var pre = await PostFormAsync(account,
            Pan + "/api/precreate?" + Common + "&bdstoken=" + Uri.EscapeDataString(token),
            new Dictionary<string, string>
            {
                ["path"] = remote, ["size"] = Number(input.Length), ["isdir"] = "0",
                ["autoinit"] = "1", ["block_list"] = blockList, ["rtype"] = "3"
            }, "初始化百度网盘上传");
        var uploadId = First(pre, "uploadid");
        var rapid = First(pre, "return_type") == "2";

        if (!rapid)
        {
            var neededParts = ParseNeededPartIndices(pre, (int)partCount);
            var uploadHosts = await LocateUploadHostsAsync(account, remote, uploadId);
            var uploadedBlocks = blocks.ToArray();
            input.Position = 0;
            for (var part = 0; part < partCount; part++)
            {
                var length = (int)Math.Min(SliceSize, input.Length - input.Position);
                await input.ReadExactlyAsync(buffer.AsMemory(0, length));
                if (!neededParts.Contains(part)) continue;
                uploadedBlocks[part] = await UploadPartAsync(account, token, uploadHosts, remote, uploadId, buffer, length, part, blocks[part]);
            }

            var finalBlockList = "[\"" + string.Join("\",\"", uploadedBlocks) + "\"]";
            await PostFormAsync(account,
                Pan + "/api/create?a=commit&" + Common + "&bdstoken=" + Uri.EscapeDataString(token),
                new Dictionary<string, string>
                {
                    ["path"] = remote, ["size"] = Number(input.Length), ["isdir"] = "0",
                    ["block_list"] = finalBlockList, ["uploadid"] = uploadId, ["rtype"] = "3"
                }, "提交百度网盘上传");
        }

        var uploaded = await ListAsync(account, dir);
        if (!uploaded.Any(f => f.Name.Equals(fileName, StringComparison.OrdinalIgnoreCase) && f.Size == input.Length))
            throw new IOException("上传已提交，但云端列表尚未确认备份文件，请检查百度网盘后重试。");
    }

    private static HashSet<int> ParseNeededPartIndices(JsonElement precreatePayload, int partCount)
    {
        var set = new HashSet<int>();
        if (precreatePayload.TryGetProperty("block_list", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var idx) && idx >= 0 && idx < partCount)
                    set.Add(idx);
                else if (item.ValueKind == JsonValueKind.String && int.TryParse(item.GetString(), out var strIdx) && strIdx >= 0 && strIdx < partCount)
                    set.Add(strIdx);
            }
            return set;
        }
        for (var i = 0; i < partCount; i++) set.Add(i);
        return set;
    }

    private static async Task<IReadOnlyList<string>> LocateUploadHostsAsync(BaiduAccount account, string remote, string uploadId)
    {
        var hosts = new List<string>();
        void AddHost(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            var text = raw.Trim().TrimEnd('/');
            if (!text.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                && !text.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                text = "https://" + text;
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return;
            if (uri.Scheme != Uri.UriSchemeHttps) return;
            if (!uri.Host.EndsWith(".baidu.com", StringComparison.OrdinalIgnoreCase)
                && !uri.Host.EndsWith(".baidupcs.com", StringComparison.OrdinalIgnoreCase))
                return;
            var origin = uri.GetLeftPart(UriPartial.Authority);
            if (!hosts.Contains(origin, StringComparer.OrdinalIgnoreCase))
                hosts.Add(origin);
        }

        if (uploadId.Length > 0)
        {
            try
            {
                var url = "https://d.pcs.baidu.com/rest/2.0/pcs/file?method=locateupload&appid=250528&upload_version=2.0&uploadid=" +
                    Uri.EscapeDataString(uploadId) + "&path=" + Uri.EscapeDataString(remote);
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                Prepare(req, account);
                var payload = await SendJsonAsync(req, "获取百度网盘上传节点");
                if (payload.TryGetProperty("servers", out var servers) && servers.ValueKind == JsonValueKind.Array)
                {
                    foreach (var s in servers.EnumerateArray())
                        AddHost(First(s, "server"));
                }
                if (payload.TryGetProperty("server", out var serverArr) && serverArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var s in serverArr.EnumerateArray())
                        if (s.ValueKind == JsonValueKind.String) AddHost(s.GetString());
                }
                AddHost(First(payload, "host"));
            }
            catch (Exception ex)
            {
                DebugLog.Write($"[百度网盘] locateupload 获取节点失败，将使用默认上传节点：{ex.Message}");
            }
        }

        AddHost("https://c3.pcs.baidu.com");
        AddHost("https://d.pcs.baidu.com");
        return hosts;
    }

    private static async Task<string> UploadPartAsync(BaiduAccount account, string token, IReadOnlyList<string> uploadHosts,
        string remote, string uploadId, byte[] buffer, int length, int part, string expectedMd5)
    {
        if (uploadId.Length == 0) throw new IOException("百度预上传未返回上传任务编号。");
        IOException? lastError = null;
        foreach (var host in uploadHosts)
        {
            try
            {
                using var content = new MultipartFormDataContent();
                var file = new ByteArrayContent(buffer, 0, length);
                file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                // 使用纯 ASCII 且带双引号的标准字段名，避免中文文件名触发 RFC 2047 编码导致 PCS 拒收
                file.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
                {
                    Name = "\"file\"",
                    FileName = "\"blob\""
                };
                content.Add(file);

                var url = host + "/rest/2.0/pcs/superfile2?method=upload&type=tmpfile&app_id=250528&channel=chunlei&clienttype=0&web=1&bdstoken=" +
                    Uri.EscapeDataString(token) + "&path=" + Uri.EscapeDataString(remote) +
                    "&uploadid=" + Uri.EscapeDataString(uploadId) + "&partseq=" + Number(part);
                using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
                Prepare(request, account);
                var payload = await SendJsonAsync(request, "上传百度网盘分片", useTransferClient: true);
                EnsureOk(payload, "上传百度网盘分片");
                var actualMd5 = First(payload, "md5").ToLowerInvariant();
                if (!actualMd5.Equals(expectedMd5, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("百度网盘分片上传未返回匹配的校验值。");
                return actualMd5;
            }
            catch (IOException ex)
            {
                lastError = ex;
                DebugLog.Write($"[百度网盘] 分片 {part} 经由 {host} 上传失败：{ex.Message}");
            }
        }
        throw lastError ?? new IOException("上传百度网盘分片失败。");
    }

    public static async Task DownloadAsync(BaiduAccount account, string href, string localPath)
    {
        var parts = href.Split('|');
        if (parts[0].Length == 0 || !parts[0].All(char.IsAsciiDigit))
            throw new IOException("云端文件标识无效，请重新打开备份列表。");
        var token = (await SessionInfoAsync(account)).Token;
        using var signRequest = new HttpRequestMessage(HttpMethod.Get,
            Pan + "/api/gettemplatevariable?" + Common + "&fields=" +
            Uri.EscapeDataString("[\"sign1\",\"sign3\",\"timestamp\"]"));
        Prepare(signRequest, account);
        var signPayload = await SendJsonAsync(signRequest, "获取百度网盘下载签名");
        EnsureOk(signPayload, "获取百度网盘下载签名");
        var signData = signPayload.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object
            ? result : signPayload;
        var sign1 = First(signData, "sign1");
        var sign3 = First(signData, "sign3");
        var timestamp = First(signData, "timestamp");
        if (sign1.Length == 0 || sign3.Length == 0 || timestamp.Length == 0)
            throw new IOException("百度网盘未返回下载签名参数，请重新登录后重试。");
        var sign = DownloadSign(sign3, sign1);
        var url = Pan + "/api/download?sign=" + Uri.EscapeDataString(sign) +
            "&timestamp=" + Uri.EscapeDataString(timestamp) + "&type=dlink&fidlist=" +
            Uri.EscapeDataString("[" + parts[0] + "]") + "&bdstoken=" + Uri.EscapeDataString(token) + "&" + Common;
        using var apiRequest = new HttpRequestMessage(HttpMethod.Get, url);
        Prepare(apiRequest, account);
        var payload = await SendJsonAsync(apiRequest, "获取百度网盘下载地址");
        EnsureOk(payload, "获取百度网盘下载地址");
        var dlink = "";
        if (payload.TryGetProperty("dlink", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var item in list.EnumerateArray())
                if (First(item, "dlink").Length > 0) { dlink = First(item, "dlink"); break; }
        if (dlink.Length == 0) throw new IOException("百度网盘未返回下载地址，请重新登录或稍后重试。");

        if (!Uri.TryCreate(dlink, UriKind.Absolute, out var uri) || uri.Scheme != "https")
            throw new IOException("百度网盘返回的下载地址无效。");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Add("Cookie", CookieHeader(account));
        request.Headers.TryAddWithoutValidation("User-Agent", "pan.baidu.com");
        request.Headers.Referrer = new Uri(Pan + "/");
        using var timeout = new CancellationTokenSource(TimeSpan.FromHours(12));
        try
        {
            using var response = await Transfer.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            EnsureHttp(response, "下载百度网盘文件");
            await using var output = new FileStream(localPath, FileMode.Create, FileAccess.Write, FileShare.None,
                81920, FileOptions.Asynchronous);
            await response.Content.CopyToAsync(output, timeout.Token);
        }
        catch (HttpRequestException) { throw new IOException("下载百度网盘文件失败，请检查网络连接。"); }
        catch (OperationCanceledException) { throw new IOException("下载超时，请稍后重试。"); }
    }

    public static async Task DeleteAsync(BaiduAccount account, string folder, string href)
    {
        var parts = href.Split('|');
        if (parts.Length == 0 || parts[0].Length == 0) throw new IOException("云端文件标识无效。");
        var dir = Normalize(folder);
        var target = (await ReadDirAsync(account, dir)).Files.FirstOrDefault(f => f.Href.Split('|')[0] == parts[0]);
        if (target is null) return;
        var remote = dir.TrimEnd('/') + "/" + target.Name;
        var token = (await SessionInfoAsync(account)).Token;
        await PostFormAsync(account,
            Pan + "/api/filemanager?opera=delete&async=0&onnest=newcopy&" + Common + "&bdstoken=" + Uri.EscapeDataString(token),
            new Dictionary<string, string> { ["filelist"] = "[\"" + remote.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"]" },
            "删除百度网盘文件");
        for (var attempt = 0; attempt < 30; attempt++)
        {
            if (attempt > 0) await Task.Delay(TimeSpan.FromSeconds(1));
            if (!(await ReadDirAsync(account, dir)).Files.Any(f => f.Href.Split('|')[0] == parts[0])) return;
        }
        throw new IOException("删除请求已提交，但尚未确认文件已删除；请稍后检查网盘，不能视为删除成功。");
    }

    private sealed record Folder(string Name);
    private sealed record DirListing(List<Folder> Folders, List<BaiduEntry> Files);

    private static async Task<DirListing> ReadDirAsync(BaiduAccount account, string dir)
    {
        var token = (await SessionInfoAsync(account)).Token;
        var folders = new List<Folder>();
        var files = new List<BaiduEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var page = 1; page <= 100; page++)
        {
            var url = Pan + "/api/list?order=time&desc=1&showempty=0&web=1&page=" + page +
                "&num=100&dir=" + Uri.EscapeDataString(dir) + "&bdstoken=" + Uri.EscapeDataString(token) + "&" + Common;
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            Prepare(request, account);
            var payload = await SendJsonAsync(request, "列举百度网盘目录");
            EnsureOk(payload, "列举百度网盘目录");
            if (!payload.TryGetProperty("list", out var list) || list.ValueKind != JsonValueKind.Array) break;
            var count = 0;
            var added = 0;
            foreach (var item in list.EnumerateArray())
            {
                count++;
                var name = First(item, "server_filename", "filename");
                if (name.Length == 0) throw new IOException("百度网盘目录条目缺少名称。");
                var isDir = First(item, "isdir") == "1";
                var id = First(item, "fs_id");
                if (isDir)
                {
                    if (seen.Add("d:" + name)) { folders.Add(new Folder(name)); added++; }
                    continue;
                }
                if (id.Length == 0) throw new IOException("百度网盘文件条目缺少标识。");
                if (!seen.Add("f:" + id)) continue;
                _ = long.TryParse(First(item, "size"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var size);
                var modified = DateTimeOffset.MinValue;
                if (long.TryParse(First(item, "server_mtime"), out var seconds))
                {
                    try { modified = DateTimeOffset.FromUnixTimeSeconds(seconds); }
                    catch (ArgumentOutOfRangeException) { }
                }
                var sign = First(item, "sign");
                var stamp = First(item, "timestamp");
                files.Add(new BaiduEntry(id + "|" + sign + "|" + stamp, name, modified, Math.Max(0, size)));
                added++;
            }
            if (count < 100 || added == 0) break;
        }
        return new DirListing(folders, files);
    }

    private static async Task<(string Token, string User)> SessionInfoAsync(BaiduAccount account)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            Pan + "/api/gettemplatevariable?clienttype=0&app_id=250528&web=1&fields=" +
            Uri.EscapeDataString("[\"bdstoken\",\"username\"]"));
        Prepare(request, account);
        var payload = await SendJsonAsync(request, "获取百度网盘会话");
        EnsureOk(payload, "获取百度网盘会话");
        var data = payload.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object
            ? result : payload;
        var token = First(data, "bdstoken");
        if (token.Length == 0) throw new IOException("百度网盘未返回会话令牌，登录可能已失效。");
        return (token, First(data, "username"));
    }

    private static void Prepare(HttpRequestMessage request, BaiduAccount account)
    {
        if (string.IsNullOrWhiteSpace(account.Bduss) || string.IsNullOrWhiteSpace(account.Stoken))
            throw new IOException("百度网盘登录凭据不完整，请重新登录。");
        foreach (var value in new[] { account.Bduss, account.Stoken, account.Ptoken })
            if (value.Contains('\r') || value.Contains('\n')) throw new IOException("百度网盘登录凭据格式无效，请重新登录。");
        request.Headers.Add("Cookie", CookieHeader(account));
        request.Headers.UserAgent.ParseAdd(UserAgent);
        request.Headers.Referrer = new Uri(Pan + "/disk/home");
        if (request.Method == HttpMethod.Post)
            request.Headers.TryAddWithoutValidation("Origin", Pan);
        request.Headers.Accept.ParseAdd("application/json, text/plain, */*");
    }

    private static string CookieHeader(BaiduAccount account)
    {
        var value = "BDUSS=" + account.Bduss + "; STOKEN=" + account.Stoken;
        return account.Ptoken.Length == 0 ? value : value + "; PTOKEN=" + account.Ptoken;
    }

    private static async Task<JsonElement> PostFormAsync(BaiduAccount account, string url,
        Dictionary<string, string> form, string action)
    {
        var payload = await PostFormRawAsync(account, url, form, action);
        EnsureOk(payload, action);
        return payload;
    }

    private static async Task<JsonElement> PostFormRawAsync(BaiduAccount account, string url,
        Dictionary<string, string> form, string action)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        { Content = new FormUrlEncodedContent(form) };
        Prepare(request, account);
        return await SendJsonAsync(request, action);
    }

    private static async Task<JsonElement> SendJsonAsync(HttpRequestMessage request, string action, bool useTransferClient = false)
    {
        try
        {
            var client = useTransferClient ? Transfer : Api;
            using var timeout = useTransferClient ? new CancellationTokenSource(TimeSpan.FromMinutes(10)) : null;
            using var response = timeout is null
                ? await client.SendAsync(request)
                : await client.SendAsync(request, timeout.Token);
            var bytes = await response.Content.ReadAsByteArrayAsync();
            if (!response.IsSuccessStatusCode)
            {
                // PCS 分片上传失败常返回 HTTP 400/403 且响应体带有详细 JSON error_code / error_msg
                try
                {
                    using var errDoc = JsonDocument.Parse(bytes);
                    if (errDoc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        var errClone = errDoc.RootElement.Clone();
                        if (First(errClone, "errno", "error_code").Length > 0)
                            EnsureOk(errClone, action);
                    }
                }
                catch (JsonException) { }
                var preview = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 240));
                DebugLog.Write($"[百度网盘] {action} HTTP {(int)response.StatusCode}：{preview}");
                EnsureHttp(response, action);
            }
            using var document = JsonDocument.Parse(bytes);
            if (document.RootElement.ValueKind != JsonValueKind.Object) throw new IOException(action + "返回格式异常。");
            return document.RootElement.Clone();
        }
        catch (HttpRequestException ex)
        {
            DebugLog.Write($"[百度网盘] {action}网络异常：{ex.Message}");
            throw new IOException(action + "网络请求失败，请检查网络连接。");
        }
        catch (OperationCanceledException) { throw new IOException(action + "请求超时，请稍后重试。"); }
        catch (JsonException) { throw new IOException(action + "返回非 JSON 数据，登录可能已失效。"); }
    }

    private static void EnsureHttp(HttpResponseMessage response, string action)
    {
        if (response.IsSuccessStatusCode) return;
        var code = (int)response.StatusCode;
        throw new IOException(action + (code is 401 or 403
            ? "失败：登录已失效或无权限，请重新登录。"
            : $"失败：服务器返回 HTTP {code}。"));
    }

    private static void EnsureOk(JsonElement payload, string action)
    {
        var errno = First(payload, "errno", "error_code");
        if (errno.Length == 0 || errno == "0") return;
        var detail = First(payload, "errmsg", "error_msg", "show_msg");
        if (errno != "-9")
            DebugLog.Write($"[百度网盘] {action}失败：errno={errno}" + (detail.Length > 0 ? $" msg={detail}" : ""));
        throw new IOException(action + (errno switch
        {
            "-6" => "失败：登录已失效，请重新登录。",
            "-9" => "失败：云端目录或文件不存在（errno=-9）。",
            "-8" => "失败：云端文件或目录已存在（errno=-8）。",
            "-7" => "失败：文件名或目录名不合法（errno=-7）。",
            "-10" => "失败：百度网盘空间不足（errno=-10）。",
            "111" => "失败：百度网盘会话已过期（errno=111），请重新登录。",
            _ => $"失败：网盘拒绝了请求（errno={errno}" + (detail.Length > 0 ? $"，{detail}" : "") + "）。"
        }));
    }

    private static string Normalize(string path)
    {
        var text = (path ?? "").Replace('\\', '/').Trim();
        if (text.Length == 0) return "/";
        return "/" + string.Join("/", text.Split('/', StringSplitOptions.RemoveEmptyEntries));
    }

    private static string First(JsonElement item, params string[] names)
    {
        foreach (var name in names)
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(name, out var value)) continue;
            if (value.ValueKind is not (JsonValueKind.String or JsonValueKind.Number)) continue;
            var text = value.ToString();
            if (!string.IsNullOrWhiteSpace(text)) return text;
        }
        return "";
    }

    private static string DownloadSign(string key, string text)
    {
        var state = Enumerable.Range(0, 256).ToArray();
        var j = 0;
        for (var i = 0; i < 256; i++)
        {
            j = (j + state[i] + key[i % key.Length]) & 255;
            (state[i], state[j]) = (state[j], state[i]);
        }
        var output = new byte[text.Length];
        var x = 0;
        j = 0;
        for (var n = 0; n < text.Length; n++)
        {
            x = (x + 1) & 255;
            j = (j + state[x]) & 255;
            (state[x], state[j]) = (state[j], state[x]);
            output[n] = (byte)(text[n] ^ state[(state[x] + state[j]) & 255]);
        }
        return Convert.ToBase64String(output);
    }

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
}
