using System.Text.Json.Serialization;

namespace DreamAssistant.Core;

public sealed record TimeBoatReset(
    [property: JsonPropertyName("id"), JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] int ResetId,
    [property: JsonPropertyName("level"), JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] int MinLevel)
{
    private static readonly Dictionary<string, int> Ids = LocalGameTables.Read<Dictionary<string, int>>("daily-resets");
    private static readonly Dictionary<int, TimeBoatReset> Rules =
        LocalGameTables.Read<TimeBoatReset[]>("daily-config-timerepeat").ToDictionary(r => r.ResetId);

    public static TimeBoatReset For(string definitionId) => Rules[Ids[definitionId]];
    internal static bool IsKnown(int id) => Rules.ContainsKey(id);
}

// Weekday uses the server convention (Sunday = 0). ObservedAt is Unix milliseconds.
public sealed record TimeBoatStatus(
    [property: JsonRequired] bool Open, [property: JsonRequired] int Weekday,
    [property: JsonRequired] int Total, [property: JsonRequired] int Used,
    [property: JsonRequired] int Remaining, IReadOnlyList<int> ResetIds,
    [property: JsonRequired] int PlayerLevel, [property: JsonRequired] long ObservedAt)
{
    internal bool Valid() =>
        Weekday is >= 0 and <= 6 && Open == (Weekday is 5 or 6 or 0) &&
        Total == 4 && Used is >= 0 and <= 4 && Remaining == Total - Used &&
        ResetIds != null && ResetIds.Count == Used && ResetIds.All(TimeBoatReset.IsKnown) &&
        ResetIds.Distinct().Count() == Used && PlayerLevel is >= 0 and <= 10000 &&
        ObservedAt is > 0 and <= 253402300799999;
}

// Id is the control number as text for dungeons, or the action/recipe definition ID.
// For Yunxiao, Completed describes today and Remaining counts days to the ten-day goal.
public sealed record CurrentEventLiveStatus(
    string Id, string State, string Badge, string Detail,
    [property: JsonRequired] int? Remaining, [property: JsonRequired] int? Limit,
    [property: JsonRequired] bool Completed, int? SignedDays = null, bool ClaimBlocked = false)
{
    public const string WeekendId = "BTN-370062323";
    // Optional for older workers and observations without a finite end time.
    public int? RefreshAfterMs { get; init; }

    public bool NeedsWeekendRefresh(DateTimeOffset observedAt, DateTimeOffset now)
    {
        if (Id != WeekendId || (State != "active" && !ClaimBlocked)) return false;
        var age = now - observedAt;
        return observedAt == default || age < TimeSpan.Zero ||
            age >= TimeSpan.FromMilliseconds(RefreshAfterMs ?? 120_000);
    }

    internal bool Valid()
    {
        int? expected = Id switch
        {
            "371299709" or "RCP-014" => 3, "372070188" => 8, "372263364" => 5,
            "EVENT-1465" => 10, "EVENT-1468" or "EVENT-1471" or "EVENT-1472" or "369575154" => 1, "BTN-370062323" => null, _ => -1
        };
        return expected != -1 && State is "available" or "completed" or "active" or "closed" or "unknown" &&
            Completed == (State is "completed" or "active") &&
            (RefreshAfterMs == null || (Id == WeekendId && (State == "active" || ClaimBlocked) &&
                RefreshAfterMs is > 0 and <= 7_200_000)) &&
            (State != "active" || Id == "BTN-370062323") &&
            (!ClaimBlocked || (Id == "BTN-370062323" && State == "unknown" && !string.IsNullOrWhiteSpace(Detail))) &&
            !string.IsNullOrWhiteSpace(Badge) && Badge.Length <= 96 && !Badge.Any(char.IsControl) &&
            Detail is { Length: <= 512 } && !Detail.Any(char.IsControl) &&
            (Limit == expected || Limit == null && State is "closed" or "unknown") &&
            (Remaining == null ? State is "closed" or "unknown" or "active" :
                Remaining >= 0 && Remaining <= Limit && State is "completed" or "available" &&
                (Id == "EVENT-1465" || Completed == (Remaining == 0))) &&
            (SignedDays == null || Id == "EVENT-1465" && SignedDays is >= 0 and <= 28 &&
                Remaining == Math.Max(0, 10 - SignedDays.Value));
    }
}
