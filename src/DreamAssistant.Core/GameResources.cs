namespace DreamAssistant.Core;

public sealed record GameQuotaObservation(int GameId, string Name, string Family, long Remaining,
    long Used, long Limit, string Period, string PoolId, bool UsageRecorded = false);

public sealed record FeatureQuotaObservation(int Used, int Limit, string Period)
{
    public int Remaining => Math.Max(0, Limit - Used);
}

// Runtime readback only. Never serialized with configuration or diagnostics.
public sealed record GameResourceReadback(GameSaveKey Save, DateTimeOffset ObservedAt,
    IReadOnlyDictionary<string, ResourceObservation> Values, IReadOnlyList<GameQuotaObservation> Quotas)
{
    public RoutineCalendar? Calendar { get; init; }
    public bool IsOfficialSession { get; init; }
    public int? PlayerLevel { get; init; }
    // null = no history supplied. An empty set is a verified new save.
    public IReadOnlySet<int>? PassedMapIds { get; init; }
    public int? FreeItemSlots { get; init; }
    public int? DiceStock { get; init; }
    public bool? ReceiveAlchemyMaterials { get; init; }
    public IReadOnlyDictionary<string, FeatureQuotaObservation>? FeatureQuotas { get; init; }
}
