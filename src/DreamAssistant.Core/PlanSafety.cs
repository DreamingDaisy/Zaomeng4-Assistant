namespace DreamAssistant.Core;

public static class PlanSafety
{
    // External files and offline templates do not grant permissions for a save.
    internal static void ResetPermissions(TaskInstance task)
    {
        var d = task.Daily;
        task.Settings.AllowPointCurrency = task.Settings.AllowActivityItems = false;
        task.Settings.PointBudget = 0;
        d.AllowItems = d.AllowContribution = d.AllowSouls = d.AllowCooldownPurchase = false;
        d.ItemLimit = d.ContributionBudget = 0;
        d.SoulBudget = 0;
        d.DisassembleFeathers = d.UpgradeDifficulty = false;
        d.ReceiveAlchemyMaterials = null;
        d.PetTeam = ["", "", ""];
    }

    internal static IReadOnlyList<TaskInstance> PrepareImport(RoutinePlan copy)
    {
        var reviewed = new List<TaskInstance>();
        foreach (var task in copy.Tasks)
        {
            var d = task.Daily;
            if (QuickDailyPlan.ExtraCosts(task) != null || d.AllowSouls || d.AllowCooldownPurchase ||
                d.SoulBudget != 0 || d.ItemLimit != 0 || d.ContributionBudget != 0 || task.Settings.PointBudget != 0 ||
                d.PetTeam.Any(p => p.Length > 0) || DailyExecutionCatalog.Definition(task)?.Operation == "spend-souls")
            {
                task.Enabled = false;
                reviewed.Add(task);
            }
            ResetPermissions(task);
        }
        return reviewed.AsReadOnly();
    }

    // Match daily_operations.py. A maze run can clear cooldown at most twice.
    public const long ShopPrice = 5_000_000;
    public const long MazeCooldown = 10_000;

    public static string? Preview(RoutinePlan executable, Func<TaskInstance, string> label)
    {
        long souls = 0, points = 0, contribution = 0, items = 0;
        bool dynamicPrice = false, hasMaze = false;
        var lines = new List<string>();
        foreach (var task in executable.Tasks.Where(t => t.Enabled && !DailyExecutionCatalog.IsLocalSurvival(t)))
        {
            var notes = new List<string>();
            if (task.Kind=="dungeon" && DungeonExecutionCatalog.Find(task) is { } map &&
                (!task.Settings.DoNotClear || DungeonExecutionCatalog.IsSpiral(map)))
            {
                var scope = task.Settings.RepeatMode switch {
                    "fixed" => $"计划 {task.Settings.RepeatCount:N0} 轮",
                    "available" => "按可用次数或资源执行",
                    _ => "手动停止"
                };
                notes.Add($"按通关模式结算，可能改变存档进度（{scope}）");
            }
            int count = task.Daily.Count;
            void FixedCost(long price, int times)
            {
                long amount = price * times;
                souls += amount;
                notes.Add($"灵魂 {price:N0} × {times} = {amount:N0}");
            }
            switch (DailyExecutionCatalog.Definition(task)?.Operation)
            {
                case "spend-souls": FixedCost(ShopPrice, count); break;
                case "league-donate": FixedCost(1_000, count); break;
                case "maze": hasMaze = true; notes.Add("最多开 3 格，出奖即停，最多解除 2 次冷却"); FixedCost(MazeCooldown, 2); break;
                case "learn": dynamicPrice = true; notes.Add($"学艺 {count} 次，灵魂按师徒天数和 VIP 等级计算"); break;
                case "secret-shop":
                    dynamicPrice = true;
                    notes.Add(task.Daily.ShopSummary()+"，按实时商品报价花费灵魂，不花点券，不买次数");
                    break;
                case "dice-4399":
                    notes.Add(task.Daily.AllowItems ? $"每次投掷消耗 1 枚骰子，最多 {Math.Min(count,task.Daily.ItemLimit)} 枚" : "未允许使用骰子");
                    break;
            }
            if (DailyExecutionCatalog.Definition(task)?.Operation=="secret-shop")
            {
                lines.Add(label(task)+" · "+string.Join("，",notes));
                continue;
            }
            if (task.Settings.AllowPointCurrency) points += task.Settings.PointBudget;
            if (task.Daily.AllowContribution) contribution += task.Daily.ContributionBudget;
            if (task.Daily.AllowItems) items += task.Daily.ItemLimit;
            if (QuickDailyPlan.ExtraCosts(task) is { } extra) notes.Add(extra);
            if (notes.Count > 0) lines.Add(label(task) + " · " + string.Join("，", notes));
        }
        if (lines.Count == 0) return null;
        var totals = new List<string>();
        if (souls > 0) totals.Add($"已知灵魂预计 {souls:N0}");
        if (dynamicPrice) totals.Add("动态灵魂费用待定，未计入合计");
        if (points > 0) totals.Add($"点券上限合计 {points:N0}");
        if (items > 0) totals.Add($"道具上限合计 {items:N0}");
        if (contribution > 0) totals.Add($"贡献上限合计 {contribution:N0}");
        if (hasMaze) totals.Add("迷宫按每项最多 20,000 灵魂估算，实际费用取决于开格结果和冷却状态。");
        if (dynamicPrice) totals.Add("动态费用按实际余额检查，预估金额不设扣费上限。");
        return string.Join("\n", totals.Concat(lines));
    }
}
