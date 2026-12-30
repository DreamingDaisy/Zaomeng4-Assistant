using System.Text.Json.Serialization;

namespace DreamAssistant.Core;

public sealed record DungeonDropPreview(
    [property: JsonPropertyName("items")] IReadOnlyList<string> Items,
    [property: JsonPropertyName("bossName")] string BossName,
    [property: JsonPropertyName("note")] string Note);

public static class DungeonDropCatalog
{
    private sealed record Catalog(
        [property: JsonPropertyName("mountRooms")] Dictionary<int,string> MountRooms,
        [property: JsonPropertyName("mountSweeps")] Dictionary<int,string> MountSweeps,
        [property: JsonPropertyName("maps")] Dictionary<int, DungeonDropPreview> Maps,
        [property: JsonPropertyName("controls")] Dictionary<uint, DungeonDropPreview> Controls);

    private static readonly Catalog Drops = LocalGameTables.Read<Catalog>("dungeon-drops");

    // V59.7 adjusts stage rolls and sweep rolls separately. Only confirmed
    // inventory changes count as income. Some rolls belong to later rooms.
    public static string? EventNote(ExecutableDungeon? route, RoutineMoment now)
    {
        if (route is not { ExecutionCategory: "mount" } || now.Beijing < VisibleRoutineCatalog.NewYearPatch)
            return BeastInvasion.ForRoute(route,now);
        if (!DungeonExecutionCatalog.Maps.Any(m => m.ControlId == route.ControlId && m.MapId == route.MapId &&
                m.ExecutionCategory == "mount" && m.SpecialEntranceId == route.SpecialEntranceId)) return null;
        static bool Contains(Dictionary<int,string> table,int id,string group) =>
            table.TryGetValue(id,out var rolls) && rolls.Split(',', ';').Contains(group);
        bool Both(int room,string group) => Contains(Drops.MountRooms,room,group) &&
            Contains(Drops.MountSweeps,route.MapId,group);
        return route.MapId switch
        {
            2044 when Both(2044,"2092") && now.Day <= new DateOnly(2027,2,17) &&
                (now.Calendar?.Open("glacier-boost",now) ?? true) =>
                "悲鸣冰川 · 至 2 月 17 日，炎晶、木晶、沙晶、瑰晶掉落增加，扫荡表同步调整。数量以实际拾取为准。",
            2094 or 2096 or 2098 or 2100 or 2102 or 2104 or 2106 or 2108
                when Both(route.MapId+1, route.MapId<=2100 ? "2095" : "2096") =>
                "本层首领掉落和扫荡表已调整。仅统计实得骑装材料，不保证额外数量。",
            >=2128 and <=2131 when Contains(Drops.MountRooms,route.MapId,"2154") => "本层骑装材料掉落表已调整。数量以实际拾取为准。",
            _ => null
        };
    }

    public static DungeonDropPreview? Find(ExecutableDungeon? route) => route is null ? null :
        Drops.Controls.GetValueOrDefault(route.ControlId) ?? Drops.Maps.GetValueOrDefault(route.MapId);
}

// V59.7 DungeonActivity.xml specifies encounter rates, not guaranteed drops.
// Activity 560 reuses a historical start date. This rotation began on the
// December 24 update and uses the January 20 cutoff in the client calendar.
public static class BeastInvasion
{
    private static readonly IReadOnlyDictionary<int, int> Rates = new (int Percent, int[] Maps)[]
    {
        (4, [17, 18, 19]),
        (5, [20, 21, 22]),
        (6, [23, 24, 25, 26, 27, 28]),
        (7, [30, 31, 32]),
        (8, [33, 34, 35, 300, 310, 320, 330, 340, 350]),
        (9, [36, 37, 38, 360, 370, 380]),
        (10, [40, 41, 42, 43, 44, 45, 47, 48, 49, 50, 51, 52]),
        (10, [53, 54, 55, 56, 57, 58, 59, 60, 61, 62, 63, 64]),
        (10, [65, 66, 400, 410, 420, 430, 440, 450, 500, 501, 502, 503]),
        (10, [504, 505, 506, 507, 508, 509, 510, 511, 512, 513, 514, 515]),
        (10, [600, 601, 602, 603]),
    }.SelectMany(group => group.Maps.Select(id => (Id: id, Percent: group.Percent)))
        .ToDictionary(row => row.Id, row => row.Percent);

    public static int Count => Rates.Count;

    public static string? Preview(int mapId, RoutineMoment now)
    {
        if (!Rates.TryGetValue(mapId, out int percent)) return null;
        var day = now.Day;
        bool bundled = day >= new DateOnly(2026, 12, 24) && day <= new DateOnly(2027, 1, 20);
        if (!(now.Calendar?.Open("beast-invasion", now) ?? bundled)) return null;
        return $"限时凶兽入侵 · 20 级起，遭遇概率 {percent}%。击败可得凶兽宝箱，每日最多 3 个。";
    }

    // Several special entrances reuse a mainline map number.
    public static string? ForRoute(ExecutableDungeon? route, RoutineMoment now) =>
        route is { SpecialEntranceId: 0, ExecutionCategory: "standard" } &&
        DungeonExecutionCatalog.Maps.Any(m => m.ControlId == route.ControlId && m.MapId == route.MapId &&
            m.Name == route.Name && m.SpecialEntranceId == 0 && m.ExecutionCategory == "standard")
            ? Preview(route.MapId, now) : null;
}
