using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private string routineGroup = "普通任务";
    private string routineQuery = "";
    private string inventoryGroup = "道具背包";
    private string companionGroup = "捕捉宠物";
    private StackPanel? routineItems;
    private string? catalogCaptureTarget;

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
        var templateHint = Text($"可导入当期 {templateCount} 项日常，含神秘商店、守卫须弥山和 4399 骰子。", 12, false, "MutedBrush");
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
        foreach (string label in new[] { "普通任务", "生存大冒险", "悬赏任务", "联盟增益", "次数重置", "方案任务库", "九转炼丹" })
        {
            if(label=="九转炼丹" && !AlchemyOpen) continue;
            var chip = TabButton(label, () => { if (!EditsValid()) return; routineGroup = label; RenderPage(); }, routineGroup == label);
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
        "领取时光之礼", "冒险领取骰子", "领取活跃奖励", "VIP日常礼包", "周末双倍加成", "螺旋地狱五次",
        "消耗十亿灵魂", "使用十个馒头", "一键拯救NPC", "投掷4399骰子", "投掷9981骰子", "投掷2026骰子", "领取迷宫礼包"
    ];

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
            foreach (var definition in recipes.Where(t => t.Name.Contains(routineQuery, StringComparison.OrdinalIgnoreCase)).OrderBy(t => t.OriginalOrder))
            {
                var task = definition.Create();
                var flow = DailyExecutionCatalog.Find(task);
                var text = DailyExecutionCatalog.IsPrepared(task) ? DailyHint(task) :
                    flow is not null ? $"包含 {flow.Steps.Count} 项操作。" : "查看此任务的设置。";
                items.Add(LibraryCard(definition.Name, "日常任务 · " + definition.Group, text, "配置并加入",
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
                    b.Name.Contains(routineQuery, StringComparison.OrdinalIgnoreCase)))
            {
                var placement = FeatureOrganization.Locate(button);
                string note = routineGroup switch
                {
                    "活动任务" => "查看活动任务设置。",
                    "联盟增益" => "领取联盟增益，可为额外领取设置贡献预算。",
                    _ => "查看此项目的功能资料。"
                };
                var draft = placement.CanQueue ? FeatureOrganization.CreateAction(button) : null;
                var live = draft == null ? null : DailyExecutionCatalog.Find(draft);
                bool prepared=draft is not null && DailyExecutionCatalog.IsPrepared(draft);
                if (prepared) note = DailyHint(draft!);
                else if (live is { Steps.Count: 1 })
                    note = button.Name switch
                    {
                        "领取时光之礼" => "领取当前存档可用的时光之礼奖励。",
                        "冒险领取骰子" => "领取本日可用的冒险骰子。",
                        _ => "按当前存档状态执行此项日常任务。"
                    };
                else if (live is not null)
                    note = $"包含 {live.Steps.Count} 项操作。" + (live.Key == "liveness-shortcut" ? "仅领取已完成任务的活跃度及达标宝箱。" : "");
                var status = PageBadge(r => draft == null ? r.Resolve(button) : r.Resolve(draft));
                var card = LibraryCard(button.Name, "单项任务 · " + placement.Group, OnTimeBoatPage ? "" : note,
                    placement.CanQueue ? "配置并加入" : "查看资料",
                    draft is null ? null : () => { if (prepared) EditDailyOperation(draft,false); else AddToCurrentPlan(draft.Copy()); },
                    draft is null ? () => StartUnavailableFeature(button.Name) : () => { if (prepared) EditDailyOperation(draft,true); else StartStandalone(draft); },
                    status);
                int order = routineGroup == "普通任务" ? Array.IndexOf(RoutineOrder, button.Name) : 0;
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
        var dialog = new AppDialog(this, "配置任务 · " + definition.Name, 680);
        var intro = runDirect ? "设置完成后即可运行本项。" : "将任务添加到方案「" + Plan.Name + "」。";
        var note = Text(intro, 12, false, "MutedBrush");
        note.Margin = new Thickness(0, 0, 0, 20); dialog.Body.Children.Add(note);
        dialog.AddAction("取消", DialogChoice.Cancel);
        void Finish(DialogChoice choice)
        {
            if (!EditsValid() || choice==DialogChoice.Secondary && !CheckDailyTeam(task)) return;
            if (task.DefinitionId=="RCP-020" && DailyExecutionCatalog.RouteLimit(task)!=null) return;
            if (CheckPlanInputs(new RoutinePlan { Tasks = [task] })) dialog.Finish(choice);
        }
        var join = Button("加入执行方案", () => Finish(DialogChoice.Primary), !runDirect); join.Margin = new Thickness(8, 0, 0, 0); join.IsDefault = !runDirect; dialog.Actions.Children.Add(join);
        var run = Button("单独启动", () => Finish(DialogChoice.Secondary), runDirect); run.Margin = new Thickness(8, 0, 0, 0); run.IsDefault = runDirect; dialog.Actions.Children.Add(run);
        void CheckTier()
        {
            var reason = HasInputErrors(task) ? "请修正标红的参数。" : DailyExecutionCatalog.RouteLimit(task);
            join.IsEnabled = reason == null;
            join.ToolTip = reason;
            var gate = reason ?? Badges.Resolve(task)?.Blocker;
            run.IsEnabled = gate == null;
            run.ToolTip = gate;
            note.Text = runDirect && gate != null ? gate : intro;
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
        foreach (string group in new[] { "道具背包", "装备背包", "羽毛背包", "极限装备", "法宝合成", "商城兑换" })
        {
            var button = TabButton(group == "极限装备" ? "装备打造" : group, () => { if (!EditsValid()) return; inventoryGroup = group; RenderPage(); }, inventoryGroup == group);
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
        var root = PageLayout("宠物坐骑", "按资质与属性筛选宠物坐骑，管理当前档案捕捉条件");
        var body = new DockPanel(); var tabs = new WrapPanel();
        foreach (string group in new[] { "捕捉宠物", "宠物背包", "捕捉坐骑", "坐骑背包" })
        {
            var button = TabButton(group, () => { if (!EditsValid()) return; companionGroup = group; RenderPage(); }, companionGroup == group); tabs.Children.Add(button);
        }
        var track = SegmentedTrack(tabs);
        DockPanel.SetDock(track, Dock.Top);
        body.Children.Add(track);
        if (companionGroup is "宠物背包" or "坐骑背包")
        {
            body.Children.Add(BuildCompanionBagPane(companionGroup == "坐骑背包"));
            Add(root, body, 0, 1);
            return;
        }
        var panel = new StackPanel();
        panel.Children.Add(Elevated(BuildCompanionCaptureSettings(companionGroup == "捕捉坐骑"), 20));
        panel.Children.Add(SourceActions("companions", companionGroup));
        body.Children.Add(Scroll(panel)); Add(root, body, 0, 1);
    }

    private UIElement BuildCompanionCaptureSettings(bool mounts)
    {
        var profile = state.ActiveProfile;
        var saved = mounts ? profile.MountCapture : profile.PetCapture;
        var panel = new StackPanel();
        panel.Children.Add(Text(mounts ? "坐骑捕捉条件" : "宠物捕捉条件", 16, true));
        var subtitle = Text("留空项自动跳过，保存后仅作用于当前本地档案", 12, false, "MutedBrush");
        subtitle.Margin = new Thickness(0, 5, 0, 16);
        panel.Children.Add(subtitle);

        string[] targets = ["不限品种", .. CompanionCaptureSettings.Targets(mounts)];
        var target = new ComboBox { ItemsSource = targets, SelectedIndex = Math.Max(0, Array.IndexOf(targets, catalogCaptureTarget ?? saved?.Target)) };
        catalogCaptureTarget=null;
        System.Windows.Automation.AutomationProperties.SetName(target, "目标品种");
        panel.Children.Add(Field("目标品种", target));
        var source = Text("", 12, false, "MutedBrush");
        source.Margin = new(0, 0, 0, mounts ? 12 : 6);
        panel.Children.Add(source);
        void ShowSource()
        {
            var species = CaptureSpecies.Find(target.SelectedItem as string, mounts);
            if (species == null) { source.Text = "选择具体目标可查看捕捉地点、道具和资质范围。"; return; }
            string label = mounts ? species.Name : $"{species.YoungName} → {species.Name}";
            string tool = mounts ? (species.ToolId == 0 ? "普通捕捉" : species.Tool) : "木灵、火灵或紫金葫芦";
            source.Text = $"{label} · {species.Area} · {tool}\n" +
                $"捕捉地点  {species.OriginalLocation}\n"+CaptureRanges.For(species).Label;
        }
        target.SelectionChanged += (_,_) => ShowSource();
        ShowSource();
        if (!mounts)
        {
            var babyHint = Text("仅宝宝开启时，背包中无法确定身份的宠物会列为待核。", 12, false, "MutedBrush");
            babyHint.Margin = new(0, 0, 0, 12);
            panel.Children.Add(babyHint);
        }
        var attempts = NumberInput("尝试次数", saved?.Attempts);
        var health = NumberInput("最低生命资质", saved?.Health);
        var attack = NumberInput("最低攻击资质", saved?.Attack);
        var defense = NumberInput("最低防御资质", saved?.Defense);
        var potential = NumberInput("最低潜力", saved?.Potential);
        var bone = NumberInput("最低根骨", saved?.Bone);
        var spirit = NumberInput("最低灵力", saved?.Spirit);
        var baby = new CheckBox { Content = "仅宝宝", IsChecked = saved?.BabyOnly == true };
        if (!mounts)
        {
            baby.VerticalAlignment = VerticalAlignment.Center;
            baby.Margin = new Thickness(4, 8, 0, 0);
            panel.Children.Add(FormGrid([Field("尝试次数", attempts), baby], columns: 3));
        }
        var fields = new List<FrameworkElement>
        {
            Field("最低生命资质", health), Field("最低攻击资质", attack), Field("最低防御资质", defense)
        };
        if (mounts) fields.Insert(0, Field("尝试次数", attempts));
        else fields.AddRange([Field("最低潜力", potential), Field("最低根骨", bone), Field("最低灵力", spirit)]);
        panel.Children.Add(FormGrid(fields, columns: mounts ? 2 : 3));
        var status = Text("", 12, false, "MutedBrush");
        CompanionCaptureSettings? ReadRule(bool persist)
        {
            if (!EditsValid()) return null;
            if (!TryRead(attempts, out int? count) || count == 0 || !TryRead(health, out int? minHealth) ||
                !TryRead(attack, out int? minAttack) || !TryRead(defense, out int? minDefense) ||
                !TryRead(potential, out int? minPotential) || !TryRead(bone, out int? minBone) || !TryRead(spirit, out int? minSpirit))
            {
                status.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
                status.Text = "尝试次数须为正整数，其余条件可填写非负整数。";
                return null;
            }

            string? species = target.SelectedIndex > 0 ? (string)target.SelectedItem : null;
            var settings = mounts ? new CompanionCaptureSettings(count, minHealth, minAttack, minDefense, Target: species)
                : new CompanionCaptureSettings(count, minHealth, minAttack, minDefense, minPotential, minBone, minSpirit, baby.IsChecked == true, species);
            if (!persist) return settings;
            var previous = mounts ? profile.MountCapture : profile.PetCapture;
            if (mounts) profile.MountCapture = settings; else profile.PetCapture = settings;
            if (TrySave())
            {
                status.SetResourceReference(TextBlock.ForegroundProperty, "SuccessBrush");
                (mounts ? mountBagFilters : petBagFilters).ApplyProfile = profile.ProfileId;
                status.Text = "已保存，打开对应背包即可核对。";
                return settings;
            }
            else if (mounts) profile.MountCapture = previous;
            else profile.PetCapture = previous;
            return null;
        }
        var save = Button("保存本地捕捉条件", () => ReadRule(true), true);
        save.HorizontalAlignment = HorizontalAlignment.Left;
        var actions = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        status.VerticalAlignment = VerticalAlignment.Center;
        actions.Children.Add(save);
        actions.Children.Add(status);
        panel.Children.Add(actions);
        panel.Children.Add(BuildCaptureActions(mounts,()=>ReadRule(true),()=>ReadRule(false)));
        return panel;

        static TextBox NumberInput(string label, int? value)
        {
            var input = new TextBox { Text = value?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "", MaxLength = 10 };
            input.SetResourceReference(Control.FontFamilyProperty, "MonoFont");
            System.Windows.Automation.AutomationProperties.SetName(input, label);
            return input;
        }

        static bool TryRead(TextBox input, out int? value)
        {
            string text = input.Text.Trim();
            value = null;
            if (text.Length == 0) return true;
            if (!int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int parsed)) return false;
            value = parsed;
            return true;
        }
    }

    private Border SourceActions(string area, string group)
    {
        var panel = new StackPanel();
        foreach (var button in catalog.Buttons.Where(b => FeatureOrganization.Locate(b) is var p && p.Area == area && p.Group == group).OrderBy(b => b.OriginalControlId))
        {
            var link = Button(button.Name,()=>OpenFeature(button));
            link.Margin = new Thickness(0, 6, 0, 0);
            link.HorizontalAlignment=HorizontalAlignment.Left;
            panel.Children.Add(link);
        }
        var source = Button("查看全部功能资料", () => Go("catalog")); source.Margin = new Thickness(0, 20, 0, 0); source.HorizontalAlignment = HorizontalAlignment.Left; panel.Children.Add(source);
        var reference = Card(new Expander { Header = "原版功能资料", Content = panel }, new Thickness(14, 6, 14, 6));
        reference.Margin = new Thickness(0, 12, 0, 0);
        return reference;
    }
}
