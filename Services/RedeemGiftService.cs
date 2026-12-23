namespace GameLocker.Services;

public sealed record RedeemResult(bool Success, bool AlreadyOwned, string Title, string Message);

/// <summary>
/// 通用神秘礼品兑换服务：
/// 不绑定单一品类，当前支持解锁看板娘隐藏套装，后续可直接扩展主题、特效、图标包或专属权益。
/// </summary>
public static class RedeemGiftService
{
    private sealed record GiftDefinition(
        string GiftId,
        Func<string> DisplayNameFactory,
        Func<bool> IsAlreadyOwned,
        Action Grant);

    private static GiftDefinition? ResolveGift(string normalizedCode) => normalizedCode switch
    {
        "我要看板娘全部套装" => new GiftDefinition(
            "mascot_all_outfits",
            () => "看板娘全部套装（赛博卫衣、樱花和服、品牌战衣）",
            () => MascotWardrobeService.IsOutfitUnlocked("cyber")
                  && MascotWardrobeService.IsOutfitUnlocked("kimono")
                  && MascotWardrobeService.IsOutfitUnlocked(MascotWardrobeService.BrandAdaptiveOutfitId),
            () => MascotWardrobeService.UnlockOutfits("cyber", "kimono", MascotWardrobeService.BrandAdaptiveOutfitId)),

        "来一个模组卡片" => new GiftDefinition(
            GameLibraryCardCatalog.ModCardGiftId,
            () => "MOD 专属卡片（可在仓库设置中装入卡包）",
            () => GameLibraryCardCatalog.IsCardUnlocked(GameLibraryCardIds.Mod),
            () => { }),

        _ => null
    };

    public static RedeemResult TryRedeem(string? rawCode)
    {
        var code = (rawCode ?? "").Trim().Replace(" ", "");
        if (string.IsNullOrEmpty(code))
            return new RedeemResult(false, false, "请输入兑换码", "兑换码不能为空，请检查后重新输入。");

        var gift = ResolveGift(code);
        if (gift is null)
            return new RedeemResult(false, false, "兑换码无效", "未识别到该礼品兑换码，请核对后重试。");

        if (gift.IsAlreadyOwned())
            return new RedeemResult(true, true, "礼品已领取", $"你已经拥有「{gift.DisplayNameFactory()}」，无需重复兑换。");

        gift.Grant();
        SettingsService.Update(s =>
        {
            s.RedeemedGifts ??= [];
            if (!s.RedeemedGifts.Any(id => string.Equals(id, gift.GiftId, StringComparison.OrdinalIgnoreCase)))
                s.RedeemedGifts.Add(gift.GiftId);
        });

        return new RedeemResult(true, false, "神秘礼品已送达", $"恭喜获得：{gift.DisplayNameFactory()}，已自动生效！");
    }
}
