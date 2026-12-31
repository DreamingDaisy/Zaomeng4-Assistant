using System.Windows;
using System.Windows.Controls;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private StackPanel? planRows;
    private Expander? archivedTasks;
    private Button? planCapacity;
    private Button? selectVisible;
    private TextBlock? planFilterHint;
    private ScrollViewer? planScroll;
    private string planFacet = "全部";

    private void Go(string target)
    {
        if (!EditsValid()) return;
        page = target; RenderPage();
    }

    private Button PlannerCommand(string content, string icon, Action action)
    {
        var button = Button(content, action);
        button.Tag = content.Trim('↑', '↓', '▾', ' ');
        button.ContentTemplate = Resource<DataTemplate>("PlannerCommand");
        UiProps.SetIconData(button, icon);
        return button;
    }

    private void RenderDaily()
    {
        var chooser = new StackPanel { Width = 190 };
        chooser.Children.Add(Text("当前执行方案", 11, false, "MutedBrush"));
        planPicker = new ComboBox { ItemsSource = state.ActiveProfile.Plans, DisplayMemberPath = "Name", SelectedItem = Plan, Margin = new Thickness(0, 7, 0, 0) };
        planPicker.SelectionChanged += (_, _) =>
        {
            if (planPicker?.SelectedItem is not RoutinePlan next || next.PlanId == Plan.PlanId) return;
            if (!TrySave()) { planPicker.SelectedItem = Plan; return; }
            state.ActiveProfile.ActivePlanId = next.PlanId;
            selectedTask = null; dailyQuery = ""; onlyEnabled = false; planFacet = "全部";
            MarkDirty(); TrySave(); RenderPage();
        };
        chooser.Children.Add(planPicker);
        var root = PageLayout("执行方案", "编排日常与副本执行顺序，展开卡片即可微调参数", chooser);
        var content = new Grid();
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        content.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });

        if (lastRemoval?.PlanId == Plan.PlanId)
        {
            var undoRow = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
            var notice = Text($"已删除 {lastRemoval.Items.Count} 项任务", 12, false, "MutedBrush"); notice.VerticalAlignment = VerticalAlignment.Center; Add(undoRow, notice, 0);
            Add(undoRow, Button("撤销", RestoreLastRemoval), 1);
            var banner = Card(undoRow, new Thickness(12)); banner.Margin = new Thickness(0, 0, 0, 12); Add(content, banner, 0);
        }
        var shortcuts = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        shortcuts.Children.Add(Button("＋ 日常任务", () => { routineGroup = "方案任务库"; Go("routine"); }, true));
        shortcuts.Children.Add(Button("＋ 副本刷取", () => Go("farming")));
        var dailyImport = Button("导入日常方案", () => ImportTemplate(false));
        dailyImport.ToolTip = "新建日常方案，含神秘商店、联盟贡献、守卫须弥山和冒险骰子。冒险投掷需先在设置中授权，也可改为仅领取。保留原方案。";
        shortcuts.Children.Add(dailyImport);
        var fullImport = Button("导入全部活动", () => ImportTemplate(true));
        fullImport.ToolTip = "按当前档期新建方案，包含日常、对战及副本任务。保留当前方案。";
        shortcuts.Children.Add(fullImport);
        var management = PlannerCommand("方案操作 ▾", "M1 2 L5 6 9 2", () => { });
        management.Click += (_, _) => ShowPlanMenu(management); shortcuts.Children.Add(management);
        Add(content, shortcuts, 0, 1);

        var filters = new StackPanel();
        var currentTasks = VisibleRoutineCatalog.InSeason(Plan, RoutineNow).Tasks;
        var facets = new WrapPanel();
        foreach (string label in new[] { "全部", "日常任务", "副本刷取" })
        {
            string next = label;
            int count = label == "全部" ? currentTasks.Count : currentTasks.Count(t => FeatureOrganization.TaskGroup(t) == label);
            var chip = TabButton(label + "  " + count, () => { if (!EditsValid()) return; planFacet = next; RenderPage(); }, planFacet == label);
            facets.Children.Add(chip);
        }
        var scope = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
        Add(scope, SegmentedTrack(facets), 0);
        planCapacity = Button("", () =>
        {
            if (archivedTasks?.Visibility != Visibility.Visible) return;
            archivedTasks.IsExpanded = true;
            UpdateLayout();
            planScroll?.ScrollToVerticalOffset(archivedTasks.TranslatePoint(new Point(), planRows).Y);
        });
        planCapacity.VerticalAlignment = VerticalAlignment.Center;
        planCapacity.Margin = new Thickness(8, 0, 0, 0);
        planCapacity.Padding = new Thickness(10, 4, 10, 4);
        Add(scope, planCapacity, 1);
        filters.Children.Add(scope);
        var searchRow = Columns(new GridLength(1, GridUnitType.Star), new GridLength(12), GridLength.Auto, new GridLength(10), GridLength.Auto);
        var search = new TextBox { Text = dailyQuery, Tag = "搜索任务或目标地图…", MinWidth = 110 };
        UiProps.SetIconData(search, UiProps.Search);
        search.TextChanged += (_, _) => { if (!EditsValid()) return; dailyQuery = search.Text; RefreshTasks(); };
        Add(searchRow, search, 0);
        var enabled = new CheckBox { Content = "只看已勾选", IsChecked = onlyEnabled, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        enabled.Click += (_, _) => { if (!EditsValid()) { enabled.IsChecked = onlyEnabled; return; } onlyEnabled = enabled.IsChecked == true; RefreshTasks(); };
        var selection = new StackPanel { Orientation = Orientation.Horizontal };
        selectVisible = Button("全选", () =>
        {
            if (!EditsValid()) return;
            var targets = VisibleTasks().Where(t => !DailyExecutionCatalog.IsLocalSurvival(t)).ToList();
            if (targets.Count == 0) return;
            var eligible = targets.Where(t=>t.Enabled || DailyExecutionCatalog.AdventureBlocker(t)==null).ToList();
            bool check = eligible.Any(t=>!t.Enabled);
            if (eligible.Count==0 || check && eligible.Count!=targets.Count)
                ShowToast($"已跳过 {targets.Count-eligible.Count} 项冒险，请先在设置中允许消耗骰子或改为仅领取。");
            if (eligible.Count==0) return;
            foreach (var task in eligible) task.Enabled = check;
            MarkDirty();
            RefreshTasks();
        });
        selectVisible.MinWidth = 82;
        selectVisible.Margin = new Thickness(0, 0, 12, 0);
        selection.Children.Add(selectVisible);
        selection.Children.Add(enabled);
        Add(searchRow, selection, 2);
        var batch = PlannerCommand("批量 ▾", "M1 2 L5 6 9 2", () => { }); batch.Margin = new Thickness(0);
        batch.Click += (_, _) => ShowBatchMenu(batch,false);
        Add(searchRow, batch, 4); filters.Children.Add(searchRow);
        planFilterHint=Text("",12,false,"WarningBrush");
        planFilterHint.Margin=new(0,7,0,0);
        filters.Children.Add(planFilterHint);
        filters.Margin = new Thickness(0, 0, 0, 12); Add(content, filters, 0, 2);
        planRows = new StackPanel();
        archivedTasks = new Expander { Visibility = Visibility.Collapsed };
        var planContent = new StackPanel();
        planContent.Children.Add(planRows);
        planContent.Children.Add(archivedTasks);
        planScroll = Scroll(planContent); Add(content, planScroll, 0, 3);
        Add(root, content, 0, 1); RefreshTasks();
    }

    private ContextMenu NewMenu()
    {
        var menu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        menu.SetResourceReference(Control.BackgroundProperty, "CardBrush");
        menu.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        return menu;
    }
    private static void MenuAction(ContextMenu menu, string label, Action action, bool enabled = true)
    { var item = new MenuItem { Header = label, IsEnabled = enabled }; item.Click += (_, _) => action(); menu.Items.Add(item); }
    private void ShowPlanMenu(Button anchor)
    {
        var menu = NewMenu();
        MenuAction(menu, "新建空白方案", () => CreatePlan(false));
        MenuAction(menu, "复制当前方案", () => CreatePlan(true));
        MenuAction(menu, "重命名", RenamePlan);
        menu.Items.Add(new Separator());
        MenuAction(menu, "导入方案…", ImportPlan); MenuAction(menu, "导出当前方案…", ExportPlan);
        menu.Items.Add(new Separator());
        MenuAction(menu, "删除当前方案…", DeleteCurrentPlan, !HasActiveWriteOperation);
        menu.PlacementTarget = anchor; menu.IsOpen = true;
    }

    private void DeleteCurrentPlan()
    {
        if (HasActiveWriteOperation || !EditsValid()) return;
        var profile = state.ActiveProfile;
        var plan = Plan;
        var dialog = new AppDialog(this, "删除当前方案", 480);
        dialog.Body.Children.Add(AppDialog.Label($"「{profile.Name}」中的「{plan.Name}」", 16));
        dialog.Body.Children.Add(AppDialog.Label($"将删除整套方案及全部 {plan.Tasks.Count} 项任务，包含未勾选、被筛选隐藏和非当期的任务。此操作无法撤销。"));
        dialog.Body.Children.Add(HelpText(profile.Plans.Count == 1
            ? "这是最后一套方案。删除后会新建一套空白方案，保留游戏存档和一键日常设置。"
            : "其他方案、游戏存档和一键日常设置不受影响。"));
        dialog.AddAction("取消", DialogChoice.Cancel, isDefault:true);
        dialog.AddAction("确认删除方案", DialogChoice.Primary, primary:true);
        dialog.ShowDialog();
        if (dialog.Choice != DialogChoice.Primary || HasActiveWriteOperation ||
            !ReferenceEquals(state.ActiveProfile, profile) || !ReferenceEquals(Plan, plan)) return;
        if (!PlanTaskEdits.DeleteCurrent(profile, plan.PlanId, TrySave)) return;
        if (lastRemoval?.PlanId == plan.PlanId) lastRemoval = null;
        selectedTask = null; dailyQuery = ""; onlyEnabled = false; planFacet = "全部";
        RenderPage();
        LogLocal($"已删除方案「{plan.Name}」，当前为「{Plan.Name}」。");
    }

    private IEnumerable<TaskInstance> VisibleTasks() => VisibleRoutineCatalog.InSeason(Plan, RoutineNow).Tasks.Where(t =>
        (planFacet == "全部" || FeatureOrganization.TaskGroup(t) == planFacet) && (!onlyEnabled || t.Enabled && !DailyExecutionCatalog.IsLocalSurvival(t)) &&
        (TaskLabel(t) + Summary(t)).Contains(dailyQuery, StringComparison.OrdinalIgnoreCase));
    private void UpdateSelectVisible(IReadOnlyList<TaskInstance> visible)
    {
        if(planFilterHint!=null)
        {
            int shown=visible.Count(t=>t.Enabled && !DailyExecutionCatalog.IsLocalSurvival(t));
            int hidden=SelectedPlanCount-shown;
            planFilterHint.Text=hidden>0 ? $"共勾选 {shown+hidden} 项，当前显示 {shown} 项。隐藏的 {hidden} 项也会执行。" : "";
            planFilterHint.Visibility=hidden>0 ? Visibility.Visible : Visibility.Collapsed;
        }
        if(selectVisible==null)return;
        var targets=visible.Where(t=>!DailyExecutionCatalog.IsLocalSurvival(t)).ToList();
        selectVisible.IsEnabled=targets.Count>0;
        var eligible=targets.Where(t=>t.Enabled || DailyExecutionCatalog.AdventureBlocker(t)==null).ToList();
        selectVisible.Content=eligible.Count>0 && eligible.All(t=>t.Enabled) ? "取消全选" : "全选";
        selectVisible.ToolTip=$"仅影响当前筛选结果中的 {eligible.Count} 项可勾选任务"+
            (eligible.Count<targets.Count ? "，跳过待设置的冒险" : "");
    }
    private void RefreshTasks(bool revealSelected = false)
    {
        if (planRows is null || page != "daily") return;
        double offset = planScroll?.VerticalOffset ?? 0;
        planRows.Children.Clear(); rowSummaries.Clear();
        refreshPageActions = null;
        var now = RoutineNow;
        var active = VisibleRoutineCatalog.InSeason(Plan, now).Tasks;
        var archived = Plan.Tasks.Except(active).ToList();
        if (planCapacity != null)
        {
            planCapacity.Content = $"已用 {Plan.Tasks.Count}/500 · 非当期 {archived.Count} 项" +
                (archived.Count == 0 ? "" : "  查看 ↓");
            planCapacity.IsEnabled = archived.Count > 0;
            planCapacity.ToolTip = $"剩余 {500-Plan.Tasks.Count} 个位置。非当期任务仍占用容量，移出后可撤销上次删除。";
            ToolTipService.SetShowOnDisabled(planCapacity, true);
        }
        if (archivedTasks != null)
        {
            archivedTasks.Visibility = archived.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            archivedTasks.Header = $"非当期任务 {archived.Count} 项 · 占用方案容量，不参与全选和执行";
            var history = new StackPanel();
            foreach (var task in archived)
            {
                var body = new StackPanel();
                var expanded = task.Kind == "dungeon" && selectedTask == task;
                body.Children.Add(Text($"原顺序 {Plan.Tasks.IndexOf(task)+1} · {TaskLabel(task)} · " +
                    (task.Enabled ? "原已勾选" : "原未勾选"), 13, true));
                var title = AppDialog.Label(Summary(task));
                rowSummaries[task.InstanceId] = title;
                body.Children.Add(title);
                body.Children.Add(AppDialog.Label(VisibleRoutineCatalog.InactiveReason(task, now) ?? ""));
                if (QuickDailyPlan.ExtraCosts(task) is { } saved)
                    body.Children.Add(AppDialog.Label("原设置 · " + saved));
                var actions = new WrapPanel { Margin = new(0, 8, 0, 4) };
                if (task.Kind == "dungeon") actions.Children.Add(Button(expanded ? "收起设置" : "查看或更换关卡", () =>
                {
                    if (!EditsValid()) return;
                    selectedTask = expanded ? null : task;
                    RefreshTasks();
                }));
                actions.Children.Add(Button("移出方案", () =>
                {
                    if (!Plan.Tasks.Contains(task) || VisibleRoutineCatalog.IsInSeason(task, RoutineNow))
                    { RenderPage(); return; }
                    RemovePlanTasks([task.InstanceId]);
                }));
                body.Children.Add(actions);
                if (expanded)
                {
                    archivedTasks.IsExpanded = true;
                    BuildPlanDungeonEditor(body, task);
                }
                history.Children.Add(Card(body, new(16, 12, 16, 12)));
            }
            archivedTasks.Content = history;
        }
        var visible = VisibleTasks().ToList();
        UpdateSelectVisible(visible);
        Border? selectedCard = null;
        if (visible.Count == 0)
        {
            bool newPlan = active.Count == 0;
            var hint = Text(newPlan && Plan.Tasks.Count > 0 ? "当前方案只有非当期任务。点击右上方容量按钮可查看或移出原配置。" : newPlan ? "可导入日常方案或全部活动，也可以逐项添加任务。" :
                "换个关键词或分类，或关闭「只看已勾选」。", 12, false, "MutedBrush");
            var empty = Placeholder(newPlan ? "从一份日常开始，也可以只刷材料。" : "没有符合筛选条件的任务",
                hint, "M5 3H9 M15 3H19V22H5V3 M9 1H15V5H9Z M8 11L10 13 14 9 M8 17H16");
            var action = newPlan ? Button("创建日常方案", () => ImportTemplate(false), true)
                : Button("清除筛选", () => { if (!EditsValid()) return; planFacet = "全部"; dailyQuery = ""; onlyEnabled = false; RenderPage(); });
            action.HorizontalAlignment = HorizontalAlignment.Center;
            action.Margin = new(0);
            empty.Children.Add(action);
            planRows.Children.Add(Card(empty, new(20, 46, 20, 46)));
        }
        foreach (var task in visible)
        {
            bool expanded = selectedTask?.InstanceId == task.InstanceId;
            var body = new StackPanel();
            var header = Columns(GridLength.Auto, new GridLength(30), new GridLength(1, GridUnitType.Star), GridLength.Auto);
            var index = NeutralPill(MonoText((active.IndexOf(task) + 1).ToString("00"), 12, true, expanded ? "AccentBrush" : "MutedBrush"));
            index.Margin = new(0, 0, 14, 0);
            Add(header, index, 0);
            bool localSurvival = DailyExecutionCatalog.IsLocalSurvival(task);
            var on = new CheckBox { IsChecked = !localSurvival && task.Enabled, IsEnabled = !localSurvival,
                VerticalAlignment = VerticalAlignment.Center, ToolTip = localSurvival ? "请在生存大冒险页使用今日免费答题" : "勾选此任务，右键已勾选的卡片可打开批量菜单" };
            on.Click += (_, _) =>
            {
                if (on.IsChecked == false && inputErrors.Count > 0 &&
                    inputErrors.All(k => k.StartsWith(task.InstanceId + ".", StringComparison.Ordinal)))
                {
                    inputErrors.Clear();
                    ShowToast("该任务已取消勾选，未保存的无效输入已恢复为上次有效值。", "success");
                }
                if (!EditsValid()) { on.IsChecked = task.Enabled; return; }
                if (on.IsChecked==true && DailyExecutionCatalog.AdventureBlocker(task) is { } reason)
                {
                    on.IsChecked=false;
                    selectedTask=task;
                    RefreshTasks(true);
                    ShowToast(reason);
                    return;
                }
                task.Enabled = on.IsChecked == true;
                MarkDirty();
                RefreshTasks();
            };
            Add(header, on, 1);
            var labels = new StackPanel { Margin = new Thickness(0, 2, 10, 2), VerticalAlignment = VerticalAlignment.Center };
            var heading = new WrapPanel();
            var title = Text(TaskLabel(task), 15, true);
            title.VerticalAlignment = VerticalAlignment.Center;
            title.Margin = new(0, 0, 10, 0);
            heading.Children.Add(title);
            heading.Children.Add(Pill(Text(FeatureOrganization.TaskGroup(task), 11, false, "AccentBrush")));
            heading.Children.Add(PageBadge(r => r.Resolve(task)));
            labels.Children.Add(heading);
            var summary = MonoText(Summary(task));
            summary.Margin = new(0, 5, 0, 0);
            labels.Children.Add(summary);
            if (DailyExecutionCatalog.OrderSuggestion(active,task) is { } suggestion)
                labels.Children.Add(Text(suggestion,12,false,"AccentBrush"));
            rowSummaries[task.InstanceId] = summary;
            Add(header, labels, 2);
            var expand = PlannerCommand(expanded ? "收起 ↑" : "设置 ↓", expanded ? "M1 6 L5 2 9 6" : "M1 2 L5 6 9 2", () => { if (!EditsValid()) return; selectedTask = expanded ? null : task; RefreshTasks(!expanded); });
            if (expanded) expand.Style = Resource<Style>("AccentTintButton");
            expand.Margin = new Thickness(0); expand.Padding = new Thickness(12, 6, 12, 6); expand.VerticalAlignment = VerticalAlignment.Center; Add(header, expand, 3);
            body.Children.Add(header);
            if (expanded)
            {
                body.Children.Add(Divider(13, 14));
                if (localSurvival) body.Children.Add(Button("打开生存大冒险", () => { routineGroup = "生存大冒险"; Go("routine"); }, true));
                else if (task.Kind == "dungeon") BuildPlanDungeonEditor(body, task);
                else if (task.Kind == "daily") BuildRecipeFields(body, task, OptionsChanged);
                else BuildDailyOptions(body,task,OptionsChanged);
                void OptionsChanged()
                {
                    if (task.Enabled && DailyExecutionCatalog.AdventureBlocker(task)!=null &&
                        (!task.Daily.AllowItems || task.Daily.ItemLimit==0))
                    {
                        task.Enabled=false;
                        on.IsChecked=false;
                        ShowToast("已取消勾选此项冒险，设置完成后可重新勾选。");
                    }
                    MarkDirty();
                    UpdateSummary(task);
                    if(DailyExecutionCatalog.IsAdventure(task)) UpdateSelectVisible(VisibleTasks().ToList());
                }
                body.Children.Add(Divider());
                var bar = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
                var tools = new WrapPanel();
                var up = PlannerCommand("↑ 上移", "M5 11 V1 M1 5 L5 1 9 5", () => MoveTask(-1)); up.IsEnabled = active.IndexOf(task) > 0; tools.Children.Add(up);
                var down = PlannerCommand("↓ 下移", "M5 1 V11 M1 7 L5 11 9 7", () => MoveTask(1)); down.IsEnabled = active.IndexOf(task) < active.Count - 1; tools.Children.Add(down);
                tools.Children.Add(Button("复制", () => { if (!EditsValid() || !CanAppendTasks()) return; var copy = task.Copy(); Plan.Tasks.Insert(Plan.Tasks.IndexOf(task) + 1, copy); selectedTask = copy; MarkDirty(); RenderPage(); }));
                Add(bar, tools, 0);
                var remove = Button("移出方案", () => RemovePlanTasks([task.InstanceId]));
                remove.Style = Resource<Style>("DangerTintButton");
                remove.Margin = new(0);
                Add(bar, remove, 1);
                body.Children.Add(bar);
            }
            var card = Card(body, new(16, 12, 16, 12), interactive: true); card.Margin = new(0, 0, 4, 10);
            if (expanded) { card.SetResourceReference(Border.BorderBrushProperty, "TintBorderBrush"); selectedCard = card; }
            // Reuse the toolbar menu and its filtered selection. Keep editor context menus intact.
            card.MouseUp+=(_,e)=>
            {
                if (e.ChangedButton!=System.Windows.Input.MouseButton.Right || !task.Enabled ||
                    localSurvival || on.IsChecked!=true || card.Parent!=planRows) return;
                var source=e.OriginalSource as DependencyObject;
                if (IsInteractiveTarget(source) && source!=on &&
                    (source is not System.Windows.Media.Visual child || !on.IsAncestorOf(child))) return;
                e.Handled=true;
                ShowBatchMenu(card,true);
            };
            planRows.Children.Add(card);
        }
        if (revealSelected && selectedCard is not null && planScroll is not null)
        {
            UpdateLayout(); planScroll.ScrollToVerticalOffset(selectedCard.TranslatePoint(new Point(0, 0), planRows).Y);
        }
        else planScroll?.ScrollToVerticalOffset(offset);
        RefreshFooter();
    }
    private bool CanCreatePlan()
    {
        if (state.ActiveProfile.Plans.Count<100) return true;
        Notice("当前档案已有 100 个方案，已达上限。请先删除不需要的方案，再新建、复制或导入。");
        return false;
    }
    private string? TaskCapacityReason(int added) => Plan.Tasks.Count+added<=500 ? null :
        $"每个方案最多 500 项（含非当期任务）。还可加入 {Math.Max(0,500-Plan.Tasks.Count)} 项，本次需要 {added} 项。请先整理任务或换一个方案。";
    private bool CanAppendTasks(int added=1)
    {
        if (TaskCapacityReason(added) is not { } reason) return true;
        Notice(reason);
        return false;
    }
    private void ImportTemplate(bool allActivities)
    {
        if (!EditsValid()) return;
        var profile = state.ActiveProfile;
        if (!CanCreatePlan()) return;
        if (!TrySave()) return;
        var plan = VisibleRoutineCatalog.Template(catalog, allActivities, RoutineNow);
        string title = allActivities ? "全部活动" : "日常方案";
        plan.Name = title;
        for (int suffix = 2; profile.Plans.Any(p => p.Name == plan.Name); suffix++)
            plan.Name = $"{title} {suffix}";
        var previous = profile.ActivePlanId;
        profile.Plans.Add(plan);
        profile.ActivePlanId = plan.PlanId;
        if (!TrySave())
        {
            profile.ActivePlanId = previous;
            profile.Plans.Remove(plan);
            return;
        }
        selectedTask = null; dailyQuery = ""; onlyEnabled = false; planFacet = "全部";
        page = "daily"; RenderPage();
        LogLocal($"已导入「{plan.Name}」，共 {plan.Tasks.Count} 项，请按需勾选。");
    }
    private void AddToCurrentPlan(TaskInstance task)
    {
        if (!EditsValid() || !CanAppendTasks()) return;
        if (VisibleRoutineCatalog.InactiveReason(task, RoutineNow) is { } reason) { Notice(reason); return; }
        if (DailyExecutionCatalog.AdventureBlocker(task) is { } problem) { Notice(problem); return; }
        validator.RequireValid(new RoutinePlan { Tasks = [task] });
        task.Enabled = true; Plan.Tasks.Add(task); selectedTask = task;
        planFacet = "全部"; dailyQuery = ""; onlyEnabled = false;
        MarkDirty(); LogLocal("已加入执行方案：" + TaskLabel(task)); page = "daily"; RenderPage();
        ShowToast("已加入当前方案", "success");
        Dispatcher.BeginInvoke(new Action(() => RefreshTasks(true)));
    }

    private FrameworkElement Field(string label, UIElement input)
    {
        var field = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        field.Children.Add(Text(label, 11, false, "MutedBrush"));
        if (input is FrameworkElement element) element.Margin = new Thickness(0, 7, 0, 8);
        field.Children.Add(input); return field;
    }
    private static Grid FormGrid(IEnumerable<FrameworkElement> fields, int columns = 2)
    {
        var grid = new Grid();
        for (int col = 0; col < columns; col++) grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        int i = 0;
        foreach (var field in fields)
        {
            if (i % columns == 0) grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            PlaceField(field, i++, columns);
            grid.Children.Add(field);
        }
        return grid;
    }

    private static void PlaceField(FrameworkElement field, int index, int columns)
    {
        Grid.SetRow(field, index / columns);
        Grid.SetColumn(field, index % columns);
        field.Margin = new(0, 0, index % columns == columns - 1 ? 0 : 12, field.Margin.Bottom);
    }
    private FrameworkElement RohanPicker(ComboBox target,ComboBox tier)
    {
        var strip=new WrapPanel {Margin=new Thickness(0,5,0,6)};
        strip.Children.Add(Text("按实际关卡选  ",12,true));
        var routes=DailyExecutionCatalog.RohanChoices(catalog.Task("RCP-020")).ToList();
        foreach(var group in routes.GroupBy(r=>r.Mode).OrderBy(g=>g.Key))
        {
            var menu=new ContextMenu();
            var button=Button(new[]{"一阶","二阶","三阶"}[group.Key]+$" · {group.Count()} ▾",()=>menu.IsOpen=true);
            button.Padding=new(8,3,8,3);
            button.ContextMenu=menu;
            menu.PlacementTarget=button;
            menu.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;
            foreach(var row in group)
            {
                var item=new MenuItem {Header=row.Map.Name,InputGestureText=$"Lv.{RohanLevels.For(row.Map.MapId)}",ToolTip=$"关卡编号 {row.Map.MapId} · 本地配置等级\n可携带法宝 {RohanLevels.Equipment(row.Map.MapId)}"};
                item.Click+=(_,_)=>{
                    target.SelectedValue=row.Target;
                    if(target.SelectedValue is int current && current==row.Target)tier.SelectedValue=row.Mode;
                };
                menu.Items.Add(item);
            }
            strip.Children.Add(button);
        }
        var data=shownResourceContext is {} context && context==AccountState.ResourceContext && context.Save==resourceReadback?.Save ?
            resourceReadback : null;
        strip.Children.Add(Text(DailyExecutionCatalog.RohanQuota(data),12,false,"MutedBrush"));
        foreach(FrameworkElement child in strip.Children)child.VerticalAlignment=VerticalAlignment.Center;
        return strip;
    }
    private void BuildRecipeFields(StackPanel panel, TaskInstance task, Action changed)
    {
        var definition = catalog.Task(task.DefinitionId);
        if (task.DefinitionId=="RCP-007")
        {
            panel.Children.Add(AppDialog.Label("本项只使用今日免费机会。自选答案请在生存大冒险的离线推衍中试算。"));
            if (DailyExecutionCatalog.Blocker(task)!=null)
                panel.Children.Add(Button("改用今日免费设置",()=>{
                    if(!EditsValid())return;
                    task.Daily=DailyExecutionCatalog.Defaults(task.Kind,task.DefinitionId);
                    task.Settings=DailyExecutionCatalog.DefaultSettings(task.Kind,task.DefinitionId);
                    changed(); RefreshTasks();
                }));
            return;
        }
        var fields = new List<FrameworkElement>();
        var route=Text(DailyExecutionCatalog.RouteHint(task)??"",11,false,"AccentBrush");
        ComboBox? tier=null,rohanTarget=null;
        bool adjustingTier=false;
        FrameworkElement? repeat=null;
        void Edited()
        {
            changed();route.Text=DailyExecutionCatalog.RouteHint(task)??"";
            if (repeat!=null) repeat.IsEnabled=!DailyExecutionCatalog.FixedRounds(task);
        }
        foreach (var field in definition.Fields.Where(f => f.Key != "enabled"))
        {
            UIElement input;
            if (field.Type == "choice")
            {
                var choice = new ComboBox { ItemsSource = DailyExecutionCatalog.DisplayChoices(task,field), SelectedValuePath = "Index", SelectedValue = task.Values[field.Key], MaxDropDownHeight = 330, ItemContainerStyle = Resource<Style>("ChoiceItemStyle") };
                if (task.DefinitionId=="RCP-020" && field.Key=="mode") tier=choice;
                if (task.DefinitionId=="RCP-020" && field.Key=="target") rohanTarget=choice;
                choice.SelectionChanged += (_, _) =>
                {
                    if (adjustingTier) return;
                    if (choice.SelectedItem is not ChoiceOption { IsSelectable:true } option)
                    {
                        adjustingTier=true;
                        choice.SelectedValue=task.Values[field.Key];
                        adjustingTier=false;
                        return;
                    }
                    if (!EditsValid()) { choice.SelectedValue = task.Values[field.Key]; return; }
                    task.Values[field.Key] = option.Index;
                    if (tier!=null && field.Key=="target")
                    {
                        adjustingTier=true;
                        tier.ItemsSource=DailyExecutionCatalog.DisplayChoices(task,definition.Fields.Single(f=>f.Key=="mode"));
                        tier.SelectedValue=task.Values["mode"];
                        adjustingTier=false;
                    }
                    Edited();
                };
                input = choice;
            }
            else input = NumberEditor(task.Values[field.Key], task.InstanceId + "." + field.Key, value => { task.Values[field.Key] = value; Edited(); }, trackDirty: false, maximum: field.Key=="count" ? 10000 : int.MaxValue, owner: task);
            if(field.Key=="count" && input is FrameworkElement editor)
            {
                repeat=editor;editor.IsEnabled=!DailyExecutionCatalog.FixedRounds(task);
            }
            fields.Add(Field(field.Label, input));
        }
        if (fields.Count > 0) panel.Children.Add(FormGrid(fields));
        if(rohanTarget!=null && tier!=null)panel.Children.Add(RohanPicker(rohanTarget,tier));
        if(route.Text.Length>0){route.Margin=new Thickness(0,12,0,0);panel.Children.Add(route);}
        BuildDailyOptions(panel,task,changed);
    }
    private void BuildPlanDungeonEditor(StackPanel panel, TaskInstance task)
    {
        var selection = task.Dungeon!; var settings = task.Settings;
        var family = catalog.Families.Single(f => f.Id == selection.FamilyId);
        var region = family.Regions.Single(r => r.Id == selection.RegionId);
        var stage = region.Stages.Single(s => s.Id == selection.StageId);
        void Edited() { MarkDirty(); UpdateSummary(task); }
        FrameworkElement Choice<T>(string label, IEnumerable<T> items, T current, Action<T> change) where T : class
        {
            var combo = new ComboBox { ItemsSource = items, SelectedItem = current, MaxDropDownHeight = 330 };
            combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is not T next || ReferenceEquals(next, current)) return; if (!EditsValid()) { combo.SelectedItem = current; return; } var archived = !VisibleRoutineCatalog.IsInSeason(task, RoutineNow);
                change(next);
                if (archived && VisibleRoutineCatalog.IsInSeason(task, RoutineNow))
                {
                    task.Enabled = false;
                    MarkDirty(); RenderPage();
                    ShowToast("关卡已更换，请核对设置后重新勾选", "success");
                    return;
                }
                Edited(); RefreshTasks(); };
            return Field(label, combo);
        }
        panel.Children.Add(FormGrid([
            Choice("功能", catalog.Families, family, next => SwitchRegion(task,next)),
            Choice("大图 / 分组", PickerRegions(family,region), region, next => SwitchRegion(task,family,next)),
            Choice("小图 / 关卡", PickerStages(region, stage), stage, next => { selection.StageId = next.Id; ResetActivitySelection(task); })
        ], 3));
        var variants=ActivityExecutionCatalog.Choices(stage.Id);
        if(variants.Count>1) panel.Children.Add(Choice(stage.Id==371119356?"任务选择":"难度",variants,variants.Single(v=>v.Id==selection.VariantId),next=>selection.VariantId=next.Id));
        AddDungeonDrops(panel, task);
        if(stage.Id==371149108)
        {
            var basket=new CheckBox { Content="尝试使用 1 个蟠桃篮领取额外奖励",IsChecked=settings.AllowActivityItems,Margin=new Thickness(0,8,0,15) };
            basket.Click+=(_,_)=>{ settings.AllowActivityItems=basket.IsChecked==true;Edited(); };panel.Children.Add(basket);
        }
        var modeIds = new[] { "fixed", "available", "manual" };
        var mode = new ComboBox { ItemsSource = new[] { "固定次数", "按可用次数 / 资源", "持续刷取，手动停止" }, SelectedIndex = Array.IndexOf(modeIds, settings.RepeatMode) };
        mode.SelectionChanged += (_, _) => { if (mode.SelectedIndex < 0) return; if (!CanChangeRepeat(task, mode.SelectedIndex)) { mode.SelectedIndex = Array.IndexOf(modeIds, settings.RepeatMode); return; } settings.RepeatMode = modeIds[mode.SelectedIndex]; Edited(); RefreshTasks(); };
        var repeat = NumberEditor(settings.RepeatCount, task.InstanceId + ".repeat", value => { settings.RepeatCount = value; Edited(); }, trackDirty: false, maximum: 10000, owner: task);
        repeat.IsEnabled = settings.RepeatMode == "fixed";
        panel.Children.Add(FormGrid([Field("重复方式", mode), Field("计划次数（固定次数时生效）", repeat)]));
        var switches = new WrapPanel { Margin = new Thickness(0, 2, 0, 15) };
        if (DungeonExecutionCatalog.IsSpiral(DungeonExecutionCatalog.Find(task)))
        {
            var clear = Text("通关领奖", 12, false, "MutedBrush");
            clear.Margin = new Thickness(0, 0, 25, 0);
            switches.Children.Add(clear);
        }
        else
        {
            var noClear = new CheckBox { IsEnabled=stage.Id!=372070188, Content = "不通关", IsChecked = settings.DoNotClear, Margin = new Thickness(0, 0, 25, 0) };
            noClear.Click += (_, _) => { settings.DoNotClear = noClear.IsChecked == true; Edited(); }; switches.Children.Add(noClear);
        }
        var points = new CheckBox { IsEnabled=DungeonPointCosts.Supports(DungeonExecutionCatalog.Find(task)!) || settings.AllowPointCurrency, Content = "允许点券刷图", IsChecked = settings.AllowPointCurrency };
        points.Click += (_, _) => { if (!EditsValid()) { points.IsChecked = settings.AllowPointCurrency; return; } settings.AllowPointCurrency = points.IsChecked == true; Edited(); RefreshTasks(); }; switches.Children.Add(points); panel.Children.Add(switches);
        var price = Text(DungeonPointCosts.Hint(DungeonExecutionCatalog.Find(task)), 12, false, "MutedBrush");
        price.Margin = new(0, 0, 0, 12);
        panel.Children.Add(price);
        panel.Children.Add(FormGrid([
            Field("结算间隔 ms", SettlementEditor(task, DungeonExecutionCatalog.Find(task), Edited, trackDirty: false)),
            Field("轮间等待 ms", NumberEditor(settings.BetweenRoundsMs, task.InstanceId + ".between", value => { settings.BetweenRoundsMs = value; Edited(); }, 0, false, 60000, task))
        ]));
        var resources = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        var budget = Field("本任务点券支出上限", NumberEditor(settings.PointBudget, task.InstanceId + ".points", value => { settings.PointBudget = value; Edited(); }, 0, false));
        if (DungeonExecutionCatalog.IsSpiral(DungeonExecutionCatalog.Find(task)))
            resources.Children.Add(budget);
        else
            resources.Children.Add(FormGrid([
                Field("保留体力", NumberEditor(settings.ReserveStamina, task.InstanceId + ".reserve", value => { settings.ReserveStamina = value; Edited(); }, 0, false)),
                budget
            ]));
        var insufficient = new ComboBox { ItemsSource = new[] { "跳过当前任务", "停止整份方案" }, SelectedIndex = settings.OnInsufficient == "skip" ? 0 : 1 };
        insufficient.SelectionChanged += (_, _) => { settings.OnInsufficient = insufficient.SelectedIndex == 0 ? "skip" : "stop"; Edited(); };
        resources.Children.Add(Field("资源不足时", insufficient));
        resources.Children.Add(Text("优先使用免费次数。开启点券后，预算按任务累计。", 11, false, "MutedBrush"));
        var expander = new Expander { Header = "资源预算与不足处理", Content = resources, IsExpanded = settings.AllowPointCurrency };
        expander.SetResourceReference(Control.ForegroundProperty, "TextBrush"); panel.Children.Add(expander);
        var note = Text(ConstraintText(stage) + (stage.OriginalPath.Contains("单刷材料") ? " 此关卡只刷材料。" : ""), 11, false, "MutedBrush"); note.Margin = new Thickness(0, 13, 0, 0); panel.Children.Add(note);
    }
}
