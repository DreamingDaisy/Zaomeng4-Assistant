using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private TimeBoatStatus? timeBoatStatus;
    private IReadOnlyDictionary<string, CurrentEventLiveStatus>? currentEventsStatus;
    private EventInventory? eventInventory;
    private DateTimeOffset eventsSyncedAt;
    private bool loadingBoat, loadingEvents;
    private bool pageSyncPending, pageSyncQueued;
    private bool OnTimeBoatPage => page == "routine" && routineGroup == "次数重置";

    private static readonly CurrentEventLiveStatus WeekendPending = new(CurrentEventLiveStatus.WeekendId,
        "unknown", "加成待核实", "上次同步的加成状态已过期，请在「当期活动」刷新状态。", null, null, false, ClaimBlocked: true);
    private bool WeekendRefreshDue =>
        currentEventsStatus?.GetValueOrDefault(CurrentEventLiveStatus.WeekendId) is { } row &&
        !ReferenceEquals(row, WeekendPending) && row.NeedsWeekendRefresh(eventsSyncedAt, RoutineNow.At);

    // Clicks and badges must stop trusting an expired snapshot even before the
    // next timer tick. Keep all other event observations and edits intact.
    private IReadOnlyDictionary<string, CurrentEventLiveStatus>? VisibleEventStatus =>
        WeekendRefreshDue ? new Dictionary<string, CurrentEventLiveStatus>(currentEventsStatus!)
            { [CurrentEventLiveStatus.WeekendId] = WeekendPending } : currentEventsStatus;

    private bool BeginEventRead(bool force)
    {
        var visible = VisibleEventStatus;
        if (ReferenceEquals(visible?.GetValueOrDefault(CurrentEventLiveStatus.WeekendId), WeekendPending))
        {
            // On failure keep this pending row for an explicit refresh or next
            // page visit. It must not schedule a new request on every tick.
            currentEventsStatus = visible;
            return true;
        }
        if (!force && currentEventsStatus != null) return false;
        currentEventsStatus = null;
        eventInventory = null;
        return true;
    }

    private void InvalidateLiveStatus()
    {
        timeBoatStatus = null;
        currentEventsStatus = null;
        eventInventory = null;
    }

    // Defer until the page is built. A navigation during a read should refresh
    // the newly visible page once the shared save is idle.
    private void SchedulePageSync()
    {
        pageSyncPending = captureDirectory == null && AccountState.ResourceContext != null &&
            (OnTimeBoatPage || page is "events" or "inventory");
        TrySchedulePageSync();
    }

    private void TrySchedulePageSync()
    {
        if (pageSyncQueued || !pageSyncPending || !CanSyncResources) return;
        pageSyncQueued = true;
        Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                if (!pageSyncPending || !CanSyncResources) return;
                pageSyncPending = false;
                var context = AccountState.ResourceContext;
                if (IsResourceSnapshotStale()) await EnsureFreshResourcesAsync("page-enter");
                if (context != AccountState.ResourceContext || !CanSyncResources) return;
                // Rebuilding the inventory during the balance read can queue the same check.
                pageSyncPending = false;
                await ReadPageStatusAsync();
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException
                or TimeoutException or OperationCanceledException or GameAccountSessionExpiredException)
            {
                // Observed by local sync state; never leak unobserved Dispatcher task failures.
            }
            finally
            {
                pageSyncQueued = false;
                TrySchedulePageSync();
            }
        });
    }

    private async Task ReadPageStatusAsync(bool force = false)
    {
        var requestedStamp = VisibleRoutineCatalog.Stamp(RoutineNow);
        bool boat = OnTimeBoatPage;
        if (!boat && page != "events" || !CanSyncResources ||
            AccountState.ResourceContext is not { } context || AccountState.Account is not { } account) return;
        if (boat ? !force && timeBoatStatus != null : !BeginEventRead(force)) return;
        readingResources = true;
        loadingBoat = boat;
        loadingEvents = !boat;
        try
        {
            if (boat) timeBoatStatus = null;
            RefreshMaterialIndicators();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            if (boat)
            {
                var status = await accountAdapter.ReadTimeBoatStatusAsync(account, context.Save, timeout.Token);
                if (!accountUiClosed && context == AccountState.ResourceContext &&
                    requestedStamp == VisibleRoutineCatalog.Stamp(RoutineNow)) timeBoatStatus = status;
            }
            else
            {
                var started = RoutineNow.At;
                var result = await accountAdapter.ReadEventPageAsync(account, context.Save, timeout.Token);
                if (accountUiClosed || context != AccountState.ResourceContext) return;
                if (requestedStamp != VisibleRoutineCatalog.Stamp(RoutineNow)) return;
                currentEventsStatus = result.Rows.ToDictionary(row => row.Id);
                eventInventory = result.Inventory;
                eventsSyncedAt = started.ToLocalTime();
            }
            if (force && !accountUiClosed && context == AccountState.ResourceContext)
                ShowToast("状态已同步", "success");
        }
        catch (GameAccountSessionExpiredException)
        {
            if (!accountUiClosed && context == AccountState.ResourceContext) await accountSession.LogoutAsync();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException
            or TimeoutException or OperationCanceledException)
        {
            // A missing snapshot displays 待核实 and leaves a manual retry available.
        }
        finally
        {
            readingResources = loadingBoat = loadingEvents = false;
            if (!accountUiClosed)
            {
                if (requestedStamp != VisibleRoutineCatalog.Stamp(RoutineNow))
                {
                    RefreshRotation();
                    SchedulePageSync();
                }
                RefreshAccountIndicators();
                if (page == "account" || IsInventoryReadbackPage) RenderPage();
            }
        }
    }

    private async Task RefreshPageOrUnlockAsync()
    {
        if (EffectiveRecoveryState() == "entered")
        {
            await DisconnectAndReloginFromRecoveryAsync();
            return;
        }
        if (!CanManualSyncResources) return;
        if (RecoveryBlockingActions)
        {
            var synced = await ReadGameResourcesAsync(refresh: true, quiet: false);
            if (accountUiClosed || synced is null || RecoveryBlockingActions) return;
        }
        await ReadPageStatusAsync(force: true);
    }

    private Grid LiveStatusActions(out Action update)
    {
        var actions = new Grid { VerticalAlignment = VerticalAlignment.Center };
        var login = Button("前往登录", () => Go("account"));
        login.Style = Resource<Style>("AccentTintButton");
        login.Margin = new(0);
        actions.Children.Add(login);
        var refresh = Button("刷新状态", () => _ = RefreshPageOrUnlockAsync());
        refresh.Style = Resource<Style>("AccentTintButton");
        refresh.VerticalAlignment = VerticalAlignment.Center;
        refresh.Margin = new(0);
        actions.Children.Add(refresh);
        update = () =>
        {
            bool offline = AccountState.ResourceContext == null;
            var recovery = EffectiveRecoveryState();
            bool entered = !offline && recovery == "entered";
            bool locked = !offline && recovery == "sync-required";
            login.Visibility = offline ? Visibility.Visible : Visibility.Collapsed;
            refresh.Visibility = offline ? Visibility.Collapsed : Visibility.Visible;
            refresh.Content = entered ? "断开并重登" : locked ? "同步并解锁" : "刷新状态";
            refresh.IsEnabled = entered
                ? captureDirectory == null && !materialTrialActive && !readingResources && !AccountState.Busy
                : locked ? CanManualSyncResources : CanSyncResources;
            refresh.ToolTip = entered
                ? "上次副本尚未完成结算，断开连接后请在账号页重新登录核对。"
                : locked ? "同步当前存档资源以核对上次运行结果，并恢复操作。" : null;
        };
        return actions;
    }

    private static string SetLivePill(Border badge, string text, string state)
    {
        var (fill, ink) = state switch
        {
            "completed" or "active" => ("SuccessTintBrush", "SuccessBrush"),
            "available" => ("TintBrush", "AccentBrush"),
            "locked" => ("ElevatedBrush", "ErrorBrush"),
            _ => ("ElevatedBrush", "MutedBrush")
        };
        var label = (TextBlock)badge.Child;
        label.Text = text;
        label.SetResourceReference(TextBlock.ForegroundProperty, ink);
        badge.SetResourceReference(Border.BackgroundProperty, fill);
        return ink;
    }

    private Border TimeBoatHero()
    {
        var layout = Columns(new GridLength(52), new GridLength(1, GridUnitType.Star), GridLength.Auto);
        var icon = new System.Windows.Shapes.Path
        {
            Style = Resource<Style>("Glyph"), Width = 20, Height = 20,
            Data = Geometry.Parse("M12 3V14 M12 3L20 12H12 M9 6L4 12H9 M2 15H22L18 20H6Z")
        };
        icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "AccentBrush");
        var stamp = new Border { Width = 38, Height = 38, CornerRadius = new(8), Child = icon, HorizontalAlignment = HorizontalAlignment.Left };
        stamp.SetResourceReference(Border.BackgroundProperty, "TintBrush");
        Add(layout, stamp, 0);
        var intro = new StackPanel { Margin = new(0, 0, 12, 0) };
        var heading = new WrapPanel();
        heading.Children.Add(Text("时光之舟 · 实时状态", 15, true));
        var badge = Pill(Text("", 11, true));
        badge.Margin = new(10, 0, 0, 0);
        heading.Children.Add(badge);
        intro.Children.Add(heading);
        var hint = HelpText("");
        hint.Margin = new(0, 4, 0, 0);
        intro.Children.Add(hint);
        Add(layout, intro, 1);
        Add(layout, LiveStatusActions(out var updateActions), 2);
        refreshPageActions = () =>
        {
            updateActions();
            var (title, state, detail) = timeBoatStatus switch
            {
                _ when AccountState.ResourceContext == null => ("未连接", "unknown", "登录后可查看当前存档的今日剩余重置次数与开放状态。"),
                _ when materialTrialActive => ("执行中", "available", "当前有任务正在执行，完成后将自动更新状态。"),
                _ when EffectiveRecoveryState() == "entered" => ("需重连", "locked", "上次副本尚未完成结算，请点击右侧「断开并重登」核对结果。"),
                _ when EffectiveRecoveryState() == "sync-required" => ("待同步", "locked", "上次运行结果待核实，请点击右侧「同步并解锁」核对存档状态后再继续。"),
                _ when loadingBoat => ("同步中", "available", "正在向服务器读取时光之舟状态…"),
                { Open: false } => ("今日未开放", "closed", "时光之舟仅在每周五、周六、周日开放（北京时间），当前非开放日不可重置。"),
                { Remaining: > 0 } s => ($"剩余 {s.Remaining} / {s.Total} 次", "active", $"开放中 · 今日已重置 {s.Used} 项，还可重置 {s.Remaining} 项。"),
                { } s => ("今日已用完", "closed", $"今日 {s.Total} 次重置额度已全部用完，下次开放日将自动恢复。"),
                _ => ("待核实", "unknown", "状态暂未核实，可点击右侧重新读取。")
            };
            SetLivePill(badge, title, state);
            hint.Text = detail;
        };
        var hero = HeroCard(layout, new(18, 13, 18, 13));
        hero.Margin = new(0, 0, 0, 12);
        return hero;
    }

}
