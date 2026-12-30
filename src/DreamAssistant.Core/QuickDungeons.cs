namespace DreamAssistant.Core;

public sealed record QuickSlot(uint StageId, int Count, bool Clear, string VariantId="default", int DelayMs=1000, int GapMs=1000);

public sealed record MainlinePreview(string Name,uint Control,string Boss,string Reward);

public sealed record QuickStage(string Family, string Region, string Label, ExecutableDungeon Map, string VariantId="default")
{
    public override string ToString() => Label;
    private static readonly Lazy<Dictionary<int,MainlinePreview>> Previews=new(()=>
        LocalGameTables.Read<Dictionary<int,MainlinePreview>>("mainline-previews"));
    // A shared map number does not imply the same entrance or loot table.
    public bool IsMainline => Previews.Value.TryGetValue(Map.MapId,out var p) &&
        Map.ControlId == p.Control && Map.Name == p.Name && Map.SpecialEntranceId == 0;
    private static readonly Lazy<HashSet<(uint Control,int Map,string Variant)>> Known = new(() =>
        DungeonExecutionCatalog.Maps.Select(m => (m.ControlId,m.MapId,"default"))
            .Concat(ActivityExecutionCatalog.Variants.Select(v => (v.ControlId,v.Map.MapId,v.Id))).ToHashSet());

    public DungeonDropPreview? Drops => Known.Value.Contains((Map.ControlId, Map.MapId, VariantId))
        ? DungeonDropCatalog.Find(Map) : null;
    public MainlinePreview? Details => Drops is { } d
        ? new(Map.Name, Map.ControlId, d.BossName, string.Join("、", d.Items)) : null;

    public bool Matches(string term)
    {
        var text=term.Trim();
        if (text.Length == 0) return true;
        var p = Details;
        return $"{Map.MapId} {Label} {Map.Name} {p?.Boss} {p?.Reward}".Contains(text,StringComparison.OrdinalIgnoreCase);
    }
    private string? EventNote(RoutineMoment now) =>
        Drops != null ? DungeonDropCatalog.EventNote(Map, now) : null;

    public bool Matches(string term, RoutineMoment now)
    {
        if (Matches(term)) return true;
        var text = term.Trim();
        if (Map.ExecutionCategory=="mount") return EventNote(now)?.Contains(text,StringComparison.Ordinal)==true;
        return ("凶兽入侵".Contains(text, StringComparison.Ordinal) || "凶兽宝箱".Contains(text, StringComparison.Ordinal))
            && EventNote(now) != null;
    }

    public string DescriptionAt(RoutineMoment now) =>
        EventNote(now) is { } note ? Description + "\n" + note : Description;

    public string Description => Details is { } p
        ? (p.Boss.Length > 0 ? $"BOSS  {p.Boss}\n" : "") + $"副本奖励  {p.Reward}" +
            (Map.RouteLabel is { } route ? $"\n本轮路线  {route}" : "") +
            (Drops?.Note is { Length: > 0 } note && Map.RouteLabel?.Contains(note) != true ? "\n"+note : "") +
            (RohanLevels.Equipment(Map.MapId) is { } gear ? "\n可携带法宝  "+gear : "")
        : "当前关卡未收录 BOSS 和奖励配置。";

    public static QuickStage[] Options(Catalog catalog)
    {
        var maps = DungeonExecutionCatalog.Maps.ToDictionary(m => m.ControlId);
        return (from family in catalog.Families
                from region in family.Regions
                from stage in region.Stages
                where maps.ContainsKey(stage.Id)
                select new QuickStage(family.Id, region.Id, $"{region.Name} · {stage.Name.Trim()}", maps[stage.Id])).ToArray();
    }

    public static QuickStage[] SlotOptions(Catalog catalog)
    {
        var all=new List<QuickStage>();
        foreach(var stage in Options(catalog))
        {
            var family=catalog.Families.Single(f=>f.Id==stage.Family);
            string label=$"{family.Name} · {stage.Label}";
            var variants=ActivityExecutionCatalog.Choices(stage.Map.ControlId);
            if (variants.Count<2) all.Add(stage with { Label=label });
            else foreach(var v in variants)
                all.Add(stage with { Map=v.Map, VariantId=v.Id, Label=$"{label} · {v.Name}" });
        }
        return all.ToArray();
    }

    public static QuickStage[] Mainline(Catalog catalog)
    {
        var id = catalog.Families.Single(f => f.Name == "主线副本").Id;
        return Options(catalog).Where(s => s.Family == id && s.Map.MapId is >= 1 and <= 66 &&
            s.Map.SpecialEntranceId == 0).OrderBy(s => s.Map.MapId).ToArray();
    }

    public TaskInstance TaskFor(int count, bool clear,int delayMs=1000,int gapMs=1000)
    {
        if (count is < 1 or > 10000) throw new ArgumentOutOfRangeException(nameof(count));
        return new TaskInstance
        {
            Kind = "dungeon", DefinitionId = "DUNGEON", Enabled = true,
            Dungeon = new() { FamilyId = Family, RegionId = Region, StageId = Map.ControlId, VariantId=VariantId },
            Settings = new() { RepeatCount = count, SettlementDelayMs=delayMs, BetweenRoundsMs=gapMs, DoNotClear = !clear, OnInsufficient = "stop" }
        };
    }

    private static readonly Lazy<Dictionary<int,string>> Links=new(()=>
    {
        using var data=typeof(QuickStage).Assembly.GetManifestResourceStream("DreamAssistant.Core.Data.mainline-links.json")!;
        return System.Text.Json.JsonSerializer.Deserialize<Dictionary<int,string>>(data)!;
    });
    private static string CleanAreaLabel(string text)
    {
        int hash = text.LastIndexOf(" #", StringComparison.Ordinal);
        string name = hash > 0 ? text[..hash] : text;
        if (name.EndsWith("-BOSS", StringComparison.OrdinalIgnoreCase) || name.EndsWith("_BOSS", StringComparison.OrdinalIgnoreCase))
            return name[..^5] + " Boss 房";
        return name;
    }
    private string RoutePreview()
    {
        string label=Map.RouteLabel is {} route ? $"  ·  本轮路线 {route}" : "";
        if (!Links.Value.TryGetValue(Map.MapId,out var areas)) return label;
        if (Map.ContinuationMaps is not [var room])
            return label+"  ·  仅供参考 "+string.Join("、",areas.Split('、').Select(CleanAreaLabel));
        var others=areas.Split('、').Where(a=>!a.EndsWith($" #{room}",StringComparison.Ordinal)).Select(CleanAreaLabel).ToArray();
        return others.Length==0 ? label : label+"  ·  未进入 "+string.Join("、",others);
    }
    public static string Preview(IEnumerable<QuickStage> stages)=>string.Join(Environment.NewLine,stages.Select(s=>
        $"{s.Map.MapId:00}  {s.Map.Name}"+(s.Details is {} p ? $"  ·  BOSS {p.Boss}  ·  副本奖励 {p.Reward}" : "")+s.RoutePreview()));

    private static QuickStage[] MainlineRange(Catalog catalog, int first, int last)
    {
        var range = Mainline(catalog).Where(s => s.Map.MapId >= first && s.Map.MapId <= last).ToArray();
        if (first < 1 || last > 66 || first > last ||
            !range.Select(s => s.Map.MapId).SequenceEqual(Enumerable.Range(first, last - first + 1)))
            throw new ArgumentException("主线顺序不完整，请重新选择范围。");
        return range;
    }

    public static int RecommendedClearRangeDelayMs(Catalog catalog, int first, int last) =>
        Math.Max(3000, MainlineRange(catalog, first, last).Max(s => MapEligibilityCatalog.RecommendedSettlementMs(s.Map)));

    public static RoutinePlan ClearRange(Catalog catalog, int first, int last, int delayMs = 3000) =>
        new() { Name = $"一键通关 · {first}–{last}", Tasks = MainlineRange(catalog, first, last)
            .Select(s => s.TaskFor(1, true, Math.Max(delayMs, MapEligibilityCatalog.RecommendedSettlementMs(s.Map)))).ToList() };
}

public sealed record QuickOrigin(Guid ProfileId,int Slot,string? SaveScope=null);
public sealed record QuickCompletion(DungeonExecutionRecord Run,GameResourceReadback? FinalRead)
{
    public long? SoulDelta(GameResourceReadback before)
    {
        if(Run.EndedAt is not {} end || FinalRead is not {} after || before.Save!=after.Save ||
            before.ObservedAt>Run.StartedAt || end<Run.StartedAt ||
            after.ObservedAt.ToUnixTimeMilliseconds()<end.ToUnixTimeMilliseconds() ||
            before.ObservedAt>=after.ObservedAt ||
            before.Values.GetValueOrDefault("souls") is not {Confirmed:true,Available:>=0} start ||
            after.Values.GetValueOrDefault("souls") is not {Confirmed:true,Available:>=0} finish ||
            start.ObservedAt!=before.ObservedAt || finish.ObservedAt!=after.ObservedAt)return null;
        return finish.Available-start.Available;
    }

    public static string Duration(DungeonExecutionRecord run)
    {
        if(run.EndedAt is not {} end || end<run.StartedAt)return "耗时待核";
        var span=end-run.StartedAt;
        return $"耗时 {(long)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}.{span.Milliseconds/100}";
    }

    public static string? InterruptedSouls(QuickOrigin source,IEnumerable<DungeonExecutionRecord> records)
    {
        if(source.Slot!=-1 || string.IsNullOrWhiteSpace(source.SaveScope))return null;
        var last=records.Where(r=>r.QuickSource==source).OrderByDescending(r=>r.StartedAt).FirstOrDefault();
        if(last==null || last.Status is "completed" or "running")return null;
        int unverified=last.Tasks.Sum(t=>Math.Max(0,t.Attempts-t.Confirmed));
        return $"上次同存档刷灵魂 · 已确认 {last.Confirmed} 次，已尝试但未确认成功 {unverified} 次。" +
            "请核对进度和余额。皇宫悬赏需重新查询并勾选，不会自动重试。";
    }

    public static (int First,int Last)? Unconfirmed(QuickOrigin source,QuickStage[] options,IEnumerable<DungeonExecutionRecord> records,
        bool neverAttemptedOnly=false)
    {
        if(source.Slot!=0 || string.IsNullOrWhiteSpace(source.SaveScope))return null;
        var latest=records.Where(r=>r.QuickSource==source).OrderByDescending(r=>r.StartedAt).FirstOrDefault();
        if(latest==null || latest.Status is "running" or "completed" || latest.Tasks.Count==0)return null;
        int offset=Array.FindIndex(options,s=>s.Map.Name==latest.Tasks[0].Name);
        if(offset<0 || offset+latest.Tasks.Count>options.Length)return null;
        int? first=null;
        for(int i=0;i<latest.Tasks.Count;i++)
        {
            var step=latest.Tasks[i];
            if(step.Kind!="dungeon" || step.Planned!=1 || step.Name!=options[i+offset].Map.Name)return null;
            if(step.Confirmed!=1)first??=offset+i;
            else if(first!=null)return null;
        }
        if (first!=null && neverAttemptedOnly)
        {
            int index=first.Value-offset;
            while(index<latest.Tasks.Count && latest.Tasks[index].Attempts!=0)index++;
            if(index>=latest.Tasks.Count || latest.Tasks.Skip(index).Any(t=>t.Attempts!=0 ||
                t.Confirmed!=0 || t.UnknownPointCharges!=0 || t.PointsSpent!=0 ||
                t.Status is not ("waiting" or "not-started" or "insufficient" or "stopped")))return null;
            first=offset+index;
        }
        return first is {} start ? (start,offset+latest.Tasks.Count-1) : null;
    }
}

public static class QuickDrops
{
    public static string Describe(QuickOrigin source,IEnumerable<DungeonExecutionRecord> runs,IEnumerable<MaterialRunRecord> rounds)
    {
        var run=runs.Where(r=>r.QuickSource==source && r.Tasks.Count==1 && r.Tasks[0].Kind=="dungeon")
            .OrderByDescending(r=>r.StartedAt).FirstOrDefault();
        if (run==null) return "当前档案在此位置暂无运行记录。";
        var task=run.Tasks[0];
        var lines=new List<string> {
            $"{run.StartedAt.ToLocalTime():MM-dd HH:mm} · {task.Name} · {run.Stage}",
            $"已确认 {task.Confirmed}/{task.Planned} 轮 · 尝试 {task.Attempts} 轮"
        };
        if (!string.IsNullOrWhiteSpace(run.Reason)) lines.Add(run.Reason);
        string Items(IEnumerable<MaterialDrop> drops)=>string.Join("、",drops.GroupBy(d=>d.ItemId)
            .Select(g=>$"{g.First().DisplayName} × {g.Sum(d=>(long)d.Quantity)}"));
        var rows=rounds.Where(r=>r.BatchId==run.BatchId && r.TaskId==task.TaskId).ToList();
        var warning=DropHistory.Warning(run,rows);
        if (run.Drops.Count!=0) lines.Add("已记录合计  "+Items(run.Drops));
        else if (warning==null && task.Confirmed>0 && run.Status=="completed") lines.Add("已确认无物品掉落。");
        if (warning!=null) lines.Add(warning);
        var grouped=rows.GroupBy(r=>r.Round).OrderByDescending(g=>g.Key).ToList();
        foreach(var g in grouped)
        {
            var drops=Items(g.Where(r=>r.Confirmed).SelectMany(r=>r.Drops??[]));
            bool missing=DropHistory.MissingStages(g);
            bool unknown=missing || g.Any(r=>!r.Confirmed || r.Drops==null || r.PartialDropDetails);
            string detail=drops.Length>0 ? drops : unknown ? "" : "无物品掉落";
            var suffix=missing ? "（仅含保留阶段，非整轮合计）" : unknown ? "（明细未确认完整）" : "";
            lines.Add($"第 {g.Key} 轮 · {detail}"+suffix);
        }
        return string.Join(Environment.NewLine,lines);
    }
}
