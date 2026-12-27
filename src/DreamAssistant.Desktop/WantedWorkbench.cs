using System.IO;
using System.Windows;
using System.Windows.Controls;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private static string FormatCountdown(long ms)
    {
        long minutes = (ms + 59_999) / 60_000;
        return minutes >= 60 ? $"{minutes / 60} 小时 {minutes % 60} 分钟" : $"{minutes} 分钟";
    }

    private static string? WantedAvailability(WantedGroup board,WantedRow[] matches)
    {
        if (matches.Any(r=>r.Status is "accepted" or "ready" && r.Known)) return null;
        if (board.Rows.Any(r=>r.Status is "accepted" or "ready"))
            return "有已接取的悬赏需要先处理，请查看全部类型。";
        if (board.Remaining==0) return "免费次数已用完，不会自动购买次数。";
        if (board.Rows.Count==0) return "本次未读到任务，请稍后重新查询。";
        if (board.Rows.All(r=>r.Status=="claimed")) return "本轮任务已全部交付，请等待榜单自动刷新。";
        var open=matches.Where(r=>r.Status=="open" && r.Known).ToArray();
        if (open.Length==0)
        {
            if (board.Rows.Any(r=>!r.Known && r.Status=="open")) return "有未收录的任务，请在游戏内核对。";
            return "本轮没有符合所选类型的待接任务。可改选「全部类型」或等待榜单自动刷新。";
        }
        return open.All(r=>board.AcceptanceCost(r)>board.Remaining)
            ? "仅剩 1 次，匹配的双倍悬赏接取需 2 次。不会自动购买次数。" : null;
    }

    private TextBlock WantedReward(string label)
    {
        var reward = Text(label, 12.5, false, "AccentBrush");
        reward.FontWeight = FontWeights.Medium;
        reward.Margin = new(0, 4, 0, 0);
        return reward;
    }

    private AppDialog ConfirmWantedAction(Window owner,WantedRow row,WantedGroup branch,string saveId)
    {
        var dialog=new AppDialog(owner,"确认指定悬赏");
        var action=row.Status switch {"ready"=>"仅交付","accepted"=>"完成并交付",_=>"接取、完成并交付"};
        dialog.Body.Children.Add(HelpText($"{SaveCaption(saveId)} · {(branch.Group=="normal"?"普通":"神域")}悬赏剩余 {branch.Remaining} 次"));
        var heading = Text($"{row.Name} · #{row.Id} · {row.StateText}", 15, true);
        heading.Margin = new(0, 10, 0, 8);
        dialog.Body.Children.Add(heading);
        if(QuestReward.For(row,branch.Group) is {} reward)
        {
            dialog.Body.Children.Add(AppDialog.Label(reward.Place()));
            dialog.Body.Children.Add(WantedReward(reward.Label));
        }
        var quota = branch.Group=="shenyu" ? "神域悬赏交付时计 1 次。" :
            row.Status=="open" ? $"普通悬赏接取时计 {branch.AcceptanceCost(row)} 次。" : "已接取的普通悬赏无需再次接取。";
        var caution = HelpText($"将{action}该任务，可能消耗副本资源。{quota}执行前重新查询列表，仅处理此编号。");
        caution.Margin = new(0, 12, 0, 0);
        dialog.Body.Children.Add(caution);
        dialog.AddAction("取消",DialogChoice.Cancel,isDefault:true);
        dialog.AddAction("确认执行",DialogChoice.Primary,primary:true);
        return dialog;
    }

    private async void ShowWantedBoard(IReadOnlyList<WantedGroup>? sample=null)
    {
        if (!EditsValid() || sample!=null && captureDirectory==null) return;
        var profile=state.ActiveProfile;
        var plan=Plan;
        var dialog=new AppDialog(this,"悬赏列表与批量设置",700);
        var normal=new CheckBox { Content="普通悬赏",IsChecked=true,Margin=new(0,0,24,0) };
        var shenyu=new CheckBox {Content="神域悬赏",IsChecked=true};
        var filters=new ComboBox { ItemsSource=new[]{"全部类型","挑战化蛇","捉拿大盗","挑战化蛇或捉拿大盗"},SelectedIndex=0 };
        var group = new DockPanel { Margin = new(0, 0, 0, 10) };
        var read=Button("查询当前悬赏",()=>{});
        read.Style = Resource<Style>("AccentTintButton");
        read.Margin = new(0);
        DockPanel.SetDock(read, Dock.Right);
        group.Children.Add(read);
        normal.VerticalAlignment = shenyu.VerticalAlignment = VerticalAlignment.Center;
        group.Children.Add(normal);
        group.Children.Add(shenyu);
        dialog.Body.Children.Add(group);
        dialog.Body.Children.Add(Field("普通悬赏类型",filters));
        read.IsEnabled=captureDirectory==null && AccountState.ResourceContext!=null && !readOnlyUseBuild;
        const string queryHint = "查询实时列表不消耗点券。这里显示上次查询的结果，执行前会重新核对，不会付费刷新。";
        var hint=HelpText((sample!=null ? "离线示例 · " : read.IsEnabled ? "" : "进入存档后可查询。") + queryHint);
        dialog.Body.Children.Add(hint);
        var query=new TextBox {Tag="查找任务、地点、状态、奖励或编号",MaxLength=96,Margin=new(0,10,0,0)};
        System.Windows.Automation.AutomationProperties.SetName(query,"搜索悬赏和奖励");
        dialog.Body.Children.Add(query);
        var list=new StackPanel();
        dialog.Body.Children.Add(list);
        var info=HelpText("");
        info.Margin = new(0, 8, 0, 0);
        dialog.Body.Children.Add(info);
        dialog.AddAction("取消",DialogChoice.Cancel);
        var append=dialog.AddAction("加入执行方案",DialogChoice.Primary,primary:true);
        bool busy=false;
        var rows=sample;
        GameResourceContext? loadedContext=null;
        TaskInstance? single=null;
        RoutinePlan? direct=null;
        List<TaskInstance> Tasks()=>WantedGroup.Draft(catalog,normal.IsChecked==true,shenyu.IsChecked==true,filters.SelectedIndex);
        void Draw()
        {
            list.Children.Clear();
            filters.IsEnabled=normal.IsChecked==true;
            query.IsEnabled=!busy && rows!=null;
            string term=query.Text.Trim();
            int count=Tasks().Count;
            append.IsEnabled=!busy && count>0 && plan.Tasks.Count+count<=500;
            info.Text=count==0 ? "请至少选择一种悬赏。" : plan.Tasks.Count+count>500 ? "当前方案将超出 500 项上限。" :
                $"将加入 {count} 项任务。下方批量按钮按类别和类型执行，运行时重新查询。指定编号请点卡片上的「配置此条悬赏」。右键可直接执行本条或只选一类。";
            if(term.Length>0)info.Text+=" 搜索仅影响显示，加入方案仍按勾选类别与普通悬赏类型。";
            if (rows==null) return;
            foreach(var (key,name,enabled) in new[]{("normal","普通悬赏",normal.IsChecked),("shenyu","神域悬赏",shenyu.IsChecked)})
            {
                if (enabled!=true) continue;
                var branch=rows.SingleOrDefault(r=>r.Group==key);
                var title=Text(name+"  ·  "+(branch==null ? "本次没有返回此类数据" :
                    $"{(key=="normal"?"今日":"本周")}剩余 {branch.Remaining}/{branch.Maximum} 次"),15,true);
                if (key=="normal" && branch?.RemainTimeMs is long ms && ms>0)
                    title.Text += $"  ·  距下次自动刷新约 {FormatCountdown(ms)}";
                title.Margin=new(0,14,0,8);
                list.Children.Add(title);
                if (branch==null) continue;
                var visible=branch.Rows.Where(r=>r.Matches(key=="normal"?filters.SelectedIndex:0) &&
                    r.MatchesSearch(term,key)).ToArray();
                if (term.Length>0)
                {
                    if (visible.Length==0) list.Children.Add(HelpText("没有符合搜索条件的悬赏。清空搜索可查看所选类型。"));
                }
                else if (WantedAvailability(branch,visible) is string reason)
                    list.Children.Add(HelpText(reason));
                foreach(var row in visible)
                {
                    var cell=new StackPanel();
                    var heading = new WrapPanel();
                    var label = Text($"{row.Name}  ·  {row.Id}  ·  {row.StateText}",13,true);
                    label.VerticalAlignment = VerticalAlignment.Center;
                    label.Margin = new(0,0,10,0);
                    heading.Children.Add(label);
                    if (branch.DoubleRewardIds?.Contains(row.Id)==true)
                        heading.Children.Add(Pill(Text(key=="normal" ? "双倍奖励 · 接取计 2 次" : "双倍奖励 · 交付计 1 次",11,true,"AccentBrush")));
                    cell.Children.Add(heading);
                    if (!row.Known) cell.Children.Add(HelpText("本地未收录，执行时跳过。"));
                    else if (row.Target.Length!=0 && row.Target!=row.Name) cell.Children.Add(HelpText(row.Target.Replace("<br>","\n")));
                    if(QuestReward.For(row,key) is {} prize)
                    {
                        var place = Text(prize.Place(), 13);
                        place.Margin = new(0, 4, 0, 0);
                        cell.Children.Add(place);
                        var rewardText = WantedReward(prize.Label);
                        rewardText.ToolTip=$"奖励编号 {prize.RewardId} · {prize.Search} · 本地配置仅供参考，以实际交付为准。";
                        cell.Children.Add(rewardText);
                    }
                    var card = Callout(cell);
                    card.Padding = new(14, 12, 14, 12);
                    card.Margin = new(0, 0, 0, 10);
                    var menu=new ContextMenu();
                    menu.Items.Add(new MenuItem {Header=$"{row.Name} · #{row.Id} · {row.StateText}",IsEnabled=false});
                    var select=new MenuItem {Header="只选"+name};
                    select.Click+=(_,_)=>{
                        if(busy || !card.IsVisible)return;
                        normal.IsChecked=key=="normal";
                        shenyu.IsChecked=key=="shenyu";
                        filters.SelectedIndex=0;
                    };
                    menu.Items.Add(select);
                    if(key=="normal" && row.Known && (row.Matches(1)||row.Matches(2)))
                    {
                        var narrow=new MenuItem {Header="只选普通悬赏 · "+row.Name};
                        narrow.Click+=(_,_)=>{
                            if(busy || !card.IsVisible)return;
                            normal.IsChecked=true;shenyu.IsChecked=false;
                            filters.SelectedIndex=row.Matches(1)?1:2;
                        };
                        menu.Items.Add(narrow);
                    }
                    if(row.SelectedTask(key) is {} draft && branch.AcceptanceCost(row)<=branch.Remaining)
                    {
                        var pick=Button("配置此条悬赏…",()=>{
                            if(busy || !card.IsVisible || loadedContext==null || loadedContext!=AccountState.ResourceContext ||
                                !ReferenceEquals(profile,state.ActiveProfile) || !ReferenceEquals(plan,Plan))return;
                            single=draft;
                            dialog.Finish(DialogChoice.Secondary);
                        });
                        pick.Margin=new(0,9,0,0);
                        pick.HorizontalAlignment=HorizontalAlignment.Left;
                        pick.IsEnabled=sample==null && loadedContext!=null && loadedContext==AccountState.ResourceContext && !readOnlyUseBuild;
                        var individual=new MenuItem {Header=$"配置本条 · #{row.Id}",IsEnabled=pick.IsEnabled};
                        individual.Click+=(_,_)=>{if(pick.IsEnabled)pick.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));};
                        menu.Items.Add(individual);
                        cell.Children.Add(pick);
                    }
                    var directTask=branch.DirectTask(row);
                    string command=row.Status switch {
                        "ready"=>"交付此任务","accepted"=>"完成此任务","claimed"=>"已经完成",_=>"接受此任务并完成"};
                    var run=new MenuItem {Header=command,IsEnabled=directTask!=null && sample==null && loadedContext!=null &&
                        loadedContext==AccountState.ResourceContext && !readOnlyUseBuild && captureDirectory==null};
                    if(row.Status=="open" && branch.HasOtherAccepted(row))
                        run.Header="请先完成已经接取的同类悬赏";
                    run.Click+=(_,_)=>{
                        if(!run.IsEnabled || directTask==null || !card.IsVisible || busy || loadedContext is not {} context ||
                            context!=AccountState.ResourceContext || !ReferenceEquals(profile,state.ActiveProfile))return;
                        var actionPlan=new RoutinePlan {Name=$"悬赏 · {row.Name} #{row.Id}",Tasks=[directTask]};
                        if(CurrentPlanBlocker(actionPlan) is string reason){hint.Text=reason;return;}
                        var confirm=ConfirmWantedAction(dialog,row,branch,context.Save.SaveId);
                        confirm.ShowDialog();
                        if(confirm.Choice!=DialogChoice.Primary || context!=AccountState.ResourceContext ||
                            !ReferenceEquals(profile,state.ActiveProfile) || !card.IsVisible)return;
                        direct=actionPlan;
                        dialog.Finish(DialogChoice.Secondary);
                    };
                    menu.Items.Add(run);
                    card.ContextMenu=menu;
                    list.Children.Add(card);
                }
            }
        }
        normal.Checked+=(_,_)=>Draw();normal.Unchecked+=(_,_)=>Draw();
        shenyu.Checked+=(_,_)=>Draw();shenyu.Unchecked+=(_,_)=>Draw();
        filters.SelectionChanged+=(_,_)=>Draw();
        query.TextChanged+=(_,_)=>Draw();
        read.Click+=async (_,_)=>{
            if (busy || captureDirectory!=null || readOnlyUseBuild || materialTrialActive || readingResources ||
                AccountState.Busy || AccountState.Account is not {} account || AccountState.ResourceContext is not {} context)
            { hint.Text="请先进入存档，并等待当前操作完成。";return; }
            busy=readingResources=true;
            try
            {
                read.IsEnabled=false;loadedContext=null;rows=null;hint.Text="正在核对当前悬赏…";Draw();
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(120));
                var result=await accountAdapter.ReadWantedAsync(account,context.Save,timeout.Token);
                if (!dialog.IsVisible || accountUiClosed) return;
                if (context!=AccountState.ResourceContext) { hint.Text="存档已变化，请重新查询。";return; }
                loadedContext=context;rows=result;hint.Text=$"已于 {DateTime.Now:HH:mm:ss} 查询。{queryHint}";
            }
            catch(GameAccountSessionExpiredException)
            {
                if (!accountUiClosed && context==AccountState.ResourceContext) await accountSession.LogoutAsync();
                if (dialog.IsVisible) hint.Text="游戏连接已断开，请重新登录后再查询。";
            }
            catch(Exception ex) when(ex is IOException or InvalidDataException or InvalidOperationException or TimeoutException or OperationCanceledException)
            { hint.Text="悬赏列表未能核对，请同步存档后重试。"; }
            finally
            {
                busy=readingResources=false;
                if (!accountUiClosed) RefreshMaterialIndicators();
                if (dialog.IsVisible) { read.IsEnabled=true;Draw(); }
            }
        };
        Draw();
        dialog.ShowDialog();
        if(dialog.Choice==DialogChoice.Secondary && direct!=null)
        {
            if(busy || loadedContext==null || loadedContext!=AccountState.ResourceContext || !ReferenceEquals(profile,state.ActiveProfile) ||
               !ReferenceEquals(plan,Plan) || !EditsValid() || captureDirectory!=null || readOnlyUseBuild)return;
            validator.RequireValid(direct);
            await StartDungeonPlanAsync(direct);
            return;
        }
        if(dialog.Choice==DialogChoice.Secondary && single!=null && !busy && loadedContext!=null &&
            AccountState.ResourceContext==loadedContext && ReferenceEquals(profile,state.ActiveProfile) && ReferenceEquals(plan,Plan))
        { EditDailyOperation(single,false);return; }
        if (dialog.Choice!=DialogChoice.Primary || busy || !ReferenceEquals(profile,state.ActiveProfile) ||
            !ReferenceEquals(plan,Plan) || !EditsValid()) return;
        var tasks=Tasks();
        if (tasks.Count==0 || plan.Tasks.Count+tasks.Count>500) return;
        validator.RequireValid(new RoutinePlan { Tasks=tasks });
        plan.Tasks.AddRange(tasks);selectedTask=tasks[0];
        planFacet="全部";dailyQuery="";onlyEnabled=false;
        MarkDirty();LogLocal("已加入执行方案："+string.Join("、",tasks.Select(TaskLabel)));
        Go("daily");
    }
}
