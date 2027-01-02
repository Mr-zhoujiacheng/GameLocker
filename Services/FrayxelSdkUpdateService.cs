using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GameLocker.Services;

/// <summary>上游 GitHub 仓库发布的 Frayxel Windows D3D11 SDK 信息。</summary>
public sealed record FrayxelSdkRelease(
    Version Version,
    string FileName,
    Uri DownloadUri,
    long Size);

/// <summary>当前生效的 Frayxel SDK 状态（内置或用户已在线更新）。</summary>
public sealed record FrayxelSdkInfo(
    Version Version,
    string DllPath,
    bool IsUserUpdated,
    Version BuiltInVersion);

/// <summary>
/// 负责 Frayxel（FXFG）D3D11 SDK 的软件内在线检查更新、完整性校验、ABI V2 门禁、
/// 运行时探针验证、原子切换激活与一键回退内置版。
/// 更新包存放在 %LOCALAPPDATA%\GameLocker\FrayxelSdk，不修改程序安装目录、无需管理员权限。
/// </summary>
public sealed class FrayxelSdkUpdateService
{
    internal const int ExpectedAbiV2 = 0x00020000; // 131072
    private const long MaxArchiveBytes = 32L * 1024 * 1024;
    private const int MaxMetadataBytes = 1024 * 1024;
    private const string ActivePointerFile = "active-sdk.txt";
    private const string DllFileName = "frayxel_gpu.dll";
    private const string ManifestFileName = "manifest.json";

    private static readonly Uri PackagesContentsUri = new(
        "https://api.github.com/repos/shiquc/Frayxel-Frame-Generation/contents/packages/windows");

    private static readonly Regex SdkZipNameRegex = new(
        @"^Frayxel-SDK-(?<ver>\d+\.\d+\.\d+)-D3D11-win64\.zip$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly HttpClient SharedHttp = new()
    {
        Timeout = TimeSpan.FromMinutes(3)
    };

    private readonly string _root;
    private readonly HttpClient _http;

    public FrayxelSdkUpdateService() : this(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GameLocker", "FrayxelSdk"),
        SharedHttp)
    {
    }

    internal FrayxelSdkUpdateService(string root, HttpClient http)
    {
        _root = Path.GetFullPath(root);
        _http = http;
    }

    /// <summary>读取当前生效的 SDK 信息（优先用户更新版，否则返回随软件打包的内置版）。</summary>
    public FrayxelSdkInfo? GetCurrentSdkInfo()
    {
        var builtInDir = FrayxelHostService.FindRuntimeDirectory();
        var builtInDll = builtInDir is not null ? Path.Combine(builtInDir, DllFileName) : null;
        var builtInVer = ReadDllVersion(builtInDll) ?? new Version(0, 9, 1);

        if (TryGetActiveUserSdk(out var userDir, out var userVer))
        {
            var userDll = Path.Combine(userDir, DllFileName);
            // 若随主程序升级后的内置版比旧的用户缓存还新，自动优先使用更新的内置版
            if (builtInDll is not null && File.Exists(builtInDll) && builtInVer > userVer)
                return new FrayxelSdkInfo(builtInVer, builtInDll, IsUserUpdated: false, BuiltInVersion: builtInVer);
            return new FrayxelSdkInfo(userVer, userDll, IsUserUpdated: true, BuiltInVersion: builtInVer);
        }

        if (builtInDll is not null && File.Exists(builtInDll))
            return new FrayxelSdkInfo(builtInVer, builtInDll, IsUserUpdated: false, BuiltInVersion: builtInVer);

        return null;
    }

    /// <summary>返回供 FrayxelHost.exe 使用的外部 DLL 路径；返回 null 表示使用内置 DLL。</summary>
    internal string? GetActiveUserDllPath()
    {
        var info = GetCurrentSdkInfo();
        return info is { IsUserUpdated: true } && File.Exists(info.DllPath) ? info.DllPath : null;
    }

    /// <summary>查询上游 GitHub 仓库 packages/windows 目录，获取最新正式版 D3D11 win64 SDK。</summary>
    public async Task<FrayxelSdkRelease> CheckLatestAsync(CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(25));

        using var req = new HttpRequestMessage(HttpMethod.Get, PackagesContentsUri);
        req.Headers.UserAgent.ParseAdd("GameLocker");
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        req.Headers.Add("X-GitHub-Api-Version", "2022-11-28");

        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token)
            .ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        if (resp.Content.Headers.ContentLength > MaxMetadataBytes)
            throw new InvalidDataException("GitHub 目录响应体积异常过大。");

        await using var stream = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token).ConfigureAwait(false);
        return ParseLatestRelease(doc.RootElement);
    }

    internal static FrayxelSdkRelease ParseLatestRelease(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("上游包列表格式无效。");

        FrayxelSdkRelease? best = null;
        foreach (var item in root.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var name = item.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(name)) continue;

            var m = SdkZipNameRegex.Match(name);
            if (!m.Success || !Version.TryParse(m.Groups["ver"].Value, out var ver)) continue;

            var dlStr = item.TryGetProperty("download_url", out var dEl) ? dEl.GetString() : null;
            if (!Uri.TryCreate(dlStr, UriKind.Absolute, out var dlUri)
                || !string.Equals(dlUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                dlUri = new Uri($"https://github.com/shiquc/Frayxel-Frame-Generation/raw/main/packages/windows/{Uri.EscapeDataString(name)}");
            }
            var size = item.TryGetProperty("size", out var sEl) && sEl.TryGetInt64(out var sz) ? sz : 0L;

            if (best is null || ver > best.Version)
                best = new FrayxelSdkRelease(ver, name, dlUri, size);
        }

        return best ?? throw new InvalidDataException("未在上游仓库找到可用的 Frayxel D3D11 Windows SDK 包。");
    }

    /// <summary>下载、校验（ABI V2 + SHA-256 + Host 探针）并原子激活指定版本的 SDK。</summary>
    public async Task<FrayxelSdkInfo> InstallAsync(
        FrayxelSdkRelease release,
        Action<long, long?>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_root);
        using var installLock = new FileStream(
            Path.Combine(_root, ".install.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        var id = Guid.NewGuid().ToString("N")[..8];
        var stageDir = Path.Combine(_root, ".stage-" + id);
        var zipPath = Path.Combine(stageDir, release.FileName);
        var extractDir = Path.Combine(stageDir, "extract");
        var finalName = $"v{release.Version}-{id}";
        var finalDir = Path.Combine(_root, finalName);

        try
        {
            Directory.CreateDirectory(stageDir);
            await DownloadZipAsync(release.DownloadUri, zipPath, onProgress, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            SafeExtractZip(zipPath, extractDir);
            var (manifestVer, stagedDll, stagedManifest, stagedLicense) = ValidateExtractedSdk(extractDir, release.Version);

            // 使用本机 FrayxelHost.exe --probe-dll 实测加载与 V2 ABI 握手
            var runtimeDir = FrayxelHostService.FindRuntimeDirectory();
            if (runtimeDir is not null)
            {
                var hostExe = Path.Combine(runtimeDir, "FrayxelHost.exe");
                if (File.Exists(hostExe))
                    await ProbeDllWithHostAsync(hostExe, stagedDll, stageDir, cancellationToken).ConfigureAwait(false);
            }

            // 组装最终目录并原子切换指针
            Directory.CreateDirectory(finalDir);
            File.Copy(stagedDll, Path.Combine(finalDir, DllFileName), overwrite: true);
            File.Copy(stagedManifest, Path.Combine(finalDir, ManifestFileName), overwrite: true);
            if (stagedLicense is not null && File.Exists(stagedLicense))
                File.Copy(stagedLicense, Path.Combine(finalDir, "LICENSE-Frayxel.txt"), overwrite: true);

            var ptrTmp = Path.Combine(stageDir, "active.tmp");
            File.WriteAllText(ptrTmp, finalName);
            File.Move(ptrTmp, Path.Combine(_root, ActivePointerFile), overwrite: true);

            CleanupOldVersions(keepFolderName: finalName);

            var builtInVer = GetCurrentSdkInfo()?.BuiltInVersion ?? manifestVer;
            return new FrayxelSdkInfo(manifestVer, Path.Combine(finalDir, DllFileName), IsUserUpdated: true, BuiltInVersion: builtInVer);
        }
        catch
        {
            TryDeleteDirectory(finalDir);
            throw;
        }
        finally
        {
            TryDeleteDirectory(stageDir);
        }
    }

    /// <summary>清除用户更新指针，立即恢复使用随软件内置的 Frayxel SDK。</summary>
    public FrayxelSdkInfo? RestoreBuiltIn()
    {
        try
        {
            var ptrPath = Path.Combine(_root, ActivePointerFile);
            if (File.Exists(ptrPath)) File.Delete(ptrPath);
            CleanupOldVersions(keepFolderName: null);
        }
        catch (Exception ex)
        {
            DebugLog.Write($"FrayxelSdk RestoreBuiltIn cleanup: {ex.Message}");
        }
        return GetCurrentSdkInfo();
    }

    internal static (Version Version, string DllPath, string ManifestPath, string? LicensePath)
        ValidateExtractedSdk(string extractDir, Version? expectedVersion = null)
    {
        var manifestPath = Path.Combine(extractDir, ManifestFileName);
        if (!File.Exists(manifestPath))
            throw new InvalidDataException("下载的 SDK 压缩包缺少 manifest.json，已中止更新。");

        using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var root = doc.RootElement;

        var abi = root.TryGetProperty("abi", out var abiEl) && abiEl.TryGetInt32(out var a) ? a : 0;
        if (abi != ExpectedAbiV2)
            throw new InvalidOperationException($"新版 SDK 使用了不兼容的接口版本（ABI 0x{abi:X}，当前宿主仅支持 V2），请更新主程序后再升级 SDK。");

        var verStr = root.TryGetProperty("version", out var vEl) ? vEl.GetString() : null;
        if (!Version.TryParse(verStr, out var manifestVer))
            throw new InvalidDataException("manifest.json 中的版本号无效。");

        if (expectedVersion is not null && manifestVer < expectedVersion)
            throw new InvalidDataException($"manifest.json 版本（{manifestVer}）与包文件名（{expectedVersion}）不一致。");

        const string relDll = "bin/x64/frayxel_gpu.dll";
        var dllPath = Path.Combine(extractDir, "bin", "x64", DllFileName);
        if (!File.Exists(dllPath))
            throw new InvalidDataException("SDK 包中缺少 bin/x64/frayxel_gpu.dll。");

        if (!root.TryGetProperty("sha256", out var shaObj)
            || shaObj.ValueKind != JsonValueKind.Object
            || !shaObj.TryGetProperty(relDll, out var hashEl))
        {
            throw new InvalidDataException("manifest.json 缺少 frayxel_gpu.dll 的 SHA-256 校验值。");
        }

        var expectedHash = hashEl.GetString()?.Trim();
        if (string.IsNullOrWhiteSpace(expectedHash))
            throw new InvalidDataException("manifest.json 中的 SHA-256 为空。");

        var actualHash = ComputeSha256Hex(dllPath);
        if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("frayxel_gpu.dll 的 SHA-256 完整性校验失败，文件可能已损坏。");

        var licPath = Path.Combine(extractDir, "LICENSE");
        return (manifestVer, dllPath, manifestPath, File.Exists(licPath) ? licPath : null);
    }

    private async Task DownloadZipAsync(Uri uri, string destPath, Action<long, long?>? onProgress, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, uri);
        req.Headers.UserAgent.ParseAdd("GameLocker");

        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        var total = resp.Content.Headers.ContentLength;
        if (total > MaxArchiveBytes)
            throw new InvalidDataException($"SDK 压缩包体积超出上限（{total} 字节）。");

        await using var input = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var output = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

        var buffer = new byte[81920];
        long readTotal = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            readTotal += read;
            if (readTotal > MaxArchiveBytes)
                throw new InvalidDataException("下载的 SDK 压缩包体积超出安全上限。");
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            onProgress?.Invoke(readTotal, total);
        }
    }

    private static async Task ProbeDllWithHostAsync(string hostExe, string dllPath, string stageDir, CancellationToken ct)
    {
        var probeStatus = Path.Combine(stageDir, "probe.status.json");
        var probeLog = Path.Combine(stageDir, "probe.log");
        var psi = new ProcessStartInfo(hostExe)
        {
            WorkingDirectory = Path.GetDirectoryName(hostExe) ?? "",
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("--probe-dll");
        psi.ArgumentList.Add(dllPath);
        psi.ArgumentList.Add("--status");
        psi.ArgumentList.Add(probeStatus);
        psi.ArgumentList.Add("--log");
        psi.ArgumentList.Add(probeLog);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 FrayxelHost.exe 校验新版 DLL。");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException("校验新版 frayxel_gpu.dll 超时。");
        }

        if (proc.ExitCode != 0)
        {
            string? detail = null;
            try
            {
                if (File.Exists(probeStatus))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(probeStatus));
                    if (doc.RootElement.TryGetProperty("error", out var e)) detail = e.GetString();
                }
            }
            catch { }
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(detail)
                ? $"新版 frayxel_gpu.dll 兼容性探针失败（退出码 {proc.ExitCode}）。"
                : $"新版 SDK 兼容性探针失败：{detail}");
        }
    }

    private bool TryGetActiveUserSdk(out string directory, out Version version)
    {
        directory = "";
        version = new Version(0, 0, 0);
        try
        {
            var ptrPath = Path.Combine(_root, ActivePointerFile);
            if (!File.Exists(ptrPath)) return false;
            var folder = File.ReadAllText(ptrPath).Trim();
            if (string.IsNullOrWhiteSpace(folder) || folder.Contains("..") || Path.IsPathRooted(folder))
                return false;

            var candidate = Path.GetFullPath(Path.Combine(_root, folder));
            if (!candidate.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return false;

            var dllPath = Path.Combine(candidate, DllFileName);
            if (!File.Exists(dllPath)) return false;

            var manifestPath = Path.Combine(candidate, ManifestFileName);
            Version? ver = null;
            if (File.Exists(manifestPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
                if (doc.RootElement.TryGetProperty("version", out var vEl) && Version.TryParse(vEl.GetString(), out var mv))
                    ver = mv;
            }
            ver ??= ReadDllVersion(dllPath);
            if (ver is null) return false;

            directory = candidate;
            version = ver;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static Version? ReadDllVersion(string? dllPath)
    {
        if (string.IsNullOrWhiteSpace(dllPath) || !File.Exists(dllPath)) return null;
        try
        {
            var info = FileVersionInfo.GetVersionInfo(dllPath);
            if (info.FileMajorPart > 0 || info.FileMinorPart > 0 || info.FileBuildPart > 0)
                return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
            if (Version.TryParse(info.FileVersion, out var parsed))
                return new Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build));
        }
        catch { }
        return null;
    }

    private static void SafeExtractZip(string zipPath, string destDir)
    {
        Directory.CreateDirectory(destDir);
        var fullDest = Path.GetFullPath(destDir) + Path.DirectorySeparatorChar;
        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;
            var target = Path.GetFullPath(Path.Combine(destDir, entry.FullName));
            if (!target.StartsWith(fullDest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"压缩包包含非法路径：{entry.FullName}");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }
    }

    private static string ComputeSha256Hex(string filePath)
    {
        using var fs = File.OpenRead(filePath);
        var hash = SHA256.HashData(fs);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private void CleanupOldVersions(string? keepFolderName)
    {
        try
        {
            if (!Directory.Exists(_root)) return;
            foreach (var dir in Directory.EnumerateDirectories(_root))
            {
                var name = Path.GetFileName(dir);
                if (name.StartsWith(".", StringComparison.Ordinal)) continue;
                if (keepFolderName is not null && string.Equals(name, keepFolderName, StringComparison.OrdinalIgnoreCase))
                    continue;
                TryDeleteDirectory(dir);
            }
        }
        catch { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch { }
    }
}
