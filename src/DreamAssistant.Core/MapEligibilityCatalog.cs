using System.Text.Json.Serialization;

namespace DreamAssistant.Core;

public sealed record MapEligibilityRule(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("needLevel")] int NeedLevel,
    [property: JsonPropertyName("prevIds")] IReadOnlyList<int> PrevIds,
    [property: JsonPropertyName("itemBagLimit")] int ItemBagLimit,
    [property: JsonPropertyName("consumePower")] int ConsumePower,
    [property: JsonPropertyName("completeTimeMs")] int CompleteTimeMs = 0,
    [property: JsonPropertyName("hasCheatScore")] bool HasCheatScore = false);

public sealed record MapEligibilityResult(bool Allowed, bool Verified, string? Code = null, string? Detail = null);

public static class MapEligibilityCatalog
{
    private sealed record Catalog(
        [property: JsonPropertyName("maps")] Dictionary<int, MapEligibilityRule> Maps,
        [property: JsonPropertyName("features")] Dictionary<string, MapEligibilityRule> Features);

    private static readonly Catalog Rules = LocalGameTables.Read<Catalog>("dungeon-eligibility");

    // Control 372070188 uses map 0 as a placeholder for the first eight floors.
    public static MapEligibilityRule? Find(int mapId) => Rules.Maps.GetValueOrDefault(mapId == 0 ? 300101 : mapId);
    public static MapEligibilityRule? FindFeature(string key) => Rules.Features.GetValueOrDefault(key);

    private static IEnumerable<MapEligibilityRule> SettlementRules(ExecutableDungeon? map)
    {
        if (map is null) yield break;
        if (Find(map.MapId) is { } first) yield return first;
        foreach (var id in map.ContinuationMaps ?? [])
            if (Find(id) is { } next) yield return next;
    }

    public static int RecommendedSettlementMs(ExecutableDungeon? map) =>
        SettlementRules(map).Aggregate(1000, (ms, rule) => Math.Max(ms, rule.CompleteTimeMs));

    public static bool HasCheatScore(ExecutableDungeon? map) =>
        SettlementRules(map).Any(rule => rule.HasCheatScore);

    public static MapEligibilityResult Check(int mapId, GameResourceReadback? readback) =>
        Evaluate(Find(mapId), readback);
    public static MapEligibilityResult CheckFeature(string key, GameResourceReadback? readback) =>
        Evaluate(FindFeature(key), readback);

    private static MapEligibilityResult Evaluate(MapEligibilityRule? rule, GameResourceReadback? data)
    {
        // An old readback cannot prove either access or a lock. Backend
        // preflight always checks the selected save again before entry.
        if (rule is null || data is null) return new(true, false);
        bool verified = (rule.NeedLevel == 0 || data.PlayerLevel.HasValue) &&
            (rule.PrevIds.Count == 0 || data.PassedMapIds != null) &&
            (rule.ItemBagLimit == 0 || data.FreeItemSlots.HasValue);
        if (data.IsOfficialSession && !verified)
            return new(false, false, "ResourceUnverified", "未能核实所需的角色等级、前置通关记录或物品背包空位。");
        if (data.PlayerLevel < rule.NeedLevel)
            return new(false, true, "LevelNotMet", $"需 Lv.{rule.NeedLevel}");
        if (data.PassedMapIds is { } passed)
            foreach (var id in rule.PrevIds)
                if (!passed.Contains(id))
                    return new(false, true, "PrerequisiteNotMet", $"未解锁：需先通关「{Find(id)?.Name ?? id.ToString()}」");
        if (data.FreeItemSlots < rule.ItemBagLimit)
            return new(false, true, "BagSpaceInsufficient", $"物品背包需 {rule.ItemBagLimit} 个空位");
        return new(true, verified);
    }
}
