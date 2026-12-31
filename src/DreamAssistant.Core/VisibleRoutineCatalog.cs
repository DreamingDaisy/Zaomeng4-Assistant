using System.Text.Json;

namespace DreamAssistant.Core;

public readonly record struct RoutineMoment(DateTimeOffset At, RoutineCalendar? Calendar = null)
{
    public static implicit operator RoutineMoment(DateTimeOffset instant) => new(instant);
    public DateTimeOffset Beijing => At.ToOffset(TimeSpan.FromHours(8));
    public DateOnly Day => DateOnly.FromDateTime(Beijing.DateTime);
}

public sealed class RoutineCalendar
{
    private sealed record Period(string Key, DateTimeOffset Start, DateTimeOffset End, int[] Days);
    private readonly Dictionary<string,Period[]> periods;
    private RoutineCalendar(Period[] rows) => periods = rows.GroupBy(r=>r.Key).ToDictionary(g=>g.Key,g=>g.ToArray());

    // An empty live calendar is unknown. Only an offline profile uses the bundled dates.
    public static RoutineCalendar Parse(JsonElement source)
    {
        if (source.ValueKind!=JsonValueKind.Array || source.GetArrayLength()>2048) return new([]);
        try
        {
            var rows=source.Deserialize<Period[]>(JsonFormat.Options);
            if (rows==null || rows.Any(p=>p==null || string.IsNullOrEmpty(p.Key) || p.Key.Length>64 ||
                p.Start==default || p.End<p.Start || p.Days is not {Length:>=1 and <=7} ||
                p.Days.Any(day=>day is <0 or >6))) return new([]);
            return new(rows);
        }
        catch(JsonException) { return new([]); }
    }

    public bool Has(string key) => periods.ContainsKey(key);
    public bool Open(string key, RoutineMoment at, bool checkWeekday=true)
    {
        var instant=at.At.ToUnixTimeSeconds();
        return periods.TryGetValue(key,out var slots) && slots.Any(p=>
            instant>=p.Start.ToUnixTimeSeconds() && instant<=p.End.ToUnixTimeSeconds() &&
            (!checkWeekday || p.Days.Contains((int)at.Beijing.DayOfWeek)));
    }
}


public sealed record RoutineWindow(string Kind, DateOnly? Through = null, DateOnly? From = null)
{
    public bool IsVisible(DateTimeOffset now)
    {
        var day = DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime);
        return (From == null || day >= From) && (Through == null || day <= Through);
    }
}

// Display policy for the audited V59.6 rotation. Keep all bindings, saved
// selections and template ordering intact. Server checks still govern entry.
public static class VisibleRoutineCatalog
{
    private static readonly RoutineWindow Permanent = new("permanent");
    private static readonly RoutineWindow Weekly = new("weekly");
    private static readonly RoutineWindow Rotation = new("rotation");
    private static RoutineWindow Season(int month, int day, int year = 2026) =>
        new("seasonal", new(year, month, day));

    public static readonly DateTimeOffset NewYearPatch = new(2026,12,30,14,0,0,TimeSpan.FromHours(8));
    // Keys are definition IDs or current-event dungeon control IDs.
    public static IReadOnlyDictionary<string,RoutineWindow> Windows { get; } = Build();

    private static IReadOnlyDictionary<string,RoutineWindow> Build()
    {
        var result = new Dictionary<string,RoutineWindow>(StringComparer.Ordinal);
        foreach (var definition in DailyExecutionCatalog.Definitions)
            result[definition.DefinitionId] = definition.Operation == "time-reset" ? Weekly : Permanent;
        foreach (var binding in DailyExecutionCatalog.Workflows.SelectMany(w => w.Bindings))
            result[binding.DefinitionId] = Permanent;
        result["BTN-372553779"] = Season(11,11); // 九转炼丹仅在本次连接核实开放后展示
        result["RCP-013"] = new("web");
        result["RCP-014"] = Rotation;
        result["BTN-370062323"] = Weekly;
        result["372263364"] = Weekly;
        result["371299709"] = new("seasonal",new(2027,1,1),new(2026,12,17));
        result["372070188"] = new("seasonal",new(2026,12,23),new(2026,12,17)); // ZhuXie.showTime, not the reward removal date
        result["EVENT-1465"] = new("seasonal", new(2027,1,20), new(2026,12,24));
        result["EVENT-1471"] = new("seasonal",new(2027,1,1),new(2026,12,30));
        result["EVENT-1472"] = new("seasonal",new(2027,1,3),new(2027,1,1));
        result["369575154"] = new("seasonal",new(2027,1,10),new(2026,12,30));
        result["EVENT-1468"] = new("seasonal",new(2026,12,31),new(2026,12,17));
        result["RCP-009"] = result["BTN-370062318"] = Season(1,6,2027);
        result["RCP-010"] = result["BTN-370062319"] = Season(12,2);
        result["BTN-369941439"] = result["BTN-369941438"] = Season(12,23);
        result["BTN-369941435"] = Season(3,18); // 元宵
        result["BTN-369941436"] = Season(3,15); // 灵壶育种
        result["BTN-369941437"] = Season(4,6);  // 踏青
        result["BTN-372082728"] = Season(5,19);
        result["BTN-370300927"] = Season(6,21);
        result["BTN-371026622"] = Season(8,23);
        result["BTN-370598903"] = Season(9,2);
        result["BTN-371149071"] = Season(10,7); // Common.redPacketActivityId = 261183
        result["BTN-371119324"] = Season(10,11); // midAutumnActivity
        return new System.Collections.ObjectModel.ReadOnlyDictionary<string,RoutineWindow>(result);
    }

    private static readonly Dictionary<string,string> CalendarKeys = DailyExecutionCatalog.Definitions
        .Where(d=>d.Operation is "maze" or "sailing" or "fishing" or "fish-notes" or "yuanxiao" or
            "eliminate" or "dragon-boat" or "christmas-gift" or "yunxiao-sign" or
            "newyear-gift" or "newyear-double" or "compose-seed" or "summer-points" or "red-packet" or "moon-cake")
        .ToDictionary(d=>d.DefinitionId,d=>d.Operation)
        .Concat(new Dictionary<string,string> {
            ["BTN-372553779"]="alchemy",
            ["BTN-369941437"]="spring-ladder", ["BTN-371026622"]="summer-ladder",
            ["BTN-370062323"]="weekend-buff", ["372070188"]="zhu-xie",
            ["369575154"]="map:2081", ["371299709"]="map:1014", ["372263364"]="map:2173"
        }).ToDictionary(x=>x.Key,x=>x.Value);

    public static bool IsVisible(string definitionId, RoutineMoment now)
    {
        if (definitionId=="EVENT-1472" && (now.Beijing.Hour<13 || now.Beijing.Hour>=17)) return false;
        if (definitionId is "369575154" or "EVENT-1471" or "EVENT-1472" &&
            (!Windows[definitionId].IsVisible(now.At) || now.Beijing < NewYearPatch)) return false;
        if (now.Calendar is { } calendar && CalendarKeys.TryGetValue(definitionId,out var key))
            return calendar.Open(key,now,checkWeekday:key!="weekend-buff");
        if (definitionId=="BTN-372553779") return false;
        return Windows.TryGetValue(definitionId,out var window) && window.IsVisible(now.At);
    }

    public static bool WeekendAvailable(RoutineMoment now) =>
        now.Calendar?.Open("weekend-buff",now) ?? now.Beijing.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday or DayOfWeek.Sunday;

    private static readonly Dictionary<(uint,string),int> ActivityMaps =
        ActivityExecutionCatalog.Variants.ToDictionary(v=>(v.ControlId,v.Id),v=>v.Map.MapId);

    public static string? ActivityBlocker(uint id, RoutineMoment now, string variant="default")
    {
        if (!ActivityMaps.TryGetValue((id,variant),out int map)) return null;
        const string closed="活动已关闭，原配置已保留。";
        const string unknown="活动档期待核，未列入当期活动。原配置已保留。";
        if (now.Calendar is { } calendar)
        {
            var key=id==372070188 ? "zhu-xie" : $"map:{map}";
            if (map<0 || !calendar.Has(key)) return unknown;
            return calendar.Open(key,now) ? null : closed;
        }
        if (CurrentEventsCatalog.IsBundledDungeon(id,now)) return null;
        return Windows.TryGetValue(id.ToString(System.Globalization.CultureInfo.InvariantCulture), out var window)
            && !window.IsVisible(now.At) ? closed : unknown;
    }

    public static string? InactiveReason(TaskInstance task, RoutineMoment now)
    {
        if (task.Kind == "dungeon" && task.Dungeon is { } map) return ActivityBlocker(map.StageId, now, map.VariantId);
        if (now.Calendar is { } calendar && CalendarKeys.TryGetValue(task.DefinitionId,out var key) && !calendar.Has(key))
            return "官方档期待核，原配置已保留。";
        return Windows.ContainsKey(task.DefinitionId) && !IsVisible(task.DefinitionId,now)
            ? "当前不在开放时段，原配置已保留。" : null;
    }

    public static string Stamp(RoutineMoment now)
    {
        var tasks = Windows.Keys.Where(id=>IsVisible(id,now));
        var maps = ActivityMaps.Keys.Where(pair=>ActivityBlocker(pair.Item1,now,pair.Item2)==null);
        return $"{now.Day.DayNumber}|{WeekendAvailable(now)}|{string.Join(",",tasks)}|{string.Join(",",maps)}|{EventGuide.Stamp(now)}";
    }

    public static RoutinePlan Template(Catalog catalog,bool allActivities,RoutineMoment now)
    {
        if (!allActivities) return InSeason(DailyExecutionCatalog.CreateDailyTemplate(catalog),now);
        var plan=DailyExecutionCatalog.ClaimsLast(DailyExecutionCatalog.CreateCurrentTemplate(catalog));
        DailyExecutionCatalog.NewAdventure(plan.Tasks.Single(t=>t.DefinitionId=="RCP-008"));
        return InSeason(plan,now);
    }

    public static bool IsInSeason(TaskInstance task, RoutineMoment now) => InactiveReason(task, now) == null;

    public static RoutinePlan InSeason(RoutinePlan plan, RoutineMoment now) => new()
    {
        PlanId = plan.PlanId, SchemaVersion = plan.SchemaVersion, Name = plan.Name,
        Tasks = plan.Tasks.Where(t => IsInSeason(t, now)).ToList()
    };

    public static IReadOnlyList<TaskInstance> VisibleTasks(RoutinePlan plan, RoutineMoment now) =>
        plan.Tasks.Where(t => IsVisible(t.DefinitionId, now)).ToList().AsReadOnly();

    public static IReadOnlyList<ButtonDefinition> VisibleButtons(Catalog catalog, RoutineMoment now) =>
        catalog.Buttons.Where(b => FeatureOrganization.Locate(b).Area == "routine" && IsVisible(b.Id, now))
            .ToList().AsReadOnly();
}
