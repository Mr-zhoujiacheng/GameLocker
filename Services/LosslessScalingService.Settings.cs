using System.Diagnostics;
using System.Xml.Linq;

namespace GameLocker.Services;

/// <summary>
/// 小黄鸭（Lossless Scaling）本体 Settings.xml 双向参数同步：
/// 直接读取和写回 %LOCALAPPDATA%\Lossless Scaling\Settings.xml 中对应 Profile 的参数，
/// 保留所有未涉及的原始 XML 节点；支持在空闲时安全关闭旧实例再写入，避免被小黄鸭退出覆盖。
/// </summary>
public static partial class LosslessScalingService
{
    /// <summary>小黄鸭单套配置的常用参数（与 Lossless Scaling 3.x / LSFG 4.0 Settings.xml 对应）。</summary>
    public sealed record ProfileParams(
        string FrameGeneration = "LSFG4",
        string LsfgMode = "Fixed",
        int LsfgMultiplier = 2,
        int LsfgTarget = 120,
        int FlowScale = 75,
        bool PerformanceMode = false,
        string ScalingType = "Off",
        string ScalingMode = "Auto",
        int Sharpness = 0,
        string CaptureApi = "DXGI",
        string SyncMode = "Default",
        int QueueTarget = 1,
        int MaxFrameLatency = 3,
        bool HdrSupport = false,
        bool GsyncSupport = false,
        bool DrawFps = true,
        bool ClipCursor = false,
        bool MultiDisplayMode = false);

    public sealed record SettingsSyncResult(bool Ok, bool FileExists, string ProfileTitle, string Message);

    private static bool _pendingXmlReload;

    /// <summary>小黄鸭 Settings.xml 是否存在。</summary>
    public static bool HasSettingsFile => File.Exists(SettingsPath);

    /// <summary>读取指定配置（空串=默认配置）的参数，与小黄鸭本体 Settings.xml 保持同步。</summary>
    public static (ProfileParams Params, SettingsSyncResult Status) ReadProfileParams(string? profileTitle)
    {
        try
        {
            if (!File.Exists(SettingsPath))
            {
                return (new ProfileParams(), new SettingsSyncResult(
                    Ok: true, FileExists: false, ProfileTitle: string.IsNullOrWhiteSpace(profileTitle) ? "默认" : profileTitle.Trim(),
                    Message: "未找到 Settings.xml，保存参数时将自动创建"));
            }

            var doc = XDocument.Load(SettingsPath);
            var profiles = doc.Root?.Element("GameProfiles")?.Elements("Profile").ToList() ?? [];
            var target = ResolveTargetProfile(profiles, profileTitle);
            if (target is null)
            {
                return (new ProfileParams(), new SettingsSyncResult(
                    Ok: true, FileExists: true, ProfileTitle: string.IsNullOrWhiteSpace(profileTitle) ? "默认" : profileTitle.Trim(),
                    Message: "未在 Settings.xml 中找到对应配置，使用默认参数"));
            }

            var actualTitle = ((string?)target.Element("Title"))?.Trim();
            if (string.IsNullOrEmpty(actualTitle)) actualTitle = "默认";

            var fg = NormalizeFgAlgo(ReadFirst(target, "FrameGeneration"));
            var mode = NormalizeFgMode(ReadFirst(target, "LSFG4Mode1", "LSFG4Mode", "LSFG3Mode1", "LSFG3Mode", "LSFGMode", "LSFG2Mode"));
            var mult = Math.Clamp(ReadInt(target, 2, "LSFG4Multiplier", "LSFG3Multiplier", "LSFGMultiplier"), 2, 20);
            var targetFps = Math.Clamp(ReadInt(target, 120, "LSFG4Target", "LSFG3Target", "LSFGTarget"), 30, 360);
            var flow = Math.Clamp(ReadInt(target, 75, "LSFGResolutionScale", "LSFGFlowScale", "FlowScale"), 25, 100);
            var perf = ReadBool(target, false, "LSFGPerformance", "PerformanceMode");

            var scalingType = NormalizeScalingType(ReadFirst(target, "ScalingType"));
            var scalingMode = NormalizeScalingMode(ReadFirst(target, "ScalingMode"));
            var sharpness = Math.Clamp(ReadInt(target, 0, "Sharpness"), 0, 10);

            var captureApi = NormalizeCaptureApi(ReadFirst(target, "CaptureApi"));
            var syncMode = NormalizeSyncMode(ReadFirst(target, "SyncMode"));
            var queueTarget = Math.Clamp(ReadInt(target, 1, "QueueTarget"), 0, 2);
            var maxLatency = Math.Clamp(ReadInt(target, 3, "MaxFrameLatency"), 1, 10);

            var hdr = ReadBool(target, false, "HdrSupport", "HDRSupport");
            var gsync = ReadBool(target, false, "GsyncSupport", "GSyncSupport");
            var drawFps = ReadBool(target, true, "DrawFps", "DrawFPS");
            var clipCursor = ReadBool(target, false, "ClipCursor");
            var multiDisplay = ReadBool(target, false, "MultiDisplayMode");

            var parsed = new ProfileParams(
                FrameGeneration: fg,
                LsfgMode: mode,
                LsfgMultiplier: mult,
                LsfgTarget: targetFps,
                FlowScale: flow,
                PerformanceMode: perf,
                ScalingType: scalingType,
                ScalingMode: scalingMode,
                Sharpness: sharpness,
                CaptureApi: captureApi,
                SyncMode: syncMode,
                QueueTarget: queueTarget,
                MaxFrameLatency: maxLatency,
                HdrSupport: hdr,
                GsyncSupport: gsync,
                DrawFps: drawFps,
                ClipCursor: clipCursor,
                MultiDisplayMode: multiDisplay);

            return (parsed, new SettingsSyncResult(
                Ok: true, FileExists: true, ProfileTitle: actualTitle,
                Message: $"已从小黄鸭本体同步「{actualTitle}」"));
        }
        catch (Exception ex)
        {
            DebugLog.Write($"小黄鸭: 读取 Settings.xml 参数失败：{ex.Message}");
            return (new ProfileParams(), new SettingsSyncResult(
                Ok: false, FileExists: File.Exists(SettingsPath), ProfileTitle: profileTitle ?? "默认",
                Message: $"读取 Settings.xml 失败：{ex.Message}"));
        }
    }

    /// <summary>
    /// 将参数写回小黄鸭本体 Settings.xml。
    /// 若小黄鸭正在后台空闲运行，先温和关闭再写回，防止小黄鸭退出时把旧内存配置覆盖回去。
    /// </summary>
    public static SettingsSyncResult WriteProfileParams(string? profileTitle, ProfileParams p)
    {
        try
        {
            var stoppedIdle = false;
            var busyScaling = IsLsfgScaling;
            if (IsRunning && !busyScaling)
            {
                stoppedIdle = TryCloseIdleProcess();
            }

            var dir = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            XDocument doc;
            if (File.Exists(SettingsPath))
            {
                doc = XDocument.Load(SettingsPath);
                doc.Root?.Element("GameProfiles");
            }
            else
            {
                doc = new XDocument(new XElement("Settings", new XElement("GameProfiles")));
            }

            var root = doc.Root ?? new XElement("Settings");
            if (doc.Root is null) doc.Add(root);
            var gameProfiles = root.Element("GameProfiles");
            if (gameProfiles is null)
            {
                gameProfiles = new XElement("GameProfiles");
                root.Add(gameProfiles);
            }

            var profiles = gameProfiles.Elements("Profile").ToList();
            var target = ResolveTargetProfile(profiles, profileTitle);
            if (target is null)
            {
                var newTitle = string.IsNullOrWhiteSpace(profileTitle) ? "默认" : profileTitle.Trim();
                target = new XElement("Profile", new XElement("Title", newTitle), new XElement("Path", ""));
                gameProfiles.Add(target);
            }

            var actualTitle = ((string?)target.Element("Title"))?.Trim();
            if (string.IsNullOrEmpty(actualTitle)) actualTitle = "默认";

            WriteExistingOrDefault(target, p.FrameGeneration, "FrameGeneration");
            WriteModePreservingCase(target, p.LsfgMode, "LSFG3Mode1", "LSFG4Mode1", "LSFG4Mode", "LSFG3Mode", "LSFGMode");
            WriteExistingOrDefault(target, Math.Clamp(p.LsfgMultiplier, 2, 20).ToString(), "LSFG3Multiplier", "LSFG4Multiplier", "LSFGMultiplier");
            WriteExistingOrDefault(target, Math.Clamp(p.LsfgTarget, 30, 360).ToString(), "LSFG3Target", "LSFG4Target", "LSFGTarget");
            WriteExistingOrDefault(target, Math.Clamp(p.FlowScale, 25, 100).ToString(), "LSFGResolutionScale", "LSFGFlowScale", "FlowScale");
            WriteExistingOrDefault(target, p.PerformanceMode ? "true" : "false", "LSFGPerformance", "PerformanceMode");

            WriteExistingOrDefault(target, p.ScalingType, "ScalingType");
            WriteExistingOrDefault(target, p.ScalingMode, "ScalingMode");
            WriteExistingOrDefault(target, Math.Clamp(p.Sharpness, 0, 10).ToString(), "Sharpness");

            WriteExistingOrDefault(target, p.CaptureApi, "CaptureApi");
            WriteExistingOrDefault(target, p.SyncMode, "SyncMode");
            WriteExistingOrDefault(target, Math.Clamp(p.QueueTarget, 0, 2).ToString(), "QueueTarget");
            WriteExistingOrDefault(target, Math.Clamp(p.MaxFrameLatency, 1, 10).ToString(), "MaxFrameLatency");

            WriteExistingOrDefault(target, p.HdrSupport ? "true" : "false", "HdrSupport", "HDRSupport");
            WriteExistingOrDefault(target, p.GsyncSupport ? "true" : "false", "GsyncSupport", "GSyncSupport");
            WriteExistingOrDefault(target, p.DrawFps ? "true" : "false", "DrawFps", "DrawFPS");
            WriteExistingOrDefault(target, p.ClipCursor ? "true" : "false", "ClipCursor");
            WriteExistingOrDefault(target, p.MultiDisplayMode ? "true" : "false", "MultiDisplayMode");

            SaveSettings(doc);
            _pendingXmlReload = IsRunning;

            var msg = busyScaling
                ? $"已写入「{actualTitle}」，当前正在插帧，重启小黄鸭后生效"
                : stoppedIdle
                    ? $"已同步到小黄鸭「{actualTitle}」（已关闭后台旧实例，下次开插帧即生效）"
                    : $"已同步到小黄鸭「{actualTitle}」";
            DebugLog.Write($"小黄鸭: {msg} fg={p.FrameGeneration}/{p.LsfgMode} mult={p.LsfgMultiplier} target={p.LsfgTarget} flow={p.FlowScale} scale={p.ScalingType} api={p.CaptureApi}");
            return new SettingsSyncResult(true, true, actualTitle, msg);
        }
        catch (Exception ex)
        {
            DebugLog.Write($"小黄鸭: 写回 Settings.xml 失败：{ex.Message}");
            return new SettingsSyncResult(false, File.Exists(SettingsPath), profileTitle ?? "默认", $"写回 Settings.xml 失败：{ex.Message}");
        }
    }

    private static bool TryCloseIdleProcess()
    {
        try
        {
            var procs = Process.GetProcessesByName("LosslessScaling");
            if (procs.Length == 0) return false;
            foreach (var proc in procs)
            {
                try
                {
                    if (!proc.HasExited)
                    {
                        proc.CloseMainWindow();
                        if (!proc.WaitForExit(1500))
                            proc.Kill();
                    }
                }
                catch { }
                finally { proc.Dispose(); }
            }
            Thread.Sleep(250);
            return !IsRunning;
        }
        catch { return false; }
    }

    private static XElement? ResolveTargetProfile(List<XElement> profiles, string? profileTitle)
    {
        if (profiles.Count == 0) return null;
        if (!string.IsNullOrWhiteSpace(profileTitle))
        {
            var exact = profiles.FirstOrDefault(p => string.Equals(
                ((string?)p.Element("Title"))?.Trim(), profileTitle.Trim(), StringComparison.OrdinalIgnoreCase));
            if (exact is not null) return exact;
        }
        return profiles.FirstOrDefault(p =>
                   string.Equals(((string?)p.Element("Title"))?.Trim(), "默认", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(((string?)p.Element("Title"))?.Trim(), "Default", StringComparison.OrdinalIgnoreCase))
               ?? profiles.FirstOrDefault(p => string.IsNullOrWhiteSpace((string?)p.Element("Path")))
               ?? profiles[0];
    }

    private static string? ReadFirst(XElement profile, params string[] names)
    {
        foreach (var name in names)
        {
            var el = profile.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, name, StringComparison.OrdinalIgnoreCase));
            if (el is not null && !string.IsNullOrWhiteSpace(el.Value))
                return el.Value.Trim();
        }
        return null;
    }

    private static int ReadInt(XElement profile, int fallback, params string[] names)
    {
        var raw = ReadFirst(profile, names);
        return int.TryParse(raw, out var val) ? val : fallback;
    }

    private static bool ReadBool(XElement profile, bool fallback, params string[] names)
    {
        var raw = ReadFirst(profile, names);
        if (string.IsNullOrEmpty(raw)) return fallback;
        if (bool.TryParse(raw, out var b)) return b;
        return raw == "1";
    }

    private static void WriteExistingOrDefault(XElement profile, string value, params string[] candidateNames)
    {
        foreach (var name in candidateNames)
        {
            var el = profile.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, name, StringComparison.OrdinalIgnoreCase));
            if (el is not null)
            {
                el.Value = value;
                return;
            }
        }
        profile.Add(new XElement(candidateNames[0], value));
    }

    private static void WriteModePreservingCase(XElement profile, string mode, params string[] candidateNames)
    {
        var normalized = string.Equals(mode, "Adaptive", StringComparison.OrdinalIgnoreCase) ? "Adaptive" : "Fixed";
        foreach (var name in candidateNames)
        {
            var el = profile.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, name, StringComparison.OrdinalIgnoreCase));
            if (el is not null)
            {
                var existing = el.Value.Trim();
                var isUpper = existing.Length > 0 && existing == existing.ToUpperInvariant();
                el.Value = isUpper ? normalized.ToUpperInvariant() : normalized;
                return;
            }
        }
        profile.Add(new XElement(candidateNames[0], normalized.ToUpperInvariant()));
    }

    private static string NormalizeFgAlgo(string? raw) => (raw ?? "").Trim().ToUpperInvariant() switch
    {
        "OFF" or "NONE" or "" => "Off",
        "LSFG4" or "LSFG40" or "LSFG 4" or "LSFG 4.0" or "LSFG41" or "LSFG 4.1" => "LSFG4",
        "LSFG31" or "LSFG 3.1" or "LSFG3" or "LSFG 3.0" => "LSFG3",
        "LSFG23" or "LSFG 2.3" or "LSFG2" or "LSFG 2.1" => "LSFG2",
        "LSFG11" or "LSFG 1.1" or "LSFG1" => "LSFG1",
        _ => "LSFG4"
    };

    private static string NormalizeFgMode(string? raw) => (raw ?? "").Trim().ToUpperInvariant() switch
    {
        "ADAPTIVE" => "Adaptive",
        _ => "Fixed"
    };

    private static string NormalizeScalingType(string? raw) => (raw ?? "").Trim().ToUpperInvariant() switch
    {
        "LS1" => "LS1",
        "FSR" => "FSR",
        "NIS" => "NIS",
        "SGSR" => "SGSR",
        "BCAS" => "BCAS",
        "ANIME4K" => "Anime4K",
        "XBR" => "xBR",
        "INTEGER" => "Integer",
        "NEAREST" => "Nearest",
        _ => "Off"
    };

    private static string NormalizeScalingMode(string? raw) => (raw ?? "").Trim().ToUpperInvariant() switch
    {
        "CUSTOM" => "Custom",
        _ => "Auto"
    };

    private static string NormalizeCaptureApi(string? raw) => (raw ?? "").Trim().ToUpperInvariant() switch
    {
        "WGC" => "WGC",
        "GDI" => "GDI",
        _ => "DXGI"
    };

    private static string NormalizeSyncMode(string? raw) => (raw ?? "").Trim().ToUpperInvariant() switch
    {
        "OFF" or "ALLOWTEARING" => "Off",
        "VSYNC" => "Vsync",
        "VSYNCHALF" or "HALF" => "VsyncHalf",
        "VSYNCTHIRD" or "THIRD" => "VsyncThird",
        "VSYNCQUARTER" or "QUARTER" => "VsyncQuarter",
        _ => "Default"
    };
}
