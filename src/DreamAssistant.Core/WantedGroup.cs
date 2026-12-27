using System.Text.Json.Serialization;

namespace DreamAssistant.Core;

public sealed record WantedRow(int Id,string Name,string Target,[property:JsonRequired]bool Known,string Status)
{
    public bool Matches(int filter)=>filter switch {
        0=>true,1=>Name=="挑战化蛇",2=>Name=="捉拿大盗",3=>Name is "挑战化蛇" or "捉拿大盗",_=>false
    };
    public bool MatchesSearch(string term,string group)
    {
        if(string.IsNullOrWhiteSpace(term))return true;
        var prize=QuestReward.For(this,group);
        return $"{Id} {Name} {Target} {StateText} {prize?.RewardId} {prize?.Search} {prize?.PlaceSearch}".Contains(term.Trim(),StringComparison.OrdinalIgnoreCase);
    }
    public TaskInstance? SelectedTask(string group)
    {
        if(Status is not ("open" or "accepted" or "ready") || QuestReward.For(this,group)==null)return null;
        return new() {Kind="quest",DefinitionId=group=="normal"?"QUEST-WANTED":"QUEST-SHENYU",Enabled=true,
            Values=new(){["taskId"]=Id},Daily=new(){TaskAction=Status=="ready"?"claim":Status=="open"?"accept":"complete"}};
    }
    public static bool IsSelected(string definition)=>definition is "QUEST-WANTED" or "QUEST-SHENYU";
    public static QuestReward? SelectedReward(string definition,int id)=>definition switch {
        "QUEST-WANTED"=>QuestReward.Wanted(id,"normal"),
        "QUEST-SHENYU"=>QuestReward.Wanted(id,"shenyu"),
        _=>null
    };
    public string StateText=>Status switch { "claimed"=>"已交付","ready"=>"可交付","accepted"=>"已接取",_=>"待接取" };
}
public sealed record WantedGroup(string Group,int Maximum,[property:JsonRequired]int Used,IReadOnlyList<WantedRow> Rows)
{
    public long? RemainTimeMs { get; init; }
    public IReadOnlyList<int>? DoubleRewardIds { get; init; }
    // Previously accepted rows can still be resumed. Only the normal board
    // charges two attempts at acceptance for a double reward.
    public int AcceptanceCost(WantedRow row)=>row.Status!="open"?0:
        Group=="normal" && DoubleRewardIds?.Contains(row.Id)==true ? 2 : 1;
    [JsonIgnore] public int Remaining=>Math.Max(0,Maximum-Used);
    public bool HasOtherAccepted(WantedRow row)=>Rows.Any(r=>r.Id!=row.Id && r.Status is "accepted" or "ready");
    public TaskInstance? DirectTask(WantedRow row)
    {
        if(AcceptanceCost(row)>Remaining || !Rows.Contains(row) || row.Status=="open" && HasOtherAccepted(row) ||
            row.SelectedTask(Group) is not {} task)return null;
        task.Daily.TaskAction=row.Status=="ready"?"claim":"complete";
        return task;
    }

    public static bool Valid(IReadOnlyList<WantedGroup> groups)=>
        groups.Count is 1 or 2 && groups.All(g=>g!=null && g.Group is "normal" or "shenyu" &&
            g.Maximum is 5 or 6 && g.RemainTimeMs is not (<0 or >9007199254740991) &&
            (g.DoubleRewardIds is null || g.DoubleRewardIds.Count<=1000 && g.DoubleRewardIds.All(i=>i>0) &&
                g.DoubleRewardIds.Distinct().Count()==g.DoubleRewardIds.Count) && g.Used is >=0 and <=10000 && g.Rows is {Count:<=1000} &&
            g.Rows.All(r=>r!=null && r.Id>0 && !string.IsNullOrWhiteSpace(r.Name) && r.Name.Length<=96 &&
                !r.Name.Any(char.IsControl) && r.Target is {Length:<=512} &&
                r.Status is "claimed" or "ready" or "accepted" or "open") &&
            g.Rows.Select(r=>r.Id).Distinct().Count()==g.Rows.Count) &&
        groups.Count(g=>g.Group=="normal")==1;

    public static List<TaskInstance> Draft(Catalog catalog,bool normal,bool shenyu,int filter)
    {
        if (filter is <0 or >3) throw new ArgumentOutOfRangeException(nameof(filter));
        var tasks=new List<TaskInstance>();
        foreach(var id in new[]{"RCP-017","RCP-018"})
        {
            if (id=="RCP-017" ? !normal : !shenyu) continue;
            var task=catalog.Task(id).Create();
            task.Enabled=true;
            task.Values["target"]=id=="RCP-017" ? filter : 0;
            tasks.Add(task);
        }
        return tasks;
    }
}

public static class PalaceSouls
{
    public const int Map=3006;
    public const string Title="皇宫 #3006 · 守卫太宗";
    public static WantedRow[] Available(WantedGroup group)=>group.Group!="normal" ? [] :
        group.Rows.Where(row=>row.Known && row.Status is "open" or "accepted" &&
            group.AcceptanceCost(row)<=group.Remaining && QuestReward.For(row,group.Group)?.DungeonId==Map)
            .OrderByDescending(row=>row.Status=="accepted").ToArray();

    public static bool Expired(WantedGroup group,DateOnly readDay,DateOnly today,long elapsedMs) =>
        readDay!=today || elapsedMs<0 || group.RemainTimeMs is long remaining && elapsedMs>=remaining;

    public static string? Blocker(WantedGroup group,IReadOnlyList<WantedRow> selected)
    {
        if(!WantedGroup.Valid([group]) || group.Group!="normal" || selected.Count==0 ||
            selected.DistinctBy(r=>r.Id).Count()!=selected.Count || selected.Sum(group.AcceptanceCost)>group.Remaining)
            return "超出可用次数或任务已变化。";
        var eligible=Available(group);
        if(selected.Any(row=>!eligible.Contains(row)))return "所选任务已不在本次可用名单中。";
        var pending=group.Rows.Where(r=>r.Status is "accepted" or "ready").Select(r=>r.Id).ToHashSet();
        foreach(var row in selected)
        {
            if(row.Status=="open" && pending.Count>0)
                return "请先勾选已接取的守卫太宗。其他待处理、可交付悬赏请先到悬赏任务中核对。";
            pending.Remove(row.Id);
        }
        return null;
    }

    public static RoutinePlan? Plan(WantedGroup group,IReadOnlyList<WantedRow> selected)
    {
        if(Blocker(group,selected)!=null)return null;
        var plan=new RoutinePlan {Name="刷灵魂 · "+Title,Tasks=[]};
        foreach(var row in selected)
        {
            var task=row.SelectedTask(group.Group)!;
            task.Daily!.TaskAction="complete";
            plan.Tasks.Add(task);
        }
        return plan;
    }
}
