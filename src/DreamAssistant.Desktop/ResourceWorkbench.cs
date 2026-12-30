using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private GameResourceReadback? resourceReadback;
    private GameResourceContext? shownResourceContext;
    private TextBlock? monitorBalances;
    private bool readingResources;
    private static readonly string[] BalanceKeys = ["souls", "stamina", "points"];
    private DateTimeOffset lastResourceAttempt;
    private bool resourceAttemptFailed;
    private event Action? ResourceDetailsChanged;
    private bool CanSyncResources => captureDirectory == null && CanReadInventory && !RecoveryBlockingActions;
    private bool CanManualSyncResources => captureDirectory == null && CanReadInventory && accountAdapter.BackendRecoveryState != "entered";

    private void InvalidateResourceReadback()
    {
        var context = AccountState.ResourceContext;
        if (shownResourceContext == context) return;
        shownResourceContext = context;
        resourceReadback = null;
        lastResourceAttempt = default;
        resourceAttemptFailed = false;
        if (!materialTrialActive) materialTrialNeedsReconnect = false;
        InvalidateLiveStatus();
        SchedulePageSync();
    }

    private bool IsResourceSnapshotStale(TimeSpan? maxAge = null)
    {
        var snapshot = AccountState;
        if (snapshot.Resources is not { } resources || resources.Context != snapshot.ResourceContext) return true;
        var now = DateTimeOffset.UtcNow;
        if (resourceReadback != null && new RoutineMoment(resourceReadback.ObservedAt).Day != RoutineNow.Day) return true;
        var age = maxAge ?? TimeSpan.FromMinutes(2);
        return BalanceKeys.Any(key => !resources.Observations.TryGetValue(key, out var value) || now - value.ObservedAt > age);
    }

    private bool ResourceSyncCoolingDown(DateTimeOffset now) =>
        now - lastResourceAttempt < TimeSpan.FromSeconds(resourceAttemptFailed ? 120 : 60);

    private async Task EnsureFreshResourcesAsync(string reason, bool force = false)
    {
        if (!CanSyncResources) return;
        InvalidateResourceReadback();
        if (!force && (!IsResourceSnapshotStale() || ResourceSyncCoolingDown(DateTimeOffset.UtcNow))) return;
        System.Diagnostics.Debug.WriteLine($"Resource sync: {reason}");
        await ReadGameResourcesAsync(refresh: true, quiet: true);
    }
    private string ResourceValue(string key)
    {
        var resources = AccountState.Resources;
        if (resources is null || !resources.Observations.TryGetValue(key, out var value)) return "未读取";
        return value.Available.ToString("N0", CultureInfo.CurrentCulture) +
            (DateTimeOffset.UtcNow - value.ObservedAt > TimeSpan.FromMinutes(2) ? "（已过期）" : "");
    }
    private void OpenResources(object sender, RoutedEventArgs e) => ShowResourceDetails();

    private void RefreshResourceIndicators()
    {
        InvalidateResourceReadback();
        void SetBalance(Run run, string key)
        {
            run.Text = AccountState.Resources?.Observations.TryGetValue(key, out var value) == true
                ? value.Available.ToString("N0", CultureInfo.CurrentCulture) : "—";
            run.SetResourceReference(Run.ForegroundProperty, run.Text == "—" ? "DimBrush" : "AccentBrush");
        }
        SetBalance(SoulValue, "souls");
        SetBalance(StaminaValue, "stamina");
        SetBalance(PointValue, "points");
        var hint = AccountState.ResourceContext != null && IsResourceSnapshotStale()
            ? "部分数值已超过 2 分钟，点击查看可立即自动复核同步" : "查看资源详情";
        ResourcePill.ToolTip = $"灵魂 {ResourceValue("souls")} · 体力 {ResourceValue("stamina")} · 点券 {ResourceValue("points")}\n{hint}";
        ResourceDetailsChanged?.Invoke();
        if (monitorBalances is null) return;
        monitorBalances.Text = "灵魂数    " + ResourceValue("souls") + "\n体力值    " + ResourceValue("stamina") +
            "\n点券余额  " + ResourceValue("points");
    }
    private async Task<GameResourceReadback?> ReadGameResourcesAsync(bool refresh, bool quiet = false)
    {
        if (captureDirectory != null || accountUiClosed || readingResources || AccountState.ResourceContext is not { } context ||
            AccountState.Account is not { } account) return null;
        InvalidateResourceReadback();
        readingResources = true;
        bool success = false;
        try
        {
            RefreshMaterialIndicators();
            ResourceDetailsChanged?.Invoke();
            if (refresh && !quiet) LogLocal("正在同步当前存档资源，请稍候…");
            if (page == "account" || IsInventoryReadbackPage) RenderPage();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            var result = await accountAdapter.ReadResourcesAsync(account, context.Save, refresh, timeout.Token);
            if (accountUiClosed || AccountState.ResourceContext != context) return null;
            if (result.Save != context.Save || !accountSession.TryUpdateResources(context, result.Values)) return null;
            resourceReadback = result;
            RefreshRotation();
            success = !IsResourceSnapshotStale();
            if (success && refresh && !quiet) ShowToast("状态已同步", "success");
            if (refresh && !materialTrialActive && success && accountAdapter.BackendRecoveryState == "idle")
                materialTrialNeedsReconnect = false;
            if (!quiet) LogLocal($"已读取当前存档资源：{result.Values.Count(v=>v.Key is "souls" or "stamina" or "points")} 项余额、{result.Quotas.Count(q => q.UsageRecorded)} 条副本次数记录。");
            return result;
        }
        catch (GameAccountSessionExpiredException)
        {
            if (!accountUiClosed && AccountState.ResourceContext == context)
            {
                await accountSession.LogoutAsync();
                LogLocal("同步未完成：游戏会话已失效，请重新登录。", true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException or System.IO.InvalidDataException or TimeoutException or OperationCanceledException)
        {
            if (!accountUiClosed && AccountState.ResourceContext == context)
            {
                // Keep the last successful observation with its original time.
                // Account invalidation still clears it if the connection is lost.
                var code = accountAdapter.DiagnosticsSnapshot.Code;
                if (code is OfficialGameConnectionCode.ServerMaintenance or OfficialGameConnectionCode.EntryClientVersionRejected
                    or OfficialGameConnectionCode.EntryVersionUnavailable or OfficialGameConnectionCode.NetworkUnavailable
                    or OfficialGameConnectionCode.TimedOut)
                    LogLocal("资源同步未完成。" + OfficialGameAccountAdapter.ConnectionHint(code),
                        code == OfficialGameConnectionCode.ServerMaintenance ? OutputTone.Review : OutputTone.Error);
                else LogLocal("资源同步失败，请查看「登录诊断」。", true);
            }
        }
        finally
        {
            if (refresh && AccountState.ResourceContext == context)
            {
                lastResourceAttempt = DateTimeOffset.UtcNow;
                resourceAttemptFailed = !success;
            }
            readingResources = false;
            if (!accountUiClosed)
            {
                RefreshAccountIndicators(); WriteConnectionDiagnostic();
                if (page == "account" || IsInventoryReadbackPage) RenderPage();
            }
        }
        return null;
    }
    private void ShowResourceDetails()
    {
        var dialog = new AppDialog(this, "资源状态", 720);
        var balances = Text("", 14, true);
        dialog.Body.Children.Add(balances);
        var stamina = Text("", 13);
        stamina.Margin = new Thickness(0, 10, 0, 12); dialog.Body.Children.Add(stamina);
        var note = Text("", 11, false, "MutedBrush");
        note.Margin = new Thickness(0, 0, 0, 15); dialog.Body.Children.Add(note);
        var search = new TextBox { Tag = "搜索副本名称或分类", Margin = new Thickness(0, 0, 0, 12) }; dialog.Body.Children.Add(search);
        UiProps.SetIconData(search, UiProps.Search);
        var references = new CheckBox { Content = "也显示次数未读取的副本", Margin = new Thickness(0, 0, 0, 12) };
        dialog.Body.Children.Add(references);
        var rows = new StackPanel();
        void Populate()
        {
            rows.Children.Clear();
            var visible = (resourceReadback?.Quotas ?? []).Where(q => q.Limit != 999 && (q.UsageRecorded || references.IsChecked == true))
                .Where(q => string.IsNullOrWhiteSpace(search.Text) || (q.Name + q.Family).Contains(search.Text, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(q => q.UsageRecorded).ThenBy(q => q.GameId).ToList();
            foreach (var quota in visible)
            {
                var row = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
                var title = Text(quota.Name + " · " + quota.Family, 12);
                var shared = (resourceReadback?.Quotas ?? []).Where(q => q.PoolId == quota.PoolId && q.GameId != quota.GameId).Select(q => q.Name).Distinct().ToList();
                title.ToolTip = "副本编号：" + quota.GameId + "\n" + (shared.Count == 0 ? "配置中单独计次" : "配置中与以下副本共用次数：" + string.Join("、", shared)); Add(row, title, 0);
                var period = quota.Period == "daily" ? "日" : "周";
                Add(row, Text(quota.UsageRecorded ? $"预计剩余 {quota.Remaining} / {quota.Limit} · 每{period}" :
                    $"每{period}上限 {quota.Limit} 次 · 剩余次数未读取", 12, true), 1);
                var card = Card(row, new Thickness(10)); card.Margin = new Thickness(0, 0, 0, 6); rows.Children.Add(card);
            }
            if (visible.Count == 0) rows.Children.Add(Text("没有符合条件的副本次数记录。", 12, false, "MutedBrush"));
        }
        search.TextChanged += (_, _) => Populate(); references.Checked += (_, _) => Populate(); references.Unchecked += (_, _) => Populate();
        var scroll = Scroll(rows); scroll.MaxHeight = 300; dialog.Body.Children.Add(scroll);
        var sync = Button("重新同步", () =>
        {
            if (CanManualSyncResources) _ = ReadGameResourcesAsync(true, quiet: false);
        });
        sync.Style = Resource<Style>("AccentTintButton");
        sync.Margin = new(0);
        dialog.Actions.Children.Add(sync);
        dialog.AddAction("关闭", DialogChoice.Cancel);
        GameResourceReadback? displayed = null;
        void UpdateDetails()
        {
            balances.Text = "灵魂数：" + ResourceValue("souls") + "    点券：" + ResourceValue("points");
            stamina.Text = "体力值：" + ResourceValue("stamina");
            note.Text = resourceReadback is null ? "进入存档后可查看余额和副本次数。" :
                $"读取时间：{resourceReadback.ObservedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}\n副本剩余次数根据当前存档记录和挑战上限估算。";
            var recovery = EffectiveRecoveryState();
            if (recovery == "entered") note.Text += "\n上次副本尚未完成结算，请关闭此窗口后点击「断开并重登」核对结果。";
            else if (recovery == "sync-required") note.Text += "\n上次运行结果待核实，请点击下方「重新同步」核对后再继续。";
            else if (resourceAttemptFailed && !readingResources) note.Text += "\n同步未完成，请稍后重试。";
            sync.IsEnabled = CanManualSyncResources;
            sync.Content = readingResources ? "同步中…" : "重新同步";
            if (!ReferenceEquals(displayed, resourceReadback) || rows.Children.Count == 0) Populate();
            displayed = resourceReadback;
        }
        UpdateDetails();
        ResourceDetailsChanged += UpdateDetails;
        dialog.Loaded += async (_, _) =>
        {
            if (IsResourceSnapshotStale()) await EnsureFreshResourcesAsync("resource-dialog");
        };
        try { dialog.ShowDialog(); }
        finally { ResourceDetailsChanged -= UpdateDetails; }
    }
}
