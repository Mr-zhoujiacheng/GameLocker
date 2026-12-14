using System.Globalization;
using System.Runtime.InteropServices;
using Interop.UIAutomationClient;

namespace GameLocker.Services;

internal static partial class TrainerValueEditor
{
    private const int UIA_ControlTypePropertyId = 30003;
    private const int UIA_EditControlTypeId = 50004;
    private const int UIA_SliderControlTypeId = 50015;
    private const int UIA_SpinnerControlTypeId = 50016;
    private const int UIA_TextControlTypeId = 50020;
    private const int UIA_CheckBoxControlTypeId = 50002;
    private const int UIA_ButtonControlTypeId = 50000;
    private const int UIA_ValuePatternId = 10002;
    private const int UIA_RangeValuePatternId = 10003;

    private sealed record UiaItem(
        IUIAutomationElement Element,
        string Value,
        string Caption,
        int X,
        int Y,
        bool IsRange);

    private sealed record WindowSnapshot(nint Hwnd, long ExStyle, Rect Bounds, bool WasVisible);

    static partial void TryReadUia(HashSet<int> pids, List<Field> fields)
    {
        try
        {
            var items = CollectUiaItems(pids, allowTempRealize: true);
            for (var i = 0; i < items.Count && fields.Count < 128; i++)
            {
                fields.Add(new(-(i + 1L), items[i].Value, items[i].Caption));
            }
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[修改器] UIA 扫描数值框失败：{ex.Message}");
        }
    }

    static partial void TryApplyUia(HashSet<int> pids, long id, decimal value, ref bool handled, ref string? error)
    {
        var index = (int)(-id - 1);
        if (index < 0) return;

        List<WindowSnapshot>? realized = null;
        try
        {
            var items = CollectUiaItems(pids, allowTempRealize: false);
            if (index >= items.Count)
            {
                realized = RealizeHiddenWindowsOffscreen(pids);
                if (realized.Count > 0)
                {
                    Thread.Sleep(90);
                    items = CollectUiaItems(pids, allowTempRealize: false);
                }
            }
            if (index >= items.Count)
            {
                error = "修改器数值控件已变化，请重新打开编辑";
                return;
            }

            var target = items[index];
            var ownerPid = target.Element.CurrentProcessId;
            if (!pids.Contains(ownerPid))
            {
                error = "修改器进程已变化，请重新打开编辑";
                return;
            }

            if (target.Element.GetCurrentPattern(UIA_ValuePatternId) is IUIAutomationValuePattern valPat
                && valPat.CurrentIsReadOnly == 0)
            {
                var current = valPat.CurrentValue?.Trim() ?? "";
                string suffix = "";
                if (current.Length > 0) TryExtractNumber(current, out _, out suffix);
                var formatted = value.ToString(CultureInfo.InvariantCulture);
                if (current.Contains(',')) formatted = formatted.Replace('.', ',');
                if (suffix.Length > 0) formatted += suffix;
                valPat.SetValue(formatted);
                handled = true;
                return;
            }

            if (target.Element.GetCurrentPattern(UIA_RangeValuePatternId) is IUIAutomationRangeValuePattern rangePat
                && rangePat.CurrentIsReadOnly == 0)
            {
                var clamped = Math.Clamp((double)value, rangePat.CurrentMinimum, rangePat.CurrentMaximum);
                rangePat.SetValue(clamped);
                handled = true;
                return;
            }

            error = "该数值控件当前不可写入";
        }
        catch (Exception ex)
        {
            error = $"写入修改器数值失败：{ex.Message}";
            DebugLog.Write($"[修改器] UIA 写入失败：{ex.Message}");
        }
        finally
        {
            RestoreRealizedWindows(realized);
        }
    }

    private static List<UiaItem> CollectUiaItems(HashSet<int> pids, bool allowTempRealize)
    {
        var roots = FindTopLevelWindows(pids);
        if (roots.Count == 0) return [];

        var items = ScanUiaRoots(roots);
        if (items.Count > 0 || !allowTempRealize) return items;

        // 许多 WPF / 现代 FLiNG 修改器在 SW_HIDE 状态下不会生成 UIA 可视树，
        // 这里将其以透明无焦点方式移到屏幕外短暂实现可视树后立即隐藏，屏幕完全不可见、不抢焦点。
        var realized = RealizeHiddenWindowsOffscreen(pids);
        if (realized.Count == 0) return items;
        try
        {
            Thread.Sleep(110);
            return ScanUiaRoots(FindTopLevelWindows(pids));
        }
        finally
        {
            RestoreRealizedWindows(realized);
        }
    }

    private static List<UiaItem> ScanUiaRoots(List<nint> roots)
    {
        var results = new List<UiaItem>();
        var automation = new CUIAutomation();
        var editCond = automation.CreatePropertyCondition(UIA_ControlTypePropertyId, UIA_EditControlTypeId);
        var spinnerCond = automation.CreatePropertyCondition(UIA_ControlTypePropertyId, UIA_SpinnerControlTypeId);
        var sliderCond = automation.CreatePropertyCondition(UIA_ControlTypePropertyId, UIA_SliderControlTypeId);
        var inputCond = automation.CreateOrCondition(automation.CreateOrCondition(editCond, spinnerCond), sliderCond);

        var textCond = automation.CreatePropertyCondition(UIA_ControlTypePropertyId, UIA_TextControlTypeId);
        var checkCond = automation.CreatePropertyCondition(UIA_ControlTypePropertyId, UIA_CheckBoxControlTypeId);
        var btnCond = automation.CreatePropertyCondition(UIA_ControlTypePropertyId, UIA_ButtonControlTypeId);
        var labelCond = automation.CreateOrCondition(automation.CreateOrCondition(textCond, checkCond), btnCond);

        foreach (var rootHwnd in roots)
        {
            IUIAutomationElement? root;
            try { root = automation.ElementFromHandle(rootHwnd); }
            catch { continue; }
            if (root is null) continue;

            var inputNodes = root.FindAll(TreeScope.TreeScope_Descendants, inputCond);
            if (inputNodes is null || inputNodes.Length == 0) continue;

            var labels = new List<(string Text, int X, int Y)>();
            try
            {
                var labelNodes = root.FindAll(TreeScope.TreeScope_Descendants, labelCond);
                if (labelNodes is not null)
                {
                    var count = Math.Min(labelNodes.Length, 400);
                    for (var i = 0; i < count; i++)
                    {
                        var el = labelNodes.GetElement(i);
                        var txt = el.CurrentName?.Trim();
                        if (string.IsNullOrWhiteSpace(txt) || txt.Length > 120) continue;
                        var r = el.CurrentBoundingRectangle;
                        if (r.right <= r.left && r.bottom <= r.top) continue;
                        labels.Add((txt, r.left, (r.top + r.bottom) / 2));
                    }
                }
            }
            catch { }

            var inputCount = Math.Min(inputNodes.Length, 128);
            for (var i = 0; i < inputCount; i++)
            {
                var el = inputNodes.GetElement(i);
                if (el.CurrentIsEnabled == 0 || el.CurrentIsPassword != 0) continue;

                string? valueText = null;
                var isRange = false;
                if (el.GetCurrentPattern(UIA_ValuePatternId) is IUIAutomationValuePattern valPat)
                {
                    if (valPat.CurrentIsReadOnly != 0) continue;
                    valueText = valPat.CurrentValue?.Trim() ?? "";
                }
                else if (el.GetCurrentPattern(UIA_RangeValuePatternId) is IUIAutomationRangeValuePattern rangePat)
                {
                    if (rangePat.CurrentIsReadOnly != 0) continue;
                    valueText = ((decimal)rangePat.CurrentValue).ToString("0.####", CultureInfo.InvariantCulture);
                    isRange = true;
                }
                else continue;

                var rect = el.CurrentBoundingRectangle;
                var x = rect.left;
                var y = (rect.top + rect.bottom) / 2;
                var h = Math.Max(18, rect.bottom - rect.top);
                var caption = el.CurrentName?.Trim() ?? "";
                if (caption.Length == 0 && labels.Count > 0)
                {
                    var tol = Math.Max(10, h / 2 + 6);
                    var row = labels.Where(l => l.X < x && Math.Abs(l.Y - y) <= tol)
                        .OrderBy(l => l.X).Select(l => l.Text).ToList();
                    if (row.Count == 0)
                    {
                        row = labels.Where(l => l.X > x && Math.Abs(l.Y - y) <= tol)
                            .OrderBy(l => l.X).Select(l => l.Text).ToList();
                    }
                    caption = string.Join(" ", row);
                }

                // 过滤搜索框等非数值输入（允许数字、带单位数字、或同行有明确标题的空输入框）
                if (valueText.Length > 0 && !TryExtractNumber(valueText, out _, out _))
                    continue;
                if (valueText.Length == 0 && caption.Length == 0)
                    continue;
                if (caption.Contains("search", StringComparison.OrdinalIgnoreCase)
                    || caption.Contains("搜索", StringComparison.Ordinal))
                    continue;

                results.Add(new UiaItem(el, valueText, caption, x, y, isRange));
            }
        }

        results.Sort((a, b) => a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X));
        return results;
    }

    private static List<nint> FindTopLevelWindows(HashSet<int> pids)
    {
        var list = new List<nint>();
        EnumWindows((hwnd, _) =>
        {
            if (Owned(hwnd, pids)) list.Add(hwnd);
            return true;
        }, 0);
        return list;
    }

    private static List<WindowSnapshot> RealizeHiddenWindowsOffscreen(HashSet<int> pids)
    {
        var snapshots = new List<WindowSnapshot>();
        foreach (var hwnd in FindTopLevelWindows(pids))
        {
            if (IsWindowVisibleUia(hwnd)) continue;
            if (!GetWindowRect(hwnd, out var bounds)) continue;
            var exStyle = GetWindowLongPtrUia(hwnd, -20).ToInt64();
            snapshots.Add(new WindowSnapshot(hwnd, exStyle, bounds, WasVisible: false));
            const long wsExTool = 0x80, wsExNoActivate = 0x08000000, wsExLayered = 0x80000, wsExApp = 0x40000;
            var hiddenEx = (exStyle | wsExTool | wsExNoActivate | wsExLayered) & ~wsExApp;
            SetWindowLongPtrUia(hwnd, -20, (nint)hiddenEx);
            SetLayeredWindowAttributesUia(hwnd, 0, 0, 0x02 /* LWA_ALPHA */);
            SetWindowPosUia(hwnd, 0, -32000, -32000, 0, 0, 0x0001 | 0x0004 | 0x0010 | 0x0040 /* NOSIZE|NOZORDER|NOACTIVATE|SHOWWINDOW */);
        }
        return snapshots;
    }

    private static void RestoreRealizedWindows(List<WindowSnapshot>? snapshots)
    {
        if (snapshots is null || snapshots.Count == 0) return;
        foreach (var snap in snapshots)
        {
            try
            {
                ShowWindowUia(snap.Hwnd, 0 /* SW_HIDE */);
                SetWindowPosUia(snap.Hwnd, 0, snap.Bounds.Left, snap.Bounds.Top, 0, 0, 0x0001 | 0x0004 | 0x0010);
                if ((snap.ExStyle & 0x80000) == 0)
                    SetWindowLongPtrUia(snap.Hwnd, -20, (nint)snap.ExStyle);
                else
                    SetLayeredWindowAttributesUia(snap.Hwnd, 0, 255, 0x02);
            }
            catch { }
        }
    }

    [DllImport("user32.dll", EntryPoint = "IsWindowVisible")]
    private static extern bool IsWindowVisibleUia(nint hwnd);

    [DllImport("user32.dll", EntryPoint = "ShowWindow")]
    private static extern bool ShowWindowUia(nint hwnd, int cmd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtrUia(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtrUia(nint hwnd, int index, nint value);

    [DllImport("user32.dll", EntryPoint = "SetLayeredWindowAttributes")]
    private static extern bool SetLayeredWindowAttributesUia(nint hwnd, uint crKey, byte alpha, uint flags);

    [DllImport("user32.dll", EntryPoint = "SetWindowPos")]
    private static extern bool SetWindowPosUia(nint hwnd, nint insertAfter, int x, int y, int cx, int cy, uint flags);
}
