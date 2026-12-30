using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

internal sealed record BadgeInfo(string Text, string Tone, string? Tooltip = null)
{
    public string? Blocker => Tone is "locked" or "closed" ?
        string.IsNullOrWhiteSpace(Tooltip) ? Text : Tooltip : null;
}

internal readonly record struct QuotaBadgeResolver(GameResourceReadback? Data,
    IReadOnlyDictionary<string, CurrentEventLiveStatus>? Events, TimeBoatStatus? Boat, DateTimeOffset EventsAt = default)
{
    public BadgeInfo? Resolve(ButtonDefinition button)
    {
        if (button.OriginalControlId == 371992351) return Resolve(2126, out _);
        return FeatureOrganization.Locate(button).CanQueue
            ? Resolve(FeatureOrganization.CreateAction(button)) : Resolve(button.OriginalControlId);
    }

    public BadgeInfo? Resolve(TaskDefinition definition) => Resolve(definition.Create());

    public BadgeInfo? Resolve(TaskInstance task)
    {
        if (Data == null && Events == null && Boat == null) return null;
        if (task.Kind == "dungeon")
            return DungeonExecutionCatalog.Find(task) is { } map ? Resolve(map, out _) : null;
        var live = Events?.GetValueOrDefault(task.DefinitionId);
        if (live?.State == "closed") return Event(live);
        var op = DailyExecutionCatalog.Definition(task)?.Operation;
        if (op == "time-reset") return Reset(TimeBoatReset.For(task.DefinitionId));
        if (Data == null) return Event(live);

        var feature = op switch
        {
            "league-attack" or "league-drop" or "league-magic" or "league-health" => "union-buff",
            "quest-daily" => "daily-quest",
            "quest-wanted" => "wanted",
            "quest-shenyu" => "wanted-shenyu",
            "spiral-five" => "spiral",
            _ => op
        };
        if (feature != null && FeatureLock(feature) is { } blocked) return blocked;
        if (op == "theme") return EventQuota(live, MapQuota(2068));
        IReadOnlyList<int> entries = op switch
        {
            "three-stars" => [2003, 2020, 2046],
            "rescue-npc" => [2002, 2014, 2022],
            "spiral-five" => [2007],
            "dungeon-recipe" => DailyExecutionCatalog.EntryMaps(task),
            _ => []
        };
        if (entries.Count == 0) return Event(live) ?? FeatureQuota(feature);
        if (DailyExecutionCatalog.IsAllGuardian(task))
        {
            var gateQuotas = new List<BadgeInfo>();
            var gateBlockers = new List<BadgeInfo>();
            var unknownGates = new List<string>();
            foreach (int id in entries)
            {
                var status = Resolve(id, out var quota);
                if (status?.Blocker != null) gateBlockers.Add(status);
                else if (quota != null) gateQuotas.Add(quota);
                else unknownGates.Add(id == 2126 ? "城西周奖励次数待核实" :
                    $"{Maps.GetValueOrDefault(id)?.Name ?? "城门"}今日次数待核实");
            }
            int unlocked = entries.Count - gateBlockers.Count;
            if (unlocked == 0) return gateBlockers.FirstOrDefault();
            int available = gateQuotas.Count(q => q.Tone == "available");
            int unverifiedUnlocked = unknownGates.Count;
            var notes = gateQuotas.Select(q => q.Tooltip ?? q.Text)
                .Concat(gateBlockers.Select(b => b.Tooltip ?? b.Text))
                .Concat(unknownGates)
                .Where(t => !string.IsNullOrWhiteSpace(t)).Distinct();
            bool hasAvailable = available > 0 || unverifiedUnlocked > 0;
            string text = available > 0 && unverifiedUnlocked > 0 ? $"可打 {available} 门 · 待核 {unverifiedUnlocked} 门"
                : available > 0 ? $"可打 {available}/{entries.Count} 门"
                : unverifiedUnlocked > 0 ? $"已解锁 {unlocked}/{entries.Count} 门"
                : $"已打完（{unlocked}/{entries.Count} 门）";
            return new(text, hasAvailable ? "available" : "completed", string.Join("\n", notes));
        }
        var quotas = new List<BadgeInfo>();
        foreach (int id in entries)
        {
            var status = Resolve(id, out var quota);
            if (status?.Blocker != null) return status;
            if (quota != null) quotas.Add(quota);
        }
        // Independent targets (e.g. 福、禄、寿) can have different daily usage.
        // Show the next available target and retain the individual counts on hover.
        if (quotas.Count < 2) return quotas.FirstOrDefault();
        var next = quotas.FirstOrDefault(q => q.Tone == "available") ?? quotas[0];
        return next with
        {
            Tooltip = string.Join("\n", quotas.Select(q => q.Tooltip).Distinct())
        };
    }

    private static readonly Dictionary<int, ExecutableDungeon> Maps = DungeonExecutionCatalog.AllMaps
        .GroupBy(m => m.MapId).ToDictionary(g => g.Key, g => g.First());

    public BadgeInfo? Resolve(int mapId, out BadgeInfo? quota) =>
        Resolve(Maps.GetValueOrDefault(mapId) ?? new ExecutableDungeon(0, mapId, ""), out quota);

    public BadgeInfo? Resolve(uint controlId) =>
        DungeonExecutionCatalog.Maps.FirstOrDefault(m => m.ControlId == controlId) is { } map ? Resolve(map, out _) : null;

    public BadgeInfo? Resolve(ExecutableDungeon map, out BadgeInfo? quota)
    {
        quota = null;
        string? feature = map.MapId switch
        {
            0 => "zhu-xie", 2126 => "west-reward", 6026 => "xukong",
            2007 => "spiral", 6001 => "rohan",
            >= 2068 and <= 2079 or >= 2116 and <= 2119 => "theme",
            _ => map.QuotaGameId switch { 6001 => "rohan", 2007 => "spiral", _ => null }
        };
        var live = Events?.GetValueOrDefault(feature == "theme" ? "RCP-014" :
            map.ControlId.ToString(CultureInfo.InvariantCulture));
        if (live?.State == "closed") return Event(live);
        var recorded = FeatureQuota(feature) ?? MapQuota(map.MapId, map);
        // A newer missing/conflicting ledger must not revive an older 5/5 badge.
        quota = map.MapId == 2173 && Data != null &&
                (Data.IsOfficialSession && recorded == null && Data.ObservedAt >= EventsAt ||
                 live?.State == "unknown" && EventsAt >= Data.ObservedAt)
            ? new("周次数待核实", "muted", live?.State == "unknown" ? live.Detail : "请同步当前存档的本周奖励记录。")
            : EventQuota(live, recorded);
        if (Data == null) return quota;
        if (Lock(MapEligibilityCatalog.Check(map.MapId, Data)) is { } blocked) return blocked;
        foreach (int id in map.PreparationMaps ?? [])
            if (Lock(MapEligibilityCatalog.Check(id, Data)) is { } prep) return prep;
        return (feature == null ? null : FeatureLock(feature)) ?? quota;
    }

    private BadgeInfo? FeatureLock(string key) => Lock(MapEligibilityCatalog.CheckFeature(key, Data));

    private BadgeInfo? Lock(MapEligibilityResult result) => result.Allowed ? null : !result.Verified
        ? new("条件待核实", "locked", result.Detail + "请先同步存档资源。") : result.Code switch
    {
        "LevelNotMet" => new(result.Detail ?? "等级不足", "locked", $"等级不足（当前 Lv.{Data?.PlayerLevel}，{result.Detail}）"),
        "StageLocked" or "PrerequisiteNotMet" => new("未解锁", "locked", result.Detail),
        "BagSpaceInsufficient" => new("背包空位不足", "locked", $"{result.Detail}，当前剩余 {Data?.FreeItemSlots} 个。"),
        _ => new("未满足条件", "locked", result.Detail)
    };

    private BadgeInfo? MapQuota(int id, ExecutableDungeon? map = null)
    {
        if (Data == null) return null;
        map ??= Maps.GetValueOrDefault(id);
        var rows = Data.Quotas;
        var q = map is { QuotaGameId: > 0 } ? rows.FirstOrDefault(r => r.GameId == map.QuotaGameId) : null;
        q ??= rows.FirstOrDefault(r => r.GameId == id);
        if (q == null && map?.QuotaPool is { } pool) q = rows.FirstOrDefault(r => r.PoolId == pool);
        if (q == null || q.Limit == 999) return null;
        var badge = Describe(q);
        if (map is not { OwnQuotaLimit: > 0 } || q.GameId == id ||
            rows.FirstOrDefault(r => r.GameId == id) is not { } own) return badge;
        var target = Describe(own);
        return (own.Remaining == 0 ? target : badge) with { Tooltip = $"{badge.Tooltip}\n{target.Tooltip}" };
    }

    private static BadgeInfo Describe(GameQuotaObservation q)
    {
        var badge = Remaining(q.Period, q.Remaining, q.Limit);
        return badge with { Tooltip = $"{q.Name} · {badge.Text}" + (q.UsageRecorded ? "" : "（根据当前存档记录估算）") };
    }

    private static BadgeInfo Remaining(string period, long remaining, long limit)
    {
        string prefix = period == "weekly" ? "本周" : "今日";
        return remaining == 0 ? new($"{prefix}已用完 0/{limit}", "completed")
            : new($"{prefix}剩余 {remaining}/{limit}", "available");
    }

    private BadgeInfo? FeatureQuota(string? key)
    {
        if (key == null || Data?.FeatureQuotas?.GetValueOrDefault(key) is not { } q) return null;
        string tone = q.Remaining == 0 ? "completed" : "available";
        return key switch
        {
            "union-buff" => new(q.Remaining == 0 ? "今日免费已用" : $"今日免费 {q.Remaining}/{q.Limit}", tone),
            "west-reward" => new($"本周奖励 {q.Remaining}/{q.Limit}", tone,
                $"城西 · 本周奖励 {q.Remaining}/{q.Limit}。主关结算与两仪祖巫周宝箱分别核对。"),
            "zhu-xie" => new(q.Remaining == 0 ? "已完成前 8 关" : $"目标剩余 {q.Remaining}/{q.Limit}", tone),
            _ => Remaining(q.Period, q.Remaining, q.Limit)
        };
    }

    // The event page and the general resource poll refresh independently.
    // A closed period was already handled before checking eligibility.
    private BadgeInfo? EventQuota(CurrentEventLiveStatus? live, BadgeInfo? quota)
    {
        if (quota == null) return Event(live);
        if (live?.Remaining is not int left || live.Limit is not int limit || Data?.ObservedAt >= EventsAt)
            return quota;
        if (live.Id == "372070188")
            return new(left == 0 ? "已完成前 8 关" : $"目标剩余 {left}/{limit}", left == 0 ? "completed" : "available", live.Detail);
        return Remaining(live.Id == "372263364" ? "weekly" : "daily", left, limit) with { Tooltip = live.Detail };
    }

    private static BadgeInfo? Event(CurrentEventLiveStatus? live) => live == null ? null :
        new(live.Badge, live.State switch
        {
            "completed" or "active" => "completed", "closed" => "closed",
            "available" => "available", _ => "muted"
        }, live.Detail);

    public BadgeInfo? Reset(TimeBoatReset rule) => Boat switch
    {
        null => null,
        { Open: false } => new("今日未开放", "closed", "时光之舟仅在每周五、周六、周日开放。"),
        var s when s.ResetIds.Contains(rule.ResetId) => new("今日已重置", "completed"),
        var s when s.PlayerLevel < rule.MinLevel => new($"需 Lv.{rule.MinLevel}", "locked",
            $"等级不足（当前 Lv.{s.PlayerLevel}，需 Lv.{rule.MinLevel}）"),
        { Remaining: 0 } => new("次数已用完", "completed"),
        var s => new("可重置", "available", $"今日剩余 {s.Remaining}/{s.Total}")
    };
}

public partial class MainWindow
{
    private QuotaBadgeResolver Badges => AccountState.ResourceContext is { } context && context == shownResourceContext
        ? new(resourceReadback?.Save == context.Save &&
            (captureDirectory!=null || new RoutineMoment(resourceReadback.ObservedAt).Day==RoutineNow.Day)
            ? resourceReadback : null, VisibleEventStatus, timeBoatStatus, eventsSyncedAt)
        : default;

    private Border StatusBadge(BadgeInfo? info)
    {
        var badge = Pill(Text("", 11, true));
        badge.Margin = new(6, 2, 0, 2);
        SetBadge(badge, info);
        return badge;
    }

    private static string SetBadge(Border badge, BadgeInfo? info)
    {
        badge.Tag = info;
        badge.Visibility = info == null ? Visibility.Collapsed : Visibility.Visible;
        badge.ToolTip = info?.Tooltip;
        return SetLivePill(badge, info?.Text ?? "", info?.Tone ?? "muted");
    }

    private Border PageBadge(Func<QuotaBadgeResolver, BadgeInfo?> resolve)
    {
        var badge = StatusBadge(resolve(Badges));
        refreshPageActions += () =>
        {
            var info = resolve(Badges);
            if (!Equals(info, badge.Tag)) SetBadge(badge, info);
        };
        return badge;
    }

    private void UpdateStageStatus(WrapPanel panel, ExecutableDungeon? map)
    {
        panel.Children.Clear();
        if (map == null || Badges.Resolve(map, out var quota) is not { } status) return;
        var badge = StatusBadge(status);
        badge.Margin = new(0, 3, 6, 3);
        panel.Children.Add(badge);
        if (status.Blocker is not { } detail) return;
        if (quota != null) panel.Children.Add(StatusBadge(quota));
        var hint = Text(detail, 12, false, status.Tone == "locked" ? "ErrorBrush" : "MutedBrush");
        hint.VerticalAlignment = VerticalAlignment.Center;
        hint.Margin = new(4, 3, 0, 3);
        panel.Children.Add(hint);
    }
}
