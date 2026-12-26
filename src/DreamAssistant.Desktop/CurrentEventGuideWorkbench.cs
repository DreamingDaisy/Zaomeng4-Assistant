using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private Action<bool>? switchEventSection;
    private bool showEventGuide;
    private string? eventClockStamp;

    private void JumpToGuide(string? id=null)
    {
        if(page!="events") Go("events");
        if(page!="events")return;
        switchEventSection?.Invoke(true);
        PageHost.UpdateLayout();
        if(id==null)return;
        var target=Descendants<Border>(PageHost).FirstOrDefault(b=>b.Tag is GuideEntry e && e.Id==id);
        target?.BringIntoView();
        target?.Focus();
    }

    private void RenderGuide(StackPanel host,RoutineMoment now,IReadOnlyList<GuideEntry> entries)
    {
        host.Children.Clear();
        var weather=Columns(new GridLength(1,GridUnitType.Star),GridLength.Auto);
        var summary=new StackPanel();
        summary.Children.Add(Text("须弥山天气 · 北京时间",14,true));
        var sky=Text(EventGuide.WeatherNow(now),13,false,"AccentBrush");
        sky.Margin=new(0,5,0,0);
        summary.Children.Add(sky);
        Add(weather,summary,0);
        var actions=new WrapPanel {VerticalAlignment=VerticalAlignment.Center};
        if(EventMall.At(now).Count>0)actions.Children.Add(Button("限时商城",ShowLimitedMall));
        var week=Button("整周预报",ShowWeather);
        week.IsEnabled=EventGuide.WeatherKnown(now);
        actions.Children.Add(week);
        actions.Children.Add(Button("前往悬赏",()=>{
            if(!EditsValid())return;
            routineQuery="";
            routineGroup="悬赏任务";
            Go("routine");
        }));
        Add(weather,actions,1);
        var strip=HeroCard(weather,new(16,12,12,12));
        strip.Margin=new(0,0,0,12);
        host.Children.Add(strip);
        if(entries.Count==0)
        {
            host.Children.Add(HelpText("当前没有可核实的限时指南。活动入口以游戏内实际开放情况为准。"));
            host.Children.Add(PatchGuideCard());
            return;
        }
        foreach(var paid in new[]{false,true})
        {
            var group=entries.Where(x=>x.Paid==paid).ToArray();
            if(paid && group.Length==0) continue;
            var section=Text(paid ? "付费活动提醒 · 仅在游戏内办理" : "玩法、福利与版本资料",14,true);
            section.Margin=new(0,paid?6:0,0,10);
            host.Children.Add(section);
            var tiles=group.Select(e=>(FrameworkElement)GuideCard(e,now)).ToList();
            if(!paid)tiles.Add(PatchGuideCard());
            var cards=FormGrid(tiles,columns:2);
            host.Children.Add(cards);
        }
    }

    private Border GuideCard(GuideEntry item,RoutineMoment now)
    {
        var content=new StackPanel();
        var head=Columns(new GridLength(1,GridUnitType.Star),GridLength.Auto);
        Add(head,Text(item.Name,15,true),0);
        var deadline=Pill(Text(item.Deadline,11,true,item.Paid?"MutedBrush":"AccentBrush"),item.Paid?"ElevatedBrush":"TintBrush");
        deadline.Margin=new(6,0,0,0);
        Add(head,deadline,1);
        content.Children.Add(head);
        var summary=Text(item.Summary,12.5,false,"MutedBrush");
        summary.Margin=new(0,8,0,5);
        summary.LineHeight=20;
        content.Children.Add(summary);
        var footer=new DockPanel {Margin=new(0,5,0,0)};
        string? caption=item.Id switch
        {
            "christmas-giving"=>"礼物对照",
            "beast-invasion"=>"查看适用关卡",
            "horse-collect"=>"采集等级表",
            _=>null
        };
        if(caption!=null)
        {
            var button=Button(caption,()=>{
                if(RefreshRotation() || !EventGuide.At(RoutineNow).Any(x=>x.Id==item.Id))return;
                if(item.Id=="beast-invasion")ShowBeastStages();
                else if(item.Id=="christmas-giving")ShowChristmasGifts();
                else ShowHorseCollect();
            });
            button.Style=Resource<Style>("AccentTintButton");
            button.Margin=new(8,0,0,0);
            button.Padding=new(12,5,12,5);
            button.FontSize=12;
            DockPanel.SetDock(button,Dock.Right);
            footer.Children.Add(button);
        }
        var hint=Text(item.Observation ?? item.Category,12,true,item.Paid?"MutedBrush":"AccentBrush");
        hint.VerticalAlignment=VerticalAlignment.Center;
        footer.Children.Add(hint);
        content.Children.Add(footer);
        var card=Card(content,new(16,13,16,13));
        card.Margin=new(0,0,0,10);
        card.Tag=item;
        card.Focusable=true;
        AutomationProperties.SetName(card,item.Name);
        return card;
    }

    private Border PatchGuideCard()
    {
        var content=new StackPanel();
        content.Children.Add(Text("魔音幽谷与 140 级奖励",15,true));
        var info=Text("主线掉落、通关 4 次的任务奖励、幻响打造材料，以及等级和师徒礼包。",12.5,false,"MutedBrush");
        info.Margin=new(0,8,0,10);
        info.LineHeight=20;
        content.Children.Add(info);
        var strip=new DockPanel();
        var view=Button("查看奖励",ShowPatchGuide);
        view.Style=Resource<Style>("AccentTintButton");
        view.Padding=new(12,5,12,5);
        view.FontSize=12;
        view.Margin=new(8,0,0,0);
        DockPanel.SetDock(view,Dock.Right);
        strip.Children.Add(view);
        var label=Text("V59.6 资料",12,true,"MutedBrush");
        label.VerticalAlignment=VerticalAlignment.Center;
        strip.Children.Add(label);
        content.Children.Add(strip);
        var card=Card(content,new(16,13,16,13));
        card.Margin=new(0,0,0,10);
        return card;
    }

    private void ShowPatchGuide()
    {
        var dialog=new AppDialog(this,"魔音幽谷与 140 级奖励",714);
        dialog.Body.Children.Add(HelpText("V59.6 配置预览。请在游戏内核对前置任务、领取资格和到账情况。"));
        void Section(string title,string line)
        {
            var group=new StackPanel();
            group.Children.Add(Text(title,14,true,"AccentBrush"));
            var detail=Text(line,13);
            detail.Margin=new(0,4,0,0);
            detail.LineHeight=21;
            group.Children.Add(detail);
            var card=Card(group,new(14,10,14,10));
            card.Margin=new(0,8,0,0);
            dialog.Body.Children.Add(card);
        }
        Section("六欲魔天 · 魔音幽谷",
            "击败香音神有机会掉落幻响防具制作书。完成第 66 个主线任务可得 3,865 万灵魂、579 万经验、2级强化石 ×2 和还魂丹 ×1。通关成就另有 10 点。");
        Section("通关 4 次任务 · 防具宝箱",
            "任务达标可领 2,319 万灵魂、144.75 万经验和防具宝箱 ×1。宝箱按角色给出幻响防具制作书。直接通关的随机掉落与任务奖励分开计算。");
        Section("打造幻响防具 · 最高强化 +15",
            "准备对应制作书 ×1、空谷枝 ×195、幽弦绢 ×195、灵魂 2,000。打开物资管理中的装备打造，搜索「幻响」查看各角色的材料缺口和属性。");
        Section("140 级 · 等级与悬赏",
            "角色、宠物和坐骑上限均为 140 级。角色 140 级后可刷出 142 级村庄悬赏，等级成就另有 20 点。等级礼包列出战力 1,010,000，含天枢石碎片、3级宝石袋、3级强化石和属性洗炼石各 1 份。");
        Section("师徒 · 140 级徒弟礼包",
            "4级强化石 ×1、属性洗炼石 ×1、资质果 ×3、大灵魂药剂 ×1。需满足游戏内的师徒条件。");
        dialog.AddAction("关闭",DialogChoice.Cancel,isDefault:true);
        dialog.ShowDialog();
    }

    private void ShowFlowerExchange()
    {
        if(!VisibleRoutineCatalog.IsVisible("372263364",RoutineNow))return;
        var dialog=new AppDialog(this,"极乐试炼 · 花印兑换",640);
        var quantity=eventInventory?.FlowerSeals;
        var purchased=eventInventory?.FlowerWeekly;
        dialog.Body.Children.Add(Text(quantity is int seals ? $"背包花印  {seals:N0} 枚" : "花印库存待同步",15,true,"AccentBrush"));
        dialog.Body.Children.Add(GuideNote("每行按全部花印单独估算，可换数量不能相加。请在游戏内确认本周剩余次数和兑换条件。"));
        for(int i=0;i<EventGuide.FlowerOffers.Count;i++)
        {
            var offer=EventGuide.FlowerOffers[i];
            int? used=purchased?[i];
            var line=Columns(new GridLength(1,GridUnitType.Star),GridLength.Auto);
            var info=new StackPanel();
            info.Children.Add(Text($"{offer.Name}    {offer.Price} 花印",13,true));
            info.Children.Add(HelpText($"每周限兑 {offer.WeeklyLimit} 次  ·  "+(used is int n ? $"已兑 {n} 次" : "已兑次数待核实")));
            Add(line,info,0);
            var result=offer.Estimate(quantity,used);
            var hint=Text(result is int max ? $"单项可换 {max} 件" : "待同步",13,true,result>0 ? "AccentBrush":"MutedBrush");
            hint.VerticalAlignment=VerticalAlignment.Center;
            Add(line,hint,1);
            var tile=Card(line,new(14,10,14,10));
            tile.Margin=new(0,7,0,0);
            dialog.Body.Children.Add(tile);
        }
        dialog.Body.Children.Add(GuideNote("需通关玄武门。首档在商店标为「曼陀罗华祝福」，道具名为「净世花露」。助手只做估算。"));
        dialog.AddAction("关闭",DialogChoice.Cancel,isDefault:true);
        dialog.ShowDialog();
    }

    private void ShowLimitedMall()
    {
        var offers=EventMall.At(RoutineNow);
        if(offers.Count==0)return;
        var dialog=new AppDialog(this,"限时商城 · 商品与档期",740);
        dialog.Body.Children.Add(HelpText("按本期游戏配置列出标价和限购，不代表当前存档仍可购买。商品和最终价格以游戏内确认为准。"));
        var search=new TextBox {Tag="搜索商品、角色或币种",Margin=new(0,10,0,8)};
        AutomationProperties.SetName(search,"搜索限时商品");
        var groups=new ComboBox {ItemsSource=offers.Select(s=>s.Group).Distinct().Prepend("全部分类").ToList(),
            SelectedIndex=0,MinWidth=126,Margin=new(10,10,0,8)};
        var bar=Columns(new GridLength(1,GridUnitType.Star),GridLength.Auto);
        Add(bar,search,0);
        Add(bar,groups,1);
        dialog.Body.Children.Add(bar);
        var result=Text("",12,false,"MutedBrush");
        result.Margin=new(0,0,0,8);
        dialog.Body.Children.Add(result);
        var stack=new StackPanel();
        var mallScroll=Scroll(stack);
        void Filter()
        {
            stack.Children.Clear();
            string query=search.Text.Trim();
            var selected=offers.Where(o=>(groups.SelectedIndex==0 || Equals(groups.SelectedItem,o.Group)) &&
                $"{o.Group} {o.Name} {o.Tier} {o.Currency}".Contains(query,StringComparison.OrdinalIgnoreCase)).ToList();
            result.Text=selected.Count==0?"没有匹配的限时商品。":$"共 {selected.Count} 款    ·    {selected.Count(x=>x.Note!=null)} 款需核价";
            foreach(var item in selected)
            {
                var row=Columns(new GridLength(1,GridUnitType.Star),GridLength.Auto);
                var left=new StackPanel();
                left.Children.Add(Text($"{item.Name}  ·  {item.Tier}",13,true));
                left.Children.Add(HelpText($"{item.Group}    {item.Deadline}    {item.LimitText}"));
                if(item.Note!=null)left.Children.Add(Text(item.Note,12,false,"AccentBrush"));
                Add(row,left,0);
                var cost=Text(item.PriceText,14,true,"AccentBrush");
                cost.Margin=new(8,0,0,0);
                cost.VerticalAlignment=VerticalAlignment.Center;
                Add(row,cost,1);
                var tile=Card(row,new(12,9,12,9));
                tile.Tag=item;
                tile.Margin=new(0,0,6,6);
                stack.Children.Add(tile);
            }
            mallScroll.ScrollToTop();
        }
        mallScroll.Height=310;
        dialog.Body.Children.Add(mallScroll);
        groups.SelectionChanged+=(_,_)=>Filter();
        search.TextChanged+=(_,_)=>Filter();
        Filter();
        dialog.AddAction("关闭",DialogChoice.Cancel,isDefault:true);
        dialog.ShowDialog();
    }

    private void ShowWeather()
    {
        var now=RoutineNow;
        if(!EventGuide.WeatherKnown(now))return;
        var dialog=new AppDialog(this,"须弥山整周天气",685);
        dialog.Body.Children.Add(HelpText("北京时间 · 雨天悬赏可获宝石，阴天悬赏可获强化石。每个时段持续 1 小时。"));
        foreach(int d in new[]{1,2,3,4,5,6,0})
        {
            var day=(DayOfWeek)d;
            var current=day==now.Beijing.DayOfWeek;
            var line=Text($"周{"日一二三四五六"[d]}    {EventGuide.WeatherDay(day)}",13,current,current?"AccentBrush":"TextBrush");
            line.Margin=new(0,10,0,3);
            dialog.Body.Children.Add(line);
        }
        dialog.AddAction("关闭",DialogChoice.Cancel,isDefault:true);
        dialog.ShowDialog();
    }

    private void ShowSignRewards()
    {
        var now=RoutineNow;
        if(!EventGuide.ShowCalendar(now))return;
        var dialog=new AppDialog(this,"云霄预热 · 28 天签到日历",760);
        var sign=currentEventsStatus?.GetValueOrDefault("EVENT-1465");
        var stateText=sign?.SignedDays is int days ? $"累计签到 {days} 天 · 目标 10 天" : "累计签到待同步";
        dialog.Body.Children.Add(Text($"{stateText}    今天 {now.Day:MM/dd}  ·  {EventGuide.SignReward(now.Day)}",14,true,"AccentBrush"));
        dialog.Body.Children.Add(GuideNote("高亮表示今天。其它日期仅预览奖励，不代表已领取。每个账号每天只能领取一次。"));
        var panel=FormGrid(Enumerable.Range(0,28).Select(i=>{
            var date=EventGuide.SignStart.AddDays(i);
            bool current=date==now.Day;
            var cell=new StackPanel();
            cell.Children.Add(Text(date.ToString("MM/dd")+(current?" · 今天":""),11,true,current?"AccentBrush":"MutedBrush"));
            cell.Children.Add(Text(EventGuide.SignReward(date)!,12,true));
            var tile=current ? HeroCard(cell,new(10,6,8,6)) : Card(cell,new(10,6,8,6));
            tile.Margin=new(0,0,0,6);
            return (FrameworkElement)tile;
        }),columns:4);
        panel.Margin=new(0,9,0,4);
        dialog.Body.Children.Add(panel);
        dialog.Body.Children.Add(HelpText("累签满 10 天，云霄上线后到第一个云霄存档领取赤鬃狮王、3级百变宝石袋、还魂丹 ×5、多彩烟花礼包。"));
        dialog.AddAction("关闭",DialogChoice.Cancel,isDefault:true);
        dialog.ShowDialog();
    }

    private void ShowChristmasGifts()
    {
        var dialog=new AppDialog(this,"圣诞送礼 · 玩具与星星",630);
        dialog.Body.Children.Add(HelpText("每行对应一个小朋友。送对玩具可得 5 颗对应星星，送其它玩具得 1 颗，赠送红苹果得 3 颗。"));
        var gifts=eventInventory?.Gifts;
        var stars=eventInventory?.Stars;
        string[] toys=["拨浪鼓","小人书","冰糖葫芦","布娃娃","遥控赛车"];
        string[] quality=["普通","优秀","精良","史诗","传说"];
        for(int i=0;i<toys.Length;i++)
        {
            var line=Columns(new GridLength(1,GridUnitType.Star),new GridLength(1,GridUnitType.Star),GridLength.Auto);
            Add(line,Text(toys[i]+(gifts==null?"":$" ×{gifts[i+1]:N0}"),13,true),0);
            Add(line,Text($"快乐小{"白绿蓝紫金"[i]}星"+(stars==null?"":$" ×{stars[i]:N0}"),13),1);
            Add(line,Text($"{quality[i]}称号",12,true,"AccentBrush"),2);
            var row=Card(line,new(12,10,12,10));
            row.Margin=new(0,7,0,0);
            dialog.Body.Children.Add(row);
        }
        dialog.Body.Children.Add(GuideNote((gifts==null?"当前库存待同步。":$"背包中有 {gifts[0]} 个红苹果。")+
            "每档需 100 颗对应星星。背包数量不含已使用部分，实际称号以游戏内为准。"));
        var rainbow=Text("传说升神器  ·  需要 100 颗快乐小彩星"+(eventInventory?.RainbowStars is int amount?$"（已有 {amount} 颗）":""),13,true,"AccentBrush");
        rainbow.Margin=new(0,9,0,4);
        dialog.Body.Children.Add(rainbow);
        dialog.Body.Children.Add(HelpText("每颗彩星由蓝星、紫星、金星各 1 颗和 100 灵魂合成。合成会消耗原有星星，请先确认称号进度。"));
        dialog.Body.Children.Add(GuideNote("免费踏雪礼包和另售的 3,200 点券圣诞礼包不同。本工具不会自动购买或赠送物品。"));
        dialog.AddAction("关闭",DialogChoice.Cancel,isDefault:true);
        dialog.ShowDialog();
    }

    private TextBlock GuideNote(string note)
    {
        var label=HelpText(note);
        label.Margin=new(0,8,0,0);
        label.LineHeight=19;
        return label;
    }

    private void ShowHorseCollect()
    {
        var dialog=new AppDialog(this,"骑装加速养成 · 采集条件",530);
        var data=eventInventory;
        dialog.Body.Children.Add(Text(data?.HorseRemaining is int left ? $"今日还可采集 {left}/3 次" : "每日 3 次 · 今日剩余次数待核实",14,true));
        foreach(var (level,name,count) in new[]{(38,"炎晶",4),(56,"沙晶",3),(80,"木晶",3),(90,"瑰晶",3)})
        {
            var row=Columns(new GridLength(1,GridUnitType.Star),GridLength.Auto);
            Add(row,Text($"{level} 级坐骑    {name} ×{count}",13,true),0);
            if(data?.MountLevel is int actual)
                Add(row,Text(actual>=level?"已达到等级":$"还差 {level-actual} 级",12,true,actual>=level?"SuccessBrush":"MutedBrush"),1);
            var tile=Card(row,new(12,10,12,10));
            tile.Margin=new(0,7,0,0);
            dialog.Body.Children.Add(tile);
        }
        dialog.Body.Children.Add(GuideNote("按背包最高坐骑等级对照。实际能否派遣需在游戏内核对。三倍采集消耗 100 点券，本工具不会自动派遣或加速。"));
        dialog.AddAction("关闭",DialogChoice.Cancel,isDefault:true);
        dialog.ShowDialog();
    }

    private void ShowBeastStages()
    {
        var now=RoutineNow;
        var maps=QuickStage.SlotOptions(catalog).Where(s=>BeastInvasion.ForRoute(s.Map,now)!=null).ToList();
        if(maps.Count==0)return;
        var dialog=new AppDialog(this,"凶兽入侵 · 适用关卡",650);
        dialog.Body.Children.Add(HelpText("选择关卡可加入 1 次普通刷取。凶兽随机出现，通关不保证遭遇或获得额外宝箱。"));
        var search=new TextBox {Tag="搜索关卡、首领或掉落",Margin=new(0,9,0,8)};
        AutomationProperties.SetName(search,"搜索凶兽关卡");
        var selector=new ComboBox {ItemsSource=new[]{"全部地图","主线","噩梦"},SelectedIndex=0,MinWidth=106,Margin=new(10,9,0,8)};
        var bar=Columns(new GridLength(1,GridUnitType.Star),GridLength.Auto);
        Add(bar,search,0);Add(bar,selector,1);
        dialog.Body.Children.Add(bar);
        var label=Text("",12,false,"MutedBrush");
        dialog.Body.Children.Add(label);
        var list=new ListBox {Height=220,Margin=new(0,7,0,10)};
        dialog.Body.Children.Add(list);
        var preview=Text("",13);
        dialog.Body.Children.Add(preview);
        dialog.AddAction("取消",DialogChoice.Cancel,isDefault:true);
        var add=dialog.AddAction("加入方案 · 1 次",DialogChoice.Primary,primary:true);
        void Filter()
        {
            var subset=maps.Where(s=>(selector.SelectedIndex==0 || s.IsMainline==(selector.SelectedIndex==1)) &&
                s.Matches(search.Text,now)).ToList();
            label.Text=$"共 {subset.Count} 张地图";
            list.ItemsSource=subset;
            list.SelectedIndex=subset.Count>0 ? 0 : -1;
            add.IsEnabled=subset.Count>0;
            if(subset.Count==0)preview.Text="未找到符合条件的关卡。";
        }
        list.SelectionChanged+=(_,_)=>{
            if(list.SelectedItem is QuickStage stage)preview.Text=stage.DescriptionAt(now);
        };
        selector.SelectionChanged+=(_,_)=>Filter();
        search.TextChanged+=(_,_)=>Filter();
        Filter();
        dialog.ShowDialog();
        if(dialog.Choice!=DialogChoice.Primary || list.SelectedItem is not QuickStage selected ||
            RefreshRotation() || BeastInvasion.ForRoute(selected.Map,RoutineNow)==null)return;
        AddToCurrentPlan(selected.TaskFor(1,true));
    }
}
