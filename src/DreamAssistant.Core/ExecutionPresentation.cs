namespace DreamAssistant.Core;

// Transient presentation only. Never infer a failure from a translated message.
public enum OutputTone { Info, Success, Review, Error }

public static class ExecutionPresentation
{
    public static OutputTone StepTone(DailyStepRecord step)
    {
        if (step.Status == "uncertain" || step.PointStatus is "unknown" or "mismatch")
            return OutputTone.Error;
        if (step.Status == "rejected" && !DailyHistory.IsSkip(step.Outcome))
            return step.Code is > 0 ? OutputTone.Error : OutputTone.Review;
        if (step.UnknownRewardParts > 0 || step.PointStatus == "pending" ||
            step.Status == "confirmed" && step.Rewards == null && !step.HistorySummarized)
            return OutputTone.Review;
        return step.Status == "confirmed" ? OutputTone.Success : OutputTone.Info;
    }

    public static OutputTone TaskTone(DungeonTaskProgress task, int unknownParts = 0)
    {
        if (task.Status is "uncertain" or "rejected" || task.UnknownPointCharges > 0 ||
            task.DailySteps?.Any(s => StepTone(s) == OutputTone.Error) == true)
            return OutputTone.Error;
        if (unknownParts > 0 || task.Status is "partial" or "not-started" or "not-eligible" or "insufficient" ||
            task.DailySteps?.Any(s => StepTone(s) == OutputTone.Review) == true)
            return OutputTone.Review;
        return task.Status is "completed" or "exhausted" && task.Confirmed > 0
            ? OutputTone.Success : OutputTone.Info;
    }

    public static OutputTone RunTone(DungeonExecutionRecord run)
    {
        if (run.Status == "uncertain" || run.Status == "rejected" && run.Attempts > 0 ||
            run.Tasks.Any(t => TaskTone(t) == OutputTone.Error)) return OutputTone.Error;
        if (run.Status is "partial" or "rejected" || run.UnknownDropRounds > 0 || run.UnknownDropPhases > 0 ||
            run.UnknownDailyParts > 0 || run.Tasks.Any(t => TaskTone(t) == OutputTone.Review))
            return OutputTone.Review;
        return run.Status == "completed" && run.Confirmed > 0 ? OutputTone.Success : OutputTone.Info;
    }

    // Older histories (including the 22-step recipe) have a different layout
    // and did not reliably distinguish local checks from actual submissions.
    private static bool IsLiveness(DungeonTaskProgress task) =>
        task.Kind == "daily" && task.DailySteps is { Count: > 0 } steps &&
        DailyExecutionCatalog.Workflows.Any(f => DailyExecutionCatalog.IsLiveness(f.Key) &&
            f.Name == task.Name && f.Steps.Count == task.Planned && f.Steps[0].Name == steps[0].Name);

    private static bool MissingCondition(DailyStepRecord step) =>
        step is { Status: "rejected", Code: 0, Outcome: "StateUnverified" };

    // Attempts counts checked steps for ordering and the 10,000 step budget.
    // Only confirmed replies and explicit remote refusals prove a submission.
    public static string? LivenessCounts(DungeonTaskProgress task)
    {
        if (!IsLiveness(task) || task.DailySteps is not { Count: > 0 } steps) return null;
        int missing = steps.Count(MissingCondition);
        int replies = steps.Count(s => s.Status == "confirmed" || s is { Status: "rejected", Code: > 0 });
        bool unresolved = steps.Any(s => s.Status is "pending" or "uncertain");
        string sent = unresolved ? $"已收到回执 {replies} 次" : $"已提交 {replies} 次";
        return $"检查 {steps.Count} 项 · {sent} · 确认 {task.Confirmed} 次" +
            (missing > 0 ? $" · {missing} 项待核实" : "");
    }

    public static string? CheckedSteps(DungeonExecutionRecord run) =>
        run.Tasks.Count == 1 ? LivenessCounts(run.Tasks[0]) :
        run.Tasks.Any(IsLiveness) ? $"处理 {run.Attempts:N0} 步（含本地核对） · 确认 {run.Confirmed:N0} 次" : null;

    public static int MissingLivenessChecks(DungeonExecutionRecord run) =>
        run.Tasks.Where(IsLiveness).Sum(t => t.DailySteps!.Count(MissingCondition));

    public static string Progress(DungeonExecutionRecord run)
    {
        if (run.Status == "partial" && MissingLivenessChecks(run) is > 0 and var missing)
            return $"未全部完成 · 活跃记录有 {missing} 项待核实";
        if(run.Status!="running" && run.Tasks.All(IsSkipped) &&
            run.Tasks.Any(t=>t.DailySteps!.Any(s=>DailyHistory.DiceSkip(s)!=null)))
            return run.Tasks.Count==1 ? TaskState(run.Tasks[0]) : "本批没有可执行的步骤，已跳过";
        if(run.Status!="running" && run.Tasks.All(IsSkipped) && run.Tasks.Any(NoMatchingWanted))
            return run.Tasks.Count==1 ? "没有符合条件的悬赏，已跳过" : "本批没有需要执行的任务，已跳过";
        if(run.Status!="running" && run.Tasks.All(IsSkipped) && run.Tasks.Any(HasLockedGate))
            return "本次没有可挑战的目标，部分城门尚未解锁";
        if(run.Status!="running" && run.Tasks.Count>0 && run.Tasks.All(IsSkipped) && run.Tasks.All(t=>t.Name.Contains("神秘商店")))
            return TaskState(run.Tasks[0]);
        if(run.Status!="running")return run.Tasks.All(IsSkipped)?(run.Tasks.SelectMany(t=>t.DailySteps??[]).Any(s=>s.Outcome=="NoAvailableAttempts")?"免费挑战次数已用完":"本次无需重复执行"):run.Stage;
        var task=run.Tasks[run.TaskIndex];
        return task.Name+(run.Round>0?$" · {run.Round:N0}"+(task.Planned>0?$" / {task.Planned:N0}":" 轮"):" · 准备中");
    }
    public static string GainName(string resource)=>resource switch { "arena-coins"=>"竞技币","pet-arena-points"=>"斗宠积分",_=>resource };
    public static bool IsSkipped(DungeonTaskProgress task)=>task.Status=="completed" && task.DailySteps is {Count:>0} steps &&
        steps.All(s=>s.Status=="rejected" && DailyHistory.IsSkip(s.Outcome));
    private static bool NoMatchingWanted(DungeonTaskProgress task) =>
        task.DailySteps?.Any(s=>s.Outcome=="NoMatchingWanted")==true;
    private static bool HasLockedGate(DungeonTaskProgress task) =>
        task.DailySteps?.Any(s=>s.Outcome=="NoAvailableAttempts" && s.Detail?.Contains("尚未解锁")==true)==true;
    public static string TaskState(DungeonTaskProgress task)
    {
        if (task.Status is "partial" or "not-eligible" && IsLiveness(task) &&
            task.DailySteps?.Any(MissingCondition) == true)
            return task.Confirmed > 0 ? "已领取部分奖励，仍有条件待核实" : "活跃条件未核实，请刷新后核对";
        if(task.Status=="completed" && task.DailySteps?.Any(s=>s.Outcome=="LivenessSkipped")==true)
            return IsSkipped(task) ? "已跳过 · 无可确认的活跃奖励" : "已领取可核实的活跃奖励，其余已跳过";
        if(task.Status=="completed" && NoMatchingWanted(task))
            return IsSkipped(task) ? "已跳过 · 暂无匹配悬赏" : "已完成匹配的悬赏";
        if(task.Status=="completed" && HasLockedGate(task))
            return IsSkipped(task) ? "已跳过 · 部分城门尚未解锁" : "已完成可挑战城门，部分城门尚未解锁";
        if(task.DailySteps is {Count:>0} closed && closed.All(s=>s.Status=="rejected" && s.Outcome=="NotOpen"))return "未开放，已跳过";
        if(task.Status=="completed" && task.Name.Contains("神秘商店") && task.DailySteps is {Count:>0} shop)
        {
            if(shop.Any(s=>s.Outcome=="NoAvailableAttempts"))return task.Confirmed==0 ? "已跳过 · 暂无可购买商品或次数" : "其余商品或次数不可用";
            if(shop.Any(s=>s.Outcome=="AlreadyCompleted"))return task.Confirmed==0 ? "已跳过 · 今日购买已达标":"已补足今日购买次数";
        }
        if (task.Status=="completed" && task.DailySteps is {Count:>0} steps &&
            steps.Select(DailyHistory.DiceSkip).Where(s=>s!=null).Distinct().ToArray() is {Length:>0} dice)
            return (IsSkipped(task) ? "已跳过 · " : "已完成可执行步骤 · ") + string.Join("，",dice);
        if(IsSkipped(task) && task.Name.Contains("群组"))return "已签到 · 无需重复执行";
        if(IsSkipped(task))return task.DailySteps!.Any(s=>s.Outcome=="NoAvailableAttempts") ? "已跳过 · 免费次数已用完" : "已跳过 · 无需重复执行";
        if(task.Status=="completed" && task.Planned>task.Confirmed)
        {
            if(task.DailySteps?.Any(s=>s.Outcome=="NoAvailableAttempts")==true)
                return task.Confirmed>0 ? "其余步骤免费次数已用完" : "免费次数已用完";
            if(task.DailySteps?.Any(s=>s.Outcome=="AlreadyCompleted")==true)return "其余步骤无需重复执行";
            return "未全部完成";
        }
        return task.Status switch {
            "completed"=>"已完成","partial" when task.Kind=="dungeon"=>"部分完成",
            "partial"=>"部分步骤未完成","not-eligible"=>"本次未完成，请查看步骤结果",
            "running"=>"执行中","stopped"=>"已停止","waiting"=>"未执行","not-started"=>"未开始","exhausted"=>"按资源结束",
            "insufficient"=>"资源不足，剩余未执行","rejected"=>"未获接受","uncertain"=>"结果未确认",_=>"需要核对"
        };
    }
    public const string WestRewardNote="城西主关已结算。两仪祖巫的每周宝箱需另行核对，未计入本次收益。";
    public static bool WestSettled(DungeonTaskProgress task) =>
        task.Kind=="dungeon" ? task.Name=="守卫须弥山·城西" && task.Confirmed>0 :
        task.DailySteps?.Any(s=>s.Status=="confirmed" && s.Name.StartsWith("守卫须弥山·城西",StringComparison.Ordinal))==true;

    public static string TaskLine(DungeonTaskProgress task)
    {
        string planned=task.Planned==0 ? task.RepeatMode=="available" ? "按可用资源/次数" : "手动停止" : task.Planned.ToString("N0");
        string counts=LivenessCounts(task) is { } checkedRows ? " · "+checkedRows :
            IsSkipped(task) || task.Kind=="daily" && task.Attempts==0 ? "" : $" · 确认 {task.Confirmed:N0} / {planned}"+(task.Kind=="daily"?" 步":"");
        string fee=task.PointBudget>0 ? $" · 点券 {task.PointsSpent:N0} / 上限 {task.PointBudget:N0}" : "";
        var issue=task.DailySteps?.LastOrDefault(s=>s.Status is "uncertain" or "rejected" &&
            !DailyHistory.IsSkip(s.Outcome));
        string? reason=task.EndReason??issue?.Detail;
        if(issue!=null && string.IsNullOrWhiteSpace(reason))
            reason=issue.Status=="uncertain"?"无法核实回执，请核对游戏内记录。":DailyHistory.Status(issue);
        string code=issue?.Code is >0 && reason?.Contains(issue.Code.Value.ToString())!=true ? $" · 服务器代码 {issue.Code}" : "";
        return task.Name+counts+" · "+TaskState(task)+fee+code+(string.IsNullOrWhiteSpace(reason)?"":" · "+reason);
    }
    public static string StepLine(DailyStepRecord step)
    {
        // A stage-specific refusal already includes the original code.
        // Keep the generic fallback for old records without that context.
        bool detailedRefusal = step.Status=="rejected" && step.Code is >0 &&
            step.Detail?.Contains($"（代码 {step.Code}）",StringComparison.Ordinal)==true;
        var parts=new List<string>{detailedRefusal ? step.Name : step.Name+" · "+DailyHistory.Status(step)};
        if (!string.IsNullOrWhiteSpace(step.Detail))parts.Add(step.Detail);
        if (step.HistorySummarized)parts.Add("物品明细已精简，请查看批次合计");
        else if (step.Rewards is {Count:>0})parts.Add(string.Join("、",step.Rewards.Select(d=>$"{d.DisplayName} × {d.Quantity:N0}")));
        else if (step.Status=="confirmed" && step.Rewards==null)parts.Add("物品奖励明细未读取");
        if(step.Gains is {Count:>0})parts.Add(string.Join("、",step.Gains.Select(g=>$"{GainName(g.Resource)} +{g.Amount:N0}")));
        if(step.PointStatus is "unknown" or "pending")parts.Add("点券支出未确认");
        else if(step.PointsSpent>0 || step.PointStatus=="mismatch")
            parts.Add($"点券支出 {step.PointsSpent:N0}"+(step.PointStatus=="mismatch"?"（与预计费用不一致）":""));
        if(step.Costs is {Count:>0})parts.Add(string.Join("、",step.Costs.Select(c=>
            (c.Resource switch {"souls"=>"灵魂","contribution"=>"贡献",_=>"道具"})+$"支出 {c.Amount:N0}")));
        if(step.UnknownRewardParts>0)parts.Add($"有 {step.UnknownRewardParts} 处结算明细待核");
        return string.Join("\n",parts);
    }
    public static IReadOnlyList<DailyStepRecord> VisibleDailySteps(DungeonTaskProgress task)
    {
        var steps = task.DailySteps ?? [];
        if (task.Status != "completed" || steps.Count == 0 ||
            !steps[0].Name.StartsWith("读取并继续生存大冒险", StringComparison.Ordinal)) return steps;
        int end = steps.Count;
        while (end > 1 && steps[end - 1] is { Outcome: "AlreadyCompleted", PointsSpent: 0, PointStatus: "free", Detail: null,
            UnknownRewardParts: 0 } step && step.Rewards is not { Count: > 0 } && step.Costs is not { Count: > 0 } && step.Gains is not { Count: > 0 }) end--;
        return end == steps.Count ? steps : steps.Take(end).ToArray();
    }
    public static IReadOnlyList<DailyResourceGain> Gains(IEnumerable<DailyStepRecord> steps)=>steps
        .Where(s=>s.Status=="confirmed" || s.Outcome=="Partial").SelectMany(s=>s.Gains??[])
        .GroupBy(g=>g.Resource).Select(g=>new DailyResourceGain(g.Key,g.Sum(x=>x.Amount))).ToArray();
}

public sealed record TaskRewardSummary(string Name,string Status,int Confirmed,int Planned,
    IReadOnlyList<MaterialDrop> Drops,IReadOnlyList<DailyResourceGain> Gains,int UnknownParts,string? Reason=null,bool Skipped=false,string? StateLabel=null,int MissingRounds=0,bool WestMain=false,bool NoSettlement=false)
{
    public OutputTone Tone { get; init; }
    public string? CheckSummary { get; init; }
    public string Text => Name+" · "+(Skipped?"已跳过":StateLabel??Status switch { "completed"=>"已完成","exhausted"=>"已结束","stopped"=>"已停止","partial"=>"部分完成","uncertain"=>"结果未确认",_=>"未完成" })+
        (CheckSummary != null ? "\n"+CheckSummary : Skipped || NoSettlement || Status=="not-started"?"":$"（{Confirmed:N0}"+(Planned>0?$" / {Planned:N0}":"")+"）")+
        (Reason is null?"":"\n"+Reason)+(Skipped || NoSettlement || Status=="not-started"?"":"\n本项累计收益："+
        (Drops.Count+Gains.Count==0?(UnknownParts>0?"明细未读取":Confirmed==0 || (Status is not ("completed" or "exhausted") && !(CheckSummary!=null && Status=="partial"))?"奖励未确认":"已结算，本次无物品或积分奖励"):
            string.Join("、",Drops.Select(d=>$"{d.DisplayName} × {d.Quantity:N0}").Concat(Gains.Select(g=>$"{ExecutionPresentation.GainName(g.Resource)} +{g.Amount:N0}"))))+
        (MissingRounds>0?$"。{MissingRounds:N0} 轮、共 {UnknownParts:N0} 个阶段缺少明细" :
            UnknownParts>0?$"\n有 {UnknownParts:N0} 处结算缺少明细，合计只含已读取的数量。":"")+
        (WestMain?"\n"+ExecutionPresentation.WestRewardNote:""));
}

// Snapshots of the full execution totals avoid depending on the 100-round
// detail journal. Tasks run sequentially; each terminal summary is emitted once.
public sealed class TaskRewardTracker
{
    private Guid batch;
    private readonly Dictionary<Guid,(Dictionary<uint,int> Drops,int Unknown,int Rounds)> starts=[];
    private readonly HashSet<Guid> finished=[];
    public TaskRewardSummary? Observe(DungeonExecutionRecord run)
    {
        if(batch!=run.BatchId){batch=run.BatchId;starts.Clear();finished.Clear();}
        var task=run.Tasks[run.TaskIndex];
        int unread=run.ExecutionFlowVersion<3 ? run.UnknownDropRounds :
            task.Kind=="daily" ? run.UnknownDailyParts : run.UnknownDropPhases;
        if(!starts.ContainsKey(task.TaskId))starts[task.TaskId]=(run.Drops.ToDictionary(d=>d.ItemId,d=>d.Quantity),unread,run.UnknownDropRounds);
        if(task.Status is "waiting" or "running" || !finished.Add(task.TaskId))return null;
        var baseline=starts[task.TaskId];
        var drops=run.Drops.Select(d=>d with { Quantity=d.Quantity-baseline.Drops.GetValueOrDefault(d.ItemId) }).Where(d=>d.Quantity>0).ToArray();
        var steps=task.DailySteps??[];
        bool skipped=ExecutionPresentation.IsSkipped(task);
        var visible=ExecutionPresentation.VisibleDailySteps(task);
        var failed=visible.LastOrDefault(s=>s.Status=="uncertain" || s.Status=="rejected" &&
            !DailyHistory.IsSkip(s.Outcome)) ??
            visible.LastOrDefault(s=>s.Status=="rejected");
        var reason=failed is null || task.Status=="completed" && !skipped && failed.Outcome=="LivenessSkipped" ? null : failed.Code==0 && !string.IsNullOrEmpty(failed.Detail)
            ? failed.Detail : DailyHistory.Status(failed)+(failed.Detail is null?"":"；"+failed.Detail);
        // A locally ineligible row never reached reward settlement. A lost
        // response or a partially submitted chain must keep its warning.
        bool noSettlement = task.Kind=="daily" && task.Status=="not-eligible" && task.Confirmed==0 &&
            drops.Length==0 && unread==baseline.Unknown && steps.All(s=>s.Status=="rejected" &&
                s.Code==0 && s.Outcome!="Partial" && s.PointStatus=="free" && s.PointsSpent==0 &&
                s.Costs is not {Count:>0} && s.Gains is not {Count:>0});
        return new(task.Name,task.Status,task.Confirmed,task.Planned,drops,ExecutionPresentation.Gains(steps),Math.Max(0,unread-baseline.Unknown),reason??task.EndReason??(run.Status!="running"?run.Reason:null),skipped,ExecutionPresentation.TaskState(task),
            run.ExecutionFlowVersion>=3 && task.Kind=="dungeon" ? Math.Max(0,run.UnknownDropRounds-baseline.Rounds) : 0,
            ExecutionPresentation.WestSettled(task),noSettlement)
            { CheckSummary = ExecutionPresentation.LivenessCounts(task), Tone = ExecutionPresentation.TaskTone(task, unread-baseline.Unknown) };
    }
}
