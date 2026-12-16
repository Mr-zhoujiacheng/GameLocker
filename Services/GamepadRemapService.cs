using GameLocker.Models;

namespace GameLocker.Services;

/// <summary>
/// 手柄映射服务：把「已开启」的手柄映射磁贴登记在内存（会话级，不写盘），
/// 订阅 GamepadService.ButtonDown（不经 @RoutingEnabled 门控），命中源手柄键即按目标类型派发——
/// 键盘/鼠标经 SendInput 注入前台程序（启动器隐藏到托盘、游戏在前台时同样生效）；
/// 手柄仅在本启动器前台时内部派发（Windows 无法向其它进程注入 XInput）。
/// 交互：A/点击=开关（Toggle），长按=关闭（Disable）。
/// </summary>
public static class GamepadRemapService
{
    private static readonly object Gate = new();
    private static readonly object HoldGate = new();

    /// <summary>已开启映射的磁贴（键=Target；会话级，退出启动器即失效）</summary>
    private static readonly Dictionary<string, LaunchItem> Enabled = [];

    private sealed record HoldEntry(GamepadButtons Source, MappingTargetKind Kind, int PrimaryCode, int Mods);
    private static readonly List<HoldEntry> Held = [];
    private static volatile bool _hasHeld;

    private static bool _subscribed;
    private sealed record LibraryMappings(GameLibraryEntry[] Games,
        Dictionary<Guid, GamepadMapping[]> ByGame, GamepadButtons Sources);

    private static volatile LibraryMappings _library = new([], [], GamepadButtons.None);

    internal static bool CanSendToGame(GamepadMapping mapping) =>
        mapping.Source != GamepadButtons.None && (mapping.TargetKind switch
        {
            MappingTargetKind.Key => mapping.TargetKey is > 0 and < 0xFF and not 0xE7,
            MappingTargetKind.Mouse => mapping.TargetMouse is >= KeySendService.MouseLeft and <= KeySendService.MouseWheelDown,
            _ => false
        });

    internal static void SetLibraryMappings(GameLibraryEntry[] games, IEnumerable<GameLibraryEntry> enabled)
    {
        var byGame = new Dictionary<Guid, GamepadMapping[]>();
        var sources = GamepadButtons.None;
        foreach (var game in enabled)
        {
            var mappings = game.Profile.Mappings.Where(CanSendToGame).DistinctBy(mapping => mapping.Source)
                .Select(mapping => mapping.Clone()).ToArray();
            if (mappings.Length == 0) continue;
            byGame.Add(game.Id, mappings);
            foreach (var mapping in mappings) sources |= mapping.Source;
        }
        _library = new(games, byGame, sources);
        ReleaseAllHeld();
        BackButtonDemandChanged?.Invoke();
    }

    /// <summary>开关状态变化（供磁贴刷新"映射开/关"显示；在 UI 线程触发）</summary>
    public static event Action? StateChanged;

    /// <summary>是否存在任一启用中的背键映射规则（用于按需启停掌机背键 HID / 键盘监听）</summary>
    internal static event Action? BackButtonDemandChanged;

    internal static GamepadButtons ActiveBackButtons
    {
        get
        {
            var sources = _library.Sources;
            lock (Gate)
            {
                foreach (var item in Enabled.Values)
                    foreach (var m in item.GamepadMappings) sources |= m.Source;
            }
            return sources & GamepadService.BackButtonMask;
        }
    }

    /// <summary>订阅手柄按下/抬起与前台变化事件（进程内仅需一次；由 MainWindow 启动时调用）</summary>
    public static void Init()
    {
        if (_subscribed) return;
        _subscribed = true;
        GamepadService.ButtonDown += OnButtonDown;
        GamepadService.ButtonUp += OnButtonUp;
        ForegroundWatcherService.ForegroundWindowChanged += ReleaseAllHeld;
    }

    public static bool IsEnabled(LaunchItem item)
    {
        lock (Gate) return Enabled.ContainsKey(item.Target);
    }

    /// <summary>A/点击：开/关切换</summary>
    public static void Toggle(LaunchItem item)
    {
        bool disabled;
        lock (Gate)
        {
            disabled = Enabled.Remove(item.Target);
            if (!disabled) Enabled[item.Target] = item;
        }
        if (disabled) ReleaseAllHeld();
        StateChanged?.Invoke();
        BackButtonDemandChanged?.Invoke();
    }

    /// <summary>开启映射（已开启则刷新登记的磁贴引用）</summary>
    public static void Enable(LaunchItem item)
    {
        lock (Gate) Enabled[item.Target] = item;
        StateChanged?.Invoke();
        BackButtonDemandChanged?.Invoke();
    }

    /// <summary>关闭映射（长按）</summary>
    public static void Disable(LaunchItem item)
    {
        bool removed;
        lock (Gate) removed = Enabled.Remove(item.Target);
        if (removed)
        {
            ReleaseAllHeld();
            StateChanged?.Invoke();
            BackButtonDemandChanged?.Invoke();
        }
    }

    /// <summary>磁贴重建/编辑保存后刷新登记的磁贴引用（编辑映射后立即生效，且保持开关状态）</summary>
    public static void Refresh(LaunchItem item)
    {
        bool active;
        lock (Gate)
        {
            active = Enabled.ContainsKey(item.Target);
            if (active) Enabled[item.Target] = item;
        }
        if (active) ReleaseAllHeld();
        BackButtonDemandChanged?.Invoke();
    }

    /// <summary>当前已开启映射的磁贴数量</summary>
    public static int EnabledCount
    {
        get { lock (Gate) return Enabled.Count; }
    }

    private static bool IsLauncherBlockingExternalInjection() =>
        ForegroundWatcherService.AutomaticPause is not null ||
        App.Main is { } main && (main.IsLauncherForeground || main.IsShown || main.OwnsPageGamepadInput);

    private static bool IsStrictSubset(GamepadButtons candidateSub, GamepadButtons candidateSup) =>
        candidateSub != GamepadButtons.None
        && candidateSub != candidateSup
        && (candidateSub & ~candidateSup) == GamepadButtons.None;

    /// <summary>立即释放所有由手柄映射按住的键盘键与鼠标键，杜绝切窗/呼出面板后卡键。</summary>
    internal static void ReleaseAllHeld()
    {
        if (!_hasHeld) return;
        lock (HoldGate)
        {
            ReleaseMatchingHoldsLocked(_ => true);
        }
    }

    private static void OnButtonUp(GamepadButtons released, GamepadButtons current)
    {
        if (!_hasHeld) return;
        lock (HoldGate)
        {
            ReleaseMatchingHoldsLocked(hold => (current & hold.Source) != hold.Source);
        }
    }

    /// <summary>手柄按下（轮询线程）→ 命中已开启映射的源按键即派发目标（支持组合键消歧与长按保持）</summary>
    private static void OnButtonDown(GamepadButtons pressed)
    {
        // 录入新来源时不执行旧规则，否则旧的手柄输出会一并被录入。
        if (App.Main?.IsMappingSourcePreview == true) return;
        var current = App.Main?.Gamepad.Current ?? pressed;
        var launcherForeground = App.Main?.IsLauncherForeground == true;
        var blockExternal = IsLauncherBlockingExternalInjection();
        var traceBack = DebugLog.Enabled && GamepadService.HasBackButton(pressed);

        List<(GamepadMapping Mapping, bool IsLibrary)> candidates = [];
        lock (Gate)
        {
            foreach (var item in Enabled.Values)
            {
                foreach (var m in item.GamepadMappings)
                {
                    if (m.Source == GamepadButtons.None) continue;
                    if ((pressed & m.Source) == GamepadButtons.None || (current & m.Source) != m.Source) continue;
                    candidates.Add((m, false));
                }
            }
        }

        // 启动器或侧边游戏卡包处于显示/接管手柄态时：不向背后游戏注入键鼠，仅处理启动器内部手柄目标
        if (blockExternal)
        {
            if (traceBack) DebugLog.Write("[背键] 启动器或卡包正在接管输入，暂停向游戏发送键鼠");
            ReleaseAllHeld();
            if (!launcherForeground || candidates.Count == 0) return;
            foreach (var (m, _) in candidates)
            {
                if (m.TargetKind == MappingTargetKind.Pad && m.TargetPad != GamepadButtons.None
                    && !candidates.Any(other => other.Mapping.TargetKind == MappingTargetKind.Pad && IsStrictSubset(m.Source, other.Mapping.Source)))
                {
                    App.Main?.DispatchGamepad(m.TargetPad);
                }
            }
            return;
        }

        // 每次按下时确认实际前台，避免切换游戏时沿用上一款游戏的配置
        var window = LaunchService.Foreground;
        var library = _library;
        if ((pressed & library.Sources) != GamepadButtons.None)
        {
            var game = LaunchService.MatchUniqueLibraryGame(library.Games, window);
            if (traceBack) DebugLog.Write($"[背键] 前台匹配游戏={game is not null} 游戏映射已启用={game is not null && library.ByGame.ContainsKey(game.Id)}");
            if (game is not null && library.ByGame.TryGetValue(game.Id, out var mappings))
            {
                foreach (var mapping in mappings)
                {
                    if ((pressed & mapping.Source) == GamepadButtons.None || (current & mapping.Source) != mapping.Source)
                        continue;
                    if (LaunchService.Foreground != window || !ReferenceEquals(library, _library)) break;
                    // 游戏专属映射覆盖同源或作为其子集的全局磁贴映射
                    candidates.RemoveAll(c => !c.IsLibrary && (c.Mapping.Source == mapping.Source || IsStrictSubset(c.Mapping.Source, mapping.Source)));
                    candidates.Add((mapping, true));
                }
            }
        }

        // 过滤仅适用于前台应用的键鼠输出，并按组合键优先消除同次按下的子集单键误触
        candidates.RemoveAll(c => c.Mapping.TargetKind == MappingTargetKind.Pad);
        if (candidates.Count == 0)
        {
            if (traceBack) DebugLog.Write("[背键] 未命中可用的键鼠规则，请检查映射开关、组合键和前台游戏");
            return;
        }

        var resolved = candidates
            .Where(c => !candidates.Any(other => IsStrictSubset(c.Mapping.Source, other.Mapping.Source)))
            .ToArray();

        foreach (var (mapping, isLibrary) in resolved)
        {
            if (IsLauncherBlockingExternalInjection() || (isLibrary && LaunchService.Foreground != window))
            {
                ReleaseAllHeld();
                break;
            }
            if (isLibrary && mapping.TargetKind == MappingTargetKind.Mouse && !LaunchService.IsPointerOverWindowOfProcess(window))
                continue;
            if (traceBack) DebugLog.Write($"[背键] 派发 {mapping.TargetKind} 来源={(isLibrary ? "游戏" : "组件")}");
            PressOrTriggerExternal(mapping);
        }
    }

    private static void PressOrTriggerExternal(GamepadMapping mapping)
    {
        switch (mapping.TargetKind)
        {
            case MappingTargetKind.Key when mapping.TargetKey is > 0 and < 0xFF and not 0xE7:
                var mods = mapping.TargetMods & ~KeySendService.ModFlag(mapping.TargetKey);
                lock (HoldGate)
                {
                    // 若新命中的是组合键（如 LB+A），先释放此前单按子集（如 LB）保持中的输出，避免串键
                    ReleaseMatchingHoldsLocked(h => IsStrictSubset(h.Source, mapping.Source));
                    if (Held.Any(h => h.Source == mapping.Source && h.Kind == MappingTargetKind.Key
                        && h.PrimaryCode == mapping.TargetKey && h.Mods == mods))
                        return;

                    foreach (var modVk in KeySendService.ExpandModifierVks(mods))
                    {
                        if (!IsVkHeldLocked(modVk))
                            KeySendService.SendKeyState(modVk, down: true);
                    }
                    var wasPrimaryHeld = IsVkHeldLocked(mapping.TargetKey);
                    Held.Add(new HoldEntry(mapping.Source, MappingTargetKind.Key, mapping.TargetKey, mods));
                    _hasHeld = true;
                    if (!wasPrimaryHeld)
                        KeySendService.SendKeyState(mapping.TargetKey, down: true);
                }
                break;

            case MappingTargetKind.Mouse when mapping.TargetMouse is >= KeySendService.MouseLeft and <= KeySendService.MouseWheelDown:
                if (mapping.TargetMouse is KeySendService.MouseWheelUp or KeySendService.MouseWheelDown)
                {
                    lock (HoldGate) ReleaseMatchingHoldsLocked(h => IsStrictSubset(h.Source, mapping.Source));
                    KeySendService.SendMouse(mapping.TargetMouse);
                    return;
                }
                lock (HoldGate)
                {
                    ReleaseMatchingHoldsLocked(h => IsStrictSubset(h.Source, mapping.Source));
                    if (Held.Any(h => h.Source == mapping.Source && h.Kind == MappingTargetKind.Mouse
                        && h.PrimaryCode == mapping.TargetMouse))
                        return;

                    var wasMouseHeld = Held.Any(h => h.Kind == MappingTargetKind.Mouse && h.PrimaryCode == mapping.TargetMouse);
                    Held.Add(new HoldEntry(mapping.Source, MappingTargetKind.Mouse, mapping.TargetMouse, 0));
                    _hasHeld = true;
                    if (!wasMouseHeld)
                        KeySendService.SendMouseButtonState(mapping.TargetMouse, down: true);
                }
                break;
        }
    }

    private static bool IsVkHeldLocked(int vk)
    {
        foreach (var h in Held)
        {
            if (h.Kind != MappingTargetKind.Key) continue;
            if (h.PrimaryCode == vk) return true;
            foreach (var modVk in KeySendService.ExpandModifierVks(h.Mods))
                if (modVk == vk) return true;
        }
        return false;
    }

    private static void ReleaseMatchingHoldsLocked(Predicate<HoldEntry> predicate)
    {
        if (Held.Count == 0)
        {
            _hasHeld = false;
            return;
        }

        List<HoldEntry>? removed = null;
        for (var i = Held.Count - 1; i >= 0; i--)
        {
            if (!predicate(Held[i])) continue;
            removed ??= [];
            removed.Add(Held[i]);
            Held.RemoveAt(i);
        }
        _hasHeld = Held.Count > 0;
        if (removed is null) return;

        foreach (var entry in removed)
        {
            if (entry.Kind == MappingTargetKind.Mouse)
            {
                if (!Held.Any(h => h.Kind == MappingTargetKind.Mouse && h.PrimaryCode == entry.PrimaryCode))
                    KeySendService.SendMouseButtonState(entry.PrimaryCode, down: false);
            }
            else if (entry.Kind == MappingTargetKind.Key)
            {
                if (!IsVkHeldLocked(entry.PrimaryCode))
                    KeySendService.SendKeyState(entry.PrimaryCode, down: false);
                var modVks = KeySendService.ExpandModifierVks(entry.Mods).ToArray();
                for (var m = modVks.Length - 1; m >= 0; m--)
                {
                    if (!IsVkHeldLocked(modVks[m]))
                        KeySendService.SendKeyState(modVks[m], down: false);
                }
            }
        }
    }
}
