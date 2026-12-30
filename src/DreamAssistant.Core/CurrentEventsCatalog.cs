namespace DreamAssistant.Core;

public sealed record CurrentEventSpec(
    string Id, string Name, string Badge, string Kind, string Description, string PrimaryAction,
    uint? ControlId = null, string? DefinitionId = null, string DefaultRepeatMode = "fixed",
    int DefaultCount = 1, int? DefaultTargetIndex = null, bool DefaultDoNotClear = false,
    bool SupportsCountMode = false, bool SupportsCountInput = false, int MaxCount = 1,
    bool IncludeInBatch = true);

// V59.7 rotation. Keep historical bindings in the execution catalogs for saved plans.
public static class CurrentEventsCatalog
{
    private static readonly IReadOnlyList<CurrentEventSpec> Rotation = Array.AsReadOnly<CurrentEventSpec>(
    [
        new("christmas", "热闹圣诞节", "圣诞活动 · 每日 3 次", "dungeon",
            "按今日剩余免费次数通关。活动道具可在游戏内送给小朋友，称号进度见活动指南。", "一键刷完今日",
            ControlId: 371299709, DefaultRepeatMode: "available", SupportsCountMode: true, MaxCount: 3),
        new("moyuan", "魔渊诛邪", "限时挑战 · 前 8 关", "dungeon",
            "从当前进度自动续打，一口气推进至第 8 关；第 9 关请在游戏内自行挑战。", "一键挑战前 8 关",
            ControlId: 372070188, DefaultRepeatMode: "available", DefaultDoNotClear: false),
        new("jile", "极乐试炼", "当期试炼 · 每周 5 次奖励", "dungeon",
            "30 级并通关不周山后可挑战，预留 2 个道具空格。奖励预览为花印 ×10、曼陀罗华香囊 ×1。", "立即刷取",
            ControlId: 372263364, DefaultCount: 1, SupportsCountInput: true, MaxCount: 5),
        new("theme", "主题挑战", "周期轮换 · 每日 3 次", "daily",
            "按本期主题挑战。默认刷第 4 关获取主题币，所有主题共用今日次数。", "一键刷本期主题",
            DefinitionId: "RCP-014", DefaultCount: 3, DefaultTargetIndex: 3, MaxCount: 3),
        new("weekend", "周末双倍加成", "周末福利", "action",
            "周五至周日分别核对掉宝率、灵魂和经验。三项生效时跳过，部分生效时暂停领取。", "一键领取",
            DefinitionId: "BTN-370062323"),
        new("yunxiao", "云霄预热签到", "每日免费 · 1 月 20 日截止", "action",
            "只签今天，不消耗补签道具。累计 10 天后，云霄上线时到首个云霄存档领专属奖励。", "今日免费签到",
            DefinitionId: "EVENT-1465"),
        new("christmas-gift", "圣诞奇遇礼包", "每账号一次 · 12 月 31 日截止", "action",
            "仅领取免费踏雪礼包，物品以实际回执为准。另售的圣诞礼包需 3,200 点券，助手不会购买。", "领取免费礼包",
            DefinitionId: "EVENT-1468"),
        new("newyear-gift", "元旦免费礼包", "免费 · 1 月 1 日截止", "action",
            "含还魂丹 ×3、3 级宝石袋、造梦西游烟花和大灵魂药剂。请留 1 个道具空格。", "领取免费礼包",
            DefinitionId: "EVENT-1471"),
        new("newyear-double", "元旦火爆双倍", "13:00–17:00", "action",
            "1 月 1 至 3 日每日一次。单独核对元旦掉宝率、灵魂和经验加成，周末双倍另计。", "领取当日加成",
            DefinitionId: "EVENT-1472"),
        new("xingtian", "时光之舟 · 挑战刑天", "每日 1 次 · 1 月 10 日截止", "dungeon",
            "三个难度共用次数。仅挑战剩余免费次数，不购买追加次数。", "免费挑战",
            ControlId: 369575154),
        new("maze", "迷宫寻宝", "消耗灵魂 · 单独添加", "action",
            "最多尝试前 3 格，出奖即停。每次解除冷却消耗 10,000 灵魂，合计最多 20,000 灵魂。", "核对并寻宝",
            DefinitionId: "BTN-370062318", IncludeInBatch: false)
    ]);

    // The seven live status rows have a fixed schema. The maze exposes only
    // observed board positions and an optional cooldown in the inventory view.
    internal static bool ExtraStatus(string id) => id is "EVENT-1471" or "EVENT-1472" or "369575154";
    internal const int StatusCount = 7;

    public static IReadOnlyList<CurrentEventSpec> ItemsAt(RoutineMoment now) =>
        Rotation.Where(s => VisibleRoutineCatalog.IsVisible(
            s.DefinitionId ?? s.ControlId!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), now))
            .ToList().AsReadOnly();

    public static IReadOnlyList<CurrentEventSpec> Items => ItemsAt(DateTimeOffset.UtcNow);

    public static HashSet<uint> ActiveDungeonControlIds =>
        Items.Where(s => s.Kind == "dungeon").Select(s => s.ControlId!.Value).ToHashSet();

    public static bool IsActiveDungeon(uint controlId) => IsActiveDungeonAt(controlId, DateTimeOffset.UtcNow);

    public static bool IsActiveDungeonAt(uint controlId, RoutineMoment now) =>
        ActivityExecutionCatalog.Variants.Any(v => v.ControlId==controlId &&
            VisibleRoutineCatalog.ActivityBlocker(controlId,now,v.Id)==null);

    internal static bool IsBundledDungeon(uint controlId, RoutineMoment now) =>
        Rotation.Any(s => s.Kind == "dungeon" && s.ControlId == controlId) &&
        VisibleRoutineCatalog.IsVisible(controlId.ToString(System.Globalization.CultureInfo.InvariantCulture), now);

    public static TaskInstance CreateTask(Catalog catalog, CurrentEventSpec spec, int? count = null,
        string? repeatMode = null, int? targetIndex = null)
    {
        int rounds = count ?? spec.DefaultCount;
        if (rounds < 1 || rounds > spec.MaxCount) throw new ArgumentOutOfRangeException(nameof(count));
        if (spec.Kind == "action")
        {
            var action = FeatureOrganization.CreateAction(catalog.Button(spec.DefinitionId!));
            action.Settings.DoNotClear = spec.DefaultDoNotClear;
            return action;
        }
        if (spec.Kind == "daily")
        {
            var task = catalog.Task(spec.DefinitionId!).Create();
            int target = targetIndex ?? spec.DefaultTargetIndex!.Value;
            if (target is < 0 or > 3) throw new ArgumentOutOfRangeException(nameof(targetIndex));
            task.Enabled = true;
            task.Values["target"] = target;
            task.Values["count"] = rounds;
            task.Settings.DoNotClear = spec.DefaultDoNotClear;
            return task;
        }

        string mode = repeatMode ?? spec.DefaultRepeatMode;
        if (mode != spec.DefaultRepeatMode && !(spec.SupportsCountMode && mode == "fixed") &&
            !(spec.ControlId == 372263364 && mode == "available" && !spec.DefaultDoNotClear))
            throw new ArgumentOutOfRangeException(nameof(repeatMode));
        var stage = QuickStage.Options(catalog).Single(s => s.Map.ControlId == spec.ControlId);
        var dungeon = stage.TaskFor(rounds, clear: !spec.DefaultDoNotClear);
        dungeon.Settings.RepeatMode = mode;
        // Exhausting today's free attempts must let the next event run.
        dungeon.Settings.OnInsufficient = "skip";
        return dungeon;
    }
}
