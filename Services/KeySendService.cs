using System.Runtime.InteropServices;

namespace GameLocker.Services;

/// <summary>
/// 映射小组件的按键工具：键盘按键注入（SendInput，含 Ctrl/Shift/Alt/Win 组合）与按键显示名。
/// 手柄键无法向其它程序注入 XInput，改由调用方在本应用内派发（见 MainPage）。
/// </summary>
public static class KeySendService
{
    // ---- 修饰键位标志（存于 LaunchItem.MappingMods） ----
    public const int ModCtrl = 1;
    public const int ModShift = 2;
    public const int ModAlt = 4;
    public const int ModWin = 8;

    // 常用虚拟键码
    private const int VkShift = 0x10;
    private const int VkCtrl = 0x11;
    private const int VkAlt = 0x12;
    private const int VkWin = 0x5B;

    /// <summary>Insert 键：OptiScaler 默认用它呼出游戏内的设置菜单</summary>
    public const int VkInsert = 0x2D;

    // ---- 鼠标按键编码（存于 GamepadMapping.TargetMouse） ----
    public const int MouseLeft = 1;
    public const int MouseRight = 2;
    public const int MouseMiddle = 3;
    public const int MouseX1 = 4;      // 侧键 1（后退）
    public const int MouseX2 = 5;      // 侧键 2（前进）
    public const int MouseWheelUp = 6; // 滚轮上
    public const int MouseWheelDown = 7; // 滚轮下

    /// <summary>目标鼠标按键的显示名；未知返回"未设置"</summary>
    public static string MouseLabel(int button) => button switch
    {
        MouseLeft => "鼠标左键",
        MouseRight => "鼠标右键",
        MouseMiddle => "鼠标中键",
        MouseX1 => "鼠标侧键1",
        MouseX2 => "鼠标侧键2",
        MouseWheelUp => "滚轮上",
        MouseWheelDown => "滚轮下",
        _ => "未设置"
    };

    /// <summary>该虚拟键是否为修饰键（Ctrl/Shift/Alt/Win 左右皆算）</summary>
    public static bool IsModifier(int vk) =>
        vk is VkShift or VkCtrl or VkAlt or VkWin or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 or 0x5C;

    /// <summary>修饰键 → 修饰位标志；非修饰键返回 0</summary>
    public static int ModFlag(int vk) => vk switch
    {
        VkCtrl or 0xA2 or 0xA3 => ModCtrl,
        VkShift or 0xA0 or 0xA1 => ModShift,
        VkAlt or 0xA4 or 0xA5 => ModAlt,
        VkWin or 0x5C => ModWin,
        _ => 0
    };

    /// <summary>将左右修饰键归一化为标准修饰键虚拟键码（用于独立修饰键映射绑定）。</summary>
    public static int NormalizeStandaloneModifierVk(int vk) => vk switch
    {
        0xA0 or 0xA1 or VkShift => VkShift,
        0xA2 or 0xA3 or VkCtrl => VkCtrl,
        0xA4 or 0xA5 or VkAlt => VkAlt,
        0x5B or 0x5C => VkWin,
        _ => vk
    };

    /// <summary>
    /// 将字符（来自屏幕键盘 / 触控键盘 VK_PACKET）还原为标准虚拟键码与修饰键位。
    /// 避免 UNICODE 文本注入产生无法绑定的 VK_PACKET (0xE7)。
    /// </summary>
    public static bool TryMapCharToVirtualKey(char ch, out int vk, out int mods)
    {
        mods = 0;
        if (ch is >= 'a' and <= 'z') { vk = ch - 'a' + 0x41; return true; }
        if (ch is >= 'A' and <= 'Z') { vk = ch; return true; }
        if (ch is >= '0' and <= '9') { vk = ch; return true; }
        switch (ch)
        {
            case ' ': vk = 0x20; return true;
            case '\t': vk = 0x09; return true;
            case '\r':
            case '\n': vk = 0x0D; return true;
            case '\b': vk = 0x08; return true;
            case '.': vk = 0xBE; return true;
            case ',': vk = 0xBC; return true;
            case '-': vk = 0xBD; return true;
            case '=': vk = 0xBB; return true;
            case ';': vk = 0xBA; return true;
            case '/': vk = 0xBF; return true;
            case '`': vk = 0xC0; return true;
            case '[': vk = 0xDB; return true;
            case '\\': vk = 0xDC; return true;
            case ']': vk = 0xDD; return true;
            case '\'': vk = 0xDE; return true;
            case '!': vk = 0x31; mods = ModShift; return true;
            case '@': vk = 0x32; mods = ModShift; return true;
            case '#': vk = 0x33; mods = ModShift; return true;
            case '$': vk = 0x34; mods = ModShift; return true;
            case '%': vk = 0x35; mods = ModShift; return true;
            case '^': vk = 0x36; mods = ModShift; return true;
            case '&': vk = 0x37; mods = ModShift; return true;
            case '*': vk = 0x38; mods = ModShift; return true;
            case '(': vk = 0x39; mods = ModShift; return true;
            case ')': vk = 0x30; mods = ModShift; return true;
            case '_': vk = 0xBD; mods = ModShift; return true;
            case '+': vk = 0xBB; mods = ModShift; return true;
            case '{': vk = 0xDB; mods = ModShift; return true;
            case '}': vk = 0xDD; mods = ModShift; return true;
            case '|': vk = 0xDC; mods = ModShift; return true;
            case ':': vk = 0xBA; mods = ModShift; return true;
            case '"': vk = 0xDE; mods = ModShift; return true;
            case '<': vk = 0xBC; mods = ModShift; return true;
            case '>': vk = 0xBE; mods = ModShift; return true;
            case '?': vk = 0xBF; mods = ModShift; return true;
            case '~': vk = 0xC0; mods = ModShift; return true;
        }
        // 非美式布局兜底：尝试用当前键盘布局把 ASCII 字符映射回虚拟键码
        if (ch is >= '\x20' and <= '\x7E')
        {
            var packed = VkKeyScanW(ch);
            if (packed != -1)
            {
                var mappedVk = packed & 0xFF;
                if (mappedVk is > 0 and < 0xFF)
                {
                    var shiftState = (packed >> 8) & 0xFF;
                    if ((shiftState & 1) != 0) mods |= ModShift;
                    if ((shiftState & 2) != 0) mods |= ModCtrl;
                    if ((shiftState & 4) != 0) mods |= ModAlt;
                    vk = mappedVk;
                    return true;
                }
            }
        }
        vk = 0;
        return false;
    }

    /// <summary>
    /// 解析录制阶段收到的键盘事件虚拟键码（兼容中文输入法 VK_PROCESSKEY 0xE5 与触控键盘 VK_PACKET 0xE7）：
    /// - 遇到中文输入法吞键产生的 0xE5 时，通过硬件扫描码反查真实物理虚拟键码；
    /// - 遇到 UNICODE 注入的 0xE7 时，从 scanCode 中还原字符对应的标准虚拟键码；
    /// - 过滤无效键码与 WinUI XInput 虚拟手柄键 (0xC3..0xDA)。
    /// </summary>
    public static bool TryResolveCaptureKey(int rawVk, uint scanCode, bool isExtended, out int vk, out int extraMods)
    {
        extraMods = 0;
        if (rawVk == 0xE7) // VK_PACKET (触控键盘 / KEYEVENTF_UNICODE)
        {
            if (scanCode is > 0 and <= 0xFFFF && TryMapCharToVirtualKey((char)scanCode, out vk, out extraMods))
                return IsRecordableVirtualKey(vk);
            vk = 0;
            return false;
        }

        vk = rawVk;
        if (vk == 0xE5 && scanCode != 0) // VK_PROCESSKEY (中文拼音等 IME 处于开启状态)
        {
            vk = MapScanCodeToVirtualKey(scanCode, isExtended);
        }
        else if (vk is VkShift or VkCtrl or VkAlt && scanCode != 0)
        {
            // Raw Input 对 Shift/Ctrl/Alt 常报通用 0x10/0x11/0x12，通过扫描码区分左右或保留标准码
            var mapped = MapScanCodeToVirtualKey(scanCode, isExtended);
            if (mapped is > 0 and < 0xFF) vk = mapped;
        }

        if (!IsRecordableVirtualKey(vk))
        {
            vk = 0;
            return false;
        }
        return true;
    }

    /// <summary>该虚拟键码是否属于可录制的键盘键（排除 0、0xFF、IME 占位 0xE5、UNICODE 包 0xE7 与 WinUI 手柄虚拟键 0xC3..0xDA）。</summary>
    public static bool IsRecordableVirtualKey(int vk) =>
        vk is > 0 and < 0xFF and not 0xE5 and not 0xE7 and not (>= 0xC3 and <= 0xDA);

    private static int MapScanCodeToVirtualKey(uint scanCode, bool isExtended)
    {
        var sc = scanCode & 0xFF;
        if (sc == 0) return 0;
        if (isExtended)
        {
            var ext = sc switch
            {
                0x1C => 0x0D, // Numpad Enter → Enter
                0x1D => 0xA3, // RCtrl
                0x35 => 0x6F, // Numpad /
                0x37 => 0x2C, // PrintScreen
                0x38 => 0xA5, // RAlt
                0x47 => 0x24, // Home
                0x48 => 0x26, // Up
                0x49 => 0x21, // PageUp
                0x4B => 0x25, // Left
                0x4D => 0x27, // Right
                0x4F => 0x23, // End
                0x50 => 0x28, // Down
                0x51 => 0x22, // PageDown
                0x52 => 0x2D, // Insert
                0x53 => 0x2E, // Delete
                0x5B => 0x5B, // LWin
                0x5C => 0x5C, // RWin
                0x5D => 0x5D, // Apps/Menu
                _ => 0
            };
            if (ext != 0) return ext;
        }
        return (int)MapVirtualKeyW(sc, MAPVK_VSC_TO_VK_EX);
    }

    /// <summary>映射按键的显示名：优先手柄键，其次键盘键（含修饰键前缀），都没有则"未设置"</summary>
    public static string MappingLabel(int padFlags, int vk, int mods)
    {
        if (padFlags != 0) return GamepadService.Describe((GamepadButtons)padFlags);
        if (vk != 0) return Describe(vk, mods);
        return "未设置";
    }

    /// <summary>键盘按键显示名（"Ctrl+Shift+A" 形式；修饰键顺序 Ctrl/Shift/Alt/Win；独立修饰键不重复前缀）</summary>
    public static string Describe(int vk, int mods)
    {
        mods &= ~ModFlag(vk);
        var parts = new List<string>();
        if ((mods & ModCtrl) != 0) parts.Add("Ctrl");
        if ((mods & ModShift) != 0) parts.Add("Shift");
        if ((mods & ModAlt) != 0) parts.Add("Alt");
        if ((mods & ModWin) != 0) parts.Add("Win");
        parts.Add(VkName(vk));
        return string.Join("+", parts);
    }

    /// <summary>虚拟键码 → 可读名称</summary>
    public static string VkName(int vk)
    {
        if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();       // 0-9
        if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString();       // A-Z
        if (vk >= 0x60 && vk <= 0x69) return "小键盘" + (vk - 0x60);       // Numpad0-9
        if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x70 + 1);        // F1-F24
        return vk switch
        {
            0x08 => "Backspace",
            0x09 => "Tab",
            0x0D => "Enter",
            0x10 => "Shift",
            0x11 => "Ctrl",
            0x12 => "Alt",
            0x13 => "Pause",
            0x14 => "CapsLock",
            0x1B => "Esc",
            0x20 => "空格",
            0x21 => "PageUp",
            0x22 => "PageDown",
            0x23 => "End",
            0x24 => "Home",
            0x25 => "←",
            0x26 => "↑",
            0x27 => "→",
            0x28 => "↓",
            0x2C => "PrintScreen",
            0x2D => "Insert",
            0x2E => "Delete",
            0x5B => "Win",
            0x5C => "右Win",
            0x5D => "Menu",
            0x6A => "小键盘*",
            0x6B => "小键盘+",
            0x6D => "小键盘-",
            0x6E => "小键盘.",
            0x6F => "小键盘/",
            0x90 => "NumLock",
            0x91 => "ScrollLock",
            0xA0 => "左Shift",
            0xA1 => "右Shift",
            0xA2 => "左Ctrl",
            0xA3 => "右Ctrl",
            0xA4 => "左Alt",
            0xA5 => "右Alt",
            0xA6 => "浏览器后退",
            0xA7 => "浏览器前进",
            0xA8 => "刷新键",
            0xA9 => "停止键",
            0xAA => "搜索键",
            0xAB => "收藏键",
            0xAC => "主页键",
            0xAD => "静音键",
            0xAE => "音量-",
            0xAF => "音量+",
            0xB0 => "下一曲",
            0xB1 => "上一曲",
            0xB2 => "停止播放",
            0xB3 => "播放/暂停",
            0xB4 => "邮件键",
            0xB5 => "媒体键",
            0xB6 => "应用键1",
            0xB7 => "应用键2",
            0xBA => ";",
            0xBB => "=",
            0xBC => ",",
            0xBD => "-",
            0xBE => ".",
            0xBF => "/",
            0xC0 => "`",
            0xDB => "[",
            0xDC => "\\",
            0xDD => "]",
            0xDE => "'",
            _ => "VK 0x" + vk.ToString("X2")
        };
    }

    /// <summary>需要 EXTENDEDKEY 标记的按键（方向/编辑/Home 区与右侧 Ctrl/Alt、Win、小键盘除号等）</summary>
    private static bool IsExtended(int vk) => vk switch
    {
        0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28 or 0x2D or 0x2E => true, // PageUp/Down/End/Home/方向/Insert/Delete
        0x5B or 0x5C or 0x5D => true, // Win / Menu
        0x6F => true, // 小键盘除号
        0xA3 or 0xA5 => true, // 右 Ctrl / 右 Alt
        _ => false
    };

    private static ushort ScanCodeOf(int vk) => (ushort)(MapVirtualKeyW((uint)vk, 0) & 0xFF);

    /// <summary>
    /// 把键盘按键（含修饰键组合）注入到当前前台窗口。
    /// 调用前应先把 GameLocker 窗口收起，否则按键会落在自己身上。
    /// </summary>
    public static uint Send(int vk, int mods)
    {
        if (vk == 0) return 0;
        mods &= ~ModFlag(vk);

        var inputs = new List<INPUT>(8);
        void Key(int code, bool up, bool ext) => inputs.Add(new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = (ushort)code,
                    wScan = ScanCodeOf(code),
                    dwFlags = (uint)((up ? KEYEVENTF_KEYUP : 0) | (ext ? KEYEVENTF_EXTENDEDKEY : 0)),
                    time = 0,
                    dwExtraInfo = IntPtr.Zero
                }
            }
        });

        var ctrl = (mods & ModCtrl) != 0;
        var shift = (mods & ModShift) != 0;
        var alt = (mods & ModAlt) != 0;
        var win = (mods & ModWin) != 0;

        if (ctrl) Key(VkCtrl, false, false);
        if (shift) Key(VkShift, false, false);
        if (alt) Key(VkAlt, false, false);
        if (win) Key(VkWin, false, true);

        var ext = IsExtended(vk);
        Key(vk, false, ext);
        Key(vk, true, ext);

        if (win) Key(VkWin, true, true);
        if (alt) Key(VkAlt, true, false);
        if (shift) Key(VkShift, true, false);
        if (ctrl) Key(VkCtrl, true, false);

        var arr = inputs.ToArray();
        return SendInput((uint)arr.Length, arr, Marshal.SizeOf<INPUT>());
    }

    /// <summary>
    /// 按字符注入文本（KEYEVENTF_UNICODE）：直接把字符本身投递给前台窗口，
    /// 不受系统 CapsLock / Shift 状态影响，屏幕键盘用它输入字母、数字与符号。
    /// </summary>
    public static uint TypeChar(char ch)
    {
        if (ch == '\0') return 0;

        var inputs = new INPUT[2];
        inputs[0] = new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion
            {
                ki = new KEYBDINPUT { wVk = 0, wScan = ch, dwFlags = KEYEVENTF_UNICODE }
            }
        };
        inputs[1] = new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion
            {
                ki = new KEYBDINPUT { wVk = 0, wScan = ch, dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP }
            }
        };
        return SendInput(2, inputs, Marshal.SizeOf<INPUT>());
    }

    /// <summary>
    /// 与 <see cref="Send"/> 相同的组合键注入，但逐个事件发送、事件间隔约 30ms，
    /// 更接近真人按键节奏。部分游戏/工具（如小黄鸭）对整串瞬间注入的热键反应不稳定，
    /// 拉开间隔可显著提高命中率。
    /// </summary>
    public static async Task<uint> SendAsync(int vk, int mods)
    {
        if (vk == 0) return 0;
        mods &= ~ModFlag(vk);

        var ctrl = (mods & ModCtrl) != 0;
        var shift = (mods & ModShift) != 0;
        var alt = (mods & ModAlt) != 0;
        var win = (mods & ModWin) != 0;
        var ext = IsExtended(vk);

        var keys = new List<(int Code, bool Up, bool Ext)>(8);
        if (ctrl) keys.Add((VkCtrl, false, false));
        if (shift) keys.Add((VkShift, false, false));
        if (alt) keys.Add((VkAlt, false, false));
        if (win) keys.Add((VkWin, false, true));
        keys.Add((vk, false, ext));
        keys.Add((vk, true, ext));
        if (win) keys.Add((VkWin, true, true));
        if (alt) keys.Add((VkAlt, true, false));
        if (shift) keys.Add((VkShift, true, false));
        if (ctrl) keys.Add((VkCtrl, true, false));

        uint sent = 0;
        for (var i = 0; i < keys.Count; i++)
        {
            var (code, up, extended) = keys[i];
            sent += SendOne(code, up, extended);
            if (i < keys.Count - 1) await Task.Delay(30);
        }
        return sent;
    }

    /// <summary>注入单次按键事件，返回 SendInput 是否成功（1=成功）</summary>
    private static uint SendOne(int vk, bool up, bool ext)
    {
        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = (ushort)vk,
                    wScan = ScanCodeOf(vk),
                    dwFlags = (uint)((up ? KEYEVENTF_KEYUP : 0) | (ext ? KEYEVENTF_EXTENDEDKEY : 0)),
                    time = 0,
                    dwExtraInfo = IntPtr.Zero
                }
            }
        };
        return SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }

    /// <summary>向当前前台注入单键按下或松开状态（携带硬件扫描码，支持按住移动/冲刺/连射）。</summary>
    public static void SendKeyState(int vk, bool down)
    {
        if (vk <= 0 || vk >= 0xFF) return;
        SendKeyOnly(vk, up: !down, WindowFocusService.InjectMarker);
    }

    /// <summary>获取修饰键标志对应的标准虚拟键码序列。</summary>
    public static IEnumerable<int> ExpandModifierVks(int mods)
    {
        if ((mods & ModCtrl) != 0) yield return VkCtrl;
        if ((mods & ModShift) != 0) yield return VkShift;
        if ((mods & ModAlt) != 0) yield return VkAlt;
        if ((mods & ModWin) != 0) yield return VkWin;
    }

    /// <summary>
    /// 只注入一次按键按下或抬起（不配对），并带上标记值 dwExtraInfo。
    /// 供键盘钩子在"Win 键被吞掉后补发"时使用：标记让钩子能识别自己注入的事件并放行，避免自吞。
    /// </summary>
    public static void SendKeyOnly(int vk, bool up, IntPtr extraInfo)
    {
        if (vk == 0) return;
        var ext = IsExtended(vk);
        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = (ushort)vk,
                    wScan = ScanCodeOf(vk),
                    dwFlags = (uint)((up ? KEYEVENTF_KEYUP : 0) | (ext ? KEYEVENTF_EXTENDEDKEY : 0)),
                    time = 0,
                    dwExtraInfo = extraInfo
                }
            }
        };
        SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }

    /// <summary>
    /// 把鼠标按键（左/右/中/侧键/滚轮）注入到当前前台窗口（SendInput）。
    /// 与键盘一致：调用前应先把 GameLocker 窗口收起，否则事件会落在自己身上。
    /// </summary>
    public static void SendMouse(int button)
    {
        var inputs = new List<INPUT>(2);
        void M(uint flags, uint data) => inputs.Add(new INPUT
        {
            type = INPUT_MOUSE,
            U = new InputUnion
            {
                mi = new MOUSEINPUT
                {
                    dx = 0,
                    dy = 0,
                    mouseData = data,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero
                }
            }
        });

        switch (button)
        {
            case MouseLeft: M(MOUSEEVENTF_LEFTDOWN, 0); M(MOUSEEVENTF_LEFTUP, 0); break;
            case MouseRight: M(MOUSEEVENTF_RIGHTDOWN, 0); M(MOUSEEVENTF_RIGHTUP, 0); break;
            case MouseMiddle: M(MOUSEEVENTF_MIDDLEDOWN, 0); M(MOUSEEVENTF_MIDDLEUP, 0); break;
            case MouseX1: M(MOUSEEVENTF_XDOWN, XBUTTON1); M(MOUSEEVENTF_XUP, XBUTTON1); break;
            case MouseX2: M(MOUSEEVENTF_XDOWN, XBUTTON2); M(MOUSEEVENTF_XUP, XBUTTON2); break;
            case MouseWheelUp: M(MOUSEEVENTF_WHEEL, WHEEL_DELTA); break;
            case MouseWheelDown: M(MOUSEEVENTF_WHEEL, unchecked((uint)-WHEEL_DELTA)); break;
            default: return;
        }

        var arr = inputs.ToArray();
        SendInput((uint)arr.Length, arr, Marshal.SizeOf<INPUT>());
    }

    /// <summary>向当前前台注入鼠标按键按下或松开状态（支持长按瞄准、蓄力、连射与拖拽）。</summary>
    public static void SendMouseButtonState(int button, bool down)
    {
        uint flags;
        uint data = 0;
        switch (button)
        {
            case MouseLeft: flags = down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP; break;
            case MouseRight: flags = down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP; break;
            case MouseMiddle: flags = down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP; break;
            case MouseX1: flags = down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP; data = XBUTTON1; break;
            case MouseX2: flags = down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP; data = XBUTTON2; break;
            default: return;
        }
        var input = new INPUT
        {
            type = INPUT_MOUSE,
            U = new InputUnion
            {
                mi = new MOUSEINPUT { dx = 0, dy = 0, mouseData = data, dwFlags = flags, time = 0, dwExtraInfo = IntPtr.Zero }
            }
        };
        SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }

    // ---- SendInput P/Invoke ----

    private const uint INPUT_KEYBOARD = 1;
    private const uint INPUT_MOUSE = 0;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_UNICODE = 0x0004;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
    private const uint MOUSEEVENTF_XDOWN = 0x0080;
    private const uint MOUSEEVENTF_XUP = 0x0100;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;
    private const uint XBUTTON1 = 0x0001;
    private const uint XBUTTON2 = 0x0002;
    private const int WHEEL_DELTA = 120;

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    private const uint MAPVK_VSC_TO_VK_EX = 3;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

    [DllImport("user32.dll")]
    private static extern short VkKeyScanW(char ch);
}
