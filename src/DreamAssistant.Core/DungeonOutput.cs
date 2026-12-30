namespace DreamAssistant.Core;

public sealed class DungeonOutput
{
    public sealed record Line(string Text,OutputTone Tone)
    {
        public bool Warning => Tone is OutputTone.Review or OutputTone.Error;
    }
    private readonly List<MaterialRunRecord> stages=[];
    private int lastConfirmed;
    private Guid? batch;
    private Guid? previous;

    public static string PointChargeText(MaterialRunRecord round) => round.PointStatus switch {
        "pending"=> $"预计花费 {round.ExpectedPointCost} 点券",
        "unknown"=> $"扣费未确认（预计 {round.ExpectedPointCost} 点券）",
        "mismatch"=> $"实扣 {round.PointsSpent:N0} 点券，与预计 {round.ExpectedPointCost} 不符",
        "confirmed"=> $"实扣 {round.PointsSpent:N0} 点券",
        _=>"未使用点券"
    };

    public static Line Describe(MaterialRunRecord record)
    {
        bool confirmed=record.Confirmed && record.Status=="completed";
        string state=confirmed ? "结算成功" : record.Status=="rejected" ? "进入未获接受" : "结果未确认";
        var text=$"{record.MapName} · 第 {record.Round} 轮 · "+(record.DoNotClear?"不通关":"通关")+
            $" · {state} · {PointChargeText(record)}";
        if(!confirmed) return new(text+(string.IsNullOrWhiteSpace(record.Reason)?"":"。"+record.Reason),
            !record.Attempted && record.Status=="rejected" && record.PointStatus=="free" ? OutputTone.Review : OutputTone.Error);
        return new(text+"。"+Items([record]),SettlementTone(record));
    }
    private static OutputTone SettlementTone(MaterialRunRecord r) =>
        r.PointStatus is "unknown" or "mismatch" ? OutputTone.Error :
        r.Drops==null || r.PartialDropDetails || r.PointStatus=="pending" ? OutputTone.Review : OutputTone.Success;

    private static string Items(IEnumerable<MaterialRunRecord> records)
    {
        bool missing=records.Any(r=>r.Drops==null || r.PartialDropDetails);
        var groups=records.SelectMany(r=>r.Drops??[]).GroupBy(d=>d.ItemId).ToArray();
        if(groups.Length==0)return missing?"掉落明细未读取。":"无物品掉落。";
        return "拾取 "+string.Join("、",groups.Select(g=>$"{g.First().DisplayName} × {g.Sum(i=>(long)i.Quantity)}"))+
            (missing?"\n掉落明细待核，合计仅含已确认物品。":"");
    }

    // Journal writes include intermediate states. Emit each terminal phase before the next can fail.
    public Line? Observe(MaterialRunRecord record)
    {
        if(record.Status=="running" || record.EndedAt==null || record.RunId==previous)return null;
        previous=record.RunId;
        if(stages.Count>0 && (stages[0].TaskId!=record.TaskId || stages[0].BatchId!=record.BatchId ||
            stages[0].Round!=record.Round))stages.Clear();
        stages.Add(record);
        return Describe(record);
    }
    public Line? Summary(DungeonExecutionRecord run)
    {
        if(batch!=run.BatchId){batch=run.BatchId;lastConfirmed=0;}
        var task=run.Tasks[run.TaskIndex];
        if(run.Confirmed<=lastConfirmed)return null;
        lastConfirmed=run.Confirmed;
        if(stages.Count<2 || stages.Any(s=>s.BatchId!=run.BatchId || s.TaskId!=task.TaskId ||
            s.Round!=run.Round || !s.Confirmed))return null;
        return new($"{task.Name} · 第 {run.Round} 轮合计（含上面 {stages.Count} 个阶段） · "+Items(stages),
            stages.Max(SettlementTone));
    }
}

// The batch totals are durable. A retained suffix of the 100-row journal cannot
// reconstruct those totals and must never turn a missing stage into a zero.
public static class DropHistory
{
    private static (int Index,int Count) Phase(MaterialRunRecord row)
    {
        if (row.PhaseCount>0) return (row.PhaseIndex,row.PhaseCount);
        // Before explicit phase fields, the journal used "关卡 · 阶段 2/3 · …".
        const string marker = " · 阶段 ";
        var text = row.MapName ?? "";
        int at = text.IndexOf(marker,StringComparison.Ordinal);
        if (at<0) return (0,0);
        var parts = text[(at+marker.Length)..].Split(' ',2)[0].Split('/');
        return parts.Length==2 && int.TryParse(parts[0],out var i) && int.TryParse(parts[1],out var n) &&
            n is >=1 and <=128 && i>=1 && i<=n ? (i,n) : (-1,-1);
    }

    public static bool MissingStages(IEnumerable<MaterialRunRecord> records)
    {
        var parts = records.Select(Phase).ToArray();
        if (parts.Length==0) return true;
        if (parts.All(p=>p.Count==0)) return false;
        int total=parts[0].Count;
        return total!=parts.Length || parts.Any(p=>p.Count!=total) ||
            parts.Select(p=>p.Index).Distinct().Count()!=total;
    }

    public static string? Warning(DungeonExecutionRecord run, IReadOnlyList<MaterialRunRecord> rows)
    {
        var notes = new List<string>();
        if (run.ExecutionFlowVersion<3)
        {
            int legacy=Math.Max(run.UnknownDropRounds,rows.Count(r=>r.Confirmed && (r.Drops==null || r.PartialDropDetails)));
            if (legacy>0) notes.Add($"旧记录有 {legacy:N0} 次奖励缺少明细，无法按整轮拆分。");
        }
        else
        {
            if (run.UnknownDropPhases>0) notes.Add($"副本有 {run.UnknownDropRounds:N0} 轮、共 {run.UnknownDropPhases:N0} 个阶段缺少掉落明细。");
            if (run.UnknownDailyParts>0)
            {
                notes.Add($"日常有 {run.UnknownDailyParts:N0} 处结算明细待核，按未核实的记录数统计。");
                if (run.ExecutionFlowVersion==3 && run.Tasks.Any(t=>t.DailySteps?.Any(s=>
                    s.UnknownRewardParts>0 && s.Name.Contains("守卫须弥山") &&
                    s.Rewards?.Any(r=>r.ItemId is 691000001 or 692000001 or 693000001 or 694000001 or 696000001 or 697000001)==true)==true))
                    notes.Add("旧版守卫记录中，已计入的羽毛也可能触发提示。请按背包核对，勿据此重复挑战。");
            }
        }
        if (notes.Count>0) notes.Add("合计只含已读取的数量。");
        if(run.Tasks.Any(t=>t.DailySteps?.Any(s=>s.HistorySummarized)==true))
            notes.Add("本批历史记录较大，早期步骤物品明细已精简。批次合计保留。");
        var groups = rows.GroupBy(r=>(r.TaskId,r.Round)).ToArray();
        if (run.EndedAt!=null && (groups.Length<run.Tasks.Where(t=>t.Kind=="dungeon").Sum(t=>t.Attempts) ||
            groups.Any(g=>MissingStages(g))))
            notes.Add("逐轮明细最多保留最近 100 条阶段记录，部分轮次或阶段不全。累计收益以批次汇总为准。");
        return notes.Count==0 ? null : string.Join("\n",notes);
    }
}
