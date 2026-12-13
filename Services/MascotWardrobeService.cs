using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Management;
using System.Runtime.InteropServices;

namespace GameLocker.Services;

public sealed record MascotBrandProfile(
    string BrandKey,
    string BrandName,
    string OutfitTitle,
    string DeviceLabel,
    string FilePath,
    string AccentHex);

public sealed record MascotOutfitInfo(
    string Id,
    string Name,
    string Subtitle,
    string FilePath,
    string AccentHex,
    bool IsLocked = false,
    bool IsBrandAdaptive = false);

public sealed record MascotHairPreset(
    string Id,
    string Name,
    string SwatchHex,
    double TargetHue,
    double SatScale,
    double ValScale,
    bool IsDefault = false);

public sealed record MascotAccessoryPreset(
    string Id,
    string Name,
    string Subtitle,
    string SwatchHex);

/// <summary>
/// 主页坐姿猫娘的衣橱、设备品牌识别与 5 关节图层拆分服务：
/// - 3 套已解锁服装（经典女仆、元气水手、随设备品牌自动变换限定装）+ 后 3 套锁定服装（赛博卫衣、樱花和服、软萌睡衣）；
/// - 品牌限定装会根据当前掌机/电脑品牌（ROG / 微星 / 壹号本 / GPD / 联想拯救者 / AYANEO / 通用 PC）自动变换对应战衣。
/// </summary>
public static class MascotWardrobeService
{
    public const int SpriteSize = 320;
    public const string BrandAdaptiveOutfitId = "brand_auto";

    private static readonly string BuiltInDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Mascot");
    private static readonly ConcurrentDictionary<string, ArticulatedSpriteLayers> LayerCache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Lazy<MascotBrandProfile> LazyBrand = new(DetectDeviceBrand);

    public static MascotBrandProfile DetectedBrand => LazyBrand.Value;

    public static event Action? AppearanceChanged;

    public sealed record ArticulatedSpriteLayers(
        byte[] TailPremul,
        byte[] LeftLegPremul,
        byte[] RightLegPremul,
        byte[] SeatBasePremul,
        byte[] UpperBodyPremul,
        bool IsArticulated);

    public static readonly MascotHairPreset[] HairPresets =
    [
        new("default",  "原版粉紫", "#C9A6F2", 285, 1.00, 1.00, IsDefault: true),
        new("silver",   "银白雪发", "#E5EBF5", 220, 0.14, 1.08),
        new("sakura",   "樱花粉",   "#F9A8D4", 336, 1.18, 1.04),
        new("honey",    "蜂蜜金",   "#F6C978",  38, 1.12, 1.03),
        new("sky",      "晴空蓝",   "#7DD3FC", 204, 1.16, 1.01),
        new("mint",     "薄荷青",   "#6EE7B7", 158, 1.08, 1.01),
        new("midnight", "暗夜黑",   "#373E56", 232, 0.42, 0.44),
    ];

    public static readonly MascotAccessoryPreset[] AccessoryPresets =
    [
        new("none",       "简约原生", "保持服装原有头饰", "#94A3B8"),
        new("halo",       "天使光环", "悬浮金色柔和光环", "#FBBF24"),
        new("stars",      "星光发夹", "闪烁双星光点缀",   "#FDE047"),
        new("sakura",     "落樱氛围", "粉嫩樱花瓣轻飘",   "#F472B6"),
        new("hearts",     "心动气泡", "粉红小爱心漂浮",   "#FB7185"),
        new("cyber_ring", "霓虹全息", "青紫赛博悬浮光环", "#22D3EE"),
    ];

    private static readonly string[] LockableOutfitIds = ["cyber", "kimono", BrandAdaptiveOutfitId];

    public static bool IsOutfitUnlocked(string outfitId)
    {
        if (!LockableOutfitIds.Contains(outfitId, StringComparer.OrdinalIgnoreCase))
            return true;
        var list = SettingsService.Current.UnlockedMascotOutfits;
        return list is not null && list.Any(x => string.Equals(x, outfitId, StringComparison.OrdinalIgnoreCase));
    }

    public static void UnlockOutfits(params string[] outfitIds)
    {
        if (outfitIds is null || outfitIds.Length == 0) return;
        var changed = false;
        SettingsService.Update(s =>
        {
            s.UnlockedMascotOutfits ??= [];
            foreach (var id in outfitIds)
            {
                if (!s.UnlockedMascotOutfits.Any(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase)))
                {
                    s.UnlockedMascotOutfits.Add(id);
                    changed = true;
                }
            }
        });
        if (changed) NotifyAppearanceChanged();
    }

    public static IReadOnlyList<MascotOutfitInfo> GetAllOutfits()
    {
        var brand = DetectedBrand;
        bool cyberUnlocked = IsOutfitUnlocked("cyber");
        bool kimonoUnlocked = IsOutfitUnlocked("kimono");
        bool brandUnlocked = IsOutfitUnlocked(BrandAdaptiveOutfitId);
        return
        [
            new("maid",   "经典女仆", "黑蕾丝荷叶裙 · 粉色蝴蝶结",
                Path.Combine(BuiltInDir, "sitting-maid.png"), "#E879A8", IsLocked: false),
            new("sailor", "元气水手", "藏蓝学院领结 · 百褶短裙",
                Path.Combine(BuiltInDir, "sitting-sailor.png"), "#4B7BE5", IsLocked: false),
            new("pajama", "软萌睡衣", "云朵毛绒开衫 · 兔耳软拖鞋",
                Path.Combine(BuiltInDir, "sitting-pajama.png"), "#7DD3FC", IsLocked: false),
            new("cyber",  "赛博卫衣", cyberUnlocked ? "机能拉链帽衫 · 霓虹运动鞋" : "群友专属套装，加群获取套装兑换码",
                Path.Combine(BuiltInDir, "sitting-cyber.png"), "#22D3EE", IsLocked: !cyberUnlocked),
            new("kimono", "樱花和服", kimonoUnlocked ? "粉白樱花振袖 · 绯红金腰带" : "群友专属套装，加群获取套装兑换码",
                Path.Combine(BuiltInDir, "sitting-kimono.png"), "#F472B6", IsLocked: !kimonoUnlocked),
            new(BrandAdaptiveOutfitId, brand.OutfitTitle, brandUnlocked ? "设备专属品牌战衣" : "群友专属套装，加群获取套装兑换码",
                brand.FilePath, brand.AccentHex, IsLocked: !brandUnlocked, IsBrandAdaptive: true),
        ];
    }

    public static MascotOutfitInfo ResolveOutfit(string? outfitId)
    {
        var all = GetAllOutfits();
        if (!string.IsNullOrWhiteSpace(outfitId))
        {
            var hit = all.FirstOrDefault(o => string.Equals(o.Id, outfitId, StringComparison.OrdinalIgnoreCase));
            if (hit is not null && !hit.IsLocked && File.Exists(hit.FilePath))
                return hit;
        }
        return all[0];
    }

    public static MascotHairPreset ResolveHair(string? hairId) =>
        HairPresets.FirstOrDefault(h => string.Equals(h.Id, hairId, StringComparison.OrdinalIgnoreCase))
        ?? HairPresets[0];

    public static MascotAccessoryPreset ResolveAccessory(string? accId) =>
        AccessoryPresets.FirstOrDefault(a => string.Equals(a.Id, accId, StringComparison.OrdinalIgnoreCase))
        ?? AccessoryPresets[0];

    public static void NotifyAppearanceChanged()
    {
        try { AppearanceChanged?.Invoke(); } catch { }
    }

    /// <summary>
    /// 通过 WMI 探测当前掌机/电脑品牌与型号，自动映射至对应品牌限定服装：
    /// 支持华硕 ROG、微星 MSI、壹号本 OneXPlayer、GPD、联想拯救者 Legion、AYANEO 及通用 PC。
    /// </summary>
    private static MascotBrandProfile DetectDeviceBrand()
    {
        string sysMfr = "", sysModel = "", sysFamily = "", boardMfr = "", boardProduct = "";
        try
        {
            using var cs = new ManagementObjectSearcher("SELECT Manufacturer, Model, SystemFamily FROM Win32_ComputerSystem");
            foreach (var obj in cs.Get())
            {
                sysMfr = obj["Manufacturer"]?.ToString()?.Trim() ?? "";
                sysModel = obj["Model"]?.ToString()?.Trim() ?? "";
                sysFamily = obj["SystemFamily"]?.ToString()?.Trim() ?? "";
                break;
            }
        }
        catch { }

        try
        {
            using var bb = new ManagementObjectSearcher("SELECT Manufacturer, Product FROM Win32_BaseBoard");
            foreach (var obj in bb.Get())
            {
                boardMfr = obj["Manufacturer"]?.ToString()?.Trim() ?? "";
                boardProduct = obj["Product"]?.ToString()?.Trim() ?? "";
                break;
            }
        }
        catch { }

        var combined = $"{sysMfr} {sysModel} {sysFamily} {boardMfr} {boardProduct}".ToUpperInvariant();
        var rawDevice = !string.IsNullOrWhiteSpace(sysFamily) && !sysFamily.Contains("To be filled", StringComparison.OrdinalIgnoreCase)
            ? sysFamily
            : (!string.IsNullOrWhiteSpace(sysModel) && !sysModel.Contains("To be filled", StringComparison.OrdinalIgnoreCase)
                ? sysModel
                : (!string.IsNullOrWhiteSpace(sysMfr) ? sysMfr : "Windows PC"));
        if (rawDevice.Length > 26) rawDevice = rawDevice[..26] + "…";

        static bool HasAny(string haystack, params string[] needles) =>
            needles.Any(n => haystack.Contains(n, StringComparison.OrdinalIgnoreCase));

        if (HasAny(combined, "ROG", "ALLY", "STRIX", "ZEPHYRUS", "FLOW", "ASUSTEK", "ASUS"))
            return new("rog", "ROG / 华硕", "ROG 品牌战衣", rawDevice,
                Path.Combine(BuiltInDir, "sitting-brand-rog.png"), "#EF4444");

        if (HasAny(combined, "MICRO-STAR", "MSI", "CLAW", "RAIDER", "STEALTH", "TITAN", "KATANA"))
            return new("msi", "微星 MSI", "微星品牌战衣", rawDevice,
                Path.Combine(BuiltInDir, "sitting-brand-msi.png"), "#F59E0B");

        if (HasAny(combined, "ONE-NETBOOK", "ONE NETBOOK", "ONEXPLAYER", "ONEXFLY", "ONEX"))
            return new("onex", "壹号本 OneX", "壹号本品牌战衣", rawDevice,
                Path.Combine(BuiltInDir, "sitting-brand-onex.png"), "#F97316");

        if (HasAny(combined, "GPD", "SOFTWIN", "G1618", "G1619", "G1621", "G1628"))
            return new("gpd", "GPD 掌机", "GPD 品牌战衣", rawDevice,
                Path.Combine(BuiltInDir, "sitting-brand-gpd.png"), "#3B82F6");

        if (HasAny(combined, "LEGION", "LENOVO"))
            return new("legion", "联想拯救者", "拯救者品牌战衣", rawDevice,
                Path.Combine(BuiltInDir, "sitting-brand-legion.png"), "#06B6D4");

        if (HasAny(combined, "AYANEO", "AYA NEO", "AYADEVICE"))
            return new("ayaneo", "AYANEO", "AYANEO 品牌战衣", rawDevice,
                Path.Combine(BuiltInDir, "sitting-brand-ayaneo.png"), "#F43F5E");

        return new("pc", "通用 PC", "主机品牌战衣", rawDevice,
            Path.Combine(BuiltInDir, "sitting-brand-pc.png"), "#A78BFA");
    }

    /// <summary>
    /// 将 320×320 坐姿猫娘切分为 5 个预乘 BGRA 关节图层（尾巴 / 左小腿 / 右小腿 / 坐姿臀裙底座 / 上半身与头），
    /// 让摇晃时下半身与裙摆稳稳坐在磁贴上沿、仅上半身轻摆呼吸，同时支持尾巴独立摇动与双腿交替轻踢。
    /// </summary>
    public static ArticulatedSpriteLayers? GetArticulatedLayers(string? outfitId, string? hairColorId)
    {
        var outfit = ResolveOutfit(outfitId);
        var hair = ResolveHair(hairColorId);
        var key = $"{outfit.FilePath}|{hair.Id}";

        if (LayerCache.TryGetValue(key, out var cached))
            return cached;

        var rawUnrecolored = LoadRawBgra320(outfit.FilePath);
        if (rawUnrecolored is null) return null;

        int totalBytes = SpriteSize * SpriteSize * 4;
        var recolored = new byte[totalBytes];
        Buffer.BlockCopy(rawUnrecolored, 0, recolored, 0, totalBytes);
        if (!hair.IsDefault)
            ApplyHairRecolor(recolored, SpriteSize, SpriteSize, hair);

        var layers = SegmentSittingSprite(rawUnrecolored, recolored);
        if (LayerCache.Count > 18) LayerCache.Clear();
        LayerCache[key] = layers;
        return layers;
    }

    private static byte[]? LoadRawBgra320(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var raw = new Bitmap(path);
            using var bmp = new Bitmap(SpriteSize, SpriteSize, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.DrawImage(raw, 0, 0, SpriteSize, SpriteSize);
            }
            var data = bmp.LockBits(new Rectangle(0, 0, SpriteSize, SpriteSize), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var bytes = new byte[SpriteSize * SpriteSize * 4];
            try { Marshal.Copy(data.Scan0, bytes, 0, bytes.Length); }
            finally { bmp.UnlockBits(data); }
            return bytes;
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[猫娘衣橱] 读取立绘失败 ({path})：{ex.Message}");
            return null;
        }
    }

    private static ArticulatedSpriteLayers SegmentSittingSprite(byte[] rawOrig, byte[] styled)
    {
        const int w = SpriteSize, h = SpriteSize;
        int total = w * h * 4;
        var tail = new byte[total];
        var leftLeg = new byte[total];
        var rightLeg = new byte[total];
        var seatBase = new byte[total];
        var upperBody = new byte[total];

        // 1. 通过连通区域（BFS）完整提取猫尾（含顶部粉红尾尖与外轮廓），避免听歌甩尾时尾尖残留断裂
        var tailCore = new bool[w * h];
        var queue = new Queue<int>();

        for (int y = 152; y <= 212; y++)
        {
            for (int x = 212; x < 260; x++)
            {
                int idx = (y * w + x) * 4;
                if (IsTailPixel(rawOrig[idx + 2], rawOrig[idx + 1], rawOrig[idx], rawOrig[idx + 3], x, y))
                {
                    int p = y * w + x;
                    if (!tailCore[p])
                    {
                        tailCore[p] = true;
                        queue.Enqueue(p);
                    }
                }
            }
        }

        ReadOnlySpan<int> dx4 = [-1, 1, 0, 0];
        ReadOnlySpan<int> dy4 = [0, 0, -1, 1];
        while (queue.Count > 0)
        {
            int p = queue.Dequeue();
            int cx = p % w, cy = p / w;
            for (int d = 0; d < 4; d++)
            {
                int nx = cx + dx4[d], ny = cy + dy4[d];
                if (nx < 194 || nx >= 270 || ny < 134 || ny > 224) continue;
                if (ny > 217 && nx < 210) continue;
                if (ny > 220 && nx < 218) continue;
                int np = ny * w + nx;
                if (tailCore[np]) continue;
                int idx = np * 4;
                if (IsTailPixel(rawOrig[idx + 2], rawOrig[idx + 1], rawOrig[idx], rawOrig[idx + 3], nx, ny))
                {
                    tailCore[np] = true;
                    queue.Enqueue(np);
                }
            }
        }

        var isTail = new bool[w * h];
        for (int y = 132; y <= 226; y++)
        {
            for (int x = 192; x < 274; x++)
            {
                if (rawOrig[(y * w + x) * 4 + 3] < 16) continue;
                if (y > 218 && x < 210) continue;
                if (y > 222 && x < 218) continue;
                bool near = false;
                for (int dy = -3; dy <= 3 && !near; dy++)
                {
                    int ny = y + dy;
                    if (ny < 0 || ny >= h) continue;
                    for (int dx = -3; dx <= 3; dx++)
                    {
                        int nx = x + dx;
                        if (nx < 0 || nx >= w) continue;
                        if (tailCore[ny * w + nx]) { near = true; break; }
                    }
                }
                if (near) isTail[y * w + x] = true;
            }
        }

        // 2. 沿裙摆与大腿/膝盖的真实遮挡边界切分（不再拦腰切开腰部与前臂），
        //    让头部、躯干、双臂、衣袖与裙摆作为完整一体围绕坐姿髋部摇晃，双腿藏于裙摆后独立轻踢
        var hemY = new int[w];
        Array.Fill(hemY, 252);
        for (int x = 114; x <= 188; x++)
        {
            int topSkin = -1;
            for (int y = 252; y >= 232; y--)
            {
                int idx = (y * w + x) * 4;
                if (IsLegSkinPixel(rawOrig[idx + 2], rawOrig[idx + 1], rawOrig[idx], rawOrig[idx + 3]))
                {
                    topSkin = y;
                }
                else if (topSkin != -1)
                {
                    int idxAbove = ((y - 1) * w + x) * 4;
                    if (y > 233 && IsLegSkinPixel(rawOrig[idxAbove + 2], rawOrig[idxAbove + 1], rawOrig[idxAbove], rawOrig[idxAbove + 3]))
                        continue;
                    break;
                }
            }

            if (topSkin != -1)
                hemY[x] = Math.Clamp(topSkin, 234, 246);
            else if (x is >= 146 and <= 156)
                hemY[x] = 240;
            else
                hemY[x] = 246;
        }

        var smoothHem = (int[])hemY.Clone();
        for (int x = 116; x <= 186; x++)
            smoothHem[x] = (hemY[x - 1] + hemY[x] * 2 + hemY[x + 1] + 2) / 4;
        hemY = smoothHem;

        for (int y = 0; y < h; y++)
        {
            int row = y * w * 4;
            for (int x = 0; x < w; x++)
            {
                int p = y * w + x;
                int idx = row + x * 4;
                byte a = styled[idx + 3];
                if (a == 0) continue;

                byte b = styled[idx], g = styled[idx + 1], r = styled[idx + 2];

                if (isTail[p])
                {
                    WritePremul(tail, idx, b, g, r, a);
                    continue;
                }

                bool inLegX = x is >= 106 and <= 195;
                int cutY = x is >= 114 and <= 188 ? hemY[x] : 252;

                if (inLegX && y >= cutY)
                {
                    if (x < 151) WritePremul(leftLeg, idx, b, g, r, a);
                    else WritePremul(rightLeg, idx, b, g, r, a);
                }

                if (!inLegX || y <= cutY + 1)
                {
                    double upperFade = (!inLegX || y < cutY) ? 1.0 : (y == cutY ? 0.75 : 0.30);
                    byte upperA = (byte)Math.Round(a * upperFade);
                    if (upperA > 0) WritePremul(upperBody, idx, b, g, r, upperA);
                }
            }
        }

        // 3. 将左右大腿顶端向上延展 12px 藏入不透明裙摆背后，任何摇晃/歪头/踢腿都不会露出缝隙
        for (int x = 114; x <= 188; x++)
        {
            int cutY = hemY[x];
            byte[] dstLeg = x < 151 ? leftLeg : rightLeg;
            int srcY = -1;
            for (int sy = cutY; sy <= Math.Min(h - 1, cutY + 3); sy++)
            {
                if (dstLeg[(sy * w + x) * 4 + 3] >= 120) { srcY = sy; break; }
            }
            if (srcY < 0) continue;

            int srcIdx = (srcY * w + x) * 4;
            byte sb = styled[srcIdx], sg = styled[srcIdx + 1], sr = styled[srcIdx + 2], sa = styled[srcIdx + 3];
            for (int k = 1; k <= 12; k++)
            {
                int ty = srcY - k;
                if (ty < 0) break;
                int tIdx = (ty * w + x) * 4;
                if (dstLeg[tIdx + 3] >= sa) continue;
                double shade = 1.0 - 0.015 * k;
                double fadeTop = k <= 9 ? 1.0 : (13.0 - k) / 4.0;
                byte ta = (byte)Math.Round(sa * fadeTop);
                WritePremul(dstLeg, tIdx,
                    (byte)Math.Round(sb * shade),
                    (byte)Math.Round(sg * shade),
                    (byte)Math.Round(sr * shade),
                    ta);
            }
        }

        // 4. 将尾根向左延展 8px 藏入身体后方，尾巴大幅摆动时不会在根部出现缺口
        for (int y = 195; y <= 222; y++)
        {
            int firstX = -1;
            for (int x = 192; x <= 228; x++)
            {
                if (isTail[y * w + x] && styled[(y * w + x) * 4 + 3] >= 120) { firstX = x; break; }
            }
            if (firstX < 0 || firstX > 218) continue;

            int sampleX = firstX + 2 < w && isTail[y * w + firstX + 2] && styled[(y * w + firstX + 2) * 4 + 3] >= 180
                ? firstX + 2
                : firstX;
            int sIdx = (y * w + sampleX) * 4;
            byte sb = styled[sIdx], sg = styled[sIdx + 1], sr = styled[sIdx + 2], sa = styled[(y * w + firstX) * 4 + 3];
            for (int k = 1; k <= 8; k++)
            {
                int tx = firstX - k;
                if (tx < 180) break;
                int tIdx = (y * w + tx) * 4;
                if (tail[tIdx + 3] >= sa) continue;
                WritePremul(tail, tIdx, sb, sg, sr, sa);
            }
        }

        return new ArticulatedSpriteLayers(tail, leftLeg, rightLeg, seatBase, upperBody, IsArticulated: true);
    }

    private static bool IsTailPixel(byte r, byte g, byte b, byte a, int x, int y)
    {
        if (a < 24) return false;
        RgbToHsv(r / 255.0, g / 255.0, b / 255.0, out var hue, out var sat, out var val);
        bool purple = hue is >= 242 and <= 316 && sat is >= 0.07 and <= 0.52 && val >= 0.35;
        // 粉嫩尾尖仅位于尾巴上端弯曲处，限定区域避免误伤粉色和服袖口
        bool pinkTip = y <= 186 && x >= 216 && (hue >= 312 || hue <= 22) && sat is >= 0.025 and <= 0.35 && val >= 0.72;
        return purple || pinkTip;
    }

    private static bool IsLegSkinPixel(byte r, byte g, byte b, byte a) =>
        a >= 140 && r >= 225 && g >= 178 && b >= 162 && (r - b) is >= 16 and <= 78 && r >= g + 6;

    private static void WritePremul(byte[] dst, int idx, byte b, byte g, byte r, byte a)
    {
        if (a == 0) return;
        if (a == 255)
        {
            dst[idx] = b; dst[idx + 1] = g; dst[idx + 2] = r; dst[idx + 3] = 255;
            return;
        }
        int alpha = a;
        dst[idx]     = (byte)((b * alpha + 127) / 255);
        dst[idx + 1] = (byte)((g * alpha + 127) / 255);
        dst[idx + 2] = (byte)((r * alpha + 127) / 255);
        dst[idx + 3] = a;
    }

    private static void ApplyHairRecolor(byte[] bgra, int w, int h, MascotHairPreset preset)
    {
        for (int y = 0; y < h; y++)
        {
            double ny = (double)y / h;
            bool inHeadBand = ny < 0.505;
            bool inTailBand = ny is >= 0.485 and <= 0.725;
            if (!inHeadBand && !inTailBand) continue;

            int row = y * w * 4;
            for (int x = 0; x < w; x++)
            {
                double nx = (double)x / w;
                if (inTailBand && !inHeadBand && nx < 0.625) continue;

                // 排除左右眼眶区域，保留原生紫眸灵动渐变
                if (ny is >= 0.305 and <= 0.405 && ((nx is >= 0.340 and <= 0.445) || (nx is >= 0.495 and <= 0.600)))
                    continue;

                int idx = row + x * 4;
                if (bgra[idx + 3] < 24) continue;

                double b = bgra[idx] / 255.0;
                double g = bgra[idx + 1] / 255.0;
                double r = bgra[idx + 2] / 255.0;

                RgbToHsv(r, g, b, out var hue, out var sat, out var val);
                if (hue < 55 || sat < 0.085 || val < 0.22) continue;
                if (hue is < 238 or > 348) continue;
                if (hue >= 332 && sat > 0.42) continue;
                if (hue < 252 && sat > 0.36) continue;

                double weight = 1.0;
                if (sat < 0.13) weight = (sat - 0.085) / 0.045;
                if (hue < 248) weight = Math.Min(weight, (hue - 238) / 10.0);
                weight = Math.Clamp(weight, 0, 1);

                double hueOffset = (hue - 276.0) * 0.32;
                double newHue = (preset.TargetHue + hueOffset + 360.0) % 360.0;
                double newSat = Math.Clamp(sat * preset.SatScale, 0.0, 0.92);
                double newVal = Math.Clamp(val * preset.ValScale, 0.08, 0.99);

                HsvToRgb(newHue, newSat, newVal, out var nr, out var ng, out var nb);
                bgra[idx + 2] = (byte)Math.Clamp(Math.Round((r + (nr - r) * weight) * 255), 0, 255);
                bgra[idx + 1] = (byte)Math.Clamp(Math.Round((g + (ng - g) * weight) * 255), 0, 255);
                bgra[idx]     = (byte)Math.Clamp(Math.Round((b + (nb - b) * weight) * 255), 0, 255);
            }
        }
    }

    private static void RgbToHsv(double r, double g, double b, out double h, out double s, out double v)
    {
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double d = max - min;
        v = max;
        s = max <= 1e-6 ? 0 : d / max;
        if (d <= 1e-6) { h = 0; return; }
        if (max == r) h = 60.0 * (((g - b) / d) % 6.0);
        else if (max == g) h = 60.0 * (((b - r) / d) + 2.0);
        else h = 60.0 * (((r - g) / d) + 4.0);
        if (h < 0) h += 360.0;
    }

    private static void HsvToRgb(double h, double s, double v, out double r, out double g, out double b)
    {
        double c = v * s;
        double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        double m = v - c;
        double rp, gp, bp;
        if (h < 60)       { rp = c; gp = x; bp = 0; }
        else if (h < 120) { rp = x; gp = c; bp = 0; }
        else if (h < 180) { rp = 0; gp = c; bp = x; }
        else if (h < 240) { rp = 0; gp = x; bp = c; }
        else if (h < 300) { rp = x; gp = 0; bp = c; }
        else              { rp = c; gp = 0; bp = x; }
        r = rp + m; g = gp + m; b = bp + m;
    }
}
