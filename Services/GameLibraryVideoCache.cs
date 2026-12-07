using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace GameLocker.Services;

/// <summary>
/// 游戏预告视频本地磁盘缓存服务：
/// - 支持直链 MP4/WebM 与 Steam HLS (.m3u8 + 分片) 完整落盘缓存；
/// - 首次预览时边播边在后台静默缓存，后续再次选中或重启软件后直接毫秒级本地播放，不再重复向 Steam CDN 拉流；
/// - 内置只读 127.0.0.1 回环静态服务，专供本地已缓存 HLS (.m3u8) 音画同步播放，无需管理员权限；
/// - 单视频上限 30 MB，总缓存目录上限 400 MB（超限时按最近访问时间自动淘汰旧缓存）。
/// </summary>
internal static partial class GameLibraryVideoCache
{
    private const long MaxSingleVideoBytes = 30 * 1024 * 1024;
    private const long MaxTotalCacheBytes = 400L * 1024 * 1024;
    private const int MaxHlsSegmentsPerTrack = 28;

    private static string VideosRoot => Path.Combine(GameLibraryMediaCache.CacheRoot, "videos");

    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 4
    })
    {
        Timeout = TimeSpan.FromSeconds(18)
    };

    private static readonly ConcurrentDictionary<Guid, byte> InFlightDownloads = new();
    private static readonly SemaphoreSlim DownloadGate = new(1, 1);

    private static readonly object ServerLock = new();
    private static TcpListener? _loopbackServer;
    private static int _loopbackPort;

    static GameLibraryVideoCache()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("GameLocker/1.0 (+https://github.com/Mr-zhoujiacheng/GameLocker)");
    }

    /// <summary>尝试获取已缓存到本地的视频播放地址（MP4 返回 file://，HLS 返回本地 127.0.0.1 静态地址）；未缓存返回 null。</summary>
    internal static (Uri PlaybackUri, bool IsHls)? TryGetLocalPlayback(Guid gameId)
    {
        try
        {
            var gameDir = GetGameCacheDir(gameId);
            if (!Directory.Exists(gameDir)) return null;

            var mp4 = Path.Combine(gameDir, "trailer.mp4");
            if (File.Exists(mp4) && new FileInfo(mp4).Length > 16 * 1024)
            {
                TouchDir(gameDir);
                return (new Uri(mp4), false);
            }

            var webm = Path.Combine(gameDir, "trailer.webm");
            if (File.Exists(webm) && new FileInfo(webm).Length > 16 * 1024)
            {
                TouchDir(gameDir);
                return (new Uri(webm), false);
            }

            var readyMarker = Path.Combine(gameDir, "hls", ".ready");
            var master = Path.Combine(gameDir, "hls", "master.m3u8");
            if (File.Exists(readyMarker) && File.Exists(master))
            {
                var port = EnsureLoopbackServerStarted();
                if (port > 0)
                {
                    TouchDir(gameDir);
                    var idKey = gameId.ToString("N");
                    return (new Uri($"http://127.0.0.1:{port}/{idKey}/hls/master.m3u8"), true);
                }
            }
        }
        catch { }
        return null;
    }

    /// <summary>清除指定游戏的本地视频缓存（如强制刷新或缓存损坏时调用）。</summary>
    internal static void Invalidate(Guid gameId)
    {
        try
        {
            var dir = GetGameCacheDir(gameId);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch { }
    }

    /// <summary>后台静默将远程预告视频缓存到本地磁盘（不阻塞当前播放，已缓存或正在缓存则直接跳过）。</summary>
    internal static void EnqueueBackgroundCache(Guid gameId, string remoteUrl)
    {
        if (string.IsNullOrWhiteSpace(remoteUrl)) return;
        if (!Uri.TryCreate(remoteUrl, UriKind.Absolute, out var uri) || uri.IsFile) return;
        if (TryGetLocalPlayback(gameId) is not null) return;
        if (!InFlightDownloads.TryAdd(gameId, 0)) return;

        _ = Task.Run(async () =>
        {
            try
            {
                await DownloadGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (TryGetLocalPlayback(gameId) is not null) return;
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(75));
                    var ok = remoteUrl.Contains(".m3u8", StringComparison.OrdinalIgnoreCase)
                        ? await CacheHlsAsync(gameId, uri, cts.Token).ConfigureAwait(false)
                        : await CacheDirectFileAsync(gameId, uri, cts.Token).ConfigureAwait(false);
                    if (ok) PruneLruIfNeeded();
                }
                finally
                {
                    DownloadGate.Release();
                }
            }
            catch (Exception ex)
            {
                DebugLog.Write($"[视频缓存] 缓存预告片失败：{ex.GetType().Name}");
            }
            finally
            {
                InFlightDownloads.TryRemove(gameId, out _);
            }
        });
    }

    private static string GetGameCacheDir(Guid gameId) => Path.Combine(VideosRoot, gameId.ToString("N"));

    private static void TouchDir(string dir)
    {
        try { Directory.SetLastWriteTimeUtc(dir, DateTime.UtcNow); } catch { }
    }

    // ---- 直链 MP4 / WebM 落盘 ----

    private static async Task<bool> CacheDirectFileAsync(Guid gameId, Uri uri, CancellationToken token)
    {
        if (uri.AbsolutePath.Contains(".mpd", StringComparison.OrdinalIgnoreCase))
            return false;

        var ext = uri.AbsolutePath.EndsWith(".webm", StringComparison.OrdinalIgnoreCase) ? ".webm" : ".mp4";
        var dir = GetGameCacheDir(gameId);
        Directory.CreateDirectory(dir);
        var finalPath = Path.Combine(dir, "trailer" + ext);
        var tmpPath = finalPath + ".tmp";

        try
        {
            using var resp = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return false;
            if (resp.Content.Headers.ContentLength is > MaxSingleVideoBytes) return false;

            await using var src = await resp.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using (var dst = File.Create(tmpPath))
            {
                var buffer = new byte[32 * 1024];
                long total = 0;
                while (true)
                {
                    var read = await src.ReadAsync(buffer, token).ConfigureAwait(false);
                    if (read == 0) break;
                    total += read;
                    if (total > MaxSingleVideoBytes) return false;
                    await dst.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                }
                if (total < 16 * 1024) return false;
            }

            File.Move(tmpPath, finalPath, overwrite: true);
            TouchDir(dir);
            DebugLog.Write($"[视频缓存] 已落盘直链视频 {gameId:N} ({new FileInfo(finalPath).Length / 1024} KB)");
            return true;
        }
        catch
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            return false;
        }
    }

    // ---- Steam HLS (.m3u8) 落盘（精选适中码率视频轨 + 音频轨，重写为相对本地路径） ----

    private static async Task<bool> CacheHlsAsync(Guid gameId, Uri masterUri, CancellationToken token)
    {
        var gameDir = GetGameCacheDir(gameId);
        var stagingDir = Path.Combine(gameDir, "hls.staging");
        var finalDir = Path.Combine(gameDir, "hls");
        try
        {
            if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, recursive: true);
            Directory.CreateDirectory(stagingDir);

            var masterText = await Http.GetStringAsync(masterUri, token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(masterText) || !masterText.Contains("#EXTM3U", StringComparison.Ordinal))
                return false;

            long budgetUsed = 0;

            // 判断是主清单（含 #EXT-X-STREAM-INF）还是单级媒体清单
            if (!masterText.Contains("#EXT-X-STREAM-INF", StringComparison.OrdinalIgnoreCase))
            {
                var okSingle = await DownloadMediaPlaylistAsync(masterUri, masterText, stagingDir, "v", "master.m3u8", () => budgetUsed, add => budgetUsed += add, token).ConfigureAwait(false);
                if (!okSingle) return false;
            }
            else
            {
                var lines = masterText.Replace("\r\n", "\n").Split('\n');
                var variants = new List<(int Bandwidth, string InfLine, Uri PlaylistUri, string? AudioGroup)>();
                var audioTracks = new Dictionary<string, (string MediaLine, Uri PlaylistUri)>(StringComparer.OrdinalIgnoreCase);

                foreach (var raw in lines)
                {
                    var t = raw.Trim();
                    if (!t.StartsWith("#EXT-X-MEDIA:", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!t.Contains("TYPE=AUDIO", StringComparison.OrdinalIgnoreCase)) continue;
                    var group = ExtractAttr(t, "GROUP-ID");
                    var uriAttr = ExtractAttr(t, "URI");
                    if (string.IsNullOrEmpty(group) || string.IsNullOrEmpty(uriAttr)) continue;
                    if (!audioTracks.ContainsKey(group) || t.Contains("DEFAULT=YES", StringComparison.OrdinalIgnoreCase))
                    {
                        if (Uri.TryCreate(masterUri, uriAttr, out var audioUri))
                            audioTracks[group] = (t, audioUri);
                    }
                }

                for (var i = 0; i < lines.Length; i++)
                {
                    var t = lines[i].Trim();
                    if (!t.StartsWith("#EXT-X-STREAM-INF:", StringComparison.OrdinalIgnoreCase)) continue;
                    var uriLine = "";
                    for (var j = i + 1; j < lines.Length; j++)
                    {
                        var cand = lines[j].Trim();
                        if (cand.Length == 0 || cand.StartsWith('#')) continue;
                        uriLine = cand;
                        break;
                    }
                    if (uriLine.Length == 0 || !Uri.TryCreate(masterUri, uriLine, out var mediaUri)) continue;
                    var bwStr = ExtractAttr(t, "BANDWIDTH");
                    var bw = int.TryParse(bwStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 1_000_000;
                    var audioGroup = ExtractAttr(t, "AUDIO");
                    variants.Add((bw, t, mediaUri, audioGroup));
                }

                if (variants.Count == 0) return false;

                // 优先选择 700kbps~2.6Mbps 清晰且体积适中的档位（480p/720p），否则取最小可用档位
                var chosen = variants
                    .OrderBy(v => v.Bandwidth is >= 700_000 and <= 2_600_000 ? 0 : 1)
                    .ThenBy(v => Math.Abs(v.Bandwidth - 1_400_000))
                    .First();

                var videoText = await Http.GetStringAsync(chosen.PlaylistUri, token).ConfigureAwait(false);
                var videoOk = await DownloadMediaPlaylistAsync(chosen.PlaylistUri, videoText, stagingDir, "v", "video.m3u8", () => budgetUsed, add => budgetUsed += add, token).ConfigureAwait(false);
                if (!videoOk) return false;

                var masterSb = new StringBuilder();
                masterSb.AppendLine("#EXTM3U");
                masterSb.AppendLine("#EXT-X-VERSION:7");

                var hasAudio = false;
                if (!string.IsNullOrEmpty(chosen.AudioGroup) && audioTracks.TryGetValue(chosen.AudioGroup, out var audioTrack))
                {
                    try
                    {
                        var audioText = await Http.GetStringAsync(audioTrack.PlaylistUri, token).ConfigureAwait(false);
                        if (await DownloadMediaPlaylistAsync(audioTrack.PlaylistUri, audioText, stagingDir, "a", "audio.m3u8", () => budgetUsed, add => budgetUsed += add, token).ConfigureAwait(false))
                        {
                            var rewrittenAudio = ReplaceAttrUri(audioTrack.MediaLine, "audio.m3u8");
                            masterSb.AppendLine(rewrittenAudio);
                            hasAudio = true;
                        }
                    }
                    catch { /* 音频轨失败仍保留视频画面缓存 */ }
                }

                var infLine = chosen.InfLine;
                if (!hasAudio && !string.IsNullOrEmpty(chosen.AudioGroup))
                    infLine = AudioAttrRegex().Replace(infLine, "");
                masterSb.AppendLine(infLine);
                masterSb.AppendLine("video.m3u8");

                await File.WriteAllTextAsync(Path.Combine(stagingDir, "master.m3u8"), masterSb.ToString(), new UTF8Encoding(false), token).ConfigureAwait(false);
            }

            await File.WriteAllTextAsync(Path.Combine(stagingDir, ".ready"), DateTime.UtcNow.ToString("O"), token).ConfigureAwait(false);

            if (Directory.Exists(finalDir)) Directory.Delete(finalDir, recursive: true);
            Directory.Move(stagingDir, finalDir);
            TouchDir(gameDir);
            DebugLog.Write($"[视频缓存] 已落盘 HLS 预告片 {gameId:N} ({budgetUsed / 1024} KB)");
            return true;
        }
        catch
        {
            try { if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, recursive: true); } catch { }
            return false;
        }
    }

    private static async Task<bool> DownloadMediaPlaylistAsync(
        Uri playlistUri,
        string playlistText,
        string destDir,
        string prefix,
        string outputPlaylistName,
        Func<long> getUsedBytes,
        Action<long> addUsedBytes,
        CancellationToken token)
    {
        var lines = playlistText.Replace("\r\n", "\n").Split('\n');
        var outLines = new List<string>(lines.Length);
        var segIndex = 0;
        var downloadedSegments = 0;
        var stoppedEarly = false;

        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;

            if (line.StartsWith("#EXT-X-MAP:", StringComparison.OrdinalIgnoreCase))
            {
                var mapUriStr = ExtractAttr(line, "URI");
                if (!string.IsNullOrEmpty(mapUriStr) && Uri.TryCreate(playlistUri, mapUriStr, out var mapUri))
                {
                    var ext = GuessSegmentExt(mapUri.AbsolutePath, ".mp4");
                    var localName = $"{prefix}_init{ext}";
                    var bytes = await DownloadSegmentAsync(mapUri, Path.Combine(destDir, localName), MaxSingleVideoBytes - getUsedBytes(), token).ConfigureAwait(false);
                    if (bytes <= 0) return false;
                    addUsedBytes(bytes);
                    outLines.Add(ReplaceAttrUri(line, localName));
                    continue;
                }
            }

            if (line.StartsWith("#EXT-X-KEY:", StringComparison.OrdinalIgnoreCase))
            {
                // 暂不缓存加密流（Steam 预告片均为明文）
                if (!line.Contains("METHOD=NONE", StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            if (line.StartsWith('#'))
            {
                if (line.StartsWith("#EXT-X-ENDLIST", StringComparison.OrdinalIgnoreCase))
                {
                    outLines.Add(line);
                    break;
                }
                outLines.Add(line);
                continue;
            }

            // 媒体分片行
            if (segIndex >= MaxHlsSegmentsPerTrack || getUsedBytes() >= MaxSingleVideoBytes - 256 * 1024)
            {
                // 去掉尾部多余的 #EXTINF 行并收尾
                while (outLines.Count > 0 && outLines[^1].StartsWith("#EXTINF", StringComparison.OrdinalIgnoreCase))
                    outLines.RemoveAt(outLines.Count - 1);
                stoppedEarly = true;
                break;
            }

            if (!Uri.TryCreate(playlistUri, line, out var segUri)) return false;
            var segExt = GuessSegmentExt(segUri.AbsolutePath, ".m4s");
            var segLocal = $"{prefix}_{segIndex:D3}{segExt}";
            var segBytes = await DownloadSegmentAsync(segUri, Path.Combine(destDir, segLocal), MaxSingleVideoBytes - getUsedBytes(), token).ConfigureAwait(false);
            if (segBytes <= 0)
            {
                if (downloadedSegments >= 3)
                {
                    while (outLines.Count > 0 && outLines[^1].StartsWith("#EXTINF", StringComparison.OrdinalIgnoreCase))
                        outLines.RemoveAt(outLines.Count - 1);
                    stoppedEarly = true;
                    break;
                }
                return false;
            }

            addUsedBytes(segBytes);
            outLines.Add(segLocal);
            segIndex++;
            downloadedSegments++;
        }

        if (downloadedSegments == 0) return false;
        if (stoppedEarly || !outLines.Any(l => l.StartsWith("#EXT-X-ENDLIST", StringComparison.OrdinalIgnoreCase)))
            outLines.Add("#EXT-X-ENDLIST");

        await File.WriteAllTextAsync(Path.Combine(destDir, outputPlaylistName), string.Join("\n", outLines) + "\n", new UTF8Encoding(false), token).ConfigureAwait(false);
        return true;
    }

    private static async Task<long> DownloadSegmentAsync(Uri uri, string destPath, long remainingBudget, CancellationToken token)
    {
        if (remainingBudget <= 0) return 0;
        using var resp = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return 0;
        if (resp.Content.Headers.ContentLength is { } len && len > remainingBudget) return 0;

        await using var src = await resp.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using var dst = File.Create(destPath);
        var buf = new byte[32 * 1024];
        long total = 0;
        while (true)
        {
            var read = await src.ReadAsync(buf, token).ConfigureAwait(false);
            if (read == 0) break;
            total += read;
            if (total > remainingBudget) return 0;
            await dst.WriteAsync(buf.AsMemory(0, read), token).ConfigureAwait(false);
        }
        return total;
    }

    private static void PruneLruIfNeeded()
    {
        try
        {
            if (!Directory.Exists(VideosRoot)) return;
            var dirs = Directory.GetDirectories(VideosRoot)
                .Select(d => (Path: d, Size: ComputeDirectorySize(d), LastWrite: Directory.GetLastWriteTimeUtc(d)))
                .OrderBy(x => x.LastWrite)
                .ToList();
            var total = dirs.Sum(x => x.Size);
            foreach (var entry in dirs)
            {
                if (total <= MaxTotalCacheBytes) break;
                try
                {
                    Directory.Delete(entry.Path, recursive: true);
                    total -= entry.Size;
                }
                catch { }
            }
        }
        catch { }
    }

    private static long ComputeDirectorySize(string dir)
    {
        try
        {
            long sum = 0;
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try { sum += new FileInfo(file).Length; } catch { }
            }
            return sum;
        }
        catch { return 0; }
    }

    // ---- 只读 127.0.0.1 回环 HTTP 静态服务（仅服务已缓存的 HLS 清单与分片，无需管理员权限） ----

    private static int EnsureLoopbackServerStarted()
    {
        lock (ServerLock)
        {
            if (_loopbackServer is not null && _loopbackPort > 0) return _loopbackPort;
            try
            {
                var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                _loopbackPort = ((IPEndPoint)listener.LocalEndpoint).Port;
                _loopbackServer = listener;
                _ = Task.Run(() => AcceptLoopAsync(listener));
                return _loopbackPort;
            }
            catch
            {
                return 0;
            }
        }
    }

    private static async Task AcceptLoopAsync(TcpListener listener)
    {
        while (true)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync().ConfigureAwait(false); }
            catch { break; }
            _ = Task.Run(() => HandleClientAsync(client));
        }
    }

    private static async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 10000;
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, detectEncodingFromByteOrderMarks: false, bufferSize: 2048, leaveOpen: true);

                var requestLine = await reader.ReadLineAsync().ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(requestLine)) return;

                string? rangeHeader = null;
                while (true)
                {
                    var hdr = await reader.ReadLineAsync().ConfigureAwait(false);
                    if (string.IsNullOrEmpty(hdr)) break;
                    if (hdr.StartsWith("Range:", StringComparison.OrdinalIgnoreCase))
                        rangeHeader = hdr[6..].Trim();
                }

                var parts = requestLine.Split(' ');
                if (parts.Length < 2) return;
                var method = parts[0].ToUpperInvariant();
                if (method is not ("GET" or "HEAD"))
                {
                    await WriteStatusAsync(stream, "405 Method Not Allowed").ConfigureAwait(false);
                    return;
                }

                var rawPath = Uri.UnescapeDataString(parts[1].Split('?')[0]).TrimStart('/');
                if (rawPath.Length == 0 || rawPath.Contains("..", StringComparison.Ordinal))
                {
                    await WriteStatusAsync(stream, "403 Forbidden").ConfigureAwait(false);
                    return;
                }

                var rootFull = Path.GetFullPath(VideosRoot);
                var fileFull = Path.GetFullPath(Path.Combine(rootFull, rawPath.Replace('/', Path.DirectorySeparatorChar)));
                if (!fileFull.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(fileFull))
                {
                    await WriteStatusAsync(stream, "404 Not Found").ConfigureAwait(false);
                    return;
                }

                var fileInfo = new FileInfo(fileFull);
                var totalLen = fileInfo.Length;
                long start = 0;
                var end = totalLen - 1;
                var isPartial = false;

                if (!string.IsNullOrEmpty(rangeHeader) && rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
                {
                    var range = rangeHeader[6..].Split(',')[0].Trim().Split('-');
                    if (range.Length == 2
                        && long.TryParse(range[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedStart)
                        && parsedStart >= 0 && parsedStart < totalLen)
                    {
                        start = parsedStart;
                        if (long.TryParse(range[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedEnd)
                            && parsedEnd >= start && parsedEnd < totalLen)
                            end = parsedEnd;
                        isPartial = true;
                    }
                }

                var contentLength = Math.Max(0, end - start + 1);
                var mime = MimeTypeFor(fileFull);
                var sb = new StringBuilder();
                sb.Append(isPartial ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
                sb.Append($"Content-Type: {mime}\r\n");
                sb.Append($"Content-Length: {contentLength}\r\n");
                sb.Append("Accept-Ranges: bytes\r\n");
                if (isPartial) sb.Append($"Content-Range: bytes {start}-{end}/{totalLen}\r\n");
                sb.Append("Connection: close\r\n\r\n");

                var headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
                await stream.WriteAsync(headerBytes).ConfigureAwait(false);

                if (method == "GET" && contentLength > 0)
                {
                    await using var fs = new FileStream(fileFull, FileMode.Open, FileAccess.Read, FileShare.Read);
                    fs.Seek(start, SeekOrigin.Begin);
                    var buf = new byte[64 * 1024];
                    var remaining = contentLength;
                    while (remaining > 0)
                    {
                        var read = await fs.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, remaining))).ConfigureAwait(false);
                        if (read == 0) break;
                        await stream.WriteAsync(buf.AsMemory(0, read)).ConfigureAwait(false);
                        remaining -= read;
                    }
                }
                await stream.FlushAsync().ConfigureAwait(false);
            }
            catch { }
        }
    }

    private static Task WriteStatusAsync(NetworkStream stream, string status)
    {
        var bytes = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        return stream.WriteAsync(bytes).AsTask();
    }

    private static string MimeTypeFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".m3u8" => "application/vnd.apple.mpegurl",
        ".mp4" or ".m4s" or ".m4v" => "video/mp4",
        ".m4a" => "audio/mp4",
        ".ts" => "video/mp2t",
        ".webm" => "video/webm",
        _ => "application/octet-stream"
    };

    private static string GuessSegmentExt(string path, string fallback)
    {
        var ext = Path.GetExtension(path);
        return ext is { Length: > 1 and <= 6 } ? ext : fallback;
    }

    private static string? ExtractAttr(string line, string attrName)
    {
        var m = Regex.Match(line, $@"{Regex.Escape(attrName)}=(""([^""]+)""|([^,\s]+))", RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        return m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
    }

    private static string ReplaceAttrUri(string line, string replacement) =>
        UriAttrRegex().Replace(line, $"URI=\"{replacement}\"");

    [GeneratedRegex(@"URI=""[^""]+""", RegexOptions.IgnoreCase)]
    private static partial Regex UriAttrRegex();

    [GeneratedRegex(@",?\s*AUDIO=""[^""]+""", RegexOptions.IgnoreCase)]
    private static partial Regex AudioAttrRegex();
}
