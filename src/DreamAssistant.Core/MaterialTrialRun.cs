using System.Text.Json;
using System.Text.Json.Serialization;

namespace DreamAssistant.Core;

public sealed record MaterialDrop(uint ItemId, string Name, int Quantity)
{
    [JsonIgnore]
    public string DisplayName => ItemDisplayNames.Get(ItemId, Name);
}
public sealed record MaterialTrialReply(Guid RunId, string Status, string? Error, int? RewardRows,
    IReadOnlyList<MaterialDrop>? Drops = null, long? PointsSpent = 0, string PointStatus = "free", bool PartialDropDetails = false)
{
    public GuardianBagSpace? GuardianCapacity { get; init; }
}

// Read-only diagnostics sampled at the start of the corresponding gate.
// A malformed optional snapshot must not change a confirmed settlement.
public sealed record GuardianBagSpace(int FeatherRequired,int? FeatherFree,int ItemRequired,int? ItemFree)
{
    public static GuardianBagSpace? Read(JsonElement trial,int mapId)
    {
        if(trial.ValueKind!=JsonValueKind.Object || !trial.TryGetProperty("guardianCapacity",out var obj) ||
            obj.ValueKind!=JsonValueKind.Object)return null;
        static int Field(JsonElement value,string key,bool nullable=false)
        {
            if(!value.TryGetProperty(key,out var item))return -2;
            if(nullable && item.ValueKind==JsonValueKind.Null)return -1;
            return item.ValueKind==JsonValueKind.Number && item.TryGetInt32(out var n) && n is >=0 and <=100000 ? n:-2;
        }
        int f=Field(obj,"featherRequired"),i=Field(obj,"itemRequired"),
            free=Field(obj,"featherFree",true),bag=Field(obj,"itemFree",true);
        if(free < -1 || bag < -1 || !(mapId switch
        {
            2034=> f==11 && i==0,
            2054=> f==10 && i is >=0 and <=1,
            2067 or 2080=> f==5 && i is >=0 and <=2,
            2126=> f==0 && i==3,
            _=>false
        }))return null;
        return new(f,free<0?null:free,i,bag<0?null:bag);
    }

    public string Describe()
    {
        static string Space(string label,int needed,int? left)=>label+"预留 "+needed+" 格，"+
            (left.HasValue?$"剩余 {left} 格":"空位待核实");
        var parts=new List<string>();
        if(FeatherRequired>0)parts.Add(Space("羽毛",FeatherRequired,FeatherFree));
        if(ItemRequired>0)parts.Add(Space("道具",ItemRequired,ItemFree));
        return "入场前"+string.Join("。",parts)+"。";
    }
}

public static class MaterialDropDetails
{
    public static bool Valid(IReadOnlyList<MaterialDrop>? drops) => drops is null ||
        drops.Count <= 128 && drops.All(d => d is not null && d.ItemId > 0 &&
            !string.IsNullOrWhiteSpace(d.Name) && d.Name.Length <= 96 && !d.Name.Any(char.IsControl) &&
            d.Quantity is > 0 and <= 10000) && drops.Sum(d => (long)d.Quantity) <= 10000 &&
        drops.Select(d => d.ItemId).Distinct().Count() == drops.Count;
}

// Deliberately small first live capability. Does not silently reinterpret a
// configured batch as a single run, or support currency/clear options it ignores.
public static class MaterialTrialCapability
{
    public const uint OriginalControl = 0x16276fa8;
    public static string? Blocker(TaskInstance task)
    {
        return DungeonExecutionCatalog.Blocker(task);
    }
}

// No account, token, server object identity, balance or raw payload on disk.
// A crash or exit with an unfinished run must remain uncertain after restart.
public sealed record MaterialRunRecord(Guid RunId, DateTimeOffset StartedAt, DateTimeOffset? EndedAt,
    string Status, string Stage, bool Attempted, bool Confirmed, string? Reason, int? RewardRows,
    IReadOnlyList<MaterialDrop>? Drops = null, string MapName = "幽都鬼城", Guid? BatchId = null, int Round = 1, bool DoNotClear = true, Guid? TaskId = null, int DropProjectionVersion = 0, int ExpectedPointCost = 0, long? PointsSpent = 0, string PointStatus = "free",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool PartialDropDetails = false,
    int PhaseIndex = 0, int PhaseCount = 0)
{
    [JsonIgnore] public bool ValidPhase => PhaseIndex==0 && PhaseCount==0 ||
        PhaseCount is >=1 and <=128 && PhaseIndex>=1 && PhaseIndex<=PhaseCount;
}

public sealed class MaterialRunJournal
{
    private readonly string path;
    private static bool Invalid(MaterialRunRecord r) => r is null || r.RunId == Guid.Empty || !r.ValidPhase || string.IsNullOrWhiteSpace(r.MapName) ||
            r.Status is not ("running" or "completed" or "rejected" or "uncertain") ||
            r.Confirmed && (r.Status != "completed" || r.EndedAt is null) ||
            r.ExpectedPointCost<0 || r.PointsSpent is <0 or >9007199254740991L || r.PointStatus is not ("free" or "pending" or "confirmed" or "unknown" or "mismatch") ||
            !MaterialDropDetails.Valid(r.Drops) || r.Drops is not null && !r.Confirmed || r.PartialDropDetails && r.Drops is not { Count: > 0 };
    public MaterialRunJournal(string directory) => path = Path.Combine(directory, "material-runs.json");
    public IReadOnlyList<MaterialRunRecord> Read()
    {
        if (!File.Exists(path)) return [];
        if (new FileInfo(path).Length > RunJournalFile.PhaseLimit) throw new InvalidDataException("运行记录过大。");
        var records = JsonSerializer.Deserialize<List<MaterialRunRecord>>(File.ReadAllText(path), JsonFormat.Options)
            ?? throw new InvalidDataException("运行记录无效。");
        if (records.Count > 100 || records.Any(r => Invalid(r)) ||
            records.Select(r => r.RunId).Distinct().Count() != records.Count) throw new InvalidDataException("运行记录无效。");
        return records.Select(r => r.DropProjectionVersion<2 && DungeonExecutionCatalog.HadMissingBossPhase(r.MapName) ? r with {
            Drops=null, PartialDropDetails=false, Reason="旧记录只包含首关的掉落。"
        } : r.DropProjectionVersion == 0 && r.MapName.StartsWith("噩梦", StringComparison.Ordinal) && r.Drops is { Count: 0 } ? r with { Drops = null } : r).Select(r => r.EndedAt is null ? r with { Status = "uncertain", Stage = "interrupted", Confirmed = false, PointsSpent=r.PointStatus=="pending"?null:r.PointsSpent,PointStatus=r.PointStatus=="pending"?"unknown":r.PointStatus, Reason = "上次运行中断，结果未确认。" } : r).ToList();
    }
    public void Write(MaterialRunRecord record)
    {
        if (Invalid(record)) throw new InvalidDataException("掉落记录无效。");
        var records = Read().Where(r => r.RunId != record.RunId).Prepend(record).Take(100).ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        RunJournalFile.Write(path,records,RunJournalFile.PhaseLimit);
    }
}
