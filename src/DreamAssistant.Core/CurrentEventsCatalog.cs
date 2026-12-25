namespace DreamAssistant.Core;

public sealed record CurrentEventSpec(
    string Id, string Name, string Badge, string Kind, string Description, string PrimaryAction,
    uint? ControlId = null, string? DefinitionId = null, string DefaultRepeatMode = "fixed",
    int DefaultCount = 1, int? DefaultTargetIndex = null, bool DefaultDoNotClear = false,
    bool SupportsCountMode = false, bool SupportsCountInput = false, int MaxCount = 1);

// 2026-12-25 rotation. Keep historical bindings in the execution catalogs for saved plans.
public static class CurrentEventsCatalog
{
    public static IReadOnlyList<CurrentEventSpec> Items { get; } = Array.AsReadOnly<CurrentEventSpec>(
    [
        new("christmas", "热闹圣诞节", "圣诞活动 · 每日 3 次", "dungeon",
            "按今日剩余免费次数正常通关圣诞跑酷并领取活动奖励；也可一键加入当前方案。", "一键刷完今日",
            ControlId: 371299709, DefaultRepeatMode: "available", SupportsCountMode: true, MaxCount: 3),
        new("moyuan", "魔渊诛邪", "限时挑战 · 前 8 关", "dungeon",
            "从当前进度自动续打，一口气推进至第 8 关；第 9 关请在游戏内自行挑战。", "一键挑战前 8 关",
            ControlId: 372070188, DefaultRepeatMode: "available", DefaultDoNotClear: false),
        new("jile", "极乐试炼", "当期试炼 · 每周 5 次奖励", "dungeon",
            "正常通关极乐试炼领取奖励；默认 1 轮，可按需调整次数。", "立即刷取",
            ControlId: 372263364, DefaultCount: 1, SupportsCountInput: true, MaxCount: 5),
        new("theme", "主题挑战", "周期轮换 · 每日 3 次", "daily",
            "自动识别本期开放主题并正常通关领取奖励，默认刷 3 次第 4 关（主题币关）。", "一键刷本期主题",
            DefinitionId: "RCP-014", DefaultCount: 3, DefaultTargetIndex: 3, MaxCount: 3),
        new("weekend", "周末双倍加成", "周末福利", "action",
            "周五至周日一键领取官方双倍加成，也可加入当前方案。", "一键领取",
            DefinitionId: "BTN-370062323"),
        new("yunxiao", "云霄预热签到", "每日免费 · 1 月 20 日截止", "action",
            "仅签到今天，不消耗补签道具。累计签到 10 天后，云霄上线时请在首个云霄存档领取专属奖励。", "今日免费签到",
            DefinitionId: "EVENT-1465"),
        new("christmas-gift", "圣诞奇遇礼包", "每账号一次 · 12 月 31 日截止", "action",
            "免费领取熔炼石碎片、中级幸运符、法宝洗炼石和圣诞节烟花各 1 个。", "领取免费礼包",
            DefinitionId: "EVENT-1468")
    ]);

    public static readonly HashSet<uint> ActiveDungeonControlIds =
        Items.Where(s => s.Kind == "dungeon").Select(s => s.ControlId!.Value).ToHashSet();

    public static bool IsActiveDungeon(uint controlId) => ActiveDungeonControlIds.Contains(controlId);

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
        if (mode != spec.DefaultRepeatMode && !(spec.SupportsCountMode && mode == "fixed"))
            throw new ArgumentOutOfRangeException(nameof(repeatMode));
        var stage = QuickStage.Options(catalog).Single(s => s.Map.ControlId == spec.ControlId);
        var dungeon = stage.TaskFor(rounds, clear: !spec.DefaultDoNotClear);
        dungeon.Settings.RepeatMode = mode;
        // Exhausting today's free attempts must let the next event run.
        dungeon.Settings.OnInsufficient = "skip";
        return dungeon;
    }
}
