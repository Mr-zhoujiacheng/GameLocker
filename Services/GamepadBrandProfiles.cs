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
        new(GamepadButtons.DPadUp,        154.71, 170.44, 27.7, 38.81, "↑", false),
        new(GamepadButtons.DPadDown,      154.71, 209.25, 27.7, 38.76, "↓", false),
        new(GamepadButtons.DPadLeft,      125.03, 194.10, 43.54, 30.3, "←", false),
        new(GamepadButtons.DPadRight,     168.57, 194.10, 43.54, 30.3, "→", false),
        new(GamepadButtons.Y,             342.20, 93.18, 33.2, 32.8, "Y", true),
        new(GamepadButtons.B,             373.00, 120.57, 33.2, 32.8, "B", true),
        new(GamepadButtons.A,             342.20, 151.01, 33.2, 32.8, "A", true),
        new(GamepadButtons.X,             311.39, 120.57, 33.2, 32.8, "X", true),
        new(GamepadButtons.BackLeft,      88.0, 316.0, 82.0, 28.0, "L4", false, IsBackButton: true),
        new(GamepadButtons.BackRight,     290.0, 316.0, 82.0, 28.0, "R4", false, IsBackButton: true),
    ];

    private static GamepadZoneSpec[] BuildHandheldZones(
        double viewX, double viewY,
        double menuX, double menuY,
        double stickLeftCx, double stickLeftCy,
        double stickRightCx, double stickRightCy,
        double dpadCx, double dpadCy,
        double abxyCx, double abxyCy,
        string backLeftLabel,
        string backRightLabel,
        string? backLeft2Label = null,
        string? backRight2Label = null)
    {
        var list = new List<GamepadZoneSpec>
        {
            new(GamepadButtons.LeftTrigger,   44, 10, 64, 22, "LT", false),
            new(GamepadButtons.RightTrigger,  352, 10, 64, 22, "RT", false),
            new(GamepadButtons.LeftShoulder,  36, 34, 78, 24, "LB", false),
            new(GamepadButtons.RightShoulder, 346, 34, 78, 24, "RB", false),
            new(GamepadButtons.Guide,         214, 196, 32, 22, "⊞", false),
            new(GamepadButtons.View,          viewX, viewY, 22, 22, "Select", true),
            new(GamepadButtons.Menu,          menuX, menuY, 22, 22, "Start", true),
            new(GamepadButtons.LeftThumb,     stickLeftCx - 24, stickLeftCy - 24, 48, 48, "L3", true),
            new(GamepadButtons.RightThumb,    stickRightCx - 24, stickRightCy - 24, 48, 48, "R3", true),
            new(GamepadButtons.DPadUp,        dpadCx - 10, dpadCy - 28, 20, 28, "↑", false),
            new(GamepadButtons.DPadDown,      dpadCx - 10, dpadCy,      20, 28, "↓", false),
            new(GamepadButtons.DPadLeft,      dpadCx - 32, dpadCy - 10, 32, 20, "←", false),
            new(GamepadButtons.DPadRight,     dpadCx,      dpadCy - 10, 32, 20, "→", false),
            new(GamepadButtons.Y,             abxyCx - 13, abxyCy - 38, 26, 26, "Y", true),
            new(GamepadButtons.B,             abxyCx + 13, abxyCy - 13, 26, 26, "B", true),
            new(GamepadButtons.A,             abxyCx - 13, abxyCy + 12, 26, 26, "A", true),
            new(GamepadButtons.X,             abxyCx - 39, abxyCy - 13, 26, 26, "X", true),
        };

        if (backLeft2Label is not null && backRight2Label is not null)
        {
            list.Add(new(GamepadButtons.BackLeft,   18, 254, 56, 28, backLeftLabel, false, IsBackButton: true));
            list.Add(new(GamepadButtons.BackLeft2,  84, 254, 56, 28, backLeft2Label, false, IsBackButton: true));
            list.Add(new(GamepadButtons.BackRight,  320, 254, 56, 28, backRightLabel, false, IsBackButton: true));
            list.Add(new(GamepadButtons.BackRight2, 386, 254, 56, 28, backRight2Label, false, IsBackButton: true));
        }
        else
        {
            list.Add(new(GamepadButtons.BackLeft,   44, 254, 78, 28, backLeftLabel, false, IsBackButton: true));
            list.Add(new(GamepadButtons.BackRight,  338, 254, 78, 28, backRightLabel, false, IsBackButton: true));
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
                viewX: 116, viewY: 76, menuX: 322, menuY: 76,
                stickLeftCx: 64, stickLeftCy: 104, stickRightCx: 372, stickRightCy: 180,
                dpadCx: 86, dpadCy: 174, abxyCx: 398, abxyCy: 104,
                backLeftLabel: "M2", backRightLabel: "M1")),

        [GamepadDiagramBrand.MsiClaw] = new(
            GamepadDiagramBrand.MsiClaw, "msi", "微星 MSI Claw",
            "ms-appx:///Assets/gamepad-msi.png",
            HandheldCanvasWidth, HandheldCanvasHeight, HandheldCanvasWidth, HandheldCanvasHeight, false,
            BuildHandheldZones(
                viewX: 116, viewY: 76, menuX: 322, menuY: 76,
                stickLeftCx: 64, stickLeftCy: 104, stickRightCx: 372, stickRightCy: 180,
                dpadCx: 86, dpadCy: 174, abxyCx: 398, abxyCy: 104,
                backLeftLabel: "M2", backRightLabel: "M1")),

        [GamepadDiagramBrand.Gpd] = new(
            GamepadDiagramBrand.Gpd, "gpd", "GPD 掌机",
            "ms-appx:///Assets/gamepad-gpd.png",
            HandheldCanvasWidth, HandheldCanvasHeight, HandheldCanvasWidth, HandheldCanvasHeight, false,
            BuildHandheldZones(
                viewX: 116, viewY: 114, menuX: 322, menuY: 114,
                stickLeftCx: 70, stickLeftCy: 106, stickRightCx: 370, stickRightCy: 178,
                dpadCx: 86, dpadCy: 174, abxyCx: 396, abxyCy: 104,
                backLeftLabel: "L4", backRightLabel: "R4")),

        [GamepadDiagramBrand.OneXPlayer] = new(
            GamepadDiagramBrand.OneXPlayer, "onex", "一号本 OneXPlayer",
            "ms-appx:///Assets/gamepad-onex.png",
            HandheldCanvasWidth, HandheldCanvasHeight, HandheldCanvasWidth, HandheldCanvasHeight, false,
            BuildHandheldZones(
                viewX: 146, viewY: 194, menuX: 292, menuY: 194,
                stickLeftCx: 62, stickLeftCy: 104, stickRightCx: 372, stickRightCy: 180,
                dpadCx: 84, dpadCy: 174, abxyCx: 398, abxyCy: 104,
                backLeftLabel: "M1", backRightLabel: "M2")),

        [GamepadDiagramBrand.LegionGo] = new(
            GamepadDiagramBrand.LegionGo, "legion", "拯救者 Legion Go",
            "ms-appx:///Assets/gamepad-legion.png",
            HandheldCanvasWidth, HandheldCanvasHeight, HandheldCanvasWidth, HandheldCanvasHeight, true,
            BuildHandheldZones(
                viewX: 152, viewY: 196, menuX: 286, menuY: 196,
                stickLeftCx: 58, stickLeftCy: 102, stickRightCx: 376, stickRightCy: 178,
                dpadCx: 76, dpadCy: 174, abxyCx: 400, abxyCy: 104,
                backLeftLabel: "Y1", backRightLabel: "Y3",
                backLeft2Label: "Y2", backRight2Label: "M3")),

        [GamepadDiagramBrand.LegionGoS] = new(
            GamepadDiagramBrand.LegionGoS, "legions", "拯救者 Legion Go S",
            "ms-appx:///Assets/gamepad-legion.png",
            HandheldCanvasWidth, HandheldCanvasHeight, HandheldCanvasWidth, HandheldCanvasHeight, false,
            BuildHandheldZones(
                viewX: 152, viewY: 196, menuX: 286, menuY: 196,
                stickLeftCx: 58, stickLeftCy: 102, stickRightCx: 376, stickRightCy: 178,
                dpadCx: 76, dpadCy: 174, abxyCx: 400, abxyCy: 104,
                backLeftLabel: "Y1", backRightLabel: "Y2")),

        [GamepadDiagramBrand.Ayaneo] = new(
            GamepadDiagramBrand.Ayaneo, "ayaneo", "AYANEO 掌机",
            "ms-appx:///Assets/gamepad-ayaneo.png",
            HandheldCanvasWidth, HandheldCanvasHeight, HandheldCanvasWidth, HandheldCanvasHeight, false,
            BuildHandheldZones(
                viewX: 116, viewY: 184, menuX: 322, menuY: 184,
                stickLeftCx: 66, stickLeftCy: 104, stickRightCx: 370, stickRightCy: 180,
                dpadCx: 84, dpadCy: 174, abxyCx: 396, abxyCy: 104,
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
