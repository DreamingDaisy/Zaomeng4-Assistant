using System.Text.Json.Serialization;

namespace DreamAssistant.Core;

public sealed record DungeonDropPreview(
    [property: JsonPropertyName("items")] IReadOnlyList<string> Items,
    [property: JsonPropertyName("bossName")] string BossName,
    [property: JsonPropertyName("note")] string Note);

public static class DungeonDropCatalog
{
    private sealed record Catalog(
        [property: JsonPropertyName("maps")] Dictionary<int, DungeonDropPreview> Maps,
        [property: JsonPropertyName("controls")] Dictionary<uint, DungeonDropPreview> Controls);

    private static readonly Catalog Drops = LocalGameTables.Read<Catalog>("dungeon-drops");

    public static DungeonDropPreview? Find(ExecutableDungeon? route) => route is null ? null :
        Drops.Controls.GetValueOrDefault(route.ControlId) ?? Drops.Maps.GetValueOrDefault(route.MapId);
}
