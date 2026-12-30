using System.Text.Json;

namespace DreamAssistant.Core;

// Status only. No entity IDs, account names, action keys or write operations.
public sealed record EventInventory(int? MountLevel,int? HorseRemaining,int[]? Gifts,int[]? Stars,
    int? BeastBoxes,int[]? MazeOpened,long? MazeCooldownUntil,int? RainbowStars=null,
    int? FlowerSeals=null,int[]? FlowerWeekly=null,bool? MazePrize=null)
{
    public static EventInventory? Read(JsonElement value)
    {
        if(value.ValueKind!=JsonValueKind.Object)return null;
        try
        {
            var data=value.Deserialize<EventInventory>(JsonFormat.Options);
            static bool Stock(int[]? counts,int n)=>counts==null || counts.Length==n && counts.All(v=>v>=0);
            if(data==null || data.MountLevel is <1 or >10000 || data.HorseRemaining is <0 or >3 ||
                data.BeastBoxes<0 || data.RainbowStars<0 || data.FlowerSeals<0 ||
                !Stock(data.FlowerWeekly,4) || data.FlowerWeekly is {} used &&
                used.Where((value,i)=>value>EventGuide.FlowerOffers[i].WeeklyLimit).Any() ||
                 !Stock(data.Gifts,6) || !Stock(data.Stars,5) ||
                data.MazeCooldownUntil is <946684800000L or >253402271999999L ||
                data.MazeOpened is {} open && (open.Length>8 || open.Any(v=>v is <1 or >8) ||
                open.Distinct().Count()!=open.Length))return null;
            return data;
        }
        catch(JsonException) { return null; }
    }
}

public sealed record EventPageReadback(IReadOnlyList<CurrentEventLiveStatus> Rows,EventInventory? Inventory);
public sealed record GuideEntry(string Id,string Name,string Category,DateOnly End,string Summary,
    string? Observation=null,bool Paid=false)
{
    public string Deadline => $"{End.Month} 月 {End.Day} 日截止";
}

// Shop.xml 28001–28004. One row estimates spending the available seals
// on a single reward. The four maxima cannot be spent together.
public sealed record FlowerOffer(int ItemId,string Name,int Price,int WeeklyLimit)
{
    public int? Estimate(int? seals,int? used) =>
        seals is >=0 && used is >=0 && used <= WeeklyLimit
            ? Math.Min(seals.Value / Price, WeeklyLimit-used.Value) : null;
}

public static class EventGuide
{
    public static IReadOnlyList<FlowerOffer> FlowerOffers {get;}=Array.AsReadOnly<FlowerOffer>(
        [new(127100004,"净世花露",20,2),new(197100006,"2级宝石袋",50,1),
         new(172300001,"羽枝",1,36),new(131100001,"速通水晶",2,10)]);
    public static readonly DateOnly SignStart=new(2026,12,24);
    private static readonly string[] Rewards =
    [
        "法宝洗炼石 ×1","还魂丹 ×1","羽枝 ×10","速通水晶 ×10","还魂丹 ×1","忘忧草 ×1","1级强化石 ×1",
        "羽枝 ×10","幻化石 ×1","馒头 ×1","三仙果 ×1","1级强化石 ×1","三仙果 ×1","羽枝 ×10",
        "法宝洗炼石 ×1","1级强化石 ×1","羽枝 ×10","法宝洗炼石 ×1","馒头 ×1","三仙果 ×1","速通水晶 ×10",
        "幻化石 ×1","馒头 ×1","1级强化石 ×1","馒头 ×1","羽枝 ×10","1级强化石 ×1","还魂丹 ×1"
    ];

    public static bool ShowCalendar(RoutineMoment now) =>
        VisibleRoutineCatalog.IsVisible("EVENT-1465",now) &&
        now.Day>=SignStart && now.Day<SignStart.AddDays(Rewards.Length) &&
        (now.Calendar?.Open("yunxiao-rewards",now)??true);

    public static string? SignReward(DateOnly day)
    {
        var index=day.DayNumber-SignStart.DayNumber;
        return index>=0 && index<Rewards.Length ? Rewards[index] : null;
    }

    public static string? ClaimHint(RoutineMoment now,CurrentEventLiveStatus? sign)
    {
        if(!ShowCalendar(now))return null;
        var gift=SignReward(now.Day);
        var left=sign?.SignedDays is int days ? days>=10 ? " · 累签目标已达成" : $" · 还差 {10-days} 天" : "";
        return $"今日奖励预览 · {gift}{left}";
    }

    // WantedWeather.xml. Index 0 = Sunday. Window end is exclusive.
    private static readonly (int Hour,bool Rain)[][] Forecast =
    [
        [(10,true),(13,false),(14,true),(19,true)],
        [(19,true)],
        [(15,false),(17,true),(19,false),(20,true)],
        [(12,true),(17,true),(18,false)],
        [(18,true),(20,true),(21,false)],
        [(11,false),(14,true),(21,true)],
        [(11,true),(17,false),(20,true)]
    ];
    public static bool WeatherKnown(RoutineMoment now) => now.Calendar?.Open("weather-v596",now)??true;
    private static string Slot((int Hour,bool Rain) slot)=>$"{slot.Hour:00}:00–{slot.Hour+1:00}:00  {(slot.Rain?"雨":"阴")}";
    public static string WeatherDay(DayOfWeek day)=>string.Join("     ",Forecast[(int)day].Select(Slot));
    public static string WeatherNow(RoutineMoment now)
    {
        if(!WeatherKnown(now))return "本次连接未核实天气表，请在游戏内查看。";
        var at=now.Beijing;
        var daily=Forecast[(int)at.DayOfWeek];
        var current=daily.FirstOrDefault(v=>v.Hour==at.Hour);
        var next=daily.FirstOrDefault(v=>v.Hour>at.Hour);
        if(current.Hour>0)return $"当前  {Slot(current)}  ·  {(current.Rain?"可获宝石":"可获强化石")}";
        return next.Hour>0 ? $"下一场  {Slot(next)}" : $"明天  {Slot(Forecast[((int)at.DayOfWeek+1)%7][0])}";
    }

    public static string? MazeHint(RoutineMoment now,EventInventory? data)
    {
        if(data==null)return null;
        if(data.MazePrize==true)return "本轮已经出奖，请在游戏内查看。";
        var parts=new List<string>();
        if(data.MazeOpened is {} opened)
            parts.Add(opened.Length==0?"未见已开格":"已开格号 "+string.Join("、",opened));
        if(data.MazeCooldownUntil is long until && until>now.At.ToUnixTimeMilliseconds())
            parts.Add($"冷却至 {DateTimeOffset.FromUnixTimeMilliseconds(until).ToOffset(TimeSpan.FromHours(8)):M/d HH:mm:ss}");
        return parts.Count>0?string.Join(" · ",parts):null;
    }

    // The guide is deliberately separate from task builders. No guide entry can
    // create an automatic purchase, payment, item gift or account-level claim.
    public static IReadOnlyList<GuideEntry> At(RoutineMoment now, EventInventory? data=null)
    {
        var day=now.Day;
        List<GuideEntry> entries=[];
        bool Active(string key,DateOnly start,DateOnly end) => day>=start && day<=end &&
            (now.Calendar?.Open(key,now)??true);
        var patch=new DateOnly(2026,12,24);
        var prior=new DateOnly(2026,12,17);
        var dec=new DateOnly(2026,12,31);
        if(Active("christmas-giving",prior,new(2027,1,1)))
            entries.Add(new("christmas-giving","圣诞送礼与称号","游戏内赠送",new(2027,1,1),
                "把玩具送给对应的小朋友，收集快乐小星星。每种星星集齐 100 颗可激活或升级称号。",
                data?.Gifts is {} gifts ? $"背包中有 {gifts.Skip(1).Sum(n=>(long)n):N0} 件玩具、{gifts[0]:N0} 个红苹果" : null));
        if(Active("horse-collect",patch,new(2027,1,3)))
        {
            string? progress=data?.HorseRemaining is {} left ? $"今日还可采集 {left}/3 次" : null;
            if(data?.MountLevel is {} level)progress=string.Join(" · ",new[]{progress,$"背包最高 {level} 级"}.Where(x=>x!=null));
            entries.Add(new("horse-collect","骑装加速养成","坐骑采集",new(2027,1,3),
                "每天可采集 3 次。38 级起可获得炎晶，等级更高可采集沙晶、木晶和瑰晶。三倍采集消耗 100 点券。",progress));
        }
        if(Active("beast-invasion",patch,new(2027,1,20)))
            entries.Add(new("beast-invasion","凶兽入侵","随机遭遇",new(2027,1,20),
                $"20 级起，{BeastInvasion.Count} 张主线和噩梦地图有机会遇到凶兽。每天最多获得 3 个凶兽宝箱。",
                data?.BeastBoxes is int boxes ? $"背包库存 {boxes:N0} 个 · 今日获得数待核" : null));
        if(Active("zhuxie-replay",patch,new(2027,1,6)))
            entries.Add(new("zhuxie-replay","魔渊诛邪回放","仅回放",new(2027,1,6),
                "挑战已结束。现在可到游戏内查看回放，1 月 7 日向榜单前 120 名发放邮件奖励。"));
        if(Active("box-sign",new(2026,12,1),dec))
            entries.Add(new("box-sign","12 月游戏盒签到","外部签到",dec,
                "在 4399 游戏盒核对本月累计签到。客户端列出 1、7、20、29 天四档，领取条件以游戏盒为准。"));
        if(Active("box-jan",new(2027,1,1),new(2027,1,31)))
            entries.Add(new("box-jan","1 月游戏盒签到","外部签到",new(2027,1,31),
                "在 4399 游戏盒查看本月累计签到，达到 1、7、20、29 天时核对相应奖励。请在游戏盒内操作。"));
        if (now.Beijing>=VisibleRoutineCatalog.NewYearPatch)
        {
            if (Active("glacier-boost",new(2026,12,30),new(2027,2,17)))
                entries.Add(new("glacier-boost","悲鸣冰川掉落福利","骑装材料",new(2027,2,17),
                    "活动期间炎晶、木晶、沙晶、瑰晶掉落增加。副本与扫荡均以实际结算为准。"));
            if (Active("newyear-gift",new(2026,12,30),new(2027,1,1)))
                entries.Add(new("newyear-gift","元旦免费礼包","免费领取",new(2027,1,1),
                    "在活动任务领取免费礼包，打开后可得还魂丹 ×3、3 级宝石袋、造梦西游烟花和大灵魂药剂。商城 2,027 点券的同名礼包为另一商品。"));
            if (day<=new DateOnly(2027,1,3) && (now.Calendar?.Has("newyear-double")??true))
                entries.Add(new("newyear-double","元旦火爆双倍","分时开放",new(2027,1,3),
                    "1 月 1、2、3 日每天 13:00 至 17:00（北京时间）开放领取，掉宝率、灵魂、经验加成与周末双倍分开核对。是否叠加以游戏为准。"));
            if (Active("map:2081",new(2026,12,30),new(2027,1,10)))
                entries.Add(new("xingtian","时光之舟 · 挑战刑天","免费挑战",new(2027,1,10),
                    "不同难度共用每日免费次数。可从活动任务进入，助手不会自动追加次数。"));
        }
        if(Active("recharge-return",prior,new(2027,1,6)))
            entries.Add(new("recharge-return","充值大回馈与宝券商店","付费活动",new(2027,1,6),
                "累计充值超过 40,000 点券后，每再满 10,000 点券额外获得 1 个惊喜宝箱，最多 16 个。宝券可在活动商店兑换。",Paid:true));

        // V59.6 refresh 2 uses 261382. The announced start time is later
        // than the shelf timestamp and is only used for this reminder.
        if(now.Beijing>=new DateTimeOffset(2026,12,25,11,0,0,TimeSpan.FromHours(8)) && day<=new DateOnly(2027,1,10))
            entries.Add(new("triple-gift", day<=dec ? "充值三倍礼" : "充值三倍礼 · 达标后领取","公告提醒",
                day<=dec ? dec : new(2027,1,10),
                (day<=dec ? "累计充值 2,000 点券达标后，领奖可延至 1 月 10 日。" : "充值期已结束，仅已达标账号可在游戏内核对领取。")+
                "登录三天，在同一存档领取每日奖励以激活咒印。每个账号限领一次。达标后每个存档可另花 1,000 点券购买一次礼包。",Paid:true));
        return entries.OrderBy(x=>x.Paid).ThenBy(x=>x.End).ToArray();
    }

    public static string Stamp(RoutineMoment now) =>
        string.Join(",",At(now).Select(g=>g.Id))+"|"+ShowCalendar(now)+"|"+WeatherKnown(now)+"|"+EventMall.At(now).Count;
}
