using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace GameLocker.Services;

// 只操作已绑定修改器窗口公开的数值输入框，不需要激活或显示窗口。
internal static class TrainerValueEditor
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

    internal static int Match(IReadOnlyList<Field> fields, string key, string label, int ordinal, int expected)
    {
        static string Clean(string text) => Regex.Replace(text.ToLowerInvariant().Replace("numpad", "num"), @"\s+", "");
        var name = Clean(label);
        var hotkey = Clean(key);
        var matches = new List<int>();
        for (var i = 0; i < fields.Count; i++)
        {
            var caption = Clean(fields[i].Caption);
            if ((name.Length >= 3 && caption.Contains(name)) || (hotkey.Length > 0 && caption.StartsWith(hotkey)
                && (caption.Length == hotkey.Length || !char.IsDigit(caption[hotkey.Length])))) matches.Add(i);
        }
        if (matches.Count == 1) return matches[0];
        if (matches.Count > 1) return -1;
        // 无文字标签的自绘窗口仅在数目吻合时按行顺序预选，用户可在确认前更正。
        return fields.Count == expected && ordinal >= 0 && ordinal < expected ? ordinal : -1;
    }

    internal static Field[] Read(int pid)
    {
        if (pid <= 0 || pid == Environment.ProcessId) return [];
        var fields = new List<Field>();
        EnumWindows((root, rootArg) =>
        {
            if (!Owned(root, pid)) return true;
            var controls = new List<Control>();
            EnumChildWindows(root, (child, childArg) =>
            {
                if (!Owned(child, pid) || !GetWindowRect(child, out var rect)) return true;
                var cls = ClassName(child);
                var edit = IsEdit(cls);
                if (!edit && cls is not ("Static" or "Button")) return true;
                if (edit && !Writable(child)) return true;
                var text = TextOf(child);
                if (text != null && (edit ? TryNumber(text, out _) : text.Length > 0))
                    controls.Add(new(child, text, rect.Left, (rect.Top + rect.Bottom) / 2, rect.Bottom - rect.Top, edit));
                return controls.Count < 512;
            }, 0);
            foreach (var edit in controls.Where(c => c.IsEdit).OrderBy(c => c.Y).ThenBy(c => c.X))
            {
                var row = controls.Where(c => !c.IsEdit && c.X < edit.X && Math.Abs(c.Y - edit.Y) <= Math.Max(5, edit.Height / 2))
                    .OrderBy(c => c.X).Select(c => c.Text);
                fields.Add(new(edit.Handle.ToInt64(), edit.Text, string.Join(" ", row)));
            }
            return fields.Count < 128;
        }, 0);
        return fields.ToArray();
    }

    internal static Field[] Apply(int pid, long id, decimal value)
    {
        // 再枚举一次以排除重启、窗口销毁或控件类型变化。只向这个子进程自己的数字框写十进制值。
        var handle = (nint)id;
        if (!Read(pid).Any(f => f.Id == id) || !Owned(handle, pid) || !IsEdit(ClassName(handle)) || !Writable(handle))
            throw new InvalidOperationException("数值框已经变化，请重新打开编辑");
        var current = TextOf(handle);
        if (!TryNumber(current, out _)) throw new InvalidOperationException("无法读取修改器当前数值");
        var formatted = value.ToString(CultureInfo.InvariantCulture);
        if (current!.Contains(',')) formatted = formatted.Replace('.', ',');
        if (SendMessageTimeoutW(handle, 0x000C, 0, formatted, 0x22, 300, out var result) == 0 || result == 0)
            throw new InvalidOperationException("修改器未接受数值，请检查权限或数值范围");
        var updated = Read(pid);
        if (!TryNumber(updated.FirstOrDefault(f => f.Id == id)?.Value, out var actual) || actual != value)
            throw new InvalidOperationException("修改器回读数值不一致，未发送热键");
        return updated;
    }

    private static bool Owned(nint hwnd, int pid) => GetWindowThreadProcessId(hwnd, out var owner) != 0 && owner == pid;
    private static bool Writable(nint hwnd) => IsWindowEnabled(hwnd) && (GetWindowLongW(hwnd, -16) & 0x820) == 0;
    private static bool IsEdit(string cls) => cls.Equals("Edit", StringComparison.OrdinalIgnoreCase)
        || cls.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase)
        || cls.StartsWith("WindowsForms10.EDIT.", StringComparison.OrdinalIgnoreCase);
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
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, nint arg);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint window, EnumProc callback, nint arg);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint window, int index);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetClassNameW(nint window, StringBuilder text, int length);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern nint SendMessageTimeoutW(nint hwnd, uint msg, int count, StringBuilder text, uint flags, int timeout, out nint result);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern nint SendMessageTimeoutW(nint hwnd, uint msg, int count, string text, uint flags, int timeout, out nint result);
}
