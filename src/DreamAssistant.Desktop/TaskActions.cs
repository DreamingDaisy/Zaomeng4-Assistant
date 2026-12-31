using System.IO;
using System.Windows;
using System.Windows.Controls;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private TaskRemoval? lastRemoval;
    private readonly IExecutionBackend executionBackend = new UnconnectedBackend();

    private ContextMenu? activeBatchMenu;
    private void ShowBatchMenu(FrameworkElement anchor,bool atPointer)
    {
        if(activeBatchMenu!=null)activeBatchMenu.IsOpen=false;
        var menu=BuildBatchMenu();
        menu.PlacementTarget=anchor;
        if(atPointer)menu.Placement=System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        activeBatchMenu=menu;
        menu.Closed+=(_,_)=>{ if(activeBatchMenu==menu)activeBatchMenu=null; };
        menu.IsOpen=true;
    }

    private ContextMenu BuildBatchMenu()
    {
        var menu = NewMenu(); var visible = VisibleTasks().ToList();
        MenuAction(menu, $"删除已勾选任务（{visible.Count(t => t.Enabled)} 项）", () => DeleteFilteredTasks(true), visible.Any(t => t.Enabled));
        MenuAction(menu, $"删除当前筛选结果（{visible.Count} 项）", () => DeleteFilteredTasks(false), visible.Count > 0);
        menu.Items.Add(new Separator());
        MenuAction(menu, "撤销上次删除", RestoreLastRemoval, lastRemoval?.PlanId == Plan.PlanId);
        return menu;
    }
    private void DeleteFilteredTasks(bool checkedOnly)
    {
        if (!EditsValid()) return;
        var ids = VisibleTasks().Where(t => !checkedOnly || t.Enabled).Select(t => t.InstanceId).ToHashSet();
        RemovePlanTasks(ids);
    }
    private void RemovePlanTasks(HashSet<Guid> ids)
    {
        if (ids.Count == 0 || !EditsValid()) return;
        lastRemoval = PlanTaskEdits.Remove(Plan, ids);
        if (selectedTask is not null && ids.Contains(selectedTask.InstanceId)) selectedTask = null;
        MarkDirty(); RenderPage(); LogLocal($"已从当前方案删除 {ids.Count} 项任务，可撤销。");
    }
    private void RestoreLastRemoval()
    {
        if (!EditsValid() || lastRemoval is null || lastRemoval.PlanId != Plan.PlanId) return;
        try
        {
            int count = lastRemoval.Items.Count; PlanTaskEdits.Restore(Plan, lastRemoval); lastRemoval = null;
            MarkDirty(); RenderPage(); LogLocal($"已恢复 {count} 项任务及原有顺序。");
        }
        catch (InvalidDataException ex) { Notice(ex.Message); }
    }
    private ExecutionAvailability CheckStandalone(TaskInstance task)
        => executionBackend.Check(StandaloneTask.Prepare(catalog, task));
    // A partial readback only prevents the individual claim. The backend
    // checks again when a plan reaches this step, without blocking unrelated tasks.
    private string? WeekendClaimBlocker(TaskInstance task)
    {
        if (task.DefinitionId != CurrentEventLiveStatus.WeekendId || AccountState.ResourceContext is not { } context ||
            context != shownResourceContext) return null;
        var live = VisibleEventStatus?.GetValueOrDefault(task.DefinitionId);
        return live is { ClaimBlocked: true } or { State: "active" } ? live.Detail : null;
    }

    private void StartStandalone(TaskInstance task)
    {
        if (!EditsValid()) return;
        if (WeekendClaimBlocker(task) is { } blocked) { Notice(blocked); return; }
        if (task.Kind == "dungeon") { _ = StartMaterialTrialAsync(task); return; }
        if(DailyExecutionCatalog.Find(task) is { } flow)
        {
            var copy=task.Copy();copy.Enabled=true;
            _=StartDungeonPlanAsync(new RoutinePlan { Name=flow.Name,Tasks=[copy] });return;
        }
        var availability = CheckStandalone(task);
        LogLocal("运行任务：" + TaskLabel(task) + "。" + availability.Reason, availability.Available ? OutputTone.Info : OutputTone.Review);
        AppDialog.ShowMessage(this, "无法运行任务", TaskLabel(task) + "\n\n" + availability.Reason);
    }
    private void StartUnavailableFeature(string name)
    {
        LogLocal(name + "可在功能资料中查看。");
        AppDialog.ShowMessage(this, name, "这是 本工具的功能资料。\n可在「功能资料」中查找原版名称和分类。");
    }
}
