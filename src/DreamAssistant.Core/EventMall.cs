using System.Globalization;

namespace DreamAssistant.Core;

public sealed record EventMallEntry(int Id, string Group, string Name, string Tier,
    int Price, string Currency, int? Limit, DateTimeOffset Start, DateTimeOffset End, string? Note)
{
    public string PriceText => $"{Price.ToString("N0", CultureInfo.InvariantCulture)} {Currency}";
    public string LimitText => Limit is int n ? $"限购 {n} 次" : "未标限购";
    public string Deadline => End==DateTimeOffset.MaxValue ? "通关后开放" : $"{End.Month} 月 {End.Day} 日截止";
}

// V59.7 Mall.xml, Fashion.xml, CreateRole.xml and Prop.xml, read-only.
// Keep the actual shelfTime for auditing. Some shelf rows predate this
// rotation by years, so the guide only presents them from this patch onward.
// Price is the configured cost, never a calculation from the discount label.
public static class EventMall
{
    private static DateTimeOffset Beijing(int year, int month, int day, int hour=0, int minute=0, int second=0) =>
        new(year, month, day, hour, minute, second, TimeSpan.FromHours(8));

    private static readonly DateTimeOffset Patch = Beijing(2026,12,24);
    private static readonly DateTimeOffset DecemberEnd = Beijing(2026,12,31,23,59,59);
    private static readonly DateTimeOffset ChristmasEnd = Beijing(2027,1,1,23,59,59);
    private static readonly DateTimeOffset RidingEnd = Beijing(2027,1,3,23,59,59);
    private static readonly DateTimeOffset JanuaryEnd = Beijing(2027,1,31,23,59,59);
    private static readonly DateTimeOffset HolidayShelf = Beijing(2017,12,7,13,59,59);
    private static readonly DateTimeOffset ClassicShelf = Beijing(2014,12,29,16,43,11);
    private static readonly DateTimeOffset SpecialShelf = Beijing(2026,6,30,23,59,59);
    private static readonly DateTimeOffset RidingShelf = Beijing(2024,5,17,23,59,59);

    public static IReadOnlyList<EventMallEntry> All { get; } = Array.AsReadOnly<EventMallEntry>(
    [
        new(807,"材料","幻响魔晶","通关噩梦魔音幽谷后可见",80,"点券",null,VisibleRoutineCatalog.NewYearPatch,DateTimeOffset.MaxValue,"仅展示。另可在游戏内用 1,000 竞技币兑换。"),
        new(13504,"元旦超值礼包","多彩烟花礼包","七色烟花",12000,"灵魂",1,Beijing(2026,2,12,23,59,59),Beijing(2027,1,7,23,59,59),null),
        new(13505,"元旦超值礼包","幻响魔晶礼包","幻响魔晶 ×10",700,"点券",3,Beijing(2024,10,3,23,59,59),Beijing(2027,1,7,23,59,59),null),
        new(13506,"元旦超值礼包","2027元旦礼包","4 级暴击石、4 级幸运石各 ×1",2027,"点券",1,ClassicShelf,Beijing(2027,1,7,23,59,59),"付费商品，与活动页的免费礼包不同。"),
        new(13507,"元旦超值礼包","幻梦果礼包","幻梦果 ×20",700,"点券",9,Beijing(2022,10,7,23,59,59),Beijing(2027,1,7,23,59,59),null),
        new(13508,"元旦超值礼包","4级百变宝石袋","任选 1 颗 4 级宝石",2700,"点券",9,Beijing(2020,9,30,23,59,59),Beijing(2027,1,7,23,59,59),null),
        new(13509,"元旦超值礼包","沙海遗风时装礼包","30 天时装",1890,"点券",9,Beijing(2024,4,25,23,59,59),Beijing(2027,1,7,23,59,59),null),
        new(20947,"1 月限时商城","易·少阳盘礼包","防具镶嵌",32000,"点券",1,DecemberEnd,JanuaryEnd,null),
        new(20948,"1 月限时商城","易·太阴盘礼包","武器镶嵌",32000,"点券",1,DecemberEnd,JanuaryEnd,null),
        new(20949,"1 月限时商城","易·两仪盘礼包","饰品镶嵌",32000,"点券",1,DecemberEnd,JanuaryEnd,null),
        new(20950,"1 月限时商城","3级百变宝石袋","任选 1 颗 3 级宝石",1500,"点券",27,DecemberEnd,JanuaryEnd,null),
        new(20951,"1 月限时商城","彤鹤之羽","羽毛",16000,"点券",1,DecemberEnd,JanuaryEnd,null),
        new(20952,"1 月限时商城","赤乌灵魄","材料",32000,"点券",3,DecemberEnd,JanuaryEnd,null),
        new(20953,"1 月限时商城","莲珠礼包","一级百变莲珠袋 ×3",600,"点券",9,DecemberEnd,JanuaryEnd,null),
        new(13498,"超值礼包","馒头礼包","馒头 ×3",24000,"灵魂",1,ClassicShelf,DecemberEnd,null),
        new(13499,"超值礼包","熔炼石礼包","熔炼石 ×2",1440,"点券",1,Beijing(2023,1,21,23,59,59),DecemberEnd,null),
        new(13500,"超值礼包","3级强化石礼包","3级强化石 ×10",1800,"点券",9,Beijing(2024,2,14,23,59,59),DecemberEnd,null),
        new(13501,"超值礼包","宠物技能更换礼包","忘忧草、启灵果各 ×3",630,"点券",9,ClassicShelf,DecemberEnd,null),
        new(13502,"超值礼包","高级骰子礼包","骰子 ×100",2700,"点券",3,ClassicShelf,DecemberEnd,null),
        new(13503,"超值礼包","高级幸运符礼包","高级幸运符 ×3",1620,"点券",3,Beijing(2025,10,2,23,59,59),DecemberEnd,null),

        new(20940,"限时商城","易·少阳盘礼包","防具镶嵌",32000,"点券",1,SpecialShelf,DecemberEnd,null),
        new(20941,"限时商城","易·太阴盘礼包","武器镶嵌",32000,"点券",1,SpecialShelf,DecemberEnd,null),
        new(20942,"限时商城","易·两仪盘礼包","饰品镶嵌",32000,"点券",1,SpecialShelf,DecemberEnd,null),
        new(20943,"限时商城","3级百变宝石袋","自选一颗",1500,"点券",27,SpecialShelf,DecemberEnd,null),
        new(20944,"限时商城","彤鹤之羽","羽毛",16000,"点券",1,SpecialShelf,DecemberEnd,null),
        new(20945,"限时商城","赤乌灵魄","羽毛进阶",32000,"点券",3,SpecialShelf,DecemberEnd,null),
        new(20946,"限时商城","莲珠礼包","一级百变莲珠袋 ×3",600,"点券",9,SpecialShelf,DecemberEnd,null),

        // V59.6 client refresh 2. ThreeDayRecharge points at 261382, not the retired 1382.
        new(30048,"充值三倍礼","特惠礼包","需在 12 月 31 日前达标",1000,"点券",1,ClassicShelf,Beijing(2027,1,10,23,59,59),
            "每档限购一次。折扣换算与标价不一致，请在游戏内核价。"),
        new(30047,"圣诞奇遇","圣诞礼包","灵石百变宝袋及赠品",3200,"点券",1,ClassicShelf,DecemberEnd,
            "原价和折扣与标价不符。公告与商城均标 3,200 点券，请在游戏内核价。"),

        new(263,"圣诞限定","圣诞节烟花","节日道具",240,"点券",null,Beijing(2015,2,21,13,59,59),ChristmasEnd,null),
        new(151,"圣诞限定","圣诞时装","孙悟空 · 30 天",720,"点券",null,HolidayShelf,ChristmasEnd,null),
        new(152,"圣诞限定","圣诞时装","唐三藏 · 30 天",720,"点券",null,HolidayShelf,ChristmasEnd,null),
        new(153,"圣诞限定","圣诞时装","猪八戒 · 30 天",720,"点券",null,HolidayShelf,ChristmasEnd,null),
        new(154,"圣诞限定","圣诞时装","沙悟净 · 30 天",720,"点券",null,HolidayShelf,ChristmasEnd,null),
        new(155,"圣诞限定","圣诞时装","小白龙 · 30 天",720,"点券",null,HolidayShelf,ChristmasEnd,null),
        new(476,"圣诞限定","圣诞时装","玉兔儿 · 30 天",720,"点券",null,HolidayShelf,ChristmasEnd,null),
        new(660,"圣诞限定","圣诞时装","哪吒 · 30 天",720,"点券",null,HolidayShelf,ChristmasEnd,null),
        new(156,"圣诞限定","圣诞幻兵","孙悟空 · 30 天",840,"点券",null,HolidayShelf,ChristmasEnd,null),
        new(157,"圣诞限定","圣诞幻兵","唐三藏 · 30 天",840,"点券",null,HolidayShelf,ChristmasEnd,null),
        new(158,"圣诞限定","圣诞幻兵","猪八戒 · 30 天",840,"点券",null,HolidayShelf,ChristmasEnd,null),
        new(159,"圣诞限定","圣诞幻兵","沙悟净 · 30 天",840,"点券",null,HolidayShelf,ChristmasEnd,null),
        new(160,"圣诞限定","圣诞幻兵","小白龙 · 30 天",840,"点券",null,HolidayShelf,ChristmasEnd,null),
        new(477,"圣诞限定","圣诞幻兵","玉兔儿 · 30 天",840,"点券",null,HolidayShelf,ChristmasEnd,null),
        new(661,"圣诞限定","圣诞幻兵","哪吒 · 30 天",840,"点券",null,HolidayShelf,ChristmasEnd,null),

        new(70107,"骑装礼包","炎晶珍稀礼包","炎晶 ×450",6300,"点券",1,RidingShelf,RidingEnd,null),
        new(70108,"骑装礼包","沙晶珍稀礼包","沙晶 ×810",13600,"点券",1,RidingShelf,RidingEnd,
            "折扣换算与标价相差 8 点券，请在游戏内核价。"),
        new(70109,"骑装礼包","木晶珍稀礼包","木晶 ×1,000",14400,"点券",1,RidingShelf,RidingEnd,
            "折扣换算与标价相差 600 点券，请在游戏内核价。"),
        new(70110,"骑装礼包","瑰晶珍稀礼包","瑰晶 ×1,200",17280,"点券",1,RidingShelf,RidingEnd,
            "折扣换算与标价相差 720 点券，请在游戏内核价。"),
        new(70111,"骑装礼包","炎晶礼包","炎晶 ×100",1600,"点券",7,RidingShelf,RidingEnd,null),
        new(70112,"骑装礼包","沙晶礼包","沙晶 ×100",1800,"点券",7,RidingShelf,RidingEnd,
            "折扣换算与标价相差 120 点券，请在游戏内核价。"),
        new(70113,"骑装礼包","木晶礼包","木晶 ×100",1800,"点券",7,RidingShelf,RidingEnd,null),
        new(70114,"骑装礼包","瑰晶礼包","瑰晶 ×100",1800,"点券",7,RidingShelf,RidingEnd,null)
    ]);

    public static IReadOnlyList<EventMallEntry> At(RoutineMoment now)
    {
        if (now.At < Patch) return Array.Empty<EventMallEntry>();
        long second = now.At.ToUnixTimeSeconds();
        return All.Where(row => row.Start.ToUnixTimeSeconds() <= second && second <= row.End.ToUnixTimeSeconds() &&
                      (row.Id is not (>=13504 and <=13509) || now.At>=VisibleRoutineCatalog.NewYearPatch) &&
                      (row.Id is not (>=20947 and <=20953) || now.Day>=new DateOnly(2027,1,1)) &&
                      (row.Id!=30048 || now.At>=Beijing(2026,12,25,11)))
                  .ToList().AsReadOnly();
    }
}
