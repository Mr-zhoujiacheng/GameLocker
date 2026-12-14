using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace GameLocker.Services;

// 操作已绑定修改器窗口（含子进程及 WPF/Delphi/WinForms/Win32 控件）公开的数值输入框，不需要激活或显示窗口。
internal static partial class TrainerValueEditor
{
    internal sealed record Field(long Id, string Value, string Caption);
    private sealed record Control(nint Handle, string Text, int X, int Y, int Height, bool IsEdit);

    internal static bool IsFixedAdd(string label) =>
        Regex.IsMatch(label, @"^\s*(?:add\s+|增加\s*)[+]?\d", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool IsEditableLabel(string label)
    {
        var lower = label.Trim().ToLowerInvariant();
        if (IsFixedAdd(lower)) return false;
        return lower.StartsWith("edit ") || lower.StartsWith("set ") || lower.StartsWith("add ")
            || lower.Contains("multiplier") || lower.Contains("编辑") || lower.Contains("倍率")
            || lower.StartsWith("设置") || lower.StartsWith("修改") || lower.Contains("速度");
    }

    internal static bool TryNumber(string? text, out decimal value) =>
        decimal.TryParse(text?.Trim().Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out value);

    /// <summary>支持带常见单位后缀（如 1.5x / 100% / ×2）的数值解析，保留原后缀供回写。</summary>
    internal static bool TryExtractNumber(string? text, out decimal value, out string suffix)
    {
        value = 0;
        suffix = "";
        if (string.IsNullOrWhiteSpace(text)) return false;
        var trimmed = text.Trim();
        if (TryNumber(trimmed, out value)) return true;
        if (trimmed.Length >= 2)
        {
            var last = trimmed[^1];
            if (last is 'x' or 'X' or '%' or '倍' && TryNumber(trimmed[..^1], out value))
            {
                suffix = last.ToString();
                return true;
            }
            var first = trimmed[0];
            if (first is 'x' or 'X' or '×' && TryNumber(trimmed[1..], out value))
                return true;
        }
        return false;
    }

    internal static int Match(IReadOnlyList<Field> fields, string key, string label, int ordinal, int expected,
        string? localizedLabel = null)
    {
        static string Clean(string text) => Regex.Replace(text.ToLowerInvariant().Replace("numpad", "num"), @"\s+", "");
        var name = Clean(label);
        var localName = string.IsNullOrWhiteSpace(localizedLabel) ? "" : Clean(localizedLabel);
        var hotkey = Clean(key);
        var matches = new List<int>();
        for (var i = 0; i < fields.Count; i++)
        {
            var caption = Clean(fields[i].Caption);
            if ((name.Length >= 3 && caption.Contains(name))
                || (localName.Length >= 2 && caption.Contains(localName))
                || (hotkey.Length > 0 && caption.StartsWith(hotkey)
                    && (caption.Length == hotkey.Length || !char.IsDigit(caption[hotkey.Length]))))
                matches.Add(i);
        }
        if (matches.Count == 1) return matches[0];
        if (matches.Count > 1) return -1;
        // 无文字标签的自绘窗口仅在数目吻合时按行顺序预选，用户可在确认前更正。
        if (fields.Count == expected && ordinal >= 0 && ordinal < expected) return ordinal;
        // 整个修改器只有唯一一个数值框且预期也为 1 项时直接选中
        if (fields.Count == 1 && expected <= 1) return 0;
        return -1;
    }

    internal static Field[] Read(int pid)
    {
        if (pid <= 0 || pid == Environment.ProcessId) return [];
        var pids = CollectProcessTree(pid);
        var fields = ReadWin32(pids);
        if (fields.Count == 0)
            TryReadUia(pids, fields);
        return fields.ToArray();
    }

    private static List<Field> ReadWin32(HashSet<int> pids)
    {
        var fields = new List<Field>();
        EnumWindows((root, rootArg) =>
        {
            if (!Owned(root, pids)) return true;
            var controls = new List<Control>();
            EnumChildWindows(root, (child, childArg) =>
            {
                if (!Owned(child, pids) || !GetWindowRect(child, out var rect)) return true;
                var cls = ClassName(child);
                var edit = IsEdit(cls);
                if (!edit && !IsLabel(cls)) return true;
                if (edit && !Writable(child)) return true;
                var text = TextOf(child);
                if (text is null) return true;
                if (edit)
                {
                    // 允许数值、带单位数值或空输入框（空输入框后续仅在同行有明确标签时保留）
                    if (text.Length == 0 || TryExtractNumber(text, out _, out _))
                        controls.Add(new(child, text, rect.Left, (rect.Top + rect.Bottom) / 2, Math.Max(16, rect.Bottom - rect.Top), true));
                }
                else if (text.Length > 0)
                {
                    controls.Add(new(child, text, rect.Left, (rect.Top + rect.Bottom) / 2, Math.Max(16, rect.Bottom - rect.Top), false));
                }
                return controls.Count < 512;
            }, 0);

            foreach (var edit in controls.Where(c => c.IsEdit).OrderBy(c => c.Y).ThenBy(c => c.X))
            {
                var tolerance = Math.Max(8, edit.Height / 2 + 4);
                var row = controls.Where(c => !c.IsEdit && c.X < edit.X && Math.Abs(c.Y - edit.Y) <= tolerance)
                    .OrderBy(c => c.X).Select(c => c.Text).ToList();
                // 某些修改器把标签放在输入框右侧
                if (row.Count == 0)
                {
                    row = controls.Where(c => !c.IsEdit && c.X > edit.X && Math.Abs(c.Y - edit.Y) <= tolerance)
                        .OrderBy(c => c.X).Select(c => c.Text).ToList();
                }
                var caption = string.Join(" ", row);
                if (edit.Text.Length == 0 && caption.Length == 0) continue;
                fields.Add(new(edit.Handle.ToInt64(), edit.Text, caption));
            }
            return fields.Count < 128;
        }, 0);
        return fields;
    }

    internal static Field[] Apply(int pid, long id, decimal value)
    {
        if (pid <= 0 || pid == Environment.ProcessId)
            throw new InvalidOperationException("修改器进程无效，请重新启动");
        var pids = CollectProcessTree(pid);

        if (id < 0)
        {
            var handled = false;
            string? error = null;
            TryApplyUia(pids, id, value, ref handled, ref error);
            if (!handled)
                throw new InvalidOperationException(error ?? "修改器数值控件已变化，请重新打开编辑");
            var uiaUpdated = Read(pid);
            var uiaField = uiaUpdated.FirstOrDefault(f => f.Id == id);
            if (uiaField is null || !TryExtractNumber(uiaField.Value, out var uiaActual, out _) || uiaActual != value)
                throw new InvalidOperationException("修改器回读数值不一致，未发送热键");
            return uiaUpdated;
        }

        // 再枚举一次以排除重启、窗口销毁或控件类型变化。只向这个进程树自己的数字框写十进制值。
        var handle = (nint)id;
        if (!ReadWin32(pids).Any(f => f.Id == id) || !Owned(handle, pids) || !IsEdit(ClassName(handle)) || !Writable(handle))
            throw new InvalidOperationException("数值框已经变化，请重新打开编辑");
        var current = TextOf(handle);
        string suffix = "";
        if (current is null || (current.Length > 0 && !TryExtractNumber(current, out _, out suffix)))
            throw new InvalidOperationException("无法读取修改器当前数值");
        var formatted = value.ToString(CultureInfo.InvariantCulture);
        if (current.Contains(',')) formatted = formatted.Replace('.', ',');
        if (suffix.Length > 0) formatted += suffix;
        if (SendMessageTimeoutW(handle, 0x000C, 0, formatted, 0x22, 300, out var result) == 0 || result == 0)
            throw new InvalidOperationException("修改器未接受数值，请检查权限或数值范围");

        // 通知父窗口 EN_CHANGE，让 Delphi / WinForms 绑定到 TextChanged 的修改器立刻同步内部数值
        var parent = GetParent(handle);
        if (parent != 0)
        {
            var ctrlId = GetDlgCtrlID(handle);
            var wParam = (nint)((0x0300 << 16) | (ctrlId & 0xFFFF));
            SendMessageTimeoutW(parent, 0x0111 /* WM_COMMAND */, wParam, handle, 0x22, 150, out _);
        }

        var updated = ReadWin32(pids);
        if (!TryExtractNumber(updated.FirstOrDefault(f => f.Id == id)?.Value, out var actual, out _) || actual != value)
            throw new InvalidOperationException("修改器回读数值不一致，未发送热键");
        return updated.ToArray();
    }

    internal static HashSet<int> CollectProcessTree(int rootPid)
    {
        var result = new HashSet<int> { rootPid };
        try
        {
            var snap = CreateToolhelp32Snapshot(0x00000002 /* TH32CS_SNAPPROCESS */, 0);
            if (snap == 0 || snap == -1) return result;
            try
            {
                var pairs = new List<(int Pid, int ParentPid)>();
                var entry = new ProcessEntry32 { dwSize = (uint)Marshal.SizeOf<ProcessEntry32>() };
                if (Process32FirstW(snap, ref entry))
                {
                    do
                    {
                        pairs.Add(((int)entry.th32ProcessID, (int)entry.th32ParentProcessID));
                    } while (Process32NextW(snap, ref entry));
                }
                var added = true;
                while (added)
                {
                    added = false;
                    foreach (var (child, parent) in pairs)
                    {
                        if (child > 4 && result.Contains(parent) && result.Add(child))
                            added = true;
                    }
                }
            }
            finally { CloseHandle(snap); }
        }
        catch { }
        return result;
    }

    static partial void TryReadUia(HashSet<int> pids, List<Field> fields);
    static partial void TryApplyUia(HashSet<int> pids, long id, decimal value, ref bool handled, ref string? error);

    private static bool Owned(nint hwnd, HashSet<int> pids) =>
        GetWindowThreadProcessId(hwnd, out var owner) != 0 && pids.Contains((int)owner);

    private static bool Writable(nint hwnd) => IsWindowEnabled(hwnd) && (GetWindowLongW(hwnd, -16) & 0x820) == 0;

    private static bool IsEdit(string cls) =>
        cls.Equals("Edit", StringComparison.OrdinalIgnoreCase)
        || cls.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase)
        || cls.StartsWith("WindowsForms10.EDIT.", StringComparison.OrdinalIgnoreCase)
        || cls.Equals("TEdit", StringComparison.OrdinalIgnoreCase)
        || cls.Equals("TSpinEdit", StringComparison.OrdinalIgnoreCase)
        || cls.Equals("TFloatSpinEdit", StringComparison.OrdinalIgnoreCase)
        || cls.Equals("TMaskEdit", StringComparison.OrdinalIgnoreCase)
        || cls.Equals("TNumEdit", StringComparison.OrdinalIgnoreCase)
        || cls.Equals("TNumberBox", StringComparison.OrdinalIgnoreCase)
        || cls.Equals("TAdvEdit", StringComparison.OrdinalIgnoreCase)
        || cls.Equals("TRzEdit", StringComparison.OrdinalIgnoreCase)
        || cls.Equals("TFlatEdit", StringComparison.OrdinalIgnoreCase)
        || cls.Equals("TJvSpinEdit", StringComparison.OrdinalIgnoreCase)
        || cls.Equals("TcxCustomInnerTextEdit", StringComparison.OrdinalIgnoreCase);

    private static bool IsLabel(string cls) =>
        cls.Equals("Static", StringComparison.OrdinalIgnoreCase)
        || cls.Equals("Button", StringComparison.OrdinalIgnoreCase)
        || cls.Equals("TStaticText", StringComparison.OrdinalIgnoreCase)
        || cls.Equals("TLabel", StringComparison.OrdinalIgnoreCase)
        || cls.Equals("TCheckBox", StringComparison.OrdinalIgnoreCase)
        || cls.Equals("TRadioButton", StringComparison.OrdinalIgnoreCase)
        || cls.Equals("TGroupBox", StringComparison.OrdinalIgnoreCase)
        || cls.StartsWith("WindowsForms10.STATIC.", StringComparison.OrdinalIgnoreCase)
        || cls.StartsWith("WindowsForms10.BUTTON.", StringComparison.OrdinalIgnoreCase);

    private static string ClassName(nint hwnd)
    {
        var name = new StringBuilder(128);
        GetClassNameW(hwnd, name, name.Capacity);
        return name.ToString();
    }

    private static string? TextOf(nint hwnd)
    {
        var text = new StringBuilder(160);
        return SendMessageTimeoutW(hwnd, 0x000D, text.Capacity, text, 0x22, 100, out _) != 0 ? text.ToString().Trim() : null;
    }

    private delegate bool EnumProc(nint hwnd, nint arg);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public nuint th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, nint arg);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint window, EnumProc callback, nint arg);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint window, int index);
    [DllImport("user32.dll")] private static extern nint GetParent(nint window);
    [DllImport("user32.dll")] private static extern int GetDlgCtrlID(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint window, StringBuilder text, int length);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint SendMessageTimeoutW(nint hwnd, uint msg, int count, StringBuilder text, uint flags, int timeout, out nint result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint SendMessageTimeoutW(nint hwnd, uint msg, int count, string text, uint flags, int timeout, out nint result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint SendMessageTimeoutW(nint hwnd, uint msg, nint wParam, nint lParam, uint flags, int timeout, out nint result);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(nint snapshot, ref ProcessEntry32 entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(nint snapshot, ref ProcessEntry32 entry);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
}
