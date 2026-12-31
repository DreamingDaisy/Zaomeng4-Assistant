namespace DreamAssistant.Core;

public static class EquipmentOrganization
{
    // Feather.xml item names and the PropColor.TYPES/COLORS used by
    // SellItemMoreCmd's quality checkboxes, independent of the sprite.
    public static IReadOnlyList<uint> FeatherQualityCodes { get; } = Array.AsReadOnly<uint>([1,2,3,4,6,7]);
    public static IReadOnlyList<uint> LowFeatherQualities { get; } = Array.AsReadOnly<uint>([1,2,3]);
    public static IReadOnlyList<uint> DisassemblableFeatherQualities { get; } = Array.AsReadOnly<uint>([1,2,3,4]);
    public static string FeatherQualityName(uint? code) => code switch
    {
        1 => "雪鸟之羽（优秀·绿）", 2 => "蓝凫之羽（精良·蓝）", 3 => "紫燕之羽（史诗·紫）",
        4 => "金鹏之羽（传说·金）", 6 => "彤鹤之羽（神器·红）", 7 => "赤乌之羽（上古·橙）",
        _ => UnknownQuality
    };
    public static IReadOnlyList<string> FeatherQualityOrder { get; } = Array.AsReadOnly(
        FeatherQualityCodes.Select(q => FeatherQualityName(q)).Append(UnknownQuality).ToArray());

    public static FeatherDisassembly? PreviewFeatherDisassembly(GameInventoryReadback? inventory,
        IEnumerable<uint>? qualities = null)
    {
        if (inventory is not { FeatherBlocked: false, Feathers: { } bag } || bag.Used!=bag.Rows.Count ||
            bag.Remaining is null or <0) return null;
        var selected = (qualities ?? LowFeatherQualities).Order().ToArray();
        if (selected.Length is < 1 or > 4 || selected.Distinct().Count() != selected.Length ||
            selected.Any(q => !DisassemblableFeatherQualities.Contains(q)) ||
            bag.Rows.Any(r => r.QualityCode is not uint q || !FeatherQualityCodes.Contains(q) ||
                              r.ItemId != 690000001u + q * 1000000u)) return null;
        var rows = bag.Rows.Where(r => selected.Contains(r.QualityCode!.Value)).ToList();
        if (rows.Count == 0 || rows.Any(r => r.Locked != false || r.Quantity == 0)) return null;
        var key = inventory.FeatherKeys?.GetValueOrDefault(string.Join(",", selected));
        if (inventory.FeatherKeys == null && selected.SequenceEqual(LowFeatherQualities) &&
            rows.All(r => r.ActionKey == rows[0].ActionKey)) key = rows[0].ActionKey;
        return Guid.TryParseExact(key, "N", out var id) && id != Guid.Empty
            ? new(key!, Array.AsReadOnly(selected), rows.AsReadOnly()) : null;
    }

    private static readonly string[] BaseQuality =
        ["普通（白）", "优秀（绿）", "精良（蓝）", "史诗（紫）", "传说（橙）", "邪灵", "神器", "上古", "灵器", "魂器", "深渊"];
    public const string UnknownQuality = "品质未知";
    public static bool IsLegacyBulkQuality(uint? code) => QualityName(code) is
        "普通（白）" or "优秀（绿）" or "精良（蓝）" or "史诗（紫）" or "传说（橙）";
    public static IReadOnlyList<string> QualityOrder { get; } = Array.AsReadOnly(
        BaseQuality.Concat(["冥夜", "血咒", "幽冥", "欲劫", "妄魇", UnknownQuality]).ToArray());

    // PropColor.getColorType groups two-digit variants by their first digit
    // except for 10. The separate four-digit ranges have their own labels.
    public static string QualityName(uint? code) => code switch
    {
        <= 10 => BaseQuality[(int)code.Value],
        >= 11 and <= 99 => BaseQuality[(int)(code.Value / 10)],
        1101 => "冥夜", 1102 => "血咒", 2101 => "幽冥",
        1201 or 1301 => "欲劫", 1202 or 1302 => "妄魇",
        _ => UnknownQuality
    };

    // The game shares ornamentMo between jade and ordinary ornaments.
    // Split the display only when the item catalog explicitly identifies jade.
    public static string DisplayPart(GameInventoryItem item) =>
        item is { EquipmentPart: "ornamentMo", Category: "灵钰" } ? "灵钰" : PartName(item.EquipmentPart);

    public static string PartName(string? part) => part switch
    {
        "weapon" or "weaponMo" => "第一心法武器",
        "weaponTwo" or "weaponTwoMo" => "第二心法武器",
        "armor" or "armorMo" => "防具",
        "ornament" or "ornamentMo" => "饰品",
        "amulet" => "法宝",
        "armet" => "头盔", "armour" => "铠甲", "glove" => "手套", "caliga" => "战靴",
        "gear" => "护盔", "necklace" => "项圈", "saddle" => "护鞍", "shoe" => "蹄甲",
        _ => "部位未知"
    };
}
