using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace GameLocker.Services;

public sealed record UpdateInfo(
    Version Version,
    string Tag,
    string? Notes,
    string ReleaseUrl,
    Uri InstallerUri,
    string InstallerName,
    long Size,
    string? Sha256,
    bool IsBeta = false,
    int? BetaBuild = null,
    string? Commit = null);

/// <summary>版本和摘要只取自 GitHub。镜像仅用于传输能独立校验的安装包。</summary>
internal sealed class UpdateDownloader(HttpClient http, string directory, Action<string>? status = null)
{
    private const int SampleSize = 128 * 1024;
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(12);

    internal async Task<string> DownloadAsync(UpdateInfo info, IProgress<double>? progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (info.InstallerName != Path.GetFileName(info.InstallerName)
            || !info.InstallerName.StartsWith("GameLocker-Setup", StringComparison.OrdinalIgnoreCase)
            || !info.InstallerName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("安装包文件名无效");
        if (info.Sha256 is { } hash && (hash.Length != 64 || !hash.All(Uri.IsHexDigit)))
            throw new InvalidDataException("安装包 SHA256 格式无效");

        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, info.InstallerName);
        var partial = $"{path}.{info.Sha256}.part";
        var canResume = info.Size > 0 && info.Sha256 != null;
        if (!canResume || (File.Exists(partial) && new FileInfo(partial).Length > info.Size))
            File.Delete(partial);

        await TransferAsync(info, partial, canResume, progress, ct);
        if (!await VerifyAsync(info, partial, ct))
        {
            // 续传可能混用了多条线路，无法判断哪一段损坏。只从官方重新取一次完整包。
            await TransferAsync(info, partial, false, progress, ct);
            if (!await VerifyAsync(info, partial, ct))
                throw new InvalidDataException("安装包 SHA256 校验失败");
        }
        ct.ThrowIfCancellationRequested();
        File.Move(partial, path, overwrite: true);
        foreach (var old in Directory.EnumerateFiles(directory, "GameLocker-Setup*"))
        {
            if (string.Equals(old, path, StringComparison.OrdinalIgnoreCase)
                || Path.GetExtension(old) is not (".exe" or ".part")) continue;
            try { File.Delete(old); } catch { }
        }
        progress?.Report(1);
        return path;
    }

    private async Task TransferAsync(UpdateInfo info, string partial, bool accelerate,
        IProgress<double>? progress, CancellationToken ct)
    {
        var sources = new List<Uri> { info.InstallerUri };
        if (accelerate)
        {
            sources.Add(new Uri("https://gh-proxy.com/" + info.InstallerUri));
            sources.Add(new Uri("https://ghproxy.net/" + info.InstallerUri));
            sources.Add(new Uri("https://ghfast.top/" + info.InstallerUri));
        }
        Uri? fallback = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var offset = File.Exists(partial) ? new FileInfo(partial).Length : 0;
            if (info.Size > 0 && offset == info.Size) return;
            if (info.Size > 0) progress?.Report((double)offset / info.Size);
            status?.Invoke(offset > 0 ? "正在连接续传线路" : accelerate ? "正在选择最快线路" : "正在连接 GitHub");
            var selected = await SelectSourceAsync(sources, offset, info.Size, ct);
            if (selected == null && fallback != null)
            {
                // 只有一条慢线路可用时仍允许它完成下载。
                selected = await SelectSourceAsync([fallback], offset, info.Size, ct);
                if (selected != null) sources = [fallback];
            }
            if (selected == null && offset > 0)
            {
                // 服务器忽略 Range 时，先拿到有效的完整响应再覆盖已有进度。
                offset = 0;
                selected = await SelectSourceAsync(sources, offset, info.Size, ct);
                if (selected == null && fallback != null)
                {
                    sources = [fallback];
                    selected = await SelectSourceAsync(sources, offset, info.Size, ct);
                }
            }
            if (selected == null) throw new IOException("无法连接下载源，请稍后重试");
            using var download = selected;
            status?.Invoke(offset > 0 ? "正在续传" : "正在下载");
            try
            {
                await SaveAsync(download, partial, offset, info.Size, sources.Count > 1, progress, ct);
                return;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested &&
                ex is HttpRequestException or OperationCanceledException)
            {
                DebugLog.Write($"[更新] {download.Source.Host} 下载中断：{ex.Message}");
                sources.Remove(download.Source);
                if (sources.Count == 0) throw new IOException("下载中断，请稍后重试", ex);
                fallback = download.Source;
            }
        }
    }

    private sealed record Download(Uri Source, HttpResponseMessage Response, Stream Input, byte[] Sample, int Count)
        : IDisposable
    {
        public void Dispose() => Response.Dispose();
    }

    // 比较实际收到首段数据的时间。复用胜出的连接，避免重复等待 GitHub 重定向。
    private async Task<Download?> SelectSourceAsync(List<Uri> sources, long offset, long size, CancellationToken ct)
    {
        using var race = CancellationTokenSource.CreateLinkedTokenSource(ct);
        race.CancelAfter(TimeSpan.FromSeconds(25));
        Download? winner = null;
        async Task ProbeAsync(Uri source)
        {
            HttpResponseMessage? response = null;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, source);
                if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
                response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, race.Token);
                var headers = response.Content.Headers;
                if (offset > 0)
                {
                    var range = headers.ContentRange;
                    if (response.StatusCode != HttpStatusCode.PartialContent || range?.Unit != "bytes"
                        || range.From != offset || range.To != size - 1 || range.Length != size) return;
                }
                else if (response.StatusCode != HttpStatusCode.OK) return;
                if (size > 0 && headers.ContentLength is long length && length != size - offset) return;
                var input = await response.Content.ReadAsStreamAsync(race.Token);
                var buffer = new byte[SampleSize];
                var minimum = sources.Count > 1 ? (int)Math.Min(size - offset, SampleSize) : 1;
                var count = await input.ReadAtLeastAsync(buffer, minimum, cancellationToken: race.Token);
                var candidate = new Download(source, response, input, buffer, count);
                if (Interlocked.CompareExchange(ref winner, candidate, null) != null) return;
                response = null; // 胜出的响应交给调用者释放
                race.Cancel();
            }
            catch (OperationCanceledException) when (race.IsCancellationRequested) { }
            catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException)
            {
                DebugLog.Write($"[更新] {source.Host} 连接失败：{ex.Message}");
            }
            finally { response?.Dispose(); }
        }

        await Task.WhenAll(sources.Select(ProbeAsync));
        if (ct.IsCancellationRequested) winner?.Dispose();
        ct.ThrowIfCancellationRequested();
        return winner;
    }

    private static async Task SaveAsync(Download download, string path, long offset, long expectedSize,
        bool canSwitch, IProgress<double>? progress, CancellationToken ct)
    {
        DebugLog.Write($"[更新] 从 {download.Source.Host} 下载，起始位置 {offset}");
        var total = expectedSize > 0 ? expectedSize : download.Response.Content.Headers.ContentLength ?? 0;
        await using var output = new FileStream(path, offset > 0 ? FileMode.Append : FileMode.Create,
            FileAccess.Write, FileShare.None, 65536, useAsync: true);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var window = Stopwatch.StartNew();
        long done = offset, last = offset;
        var count = download.Count;
        while (count > 0)
        {
            if (total > 0 && done + count > total) throw new HttpRequestException("安装包超出预期大小");
            await output.WriteAsync(download.Sample.AsMemory(0, count), ct);
            done += count;
            if (total > 0) progress?.Report(Math.Min(0.999, (double)done / total));
            if (canSwitch && window.Elapsed.TotalSeconds >= 10 && done < total)
            {
                if (done - last < 512 * 1024) throw new HttpRequestException("下载速度过低，尝试切换线路");
                last = done;
                window.Restart();
            }
            idle.CancelAfter(IdleTimeout);
            try { count = await download.Input.ReadAsync(download.Sample, idle.Token); }
            catch (IOException ex) { throw new HttpRequestException("下载连接已断开", ex); }
        }
        if (total > 0 && done != total) throw new HttpRequestException("安装包下载不完整");
    }

    private async Task<bool> VerifyAsync(UpdateInfo info, string path, CancellationToken ct)
    {
        status?.Invoke("正在校验安装包");
        if (info.Size > 0 && new FileInfo(path).Length != info.Size)
            throw new IOException("安装包大小校验失败");
        if (info.Sha256 == null) return true;
        await using (var file = File.OpenRead(path))
        {
            var actual = Convert.ToHexString(await SHA256.HashDataAsync(file, ct));
            if (actual.Equals(info.Sha256, StringComparison.OrdinalIgnoreCase)) return true;
        }
        File.Delete(path);
        return false;
    }
}
