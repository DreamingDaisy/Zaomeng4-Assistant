using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private bool materialTrialActive, materialStopRequested, materialTrialNeedsReconnect;
    private MaterialRunRecord? materialRun;
    private GameResourceContext? materialLastContext;
    private Button? materialStopButton, materialStartButton;
    private string materialStage = "";
    private DungeonPlanRunner? planRunner;
    private DungeonExecutionRecord? executionRun;
    private MaterialRunJournal MaterialJournal => new(store.DirectoryPath);
    private DungeonExecutionJournal ExecutionJournal => new(store.DirectoryPath);
    private void RequestExecutionStop()
    {
        materialStopRequested = true; planRunner?.RequestStop();
        LogLocal("正在停止，当前操作完成后将结束。");
    }
    private void BuildMaterialMonitorControls(StackPanel parent)
    {
        materialStopButton = Button("停止运行", RequestExecutionStop);
        materialStopButton.Visibility = Visibility.Collapsed;
        materialStopButton.Margin = new Thickness(0);
        materialStopButton.Padding = new Thickness(8, 5, 8, 5);
        materialStopButton.FontSize = 12;
        materialStopButton.SetResourceReference(Control.BackgroundProperty, "ErrorTintBrush");
        materialStopButton.SetResourceReference(Control.ForegroundProperty, "ErrorBrush");
        parent.Children.Add(materialStopButton);
    }
    private string EffectiveRecoveryState()
    {
        if (materialTrialActive) return "active";
        if (AccountState.ResourceContext is null) return "idle";
        var backend = accountAdapter.BackendRecoveryState;
        if (backend == "entered") return "entered";
        if (backend is "trial-uncertain" or "daily-uncertain" || materialTrialNeedsReconnect) return "sync-required";
        return "idle";
    }

    private bool RecoveryBlockingActions => EffectiveRecoveryState() is "entered" or "sync-required";

    private async Task DisconnectAndReloginFromRecoveryAsync()
    {
        if (captureDirectory != null || accountUiClosed || materialTrialActive || readingResources || AccountState.Busy) return;
        await accountSession.LogoutAsync();
        if (accountUiClosed) return;
        materialTrialNeedsReconnect = false;
        LogLocal("已断开未结算会话，请在「账号存档」重新登录并核对上次结果。", true);
        Go("account");
    }

    private void RefreshRecoveryBanner()
    {
        if (RecoveryBanner is null || RecoveryBannerText is null || RecoveryBannerAction is null) return;
        var recovery = EffectiveRecoveryState();
        if (recovery is not ("entered" or "sync-required") || AccountState.ResourceContext is null)
        {
            RecoveryBanner.Visibility = Visibility.Collapsed;
            return;
        }
        bool entered = recovery == "entered";
        RecoveryBanner.Visibility = Visibility.Visible;
        RecoveryBannerText.Text = entered
            ? "上次副本尚未完成结算，当前无法自动同步；请断开连接并重新登录核对结果。"
            : "上次运行结果待核实，部分操作已暂停；请先同步存档资源核对状态。";
        RecoveryBannerAction.Content = entered ? "断开并重登" : "同步并解锁";
        RecoveryBannerAction.IsEnabled = entered
            ? captureDirectory == null && !materialTrialActive && !readingResources && !AccountState.Busy
            : CanManualSyncResources;
    }

    private string? PlanBusyReason() => readOnlyUseBuild ? "本版本提供背包查看和本地工具。" :
        materialTrialActive || readingResources || AccountState.Busy ? "当前正在执行或同步，请等待。" : null;
    private string? CurrentPlanBlocker(RoutinePlan plan)
    {
        if (PlanBusyReason() is {} busy) return busy;
        var now = RoutineNow;
        var current = VisibleRoutineCatalog.InSeason(plan, now);
        if (!current.Tasks.Any(t => t.Enabled) && plan.Tasks.FirstOrDefault(t => t.Enabled) is { } inactive &&
            VisibleRoutineCatalog.InactiveReason(inactive, now) is { } closed) return closed;
        if (current.Tasks.FirstOrDefault(t => t.Enabled && HasInputErrors(t)) is { } invalid)
            return $"请修正「{CostLabel(invalid)}」的标红参数。";
        if (DailyExecutionCatalog.PlanBlocker(current, now) is { } reason) return reason;
        return PlanSessionReason() ?? EligibilityBlocker(current);
    }
    private string? PlanSessionReason()
    {
        if (AccountState.ResourceContext is null || AccountState.Account is null) return "请先登录并进入目标存档。";
        return EffectiveRecoveryState() switch
        {
            "entered" => "上次副本尚未完成结算，请先点击「断开并重登」核对结果。",
            "sync-required" => "上次运行结果待核实，请先点击「同步并解锁」或在账号页同步存档资源。",
            _ => null
        };
    }
    private Action? refreshPageActions;
    private void RefreshMaterialIndicators()
    {
        RefreshRecoveryBanner();
        RefreshMonitorDrawer();
        RefreshInventoryAccess();
        refreshPageActions?.Invoke();
        TrySchedulePageSync();
        if (materialStartButton is not null) RefreshFarmingStart(materialStartButton);
        if (StartPlanButton is not null)
        {
            var blocker = CurrentPlanBlocker(Plan);
            StartPlanButton.IsEnabled = blocker is null;
            StartPlanButton.ToolTip = blocker ?? "按方案顺序执行已勾选的日常和副本任务。";
        }
        if (materialStopButton is not null)
        {
            materialStopButton.Visibility = materialTrialActive ? Visibility.Visible : Visibility.Collapsed;
            materialStopButton.IsEnabled = materialTrialActive && !materialStopRequested;
            materialStopButton.Content = materialStopRequested ? "正在停止 · 等待当前轮" : "停止运行";
        }
        if (executionRun is null || materialLastContext != AccountState.ResourceContext) return;
        var run=executionRun;
        if (monitorStage is not null) monitorStage.Text = materialStopRequested && materialTrialActive ? "正在停止 · "+ExecutionPresentation.Progress(run) : ExecutionPresentation.Progress(run);
        if (monitorIdentity is not null) monitorIdentity.Text=MonitorOwner(AccountState);
        FooterSummary.Text = materialTrialActive ? state.ActiveProfile.Name+"  /  "+run.Name : $"{state.ActiveProfile.Name}  /  {Plan.Name}  ·  已选 {SelectedPlanCount} 项";
        FooterStatus.Text = materialTrialActive ? $"正在执行 · 第 {run.TaskIndex+1} / {run.Tasks.Count} 项" : materialStage;
    }
    // A draft has no plan checkbox. Preview and start the same one-off selection
    // without changing the saved draft or the user's enabled plan tasks.
    private static RoutinePlan FarmingPlan(TaskInstance source)
    {
        var task = source.Copy();
        task.Enabled = true;
        return new RoutinePlan { Name = "副本刷取", Tasks = [task] };
    }
    private void RefreshFarmingStart(Button start)
    {
        var plan = FarmingPlan(Draft());
        var blocker = HasInputErrors(Draft()) ? "请修正当前关卡标红的参数。" : CurrentPlanBlocker(plan);
        start.IsEnabled = AccountState.SelectedSave is not null && blocker is null;
        start.ToolTip = blocker ?? "按当前地图、次数和间隔执行。";
    }
    private Task StartMaterialTrialAsync(TaskInstance source) => StartDungeonPlanAsync(FarmingPlan(source));
    private async void StartPlanClicked(object sender,RoutedEventArgs e) => await StartDungeonPlanAsync(Plan);
    private string? EligibilityBlocker(RoutinePlan plan,Action<TaskInstance,string>? report=null)
    {
        var resolver = Badges;
        string? firstDeferred = null, firstBlocked=null;
        List<(TaskInstance Task,string Reason)>? deferred=report==null ? null : [];
        bool runnable = false;
        ExecutableDungeon? lastStage = null;
        HashSet<int>? projectedPassed = resolver.Data?.PassedMapIds is { } basePassed ? [.. basePassed] : null;
        foreach (var task in plan.Tasks.Where(t => t.Enabled && !DailyExecutionCatalog.IsLocalSurvival(t)))
        {
            var effectiveResolver = projectedPassed != null && resolver.Data != null
                ? resolver with { Data = resolver.Data with { PassedMapIds = projectedPassed } }
                : resolver;
            var badge = effectiveResolver.Resolve(task);
            if (badge?.Blocker is { } reason)
            {
                var map = DungeonExecutionCatalog.Find(task);
                // Only defer verified entry conditions when another enabled task can
                // run. Do not project an unlock from a stage that would be skipped.
                if (badge.Tone == "locked" && map != null &&
                    DungeonRoundPermit.MaySkipBlockedEntry(map, task.Settings) &&
                    DungeonRoundPermit.EntryBlocker(map.MapId, effectiveResolver.Data, DateTimeOffset.UtcNow) is { Status: "blocked" })
                {
                    firstDeferred ??= $"{map.Name} · {reason}";
                    deferred?.Add((task,reason));
                    continue;
                }
                bool shortcut=map != null && lastStage != null && plan.Name.StartsWith("一键通关 · ", StringComparison.Ordinal);
                string message=shortcut ? $"第 {map!.MapId} 关「{map.Name}」无法进入，{reason}。可将结束关卡改为第 {lastStage!.MapId} 关「{lastStage.Name}」。"
                    : $"{map?.Name ?? TaskLabel(task)} · {reason}";
                if(report==null)return message;
                firstBlocked??=message;
                report(task,shortcut ? message : reason);
                continue;
            }
            runnable = true;
            // Sequential mainline clearing unlocks the next mainline stage at runtime;
            // each subsequent stage is still re-checked against live save state in preflight.
            if (projectedPassed != null && task.Kind == "dungeon" && !task.Settings.DoNotClear &&
                DungeonExecutionCatalog.Find(task) is { SpecialEntranceId: 0, ExecutionCategory: "standard", MapId: >= 1 and <= 66 } stage)
            {
                lastStage = stage;
                projectedPassed.Add(stage.MapId);
                foreach (int next in stage.ContinuationMaps ?? []) projectedPassed.Add(next);
            }
        }
        if(!runnable && deferred!=null)
            foreach(var item in deferred) report!(item.Task,item.Reason);
        return firstBlocked ?? (runnable ? null : firstDeferred);
    }

    private bool CheckPlanInputs(RoutinePlan plan)
    {
        if (validator.Validate(plan).FirstOrDefault() is not { } issue) return true;
        string label = plan.Name;
        for(int i=0;i<plan.Tasks.Count;i++)
            if(issue.Path.StartsWith($"tasks[{i}]",StringComparison.Ordinal)) { label=CostLabel(plan.Tasks[i]);break; }
        Notice($"「{label}」{issue.Message}");
        return false;
    }

    private string CostLabel(TaskInstance task) => task.Kind == "dungeon"
        ? DungeonExecutionCatalog.Find(task)?.Name ?? TaskLabel(task) : TaskLabel(task);

    private async Task<QuickCompletion?> StartDungeonPlanAsync(RoutinePlan plan,QuickOrigin? source=null, string? confirmedCosts=null)
    {
        if (captureDirectory is not null || !EditsValid()) return null;
        var fullPlan = plan;
        plan = VisibleRoutineCatalog.InSeason(fullPlan, RoutineNow);
        plan.Tasks.RemoveAll(t => !t.Enabled);
        if (CurrentPlanBlocker(fullPlan) is { } blocker) { AppDialog.ShowMessage(this,"暂时无法启动",blocker);return null; }
        if (!CheckPlanInputs(plan)) return null;
        var context=AccountState.ResourceContext!;var account=AccountState.Account!;
        var costs = PlanSafety.Preview(plan, CostLabel, KnownDiceStock);
        if (costs != null && costs != confirmedCosts)
        {
            var profile = state.ActiveProfile;
            var selected = plan.Tasks.Where(t => t.Enabled).Select(t => t.InstanceId).ToArray();
            var review = AppDialog.Review(this, "确认消耗与存档变更",
                $"本地档案 {profile.Name} · {IdentityLabel(account.DisplayName)} · {IdentityLabel(AccountState.SelectedSave?.CharacterName)}\n" +
                $"{plan.Name} · 本次启用 {selected.Length} 项，可能另耗体力和挑战次数。\n\n" + costs,
                "确认执行");
            review.ShowDialog();
            if (review.Choice != DialogChoice.Primary) return null;
            plan = VisibleRoutineCatalog.InSeason(fullPlan, RoutineNow);
            plan.Tasks.RemoveAll(t => !t.Enabled);
            if (!CheckPlanInputs(plan)) return null;
            if (context != AccountState.ResourceContext || !ReferenceEquals(profile, state.ActiveProfile) ||
                !selected.SequenceEqual(plan.Tasks.Where(t => t.Enabled).Select(t => t.InstanceId)) ||
                costs != PlanSafety.Preview(plan, CostLabel, KnownDiceStock))
            { Notice("存档、活动档期或费用已变化，请重新确认。"); return null; }
            if (CurrentPlanBlocker(plan) is { } changed)
            { Notice(changed); return null; }
        }
        materialLastContext=context;materialTrialActive=true;materialStopRequested=false;
        try
        {
            RefreshMaterialIndicators();
            inventoryRefreshNeeded = inventoryReadback is not null;
            inventoryMessage = null;
            if (IsInventoryReadbackPage) RenderPage();
            var stages=new DungeonOutput();var rewards=new TaskRewardTracker();var outputSteps=new HashSet<Guid>();
            bool multiTask=plan.Tasks.Count(t=>t.Enabled && !DailyExecutionCatalog.IsLocalSurvival(t))>1;
            // Capture once at launch. All journal updates, including interrupted runs, keep the same save.
            var runScope=QuestReceipt.Scope(context.Save);
            planRunner=new(new LiveDungeonBackend(accountAdapter,account,context.Save,() => AccountState.ResourceContext==context,() => RoutineNow, result => { resourceReadback=result;shownResourceContext=context;accountSession.TryUpdateResources(context,result.Values);RefreshResourceIndicators(); },multiTask),
                record => {
                    MaterialJournal.Write(record);
                    materialRun=record;
                    if(stages.Observe(record) is {} line)LogLocal(line.Text,line.Tone);
                },record=>ExecutionJournal.Write(record with { QuickSource=source,QuestScope=runScope }),dailyBackend:new LiveDailyBackend(accountAdapter,account,context.Save,()=>AccountState.ResourceContext==context,(flow,step,id,ct)=>ForumSignInWindow.RunAsync(this,BrowserFolder,flow,step,id,ct)),clock:()=>RoutineNow);
            planRunner.Changed += run =>
            {
                executionRun=run;materialStage=run.Stage;
                var active=run.Tasks[run.TaskIndex];
                if (active.DailySteps?.LastOrDefault() is {Status:not "pending"} latest && outputSteps.Add(latest.RunId))
                    AppendOutput($"{active.Name} · 第 {active.Attempts}/{active.Planned} 步 · "+ExecutionPresentation.StepLine(latest),
                        ExecutionPresentation.StepTone(latest));
                if(active.Kind=="dungeon" && stages.Summary(run) is {} recap)
                    LogLocal(recap.Text,recap.Tone);
                if(rewards.Observe(run) is {} summary)
                    LogLocal(summary.Text,summary.Tone);
                RefreshMaterialIndicators();
            };
            LogLocal($"开始执行：{plan.Name}，共 {plan.Tasks.Count(t=>t.Enabled)} 项任务。");
            var result=await planRunner.RunAsync(plan);
            // A standalone preflight already emitted the same reason in the
            // task summary. Keep the batch recap for queues and quick ranges.
            if(result.Tasks.Count>1 || source?.Slot is 0 or -1 ||
                (result.Reason!=null && result.Tasks[0].Status!="not-started"))
            {
                var counts=ExecutionPresentation.CheckedSteps(result) ?? $"确认 {result.Confirmed} / 尝试 {result.Attempts}";
                LogLocal($"{result.Name} · {ExecutionPresentation.Progress(result)} · {counts} · {QuickCompletion.Duration(result)}。"+(result.Reason??""),ExecutionPresentation.RunTone(result));
            }
            GameResourceReadback? final = null;
            bool backendDirty = accountAdapter.BackendRecoveryState != "idle";
            bool uncertainResult = result.Status == "uncertain" || result.Tasks.Any(task => task.Status == "uncertain");
            if (!accountUiClosed && AccountState.ResourceContext == context)
            {
                if (result.Attempts == 0 && !backendDirty && !uncertainResult)
                {
                    // Clean preflight block before any gameplay submission; never lock out the session.
                    materialTrialNeedsReconnect = false;
                    if (result.Status is "rejected" or "stopped" && !string.IsNullOrWhiteSpace(result.Reason))
                        ShowToast(result.Reason, ExecutionPresentation.RunTone(result)==OutputTone.Error ? "error" : "info");
                }
                else if (result.EndedAt is {} end && !uncertainResult && !backendDirty)
                {
                    // Preflight observations can be recent but still predate the last settlement.
                    bool observedAfterRun = shownResourceContext == context && resourceReadback?.Save == context.Save &&
                        resourceReadback.ObservedAt.ToUnixTimeMilliseconds() >= end.ToUnixTimeMilliseconds();
                    bool refreshed = !observedAfterRun || IsResourceSnapshotStale(TimeSpan.FromSeconds(15));
                    final = refreshed ? await ReadGameResourcesAsync(true, quiet: true) : resourceReadback;
                    bool verifiedPostRun = AccountState.ResourceContext == context && final?.Save == context.Save &&
                        accountAdapter.BackendRecoveryState == "idle" &&
                        (refreshed || final.ObservedAt.ToUnixTimeMilliseconds() >= end.ToUnixTimeMilliseconds());
                    materialTrialNeedsReconnect = !verifiedPostRun;
                }
                else
                {
                    materialTrialNeedsReconnect = true;
                    ShowToast(accountAdapter.BackendRecoveryState == "entered"
                        ? "上次副本尚未完成结算，请点击「断开并重登」核对后再继续。"
                        : result.Reason ?? "本次运行结果待核实，请点击「同步并解锁」核对后再继续。", "error");
                }
            }
            return new(result,final);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            if (AccountState.ResourceContext == context && (executionRun is { Attempts: > 0 } || accountAdapter.BackendRecoveryState != "idle"))
                materialTrialNeedsReconnect = true;
            LogLocal("执行已停止，运行记录未能完整保存；请核对本次结果。",true);
            return null;
        }
        finally
        {
            InvalidateLiveStatus();
            materialTrialActive=false;planRunner=null;
            if (!accountUiClosed)
            {
                RefreshMonitor();
                RefreshMaterialIndicators();
                if (page == "events") SchedulePageSync();
                if (IsInventoryReadbackPage || page is ("farming" or "account" or "history" or "daily" or "routine")) RenderPage();
            }
        }
    }
    private sealed class LiveDailyBackend(OfficialGameAccountAdapter adapter,GameAccountIdentity account,GameSaveKey save,Func<bool> current,Func<DailyWorkflow,int,Guid,CancellationToken,Task<DailyStepReply>> forum):IDailyStepBackend
    {
        private bool isForum;
        public async Task<bool> RefreshSameSaveAsync(CancellationToken token)
        {
            if(!current() || isForum)return false;
            var fresh=await adapter.ReadResourcesAsync(account,save,true,token);
            return current() && fresh.Save==save;
        }
        public async Task<DailyWorkflow> PrepareAsync(TaskInstance task,Guid executionId,CancellationToken token)
        {
            if(!current())throw new InvalidOperationException("存档已改变，停止执行。");
            isForum=DailyExecutionCatalog.Definition(task)?.Operation=="forum";
            var flow=DailyExecutionCatalog.IsPrepared(task)?await adapter.PrepareDailyAsync(account,save,task,executionId,token):DailyExecutionCatalog.Find(task)!;
            if(!current())throw new InvalidOperationException("存档已改变，停止执行。");return flow;
        }
        public async Task<DailyStepReply> ExecuteAsync(DailyWorkflow workflow,int step,Guid executionId,Guid runId,CancellationToken token)
        {
            if(!current())throw new InvalidOperationException("存档已改变，停止执行。");
            var reply=isForum?await forum(workflow,step,runId,token):await adapter.DailyStepAsync(account,save,workflow,step,executionId,runId,token);
            if(!current())throw new InvalidOperationException("存档已改变，停止执行。");
            return reply;
        }
    }
    // A missing worker also exposes the fallback "idle" label. Require an
    // active, verified save as well before treating a read failure as clean.
    private static bool PreflightIdle(bool sameSave, string recovery, OfficialGameConnectionDiagnostics diagnostics) =>
        sameSave && recovery == "idle" && diagnostics is {
            Code: OfficialGameConnectionCode.SaveEntered, WorkerRunning: true, SelectedConfirmed: true
        };

    private sealed class LiveDungeonBackend(OfficialGameAccountAdapter adapter,GameAccountIdentity account,GameSaveKey save,Func<bool> current, Func<RoutineMoment> clock, Action<GameResourceReadback> observed, bool multiTask) : IDungeonRoundBackend
    {
        private GameResourceReadback? latest;
        private string? ActivityReason(ExecutableDungeon map)
        {
            var variant=ActivityExecutionCatalog.Variants.FirstOrDefault(v=>v.ControlId==map.ControlId && v.Map.MapId==map.MapId);
            return VisibleRoutineCatalog.ActivityBlocker(map.ControlId,clock(),variant?.Id ?? "default");
        }
        private void RequireIdleSave()
        {
            if (!PreflightIdle(current(), adapter.BackendRecoveryState, adapter.DiagnosticsSnapshot))
                throw new InvalidOperationException("存档已改变或仍有待核实的操作，停止执行。");
        }
        public async Task<DungeonRoundPermit> PreflightAsync(ExecutableDungeon map,ExecutionSettings settings,CancellationToken token)
        {
            if (!current()) throw new InvalidOperationException("存档已改变，停止执行。");
            if (ActivityReason(map) is { } closed)
            {
                RequireIdleSave();
                return new(false, "closed", closed);
            }
            bool checkEntry = !map.DoNotClear || multiTask && DungeonRoundPermit.MaySkipBlockedEntry(map,settings);
            bool needsEligibility = checkEntry && (MapEligibilityCatalog.Find(map.MapId) is { NeedLevel: > 0 } or { PrevIds.Count: > 0 } or { ItemBagLimit: > 0 } ||
                (map.ContinuationMaps ?? []).Any(id => MapEligibilityCatalog.Find(id) is { NeedLevel: > 0 } or { PrevIds.Count: > 0 } or { ItemBagLimit: > 0 }));
            if (map.StaminaCost==0 && map.QuotaLimit==0 && map.ActivityOperation=="" && !needsEligibility) return DungeonRoundPermit.Free;
            GameResourceReadback resources;
            try { resources = await adapter.ReadResourcesAsync(account,save,true,token); }
            catch (InvalidOperationException ex) when (ex is not SessionHistoryFullException &&
                adapter.BackendErrorCode == "ResourceUnverified" && current() && !token.IsCancellationRequested)
            {
                // Inspect the existing worker only. Never retry a read, an entry or a settlement.
                if (!await adapter.CheckConnectionAsync(account,token)) throw;
                RequireIdleSave();
                return new(false, "unknown", "未能读取当前存档资源，请刷新后再试。");
            }
            if (resources.Save!=save) throw new InvalidOperationException("存档已改变，停止执行。");
            RequireIdleSave();
            latest=resources;observed(resources);
            foreach (int checkId in (map.PreparationMaps ?? []).Append(map.MapId).Concat(map.ContinuationMaps ?? []))
                if (DungeonRoundPermit.EntryBlocker(checkId, resources, DateTimeOffset.UtcNow) is { } blocked) return blocked;
            if (map.StaminaCost==0 && map.QuotaLimit==0 && map.ActivityOperation=="") return DungeonRoundPermit.Free;
            if (map.ActivityOperation is "pan-tao-normal" or "pan-tao-nightmare")
            {
                var resolved=await adapter.ResolveActivityAsync(account,save,map,token);
                RequireIdleSave();
                var permit=DungeonRoundPermit.Check(resolved,settings,resources,DateTimeOffset.UtcNow);
                return permit with { ResolvedMap=resolved };
            }
            return DungeonRoundPermit.Check(map,settings,resources,DateTimeOffset.UtcNow);
        }
        public Task<MaterialTrialReply> BeginAsync(ExecutableDungeon map,Guid id,CancellationToken token) => Send(map,id,true,token);
        public Task<MaterialTrialReply> SettleAsync(ExecutableDungeon map,Guid id,CancellationToken token) => Send(map,id,false,token);
        private async Task<MaterialTrialReply> Send(ExecutableDungeon map,Guid id,bool begin,CancellationToken token)
        {
            if (!current()) throw new InvalidOperationException("存档已改变，停止执行。");
            // Never interrupt settlement of an already entered round at midnight.
            if (begin && ActivityReason(map) is { } closed)
                throw new InvalidOperationException(closed);
            var reply=await adapter.MaterialTrialAsync(account,save,id,begin,token,map.MapId,map.DoNotClear,map.ReserveStamina,map.SpecialEntranceId,map.AllowActivityItems,map.AllowPointCurrency,map.PointBudgetRemaining,map.ExpectedPointCost);
            if(!current()) throw new InvalidOperationException("存档已改变，停止执行。");
            if(begin && reply.PointsSpent is { } spent && latest?.Values.TryGetValue("points",out var old)==true && old.Available>=spent)
            {
                var values=latest.Values.ToDictionary(v=>v.Key,v=>v.Value);values["points"]=new(old.Available-spent,DateTimeOffset.UtcNow);
                latest=latest with { Values=values };observed(latest);
            }
            return reply;
        }
    }
    private void AddHistoryHeader(StackPanel body, string title, string status, DateTimeOffset started, string metrics, string? elapsed = null)
    {
        var (fill, ink) = status switch
        {
            "已完成" or "结算已确认" => ("SuccessTintBrush", "SuccessBrush"),
            "未执行完成" or "结果未确认" => ("ErrorTintBrush", "ErrorBrush"),
            "部分完成" or "待核实" or "未开始" => ("TintBrush", "WarningBrush"),
            "已停止" or "已跳过" => ("ElevatedBrush", "MutedBrush"),
            _ => ("TintBrush", "AccentBrush")
        };
        var header = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
        var heading = new WrapPanel();
        var name = Text(title, 15, true);
        name.Margin = new(0, 0, 10, 0);
        name.VerticalAlignment = VerticalAlignment.Center;
        heading.Children.Add(name);
        heading.Children.Add(Pill(Text(status, 12, true, ink), fill));
        Add(header, heading, 0);
        var time = MonoText(started.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"));
        time.VerticalAlignment = VerticalAlignment.Center;
        Add(header, time, 1);
        body.Children.Add(header);
        var strip = new WrapPanel { Margin = new(0, 8, 0, 10) };
        strip.Children.Add(MonoText(metrics, 12, false, "TextBrush"));
        if (elapsed != null)
        {
            var duration = new StackPanel { Orientation = Orientation.Horizontal };
            var dot = new System.Windows.Shapes.Ellipse { Width = 3, Height = 3, Margin = new(12, 0, 12, 0) };
            dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "DimBrush");
            duration.Children.Add(dot);
            duration.Children.Add(MonoText(elapsed));
            strip.Children.Add(duration);
        }
        body.Children.Add(strip);
    }

    private void AddRewards(StackPanel body, string title, IEnumerable<string> rewards, string empty)
    {
        var section = new WrapPanel { Margin = new(0, 8, 0, 0) };
        var label = Text(title, 13, true);
        label.Margin = new(0, 0, 14, 6);
        label.VerticalAlignment = VerticalAlignment.Center;
        section.Children.Add(label);
        foreach (var reward in rewards)
        {
            var chip = Pill(MonoText(reward, 12, true, "AccentBrush"));
            chip.Margin = new(0, 0, 7, 6);
            chip.Padding = new(9, 4, 9, 4);
            section.Children.Add(chip);
        }
        if (section.Children.Count == 1)
        {
            var message = Text(empty, 12, false, "MutedBrush");
            message.Margin = new(0, 0, 0, 6);
            message.VerticalAlignment = VerticalAlignment.Center;
            section.Children.Add(message);
        }
        body.Children.Add(section);
    }

    private TextBlock HistoryDetail(string value, OutputTone tone)
    {
        var line = MonoText(value, 12, false, OutputBrush(tone));
        line.LineHeight = 20;
        line.Margin = new(18, 4, 0, 5);
        return line;
    }

    // Reuse the existing scope fields so older versions can still read the strict journal schema.
    private const string AllHistory="all", UntaggedHistory="unmarked";
    private string historyFilter=AllHistory;
    private GameResourceContext? historyContext;
    private IReadOnlyList<GameSaveDescriptor>? historySaves;
    private sealed record HistoryOption(string Key,string Label,int Count)
    {
        public override string ToString()=>$"{Label}（{Count}）";
    }
    private static string HistoryKey(DungeonExecutionRecord run)
    {
        string? quest=run.QuestScope, quick=run.QuickSource?.SaveScope;
        if(quest!=null && quick!=null && !string.Equals(quest,quick,StringComparison.OrdinalIgnoreCase))return UntaggedHistory;
        var key=quest??quick;
        return key is {Length:64} && key.All(char.IsAsciiHexDigit) ? key.ToUpperInvariant() : UntaggedHistory;
    }
    private static List<HistoryOption> HistoryOptions(IReadOnlyList<DungeonExecutionRecord> runs,
        int standalone,AccountSessionSnapshot account)
    {
        var choices=new List<HistoryOption>{new(AllHistory,"全部存档",runs.Count+standalone)};
        var groups=runs.GroupBy(HistoryKey).ToDictionary(g=>g.Key,g=>g.ToArray());
        var current=account.ResourceContext?.Save;
        foreach(var save in account.Saves.OrderByDescending(s=>s.Key==current).ThenBy(s=>s.Slot))
        {
            string key=QuestReceipt.Scope(save.Key);
            if(!groups.Remove(key,out var entries) && save.Key!=current)continue;
            choices.Add(new(key,(save.Key==current?"当前存档 · ":"")+$"槽位 {save.Slot}",entries?.Length??0));
        }
        if(groups.Remove(UntaggedHistory,out var unknown))standalone+=unknown.Length;
        int index=0;
        foreach(var (key,group) in groups.OrderByDescending(g=>g.Value.Max(t=>t.StartedAt)))
        {
            var last=group.Max(t=>t.StartedAt).ToLocalTime();
            // Offline groups are sorted by time. Their position is never a game slot number.
            choices.Add(new(key,$"历史组 {++index} · {last:MM-dd HH:mm}",group.Length));
        }
        if (standalone>0)choices.Add(new(UntaggedHistory,"未标记",standalone));
        return choices;
    }
    private void RenderMaterialHistory(Grid root,ComboBox picker)
    {
        historyContext=AccountState.ResourceContext;
        historySaves=AccountState.Saves;
        IReadOnlyList<MaterialRunRecord> records;
        IReadOnlyList<DungeonExecutionRecord> executions;
        try { records = MaterialJournal.Read(); executions = ExecutionJournal.Read(); }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException)
        { Add(root,Text("运行记录未能读取，原文件已保留。",14),0,1); return; }
        var choices=HistoryOptions(executions,records.Count(r=>r.BatchId==null),AccountState);
        var active=choices.FirstOrDefault(c=>c.Key==historyFilter)??choices[0];
        historyFilter=active.Key;
        picker.ItemsSource=choices;
        picker.SelectedItem=active;
        picker.IsEnabled=choices.Count>1;
        picker.ToolTip="已读取的存档显示槽位。其他存档按最近运行时间分组，组号不是槽位号。未标记的记录无法确定所属存档。";
        var list=new StackPanel();
        list.Children.Add(BuildInventoryComparison());
        var rows=new StackPanel();
        list.Children.Add(rows);
        var scroll=Scroll(list);
        Add(root,scroll,0,1);
        var labels=choices.ToDictionary(c=>c.Key,c=>c.Label);
        void Draw(HistoryOption choice)
        {
            historyFilter=choice.Key;
            rows.Children.Clear();
            if(choice.Count==0)
                rows.Children.Add(Card(Text(choice.Key==AllHistory ? "暂无游戏运行记录。副本刷取的结果会保存在这里。" : "此存档暂无运行记录。",14)));
            if(choice.Key==UntaggedHistory)
                rows.Children.Add(HelpText("以下记录无法确认所属存档，已保留原始内容。"));
            AddHistoryRuns(rows,records,executions,labels,choice.Key);
            scroll.ScrollToTop();
        }
        picker.SelectionChanged+=(_,_)=>{
            if(picker.SelectedItem is HistoryOption choice)Draw(choice);
        };
        Draw(active);
    }
    private void AddHistoryRuns(StackPanel rows,IReadOnlyList<MaterialRunRecord> records,
        IReadOnlyList<DungeonExecutionRecord> executions,IReadOnlyDictionary<string,string> labels,string filter)
    {
        foreach (var saved in executions)
        {
            string key=HistoryKey(saved);
            if(filter!=AllHistory && key!=filter)continue;
            var run = materialTrialActive && executionRun?.BatchId == saved.BatchId ? executionRun : saved;
            var roundDetails = records.Where(round => round.BatchId == run.BatchId).ToArray();
            var stack = new StackPanel();
            var status = run.Status switch {
                "completed"=>"已完成","partial"=>"部分完成","stopped"=>"已停止","running"=>"正在执行",
                "rejected" when run.Attempts==0 && run.Tasks.Any(t=>t.Status=="not-started") => "未开始",
                "rejected"=>"未执行完成",_=>"结果未确认"
            };
            bool skipped=run.Tasks.All(ExecutionPresentation.IsSkipped);
            if(skipped)status="已跳过";
            else if(run.Status=="partial" && run.Confirmed==0 && run.Tasks.Count==1 &&
                    ExecutionPresentation.MissingLivenessChecks(run)>0) status="待核实";
            var unit = run.Tasks.Any(t => t.Kind == "daily") ? "次操作" : "轮";
            if(filter==AllHistory)stack.Children.Add(Text(labels[key],12,false,"MutedBrush"));
            AddHistoryHeader(stack, run.Name, status, run.StartedAt,
                ExecutionPresentation.CheckedSteps(run) ?? (skipped
                ? $"已检查 {run.Tasks.Count} 项，未开始操作"
                : $"共 {run.Tasks.Count} 项 · 尝试 {run.Attempts} {unit} · 确认成功 {run.Confirmed} {unit}"),
                run.EndedAt == null ? null : QuickCompletion.Duration(run));
            if(run.PointsSpent>0 || run.UnknownPointCharges>0)stack.Children.Add(MonoText($"已确认点券支出：{run.PointsSpent:N0}"+(run.UnknownPointCharges>0?$"；另有 {run.UnknownPointCharges} 次扣费未确认":""),12,false,run.UnknownPointCharges>0?"WarningBrush":"TextBrush"));
            foreach (var task in run.Tasks.Where(t=>run.Tasks.Count>1 || t.Name!=run.Name || t.Status!="completed" || t.Confirmed<t.Planned))
                stack.Children.Add(MonoText(ExecutionPresentation.TaskLine(task),12));
            if (run.Reason is not null && !run.Tasks.Any(t=>t.EndReason==run.Reason)) stack.Children.Add(Text(run.Reason,12,false,"MutedBrush"));
            var gains=ExecutionPresentation.Gains(run.Tasks.SelectMany(t=>t.DailySteps??[]));
            var earnings=run.Drops.Select(d=>$"{d.DisplayName} × {d.Quantity:N0}").Concat(gains.Select(g=>$"{ExecutionPresentation.GainName(g.Resource)} +{g.Amount:N0}")).ToArray();
            bool legacyShop=run.ExecutionFlowVersion<3 && run.Tasks.Any(t=>t.Name.Contains("神秘商店") && t.Confirmed>0);
            if(!skipped && (run.Attempts!=0 || earnings.Length>0))
                AddRewards(stack, legacyShop ? "历史合计（含估算）" : "累计收益", earnings, "暂无已确认的物品或积分明细。");
            if(legacyShop) stack.Children.Add(Text("旧记录的神秘商店物品按报价估算，未核实到账。",12,false,"WarningBrush"));
            if (run.Tasks.Any(ExecutionPresentation.WestSettled))
                stack.Children.Add(Text(ExecutionPresentation.WestRewardNote,12,false,"MutedBrush"));
            if (DropHistory.Warning(run, roundDetails) is { } warning)
                stack.Children.Add(Text(warning,12,false,"WarningBrush"));
            foreach(var task in run.Tasks.Where(t=>t.DailySteps is { Count:>0 }))
            {
                var steps=new StackPanel();
                foreach(var step in ExecutionPresentation.VisibleDailySteps(task))
                {
                    steps.Children.Add(HistoryDetail(ExecutionPresentation.StepLine(step), ExecutionPresentation.StepTone(step)));
                }
                stack.Children.Add(new Expander { Header=task.Name+" · 查看执行步骤",Content=steps,Margin=new Thickness(0,8,0,0) });
            }
            var detail = new StackPanel();
            foreach (var round in roundDetails)
            {
                var line = DungeonOutput.Describe(round);
                detail.Children.Add(HistoryDetail(line.Text, line.Tone));
            }
            if (detail.Children.Count>0) stack.Children.Add(new Expander { Header="查看逐轮明细（最多保留最近 100 条阶段记录）",Content=detail,Margin=new Thickness(0,12,0,0) });
            var card=Card(stack);card.Margin=new Thickness(0,0,0,12);rows.Children.Add(card);
        }
        if(filter!=AllHistory && filter!=UntaggedHistory)return;
        foreach (var r in records.Where(r=>r.BatchId is null))
        {
            var stack = new StackPanel();
            var status = materialTrialActive && materialRun?.RunId == r.RunId ? "正在运行 · " + materialStage :
                r.Status switch { "completed" => "结算已确认", "rejected" => "未执行完成", _ => "结果未确认" };
            if(filter==AllHistory)stack.Children.Add(Text(labels[UntaggedHistory],12,false,"MutedBrush"));
            AddHistoryHeader(stack, "主线 · " + r.MapName, status, r.StartedAt,
                $"计划 1 次 · 尝试 {(r.Attempted ? 1 : 0)} · 确认成功 {(r.Confirmed ? 1 : 0)}");
            stack.Children.Add(MonoText((r.DoNotClear ? "不通关" : "通关") + " · " + DungeonOutput.PointChargeText(r) +
                (r.Reason is null ? "" : "\n" + r.Reason)));
            if (r.Confirmed)
            {
                AddRewards(stack, "本次拾取", r.Drops?.Select(drop => $"{drop.DisplayName} × {drop.Quantity}") ?? [],
                    r.Drops is null ? "此记录未保存掉落明细。" : "本次无物品掉落。");
                if (r.PartialDropDetails && r.Drops is { Count: > 0 })
                    stack.Children.Add(Text("掉落明细待核，合计仅含已确认物品。", 12, false, "WarningBrush"));
            }
            var card = Card(stack); card.Margin = new Thickness(0,0,0,12); rows.Children.Add(card);
        }
    }
}
