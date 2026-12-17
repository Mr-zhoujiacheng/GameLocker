using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using GameLocker.Services;

var bytes = new byte[450_000];
new Random(42).NextBytes(bytes);
var info = new UpdateInfo(new Version(4, 0), "v4.0", null, "",
    new Uri("https://github.com/Mr-zhoujiacheng/GameLocker/releases/download/v4.0/GameLocker-Setup-v4.0.exe"),
    "GameLocker-Setup-v4.0.exe", bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
var dir = Directory.CreateTempSubdirectory("GameLockerUpdateTests-");
var path = Path.Combine(dir.FullName, info.InstallerName);
var partial = $"{path}.{info.Sha256}.part";

static void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
}

HttpResponseMessage Reply(byte[] data, int offset = 0)
{
    var content = new ByteArrayContent(data, offset, data.Length - offset);
    if (offset > 0) content.Headers.ContentRange = new ContentRangeHeaderValue(offset, data.Length - 1, data.Length);
    return new HttpResponseMessage(offset == 0 ? HttpStatusCode.OK : HttpStatusCode.PartialContent) { Content = content };
}

async Task RunAsync(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply,
    UpdateInfo? update = null, IProgress<double>? progress = null, CancellationToken token = default)
{
    using var http = new HttpClient(new Handler(reply));
    var actual = await new UpdateDownloader(http, dir.FullName).DownloadAsync(update ?? info, progress, token);
    Check(actual == path && File.ReadAllBytes(actual).SequenceEqual(bytes), "Incorrect installer");
    Check(!File.Exists(partial), "Partial file left behind");
    File.Delete(actual);
}

try
{
    bool cancelled = false;
    await RunAsync(async (req, token) =>
    {
        if (req.RequestUri!.Host == "github.com")
        {
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { cancelled = token.IsCancellationRequested; }
        }
        return Reply(bytes);
    });
    Check(cancelled, "Slow source was not cancelled");

    // 首条线路中断，拒绝错误的 Range 起点，换源续传。
    const int cut = 160_000;
    bool resumed = false;
    await RunAsync((req, _) =>
    {
        if (req.RequestUri!.Host == "github.com")
        {
            var shortReply = Reply(bytes[..cut]);
            shortReply.Content.Headers.ContentLength = bytes.Length;
            return Task.FromResult(shortReply);
        }
        if (req.Headers.Range?.Ranges.Single().From != cut) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
        if (req.RequestUri.Host == "gh-proxy.com") return Task.FromResult(Reply(bytes, cut - 1));
        resumed = true;
        return Task.FromResult(Reply(bytes, cut));
    });
    Check(resumed, "No range retry");

    // 用户取消或退出后，下一次下载复用已经落盘的字节。
    using var stop = new CancellationTokenSource();
    try
    {
        await RunAsync((_, _) => Task.FromResult(Reply(bytes)), progress: new CancelProgress(stop), token: stop.Token);
        throw new Exception("Cancellation ignored");
    }
    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    var saved = (int)new FileInfo(partial).Length;
    Check(saved > 0 && saved < bytes.Length && !File.Exists(path), "Interrupted download was not preserved");
    await RunAsync((req, _) =>
    {
        Check(req.Headers.Range?.Ranges.Single().From == saved, "Wrong saved offset");
        return Task.FromResult(Reply(bytes, saved));
    });

    File.WriteAllBytes(partial, bytes[..cut]);
    await RunAsync((_, _) => Task.FromResult(Reply(bytes))); // 忽略 Range 的服务器

    var corrupt = new byte[bytes.Length];
    File.WriteAllBytes(partial, corrupt);
    await RunAsync((req, _) =>
    {
        Check(req.RequestUri!.Host == "github.com" && req.Headers.Range == null, "Bad cache reused");
        return Task.FromResult(Reply(bytes));
    });
    try
    {
        await RunAsync((_, _) => Task.FromResult(Reply(corrupt)));
        throw new Exception("Corrupt package accepted");
    }
    catch (InvalidDataException) { }
    Check(!File.Exists(path) && !File.Exists(partial), "Corrupt bytes persisted");

    await RunAsync((req, _) =>
    {
        Check(req.RequestUri!.Host == "github.com", "Unverified mirror was contacted");
        return Task.FromResult(Reply(bytes));
    }, info with { Sha256 = null });
    Console.WriteLine("Update downloader tests passed.");
}
finally { dir.Delete(recursive: true); }

sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => reply(request, ct);
}

sealed class CancelProgress(CancellationTokenSource stop) : IProgress<double>
{
    public void Report(double value) { if (value > 0) stop.Cancel(); }
}

static class DebugLog
{
    public static void Write(string text) => Console.WriteLine(text);
}
