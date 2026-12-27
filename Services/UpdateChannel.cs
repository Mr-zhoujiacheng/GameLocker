using System.Text.Json;
using System.Text.RegularExpressions;

namespace GameLocker.Services;

/// <summary>当前运行程序的版本身份（区分正式版与测试版构建号/提交短码）。</summary>
public sealed record BuildIdentity(
    Version Version,
    bool IsBeta,
    int? BetaBuild,
    string? Commit);

/// <summary>
/// 更新通道解析与版本比对纯逻辑（独立于 WinUI，便于跨平台单元测试）。
/// 正式版通道固定读 GitHub /releases/latest（自动忽略 Pre-release）；
/// 测试版通道固定读 GitHub /releases/tags/beta-latest。
/// </summary>
public static class UpdateChannelLogic
{
    public const string BetaReleaseTag = "beta-latest";

    private static readonly Regex BetaInstallerRegex = new(
        @"^GameLocker-Setup-v(?<ver>\d+\.\d+(?:\.\d+){0,2})-beta\.(?<build>\d+)\.exe$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex BetaTagRegex = new(
        @"^v?(?<ver>\d+\.\d+(?:\.\d+){0,2})-beta\.(?<build>\d+)(?:\+(?<commit>[0-9a-fA-F]{4,40}))?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex BetaCommentRegex = new(
        @"<!--\s*gamelocker-beta:\s*(?<kv>[^>]+?)\s*-->",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static Version Normalize(Version v) =>
        new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    public static string FormatVersion(Version v) => $"{v.Major}.{v.Minor}.{Math.Max(v.Build, 0)}";

    /// <summary>从程序集 Version 与 AssemblyInformationalVersion 解析当前版本身份。</summary>
    public static BuildIdentity ParseCurrentBuild(Version? assemblyVersion, string? informationalVersion)
    {
        var baseVersion = Normalize(assemblyVersion ?? new Version(1, 0, 0));
        if (string.IsNullOrWhiteSpace(informationalVersion))
            return new BuildIdentity(baseVersion, false, null, null);

        var raw = informationalVersion.Trim();
        string? commit = null;
        var plusIndex = raw.IndexOf('+');
        if (plusIndex >= 0)
        {
            var meta = raw[(plusIndex + 1)..].Trim();
            if (meta.Length > 0)
                commit = meta.Length > 7 ? meta[..7].ToLowerInvariant() : meta.ToLowerInvariant();
            raw = raw[..plusIndex].Trim();
        }

        var match = BetaTagRegex.Match(raw);
        if (match.Success
            && Version.TryParse(match.Groups["ver"].Value, out var parsedVer)
            && int.TryParse(match.Groups["build"].Value, out var build)
            && build > 0)
        {
            return new BuildIdentity(Normalize(parsedVer), true, build, commit);
        }

        if (Version.TryParse(raw.TrimStart('v', 'V'), out var stableVer))
            baseVersion = Normalize(stableVer);

        return new BuildIdentity(baseVersion, false, null, commit);
    }

    /// <summary>生成关于页版本徽章文案（普通正式版用户保持「版本 X.Y.Z」完全不变）。</summary>
    public static string FormatCurrentBadgeText(BuildIdentity current, bool useBetaChannel)
    {
        var ver = FormatVersion(current.Version);
        if (current.IsBeta)
        {
            var label = current.BetaBuild is > 0 ? $"测试版 #{current.BetaBuild}" : "测试版";
            return useBetaChannel
                ? $"版本 {ver} · {label}"
                : $"版本 {ver} · {label}（已切回正式通道）";
        }

        return useBetaChannel
            ? $"版本 {ver} · 测试通道"
            : $"版本 {ver}";
    }

    /// <summary>生成目标更新包的简短展示名。</summary>
    public static string FormatUpdateDisplayName(UpdateInfo info)
    {
        var ver = FormatVersion(info.Version);
        if (!info.IsBeta) return $"v{ver}";
        return info.BetaBuild is > 0 ? $"测试版 v{ver} #{info.BetaBuild}" : $"测试版 v{ver}";
    }

    /// <summary>解析 GitHub Release JSON 并判断是否应提示更新（支持正式版/测试版双向切换）。</summary>
    public static UpdateInfo? ParseRelease(JsonElement root, bool betaChannel, BuildIdentity current)
    {
        if (root.TryGetProperty("draft", out var draftProp) && draftProp.ValueKind == JsonValueKind.True)
            return null;

        var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
        var notes = root.TryGetProperty("body", out var b) ? b.GetString() : null;
        var page = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? "" : "";

        Uri? installer = null;
        string? name = null;
        long size = 0;
        string? sha256 = null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in assets.EnumerateArray())
            {
                var assetName = a.TryGetProperty("name", out var ne) ? ne.GetString() ?? "" : "";
                if (!assetName.StartsWith("GameLocker-Setup", StringComparison.OrdinalIgnoreCase)
                    || !assetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                name = assetName;
                if (a.TryGetProperty("browser_download_url", out var u)
                    && Uri.TryCreate(u.GetString(), UriKind.Absolute, out var parsed))
                    installer = parsed;
                if (a.TryGetProperty("size", out var s) && s.TryGetInt64(out var bytes)) size = bytes;
                if (a.TryGetProperty("digest", out var d) && d.GetString() is { } digest
                    && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                    sha256 = digest[7..].ToLowerInvariant();
                break;
            }
        }
        if (installer is null || string.IsNullOrWhiteSpace(name)) return null;

        if (!betaChannel)
        {
            // 正式通道忽略 Pre-release（即使外部误传了 prerelease JSON 也能兜底）
            if (root.TryGetProperty("prerelease", out var preProp) && preProp.ValueKind == JsonValueKind.True)
                return null;

            var versionText = tag.Trim().TrimStart('v', 'V');
            if (!Version.TryParse(versionText, out var remote)) return null;
            remote = Normalize(remote);

            // 正式版 -> 正式版：仅高版本才更新；测试版 -> 正式通道：允许一键回退/切换到最新正式版
            if (!current.IsBeta && remote.CompareTo(current.Version) <= 0) return null;

            return new UpdateInfo(remote, tag, notes, page, installer, name, size, sha256, IsBeta: false);
        }

        // 测试版通道：从元数据注释 / 安装包文件名 / tag 提取基础版本、构建号和提交短码
        TryParseBetaMetadata(notes, out var metaVersion, out var metaBuild, out var metaCommit);
        TryParseBetaInstallerName(name, out var fileVersion, out var fileBuild);

        Version? tagVersion = null;
        int? tagBuild = null;
        string? tagCommit = null;
        var tagMatch = BetaTagRegex.Match(tag.Trim());
        if (tagMatch.Success
            && Version.TryParse(tagMatch.Groups["ver"].Value, out var tv)
            && int.TryParse(tagMatch.Groups["build"].Value, out var tb)
            && tb > 0)
        {
            tagVersion = Normalize(tv);
            tagBuild = tb;
            if (tagMatch.Groups["commit"].Success)
                tagCommit = tagMatch.Groups["commit"].Value.ToLowerInvariant();
        }

        var betaVersion = fileVersion ?? metaVersion ?? tagVersion;
        var betaBuild = fileBuild ?? metaBuild ?? tagBuild;
        var betaCommit = metaCommit ?? tagCommit;

        if (betaVersion is null || betaBuild is null or <= 0) return null;

        // 正式版 -> 测试通道：直接提供最新测试版供切换
        if (current.IsBeta)
        {
            var cmp = betaVersion.CompareTo(current.Version);
            if (cmp < 0) return null;
            if (cmp == 0)
            {
                var currentBuild = current.BetaBuild ?? 0;
                if (betaBuild.Value < currentBuild) return null;
                if (betaBuild.Value == currentBuild)
                {
                    // 同一构建号仅当提交短码明确不同才提示更新，避免死循环提示
                    var commitChanged = !string.IsNullOrEmpty(betaCommit)
                        && !string.IsNullOrEmpty(current.Commit)
                        && !string.Equals(betaCommit, current.Commit, StringComparison.OrdinalIgnoreCase);
                    if (!commitChanged) return null;
                }
            }
        }

        var displayTag = $"v{FormatVersion(betaVersion)}-beta.{betaBuild.Value}";
        return new UpdateInfo(
            betaVersion,
            displayTag,
            notes,
            page,
            installer,
            name,
            size,
            sha256,
            IsBeta: true,
            BetaBuild: betaBuild,
            Commit: betaCommit);
    }

    public static bool TryParseBetaInstallerName(string? fileName, out Version? version, out int? build)
    {
        version = null;
        build = null;
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        var match = BetaInstallerRegex.Match(fileName.Trim());
        if (!match.Success) return false;
        if (!Version.TryParse(match.Groups["ver"].Value, out var v)) return false;
        if (!int.TryParse(match.Groups["build"].Value, out var b) || b <= 0) return false;
        version = Normalize(v);
        build = b;
        return true;
    }

    public static bool TryParseBetaMetadata(string? notes, out Version? version, out int? build, out string? commit)
    {
        version = null;
        build = null;
        commit = null;
        if (string.IsNullOrWhiteSpace(notes)) return false;
        var match = BetaCommentRegex.Match(notes);
        if (!match.Success) return false;

        foreach (var part in match.Groups["kv"].Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            var key = part[..eq].Trim();
            var value = part[(eq + 1)..].Trim();
            if (key.Equals("version", StringComparison.OrdinalIgnoreCase)
                && Version.TryParse(value.TrimStart('v', 'V'), out var v))
            {
                version = Normalize(v);
            }
            else if (key.Equals("build", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(value, out var b) && b > 0)
            {
                build = b;
            }
            else if (key.Equals("commit", StringComparison.OrdinalIgnoreCase) && value.Length >= 4)
            {
                commit = (value.Length > 7 ? value[..7] : value).ToLowerInvariant();
            }
        }

        return version is not null || build is not null || commit is not null;
    }

    /// <summary>提取发布说明中的首行可读文案，自动跳过 HTML 注释与 Markdown 前缀。</summary>
    public static string? FirstReadableLine(string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes)) return null;
        foreach (var raw in notes.Split('\n'))
        {
            var trimmed = raw.Trim();
            if (trimmed.Length == 0) continue;
            if (trimmed.StartsWith("<!--", StringComparison.Ordinal) && trimmed.EndsWith("-->", StringComparison.Ordinal))
                continue;
            var line = trimmed.TrimStart('#', '-', '*', ' ').Trim();
            if (line.Length == 0) continue;
            return line.Length > 90 ? line[..90] + "…" : line;
        }
        return null;
    }
}

/// <summary>关于页软件图标连续点击计数器：在限定间隔内连点 5 次触发正式版/测试版通道切换。</summary>
public sealed class BetaChannelTapCounter(int threshold = 5, TimeSpan? maxInterval = null)
{
    private readonly int _threshold = Math.Max(2, threshold);
    private readonly TimeSpan _maxInterval = maxInterval ?? TimeSpan.FromMilliseconds(1500);
    private int _count;
    private DateTimeOffset _lastTap = DateTimeOffset.MinValue;

    public int CurrentCount => _count;

    /// <summary>记录一次点击；达到连续点击次数时返回 true 并清零计数。</summary>
    public bool RegisterTap(DateTimeOffset now)
    {
        if (_count > 0 && now - _lastTap > _maxInterval)
            _count = 0;

        _lastTap = now;
        _count++;

        if (_count >= _threshold)
        {
            _count = 0;
            _lastTap = DateTimeOffset.MinValue;
            return true;
        }

        return false;
    }

    public void Reset()
    {
        _count = 0;
        _lastTap = DateTimeOffset.MinValue;
    }
}
