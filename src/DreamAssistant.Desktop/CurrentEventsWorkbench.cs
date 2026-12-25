using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private const string EventLoginHint = "请先在右上角「登录游戏」并进入目标存档";

    private void RenderCurrentEvents()
    {
        var root = PageLayout("当期活动", "已按《造梦西游4》当期开放活动筛选，点一下即可开刷或加入方案");
        var body = new StackPanel();
        var hero = Columns(new GridLength(52), new GridLength(1, GridUnitType.Star), GridLength.Auto);
        var icon = new System.Windows.Shapes.Path
        {
            Style = Resource<Style>("Glyph"), Width = 20, Height = 20,
            Data = Geometry.Parse(UiProps.GetIconData(EventsNav)!)
        };
        icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "AccentBrush");
        var stamp = new Border { Width = 38, Height = 38, CornerRadius = new(8), Child = icon, HorizontalAlignment = HorizontalAlignment.Left };
        stamp.SetResourceReference(Border.BackgroundProperty, "TintBrush");
        Add(hero, stamp, 0);
        var intro = new StackPanel { Margin = new(0, 0, 12, 0) };
        var specs = CurrentEventsCatalog.Items;
        intro.Children.Add(Text($"本期开放活动（{specs.Count} 项）", 15, true));
        var hint = HelpText("");
        hint.Margin = new(0, 4, 0, 0);
        intro.Children.Add(hint);
        Add(hero, intro, 1);

        var drafts = new List<Func<TaskInstance>>();
        var closed = new List<Border>();
        var batch = Button("一键全部加入方案", () =>
        {
            if (!EditsValid() || loadingEvents || drafts.Count == 0) return;
            if (Plan.Tasks.Count + drafts.Count > 500) { Notice("方案最多可保存 500 项，请先腾出空间。"); return; }
            var tasks = drafts.Select(create => create()).ToList();
            validator.RequireValid(new RoutinePlan { Tasks = tasks });
            Plan.Tasks.AddRange(tasks);
            MarkDirty();
            int skipped = specs.Count - tasks.Count;
            if (skipped > 0)
            {
                var reason = skipped == 1 && closed[0].Tag is CurrentEventSpec spec
                    ? $"「{spec.Name}」（已关闭）" : $"{skipped} 项已关闭活动";
                ShowToast($"已加入 {tasks.Count} 项当期活动，已自动跳过{reason}", "success");
                FooterStatus.Text = $"已将 {tasks.Count} 项可参与的当期活动加入当前方案（已自动跳过 {skipped} 项已关闭活动）";
            }
            else
            {
                ShowToast("已加入当前方案", "success");
                FooterStatus.Text = $"已将 {tasks.Count} 项当期活动加入当前方案 · Ctrl+S 保存";
            }
        });
        batch.Style = Resource<Style>("AccentTintButton");
        batch.VerticalAlignment = VerticalAlignment.Center;
        batch.Margin = new(0);
        var actions = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        var sync = LiveStatusActions(out var updateActions);
        sync.Margin = new(0, 0, 8, 0);
        actions.Children.Add(sync);
        actions.Children.Add(batch);
        Add(hero, actions, 2);
        var banner = HeroCard(hero, new(18, 13, 18, 13));
        banner.Margin = new(0, 0, 0, 12);
        body.Children.Add(banner);

        var cards = new List<(Border Card, Func<TaskInstance> Create, Func<(bool Valid, bool Closed)> Check)>();
        void Refresh()
        {
            updateActions();
            hint.Text = AccountState.ResourceContext == null ? "过期历史活动已自动隐藏" :
                loadingEvents ? "正在同步当期活动进度…" :
                currentEventsStatus != null ? $"已同步当期活动进度（{eventsSyncedAt:HH:mm:ss}）· 过期历史活动已自动隐藏" :
                "进度暂未核实，可点击右侧重新读取。";
            // Keep the original controls and any edits when live status changes their order.
            drafts.Clear();
            closed.Clear();
            bool valid = true;
            foreach (var (card, create, check) in cards)
            {
                var result = check();
                card.Opacity = result.Closed ? 0.78 : 1;
                if (result.Closed)
                {
                    closed.Add(card);
                    continue;
                }
                PlaceField(card, drafts.Count, 2);
                drafts.Add(create);
                valid &= result.Valid;
            }
            for (int i = 0; i < closed.Count; i++) PlaceField(closed[i], drafts.Count + i, 2);
            batch.IsEnabled = !loadingEvents && valid && drafts.Count > 0;
            batch.ToolTip = closed.Count > 0 ? $"自动跳过 {closed.Count} 项已关闭活动" : null;
            if (drafts.Count == 0) hint.Text = "本期活动均已关闭，暂时没有可加入的活动。";
        }
        foreach (var spec in specs)
        {
            var card = BuildEventCard(spec, Refresh, out var create, out var check);
            card.Tag = spec;
            card.Focusable = true;
            KeyboardNavigation.SetIsTabStop(card, false);
            AutomationProperties.SetName(card, spec.Name);
            cards.Add((card, create, check));
        }
        body.Children.Add(FormGrid(cards.Select(item => item.Card), columns: 2));
        refreshPageActions = Refresh;
        Refresh();
        var note = Callout(HelpText("「太古秘境」开放后可在「副本刷取」或「执行方案」中选择。"));
        note.Background = Brushes.Transparent;
        body.Children.Add(note);
        Add(root, Scroll(body), 0, 1);
    }

    private Border BuildEventCard(CurrentEventSpec spec, Action refresh, out Func<TaskInstance> create, out Func<(bool Valid, bool Closed)> check)
    {
        var body = new DockPanel();
        var content = new StackPanel();
        var header = Columns(GridLength.Auto, new GridLength(1, GridUnitType.Star));
        var title = Text(spec.Name, 15, true);
        title.VerticalAlignment = VerticalAlignment.Center;
        Add(header, title, 0);
        bool free = spec.Kind == "action";
        var badges = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new(6, 0, 0, 0) };
        var category = Pill(Text(spec.Badge, 11, true, free ? "SuccessBrush" : "AccentBrush"),
            free ? "SuccessTintBrush" : "TintBrush");
        var progress = StatusBadge(null);
        category.Margin = progress.Margin = new(6, 2, 0, 2);
        badges.Children.Add(category);
        badges.Children.Add(progress);
        Add(header, badges, 1);
        content.Children.Add(header);
        var description = Text(spec.Description, 12.5, false, "MutedBrush");
        description.Margin = new(0, 7, 0, 0);
        description.LineHeight = 20;
        content.Children.Add(description);
        var detail = Text("", 11.5);
        detail.Margin = new(0, 4, 0, 0);
        content.Children.Add(detail);

        var strip = new WrapPanel { Margin = new(0, 10, 0, 0) };
        ComboBox? choice = null;
        TextBox? count = null;
        if (spec.SupportsCountMode || spec.DefaultTargetIndex != null)
        {
            choice = new ComboBox
            {
                ItemsSource = spec.SupportsCountMode
                    ? new[] { "用完今日剩余次数", "固定 1 次", "固定 2 次", "固定 3 次" }
                    : new[] { "第 1 关", "第 2 关", "第 3 关", "第 4 关（主题币）" },
                SelectedIndex = spec.DefaultTargetIndex ?? 0, MinHeight = 30, Width = 164,
                Padding = new(8, 4, 8, 4), FontSize = 12, Margin = new(0, 0, 14, 0)
            };
            AutomationProperties.SetName(choice, spec.Name + (spec.SupportsCountMode ? "次数" : "关卡"));
            strip.Children.Add(choice);
        }
        if (spec.SupportsCountInput || spec.DefaultTargetIndex != null)
        {
            var label = Text("次数", 12, false, "MutedBrush");
            label.VerticalAlignment = VerticalAlignment.Center;
            strip.Children.Add(label);
            count = MonoInput(spec.DefaultCount.ToString());
            count.Width = spec.SupportsCountInput ? 64 : 56;
            count.Padding = new(6, 4, 6, 4);
            count.Margin = new(7, 0, 14, 0);
            count.ToolTip = $"请输入 1 至 {spec.MaxCount} 的整数";
            AutomationProperties.SetName(count, spec.Name + "次数");
            count.TextChanged += (_, _) => refresh();
            strip.Children.Add(count);
        }
        if (strip.Children.Count > 0) content.Children.Add(strip);

        TaskInstance DraftEvent()
        {
            int? fixedCount = spec.SupportsCountMode && choice!.SelectedIndex > 0 ? choice.SelectedIndex : null;
            return CurrentEventsCatalog.CreateTask(catalog, spec,
                count: count == null ? fixedCount : int.Parse(count.Text),
                repeatMode: fixedCount.HasValue ? "fixed" : null,
                targetIndex: spec.DefaultTargetIndex.HasValue ? choice!.SelectedIndex : null);
        }
        create = DraftEvent;
        var footer = new StackPanel();
        footer.Children.Add(Divider(8, 8));
        var actions = new WrapPanel();
        // StartStandalone routes dungeons through StartMaterialTrialAsync.
        var start = Button(spec.PrimaryAction, () => StartStandalone(DraftEvent()));
        start.Style = Resource<Style>("AccentTintButton");
        start.Padding = new(14, 6, 14, 6);
        ToolTipService.SetShowOnDisabled(start, true);
        var add = Button("加入方案", () => AddToCurrentPlan(DraftEvent()));
        add.Padding = new(12, 6, 12, 6);
        start.FontSize = add.FontSize = 12.5;
        actions.Children.Add(start);
        actions.Children.Add(add);
        var warning = Text($"次数应为 1 至 {spec.MaxCount} 的整数", 12, false, "ErrorBrush");
        warning.VerticalAlignment = VerticalAlignment.Center;
        actions.Children.Add(warning);
        footer.Children.Add(actions);
        DockPanel.SetDock(footer, Dock.Bottom);
        body.Children.Add(footer);
        body.Children.Add(content);

        var plan = new RoutinePlan { Tasks = [CurrentEventsCatalog.CreateTask(catalog, spec)] };
        check = () =>
        {
            var status = Badges.Resolve(plan.Tasks[0]);
            var ink = SetBadge(progress, status);
            detail.Text = status?.Tooltip ?? "";
            detail.Visibility = string.IsNullOrWhiteSpace(detail.Text) ? Visibility.Collapsed : Visibility.Visible;
            detail.SetResourceReference(TextBlock.ForegroundProperty, ink);
            bool valid = count == null || int.TryParse(count.Text, out int n) && n >= 1 && n <= spec.MaxCount;
            warning.Visibility = valid ? Visibility.Collapsed : Visibility.Visible;
            add.IsEnabled = valid;
            var blocker = status?.Blocker ?? CurrentPlanBlocker(plan);
            start.IsEnabled = valid && captureDirectory == null && blocker == null;
            start.ToolTip = AccountState.ResourceContext == null ? EventLoginHint : status?.Blocker ?? (valid ? blocker : warning.Text);
            return (valid, status?.Tone == "closed");
        };
        var card = Card(body, new(18, 12, 18, 12), interactive: true);
        card.Margin = new(0, 0, 0, 10);
        return card;
    }
}
