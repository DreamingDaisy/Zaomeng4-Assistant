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
        var tabs=new WrapPanel();
        var tasksTab=TabButton("活动任务",()=>switchEventSection?.Invoke(false),!showEventGuide);
        var guideTab=TabButton("活动指南",()=>switchEventSection?.Invoke(true),showEventGuide);
        AutomationProperties.SetName(tasksTab,"活动任务");
        AutomationProperties.SetName(guideTab,"活动指南");
        tabs.Children.Add(tasksTab);
        tabs.Children.Add(guideTab);
        var root = PageLayout("当期活动", "按北京时间更新 · 任务可加入方案，活动指南可查奖励、档期和背包进度",SegmentedTrack(tabs));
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
        var specs = CurrentEvents;
        var title = Text($"本期开放活动（{specs.Count} 项）", 15, true);
        intro.Children.Add(title);
        UiProps.SetBadgeText(EventsNav, specs.Count.ToString());
        var hint = HelpText("");
        hint.Margin = new(0, 4, 0, 0);
        intro.Children.Add(hint);
        Add(hero, intro, 1);

        var drafts = new List<Func<TaskInstance>>();
        var closed = new List<Border>();
        string skippedSummary="";
        bool batchValid=false;
        Action? refreshBatch=null;
        var batch = Button("批量加入免费活动", () =>
        {
            if (RefreshRotation())
            { ShowToast("活动档期已更新，请核对后重新加入", "success"); return; }
            if (!EditsValid() || loadingEvents) return;
            refreshBatch?.Invoke();
            if (!batchValid) return;
            string skipped=skippedSummary;
            if (!CanAppendTasks(drafts.Count)) return;
            var tasks = drafts.Select(create => create()).ToList();
            var now = RoutineNow;
            if (tasks.Any(t => !VisibleRoutineCatalog.IsInSeason(t, now)))
            { RefreshRotation(); Notice("活动档期发生变化，请重新选择。"); return; }
            validator.RequireValid(new RoutinePlan { Tasks = tasks });
            Plan.Tasks.AddRange(tasks);
            MarkDirty();
            refreshBatch?.Invoke();
            var suffix=skipped.Length==0 ? "" : $"（已自动跳过 {skipped}）";
            ShowToast($"已加入 {tasks.Count} 项当期活动"+suffix, "success");
            FooterStatus.Text = $"已将 {tasks.Count} 项当期活动加入当前方案"+suffix+" · Ctrl+S 保存";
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

        var guides=new StackPanel();
        var taskPanel=new StackPanel();
        var guideline=HelpText("批量仅加入免费活动，跳过已关闭、已完成和方案已有的活动（含未勾选项）。迷宫寻宝需单独添加。");
        guideline.Margin=new(0,0,0,10);
        taskPanel.Children.Add(guideline);
        var guideHost=new StackPanel();
        guideHost.Children.Add(guides);
        string? renderedStamp=null;
        EventInventory? displayedInventory=null;
        var cards = new List<(Border Card, Func<TaskInstance> Create, Func<(bool Valid, bool Closed, bool Completed)> Check)>();
        var grid = FormGrid(Array.Empty<FrameworkElement>(), columns: 2);
        void Refresh()
        {
            var next = CurrentEvents;
            if (cards.Count != next.Count || !specs.SequenceEqual(next))
            {
                // Keep the actual input controls, including uncommitted text, for surviving cards.
                var old = cards.ToDictionary(x => ((CurrentEventSpec)x.Card.Tag).Id);
                specs = next;
                cards.Clear();
                grid.Children.Clear();
                grid.RowDefinitions.Clear();
                foreach (var spec in specs)
                {
                    if (!old.TryGetValue(spec.Id, out var row))
                    {
                        var card = BuildEventCard(spec, Refresh, out var create, out var check);
                        card.Tag = spec;
                        card.Focusable = true;
                        KeyboardNavigation.SetIsTabStop(card, false);
                        AutomationProperties.SetName(card, spec.Name);
                        row = (card, create, check);
                    }
                    if (cards.Count%2 == 0) grid.RowDefinitions.Add(new() { Height=GridLength.Auto });
                    cards.Add(row);
                    grid.Children.Add(row.Card);
                }
                title.Text = $"本期开放活动（{specs.Count} 项）";
                UiProps.SetBadgeText(EventsNav, specs.Count.ToString());
            }
            var now=RoutineNow;
            var entries=EventGuide.At(now,eventInventory);
            var stampKey=EventGuide.Stamp(now)+now.Beijing.ToString("yyyyMMddHH");
            tasksTab.Content=$"活动任务  {specs.Count}";
            guideTab.Content=$"活动指南  {entries.Count}";
            taskPanel.Visibility=showEventGuide?Visibility.Collapsed:Visibility.Visible;
            guideHost.Visibility=showEventGuide?Visibility.Visible:Visibility.Collapsed;
            guideline.Visibility=specs.Any(s=>!s.IncludeInBatch)?Visibility.Visible:Visibility.Collapsed;
            batch.Visibility=showEventGuide?Visibility.Collapsed:Visibility.Visible;
            UiProps.SetIsActive(tasksTab,!showEventGuide);
            UiProps.SetIsActive(guideTab,showEventGuide);
            if(showEventGuide && (stampKey!=renderedStamp || !ReferenceEquals(eventInventory,displayedInventory)))
            {
                RenderGuide(guides,now,entries);
                renderedStamp=stampKey;
                displayedInventory=eventInventory;
            }
            title.Text=showEventGuide ? $"限时活动与福利（{entries.Count} 项）" : $"本期开放活动（{specs.Count} 项）";
            updateActions();
            hint.Text = AccountState.ResourceContext == null ? "过期历史活动已自动隐藏" :
                materialTrialActive ? "任务正在执行中，完成后将自动同步当期活动进度…" :
                EffectiveRecoveryState() == "entered" ? "上次副本尚未完成结算，请点击右侧「断开并重登」核对结果。" :
                EffectiveRecoveryState() == "sync-required" ? "上次运行结果待核实，请点击右侧「同步并解锁」核对存档状态后再继续。" :
                loadingEvents ? "正在同步当期活动进度…" :
                ReferenceEquals(currentEventsStatus?.GetValueOrDefault(CurrentEventLiveStatus.WeekendId), WeekendPending)
                    ? "周末双倍状态待核实，可点击右侧「刷新状态」重新读取。" :
                currentEventsStatus != null ? $"已同步当期活动进度（{eventsSyncedAt:HH:mm:ss}）· 过期历史活动已自动隐藏" :
                "进度暂未核实，可点击右侧重新读取。";
            // Keep the original controls and any edits when live status changes their order.
            drafts.Clear();
            closed.Clear();
            bool valid = true;
            int shown=0, completed=0, existing=0, pending=0;
            foreach (var (card, create, check) in cards)
            {
                var result = check();
                card.Opacity = result.Closed ? 0.78 : 1;
                if (result.Closed)
                {
                    closed.Add(card);
                    continue;
                }
                PlaceField(card, shown++, 2);
                if(card.Tag is not CurrentEventSpec {IncludeInBatch:true} spec)continue;
                if(result.Completed) { completed++; continue; }
                if(spec.Id=="weekend" && ReferenceEquals(VisibleEventStatus?.GetValueOrDefault(CurrentEventLiveStatus.WeekendId), WeekendPending))
                { pending++; continue; }
                if(Plan.Tasks.Any(t=>t.Kind==spec.Kind && (spec.ControlId is uint id ?
                    t.Dungeon?.StageId==id : t.DefinitionId==spec.DefinitionId))) { existing++; continue; }
                drafts.Add(create);
                valid &= result.Valid;
            }
            for (int i = 0; i < closed.Count; i++) PlaceField(closed[i], shown + i, 2);
            batch.IsEnabled = batchValid = !loadingEvents && valid && drafts.Count > 0;
            int skipped=closed.Count(b=>b.Tag is CurrentEventSpec {IncludeInBatch:true});
            var reasons=new List<string>();
            if(skipped>0) reasons.Add($"{skipped} 项已关闭活动");
            if(completed>0) reasons.Add($"{completed} 项已完成或已领取");
            if(pending>0) reasons.Add($"{pending} 项加成待核实");
            if(existing>0) reasons.Add($"{existing} 项方案已有");
            skippedSummary=string.Join("、",reasons);
            batch.ToolTip = reasons.Count>0 ? $"自动跳过 {skippedSummary}" : null;
            ToolTipService.SetShowOnDisabled(batch,true);
            if(!loadingEvents && reasons.Count>0)
                hint.Text += $" · 可批量加入 {drafts.Count} 项，跳过 {skippedSummary}";
            if(showEventGuide)
                hint.Text = loadingEvents ? "正在同步活动进度…" :
                    eventInventory!=null && eventsSyncedAt!=default ? $"存档进度读取于 {eventsSyncedAt:HH:mm:ss} · 仅供核对，不自动消费" :
                    AccountState.ResourceContext!=null ? "档期与奖励预览 · 暂无可核实的库存，刷新状态后再查看" :
                    "档期与奖励预览 · 进入存档可同步背包和采集进度";
        }
        taskPanel.Children.Add(grid);
        body.Children.Add(taskPanel);
        body.Children.Add(guideHost);
        var scroll=Scroll(body);
        switchEventSection=guide=>{
            showEventGuide=guide;
            Refresh();
            scroll.ScrollToTop();
        };
        refreshBatch = refreshPageActions = Refresh;
        Refresh();
        Add(root,scroll,0,1);
    }

    private Border BuildEventCard(CurrentEventSpec spec, Action refresh, out Func<TaskInstance> create, out Func<(bool Valid, bool Closed, bool Completed)> check)
    {
        var body = new DockPanel();
        var content = new StackPanel();
        var header = Columns(GridLength.Auto, new GridLength(1, GridUnitType.Star));
        var title = Text(spec.Name, 15, true);
        title.VerticalAlignment = VerticalAlignment.Center;
        Add(header, title, 0);
        bool free = spec.Kind == "action" && spec.IncludeInBatch;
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
        var start = Button(spec.PrimaryAction, () =>
        {
            if (!RefreshRotation()) StartStandalone(DraftEvent());
        });
        start.Style = Resource<Style>("AccentTintButton");
        start.Padding = new(14, 6, 14, 6);
        ToolTipService.SetShowOnDisabled(start, true);
        var add = Button("加入方案", () => {
            if(!RefreshRotation() && VisibleRoutineCatalog.IsInSeason(DraftEvent(),RoutineNow))
                AddToCurrentPlan(DraftEvent());
        });
        add.Padding = new(12, 6, 12, 6);
        start.FontSize = add.FontSize = 12.5;
        actions.Children.Add(start);
        actions.Children.Add(add);
        if(spec.Id=="jile")
        {
            var flower=Button("花印兑换表",ShowFlowerExchange);
            flower.FontSize=12.5;
            flower.Padding=new(12,6,12,6);
            actions.Children.Add(flower);
        }
        Button? calendar=null;
        if(spec.Id=="yunxiao")
        {
            calendar=Button("签到日历",ShowSignRewards);
            calendar.FontSize=12.5;
            calendar.Padding=new(12,6,12,6);
            actions.Children.Add(calendar);
        }
        var warning = Text("", 12, false, "ErrorBrush");
        warning.VerticalAlignment = VerticalAlignment.Center;
        actions.Children.Add(warning);
        footer.Children.Add(actions);
        DockPanel.SetDock(footer, Dock.Bottom);
        body.Children.Add(footer);
        body.Children.Add(content);

        var plan = new RoutinePlan { Tasks = [DraftEvent()] };
        bool ValidSelection() => (choice == null || choice.SelectedIndex >= 0) &&
            (count == null || int.TryParse(count.Text, out int n) && n >= 1 && n <= spec.MaxCount);
        void UpdateSelection()
        {
            // Invalid text is still editable. Never parse it to construct a runnable task.
            if (ValidSelection()) plan.Tasks[0] = DraftEvent();
            refresh();
        }
        if (choice != null) choice.SelectionChanged += (_, _) => UpdateSelection();
        if (count != null) count.TextChanged += (_, _) => UpdateSelection();
        check = () =>
        {
            var status = spec.Id=="weekend" && !VisibleRoutineCatalog.WeekendAvailable(RoutineNow)
                ? new BadgeInfo("今日未开放","closed","周末双倍按官方开放日领取。") : Badges.Resolve(plan.Tasks[0]);
            var ink = SetBadge(progress, status);
            if(calendar!=null)calendar.Visibility=EventGuide.ShowCalendar(RoutineNow)?Visibility.Visible:Visibility.Collapsed;
            var extra=spec.Id switch
            {
                "yunxiao"=>EventGuide.ClaimHint(RoutineNow,currentEventsStatus?.GetValueOrDefault("EVENT-1465")),
                "maze"=>EventGuide.MazeHint(RoutineNow,eventInventory),
                "jile" when eventInventory?.FlowerSeals is int nSeals=>$"背包花印 {nSeals:N0} 枚",
                _=>null
            };
            detail.Text = string.Join("\n",new[]{status?.Tooltip,extra}.Where(s=>!string.IsNullOrEmpty(s)));
            detail.Visibility = string.IsNullOrWhiteSpace(detail.Text) ? Visibility.Collapsed : Visibility.Visible;
            detail.SetResourceReference(TextBlock.ForegroundProperty, ink);
            bool valid = ValidSelection();
            warning.Text = choice is { SelectedIndex: < 0 } ? "请先选择活动选项" : $"次数应为 1 至 {spec.MaxCount} 的整数";
            warning.Visibility = valid ? Visibility.Collapsed : Visibility.Visible;
            add.IsEnabled = valid && status?.Tone!="closed" && VisibleRoutineCatalog.IsInSeason(plan.Tasks[0], RoutineNow);
            var blocker = spec.Id=="maze" && eventInventory?.MazePrize==true
                ? "本轮已经出奖，请在游戏内查看。" : WeekendClaimBlocker(plan.Tasks[0]) ?? status?.Blocker ?? CurrentPlanBlocker(plan);
            start.IsEnabled = valid && captureDirectory == null && blocker == null;
            start.ToolTip = AccountState.ResourceContext == null ? EventLoginHint : status?.Blocker ?? (valid ? blocker : warning.Text);
            bool completed=status?.Tone=="completed";
            // A full bag or level lock can take precedence over the quota badge.
            if (status?.Tone=="locked" && DungeonExecutionCatalog.Find(plan.Tasks[0]) is { } map)
            {
                Badges.Resolve(map,out var quota);
                completed=quota?.Tone=="completed";
            }
            return (valid, status?.Tone=="closed", completed);
        };
        var card = Card(body, new(18, 12, 18, 12), interactive: true);
        card.Margin = new(0, 0, 0, 10);
        return card;
    }
}
