using System.Runtime.InteropServices;
using GameLocker.Models;
using Windows.UI;

namespace GameLocker.Services;

internal sealed partial class OnScreenKeyboardWindow
{
    private enum KeyShape { Rounded, Chamfered, CutRight, Stepped }

    private readonly record struct KeyboardStyle(KeyShape Shape, double Radius, double PanelRadius, double Depth,
        string HeadingFont, string KeyFont)
    {
        internal static KeyboardStyle For(TileTheme theme) => theme switch
        {
            TileTheme.MechaWorkshop => new(KeyShape.Chamfered, 6, 11, 5, "Bahnschrift", "Bahnschrift"),
            TileTheme.WarmPaper => new(KeyShape.Rounded, 6, 12, 3, "KaiTi", "Georgia"),
            TileTheme.NightVoyage => new(KeyShape.Chamfered, 4, 7, 3, "Bahnschrift SemiCondensed", "Segoe UI"),
            TileTheme.SilverMist => new(KeyShape.Rounded, 11, 17, 2, "Segoe UI Semilight", "Segoe UI"),
            TileTheme.BlackGold => new(KeyShape.Rounded, 7, 12, 4, "SimSun", "Georgia"),
            TileTheme.PixelArcade => new(KeyShape.Stepped, 4, 6, 4, "Microsoft YaHei UI", "Consolas"),
            TileTheme.Cyberpunk => new(KeyShape.CutRight, 8, 13, 3, "Cascadia Mono", "Cascadia Mono"),
            TileTheme.PopComic => new(KeyShape.Rounded, 4, 6, 5, "Bahnschrift", "Bahnschrift"),
            TileTheme.RetroCrt => new(KeyShape.Rounded, 0, 0, 2, "Cascadia Mono", "Cascadia Mono"),
            TileTheme.CrimsonObsidian => new(KeyShape.Chamfered, 5, 9, 4, "Bahnschrift", "Bahnschrift"),
            TileTheme.AuroraEmerald => new(KeyShape.Rounded, 10, 16, 3, "Segoe UI Variable Display", "Segoe UI"),
            _ => new(KeyShape.Rounded, 10, 18, 2, "Microsoft YaHei UI", "Segoe UI")
        };
    }

    private readonly record struct KeyboardColors(int PanelTop, int PanelBottom, int Recess, int Edge,
        int Shadow, int Side, int KeyTop, int KeyBottom, int UtilityTop, int UtilityBottom, int Hover,
        int Accent, int AccentTop, int AccentBottom, int Ink, int AccentInk);

    private TileTheme _theme;
    private KeyboardStyle _style;
    private KeyboardColors _colors;
    private readonly Dictionary<int, IntPtr> _solidBrushes = [];
    private readonly TRIVERTEX[] _gradientVertices = new TRIVERTEX[2];
    private static readonly GRADIENT_RECT[] GradientMesh = [new() { UpperLeft = 0, LowerRight = 1 }];
    private IntPtr _fontHeading, _fontKey, _fontAction, _fontSmall, _iconPen, _accentIconPen;

    internal void ApplyTheme(AppSettings settings)
    {
        var theme = settings.EffectiveTileTheme;
        var colors = BuildColors(settings);
        if (_theme == theme && _colors == colors) return;
        _theme = theme;
        _style = KeyboardStyle.For(_theme);
        _colors = colors;
        DestroyResources();
        if (_visible) Invalidate();
    }

    private static KeyboardColors BuildColors(AppSettings settings)
    {
        var palette = LauncherAppearance.HomeHints(settings);
        var light = LauncherAppearance.UsesLightPages(settings.EffectiveTileTheme);
        var white = Microsoft.UI.Colors.White;
        var black = Microsoft.UI.Colors.Black;
        var ink = palette.Ink;
        var panelTop = Accessible(palette.Top);
        var panelBottom = Accessible(palette.Bottom);
        var recess = Accessible(Tint(black, panelBottom, light ? (byte)0x0C : (byte)0x39));
        var keyTop = Accessible(Tint(white, light ? palette.Top : palette.Keycap, 0x31));
        var keyBottom = Accessible(light ? Tint(palette.Keycap, palette.Top, 0x36) : Tint(panelBottom, palette.Keycap, 0x45));
        var accentInk = LauncherAppearance.PreferDarkInk(palette.Accent, panelBottom, black, 1) ? black : white;

        return new(
            ToColorRef(panelTop), ToColorRef(panelBottom), ToColorRef(recess),
            ToColorRef(LauncherAppearance.CompositeLayer(palette.Edge, panelBottom)),
            ToColorRef(Tint(black, panelBottom, light ? (byte)0x24 : (byte)0xA0)),
            ToColorRef(Tint(black, keyBottom, light ? (byte)0x32 : (byte)0x75)),
            ToColorRef(keyTop), ToColorRef(keyBottom),
            ToColorRef(Accessible(Tint(palette.Accent, keyTop, 0x22))),
            ToColorRef(Accessible(Tint(palette.Accent, keyBottom, 0x1C))),
            ToColorRef(Accessible(Tint(palette.Accent, keyTop, 0x38))),
            ToColorRef(palette.Accent),
            ToColorRef(LauncherAppearance.EnsureTextContrast(Tint(white, palette.Accent, 0x18), accentInk)),
            ToColorRef(LauncherAppearance.EnsureTextContrast(Tint(black, palette.Accent, 0x20), accentInk)),
            ToColorRef(ink), ToColorRef(accentInk));

        Color Accessible(Color color) => LauncherAppearance.EnsureTextContrast(color, ink);
        static Color Tint(Color tint, Color surface, byte alpha) =>
            LauncherAppearance.CompositeLayer(Color.FromArgb(alpha, tint.R, tint.G, tint.B), surface);
    }

    private void RecreateBackBuffer()
    {
        DestroyBackBuffer();
        var screen = GetDC(IntPtr.Zero);
        _memDc = CreateCompatibleDC(screen);
        _memBitmap = CreateCompatibleBitmap(screen, _width, _height);
        _oldBitmap = SelectObject(_memDc, _memBitmap);
        ReleaseDC(IntPtr.Zero, screen);
    }

    private void DestroyBackBuffer()
    {
        if (_memDc == IntPtr.Zero) return;
        if (_oldBitmap != IntPtr.Zero) SelectObject(_memDc, _oldBitmap);
        if (_memBitmap != IntPtr.Zero) DeleteObject(_memBitmap);
        DeleteDC(_memDc);
        _memDc = _memBitmap = _oldBitmap = IntPtr.Zero;
    }

    private void EnsureResources()
    {
        if (_fontKey != IntPtr.Zero) return;
        _fontHeading = MakeFont(19, 700, _style.HeadingFont);
        _fontKey = MakeFont(20, 600, _style.KeyFont);
        _fontAction = MakeFont(13, 600, "Microsoft YaHei UI");
        _fontSmall = MakeFont(11, 500, "Microsoft YaHei UI");
        var stroke = Math.Max(1, Px(1.6));
        _iconPen = CreatePen(0, stroke, _colors.Ink);
        _accentIconPen = CreatePen(0, stroke, _colors.AccentInk);
    }

    private IntPtr MakeFont(double size, int weight, string family) =>
        CreateFontW(-Px(size), 0, 0, 0, weight, 0, 0, 0, (uint)FontCharSet.Unicode, 0, 0, 0, 0, family);

    private void DestroyResources()
    {
        if (_memDc != IntPtr.Zero)
        {
            SelectObject(_memDc, GetStockObject(SYSTEM_FONT));
            SelectObject(_memDc, GetStockObject(NULL_BRUSH));
            SelectObject(_memDc, GetStockObject(NULL_PEN));
        }
        foreach (var handle in new[] { _fontHeading, _fontKey, _fontAction, _fontSmall, _iconPen, _accentIconPen })
            if (handle != IntPtr.Zero) DeleteObject(handle);
        foreach (var brush in _solidBrushes.Values) DeleteObject(brush);
        _solidBrushes.Clear();
        _fontHeading = _fontKey = _fontAction = _fontSmall = _iconPen = _accentIconPen = IntPtr.Zero;
    }

    private void RenderFrame()
    {
        EnsureResources();
        SetBkMode(_memDc, TRANSPARENT);
        DrawChassis();
        DrawInputHeader();

        var clip = SaveDC(_memDc);
        var bottom = _keysTop + _viewH;
        IntersectClipRect(_memDc, Pad, _keysTop, _width - Pad, bottom);
        foreach (var (label, top) in _keyGroups)
        {
            if (top + GroupTitleHeight <= _keysTop || top >= bottom) continue;
            var labelBox = Box(Pad + Px(2), top, Px(83), GroupTitleHeight - Px(3));
            DrawText(label, labelBox, _fontSmall, _colors.Ink);
            var lineLeft = Pad + Px(label.Length * 12 + 15);
            FillSolid(Box(lineLeft, top + Px(9), _width - Pad - lineLeft, Px(1)), _colors.Edge);
        }
        foreach (var key in _keys)
            if (key.Rect.Bottom > _keysTop && key.Rect.Top < bottom) DrawKey(key);
        RestoreDC(_memDc, clip);
        DrawScrollIndicator();
    }

    private void DrawChassis()
    {
        FillSolid(Box(0, 0, _width, _height), _colors.PanelBottom);
        var inset = Math.Max(1, Px(3));
        var frame = Box(inset, inset, _width - inset * 2, _height - inset * 2);
        DrawPlate(frame, _colors.PanelTop, _colors.PanelBottom, _colors.Edge, Px(_style.PanelRadius));
        if (_theme is TileTheme.NeonCyber or TileTheme.SilverMist or TileTheme.WarmPaper or TileTheme.PopComic or TileTheme.RetroCrt)
        {
            var inner = Inset(frame, Px(3), Px(3));
            FramePlate(inner, _colors.Edge, Px(_style.PanelRadius - 3));
        }

        var x = Pad + Px(11);
        var y = Pad + Px(1);
        switch (_theme)
        {
            case TileTheme.MechaWorkshop:
                FillSolid(Box(x, y, Px(27), Px(3)), _colors.Accent);
                FillSolid(Box(x + Px(31), y, Px(6), Px(3)), _colors.Edge);
                break;
            case TileTheme.NightVoyage:
                for (var i = 0; i < 3; i++) FillSolid(Box(x + Px(8 * i), y, Px(4), Px(2)), _colors.Accent);
                break;
            case TileTheme.PixelArcade:
                for (var i = 0; i < 3; i++) FillSolid(Box(x + Px(6 * i), y, Px(4), Px(4)), _colors.Accent);
                break;
            case TileTheme.Cyberpunk:
                FillSolid(Box(x, y, Px(31), Px(2)), _colors.Accent);
                FillSolid(Box(Px(5), Pad + HeaderHeight, Px(2), Px(42)), _colors.Accent);
                break;
            case TileTheme.BlackGold:
                FillSolid(Box(x, y, Px(66), Px(2)), _colors.Accent);
                break;
            case TileTheme.NeonCyber:
                FillSolid(Box(x, y, Px(42), Px(2)), _colors.Accent);
                break;
            case TileTheme.WarmPaper:
                FillSolid(Box(x, y, Px(28), Px(2)), _colors.Accent);
                break;
            case TileTheme.SilverMist:
                FillSolid(Box(x, y, Px(34), Px(2)), _colors.Accent);
                break;
            case TileTheme.PopComic:
                FillSolid(Box(x, y, Px(22), Px(4)), _colors.Accent);
                FillSolid(Box(x + Px(25), y, Px(14), Px(4)), ToColorRef(PopComicVisuals.PopYellow));
                FillSolid(Box(x + Px(42), y, Px(10), Px(4)), ToColorRef(PopComicVisuals.PopBlue));
                break;
            case TileTheme.RetroCrt:
                FillSolid(Box(x, y, Px(18), Px(2)), _colors.Accent);
                FillSolid(Box(x + Px(22), y, Px(6), Px(2)), _colors.Edge);
                FillSolid(Box(x + Px(31), y, Px(3), Px(2)), _colors.Accent);
                break;
            case TileTheme.CrimsonObsidian:
                FillSolid(Box(x, y, Px(32), Px(2)), _colors.Accent);
                FillSolid(Box(x + Px(36), y, Px(10), Px(2)), _colors.Edge);
                break;
            case TileTheme.AuroraEmerald:
                FillSolid(Box(x, y, Px(28), Px(2)), _colors.Accent);
                FillSolid(Box(x + Px(30), y, Px(22), Px(2)), ToColorRef(LauncherAppearance.AuroraCyan));
                break;
        }
    }

    private void DrawInputHeader()
    {
        var pad = Pad;
        var titleLeft = pad + Px(9);
        DrawText("屏幕键盘", Box(titleLeft, pad, Px(110), HeaderHeight), _fontHeading, _colors.Ink);
        var language = !_chinese ? "英文" : _mode switch
        {
            KeyboardMode.Wubi => "五笔",
            KeyboardMode.NineKey => "九键拼音",
            _ => "全键拼音"
        };
        var badgeWidth = Px(language.Length > 2 ? 68 : 46);
        var badge = Box(_closeKey.Rect.Left - badgeWidth - Px(8), pad + Px(8), badgeWidth, Px(23));
        DrawPlate(badge, _colors.UtilityTop, _colors.UtilityBottom, _colors.Edge, Px(_style.Radius));
        DrawText(language, badge, _fontSmall, _colors.Ink, DT_CENTER);
        DrawKey(_closeKey);

        var composition = _pinyin.Length > 0 ? _pinyin.ToString() : _chinese ? "输入编码" : "目标应用";
        DrawText(composition, Box(pad + Px(7), pad + HeaderHeight, _width - 2 * pad - Px(14), CompositionHeight),
            _fontAction, _colors.Ink);
        var tray = Box(pad, CandidateTop, _width - 2 * pad, CandidateHeight);
        DrawPlate(tray, _colors.Recess, _colors.Recess, _colors.Edge, Px(_style.Radius));
        if (_candHits.Count == 0)
        {
            var hint = !_chinese ? "点选目标输入框后直接输入" : _pinyin.Length == 0 ? "候选词会显示在这里" : "暂无匹配候选";
            DrawText(hint, Inset(tray, Px(7), 0), _fontSmall, _colors.Ink, DT_CENTER);
            return;
        }

        for (var i = 0; i < _candHits.Count; i++)
        {
            var (rect, text) = _candHits[i];
            var selected = i == 0 || i == _hoveredCandidate || i == _pressedCandidate;
            var pressed = i == _pressedCandidate;
            var fill = pressed ? _colors.AccentBottom : i == _hoveredCandidate ? _colors.Hover : _colors.UtilityTop;
            DrawPlate(rect, fill, fill, selected ? _colors.Accent : _colors.Edge, Px(_style.Radius - 2));
            DrawText(text, Inset(rect, Px(3), 0), _fontAction, pressed ? _colors.AccentInk : _colors.Ink, DT_CENTER);
        }
    }

    private void DrawKey(KeyDef key)
    {
        var pressed = ReferenceEquals(key, _pressed);
        var hovered = ReferenceEquals(key, _hovered);
        var toggled = key.Action switch
        {
            KeyAction.Chinese => _chinese,
            KeyAction.Caps => _caps,
            KeyAction.TogglePad => _fnPad,
            _ => false
        };
        var auxiliary = key.Action is not (KeyAction.Insert or KeyAction.NineDigit);
        var depth = key.Action == KeyAction.Close ? Px(2) : Px(_style.Depth);
        var radius = Px(_style.Radius);
        var border = hovered || toggled || pressed ? _colors.Accent : _colors.Edge;
        var top = pressed ? _colors.AccentBottom : hovered ? _colors.Hover : auxiliary ? _colors.UtilityTop : _colors.KeyTop;
        var bottom = pressed ? _colors.AccentBottom : auxiliary ? _colors.UtilityBottom : _colors.KeyBottom;

        var cell = key.Rect;
        if (!pressed)
        {
            var shadow = Box(cell.Left + Px(1), cell.Top + Px(2), cell.Right - cell.Left, cell.Bottom - cell.Top);
            DrawPlate(shadow, _colors.Shadow, _colors.Shadow, _colors.Shadow, radius);
            DrawPlate(cell, _colors.Side, _colors.Side, _colors.Side, radius);
        }
        var face = Box(cell.Left, cell.Top + (pressed ? depth : 0), cell.Right - cell.Left, cell.Bottom - cell.Top - depth);
        DrawPlate(face, top, bottom, border, radius);
        var ink = pressed ? _colors.AccentInk : _colors.Ink;

        if (key.Action is KeyAction.Close or KeyAction.Backspace)
        {
            DrawKeyIcon(face, key.Action, pressed);
            return;
        }
        if (toggled || key.Action == KeyAction.Enter)
            FillSolid(Box(face.Left + Px(5), face.Top + Px(4), Px(2), Px(9)), pressed ? ink : _colors.Accent);

        if (key.Action == KeyAction.NineDigit)
        {
            var split = face.Left + (face.Right - face.Left) * 2 / 5;
            DrawText(key.Digit.ToString(), Box(face.Left + Px(5), face.Top, split - face.Left, face.Bottom - face.Top),
                _fontKey, ink, DT_CENTER);
            DrawText(_caps && !_chinese ? key.Letters.ToUpperInvariant() : key.Letters,
                Inset(Box(split, face.Top, face.Right - split, face.Bottom - face.Top), Px(6), 0),
                _fontSmall, ink, DT_RIGHT);
            return;
        }
        var text = key.Action == KeyAction.Insert && _caps && char.IsLetter(key.Character)
            ? char.ToUpperInvariant(key.Character).ToString()
            : key.Action == KeyAction.Chinese ? (_chinese ? "中" : "英") : key.Label;
        DrawText(text, Inset(face, Px(4), 0), auxiliary ? _fontAction : _fontKey, ink, DT_CENTER);
    }

    private void DrawKeyIcon(RECT face, KeyAction action, bool pressed)
    {
        var x = (face.Left + face.Right) / 2;
        var y = (face.Top + face.Bottom) / 2;
        SelectObject(_memDc, pressed ? _accentIconPen : _iconPen);
        if (action == KeyAction.Backspace)
        {
            var w = Px(9);
            var h = Px(5);
            Line(x - w - h, y, x - w, y - h);
            Line(x - w, y - h, x + w, y - h);
            Line(x + w, y - h, x + w, y + h);
            Line(x + w, y + h, x - w, y + h);
            Line(x - w, y + h, x - w - h, y);
            x += Px(2);
        }
        var cross = Px(action == KeyAction.Close ? 5 : 3);
        Line(x - cross, y - cross, x + cross, y + cross);
        Line(x + cross, y - cross, x - cross, y + cross);
        SelectObject(_memDc, GetStockObject(NULL_PEN));
    }

    private void DrawScrollIndicator()
    {
        if (_viewH == 0 || _contentH <= _viewH) return;
        var width = Math.Min(_width - Pad * 2, Px(112));
        var track = Box((_width - width) / 2, _height - Px(10), width, Px(3));
        FillSolid(track, _colors.Edge);
        var thumbWidth = Math.Max(Px(18), width * _viewH / _contentH);
        var thumbOffset = (width - thumbWidth) * _scrollY / (_contentH - _viewH);
        FillSolid(Box(track.Left + thumbOffset, track.Top, thumbWidth, track.Bottom - track.Top), _colors.Accent);
    }

    private void DrawText(string text, RECT rect, IntPtr font, int color, int alignment = 0)
    {
        SelectObject(_memDc, font);
        SetTextColor(_memDc, color);
        DrawTextW(_memDc, text, -1, ref rect, alignment | DT_SINGLELINE | DT_VCENTER | DT_END_ELLIPSIS | DT_NOPREFIX);
    }

    private void DrawPlate(RECT rect, int top, int bottom, int border, int radius)
    {
        var region = CreatePlateRegion(rect, radius);
        if (region == IntPtr.Zero) return;
        try
        {
            if (top == bottom)
                FillRgn(_memDc, region, SolidBrush(top));
            else
            {
                var clip = SaveDC(_memDc);
                ExtSelectClipRgn(_memDc, region, RGN_AND);
                _gradientVertices[0] = GradientVertex(rect.Left, rect.Top, top);
                _gradientVertices[1] = GradientVertex(rect.Right, rect.Bottom, bottom);
                GradientFill(_memDc, _gradientVertices, 2, GradientMesh, 1, GRADIENT_FILL_RECT_V);
                RestoreDC(_memDc, clip);
            }
            if (top != border || bottom != border)
            {
                var stroke = Math.Max(1, Px(0.8));
                FrameRgn(_memDc, region, SolidBrush(border), stroke, stroke);
            }
        }
        finally { DeleteObject(region); }
    }

    private void FramePlate(RECT rect, int color, int radius)
    {
        var region = CreatePlateRegion(rect, radius);
        if (region == IntPtr.Zero) return;
        try { FrameRgn(_memDc, region, SolidBrush(color), 1, 1); }
        finally { DeleteObject(region); }
    }

    private IntPtr CreatePlateRegion(RECT rect, int radius)
    {
        var (l, t, r, b) = (rect.Left, rect.Top, rect.Right, rect.Bottom);
        if (r <= l || b <= t) return IntPtr.Zero;
        var corner = Math.Clamp(radius, 0, Math.Min(r - l, b - t) / 2);
        if (corner == 0) return CreateRectRgn(l, t, r, b);
        if (_style.Shape == KeyShape.Rounded) return CreateRoundRectRgn(l, t, r, b, corner * 2, corner * 2);
        var step = Math.Max(1, corner / 2);
        POINT[] points = _style.Shape switch
        {
            KeyShape.Stepped =>
            [
                Point(l + step, t), Point(r - step, t), Point(r - step, t + step), Point(r, t + step),
                Point(r, b - step), Point(r - step, b - step), Point(r - step, b), Point(l + step, b),
                Point(l + step, b - step), Point(l, b - step), Point(l, t + step), Point(l + step, t + step)
            ],
            KeyShape.CutRight => [Point(l, t), Point(r - corner, t), Point(r, t + corner), Point(r, b), Point(l + corner, b), Point(l, b - corner)],
            _ => [Point(l + corner, t), Point(r - corner, t), Point(r, t + corner), Point(r, b - corner),
                  Point(r - corner, b), Point(l + corner, b), Point(l, b - corner), Point(l, t + corner)]
        };
        return CreatePolygonRgn(points, points.Length, 1);
    }

    private IntPtr SolidBrush(int color)
    {
        if (!_solidBrushes.TryGetValue(color, out var brush))
            _solidBrushes[color] = brush = CreateSolidBrush(color);
        return brush;
    }

    private void FillSolid(RECT rect, int color)
    {
        if (rect.Right > rect.Left && rect.Bottom > rect.Top) FillRect(_memDc, ref rect, SolidBrush(color));
    }

    private void Line(int x1, int y1, int x2, int y2)
    {
        MoveToEx(_memDc, x1, y1, IntPtr.Zero);
        LineTo(_memDc, x2, y2);
    }

    private static POINT Point(int x, int y) => new() { X = x, Y = y };
    private static RECT Box(int x, int y, int width, int height) =>
        new() { Left = x, Top = y, Right = x + width, Bottom = y + height };
    private static RECT Inset(RECT rect, int x, int y) =>
        new() { Left = rect.Left + x, Top = rect.Top + y, Right = rect.Right - x, Bottom = rect.Bottom - y };

    private static TRIVERTEX GradientVertex(int x, int y, int color) =>
        new() { X = x, Y = y, Red = (ushort)((color & 255) << 8), Green = (ushort)(color & 0xFF00),
            Blue = (ushort)((color >> 8) & 0xFF00), Alpha = 0xFFFF };

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreatePolygonRgn([In] POINT[] points, int count, int mode);

    [DllImport("gdi32.dll")]
    private static extern bool FillRgn(IntPtr hdc, IntPtr region, IntPtr brush);

    [DllImport("gdi32.dll")]
    private static extern bool FrameRgn(IntPtr hdc, IntPtr region, IntPtr brush, int width, int height);
}
