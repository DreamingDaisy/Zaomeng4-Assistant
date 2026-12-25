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
    private DateTimeOffset eventsSyncedAt;
    private bool loadingBoat, loadingEvents;
    private bool pageSyncPending, pageSyncQueued;
    private bool OnTimeBoatPage => page == "routine" && routineGroup == "次数重置";

    private void InvalidateLiveStatus()
    {
        timeBoatStatus = null;
        currentEventsStatus = null;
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
            finally
            {
                pageSyncQueued = false;
                TrySchedulePageSync();
            }
        });
    }

    private async Task ReadPageStatusAsync(bool force = false)
    {
        bool boat = OnTimeBoatPage;
        if (!boat && page != "events" || !CanSyncResources ||
            AccountState.ResourceContext is not { } context || AccountState.Account is not { } account) return;
        if (!force && (boat ? timeBoatStatus != null : currentEventsStatus != null)) return;
        readingResources = true;
        loadingBoat = boat;
        loadingEvents = !boat;
        if (boat) timeBoatStatus = null;
        else currentEventsStatus = null;
        RefreshMaterialIndicators();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            if (boat)
            {
                var status = await accountAdapter.ReadTimeBoatStatusAsync(account, context.Save, timeout.Token);
                if (!accountUiClosed && context == AccountState.ResourceContext) timeBoatStatus = status;
            }
            else
            {
                var rows = await accountAdapter.ReadCurrentEventsStatusAsync(account, context.Save, timeout.Token);
                if (accountUiClosed || context != AccountState.ResourceContext) return;
                currentEventsStatus = rows.ToDictionary(row => row.Id);
                eventsSyncedAt = DateTimeOffset.Now;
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
                RefreshAccountIndicators();
                if (page == "account" || IsInventoryReadbackPage) RenderPage();
            }
        }
    }

    private Grid LiveStatusActions(out Action update)
    {
        var actions = new Grid { VerticalAlignment = VerticalAlignment.Center };
        var login = Button("前往登录", () => Go("account"));
        login.Style = Resource<Style>("AccentTintButton");
        login.Margin = new(0);
        actions.Children.Add(login);
        var refresh = Button("刷新状态", () => _ = ReadPageStatusAsync(force: true));
        refresh.Style = Resource<Style>("AccentTintButton");
        refresh.VerticalAlignment = VerticalAlignment.Center;
        refresh.Margin = new(0);
        actions.Children.Add(refresh);
        update = () =>
        {
            bool offline = AccountState.ResourceContext == null;
            login.Visibility = offline ? Visibility.Visible : Visibility.Collapsed;
            refresh.Visibility = offline ? Visibility.Collapsed : Visibility.Visible;
            refresh.IsEnabled = CanSyncResources;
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
