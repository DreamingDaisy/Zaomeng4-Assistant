using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private sealed record JumpCommand(string Category, string Label, Action Execute, string? Shortcut = null,
        string? Aliases=null, bool SearchOnly=false)
    {
        public string Keywords => Label switch
        {
            "生存大冒险" => "答题 冒险 生存",
            "九转炼丹" => "炼丹练习 沙盘 离线",
            "活动指南" => "活动攻略 活动说明",
            "联盟增益" => "联盟buff 联盟加成",
            "方案任务库" => "日常任务库 配置任务",
            "装备打造" => "极限装备 制作书 锻造",
            "法宝合成" => "合成公式",
            "羽毛背包" => "羽毛分解 分解羽毛",
            "装备背包" => "装备出售 出售装备",
            "道具背包" => "道具出售 出售道具",
            "宠物背包" => "宠物放生 宠物出战",
            "坐骑背包" => "坐骑放生 坐骑出战",
            "冒险骰子" => AdventureSearch,
            "活跃宝箱" => "活跃度",
            "守卫须弥山" => "城东 城南 城西 城北",
            "版本公告" => "更新公告 更新日志",
            "检查更新" => "软件更新 自动更新",
            "刷灵魂" => "皇宫",
            "一键通关" => "主线通关",
            "次数重置" => "时光之舟 重置",
            "悬赏任务" => "悬赏 神域 化蛇 大盗",
            "运行记录" => "掉落 日志 对账 历史 存档筛选 背包对账",
            "切换深浅主题" => "深色 浅色 夜间 白天 主题",
            "物资管理" => "物资 库存",
            "账号存档" => "登录 切换 存档",
            _ => ""
        };
    }
    private TextBox? previousFocus;
    private JumpCommand[] jumpCommands = [];

    private Button[] JumpPages => [DailyNav, RoutineNav, EventsNav, FarmingNav, InventoryNav, HistoryNav,
        CompanionsNav, CatalogNav, SettingsNav];

    private IEnumerable<JumpCommand> BuildJumpCommands()
    {
        int number = 0;
        foreach (var nav in JumpPages)
        {
            number++;
            yield return new("页面", (string)nav.Content, () => Go((string)nav.Tag), number <= 6 ? $"Ctrl+{number}" : null,
                nav==EventsNav ? string.Join(" ",CurrentEvents.Select(s=>s.Name)) : null);
        }
        foreach(string group in InventoryGroups)
            yield return new("物资管理",InventoryTitle(group),()=>{
                if(!EditsValid())return;
                inventoryGroup=group; Go("inventory");
            });
        foreach(string group in CompanionGroups)
            yield return new("宠物坐骑",group,()=>{
                if(!EditsValid())return;
                companionGroup=group; Go("companions");
            });
        foreach (string group in RoutineGroups)
        {
            if (group=="九转炼丹" && !AlchemyOpen) continue;
            yield return new("日常任务",group,()=>JumpToRoutine(group));
        }
        yield return new("页面","活动指南",()=>JumpToGuide());
        foreach (var spec in CurrentEvents)
            yield return new("当期活动", spec.Name, () => JumpToEvent(spec));

        yield return new("活动指南","须弥山天气",()=>JumpToGuide());
        foreach(var guide in EventGuide.At(RoutineNow))
            yield return new("活动指南",guide.Name,()=>JumpToGuide(guide.Id));
        if(EventGuide.ShowCalendar(RoutineNow))
            yield return new("活动指南","签到日历",ShowSignRewards);
        if(EventMall.At(RoutineNow).Count>0)
            yield return new("活动指南","限时商城",ShowLimitedMall);
        if(EventGuide.WeatherKnown(RoutineNow))
            yield return new("活动指南","整周预报",ShowWeather,Aliases:"一周天气");
        yield return new("副本刷取","刷图必看",ShowFarmingHelp);
        yield return new("副本刷取","刷灵魂",()=>ShowQuickDungeon(-1));
        yield return new("副本刷取","一键通关",()=>ShowQuickDungeon(0));
        for(int i=1;i<=3;i++)
        {
            int slot=i;
            yield return new("副本刷取",$"快捷副本 {slot}",()=>ShowQuickDungeon(slot),Aliases:$"位置 {slot} 位置{slot} 快捷副本{slot}");
        }
        if (!readOnlyUseBuild)
        {
            yield return new("副本刷取","城西购买次数",()=>RevealPageButton("farming","城西购买次数"));
            yield return new("设置","检查更新",()=>RevealPageButton("settings","检查更新"));
            yield return new("设置","版本公告",()=>ShowReleaseNotice(false));
        }
        yield return new("快捷操作", "检查方案", ()=>CheckPlan(this,new()));
        yield return new("快捷操作", "一键日常", ShowQuickDaily);
        yield return new("快捷操作", "导入日常方案", () => ImportTemplate(false));
        yield return new("快捷操作", "导入全部活动", () => ImportTemplate(true));
        yield return new("快捷操作", "保存配置", () => TrySave(), "Ctrl+S");
        yield return new("快捷操作", "切换深浅主题", SwitchTheme);
        yield return new("快捷操作", "查看资源详情", ShowResourceDetails);
        if(!materialTrialActive)
            yield return new("快捷操作", monitorDrawerOpen ? "收起运行监视" : "打开运行监视",
                () => ToggleMonitor(MonitorToggle, new()));
        if (!readOnlyUseBuild)
            yield return new("快捷操作", "重看新手引导", () => StartOnboardingTour(false));
        foreach(var task in RoutineJumps(RoutineNow))yield return task;
    }

    private void RevealPageButton(string targetPage,string label)
    {
        if(!EditsValid())return;
        if(page!=targetPage)Go(targetPage);
        PageHost.UpdateLayout();
        var target=Descendants<Button>(PageHost).FirstOrDefault(b=>Equals(b.Content,label));
        target?.BringIntoView();
        target?.Focus();
    }

    private void JumpToRoutine(string group,string query="",string? id=null)
    {
        if(!EditsValid())return;
        if(group=="九转炼丹" && !AlchemyOpen || id!=null && !VisibleRoutineCatalog.IsVisible(id,RoutineNow))
        { ShowToast("活动档期已变化，请重新搜索。");return; }
        routineGroup=group;
        // A jump locates a card without replacing an existing manual search.
        if (query.Length==0) routineQuery="";
        else routineJump=(group,query);
        Go("routine");
    }

    // Index the same visible cards as the task page, without executing the selected task.
    // List individual cards only after typing, keeping the empty palette short.
    private IEnumerable<JumpCommand> RoutineJumps(RoutineMoment now)
    {
        var seen=CurrentEvents.Select(s=>s.Name).ToHashSet(StringComparer.Ordinal);
        foreach(var button in VisibleRoutineCatalog.VisibleButtons(catalog,now))
        {
            var group=FeatureOrganization.Locate(button).Group;
            if(group is not ("普通任务" or "联盟增益") || DailyExecutionCatalog.IsLegacyDice(button.Id))continue;
            string label=RoutineTitle(button.Id,button.Name);
            if(seen.Add(label))yield return new(group,label,()=>JumpToRoutine(group,label,button.Id),SearchOnly:true);
        }
        foreach(var item in catalog.Tasks.OrderBy(t=>t.OriginalOrder))
        {
            if(!VisibleRoutineCatalog.IsVisible(item.Id,now) || item.Id=="RCP-007")continue;
            var label=RoutineTitle(item.Id,item.Name);
            if(!seen.Add(label))continue;
            string group=item.Id switch { "RCP-017" or "RCP-018"=>"悬赏任务", "RCP-019"=>"普通任务", _=>"方案任务库" };
            yield return new(group,label,()=>JumpToRoutine(group,label,item.Id),SearchOnly:true);
        }
        yield return new("悬赏任务","日常任务列表",()=>JumpToRoutine("悬赏任务","日常任务"),SearchOnly:true);
        yield return new("悬赏任务","支线任务",()=>JumpToRoutine("悬赏任务","支线任务"),SearchOnly:true);
    }

    private void JumpToEvent(CurrentEventSpec spec)
    {
        if(!CurrentEvents.Contains(spec)) { ShowToast("活动档期已变化，请重新搜索。");return; }
        // Keep any edited event counts when jumping within this page.
        if (page != "events") Go("events");
        if (page != "events") return;
        if(showEventGuide)switchEventSection?.Invoke(false);
        PageHost.UpdateLayout();
        var target = Descendants<Border>(PageHost).FirstOrDefault(card => Equals(card.Tag, spec));
        target?.BringIntoView();
        target?.Focus();
    }

    private void HandleWindowKeys(object sender, KeyEventArgs e)
    {
        if (OnboardingLayer.IsVisible) return;
        e.Handled = HandleShortcut(e.Key, Keyboard.Modifiers, e.IsRepeat);
    }

    private bool HandleShortcut(Key key, ModifierKeys modifiers, bool repeat = false)
    {
        if (CommandLayer.IsVisible)
        {
            if (key == Key.Escape || key == Key.Enter && DismissJump.IsKeyboardFocused) CloseCommandPalette();
            else if (key == Key.Enter)
            {
                if (!repeat && CommandResults.SelectedItem is JumpCommand command) RunCommand(command);
            }
            else if (key is Key.Up or Key.Down)
            {
                int count = CommandResults.Items.Count;
                if (count == 0) return true;
                int next = CommandResults.SelectedIndex + (key == Key.Up ? -1 : 1);
                CommandResults.SelectedIndex = (next + count) % count;
                CommandResults.ScrollIntoView(CommandResults.SelectedItem);
            }
            else return modifiers == ModifierKeys.Control && key is Key.S or Key.K;
            return true;
        }

        if (modifiers == ModifierKeys.Control && key == Key.K)
        {
            if (!repeat) OpenCommandPalette(QuickJump, new());
            return true;
        }
        if (modifiers == ModifierKeys.Control && key is >= Key.D1 and <= Key.D6)
        {
            if (!repeat) Go((string)JumpPages[key - Key.D1].Tag);
            return true;
        }
        if (modifiers == ModifierKeys.None && key == Key.F5 || modifiers == ModifierKeys.Control && key == Key.R)
        {
            if (!repeat && CanSyncResources)
            {
                if (OnTimeBoatPage || page == "events") _ = ReadPageStatusAsync(force: true);
                else _ = ReadGameResourcesAsync(refresh: true);
            }
            return true;
        }
        return false;
    }

    private void OpenCommandPalette(object sender, RoutedEventArgs e)
    {
        if (OnboardingLayer.IsVisible || CommandLayer.IsVisible) return;
        previousFocus = Keyboard.FocusedElement as TextBox;
        jumpCommands = BuildJumpCommands().ToArray();
        CommandLayer.Visibility = Visibility.Visible;
        FilterCommands();
        CommandSearch.Focus();
    }

    private void FilterCommands(object? sender = null, TextChangedEventArgs? e = null)
    {
        if (jumpCommands.Length == 0) return;
        var query = CommandSearch.Text.Trim();
        bool Match(string? text) => text?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
        bool Direct(JumpCommand command) => Match(command.Label) || Match(command.Shortcut);
        var matches = jumpCommands
            .Where(c => query.Length==0 ? !c.SearchOnly :
                Direct(c) || Match(c.Category) || Match(c.Keywords) || Match(c.Aliases))
            .OrderByDescending(c=>string.Equals(c.Label,query,StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(Direct)
            .ToArray();
        CommandResults.ItemsSource = matches;
        NoCommands.Visibility = matches.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (matches.Length == 0) return;
        CommandResults.SelectedIndex = 0;
        CommandResults.ScrollIntoView(matches[0]);
    }

    private void PickCommand(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || sender is not ListBoxItem { Content: JumpCommand command }) return;
        e.Handled = true;
        RunCommand(command);
    }

    private void RunCommand(JumpCommand command)
    {
        CloseCommandPalette();
        command.Execute();
    }

    private void DismissCommandPalette(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        CloseCommandPalette();
    }

    private void CloseCommandPalette()
    {
        CommandLayer.Visibility = Visibility.Collapsed;
        jumpCommands = [];
        CommandResults.ItemsSource = null;
        CommandSearch.Clear();
        if (previousFocus is not { IsVisible: true, IsEnabled: true } prior || !prior.Focus())
        {
            FocusManager.SetFocusedElement(this, null);
            Keyboard.ClearFocus();
        }
        previousFocus = null;
    }
}
