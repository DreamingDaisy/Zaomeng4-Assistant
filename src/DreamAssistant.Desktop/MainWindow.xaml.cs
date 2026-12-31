using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DreamAssistant.Core;
using Microsoft.Win32;

namespace DreamAssistant.Desktop;

public partial class MainWindow : Window
{
    private readonly Catalog catalog = Catalog.Load();
    private readonly PlanValidator validator;
    private readonly WorkspaceStore store;
    private readonly WorkspaceState state;
    private readonly IDisposable workspaceLease;
    private readonly HashSet<string> inputErrors = [];
    private readonly Dictionary<Guid, TextBlock> rowSummaries = [];
    private bool binding;
    private bool dirty;
    private string page = "daily";
    private string dailyQuery = "";
    private string catalogQuery = "";
    private string catalogGroup = "全部分类";
    private bool onlyEnabled;
    private ListBox? featureList;
    private StackPanel? detailHost;
    private ComboBox? planPicker;
    private TaskInstance? selectedTask;
    private ButtonDefinition? selectedFeature;
    private readonly string? captureDirectory;
    // Use the audited rotation only for offline screenshots, never for a live profile.
    private RoutineMoment? testMoment;
    private RoutineMoment RoutineNow => captureDirectory is null
        ? new(DateTimeOffset.UtcNow, resourceReadback is { } readback && shownResourceContext == AccountState.ResourceContext
            && shownResourceContext?.Save == readback.Save ? readback.Calendar : null)
        : testMoment ?? new RoutineMoment(new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.FromHours(8)));
    private IReadOnlyList<CurrentEventSpec> CurrentEvents => CurrentEventsCatalog.ItemsAt(RoutineNow);
    private bool ActiveEventDungeon(uint id) => CurrentEventsCatalog.IsActiveDungeonAt(id,RoutineNow);

    private string? rotationStamp;
    private bool deferredRotation;
    private event Action? RotationChanged;

    private void WatchRotation()
    {
        rotationStamp = VisibleRoutineCatalog.Stamp(RoutineNow);
        if (captureDirectory != null) return;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval=TimeSpan.FromSeconds(10) };
        timer.Tick += (_,_) => RefreshRotation();
        Activated += (_,_) => RefreshRotation();
        Closed += (_,_) => timer.Stop();
        timer.Start();
    }

    private bool RefreshRotation()
    {
        if (accountUiClosed) return false;
        var current = CurrentEvents;
        string stamp = VisibleRoutineCatalog.Stamp(RoutineNow);
        bool changed = rotationStamp != stamp;
        if (changed)
        {
            rotationStamp = stamp;
            UiProps.SetBadgeText(EventsNav, current.Count.ToString());
            InvalidateLiveStatus();
            eventsSyncedAt = default;
            RotationChanged?.Invoke();
            if (CommandLayer.IsVisible)
            {
                jumpCommands=BuildJumpCommands().ToArray();
                FilterCommands();
            }
            deferredRotation = page is "daily" or "routine" or "farming" or "catalog";
            if (page=="events") refreshPageActions?.Invoke();
            SchedulePageSync();
        }
        if(page=="events")
        {
            var clock=RoutineNow.Beijing.ToString("yyyyMMddHHmm");
            bool recheckWeekend = !changed && !loadingEvents && WeekendRefreshDue;
            if(eventClockStamp!=clock || recheckWeekend)
            {
                eventClockStamp=clock;
                if(!changed)refreshPageActions?.Invoke();
                // Timer-only reads never re-enter the scene or submit a claim.
                if(recheckWeekend && !pageSyncQueued && CanSyncResources) _ = ReadPageStatusAsync();
            }
        }
        if (deferredRotation && inputErrors.Count==0 && !materialTrialActive && !readingResources &&
            IsEnabled && System.Windows.Input.Keyboard.FocusedElement is not TextBox)
        {
            deferredRotation=false;
            if (page is "daily" or "routine" or "farming" or "catalog") RenderPage();
        }
        return changed;
    }
    private int SelectedPlanCount => VisibleRoutineCatalog.InSeason(Plan, RoutineNow).Tasks
        .Count(t => t.Enabled && !DailyExecutionCatalog.IsLocalSurvival(t));
    private RoutinePlan Plan => state.ActivePlan;

    private readonly bool readOnlyUseBuild;

    public MainWindow(string[] args)
    {
        validator = new(catalog);
        string? Argument(string key)
        {
            int index = Array.IndexOf(args, key);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }
        string? dataDirectory = Argument("--data-dir");
        captureDirectory = Argument("--capture-dir");
        readOnlyUseBuild = captureDirectory is null && File.Exists(Path.Combine(AppContext.BaseDirectory, "read-only-build"));
        if (captureDirectory is not null && (dataDirectory is null || File.Exists(Path.Combine(dataDirectory, "workspace.json"))))
            throw new InvalidDataException("布局检查需要独立的空白 --data-dir，不能使用已有工作区。");
        store = new(dataDirectory ?? Path.Combine(AppContext.BaseDirectory, "UserData"), catalog);
        workspaceLease = store.AcquireLease();
        bool existingWorkspace = File.Exists(store.FilePath) || File.Exists(store.BackupPath);
        firstRunOnboardingPending = !readOnlyUseBuild && captureDirectory is null && !existingWorkspace && !HasCompletedOnboarding();
        state = store.Load();
        InitializeComponent();
        InitializeWindowSize();
        // A nonzero glass inset lets DWM own the window region and shadow on Windows 11.
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            System.Windows.Shell.WindowChrome.GetWindowChrome(this).GlassFrameThickness = new Thickness(1);
        SourceInitialized += (_, _) => ApplyWindowChrome(state.Theme);
        PreviewKeyDown += HandleWindowKeys;
        PreviewMouseDown += ClearBackgroundFocus;
        if (readOnlyUseBuild)
        {
            Title = "造梦行囊 · 物资只读版";
            BuildLabel.Text = "物资只读版";
        }
        UiProps.SetBadgeText(EventsNav, CurrentEvents.Count.ToString());
        InitializeAccountBridge();
        ApplyTheme(state.Theme);
        BindProfiles();
        RenderPage();
        BuildMonitor();
        WatchRotation();
        LogLocal("方案已载入。请在「账号存档」登录游戏。");
        if (store.RecoveryNotice is not null) FooterStatus.Text = store.RecoveryNotice;
        CommandBindings.Add(new(ApplicationCommands.Save, (_, _) => TrySave()));
        InputBindings.Add(new KeyBinding(ApplicationCommands.Save, new KeyGesture(Key.S, ModifierKeys.Control)));
        Closing += OnClosing;
        Closed += (_, _) => {onlineIcons?.Dispose();workspaceLease.Dispose();};
        if (captureDirectory is not null) Loaded += (_, _) => CapturePages(args.Contains("--compact-dark-checks") || args.Contains("--compact-dark"));
        else if(!readOnlyUseBuild) ContentRendered+=ShowUnreadNotice;
        if(!readOnlyUseBuild)InitializeUpdates();
    }

    private T Resource<T>(string key) => (T)FindResource(key);
    private TextBlock Text(string value, double size = 13, bool bold = false, string? brush = null)
    {
        var text = new TextBlock { Text = value, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap };
        if (brush is not null) text.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return text;
    }
    private Button Button(string title, Action action, bool primary = false)
    {
        var button = new Button { Content = title, Margin = new Thickness(0, 0, 7, 0) };
        if (primary) button.SetResourceReference(StyleProperty, "EmphasisButton");
        button.Click += (_, _) => action();
        return button;
    }
    private Button TabButton(string label, Action select, bool active)
    {
        var tab = Button(label, select);
        tab.Style = Resource<Style>("UnderlineTabButton");
        tab.Margin = new(1, 0, 1, 0);
        UiProps.SetIsActive(tab, active);
        return tab;
    }
    private Border SegmentedTrack(WrapPanel tabs) => new() { Style = Resource<Style>("SegmentedTrack"), Child = tabs };

    private Border Card(UIElement child, Thickness? padding = null, bool interactive = false)
    {
        var border = new Border { Child = child, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = padding ?? new Thickness(18) };
        border.SetResourceReference(Border.BackgroundProperty, "CardSurfaceBrush");
        if (interactive) border.Style = Resource<Style>("InteractiveCard");
        else border.SetResourceReference(Border.BorderBrushProperty, "TopHighlightBrush");
        return border;
    }
    private Border HeroCard(UIElement child, Thickness? padding = null)
    {
        var border = Card(child, padding);
        border.SetResourceReference(Border.BackgroundProperty, "HeroSurfaceBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "TintBorderBrush");
        return border;
    }
    private static Grid Columns(params GridLength[] widths)
    {
        var grid = new Grid();
        foreach (var width in widths) grid.ColumnDefinitions.Add(new() { Width = width });
        return grid;
    }
    private static void Add(Grid grid, UIElement element, int column, int row = 0)
    { Grid.SetColumn(element, column); Grid.SetRow(element, row); grid.Children.Add(element); }
    private static ScrollViewer Scroll(UIElement content) => new() { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private void MarkDirty()
    {
        dirty = true;
        FooterStatus.Text = inputErrors.Count > 0 ? "请修正输入后保存 · 原有文件未改变" : "有未保存的修改 · Ctrl+S 保存";
        RefreshFooter();
    }
    private void RefreshFooter()
    {
        FooterSummary.Text = $"{state.ActiveProfile.Name}  /  {Plan.Name}  ·  已选 {SelectedPlanCount} 项";
        SaveButton.Content = dirty ? "保存配置 ●" : "保存配置";
        RefreshMonitor();
    }
    private bool EditsValid()
    {
        if (inputErrors.Count == 0) return true;
        Notice("请修正标红的输入后再继续。");
        return false;
    }
    private bool TrySave()
    {
        if (!EditsValid()) return false;
        try
        {
            store.Save(state);
            dirty = false;
            RefreshFooter();
            FooterStatus.Text = $"已保存 {DateTime.Now:HH:mm} · {ConnectionStatusText()}";
            LogLocal("已保存方案：" + Plan.Name);
            ShowToast("配置已保存", "success");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { Notice("未能保存：" + ex.Message); return false; }
    }
    private void Notice(string message) => AppDialog.ShowMessage(this, "造梦行囊", message);
    private void BindProfiles()
    {
        binding = true;
        ProfilePicker.ItemsSource = null;
        ProfilePicker.ItemsSource = state.Profiles;
        ProfilePicker.SelectedItem = state.ActiveProfile;
        binding = false;
    }
    private void ProfileChanged(object sender, SelectionChangedEventArgs e)
    {
        if (binding || ProfilePicker.SelectedItem is not LocalProfile profile || profile.ProfileId == state.ActiveProfileId) return;
        if (!TrySave()) { BindProfiles(); return; }
        state.ActiveProfileId = profile.ProfileId;
        selectedTask = null;
        dailyQuery = "";
        onlyEnabled = false;
        MarkDirty(); TrySave(); RenderPage();
    }
    private void NewProfile(object sender, RoutedEventArgs e)
    {
        if (!EditsValid() || state.Profiles.Count >= 100) return;
        string? name = AskName("新建本地档案", "档案名称", "新档案");
        if (name is null || !TrySave()) return;
        var profile = WorkspaceState.Create(catalog).ActiveProfile;
        profile.Name = name;
        state.Profiles.Add(profile); state.ActiveProfileId = profile.ProfileId;
        selectedTask = null; onlyEnabled = false; dailyQuery = "";
        BindProfiles(); MarkDirty(); TrySave(); RenderPage();
    }
    private void Navigate(object sender, RoutedEventArgs e)
    {
        if (!EditsValid()) return;
        page = (string)((Button)sender).Tag;
        RenderPage();
    }
    private void RenderPage()
    {
        if (page!="farming" || state.ActiveProfileId!=catalogDungeonProfile) catalogDungeon=null;
        PageHost.Children.Clear();
        switchEventSection=null;
        if(page!="events")showEventGuide=false;
        if (routineJump is { } jump && (page!="routine" || routineGroup!=jump.Group)) routineJump=null;
        if(page!="history"){historyContext=null;historySaves=null;}
        planRows = null; routineItems = null; refreshPageActions=null; pageHeading=null;
        inventoryRefreshButton = null;
        foreach (var nav in JumpPages)
            UiProps.SetIsActive(nav, (string)nav.Tag == page);
        switch (page)
        {
            case "daily": RenderDaily(); break;
            case "routine": RenderRoutineHub(); break;
            case "events": RenderCurrentEvents(); break;
            case "inventory": RenderInventory(); break;
            case "companions": RenderCompanions(); break;
            case "catalog": RenderCatalog(); break;
            case "farming": RenderFarming(); break;
            case "account": RenderAccount(); break;
            case "history": RenderHistory(); break;
            case "settings": RenderSettings(); break;
        }
        if (captureDirectory is null && PageHost.Children.Count == 1 && SystemParameters.ClientAreaAnimation)
        {
            var root = PageHost.Children[0];
            var offset = new TranslateTransform();
            root.RenderTransform = offset;
            var duration = TimeSpan.FromMilliseconds(135);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            root.BeginAnimation(OpacityProperty, new DoubleAnimation(0.72, 1, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
            offset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6, 0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        }
        SchedulePageSync();
        RefreshFooter();
    }
    private Grid PageLayout(string title, string description, UIElement? right = null)
    {
        var root = new Grid();
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        var header = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
        pageHeading=header;
        header.Margin=HeadingMargin;
        var titles = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        var main = Text(title, 24, true); main.Margin = new Thickness(0, 0, 0, 5); titles.Children.Add(main);
        titles.Children.Add(HelpText(description));
        Add(header, titles, 0);
        if (right is not null) { if (right is FrameworkElement element) element.VerticalAlignment = VerticalAlignment.Center; Add(header, right, 1); }
        Add(root, header, 0);
        PageHost.Children.Add(root);
        return root;
    }
    private string Summary(TaskInstance task)
    {
        if (DailyExecutionCatalog.IsLocalSurvival(task)) return "本地推衍 · 请在日常任务中打开";
        if (DailyExecutionCatalog.IsAdventure(task)) return DailyExecutionCatalog.AdventureSummary(task);
        if (DailyExecutionCatalog.Definition(task)?.Operation=="pet-arena")
        {
            string team=task.Daily.PetTeam.All(string.IsNullOrEmpty)?"跟随游戏内斗宠阵容":"手动指定阵容";
            return team+" · "+(task.Daily.ChallengeCountMode=="available"?"按当前剩余免费次数":$"计划 {task.Daily.Count} 次");
        }
        if (task.Kind == "dungeon") return DungeonSummary(task);
        if (task.Kind=="quest")return task.Daily.TaskAction switch {
            "accept"=>"仅接取","claim"=>"仅交付已完成任务",_=>"接取、完成并交付任务"
        };
        if (task.Kind == "action")
        {
            var operation=DailyExecutionCatalog.Definition(task)?.Operation;
            if(operation=="secret-shop")return task.Daily.ShopSummary();
            string count=operation=="spiral-five"?"前五个目标各一次":(operation is "arena" or "pet-arena") && task.Daily.ChallengeCountMode=="available"?"按当前剩余免费次数":$"计划 {task.Daily.Count} 次";
            return FeatureOrganization.Locate(catalog.Button(task.DefinitionId)).Group+" · "+count;
        }
        var definition = catalog.Task(task.DefinitionId);
        List<string> parts = [];
        foreach (var field in definition.Fields.Where(f => f.Key != "enabled"))
        {
            if (field.Key=="count" && DailyExecutionCatalog.RoundHint(task) is string rounds)
            { parts.Add(rounds);continue; }
            int value = task.Values[field.Key];
            parts.Add(field.Type == "choice" ? DailyExecutionCatalog.DisplayChoices(task,field).Single(o => o.Index == value).Text : value + " 次");
        }
        if(DailyExecutionCatalog.Definition(task)?.Operation=="secret-shop")return task.Daily.ShopSummary();
        if(DailyExecutionCatalog.Definition(task)?.Operation is "arena" or "pet-arena")parts.Add(task.Daily.ChallengeCountMode=="available"?"按当前剩余免费次数":$"计划 {task.Daily.Count} 次");
        return parts.Count > 0 ? string.Join(" · ", parts) : definition.Group + " · 单项操作";
    }
    private void UpdateSummary(TaskInstance task)
    { if (rowSummaries.TryGetValue(task.InstanceId, out var summary)) summary.Text = Summary(task); }
    private bool HasInputErrors(TaskInstance task) =>
        inputErrors.Any(k => k.StartsWith(task.InstanceId + ".", StringComparison.Ordinal));

    private bool CanChangeRepeat(TaskInstance task, int nextMode)
    {
        if (nextMode < 0) return false;
        var key = task.InstanceId + ".repeat";
        if (nextMode != 0 && inputErrors.Count == 1 && inputErrors.Contains(key))
            inputErrors.Remove(key); // The invalid text never replaced the last valid count.
        return EditsValid();
    }

    private StackPanel NumberEditor(int initial, string key, Action<int> changed, int minimum = 1,
        bool trackDirty = true, int maximum = int.MaxValue, TaskInstance? owner = null)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 7, 0, 17) };
        var input = new TextBox { Text = initial.ToString(CultureInfo.InvariantCulture), MaxLength = 12, Height = 38 };
        input.FontFamily = Resource<FontFamily>("MonoFont");
        var error = Text((owner == null ? "" : $"「{CostLabel(owner)}」") + $"请输入 {minimum:N0} 到 {maximum:N0} 之间的整数。", 10, false, "ErrorBrush"); error.Margin = new Thickness(0, 5, 0, 0); error.Visibility = Visibility.Collapsed;
        input.TextChanged += (_, _) =>
        {
            bool valid = int.TryParse(input.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) && value >= minimum && value <= maximum;
            if (valid) { inputErrors.Remove(key); changed(value); input.SetResourceReference(Control.BorderBrushProperty, "LineBrush"); error.Visibility = Visibility.Collapsed; }
            else { inputErrors.Add(key); input.SetResourceReference(Control.BorderBrushProperty, "ErrorBrush"); error.Visibility = Visibility.Visible; }
            if (trackDirty) MarkDirty();
            else if (!valid) RefreshMaterialIndicators();
        };
        panel.Children.Add(input); panel.Children.Add(error); return panel;
    }
    private void MoveTask(int direction)
    {
        if (!EditsValid() || selectedTask is null) return;
        var active = VisibleRoutineCatalog.InSeason(Plan, RoutineNow).Tasks;
        int at = active.IndexOf(selectedTask);
        if (at < 0 || at + direction < 0 || at + direction >= active.Count) return;
        int old = Plan.Tasks.IndexOf(selectedTask), next = Plan.Tasks.IndexOf(active[at + direction]);
        (Plan.Tasks[old], Plan.Tasks[next]) = (Plan.Tasks[next], Plan.Tasks[old]);
        MarkDirty(); RefreshTasks();

    }
    private void CreatePlan(bool copy)
    {
        if (!EditsValid() || !CanCreatePlan()) return;
        string? name = AskName(copy ? "复制执行方案" : "新建执行方案", "方案名称", copy ? (Plan.Name.Length < 72 ? Plan.Name + " · 副本" : "日常副本") : "新的方案");
        if (name is null || !TrySave()) return;
        var plan = copy ? Plan.Copy(name) : new RoutinePlan(); plan.Name = name;
        SaveNewPlan(plan);
    }
    private void SaveNewPlan(RoutinePlan plan)
    {
        // The current workspace was saved before adding this plan. A failed write
        // (including the size limit) must not leave an unsavable copy selected.
        var profile = state.ActiveProfile;
        var previous = profile.ActivePlanId;
        profile.Plans.Add(plan);
        profile.ActivePlanId = plan.PlanId;
        if (!TrySave())
        {
            profile.Plans.Remove(plan);
            profile.ActivePlanId = previous;
            RefreshFooter();
            return;
        }
        selectedTask = null; dailyQuery = ""; onlyEnabled = false; RenderPage();
    }
    private void RenamePlan()
    {
        if (!EditsValid()) return;
        string? name = AskName("重命名方案", "方案名称", Plan.Name);
        if (name is null) return;
        Plan.Name = name; MarkDirty(); RenderPage();
    }
    private void ImportPlan()
    {
        if (!EditsValid() || !CanCreatePlan()) return;
        var dialog = new OpenFileDialog { Title = "导入执行方案", Filter = "执行方案 (*.json)|*.json", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var imported = store.ImportPlan(dialog.FileName, out var reviewed);
            var inactive = imported.Tasks.Count(t => !VisibleRoutineCatalog.IsInSeason(t, RoutineNow));
            var review = AppDialog.Review(this, "确认导入执行方案",
                $"{imported.Name} · 共 {imported.Tasks.Count} 项，保留顺序、地图与次数。\n" +
                "已清除外部消耗授权、预算、分解、难度变更、共享掉落设置和出战宠物绑定。" +
                (inactive == 0 ? "" : $"\n有 {inactive} 项非当期任务保留配置，不参与执行。") +
                (reviewed.Count == 0 ? "" : $"\n以下 {reviewed.Count} 项已取消勾选，请检查设置并按需重新授权。\n" +
                    string.Join("\n", reviewed.Select(TaskLabel))), "确认导入");
            review.ShowDialog();
            if (review.Choice != DialogChoice.Primary || !TrySave()) return;
            SaveNewPlan(imported);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        { Notice("导入失败。\n" + ex.Message); }
    }
    private void ExportPlan()
    {
        if (!EditsValid()) return;
        var dialog = new SaveFileDialog { Title = "导出执行方案", Filter = "执行方案 (*.json)|*.json", FileName = "执行方案.json", DefaultExt = ".json" };
        if (dialog.ShowDialog(this) != true) return;
        try { store.ExportPlan(Plan, dialog.FileName); FooterStatus.Text = "方案已导出"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { Notice("导出失败。" + ex.Message); }
    }
    private IEnumerable<ButtonDefinition> VisibleFeatures() => catalog.Buttons.Where(b =>
        FeatureOrganization.Locate(b).Area != "retired" && !DailyExecutionCatalog.IsLegacyDice(b.Id) &&
        (b.OriginalControlId==372553779 ? AlchemyOpen : !b.OriginalPath.Contains("活动日常")) &&
        (!b.OriginalPath.Contains("活动副本") || ActiveEventDungeon(b.OriginalControlId)));

    private void RenderCatalog()
    {
        var root = PageLayout("功能资料", "检索功能条目、原版名称与归属分类");
        var content = new Grid(); content.RowDefinitions.Add(new() { Height = GridLength.Auto }); content.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        var tools = Columns(new GridLength(1, GridUnitType.Star), new GridLength(12), new GridLength(200)); tools.Margin = new Thickness(0, 0, 0, 14);
        var search = new TextBox { Text = catalogQuery, Tag = "搜索名称或原版编号…", ToolTip = "支持功能名、控件原名和编号" };
        UiProps.SetIconData(search, UiProps.Search);
        search.TextChanged += (_, _) => { catalogQuery = search.Text; RefreshFeatures(); };
        var groups = new List<string> { "全部分类" }; groups.AddRange(VisibleFeatures().Select(FeatureRoutes.Category).Distinct().Order());
        var group = new ComboBox { ItemsSource = groups, SelectedItem = catalogGroup };
        group.SelectionChanged += (_, _) => { catalogGroup = (string)group.SelectedItem; RefreshFeatures(); };
        Add(tools, search, 0); Add(tools, group, 2); Add(content, tools, 0);
        featureList = new ListBox { ItemContainerStyle = Resource<Style>("SpacedListItem") };
        featureList.SelectionChanged += (_, _) => { if (!binding && featureList.SelectedItem is ListBoxItem selected) { selectedFeature = (ButtonDefinition)selected.Tag; RenderFeatureDetails(); } };
        detailHost = new StackPanel();
        Add(content, Card(WorkbenchSplit(featureList, detailHost), new(0)), 0, 1);
        Add(root, content, 0, 1);
        RefreshFeatures();
    }
    private void RefreshFeatures()
    {
        if (featureList is null || page != "catalog") return;
        binding = true; featureList.Items.Clear();
        var query=catalogQuery.Trim();
        foreach (var feature in VisibleFeatures().Where(b => (catalogGroup == "全部分类" || FeatureRoutes.Category(b) == catalogGroup) && (b.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || b.OriginalName.Contains(query, StringComparison.OrdinalIgnoreCase) || b.Id.Contains(query,StringComparison.OrdinalIgnoreCase))))
        {
            var row = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto); row.Margin = new(12, 10, 12, 10);
            var labels = new StackPanel { Margin = new Thickness(0, 0, 8, 0) }; labels.Children.Add(Text(feature.Name, 14, true));
            var group = Text(FeatureRoutes.Category(feature), 11, false, "MutedBrush"); group.Margin = new Thickness(0, 6, 0, 0); labels.Children.Add(group); Add(row, labels, 0);
            string status = FeatureRoutes.Resolve(feature).Label;
            Add(row, status switch
            {
                "可运行" => Pill(Text(status, 11, true, "SuccessBrush"), "SuccessTintBrush"),
                "资料" => NeutralPill(Text(status, 11, false, "MutedBrush")),
                _ => Pill(Text(status, 11, true, "AccentBrush"))
            }, 1);
            var item = new ListBoxItem { Content = row, Tag = feature }; featureList.Items.Add(item);
            if (selectedFeature?.Id == feature.Id) featureList.SelectedItem = item;
        }
        if (featureList.SelectedItem is null && featureList.Items.Count > 0) featureList.SelectedIndex = 0;
        selectedFeature = (featureList.SelectedItem as ListBoxItem)?.Tag as ButtonDefinition;
        binding = false; RenderFeatureDetails();
    }
    private void RenderFeatureDetails()
    {
        if (detailHost is null) return;
        detailHost.Children.Clear();
        if (selectedFeature is null) { detailHost.Children.Add(Text("没有匹配结果", 16, true)); detailHost.Children.Add(Text("换个关键词或看看其他分类。", 12, false, "MutedBrush")); return; }
        var feature = selectedFeature;
        detailHost.Children.Add(Text(feature.Name, 18, true));
        var category = NeutralPill(Text(FeatureRoutes.Category(feature), 12, false, "MutedBrush"));
        category.Margin = new(0, 8, 0, 0);
        detailHost.Children.Add(category);
        detailHost.Children.Add(Divider(16, 16));
        var route=FeatureRoutes.Resolve(feature);
        if (route.Page=="survival")
        {
            detailHost.Children.Add(Button("打开生存大冒险", () => { routineGroup = "生存大冒险"; Go("routine"); }, true));
        }
        else
        {
            var description = Text(route.Description, 13, false, "MutedBrush"); description.Margin = new Thickness(0, 0, 0, 14); detailHost.Children.Add(description);
            if (route.Page!="reference")
            {
                string label=route.Page switch { "stop"=>"请求停止", "template"=>"打开一键日常", "account"=>"打开账号存档", _=>"打开"+route.Label };
                var launch=Button(label,()=>OpenFeature(feature),true);
                launch.IsEnabled=route.Page!="stop" || materialTrialActive;
                detailHost.Children.Add(launch);
            }
        }
        var original = new StackPanel();
        original.Children.Add(Text("原版名称", 12, false, "MutedBrush"));
        var name = Text(feature.OriginalName, 14, true);
        name.Margin = new(0, 6, 0, 0);
        original.Children.Add(name);
        var tile = Tile(original);
        tile.Margin = new(0, 12, 0, 12);
        detailHost.Children.Add(tile);
        var copy = Button("复制原版名称", () => { Clipboard.SetText(feature.OriginalName); FooterStatus.Text = "已复制原版名称"; });
        copy.HorizontalAlignment = HorizontalAlignment.Left;
        UiProps.SetIconData(copy, "M7 7H19V20H7Z M4 15H2V2H14V4");
        detailHost.Children.Add(copy);
        detailHost.Children.Add(Divider(16, 8));
        var source = new Expander { Header = "功能详情", Padding = new(6, 8, 0, 0), FontSize = 12 };
        source.SetResourceReference(Control.ForegroundProperty, "MutedBrush");
        source.Content = MonoText($"原版编号 {feature.OriginalControlId}\n位置 {string.Join(" › ", feature.OriginalPath)}", 11, false, "MutedBrush");
        detailHost.Children.Add(source);
    }
    private void RenderHistory()
    {
        var picker=new ComboBox {Width=238,MaxDropDownHeight=330,IsEnabled=false};
        System.Windows.Automation.AutomationProperties.SetName(picker,"按游戏存档筛选运行记录");
        var root = PageLayout("运行记录", "按存档筛选任务与掉落。背包对账单独按本地档案保存。",picker);
        RenderMaterialHistory(root,picker);
    }
    private OnlineIcons? onlineIcons;
    private ItemPictures PicturesFor(string folder)=>new(folder,onlineIcons);
    private void RenderSettings()
    {
        var root = PageLayout("设置", "管理版本更新、外观与本地配置");
        var stack = new StackPanel();
        if(!readOnlyUseBuild)stack.Children.Add(BuildUpdateSettings());
        var appearance = new StackPanel(); appearance.Children.Add(Text("外观", 15, true));
        var themes = new WrapPanel { Margin = new(0, 14, 0, 0) };
        foreach (var (theme, label) in new[] { ("dark", "玄墨深色"), ("light", "宣纸浅色") })
        {
            var option = Button(label, () => ChangeTheme(theme));
            option.Tag = ThemePalette.Preview(theme);
            option.ContentTemplate = Resource<DataTemplate>("ThemeSwatch");
            option.Padding = new(10);
            option.Margin = new(0, 0, 12, 0);
            if (theme == state.Theme)
            {
                option.Style = Resource<Style>("AccentTintButton");
                UiProps.SetIsActive(option, true);
            }
            themes.Children.Add(option);
        }
        appearance.Children.Add(themes);
        var remote=new CheckBox {Content="缺图时从 4399 在线补图（本次运行有效）",IsChecked=onlineIcons!=null,
            Margin=new(0,16,0,6),IsEnabled=captureDirectory==null && !readOnlyUseBuild};
        remote.Click+=(_,_)=>{
            if(captureDirectory!=null || readOnlyUseBuild){remote.IsChecked=false;return;}
            onlineIcons?.Dispose();
            onlineIcons=remote.IsChecked==true?new OnlineIcons():null;
            if(gearPictures!=null)gearPictures=PicturesFor(gearPictures.Folder);
        };
        appearance.Children.Add(remote);
        appearance.Children.Add(HelpText("仅在对应页面开启图片后生效。优先读本机 PNG，缺图时向 sbai.4399.com 请求对应资源文件，不发送账号或存档。图片只在内存暂存，关闭开关后停止请求。", 18));
        var appearanceCard = Card(appearance); appearanceCard.Margin = new Thickness(0, 0, 0, 16); stack.Children.Add(appearanceCard);
        var data = new StackPanel(); data.Children.Add(Text("本地配置", 15, true));
        var explanation = HelpText("每个本地档案独立保存方案与刷取设置，每次保存自动保留一份备份。"); explanation.Margin = new Thickness(0, 15, 0, 12); data.Children.Add(explanation);
        var path = MonoInput(store.DirectoryPath);
        path.IsReadOnly = true;
        path.SetResourceReference(Control.BackgroundProperty, "CanvasBrush");
        var copy = Button("复制路径", () =>
        {
            try
            {
                Clipboard.SetText(store.DirectoryPath);
                FooterStatus.Text = "已复制配置目录路径";
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                FooterStatus.Text = "剪贴板暂不可用，请稍后重试";
            }
        });
        copy.Margin = new(8, 0, 0, 0);
        var pathRow = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
        Add(pathRow, path, 0);
        Add(pathRow, copy, 1);
        data.Children.Add(pathRow);
        var dataCard = Card(data); dataCard.Margin = new Thickness(0, 0, 0, 16); stack.Children.Add(dataCard);
        var migration = new Expander { Header = "旧版 日常迁移", FontSize = 14, Padding = new(4, 6, 4, 0), Content = BuildLegacyMigrationPane(readOnlyUseBuild ? SaveLegacyLocalPlan : null) };
        var migrationCard = Card(migration, new(14, 10, 14, 10)); migrationCard.Margin = new Thickness(0, 0, 0, 16); stack.Children.Add(migrationCard);
        var about = new StackPanel();
        var heading = new DockPanel { LastChildFill = false };
        var replay = Button("新手引导", () => StartOnboardingTour(autoTriggered: false));
        replay.Margin = new(0);
        DockPanel.SetDock(replay, Dock.Right);
        heading.Children.Add(replay);
        var title = Text("关于造梦行囊", 15, true);
        title.VerticalAlignment = VerticalAlignment.Center;
        heading.Children.Add(title);
        var edition = Pill(Text(readOnlyUseBuild ? "物资只读版" : "任务管理", 11, true, "AccentBrush"));
        edition.VerticalAlignment = VerticalAlignment.Center;
        edition.Margin = new(10, 0, 0, 0);
        heading.Children.Add(edition);
        about.Children.Add(heading);
        var scope = HelpText("免费开源的《造梦西游4》桌面助手（GPL-3.0 协议），涵盖一键日常与生存大冒险、当期活动、副本刷取、背包与装备整理、打造与商城预算及宠物坐骑筛选。");
        scope.Margin = new(0, 12, 0, 0);
        about.Children.Add(scope);
        stack.Children.Add(Card(about));
        Add(root, Scroll(stack), 0, 1);
    }
    private void ToggleTheme(object sender, RoutedEventArgs e) => SwitchTheme();

    private void SwitchTheme() => ChangeTheme(state.Theme == "dark" ? "light" : "dark");

    private void ChangeTheme(string theme)
    {
        if (state.Theme == theme) return;
        state.Theme = theme;
        ApplyTheme(theme);
        ShowToast(theme == "dark" ? "已切换为玄墨深色" : "已切换为宣纸浅色");
        MarkDirty();
        // Preserve in-progress inputs, selections and scroll offsets on the workbench.
        if (page == "settings") RenderPage();
    }
    private void ApplyTheme(string theme)
    {
        ThemePalette.Apply(theme);
        ApplyWindowChrome(theme);
        OnboardingScrim.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(
            theme == "dark" ? "#8C090B0E" : "#5C1B1713"));
        RefreshItemColors(theme);
        ThemeToggle.ToolTip = theme == "dark" ? "切换至宣纸浅色" : "切换至玄墨深色";
        UiProps.SetIconData(ThemeToggle, theme == "dark"
            ? "M15 10 A5 5 0 1 1 5 10 A5 5 0 1 1 15 10 M10 0 V2 M10 18 V20 M0 10 H2 M18 10 H20 M3 3 L4.5 4.5 M15.5 15.5 L17 17 M3 17 L4.5 15.5 M15.5 4.5 L17 3"
            : "M9 1 A9 9 0 1 0 19 12 A8 8 0 0 1 9 1 Z");
    }
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private void ApplyWindowChrome(string theme)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        try
        {
            const int DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
            const int DWMWCP_ROUND = 2;
            int round = DWMWCP_ROUND, dark = theme == "dark" ? 1 : 0;
            // Unsupported attributes return a failing HRESULT and leave the WPF chrome intact.
            DwmSetWindowAttribute(handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
            DwmSetWindowAttribute(handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { }
    }

    private AnimationClock? toastClock;

    private void ShowToast(string message, string tone = "info")
    {
        if (captureDirectory is not null) return;
        ToastText.Text = message;
        ToastDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, tone switch
        {
            "success" => "SuccessBrush", "error" => "ErrorBrush", _ => "AccentBrush"
        });
        // Replacing a WPF animation alone does not cancel the old clock's Completed event.
        if (toastClock is not null)
        {
            toastClock.Completed -= HideToast;
            toastClock.Controller?.Remove();
        }
        var animation = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(ToastHud.Opacity, TimeSpan.Zero));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(1, TimeSpan.FromMilliseconds(140)));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(1, TimeSpan.FromMilliseconds(2140)));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(0, TimeSpan.FromMilliseconds(2320)));
        toastClock = animation.CreateClock();
        toastClock.Completed += HideToast;
        ToastHud.Visibility = Visibility.Visible;
        ToastHud.ApplyAnimationClock(OpacityProperty, toastClock);
    }

    private void HideToast(object? sender, EventArgs e)
    {
        if (sender != toastClock) return;
        ToastHud.Visibility = Visibility.Collapsed;
        ToastHud.ApplyAnimationClock(OpacityProperty, null);
        toastClock = null;
    }

    private string? AskName(string title, string label, string initial)
    {
        var dialog = new AppDialog(this, title, 430);
        var caption = Text(label, 12, false, "MutedBrush"); caption.Margin = new Thickness(0, 0, 0, 8); dialog.Body.Children.Add(caption);
        var input = new TextBox { Text = initial, MaxLength = 80, Margin = new Thickness(0, 0, 0, 8) }; dialog.Body.Children.Add(input);
        dialog.AddAction("取消", DialogChoice.Cancel);
        var ok = Button("确定", () => { if (!string.IsNullOrWhiteSpace(input.Text)) dialog.Finish(DialogChoice.Primary); }, true);
        ok.IsDefault = true; ok.Margin = new Thickness(8, 0, 0, 0); dialog.Actions.Children.Add(ok);
        dialog.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        dialog.ShowDialog(); return dialog.Choice == DialogChoice.Primary ? input.Text.Trim() : null;
    }
    private void CheckPlan(object sender, RoutedEventArgs e)
    {
        var plan=Plan;
        var now=RoutineNow;
        var current=VisibleRoutineCatalog.InSeason(plan,now);
        var enabled=current.Tasks.Where(t=>t.Enabled && !DailyExecutionCatalog.IsLocalSurvival(t)).ToList();
        var errors=new List<(TaskInstance? Task,string Message)>();
        void AddIssue(TaskInstance? task,string reason)
        {
            if (!errors.Contains((task,reason))) errors.Add((task,reason));
        }
        foreach (var issue in validator.Validate(plan))
        {
            var end=issue.Path.IndexOf(']');
            TaskInstance? row=issue.Path.StartsWith("tasks[",StringComparison.Ordinal) && end>6 &&
                int.TryParse(issue.Path.AsSpan(6,end-6),out int index) ? plan.Tasks.ElementAtOrDefault(index) : null;
            AddIssue(row,issue.Message);
        }
        foreach (var t in plan.Tasks.Where(HasInputErrors)) AddIssue(t,"请修正标红的参数。");
        if(inputErrors.Count!=0) AddIssue(null,"请先修正当前输入，避免切换任务时丢失尚未保存的内容。");
        if(enabled.Count==0) AddIssue(null,"请先勾选当期可执行的任务。");
        var eligible=new RoutinePlan {Name=plan.Name,Tasks=[]};
        foreach(var task in enabled)
        {
            if(errors.Any(x=>x.Task==task))continue;
            if(DailyExecutionCatalog.Blocker(task) is { } reason) AddIssue(task,reason);
            else eligible.Tasks.Add(task);
        }
        ExecutionCapacity.Check(eligible.Tasks,AddIssue);
        if((PlanBusyReason() ?? PlanSessionReason()) is { } session) AddIssue(null,session);
        else EligibilityBlocker(eligible,AddIssue);
        var inactive=plan.Tasks.Where(t=>t.Enabled && !current.Tasks.Contains(t)).ToList();
        if(errors.Count==0 && inactive.Count==0)
        {
            Notice($"方案检查通过：已勾选 {enabled.Count} 项。点击「开始方案」后按顺序执行。");
            return;
        }
        var dialog=new AppDialog(this,"检查方案 · "+plan.Name,700);
        dialog.Body.Children.Add(AppDialog.Label($"当期勾选 {enabled.Count} 项 · 待处理 {errors.Count} 项 · 非当期已勾选 {inactive.Count} 项（不执行）"));
        TaskInstance? target=null;
        void Describe(TaskInstance? task,string reason)
        {
            var line=new DockPanel {Margin=new(0,12,0,0)};
            string prefix="";
            if(task!=null)
            {
                int i=current.Tasks.IndexOf(task);
                prefix=(i<0 ? $"非当期 · 原顺序 {plan.Tasks.IndexOf(task)+1}" : $"{i+1:00}")+" · "+CostLabel(task)+"\n";
                var locate=Button("定位",()=>{target=task;dialog.Finish(DialogChoice.Primary);});
                locate.IsEnabled=inputErrors.Count==0 && !HasActiveWriteOperation;
                locate.Margin=new(12,0,0,0);
                DockPanel.SetDock(locate,Dock.Right);line.Children.Add(locate);
            }
            line.Children.Add(AppDialog.Label(prefix+reason));
            dialog.Body.Children.Add(line);
        }
        foreach(var error in errors.OrderBy(x=>x.Task==null?-1:plan.Tasks.IndexOf(x.Task)))Describe(error.Task,error.Message);
        foreach(var t in inactive)Describe(t,VisibleRoutineCatalog.InactiveReason(t,now)??"本次不执行。");
        dialog.AddAction("关闭",DialogChoice.Cancel,isDefault:true);
        dialog.ShowDialog();
        if(target==null || !ReferenceEquals(plan,Plan) || !plan.Tasks.Contains(target) || !EditsValid())return;
        selectedTask=target;planFacet="全部";dailyQuery="";onlyEnabled=false;
        Go("daily");
        if(VisibleRoutineCatalog.IsInSeason(target,RoutineNow)) RefreshTasks(true);
        else if(archivedTasks!=null)
        {
            archivedTasks.IsExpanded=true;
            UpdateLayout();
            if(rowSummaries.TryGetValue(target.InstanceId,out var row))row.BringIntoView();
        }
    }
    private void SaveClicked(object sender, RoutedEventArgs e) => TrySave();
    private bool HasActiveWriteOperation =>
        materialTrialActive || inventoryOperationPending || sellingBatch || usingItems ||
        crafting || exchanging || slotOperationPending;

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (materialTrialActive)
        {
            materialStopRequested = true; planRunner?.RequestStop(); e.Cancel = true;
            LogLocal("正在停止，当前结算完成后即可关闭窗口。"); return;
        }
        if (HasActiveWriteOperation)
        {
            stopBatch = stopCraft = stopExchange = true;
            e.Cancel = true;
            const string msg = "正在提交或核对游戏内操作，请等待当前步骤完成后再关闭窗口。";
            LogLocal(msg, OutputTone.Review);
            ShowToast(msg);
            return;
        }
        if (!dirty) return;
        var response = AppDialog.ShowMessage(this, "保存更改后退出？", "你有未保存的更改。", "保存并退出", "不保存退出", "继续编辑");
        if (response == DialogChoice.Cancel || response == DialogChoice.Primary && !TrySave()) e.Cancel = true;
    }

    private void RecoveryBannerActionClicked(object sender, RoutedEventArgs e)
    {
        if (EffectiveRecoveryState() == "entered") _ = DisconnectAndReloginFromRecoveryAsync();
        else _ = RefreshPageOrUnlockAsync();
    }
    private static bool IsInteractiveTarget(DependencyObject? target)
    {
        while (target != null)
        {
            if (target is TextBox or ComboBox or ListBoxItem or System.Windows.Controls.Button or CheckBox or Expander or DataGrid)
                return true;
            // Inline text (including the resource balances) has a content parent, not a visual parent.
            target = target is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(target) : LogicalTreeHelper.GetParent(target);
        }
        return false;
    }

    private void ClearBackgroundFocus(object sender, MouseButtonEventArgs e)
    {
        if (IsInteractiveTarget(e.OriginalSource as DependencyObject)) return;
        FocusManager.SetFocusedElement(this, null);
        Keyboard.ClearFocus();
    }

    private void HeaderDrag(object sender, MouseButtonEventArgs e)
    {
        if (IsInteractiveTarget(e.OriginalSource as DependencyObject)) return;
        if (e.ClickCount == 2) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        else if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
    private void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseWindow(object sender, RoutedEventArgs e) => Close();

    private async void CapturePages(bool compactChecks)
    {
        if (captureDirectory is null) return;
        try
        {
            Directory.CreateDirectory(captureDirectory);
            if (Plan.Tasks.Count == 0)
            {
                var family = catalog.Families[0]; var region = family.Regions.Single(r => r.Name == "幽冥血海");
                var sample = new TaskInstance { Kind = "dungeon", DefinitionId = "DUNGEON", Enabled = true, Dungeon = new() { FamilyId = family.Id, RegionId = region.Id, StageId = region.Stages.Single(s => s.Name == "幽都鬼城").Id }, Settings = new() { RepeatCount = 200 } };
                var dailyTask = catalog.Task("RCP-020").Create(); dailyTask.Enabled = true;
                Plan.Tasks.Add(dailyTask); Plan.Tasks.Add(sample);
                Plan.Tasks.Add(FeatureOrganization.CreateAction(catalog.Button("BTN-370062313")));
                selectedTask = dailyTask;
                state.ActiveProfile.FarmingDraft = sample.Copy();
                LogLocal("布局检查：载入离线配置样例，未启动游戏。");
            }
            var originalSize = (Width, Height);
            if (compactChecks) (Width, Height) = (MinWidth, MinHeight);
            state.Theme = compactChecks ? "dark" : "light";
            ApplyTheme(state.Theme);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await RunPlannerUiChecksAsync();
            if (compactChecks)
            {
                (Width, Height) = originalSize;
                state.Theme = "light";
                ApplyTheme(state.Theme);
            }
            routineGroup = "普通任务";
            var before = DateTimeOffset.UtcNow;
            new InventoryComparisonJournal(store.DirectoryPath, state.ActiveProfileId).Write(new(before, before.AddMinutes(5),
                [new(102000015, "桃木枝", "道具", 15), new(104000001, "金蚕丝", "道具", -2)]));
            await CapturePageDetails(captureDirectory);
            await CaptureStylePreviews("light");
            ThemeToggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            if (state.Theme != "dark") throw new InvalidOperationException("Quick theme switch failed.");
            dirty = false;
            FooterStatus.Text = ConnectionStatusText();
            RefreshFooter();
            await CaptureStylePreviews("dark");
            await CapturePageDetails(captureDirectory);
            Width = 1220; Height = 760; RefreshTasks(true);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Capture(Path.Combine(captureDirectory, "daily-compact.png"));
            CaptureCompactMonitor(captureDirectory);
            await CaptureWorkbenchPreviews(captureDirectory);
            File.WriteAllText(Path.Combine(captureDirectory, "render-scope.txt"), "Application WPF visual tree rendering: planner, daily hub, current events, survival, alchemy, inventory, companions, farming, account, catalog, history, settings and migration. Both themes and compact planner. Offline fixtures in isolated capture profile. No game or security setting operations.\n");
            var probeRoot=Path.Combine(captureDirectory,"blank-browser-profile");
            var probeDefault=new WebLoginSlot(Guid.Empty,"默认登录").DirectoryUnder(probeRoot);
            var probeExtra=new WebLoginSlot(Guid.NewGuid(),"样例").DirectoryUnder(probeRoot);
            var browserInitialized=await OfficialLoginWindow.VerifyBrowserInitializationAsync(probeDefault) &&
                await OfficialLoginWindow.VerifyBrowserInitializationAsync(probeExtra);
            File.WriteAllText(Path.Combine(captureDirectory, "browser-check.json"), System.Text.Json.JsonSerializer.Serialize(new
            { passed = browserInitialized, page = "about:blank", authenticationInvoked = false, profileCount=2 }, JsonFormat.Options));
            if (!browserInitialized) throw new InvalidOperationException("WebView2 blank initialization check failed.");
            dirty = false;
            Close();
        }
        catch (Exception ex)
        { File.WriteAllText(Path.Combine(captureDirectory, "capture-error.txt"), ex.ToString()); dirty = false; Close(); }
    }
    private async Task CapturePageDetails(string directory)
    {
        async Task Save(string name)
        {
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Capture(Path.Combine(directory, $"{name}-{state.Theme}.png"));
        }

        foreach (var section in new[] { "routine", "events", "inventory", "farming", "account", "catalog", "settings" })
        {
            page = section;
            RenderPage();
            await Save(section == "events" ? "current-events" : section);
        }
        // The compact dark companions view is captured with the other bag samples.
        if (state.Theme == "light")
        {
            page = "companions";
            RenderPage();
            await Save("companions");
        }

        page = "routine";
        routineGroup = "方案任务库";
        RenderPage();
        await Save("routine-library");

        routineGroup = "生存大冒险";
        int[] questions = [1001, 2005, 2008, 3003, 3004, 3009, 4001, 4002, 4006, 5004];
        survivalPreviewIds = string.Join(", ", questions);
        survivalPreviewQuestionCount = questions.Length;
        survivalPreviewRoute = SurvivalPreview.Solve(questions, SurvivalAttributes.From(SurvivalPreview.Starters[0].Values));
        RenderPage();
        UpdateLayout();
        await Save("survival");
        routineGroup = "普通任务";

        page = "history";
        RenderPage();
        await Save("history");
        Descendants<Expander>(PageHost).Single(e => Equals(e.Header, "查看已保存的背包对账")).IsExpanded = false;
        foreach (var steps in Descendants<Expander>(PageHost).Where(e => e.Header is "活跃宝箱 · 查看执行步骤").ToArray())
            steps.IsExpanded = true;
        await Save("history-runs");

        page = "settings";
        RenderPage();
        UpdateLayout();
        var migration = Descendants<Expander>(PageHost).Single(e => Equals(e.Header, "旧版 日常迁移"));
        migration.IsExpanded = true;
        UpdateLayout();
        Descendants<TextBox>(migration).Single(t => System.Windows.Automation.AutomationProperties.GetName(t) == "旧版 日常键值").Text =
            ".自动周末双倍.是否开启=1\n.周末双倍.是否开启=1\n.自动竞技场.是否开启=0";
        Descendants<Button>(migration).Single(b => Equals(b.Content, "预览迁移")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        UpdateLayout();
        Descendants<ScrollViewer>(PageHost).First().ScrollToBottom();
        await Save("migration");

        page = "account";
        RenderPage();
        PageHost.Children.Clear();
        var slot = new GameSaveDescriptor(new("fixture", "fixture", "fixture", "0"), 1, "行者", 72);
        SaveEntryHistory.Record(store.DirectoryPath,slot.Key,new DateTimeOffset(2026,12,15,9,30,0,TimeSpan.FromHours(8)));
        RenderAccount(AccountState with
        {
            Phase = AccountSessionPhase.SaveSelected, Account = new("fixture", "fixture", "离线存档样例"),
            SavesStatus = AccountSaveListStatus.Loaded, SelectedSave = slot,
            Saves = [slot, new(slot.Key with { SaveId = "2" }, 3, "小白龙", 58,DateTimeOffset.FromUnixTimeMilliseconds(1700000000000))]
        }, "当前存档为离线展示样例，未连接游戏。",[new(2,true),new(4,false)]);
        PageHost.IsHitTestVisible = false;
        try
        {
            UpdateLayout();
            var dates=Descendants<TextBlock>(PageHost).Where(t=>t.Text.StartsWith("本机最近进入 ")).ToArray();
            if(dates.Length!=2 || dates.Count(t=>t.Text.Contains("暂无记录"))!=1)throw new InvalidDataException("存档进入时间未隔离 "+string.Join("|",dates.Select(t=>t.Text)));
            await Save("account-slots");
        }
        finally { PageHost.IsHitTestVisible = true; }

        page = "daily";
        var tasks = Plan.Tasks;
        string originalPlanName = Plan.Name;
        try
        {
            selectedTask = tasks.First(t => t.Kind == "daily");
            RenderPage();
            await Save(state.Theme == "light" ? "daily" : "planner-recipe");
            selectedTask = null;
            RenderPage();
            await Save("planner-overview");
            if (state.Theme == "dark")
            {
                var nonCombat = DailyExecutionCatalog.CreateDailyTemplate(catalog);
                foreach (var item in nonCombat.Tasks.Take(5)) item.Enabled = true;
                Plan.Name = "日常方案";
                Plan.Tasks = nonCombat.Tasks;
                RenderPage();
                await Save("planner-noncombat");
                Plan.Name = originalPlanName;
                Plan.Tasks = tasks;
            }
            Plan.Tasks = [];
            RenderPage();
            await Save("planner-empty");
            Plan.Tasks = RoutinePlan.Create(catalog).Tasks;
            dailyQuery = "主题挑战";
            selectedTask = Plan.Tasks.Single(t => t.DefinitionId == "RCP-014");
            RenderPage();
            await Save("daily-template");
        }
        finally { Plan.Name = originalPlanName; Plan.Tasks = tasks; dailyQuery = ""; }
        selectedTask = tasks.First(t => t.Kind == "dungeon");
        RenderPage();
        RefreshTasks(true);
        await Save(state.Theme == "light" ? "planner-dungeon" : "daily");
    }

    // Offline visual samples only. Never install fixture data as a live inventory or account.
    private async Task CaptureWorkbenchPreviews(string directory)
    {
        async Task Save(string name, UIElement? sample = null)
        {
            if (sample is not null)
            {
                var body = ((Grid)PageHost.Children[0]).Children.OfType<DockPanel>().Single();
                body.Children.RemoveAt(body.Children.Count - 1);
                body.Children.Add(sample);
            }
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Capture(Path.Combine(directory, name + "-dark.png"));
        }

        var blade = new GameInventoryItem(200001002, "守心棒", "武器", 1, "守心系列武器", 2,
            new Dictionary<string, double> { ["atk"] = 13, ["hit"] = 2.75, ["hpMax"] = 80, ["critical"] = 3 },
            QualityCode: 0, EquipmentPart: "weapon", Locked: false);
        var gear = new GameInventoryBag(8, 5,
        [
            blade, blade with { Quantity = 2, Level = 4 },
            blade with { Name = "风廉羽扇", ItemId = 439000002, QualityCode = 3, EquipmentPart = "amulet", Locked = true },
            blade with { Name = "风廉麟甲", ItemId = 231001002, QualityCode = 1101, EquipmentPart = "armor", Locked = null },
            blade with { Name = "究天古剑", ItemId = 419000001, QualityCode = 1, EquipmentPart = "amulet" }
        ]);
        var items = new GameInventoryBag(8, 4,
        [
            new(119310001, "风廉麟甲制作书", "制作书", 2, "制作悟空防具。", null, new Dictionary<string, double>()),
            new(102000001, "棕椰木", "材料", 90, "", null, new Dictionary<string, double>()),
            new(104000001, "金蚕丝", "材料", 80, "", null, new Dictionary<string, double>()),
            new(143200009, "主题币", "道具", 80, "", null, new Dictionary<string, double>())
        ]);
        var snapshot = new GameInventoryReadback(new("fixture", "fixture", "fixture", "fixture"),
            DateTimeOffset.UtcNow, items, gear, Souls: 5000);
        page = "inventory";
        inventoryGroup = "道具背包";
        RenderPage();
        await Save("inventory-items-fixture", InventorySurface(BagHeader(items.Used, items.Capacity, MonoText("离线样例"), out _), BuildInventoryList(items)));

        foreach (bool feathers in new[] { false, true })
        {
            inventoryGroup = feathers ? "羽毛背包" : "装备背包";
            RenderPage();
            var bag = !feathers ? gear : new GameInventoryBag(4, 4,
            [
                blade with { ItemId = 691000001, Name = "雪鸟之羽", Category = "羽毛", Description = "", QualityCode = 1, Quantity = 2 },
                blade with { ItemId = 692000001, Name = "蓝凫之羽", Category = "羽毛", Description = "", QualityCode = 2, Locked = true },
                blade with { ItemId = 693000001, Name = "紫燕之羽", Category = "羽毛", Description = "", QualityCode = 3 },
                blade with { ItemId = 694000001, Name = "金鹏之羽", Category = "羽毛", Description = "", QualityCode = 4, Locked = null }
            ]);
            var header = BagHeader(bag.Used, bag.Capacity, MonoText("离线样例"), out var updateFreed);
            var browser = BuildEquipmentOrganizer(bag, true, feathers, updateFreed);
            Descendants<Button>(browser).Single(b => Equals(b.Content, "勾选筛选结果"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            await Save(feathers ? "feather-organizer-fixture" : "equipment-organizer-fixture", InventorySurface(header, browser));
            if (feathers)
            {
                featherOrganizer.Search="";
                featherOrganizer.Quality="全部品质";
                var sample = new GameInventoryBag(60,47,Enumerable.Range(0,47).Select(i=>blade with {
                    ItemId=i<33 ? 691000001u : 692000001u, Name=i<33 ? "雪鸟之羽":"蓝凫之羽",
                    Category="羽毛",Description="",QualityCode=i<33 ? 1u:2u,EquipmentPart=null
                }).ToArray());
                var sampleHeader=BagHeader(sample.Used,sample.Capacity,MonoText("离线样例"),out var showFreed);
                await Save("feather-47-toolbar",InventorySurface(sampleHeader,BuildEquipmentOrganizer(sample,true,true,showFreed)));
            }
        }
        inventoryGroup = "商城兑换";
        shopCategoryId = "theme";
        selectedShopOffer = 13008;
        shopBudgets[13008] = "3";
        RenderPage();
        await Save("shop-preview-fixture", BuildShopPreviewBrowser(snapshot, snapshot.ObservedAt));
        inventoryGroup = "极限装备";
        equipmentCrafting.RecipeId = 119310001;
        equipmentCrafting.TargetsFor(231001002)["phyDef"] = "43";
        equipmentCrafting.TargetsFor(231001002)["hpMax"] = "1200";
        var armor = gear.Rows[3];
        var held = new GameInventoryBag(8, 3,
        [
            armor with { Attributes = new Dictionary<string, double> { ["phyDef"] = 45, ["hpMax"] = 1250 } },
            armor with { Attributes = new Dictionary<string, double> { ["phyDef"] = 42, ["hpMax"] = 1180 } },
            armor with { Attributes = new Dictionary<string, double> { ["phyDef"] = 45 } }
        ]);
        RenderPage();
        await Save("equipment-recipe-fixture", InventorySurface(MonoText("离线样例"),
            BuildCraftingBrowser(false, snapshot with { Equipment = held })));
        var audit = Descendants<Expander>(PageHost).Single(e => Equals(e.Header, "装备属性预览"));
        audit.IsExpanded = true;
        UpdateLayout();
        Descendants<ListBox>(audit).Single().BringIntoView();
        await Save("equipment-audit-fixture");
        inventoryGroup = "法宝合成";
        RenderPage();
        await Save("treasure-recipe-offline");

        page = "companions";
        companionGroup = "宠物背包";
        RenderPage();
        await Save("companions");
        var pets = new GameCompanionBag(12, 3,
        [
            new(2020001, "小雪", "雪鸟", 22, 200, 100, 80, 8, 10, 12),
            new(2020001, "雪影", "雪鸟", 24, 210, 110, null, 9, 12),
            new(2020002, "夜羽", "夜鸟", 25, 220, 130, 95, 10, 9, 15)
        ]);
        var filters = new CompanionBagFilters();
        filters.Minimums[3] = "70";
        await Save("companion-inventory-fixture", CompanionSurface(pets, "宠物", filters, MonoText("离线样例")));
        companionGroup = "坐骑背包";
        RenderPage();
        var mounts = new GameCompanionBag(3, 2,
        [
            new(3000001, "踏云", "白马", 18, 210, 120, 83),
            new(3000002, "赤焰", "火麒麟", 21, 225, 134, null)
        ]);
        await Save("mount-inventory-fixture", CompanionSurface(mounts, "坐骑", filters, MonoText("离线样例")));
    }

    private void CaptureCompactMonitor(string directory)
    {
        void CheckDrawer(bool open)
        {
            UpdateLayout();
            if (MonitorDrawer.Visibility != (open ? Visibility.Visible : Visibility.Collapsed))
                throw new InvalidOperationException("Monitor drawer did not restore its requested state.");
        }

        // Exercise forced and user-requested layouts with no runner or account attached.
        foreach (bool pinned in new[] { false, true })
        {
            if (pinned) MonitorToggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            CheckDrawer(pinned);
            if (pinned) Capture(Path.Combine(directory, "monitor-idle-compact-dark.png"));
            try
            {
                materialTrialActive = true;
                RefreshMaterialIndicators();
                CheckDrawer(true);
                var viewport = MonitorHost.Children.OfType<ScrollViewer>().Single();
                if (viewport.ActualHeight <= MonitorHost.ActualHeight * 0.55)
                    throw new InvalidOperationException("Compact monitor event viewport is too short.");
                if (!pinned) Capture(Path.Combine(directory, "monitor-compact-dark.png"));
            }
            finally
            {
                materialTrialActive = false;
                RefreshMaterialIndicators();
            }
            CheckDrawer(pinned);
        }
        collapseMonitor!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        CheckDrawer(false);
    }
    private void Capture(string path) => CaptureVisual(this, path);
    private static void CaptureVisual(FrameworkElement element, string path)
    {
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth), (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path); encoder.Save(stream);
    }
}



