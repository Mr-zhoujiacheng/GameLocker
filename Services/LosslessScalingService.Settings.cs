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

            var actualTitle = ApplyProfileParamsToDocument(doc, profileTitle, p);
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

    internal static string ApplyProfileParamsToDocument(XDocument doc, string? profileTitle, ProfileParams p)
    {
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

        WriteEnumIfChanged(target, p.FrameGeneration, NormalizeFgAlgo, "FrameGeneration");
        WriteModePreservingCase(target, p.LsfgMode, "LSFG3Mode1", "LSFG4Mode1", "LSFG4Mode", "LSFG3Mode", "LSFGMode");
        WriteExistingOrDefault(target, Math.Clamp(p.LsfgMultiplier, 2, 20).ToString(), "LSFG3Multiplier", "LSFG4Multiplier", "LSFGMultiplier");
        WriteExistingOrDefault(target, Math.Clamp(p.LsfgTarget, 30, 360).ToString(), "LSFG3Target", "LSFG4Target", "LSFGTarget");
        WriteExistingOrDefault(target, Math.Clamp(p.FlowScale, 25, 100).ToString(), "LSFGResolutionScale", "LSFGFlowScale", "FlowScale");
        WriteExistingOrDefault(target, p.PerformanceMode ? "true" : "false", "LSFGPerformance", "PerformanceMode");

        WriteEnumIfChanged(target, p.ScalingType, NormalizeScalingType, "ScalingType");
        WriteEnumIfChanged(target, p.ScalingMode, NormalizeScalingMode, "ScalingMode");
        WriteExistingOrDefault(target, Math.Clamp(p.Sharpness, 0, 10).ToString(), "Sharpness");

        WriteEnumIfChanged(target, p.CaptureApi, NormalizeCaptureApi, "CaptureApi");
        WriteSyncModeSafe(target, p.SyncMode);
        WriteExistingOrDefault(target, Math.Clamp(p.QueueTarget, 0, 2).ToString(), "QueueTarget");
        WriteExistingOrDefault(target, Math.Clamp(p.MaxFrameLatency, 1, 10).ToString(), "MaxFrameLatency");

        WriteExistingOrDefault(target, p.HdrSupport ? "true" : "false", "HdrSupport", "HDRSupport");
        WriteExistingOrDefault(target, p.GsyncSupport ? "true" : "false", "GsyncSupport", "GSyncSupport");
        WriteExistingOrDefault(target, p.DrawFps ? "true" : "false", "DrawFps", "DrawFPS");
        WriteExistingOrDefault(target, p.ClipCursor ? "true" : "false", "ClipCursor");
        WriteExistingOrDefault(target, p.MultiDisplayMode ? "true" : "false", "MultiDisplayMode");

        RepairSettingsDocument(doc);
        return actualTitle;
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

    /// <summary>
    /// 仅当逻辑值相对原 XML 发生真实变化时才覆写枚举节点，避免把小黄鸭原生的大小写或版本枚举名（如 LSFG31）改坏。
    /// </summary>
    private static void WriteEnumIfChanged(
        XElement profile,
        string normalizedValue,
        Func<string?, string> normalizer,
        params string[] candidateNames)
    {
        foreach (var name in candidateNames)
        {
            var el = profile.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, name, StringComparison.OrdinalIgnoreCase));
            if (el is not null)
            {
                if (string.Equals(normalizer(el.Value), normalizedValue, StringComparison.OrdinalIgnoreCase))
                    return;
                el.Value = normalizedValue;
                return;
            }
        }
        profile.Add(new XElement(candidateNames[0], normalizedValue));
    }

    /// <summary>
    /// 安全写入 &lt;SyncMode&gt;：Lossless Scaling 的 SyncModeEnum 严格区分大小写且不包含混合大小写的 "Default"。
    /// 当用户选择默认时移除无效节点（让 XmlSerializer 回退自身默认值）或保留小黄鸭原生写法；
    /// 仅当用户显式切换同步模式时才写入对应值，并沿用同配置已有的大小写风格。
    /// </summary>
    private static void WriteSyncModeSafe(XElement profile, string syncMode)
    {
        var normalized = NormalizeSyncMode(syncMode);
        var existingEl = profile.Elements()
            .FirstOrDefault(e => string.Equals(e.Name.LocalName, "SyncMode", StringComparison.OrdinalIgnoreCase));

        if (string.Equals(normalized, "Default", StringComparison.OrdinalIgnoreCase))
        {
            if (existingEl is null) return;
            var raw = existingEl.Value.Trim();
            if (IsCorruptedSyncModeValue(raw)
                || !string.Equals(NormalizeSyncMode(raw), "Default", StringComparison.OrdinalIgnoreCase))
            {
                existingEl.Remove();
            }
            return;
        }

        if (existingEl is not null)
        {
            var raw = existingEl.Value.Trim();
            if (!IsCorruptedSyncModeValue(raw)
                && string.Equals(NormalizeSyncMode(raw), normalized, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        var written = FormatSyncModeForXml(profile, existingEl?.Value, normalized);
        if (existingEl is not null) existingEl.Value = written;
        else profile.Add(new XElement("SyncMode", written));
    }

    private static string FormatSyncModeForXml(XElement profile, string? existingRaw, string normalized)
    {
        var existing = (existingRaw ?? "").Trim();
        var useUpper = existing.Length > 0 && existing == existing.ToUpperInvariant();
        if (!useUpper)
        {
            var modeEl = profile.Elements()
                .FirstOrDefault(e => string.Equals(e.Name.LocalName, "LSFG3Mode1", StringComparison.OrdinalIgnoreCase)
                                  || string.Equals(e.Name.LocalName, "LSFG4Mode1", StringComparison.OrdinalIgnoreCase));
            var modeVal = modeEl?.Value.Trim() ?? "";
            useUpper = modeVal.Length > 0 && modeVal == modeVal.ToUpperInvariant();
        }

        if (useUpper)
        {
            return normalized switch
            {
                "Off" => "OFF",
                "Vsync" => "VSYNC",
                "VsyncHalf" => "VSYNC_HALF",
                "VsyncThird" => "VSYNC_THIRD",
                "VsyncQuarter" => "VSYNC_QUARTER",
                _ => "OFF"
            };
        }
        return normalized;
    }

    private static bool IsCorruptedSyncModeValue(string? raw)
    {
        var text = (raw ?? "").Trim();
        // Lossless Scaling SyncModeEnum 确认拒绝 "Default"（精确大小写）以及空白值
        return text.Length == 0 || string.Equals(text, "Default", StringComparison.Ordinal);
    }

    /// <summary>
    /// 扫描并修复 Settings.xml 中会导致 Lossless Scaling XmlSerializer 启动报错的损坏 SyncMode 节点
    /// （例如旧版本写入的 &lt;SyncMode&gt;Default&lt;/SyncMode&gt;）。返回是否进行了修复。
    /// </summary>
    internal static bool RepairSettingsDocument(XDocument? doc)
    {
        var profiles = doc?.Root?.Element("GameProfiles")?.Elements("Profile");
        if (profiles is null) return false;
        var changed = false;
        foreach (var profile in profiles)
        {
            var syncNodes = profile.Elements()
                .Where(e => string.Equals(e.Name.LocalName, "SyncMode", StringComparison.OrdinalIgnoreCase))
                .ToList();
            foreach (var node in syncNodes)
            {
                if (IsCorruptedSyncModeValue(node.Value))
                {
                    node.Remove();
                    changed = true;
                }
            }
        }
        return changed;
    }

    /// <summary>
    /// 启动小黄鸭前自动检查并修复 %LOCALAPPDATA%\Lossless Scaling\Settings.xml 中的损坏 SyncMode 节点，
    /// 避免小黄鸭弹出 "The settings file is corrupted: 'Default' is not a valid value for SyncModeEnum."。
    /// </summary>
    internal static bool RepairSettingsXmlIfNeeded()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return false;
            var doc = XDocument.Load(SettingsPath);
            if (!RepairSettingsDocument(doc)) return false;
            SaveSettings(doc);
            DebugLog.Write("小黄鸭: 已自动修复 Settings.xml 中无效的 <SyncMode>Default</SyncMode> 节点");
            return true;
        }
        catch (Exception ex)
        {
            DebugLog.Write($"小黄鸭: 检查/修复 Settings.xml 失败：{ex.Message}");
            return false;
        }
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
        "VSYNCHALF" or "VSYNC_HALF" or "HALF" => "VsyncHalf",
        "VSYNCTHIRD" or "VSYNC_THIRD" or "THIRD" => "VsyncThird",
        "VSYNCQUARTER" or "VSYNC_QUARTER" or "QUARTER" => "VsyncQuarter",
        _ => "Default"
    };

    /// <summary>小黄鸭在 Settings.xml 中配置的缩放/插帧热键。</summary>
    internal readonly record struct ScaleHotkey(int Key, int Mods, bool FromSettings)
    {
        internal string Label => KeySendService.Describe(Key, Mods);
    }

    internal static ScaleHotkey DefaultScaleHotkey =>
        new(ScaleHotkeyKey, ScaleHotkeyMods, FromSettings: false);

    /// <summary>
    /// 从 %LOCALAPPDATA%\Lossless Scaling\Settings.xml 读取用户实际配置的缩放热键
    /// （&lt;Hotkey&gt; 与 &lt;HotkeyModifierKeys&gt;）；未配置或解析失败时回退默认 Ctrl+Alt+S。
    /// </summary>
    internal static ScaleHotkey ReadScaleHotkey()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return DefaultScaleHotkey;
            return ParseScaleHotkey(XDocument.Load(SettingsPath));
        }
        catch (Exception ex)
        {
            DebugLog.Write($"小黄鸭: 读取 Settings.xml 热键失败，回退默认热键：{ex.Message}");
            return DefaultScaleHotkey;
        }
    }

    internal static ScaleHotkey ParseScaleHotkey(XDocument? doc)
    {
        var root = doc?.Root;
        if (root is null) return DefaultScaleHotkey;
        var keyEl = FindRootElement(root, "Hotkey", "ScaleHotkey");
        var modsEl = FindRootElement(root, "HotkeyModifierKeys", "HotkeyModifiers");
        return ParseScaleHotkey(keyEl?.Value, modsEl?.Value, modsPresent: modsEl is not null);
    }

    internal static ScaleHotkey ParseScaleHotkey(string? keyRaw, string? modsRaw, bool modsPresent = true)
    {
        if (!TryParseSettingsKey(keyRaw, out var vk))
            return DefaultScaleHotkey;

        if (!modsPresent)
        {
            // Hotkey 有值但缺少 HotkeyModifierKeys 节点时按无修饰键处理（兼容单键热键）
            return new ScaleHotkey(vk, 0, FromSettings: true);
        }

        if (!TryParseSettingsModifiers(modsRaw, out var mods))
            return DefaultScaleHotkey;

        return new ScaleHotkey(vk, mods, FromSettings: true);
    }

    /// <summary>读取 Settings.xml 判断小黄鸭是否开启了"启动时最小化 / 最小化到托盘"（此时冷启动不会出现可见主窗口）。</summary>
    internal static bool StartsMinimizedInSettings()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return false;
            return ParseStartsMinimized(XDocument.Load(SettingsPath));
        }
        catch { return false; }
    }

    internal static bool ParseStartsMinimized(XDocument? doc)
    {
        var root = doc?.Root;
        if (root is null) return false;
        return ReadBool(root, false, "StartMinimized", "StartInTray", "MinimizeToTray");
    }

    /// <summary>检查当前生效配置在 Settings.xml 中是否显式把 FrameGeneration 设为了 Off。</summary>
    internal static bool IsFrameGenDisabledInSettings(string? profileTitle)
    {
        try
        {
            if (!File.Exists(SettingsPath)) return false;
            var (p, status) = ReadProfileParams(profileTitle);
            return status.Ok && status.FileExists
                && string.Equals(p.FrameGeneration, "Off", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static XElement? FindRootElement(XElement root, params string[] names)
    {
        foreach (var name in names)
        {
            var el = root.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, name, StringComparison.OrdinalIgnoreCase));
            if (el is not null) return el;
        }
        return null;
    }

    private static bool TryParseSettingsKey(string? raw, out int vk)
    {
        vk = 0;
        var text = (raw ?? "").Trim();
        if (text.Length == 0 || string.Equals(text, "None", StringComparison.OrdinalIgnoreCase))
            return false;

        var upper = text.ToUpperInvariant();
        if (upper.Length == 1)
        {
            var ch = upper[0];
            if (ch is (>= 'A' and <= 'Z') or (>= '0' and <= '9'))
            {
                vk = ch;
                return true;
            }
        }

        if (upper.Length == 2 && upper[0] == 'D' && upper[1] is >= '0' and <= '9')
        {
            vk = upper[1];
            return true;
        }

        if (upper.StartsWith('F') && upper.Length is 2 or 3
            && int.TryParse(upper[1..], out var fn) && fn is >= 1 and <= 24)
        {
            vk = 0x70 + fn - 1;
            return true;
        }

        if (upper.StartsWith("NUMPAD", StringComparison.Ordinal) && upper.Length == 7
            && upper[6] is >= '0' and <= '9')
        {
            vk = 0x60 + (upper[6] - '0');
            return true;
        }

        vk = upper switch
        {
            "SPACE" => 0x20,
            "TAB" => 0x09,
            "RETURN" or "ENTER" => 0x0D,
            "BACK" or "BACKSPACE" => 0x08,
            "ESCAPE" or "ESC" => 0x1B,
            "INSERT" or "INS" => 0x2D,
            "DELETE" or "DEL" => 0x2E,
            "HOME" => 0x24,
            "END" => 0x23,
            "PAGEUP" or "PRIOR" => 0x21,
            "PAGEDOWN" or "NEXT" => 0x22,
            "UP" => 0x26,
            "DOWN" => 0x28,
            "LEFT" => 0x25,
            "RIGHT" => 0x27,
            "PAUSE" => 0x13,
            "SCROLL" or "SCROLLLOCK" => 0x91,
            "PRINTSCREEN" or "SNAPSHOT" => 0x2C,
            "MULTIPLY" => 0x6A,
            "ADD" => 0x6B,
            "SUBTRACT" => 0x6D,
            "DECIMAL" => 0x6E,
            "DIVIDE" => 0x6F,
            "OEM3" or "OEMTILDE" => 0xC0,
            "OEMMINUS" => 0xBD,
            "OEMPLUS" => 0xBB,
            "OEM4" or "OEMOPENBRACKETS" => 0xDB,
            "OEM5" or "OEMPIPE" => 0xDC,
            "OEM6" or "OEMCLOSEBRACKETS" => 0xDD,
            "OEM1" or "OEMSEMICOLON" => 0xBA,
            "OEM7" or "OEMQUOTES" => 0xDE,
            "OEMCOMMA" => 0xBC,
            "OEMPERIOD" => 0xBE,
            "OEM2" or "OEMQUESTION" => 0xBF,
            _ => 0
        };
        if (vk != 0) return true;

        if (int.TryParse(upper, out var numeric) && numeric is > 0 and < 0xFF)
        {
            vk = numeric;
            return true;
        }
        return false;
    }

    private static bool TryParseSettingsModifiers(string? raw, out int mods)
    {
        mods = 0;
        var text = (raw ?? "").Trim();
        if (text.Length == 0) return true;

        var tokens = text.Split([' ', ',', '+', '|', '\t'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var token in tokens)
        {
            switch (token.ToUpperInvariant())
            {
                case "NONE":
                    break;
                case "CONTROL" or "CTRL" or "LCONTROLKEY" or "RCONTROLKEY" or "LEFTCTRL" or "RIGHTCTRL":
                    mods |= KeySendService.ModCtrl;
                    break;
                case "ALT" or "MENU" or "LMENU" or "RMENU" or "LEFTALT" or "RIGHTALT":
                    mods |= KeySendService.ModAlt;
                    break;
                case "SHIFT" or "LSHIFTKEY" or "RSHIFTKEY" or "LEFTSHIFT" or "RIGHTSHIFT":
                    mods |= KeySendService.ModShift;
                    break;
                case "WINDOWS" or "WIN" or "LWIN" or "RWIN":
                    mods |= KeySendService.ModWin;
                    break;
                default:
                    mods = 0;
                    return false;
            }
        }
        return true;
    }
}
