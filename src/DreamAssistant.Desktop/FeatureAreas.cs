using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private string routineGroup = "普通任务";
    private string manualRoutineQuery = "";
    private (string Group,string Query)? routineJump;
    private string routineQuery
    {
        get => routineJump?.Query ?? manualRoutineQuery;
        set { routineJump=null; manualRoutineQuery=value; }
    }
    private string inventoryGroup = "道具背包";
    private string companionGroup = "宠物背包";
    private StackPanel? routineItems;
    private static readonly string[] RoutineGroups=["普通任务","生存大冒险","悬赏任务","联盟增益","次数重置","方案任务库","九转炼丹"];
    private static readonly string[] InventoryGroups=["道具背包","装备背包","羽毛背包","极限装备","法宝合成","商城兑换"];
    private static readonly string[] CompanionGroups=["宠物背包","坐骑背包"];
    private static string InventoryTitle(string group)=>group=="极限装备"?"装备打造":group;
    private static string RoutineTitle(string id,string name)=>id is "RCP-008" or "BTN-370062314"?"冒险骰子":name;

    private void RenderRoutineHub()
    {
        if (routineGroup=="九转炼丹" && !AlchemyOpen) { routineGroup="普通任务"; routineQuery=""; }
        var root = PageLayout("日常任务", "浏览日常项目与本地推衍工具，可查看配置或加入方案");
        var content = new Grid();
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        content.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        var template = Columns(new GridLength(52), new GridLength(1, GridUnitType.Star), GridLength.Auto);
        var icon = new System.Windows.Shapes.Path
        {
            Style = Resource<Style>("Glyph"), Width = 20, Height = 20,
            Data = Geometry.Parse("M4 3H20V21H4Z M8 1V5 M16 1V5 M4 8H20 M8 14L11 17 16 12")
        };
        icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "AccentBrush");
        var stamp = new Border { Width = 38, Height = 38, CornerRadius = new(8), Child = icon, HorizontalAlignment = HorizontalAlignment.Left };
        stamp.SetResourceReference(Border.BackgroundProperty, "TintBrush");
        Add(template, stamp, 0);
        var templateText = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        templateText.Children.Add(Text("懒人一键日常", 15, true));
        var templateCount = VisibleRoutineCatalog.Template(catalog, false, RoutineNow).Tasks.Count;
        var templateHint = Text($"可导入当期 {templateCount} 项日常，含神秘商店、守卫须弥山和冒险骰子。", 12, false, "MutedBrush");
        templateHint.Margin = new(0, 4, 0, 0);
        templateText.Children.Add(templateHint);
        Add(template, templateText, 1);
        var create = Button("导入日常方案", () => ImportTemplate(false));
        create.Style = Resource<Style>("AccentTintButton");
        create.Margin = new(0);
        create.VerticalAlignment = VerticalAlignment.Center;
        var quickButtons=new WrapPanel {VerticalAlignment=VerticalAlignment.Center};
        var quick = Button("一键日常", ShowQuickDaily);
        quick.Style = Resource<Style>("PrimaryButton");
        quickButtons.Children.Add(quick);
        quickButtons.Children.Add(create);
        Add(template, quickButtons, 2);
        var templateCard = HeroCard(template, new Thickness(18, 13, 18, 13));
        templateCard.Margin = new(0, 0, 0, 12);
        Add(content, templateCard, 0);
        var groups = new WrapPanel();
        foreach (string label in RoutineGroups)
        {
            if(label=="九转炼丹" && !AlchemyOpen) continue;
            var chip = TabButton(label, () => {
                if (!EditsValid()) return;
                routineJump=null;
                routineGroup=label;
                RenderPage();
            }, routineGroup == label);
            groups.Children.Add(chip);
        }
        Add(content, SegmentedTrack(groups), 0, 1);
        var search = new TextBox { Text = routineQuery, Tag = "搜索日常名称…", Margin = new Thickness(0, 0, 0, 12) };
        UiProps.SetIconData(search, UiProps.Search);
        search.TextChanged += (_, _) => { routineQuery = search.Text; RefreshRoutineItems(); };
        if (routineGroup is not ("生存大冒险" or "九转炼丹")) Add(content, search, 0, 2);
        routineItems = new StackPanel(); Add(content, Scroll(routineItems), 0, 3); Add(root, content, 0, 1); RefreshRoutineItems();
    }
    private static readonly string[] RoutineOrder =
    [
        "一键福禄寿", "守卫须弥山", "一键竞技场", "一键斗宠大会", "联盟每日贡献", "神秘商店三次", "师徒学艺一次",
        "领取时光之礼", "冒险骰子", "领取活跃奖励", "VIP日常礼包", "周末双倍加成", "螺旋地狱五次",
        "消耗十亿灵魂", "使用十个馒头", "一键拯救NPC", "领取迷宫礼包"
    ];

    private const string AdventureSearch="冒险骰子 冒险领取骰子 4399 冒险 9981 冒险 2026 冒险 4399冒险 9981冒险 2026冒险 投掷4399骰子 投掷9981骰子 投掷2026骰子";
    private void RefreshRoutineItems()
    {
        if (routineItems is null || page != "routine") return;
        routineItems.Children.Clear();
        refreshPageActions = null;
        var now = RoutineNow;
        if (OnTimeBoatPage) routineItems.Children.Add(TimeBoatHero());
        if (routineGroup=="九转炼丹" && !AlchemyOpen) { routineGroup="普通任务"; RenderPage(); return; }
        if (routineGroup is "生存大冒险" or "九转炼丹")
        {
            routineItems.Children.Add(routineGroup == "生存大冒险" ? BuildSurvivalPreviewPane() : BuildAlchemyPreviewPane());
            return;
        }
        var items = new List<FrameworkElement>();
        if (routineGroup is "方案任务库" or "悬赏任务")
        {
            if (routineGroup=="悬赏任务" && "悬赏列表 普通悬赏 神域悬赏".Contains(routineQuery,StringComparison.OrdinalIgnoreCase))
            {
                var layout = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
                var intro = new StackPanel { Margin = new(0, 0, 12, 0) };
                intro.Children.Add(Text("悬赏任务 · 实时列表", 15, true));
                var hint = HelpText("悬赏列表会随官方倒计时自动刷新，可查看当前任务池、双倍奖励与剩余次数。");
                hint.Margin = new(0, 4, 0, 0);
                intro.Children.Add(hint);
                Add(layout, intro, 0);
                var open = Button("悬赏列表与批量设置", () => ShowWantedBoard());
                open.Style = Resource<Style>("AccentTintButton");
                open.VerticalAlignment = VerticalAlignment.Center;
                open.Margin = new(0);
                Add(layout, open, 1);
                var hero = HeroCard(layout, new(18, 13, 18, 13));
                hero.Margin = new(0, 0, 0, 12);
                routineItems.Children.Add(hero);
            }
            var recipes = catalog.Tasks.Where(t => VisibleRoutineCatalog.IsVisible(t.Id, now) &&
                (routineGroup == "方案任务库" || t.Id is "RCP-017" or "RCP-018"));
            foreach (var definition in recipes.Where(t => (t.Id=="RCP-008"?AdventureSearch:t.Name).Contains(routineQuery, StringComparison.OrdinalIgnoreCase)).OrderBy(t => t.OriginalOrder))
            {
                var task = definition.Create();
                var flow = DailyExecutionCatalog.Find(task);
                var text = DailyExecutionCatalog.IsPrepared(task) || DailyExecutionCatalog.IsAdventure(task) ? DailyHint(task) :
                    flow is not null ? $"包含 {flow.Steps.Count} 项操作。" : "查看此任务的设置。";
                items.Add(LibraryCard(RoutineTitle(definition.Id,definition.Name), "日常任务 · " + definition.Group, text, "配置并加入",
                    () => EditRecipe(definition), () => EditRecipe(definition, true),
                    PageBadge(r => RecipeCardStatus(r, definition, task))));
            }
            if (routineGroup == "悬赏任务")
            {
                foreach (string name in new[] { "日常任务", "支线任务" }.Where(n => n.Contains(routineQuery, StringComparison.OrdinalIgnoreCase)))
                {
                    bool daily = name == "日常任务";
                    var task = new TaskInstance { Kind = "quest", DefinitionId = daily ? "QUEST-DAILY" : "QUEST-SIDE" };
                    void Open() => _ = ShowQuestTasksAsync(daily ? "daily" : "side");
                    items.Add(LibraryCard(name, "接取 → 完成 → 交付", "打开任务列表，即可管理接取和交付。",
                        "读取任务列表", Open, Open, PageBadge(r => r.Resolve(task)), opensList:true));
                }
            }
        }
        else
        {
            var entries = new List<(int Order, uint Tie, FrameworkElement Card)>();
            if (routineGroup == "普通任务" && VisibleRoutineCatalog.IsVisible("RCP-019", now) &&
                "守卫须弥山 城南 城东 城北 城西 羽毛".Contains(routineQuery.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                var guardian = DailyExecutionCatalog.CreateFreeGuardian(catalog);
                var guardianCard = LibraryCard("守卫须弥山", "日常任务 · 四城门", DailyHint(guardian),
                    "配置并加入",
                    () => EditDailyOperation(guardian, false),
                    () => EditDailyOperation(guardian, true),
                    PageBadge(r => r.Resolve(guardian)));
                entries.Add((Array.IndexOf(RoutineOrder, "守卫须弥山"), 0, guardianCard));
            }
            foreach (var button in VisibleRoutineCatalog.VisibleButtons(catalog, now)
                .Where(b => FeatureOrganization.Locate(b) is var placement && placement.Area == "routine" && placement.Group == routineGroup &&
                    !DailyExecutionCatalog.IsLegacyDice(b.Id) &&
                    (b.Id=="BTN-370062314" ? AdventureSearch : b.Name).Contains(routineQuery, StringComparison.OrdinalIgnoreCase)))
            {
                var placement = FeatureOrganization.Locate(button);
                string note = routineGroup switch
                {
                    "活动任务" => "查看活动任务设置。",
                    "联盟增益" => "领取联盟增益，可为额外领取设置贡献预算。",
                    _ => "查看此项目的功能资料。"
                };
                var draft = placement.CanQueue ? FeatureOrganization.CreateAction(button) : null;
                if (draft?.DefinitionId=="BTN-370062314")DailyExecutionCatalog.NewAdventure(draft);
                var live = draft == null ? null : DailyExecutionCatalog.Find(draft);
                bool prepared=draft is not null && (DailyExecutionCatalog.IsPrepared(draft) || DailyExecutionCatalog.IsAdventure(draft));
                if (prepared) note = DailyHint(draft!);
                else if (live is { Steps.Count: 1 })
                    note = button.Name switch
                    {
                        "领取时光之礼" => "领取当前存档可用的时光之礼奖励。",
                        _ => "按当前存档状态执行此项日常任务。"
                    };
                else if (live is not null)
                    note = $"包含 {live.Steps.Count} 项操作。" + (live.Key == "liveness-shortcut" ? "仅领取已完成任务的活跃度及达标宝箱。建议放在方案末尾。" : "");
                var status = PageBadge(r => draft == null ? r.Resolve(button) : r.Resolve(draft));
                var title=RoutineTitle(button.Id,button.Name);
                var card = LibraryCard(title, "单项任务 · " + placement.Group, OnTimeBoatPage ? "" : note,
                    placement.CanQueue ? "配置并加入" : "查看资料",
                    draft is null ? null : () => { if (prepared) EditDailyOperation(draft,false); else AddToCurrentPlan(draft.Copy()); },
                    draft is null ? () => StartUnavailableFeature(button.Name) : () => { if (prepared) EditDailyOperation(draft,true); else StartStandalone(draft); },
                    status);
                int order = routineGroup == "普通任务" ? Array.IndexOf(RoutineOrder, title) : 0;
                entries.Add((order < 0 ? int.MaxValue : order, button.OriginalControlId, card));
            }
            foreach (var entry in entries.OrderBy(e => e.Order).ThenBy(e => e.Tie))
                items.Add(entry.Card);
        }
        if (OnTimeBoatPage) refreshPageActions?.Invoke();
        if (items.Count == 0 && (routineItems.Children.Count==0 || OnTimeBoatPage))
        {
            routineItems.Children.Add(Card(Text("没有匹配的日常，试试其他名称或分类。", 13, false, "MutedBrush"))); return;
        }
        routineItems.Children.Add(FormGrid(items));
    }
    // The library opens a picker. Plans and the dialog's Run button always check
    // the exact selection instead, even when a different route is available.
    private static BadgeInfo? RecipeCardStatus(QuotaBadgeResolver resolver, TaskDefinition definition, TaskInstance initial)
    {
        var status = resolver.Resolve(initial);
        if (status?.Blocker is not { } reason ||
            DailyExecutionCatalog.Definition(initial)?.Operation != "dungeon-recipe" ||
            definition.Fields.FirstOrDefault(f => f is { Key: "target", Type: "choice" }) is not { } target)
            return status;

        var tier = definition.Fields.FirstOrDefault(f => f is { Key: "mode", Type: "choice" });
        var candidate = initial.Copy();
        bool CanSelect() => DailyExecutionCatalog.RouteLimit(candidate) == null &&
            resolver.Resolve(candidate)?.Blocker == null;
        foreach (var option in DailyExecutionCatalog.DisplayChoices(initial, target))
        {
            if (!option.IsSelectable) continue;
            candidate.Values["target"] = option.Index;
            if (tier == null)
            {
                if (!CanSelect()) continue;
            }
            else
            {
                bool found = false;
                foreach (var mode in DailyExecutionCatalog.DisplayChoices(candidate, tier))
                {
                    if (!mode.IsSelectable) continue;
                    candidate.Values["mode"] = mode.Index;
                    if (CanSelect()) { found = true; break; }
                }
                if (!found) continue;
            }
            return new("可改选目标", "muted", $"默认选项暂不可用。{reason.TrimEnd('。')}。请在配置中改选目标或阶数。");
        }
        return status;
    }

    private Border LibraryCard(string title, string category, string description, string actionLabel, Action? action, Action startAction, Border? statusBadge = null, bool opensList = false)
    {
        var body = new DockPanel();
        var header = new WrapPanel();
        var heading = Text(title, 14, true);
        heading.VerticalAlignment = VerticalAlignment.Center;
        heading.Margin = new(0, 0, 8, 0);
        header.Children.Add(heading);
        var group = NeutralPill(Text(category, 11, false, "MutedBrush"));
        group.Margin = new(0, 2, 0, 2);
        header.Children.Add(group);
        if (statusBadge != null) header.Children.Add(statusBadge);
        DockPanel.SetDock(header, Dock.Top);
        body.Children.Add(header);
        var footer = new StackPanel();
        footer.Children.Add(Divider(10, 9));
        var actions = new WrapPanel();
        var start = Button(action is null ? "查看资料" : readOnlyUseBuild ? "查看设置" : "单独启动", startAction);
        start.Style = Resource<Style>("AccentTintButton");
        start.Padding = new(11, 5, 11, 5);
        start.FontSize = 12;
        start.ToolTip = action is null ? "查看此项目的说明。" : readOnlyUseBuild ? "查看当前任务的设置。" : "运行当前任务。";
        if (statusBadge != null && action != null && !readOnlyUseBuild && !opensList)
        {
            string? originalHint = start.ToolTip as string;
            void UpdateLaunch()
            {
                string? blocker = (statusBadge.Tag as BadgeInfo)?.Blocker;
                start.IsEnabled = blocker == null;
                start.ToolTip = blocker ?? originalHint;
            }
            ToolTipService.SetShowOnDisabled(start, true);
            refreshPageActions += UpdateLaunch;
            UpdateLaunch();
        }
        actions.Children.Add(start);
        if (action is not null)
        {
            var add = Button(actionLabel, action);
            add.Padding = start.Padding;
            add.FontSize = start.FontSize;
            actions.Children.Add(add);
        }
        footer.Children.Add(actions);
        DockPanel.SetDock(footer, Dock.Bottom);
        body.Children.Add(footer);
        var note = Text(description, 12, false, "MutedBrush");
        note.LineHeight = 19;
        note.Margin = new(0, 6, 0, 0);
        if (description.Length == 0) note.Visibility = Visibility.Collapsed;
        body.Children.Add(note);
        var card = Card(body, new Thickness(16, 13, 16, 12), interactive: true);
        card.Margin = new(0, 0, 0, 12);
        return card;
    }
    private void EditRecipe(TaskDefinition definition, bool runDirect = false)
    {
        if (!EditsValid()) return;
        var task = definition.Create(); task.Enabled = true;
        if(definition.Id=="RCP-008")DailyExecutionCatalog.NewAdventure(task);
        var dialog = new AppDialog(this, "配置任务 · " + TaskLabel(task), 680);
        var intro = runDirect ? "设置完成后即可运行本项。" : "将任务添加到方案「" + Plan.Name + "」。";
        var note = Text(intro, 12, false, "MutedBrush");
        note.Margin = new Thickness(0, 0, 0, 20); dialog.Body.Children.Add(note);
        dialog.AddAction("取消", DialogChoice.Cancel);
        void Finish(DialogChoice choice)
        {
            if (!EditsValid() || choice==DialogChoice.Secondary && !CheckDailyTeam(task)) return;
            if (!ReadyToRoll(dialog,task))return;
            if (choice==DialogChoice.Primary && TaskCapacityReason(1) is { } full)
            { AppDialog.ShowMessage(dialog,"方案容量不足",full); return; }
            if (task.DefinitionId=="RCP-020" && DailyExecutionCatalog.RouteLimit(task)!=null) return;
            if (CheckPlanInputs(new RoutinePlan { Tasks = [task] })) dialog.Finish(choice);
        }
        var join = Button("加入执行方案", () => Finish(DialogChoice.Primary), !runDirect); join.Margin = new Thickness(8, 0, 0, 0); join.IsDefault = !runDirect; dialog.Actions.Children.Add(join);
        var run = Button("单独启动", () => Finish(DialogChoice.Secondary), runDirect); run.Margin = new Thickness(8, 0, 0, 0); run.IsDefault = runDirect; dialog.Actions.Children.Add(run);
        void CheckTier()
        {
            var reason = HasInputErrors(task) ? "请修正标红的参数。" : DailyExecutionCatalog.AdventureBlocker(task) ?? DailyExecutionCatalog.RouteLimit(task);
            join.IsEnabled = reason == null;
            join.ToolTip = reason;
            var gate = reason ?? Badges.Resolve(task)?.Blocker;
            run.IsEnabled = gate == null;
            run.ToolTip = gate;
            note.Text = runDirect && gate != null && DailyExecutionCatalog.AdventureBlocker(task)==null ? gate : intro;
            ToolTipService.SetShowOnDisabled(join,true);
            ToolTipService.SetShowOnDisabled(run,true);
        }
        BuildRecipeFields(dialog.Body, task, CheckTier);
        // NumberEditor keeps the last valid value. Invalid edits do not invoke
        // its value callback, so observe the bubbled event after field validation.
        dialog.Body.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((_, _) =>
        {
            if (HasInputErrors(task) || !join.IsEnabled) CheckTier();
        }), true);
        CheckTier();
        dialog.ShowDialog();
        inputErrors.RemoveWhere(k => k.StartsWith(task.InstanceId.ToString(), StringComparison.Ordinal));
        if (dialog.Choice == DialogChoice.Primary) AddToCurrentPlan(task);
        else if (dialog.Choice == DialogChoice.Secondary) StartStandalone(task);
    }
    private void RenderInventory()
    {
        var root = PageLayout("物资管理", "清点背包库存、推算打造材料与核对商城兑换");
        var body = new DockPanel();
        var tabs = new WrapPanel();
        foreach (string group in InventoryGroups)
        {
            var button = TabButton(InventoryTitle(group), () => { if (!EditsValid()) return; inventoryGroup = group; RenderPage(); }, inventoryGroup == group);
            tabs.Children.Add(button);
        }
        var track = SegmentedTrack(tabs);
        DockPanel.SetDock(track, Dock.Top);
        body.Children.Add(track);
        if (inventoryGroup is "道具背包" or "装备背包" or "羽毛背包")
        {
            body.Children.Add(BuildInventoryPane(inventoryGroup == "装备背包", feathers: inventoryGroup == "羽毛背包"));
            Add(root, body, 0, 1);
            return;
        }
        if (inventoryGroup is "极限装备" or "法宝合成")
        {
            body.Children.Add(BuildCraftingPane(inventoryGroup == "法宝合成"));
            Add(root, body, 0, 1);
            return;
        }
        body.Children.Add(BuildShopPreviewPane());
        Add(root, body, 0, 1);
    }
    private void RenderCompanions()
    {
        var root = PageLayout("宠物坐骑", "查看资质与属性，筛选并管理出战和放生");
        var body = new DockPanel(); var tabs = new WrapPanel();
        foreach (string group in CompanionGroups)
        {
            var button = TabButton(group, () => { if (!EditsValid()) return; companionGroup = group; RenderPage(); }, companionGroup == group); tabs.Children.Add(button);
        }
        var track = SegmentedTrack(tabs);
        DockPanel.SetDock(track, Dock.Top);
        body.Children.Add(track);
        body.Children.Add(BuildCompanionBagPane(companionGroup == "坐骑背包"));
        Add(root, body, 0, 1);
    }
}
