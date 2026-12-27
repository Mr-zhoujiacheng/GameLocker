using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text.Json;

namespace GameLocker.Services;

/// <summary>
/// GitHub Releases 更新器：读取最新正式版（/releases/latest）或测试版（/releases/tags/beta-latest），
/// 比对程序集版本与测试构建号，下载固定命名的 Inno Setup 安装包（校验大小与 SHA256），静默启动安装。
/// </summary>
public static class UpdateService
{
    private const string Owner = "Mr-zhoujiacheng";
    private const string Repo = "GameLocker";

    private static readonly HttpClient Http = CreateHttp();

    /// <summary>最近一次检查发现的新版本（已是最新为 null），供关于页直接展示</summary>
    public static UpdateInfo? LatestFound { get; private set; }

    /// <summary>本次运行是否已完成过自动检查（避免关于页重复触发）</summary>
    public static bool AutoChecked { get; private set; }

    /// <summary>最近一次测试通道检查是否因云端尚未发布 beta-latest（404）而返回空</summary>
    public static bool LastBetaReleaseMissing { get; private set; }

    /// <summary>当前运行程序的版本身份（含正式/测试标识与测试构建号）</summary>
    public static BuildIdentity CurrentBuild { get; } = ReadCurrentBuild();

    /// <summary>当前程序版本（规范成 4 段，便于与 tag 比较）</summary>
    public static Version CurrentVersion => CurrentBuild.Version;

    /// <summary>当前是否启用测试版更新通道</summary>
    public static bool IsBetaChannelEnabled => SettingsService.Current.UseBetaUpdates;

    private static BuildIdentity ReadCurrentBuild()
    {
        var assembly = typeof(UpdateService).Assembly;
        var infoVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return UpdateChannelLogic.ParseCurrentBuild(assembly.GetName().Version, infoVersion);
    }

    /// <summary>切换正式/测试更新通道后清空上一通道的缓存检查结果</summary>
    public static void ResetCheckState()
    {
        LatestFound = null;
        AutoChecked = false;
        LastBetaReleaseMissing = false;
    }

    private static readonly object DownloadGate = new();
    private static Task<string>? _downloadTask;
    private static UpdateInfo? _downloadingInfo;
    private static double _downloadProgress;
    private static string _downloadStatus = "";
    private static string? _downloadError;

    /// <summary>安装包是否正在下载（下载跑在后台，切出关于页不会中断）</summary>
    public static bool IsDownloading
    {
        get { lock (DownloadGate) return _downloadTask is { IsCompleted: false }; }
    }

    /// <summary>正在下载的版本；没有下载进行时为 null</summary>
    public static UpdateInfo? DownloadingInfo
    {
        get { lock (DownloadGate) return _downloadTask is { IsCompleted: false } ? _downloadingInfo : null; }
    }

    /// <summary>当前下载进度 0~1（重新进入关于页时用来自动恢复进度显示）</summary>
    public static double DownloadProgress
    {
        get { lock (DownloadGate) return _downloadProgress; }
    }

    public static string DownloadStatus
    {
        get { lock (DownloadGate) return _downloadStatus; }
        private set { lock (DownloadGate) _downloadStatus = value; }
    }

    /// <summary>最近一次下载的失败原因；重新下载时会清空</summary>
    public static string? LastDownloadError
    {
        get { lock (DownloadGate) return _downloadError; }
    }

    /// <summary>
    /// 下载并静默启动安装。下载任务全局唯一：切出关于页再回来不会重置已下载的部分，
    /// 也不会并发写同一个安装包（并发写会因文件被占用而报错）。
    /// 安装程序成功启动后在主线程正常退出旧实例，安装完成后由安装程序启动新版。
    /// </summary>
    public static Task<string> StartDownloadAsync(UpdateInfo info)
    {
        lock (DownloadGate)
        {
            if (_downloadTask is { IsCompleted: false } running) return running;
            _downloadingInfo = info;
            _downloadProgress = 0;
            _downloadStatus = "正在连接";
            _downloadError = null;
            _downloadTask = Task.Run(() => DownloadAndInstallCoreAsync(info));
            return _downloadTask;
        }
    }

    private static async Task<string> DownloadAndInstallCoreAsync(UpdateInfo info)
    {
        try
        {
            var path = await DownloadAsync(info, new ProgressReporter());
            DownloadStatus = "正在启动安装程序";
            await InstallAndExitAsync(path);
            return path;
        }
        catch (Exception ex)
        {
            lock (DownloadGate)
            {
                _downloadProgress = 0;
                _downloadError = ex.Message;
            }
            throw;
        }
    }

    /// <summary>线程安全地记录进度，不依赖 UI 线程（页面可能已经切走）</summary>
    private sealed class ProgressReporter : IProgress<double>
    {
        public void Report(double value) { lock (DownloadGate) _downloadProgress = value; }
    }

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("GameLocker-Updater/1.0");
        return http;
    }

    /// <summary>启动时后台检查：任何异常都静默（网络不可用不影响启动）</summary>
    public static async Task AutoCheckAsync()
    {
        try
        {
            LatestFound = await CheckAsync();
            AutoChecked = true;
        }
        catch (Exception ex) { DebugLog.Write($"[更新] 检查失败：{ex.Message}"); }
    }

    /// <summary>查询最新 release；返回 null 表示已是最新（或测试通道暂无构建）。异常向上抛出，供手动检查显示原因</summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        var betaChannel = IsBetaChannelEnabled;
        LastBetaReleaseMissing = false;

        var url = betaChannel
            ? $"https://api.github.com/repos/{Owner}/{Repo}/releases/tags/{UpdateChannelLogic.BetaReleaseTag}"
            : $"https://api.github.com/repos/{Owner}/{Repo}/releases/latest";

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var res = await Http.SendAsync(request, ct);
        if (betaChannel && res.StatusCode == HttpStatusCode.NotFound)
        {
            LastBetaReleaseMissing = true;
            LatestFound = null;
            return null;
        }
        res.EnsureSuccessStatusCode();
        await using var stream = await res.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

        var info = UpdateChannelLogic.ParseRelease(doc.RootElement, betaChannel, CurrentBuild);
        LatestFound = info;
        return info;
    }

    /// <summary>下载安装包到临时目录（自动清理旧包），返回本地路径</summary>
    public static Task<string> DownloadAsync(
        UpdateInfo info, IProgress<double>? progress, CancellationToken ct = default) =>
        new UpdateDownloader(Http, Path.Combine(Path.GetTempPath(), "GameLockerUpdate"), s => DownloadStatus = s)
            .DownloadAsync(info, progress, ct);

    private static Task InstallAndExitAsync(string path)
    {
        var window = App.Main;
        if (window == null) throw new InvalidOperationException("主窗口不可用，无法退出并安装更新");
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!window.DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                window.ExitForUpdate(() =>
                {
                    try
                    {
                        RunInstaller(path);
                        completion.TrySetResult();
                    }
                    catch (Exception ex)
                    {
                        DebugLog.Write($"[更新] 安装器启动失败：{ex.Message}");
                        completion.TrySetException(ex);
                    }
                });
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        }))
            completion.TrySetException(new InvalidOperationException("无法切换到主线程，请稍后重试更新"));
        return completion.Task;
    }

    /// <summary>静默启动安装包并记录安装日志；成功启动后由调用方主动退出旧实例。</summary>
    public static void RunInstaller(string path)
    {
        var logPath = Path.Combine(Path.GetDirectoryName(path)!, "install.log");
        using var installer = Process.Start(new ProcessStartInfo(
            path, $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /FORCECLOSEAPPLICATIONS /LOG=\"{logPath}\"")
        {
            UseShellExecute = true
        });
        if (installer == null) throw new IOException("未能启动更新安装程序");
    }
}
