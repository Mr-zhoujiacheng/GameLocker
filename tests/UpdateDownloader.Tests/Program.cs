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

    // 测试版安装包文件名也能通过 UpdateDownloader 校验并正常下载
    var betaInfo = new UpdateInfo(new Version(4, 1, 0, 0), "v4.1.0-beta.12", null, "",
        new Uri("https://github.com/Mr-zhoujiacheng/GameLocker/releases/download/beta-latest/GameLocker-Setup-v4.1.0-beta.12.exe"),
        "GameLocker-Setup-v4.1.0-beta.12.exe", bytes.Length, info.Sha256, IsBeta: true, BetaBuild: 12, Commit: "a1b2c3d");
    {
        using var http = new HttpClient(new Handler((_, _) => Task.FromResult(Reply(bytes))));
        var betaPath = await new UpdateDownloader(http, dir.FullName).DownloadAsync(betaInfo, null, CancellationToken.None);
        Check(Path.GetFileName(betaPath) == betaInfo.InstallerName, "Beta installer filename mismatch");
        File.Delete(betaPath);
    }

    // 版本身份与徽章文案
    var stableBuild = UpdateChannelLogic.ParseCurrentBuild(new Version(4, 1, 0, 0), "4.1.0+deadbeef123456");
    Check(!stableBuild.IsBeta && stableBuild.BetaBuild is null && stableBuild.Commit == "deadbee", "Stable build parse failed");
    Check(UpdateChannelLogic.FormatCurrentBadgeText(stableBuild, false) == "版本 4.1.0", "Stable badge text changed unexpectedly");
    Check(UpdateChannelLogic.FormatCurrentBadgeText(stableBuild, true) == "版本 4.1.0 · 测试通道", "Stable-on-beta badge mismatch");

    var betaBuild12 = UpdateChannelLogic.ParseCurrentBuild(new Version(4, 1, 0, 0), "4.1.0-beta.12+a1b2c3d");
    Check(betaBuild12.IsBeta && betaBuild12.BetaBuild == 12 && betaBuild12.Commit == "a1b2c3d", "Beta build parse failed");
    Check(UpdateChannelLogic.FormatCurrentBadgeText(betaBuild12, true) == "版本 4.1.0 · 测试版 #12", "Beta badge mismatch");
    Check(UpdateChannelLogic.FormatCurrentBadgeText(betaBuild12, false) == "版本 4.1.0 · 测试版 #12（已切回正式通道）", "Beta-on-stable badge mismatch");

    static System.Text.Json.JsonElement ParseJson(string json)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    var stableReleaseJson = ParseJson("""
    {
      "tag_name": "v4.1.0",
      "prerelease": false,
      "draft": false,
      "html_url": "https://github.com/Mr-zhoujiacheng/GameLocker/releases/tag/v4.1.0",
      "body": "## 4.1.0 更新\n支持隐藏测试通道",
      "assets": [
        {
          "name": "GameLocker-Setup-v4.1.0.exe",
          "size": 1000,
          "browser_download_url": "https://github.com/Mr-zhoujiacheng/GameLocker/releases/download/v4.1.0/GameLocker-Setup-v4.1.0.exe"
        }
      ]
    }
    """);

    var betaReleaseJson = ParseJson("""
    {
      "tag_name": "beta-latest",
      "prerelease": true,
      "draft": false,
      "html_url": "https://github.com/Mr-zhoujiacheng/GameLocker/releases/tag/beta-latest",
      "body": "<!-- gamelocker-beta: version=4.1.0; build=12; commit=a1b2c3d -->\n测试版 v4.1.0-beta.12：修复手柄焦点",
      "assets": [
        {
          "name": "GameLocker-Setup-v4.1.0-beta.12.exe",
          "size": 1200,
          "browser_download_url": "https://github.com/Mr-zhoujiacheng/GameLocker/releases/download/beta-latest/GameLocker-Setup-v4.1.0-beta.12.exe"
        }
      ]
    }
    """);

    var betaRelease13Json = ParseJson("""
    {
      "tag_name": "beta-latest",
      "prerelease": true,
      "draft": false,
      "html_url": "https://github.com/Mr-zhoujiacheng/GameLocker/releases/tag/beta-latest",
      "body": "测试版 v4.1.0-beta.13：优化启动速度\n<!-- gamelocker-beta: version=4.1.0; build=13; commit=9988776 -->",
      "assets": [
        {
          "name": "GameLocker-Setup-v4.1.0-beta.13.exe",
          "size": 1250,
          "browser_download_url": "https://github.com/Mr-zhoujiacheng/GameLocker/releases/download/beta-latest/GameLocker-Setup-v4.1.0-beta.13.exe"
        }
      ]
    }
    """);

    // 1) 正式通道必须忽略 Pre-release，且同版本正式版不提示更新
    Check(UpdateChannelLogic.ParseRelease(betaReleaseJson, betaChannel: false, stableBuild) is null, "Stable channel accepted prerelease");
    Check(UpdateChannelLogic.ParseRelease(stableReleaseJson, betaChannel: false, stableBuild) is null, "Same stable version offered update");

    // 2) 测试版切回正式通道时，允许覆盖装回同版本正式版
    var backToStable = UpdateChannelLogic.ParseRelease(stableReleaseJson, betaChannel: false, betaBuild12);
    Check(backToStable is { IsBeta: false } && backToStable.Version == new Version(4, 1, 0, 0), "Beta failed to roll back to stable");

    // 3) 正式版切到测试通道时，直接提供最新测试版
    var switchToBeta = UpdateChannelLogic.ParseRelease(betaReleaseJson, betaChannel: true, stableBuild);
    Check(switchToBeta is { IsBeta: true, BetaBuild: 12, Commit: "a1b2c3d" }, "Stable failed to switch into beta");
    Check(UpdateChannelLogic.FirstReadableLine(switchToBeta!.Notes) == "测试版 v4.1.0-beta.12：修复手柄焦点", "HTML comment was not skipped in FirstReadableLine");

    // 4) 测试版在测试通道下：同 build 同 commit 不提示，更高 build 提示更新
    Check(UpdateChannelLogic.ParseRelease(betaReleaseJson, betaChannel: true, betaBuild12) is null, "Same beta build offered duplicate update");
    var nextBeta = UpdateChannelLogic.ParseRelease(betaRelease13Json, betaChannel: true, betaBuild12);
    Check(nextBeta is { IsBeta: true, BetaBuild: 13, Commit: "9988776" }, "Higher beta build not detected");
    Check(UpdateChannelLogic.FormatUpdateDisplayName(nextBeta!) == "测试版 v4.1.0 #13", "Beta display name mismatch");

    // 5) 连续点击 5 次触发器测试（间隔超时自动清零，连点 5 次触发并清零）
    var counter = new BetaChannelTapCounter(threshold: 5, maxInterval: TimeSpan.FromMilliseconds(1500));
    var t0 = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
    Check(!counter.RegisterTap(t0), "Tap 1 should not trigger");
    Check(!counter.RegisterTap(t0.AddMilliseconds(400)), "Tap 2 should not trigger");
    Check(!counter.RegisterTap(t0.AddMilliseconds(800)), "Tap 3 should not trigger");
    // 超过 1.5s 间隔后重新计数
    Check(!counter.RegisterTap(t0.AddMilliseconds(3000)), "Tap after timeout should reset to 1");
    Check(counter.CurrentCount == 1, "Tap count did not reset after timeout");
    Check(!counter.RegisterTap(t0.AddMilliseconds(3300)), "Tap 2 after reset should not trigger");
    Check(!counter.RegisterTap(t0.AddMilliseconds(3600)), "Tap 3 after reset should not trigger");
    Check(!counter.RegisterTap(t0.AddMilliseconds(3900)), "Tap 4 after reset should not trigger");
    Check(counter.RegisterTap(t0.AddMilliseconds(4200)), "Tap 5 should trigger toggle");
    Check(counter.CurrentCount == 0, "Counter did not reset after triggering");

    Console.WriteLine("Update downloader and channel tests passed.");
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
