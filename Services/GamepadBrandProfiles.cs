namespace GameLocker.Services;

/// <summary>手柄映射图示支持的设备品牌档位（PC 通用 + 主流 Windows 掌机品牌）</summary>
public enum GamepadDiagramBrand
{
    GenericPc,
    Rog,
    MsiClaw,
    Gpd,
    OneXPlayer,
    LegionGo,
    Ayaneo,
    LegionGoS
}

/// <summary>图示上的单个交互热区定义（坐标基于各自品牌的逻辑画布尺寸）</summary>
internal readonly record struct GamepadZoneSpec(
    GamepadButtons Button,
    double X,
    double Y,
    double Width,
    double Height,
    string Label,
    bool Round,
    bool IsBackButton = false);

/// <summary>各品牌掌机 / PC 通用手柄的图示底图、按键热区坐标与背键命名配置</summary>
internal static class GamepadBrandProfiles
{
    internal sealed record BrandInfo(
        GamepadDiagramBrand Brand,
        string Key,
        string DisplayName,
        string AssetUri,
        double BaseImageWidth,
        double BaseImageHeight,
        double CanvasWidth,
        double CanvasHeight,
        bool HasFourBackButtons,
        GamepadZoneSpec[] Zones);

    /// <summary>PC 通用手柄（沿用 Assets/gamepad-base.png 460×311.6 底图 + 底部左右背键翼区）</summary>
    internal const double PcBaseImageWidth = 460;
    internal const double PcBaseImageHeight = 311.6;

    /// <summary>所有品牌掌机底图均按 460×296 逻辑画布（2x 920×592 4x 超采样 PNG）绘制</summary>
    internal const double HandheldCanvasWidth = 460;
    internal const double HandheldCanvasHeight = 296;

    private static readonly GamepadZoneSpec[] GenericPcZones =
    [
        new(GamepadButtons.LeftTrigger,   71.75, 3.60, 65.8, 30.0, "LT", false),
        new(GamepadButtons.RightTrigger,  324.35, 3.60, 65.8, 30.0, "RT", false),
        new(GamepadButtons.LeftShoulder,  58.31, 37.61, 86.8, 36.0, "LB", false),
        new(GamepadButtons.RightShoulder, 316.79, 37.61, 86.8, 36.0, "RB", false),
        new(GamepadButtons.Guide,         209.90, 60.10, 40.0, 40.0, "", true),
        new(GamepadButtons.View,          180.61, 123.75, 23.7, 23.4, "Select", true),
        new(GamepadButtons.Menu,          251.47, 123.75, 23.7, 23.4, "Start", true),
        new(GamepadButtons.LeftThumb,     74.13, 105.28, 61.1, 60.3, "L3", true),
        new(GamepadButtons.RightThumb,    257.42, 175.28, 67.2, 66.4, "R3", true),
        new(GamepadButtons.DPadUp,        156.50, 173.00, 24.0, 28.0, "▲", false),
        new(GamepadButtons.DPadDown,      156.50, 217.00, 24.0, 28.0, "▼", false),
        new(GamepadButtons.DPadLeft,      132.50, 197.00, 28.0, 24.0, "◀", false),
        new(GamepadButtons.DPadRight,     176.50, 197.00, 28.0, 24.0, "▶", false),
        new(GamepadButtons.Y,             342.20, 93.18, 33.2, 32.8, "Y", true),
        new(GamepadButtons.B,             373.00, 120.57, 33.2, 32.8, "B", true),
        new(GamepadButtons.A,             342.20, 151.01, 33.2, 32.8, "A", true),
        new(GamepadButtons.X,             311.39, 120.57, 33.2, 32.8, "X", true),
        new(GamepadButtons.BackLeft,      88.0, 316.0, 82.0, 28.0, "L4", false, IsBackButton: true),
        new(GamepadButtons.BackRight,     290.0, 316.0, 82.0, 28.0, "R4", false, IsBackButton: true),
    ];

    private static GamepadZoneSpec[] BuildHandheldZones(
        double ltX, double ltY, double ltW, double ltH,
        double lbX, double lbY, double lbW, double lbH,
        double viewX, double viewY,
        double menuX, double menuY,
        double guideY,
        double stickLeftCx, double stickLeftCy,
        double stickRightCx, double stickRightCy,
        double stickSize,
        double dpadCx, double dpadCy,
        double dpadArmW, double dpadArmH, double dpadGap,
        double abxyCx, double abxyCy,
        double faceSize, double faceStep,
        string backLeftLabel,
        string backRightLabel,
        string? backLeft2Label = null,
        string? backRight2Label = null)
    {
        var list = new List<GamepadZoneSpec>
        {
            new(GamepadButtons.LeftTrigger,   ltX, ltY, ltW, ltH, "LT", false),
            new(GamepadButtons.RightTrigger,  HandheldCanvasWidth - ltX - ltW, ltY, ltW, ltH, "RT", false),
            new(GamepadButtons.LeftShoulder,  lbX, lbY, lbW, lbH, "LB", false),
            new(GamepadButtons.RightShoulder, HandheldCanvasWidth - lbX - lbW, lbY, lbW, lbH, "RB", false),
            new(GamepadButtons.Guide,         216, guideY, 28, 18, "⊞", false),
            new(GamepadButtons.View,          viewX, viewY, 20, 20, "Select", true),
            new(GamepadButtons.Menu,          menuX, menuY, 20, 20, "Start", true),
            new(GamepadButtons.LeftThumb,     stickLeftCx - stickSize / 2, stickLeftCy - stickSize / 2, stickSize, stickSize, "L3", true),
            new(GamepadButtons.RightThumb,    stickRightCx - stickSize / 2, stickRightCy - stickSize / 2, stickSize, stickSize, "R3", true),
            new(GamepadButtons.DPadUp,        dpadCx - dpadArmW / 2, dpadCy - dpadGap - dpadArmH, dpadArmW, dpadArmH, "▲", false),
            new(GamepadButtons.DPadDown,      dpadCx - dpadArmW / 2, dpadCy + dpadGap, dpadArmW, dpadArmH, "▼", false),
            new(GamepadButtons.DPadLeft,      dpadCx - dpadGap - dpadArmH, dpadCy - dpadArmW / 2, dpadArmH, dpadArmW, "◀", false),
            new(GamepadButtons.DPadRight,     dpadCx + dpadGap, dpadCy - dpadArmW / 2, dpadArmH, dpadArmW, "▶", false),
            new(GamepadButtons.Y,             abxyCx - faceSize / 2, abxyCy - faceStep - faceSize / 2, faceSize, faceSize, "Y", true),
            new(GamepadButtons.B,             abxyCx + faceStep - faceSize / 2, abxyCy - faceSize / 2, faceSize, faceSize, "B", true),
            new(GamepadButtons.A,             abxyCx - faceSize / 2, abxyCy + faceStep - faceSize / 2, faceSize, faceSize, "A", true),
            new(GamepadButtons.X,             abxyCx - faceStep - faceSize / 2, abxyCy - faceSize / 2, faceSize, faceSize, "X", true),
        };

        if (backLeft2Label is not null && backRight2Label is not null)
        {
            list.Add(new(GamepadButtons.BackLeft,   16, 254, 50, 26, backLeftLabel, false, IsBackButton: true));
            list.Add(new(GamepadButtons.BackLeft2,  70, 254, 50, 26, backLeft2Label, false, IsBackButton: true));
            list.Add(new(GamepadButtons.BackRight,  340, 254, 50, 26, backRightLabel, false, IsBackButton: true));
            list.Add(new(GamepadButtons.BackRight2, 394, 254, 50, 26, backRight2Label, false, IsBackButton: true));
        }
        else
        {
            list.Add(new(GamepadButtons.BackLeft,   44, 254, 76, 26, backLeftLabel, false, IsBackButton: true));
            list.Add(new(GamepadButtons.BackRight,  340, 254, 76, 26, backRightLabel, false, IsBackButton: true));
        }

        return [.. list];
    }

    private static readonly Dictionary<GamepadDiagramBrand, BrandInfo> Profiles = new()
    {
        [GamepadDiagramBrand.GenericPc] = new(
            GamepadDiagramBrand.GenericPc, "pc", "PC 通用手柄",
            "ms-appx:///Assets/gamepad-base.png",
            PcBaseImageWidth, PcBaseImageHeight, PcBaseImageWidth, 352, false, GenericPcZones),

        [GamepadDiagramBrand.Rog] = new(
            GamepadDiagramBrand.Rog, "rog", "ROG 掌机",
            "ms-appx:///Assets/gamepad-rog.png",
            HandheldCanvasWidth, HandheldCanvasHeight, HandheldCanvasWidth, HandheldCanvasHeight, false,
            BuildHandheldZones(
                ltX: 48, ltY: 17, ltW: 56, ltH: 19, lbX: 36, lbY: 37, lbW: 76, lbH: 19,
                viewX: 97, viewY: 78, menuX: 343, menuY: 78, guideY: 196,
                stickLeftCx: 56, stickLeftCy: 104, stickRightCx: 374, stickRightCy: 174, stickSize: 42,
                dpadCx: 84, dpadCy: 174, dpadArmW: 16, dpadArmH: 18, dpadGap: 6.0,
                abxyCx: 400, abxyCy: 106, faceSize: 23, faceStep: 21.0,
                backLeftLabel: "M2", backRightLabel: "M1")),

        [GamepadDiagramBrand.MsiClaw] = new(
            GamepadDiagramBrand.MsiClaw, "msi", "微星掌机",
            "ms-appx:///Assets/gamepad-msi.png",
            HandheldCanvasWidth, HandheldCanvasHeight, HandheldCanvasWidth, HandheldCanvasHeight, false,
            BuildHandheldZones(
                ltX: 50, ltY: 16, ltW: 56, ltH: 19, lbX: 38, lbY: 36, lbW: 76, lbH: 19,
                viewX: 103, viewY: 80, menuX: 337, menuY: 80, guideY: 198,
                stickLeftCx: 54, stickLeftCy: 106, stickRightCx: 376, stickRightCy: 176, stickSize: 42,
                dpadCx: 80, dpadCy: 178, dpadArmW: 16, dpadArmH: 18, dpadGap: 6.0,
                abxyCx: 402, abxyCy: 106, faceSize: 23, faceStep: 21.0,
                backLeftLabel: "M2", backRightLabel: "M1")),

        [GamepadDiagramBrand.Gpd] = new(
            GamepadDiagramBrand.Gpd, "gpd", "GPD 掌机",
            "ms-appx:///Assets/gamepad-gpd.png",
            HandheldCanvasWidth, HandheldCanvasHeight, HandheldCanvasWidth, HandheldCanvasHeight, false,
            BuildHandheldZones(
                ltX: 56, ltY: 22, ltW: 50, ltH: 18, lbX: 44, lbY: 40, lbW: 68, lbH: 18,
                viewX: 102, viewY: 130, menuX: 338, menuY: 130, guideY: 199,
                stickLeftCx: 66, stickLeftCy: 108, stickRightCx: 374, stickRightCy: 174, stickSize: 40,
                dpadCx: 84, dpadCy: 174, dpadArmW: 15, dpadArmH: 17, dpadGap: 5.5,
                abxyCx: 396, abxyCy: 108, faceSize: 22, faceStep: 20.0,
                backLeftLabel: "L4", backRightLabel: "R4")),

        [GamepadDiagramBrand.OneXPlayer] = new(
            GamepadDiagramBrand.OneXPlayer, "onex", "一号本掌机",
            "ms-appx:///Assets/gamepad-onex.png",
            HandheldCanvasWidth, HandheldCanvasHeight, HandheldCanvasWidth, HandheldCanvasHeight, false,
            BuildHandheldZones(
                ltX: 48, ltY: 22, ltW: 56, ltH: 19, lbX: 36, lbY: 42, lbW: 76, lbH: 19,
                viewX: 144, viewY: 193, menuX: 296, menuY: 193, guideY: 194,
                stickLeftCx: 58, stickLeftCy: 108, stickRightCx: 372, stickRightCy: 174, stickSize: 40,
                dpadCx: 82, dpadCy: 174, dpadArmW: 15, dpadArmH: 17, dpadGap: 5.5,
                abxyCx: 398, abxyCy: 108, faceSize: 22, faceStep: 20.0,
                backLeftLabel: "M1", backRightLabel: "M2")),

        [GamepadDiagramBrand.LegionGo] = new(
            GamepadDiagramBrand.LegionGo, "legion", "拯救者掌机",
            "ms-appx:///Assets/gamepad-legion.png",
            HandheldCanvasWidth, HandheldCanvasHeight, HandheldCanvasWidth, HandheldCanvasHeight, true,
            BuildHandheldZones(
                ltX: 32, ltY: 15, ltW: 56, ltH: 19, lbX: 20, lbY: 35, lbW: 76, lbH: 19,
                viewX: 150, viewY: 206, menuX: 290, menuY: 206, guideY: 207,
                stickLeftCx: 55, stickLeftCy: 100, stickRightCx: 404, stickRightCy: 162, stickSize: 38,
                dpadCx: 56, dpadCy: 168, dpadArmW: 15, dpadArmH: 16, dpadGap: 5.0,
                abxyCx: 404, abxyCy: 96, faceSize: 21, faceStep: 18.5,
                backLeftLabel: "Y1", backRightLabel: "Y3",
                backLeft2Label: "Y2", backRight2Label: "M3")),

        [GamepadDiagramBrand.LegionGoS] = new(
            GamepadDiagramBrand.LegionGoS, "legions", "拯救者掌机",
            "ms-appx:///Assets/gamepad-legions.png",
            HandheldCanvasWidth, HandheldCanvasHeight, HandheldCanvasWidth, HandheldCanvasHeight, false,
            BuildHandheldZones(
                ltX: 50, ltY: 17, ltW: 56, ltH: 19, lbX: 38, lbY: 37, lbW: 76, lbH: 19,
                viewX: 104, viewY: 74, menuX: 336, menuY: 74, guideY: 196,
                stickLeftCx: 54, stickLeftCy: 104, stickRightCx: 376, stickRightCy: 174, stickSize: 42,
                dpadCx: 80, dpadCy: 176, dpadArmW: 16, dpadArmH: 18, dpadGap: 6.0,
                abxyCx: 402, abxyCy: 104, faceSize: 23, faceStep: 21.0,
                backLeftLabel: "Y1", backRightLabel: "Y2")),

        [GamepadDiagramBrand.Ayaneo] = new(
            GamepadDiagramBrand.Ayaneo, "ayaneo", "AYANEO 掌机",
            "ms-appx:///Assets/gamepad-ayaneo.png",
            HandheldCanvasWidth, HandheldCanvasHeight, HandheldCanvasWidth, HandheldCanvasHeight, false,
            BuildHandheldZones(
                ltX: 52, ltY: 20, ltW: 54, ltH: 19, lbX: 40, lbY: 40, lbW: 72, lbH: 19,
                viewX: 138, viewY: 196, menuX: 302, menuY: 196, guideY: 197,
                stickLeftCx: 60, stickLeftCy: 108, stickRightCx: 372, stickRightCy: 176, stickSize: 42,
                dpadCx: 84, dpadCy: 176, dpadArmW: 16, dpadArmH: 18, dpadGap: 6.0,
                abxyCx: 398, abxyCy: 108, faceSize: 22, faceStep: 20.0,
                backLeftLabel: "LC", backRightLabel: "RC"))
    };

    internal static BrandInfo Get(GamepadDiagramBrand brand) =>
        Profiles.TryGetValue(brand, out var info) ? info : Profiles[GamepadDiagramBrand.GenericPc];

    /// <summary>根据硬件检测结果自动解析对应品牌图示；非掌机 PC 返回 PC 通用手柄。</summary>
    internal static GamepadDiagramBrand FromDetectedBrand(string? detectedBrand) => detectedBrand?.Trim() switch
    {
        "ROG" => GamepadDiagramBrand.Rog,
        "MSI Claw" => GamepadDiagramBrand.MsiClaw,
        "GPD" => GamepadDiagramBrand.Gpd,
        "一号本" => GamepadDiagramBrand.OneXPlayer,
        "拯救者" => GamepadDiagramBrand.LegionGo,
        "拯救者 Go S" => GamepadDiagramBrand.LegionGoS,
        "AYANEO" => GamepadDiagramBrand.Ayaneo,
        _ => GamepadDiagramBrand.GenericPc
    };

    /// <summary>按可选覆盖键解析；为空或未知时默认自动按本机掌机品牌识别。</summary>
    internal static GamepadDiagramBrand Resolve(string? configuredStyle, string? detectedBrand) =>
        configuredStyle?.Trim().ToLowerInvariant() switch
        {
            "pc" => GamepadDiagramBrand.GenericPc,
            "rog" => GamepadDiagramBrand.Rog,
            "msi" => GamepadDiagramBrand.MsiClaw,
            "gpd" => GamepadDiagramBrand.Gpd,
            "onex" => GamepadDiagramBrand.OneXPlayer,
            "legion" => GamepadDiagramBrand.LegionGo,
            "legions" => GamepadDiagramBrand.LegionGoS,
            "ayaneo" => GamepadDiagramBrand.Ayaneo,
            _ => FromDetectedBrand(detectedBrand)
        };

    /// <summary>默认始终按本机掌机硬件自动识别图示品牌（非掌机自动回退到 PC 通用手柄）。</summary>
    internal static GamepadDiagramBrand ResolveActive() =>
        FromDetectedBrand(HandheldButtonService.DetectedBrand);

    internal static string BackButtonShortLabel(GamepadDiagramBrand brand, GamepadButtons button) => (brand, button) switch
    {
        (GamepadDiagramBrand.Rog, GamepadButtons.BackLeft) => "M2",
        (GamepadDiagramBrand.Rog, GamepadButtons.BackRight) => "M1",
        (GamepadDiagramBrand.Rog, GamepadButtons.BackLeft2) => "M3",
        (GamepadDiagramBrand.Rog, GamepadButtons.BackRight2) => "M4",

        (GamepadDiagramBrand.MsiClaw, GamepadButtons.BackLeft) => "M2",
        (GamepadDiagramBrand.MsiClaw, GamepadButtons.BackRight) => "M1",
        (GamepadDiagramBrand.MsiClaw, GamepadButtons.BackLeft2) => "M3",
        (GamepadDiagramBrand.MsiClaw, GamepadButtons.BackRight2) => "M4",

        (GamepadDiagramBrand.OneXPlayer, GamepadButtons.BackLeft) => "M1",
        (GamepadDiagramBrand.OneXPlayer, GamepadButtons.BackRight) => "M2",
        (GamepadDiagramBrand.OneXPlayer, GamepadButtons.BackLeft2) => "M3",
        (GamepadDiagramBrand.OneXPlayer, GamepadButtons.BackRight2) => "M4",

        (GamepadDiagramBrand.LegionGoS, GamepadButtons.BackLeft) => "Y1",
        (GamepadDiagramBrand.LegionGoS, GamepadButtons.BackRight) => "Y2",
        (GamepadDiagramBrand.LegionGo, GamepadButtons.BackLeft) => "Y1",
        (GamepadDiagramBrand.LegionGo, GamepadButtons.BackLeft2) => "Y2",
        (GamepadDiagramBrand.LegionGo, GamepadButtons.BackRight) => "Y3",
        (GamepadDiagramBrand.LegionGo, GamepadButtons.BackRight2) => "M3",

        (GamepadDiagramBrand.Ayaneo, GamepadButtons.BackLeft) => "LC",
        (GamepadDiagramBrand.Ayaneo, GamepadButtons.BackRight) => "RC",
        (GamepadDiagramBrand.Ayaneo, GamepadButtons.BackLeft2) => "L4",
        (GamepadDiagramBrand.Ayaneo, GamepadButtons.BackRight2) => "R4",

        (_, GamepadButtons.BackLeft) => "L4",
        (_, GamepadButtons.BackRight) => "R4",
        (_, GamepadButtons.BackLeft2) => "L5",
        (_, GamepadButtons.BackRight2) => "R5",
        _ => ""
    };

    internal static string BackButtonLongLabel(GamepadDiagramBrand brand, GamepadButtons button)
    {
        var shortName = BackButtonShortLabel(brand, button);
        if (string.IsNullOrEmpty(shortName)) return "";
        var pos = (brand, button) switch
        {
            (GamepadDiagramBrand.LegionGo, GamepadButtons.BackLeft) => "左上背",
            (GamepadDiagramBrand.LegionGo, GamepadButtons.BackLeft2) => "左下背",
            (GamepadDiagramBrand.LegionGo, GamepadButtons.BackRight) => "右上背",
            (GamepadDiagramBrand.LegionGo, GamepadButtons.BackRight2) => "右下背",
            (_, GamepadButtons.BackLeft) => "左背键",
            (_, GamepadButtons.BackRight) => "右背键",
            (_, GamepadButtons.BackLeft2) => "左下背",
            (_, GamepadButtons.BackRight2) => "右下背",
            _ => "背键"
        };
        return $"{pos} {shortName}";
    }
}
