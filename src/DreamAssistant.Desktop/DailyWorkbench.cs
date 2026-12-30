using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private IReadOnlyList<DailyPet> dailyPets=[];
    private GameResourceContext? dailyPetsContext;
    private bool HasDailyPetReadback=>AccountState.ResourceContext is {} context && dailyPetsContext==context;
    private bool CheckDailyTeam(TaskInstance task)
    {
        if(DailyExecutionCatalog.Definition(task)?.Operation!="pet-arena")return true;
        if(AccountState.ResourceContext is null){Notice("请先登录并进入存档。");return false;}
        if(!HasDailyPetReadback){Notice("请点击「读取宠物列表」，再选择当前存档的三只出战宠物。");return false;}
        var ids=task.Daily.PetTeam;
        if(ids.All(string.IsNullOrEmpty) && Enumerable.Range(1,3).All(n=>dailyPets.Count(p=>p.Name=="斗宠"+n)==1))return true;
        if(ids.Any(string.IsNullOrEmpty) || ids.Distinct().Count()!=3 || ids.Any(id=>!dailyPets.Any(p=>p.EntityId==id)))
        {Notice("请选择当前存档的三只不同宠物。留空仅适用于已有斗宠1、斗宠2、斗宠3命名队伍的存档。");return false;}
        return true;
    }
    private static string DailyHint(TaskInstance task)
    {
        var operation=DailyExecutionCatalog.Definition(task)?.Operation??DailyExecutionCatalog.Find(task)?.Key;
        if(task.DefinitionId=="RCP-001" || operation=="three-stars")return "完成福星、禄星和寿星三个小游戏，通关后结算。";
        if(DailyExecutionCatalog.IsSpiral(task.Kind,task.DefinitionId)) return "次数副本，不消耗体力。全组共用每日 5 次，转轮王另有每日 1 次限制。通关领奖，请预留背包格子。"+(operation=="spiral-five"?"依次挑战前五个目标，各一次。":"按所选目标和次数执行。");
        if(task.DefinitionId=="RCP-019")
            return DailyExecutionCatalog.IsAllGuardian(task)
                ? "依次挑战免费四门，未解锁或用完次数时自动跳过。南、东、北按扫荡表预留 11、10、5 格羽毛，城西需 3 格道具。仅结算城西主关，周宝箱另核。"
                : "按所选城门结算，实际掉落以回执为准。城西主关与两仪祖巫周宝箱分开核对。";
        return operation switch {
            "dungeon-recipe"=>"按目标和阶数挑战，结算后记录材料和制作书。",
            "survival"=>"按北京时间自动续答或开始今日免费冒险，逐题按最新属性选择最高分路线。不消耗点券。",
            "yunxiao-sign"=>"仅签到当天，已签到时跳过，不补签。",
            "newyear-gift"=>"只领取免费元旦礼包。商城同名礼包需点券，不会购买。",
            "newyear-double"=>"北京时间 1 月 1 至 3 日每天 13:00–17:00 开放。只处理当日免费活动。",
            "christmas-gift"=>"每个账号仅领取一次免费登录礼包，不购买商城礼包。",
            "weekend-buff"=>"周五至周日分别核对掉宝率、灵魂和经验。三项生效时跳过，部分生效时暂停领取。",
            "league-donate"=>"每次消耗 1,000 灵魂，为联盟增加贡献。",
            "secret-shop"=>"30 级开放。今日买满 3 次可得 10 活跃。每次按当前报价选购，只花灵魂，不花点券、不买次数。",
            "learn"=>"按拜师天数和 VIP 等级选择花费灵魂的学艺档位。",
            "arena" or "pet-arena"=>"可以设置固定场次，或用完剩余免费次数。需要追加时，可单独开启点券并设置预算。",
            "maze"=>"最多尝试前 3 格，出奖即停。最多解除 2 次冷却，每次消耗 10,000 灵魂。",
            "sailing"=>"航海寻宝每周最多领取 3 次。按周末限制，仅在周六、周日且当期活动开放时尝试；未开放直接跳过。",
            "spend-souls"=>"默认购买 200 次至臻之火，每次花费 500 万灵魂。可调整次数，请预留背包空间。",
            "bread"=>"每次使用 1 个馒头，默认 10 次。请先开启道具消耗并设置数量上限。",
            "time-reset"=>"时光之舟每周五、周六、周日开放重置（北京时间），每天共可重置 4 次。",
            "forum"=>"打开洪荒大劫篇官方群组。登录后可直接点页面的签到，已签到时自动识别。",
            "theme"=>"按本期主题的位置选择第 1 至第 4 关，第 4 关是主题币关。",
            "spiral-five"=>"依次挑战螺旋地狱的前五个目标，各一次。",
            "quest-wanted" or "quest-shenyu"=>"执行前重新查询，仅处理指定编号的悬赏。已接取或可交付的任务不再消耗接取次数。",
            "wanted" or "wanted-shenyu"=>"按类型接取可用悬赏，完成挑战后交付。",
            "eliminate"=>"自动选择消除组合，每轮最多 50 步。",
            var x when x?.StartsWith("dice-")==true=>"开启道具消耗后，可使用所选类型的骰子；支持同步切换游戏内「是否获取丹药材料」设置。",
            "fishing"=>"按顺序进行三种垂钓。使用鱼饵前，请开启道具消耗并设置数量上限。",
            var x when x?.StartsWith("league-")==true=>"优先免费领取。开启贡献消耗后，每次额外领取花费 10 贡献。",
            _=>"运行结果会保存到「运行记录」。"
        };
    }

    private void BuildDailyOptions(StackPanel panel,TaskInstance task,Action changed)
    {
        var definition=DailyExecutionCatalog.Definition(task);
        if(definition is null)
        { panel.Children.Add(Text(task.DefinitionId=="BTN-370062323"?DailyHint(task):"按顺序领取免费奖励。",12,false,"MutedBrush"));return; }
        string op=definition.Operation;var options=task.Daily;var settings=task.Settings;
        var hint=Text(DailyHint(task),12,false,"AccentBrush");hint.Margin=new(0,12,0,16);panel.Children.Add(hint);
        if(op is "survival" or "yunxiao-sign" or "christmas-gift" or "newyear-gift" or "newyear-double" or "forum") return;
        if(task.Kind=="quest")
        {
            var action=new ComboBox { ItemsSource=new[]{"接取并完成后交付","仅接取","仅交付已完成任务"},SelectedIndex=Array.IndexOf(new[]{"complete","accept","claim"},options.TaskAction) };
            action.SelectionChanged+=(_,_)=>{if(action.SelectedIndex>=0){options.TaskAction=new[]{"complete","accept","claim"}[action.SelectedIndex];changed();}};
            panel.Children.Add(Field("任务操作",action));
        }
        if(op is "arena" or "pet-arena")
        {
            var mode=new ComboBox { ItemsSource=new[]{"固定次数","按当前剩余免费次数"},SelectedIndex=options.ChallengeCountMode=="available"?1:0 };
            mode.SelectionChanged+=(_,_)=>{options.ChallengeCountMode=mode.SelectedIndex==1?"available":"fixed";changed();};panel.Children.Add(Field("挑战次数方式",mode));
        }
        if(op=="secret-shop")
        {
            var mode=new ComboBox {ItemsSource=new[]{"补足今日 3 次购买","本轮固定购买次数"},
                SelectedIndex=options.FillShopActivity()?0:1};
            var preference=new ComboBox {ItemsSource=new[]{"最省灵魂","优先高摊位"},
                SelectedIndex=options.SecretHighStall==true?1:0};
            var number=NumberEditor(options.Count,task.InstanceId+".daily.count",
                v=>{options.Count=v;changed();},trackDirty:false,maximum:10000,owner:task);
            var field=Field("本轮购买次数",number);
            var price=NumberEditor(options.SecretPriceLimit??0,task.InstanceId+".daily.shopLimit",
                v=>{options.SecretPriceLimit=v;changed();},0,false);
            var countBox=(TextBox)number.Children[0];
            System.Windows.Automation.AutomationProperties.SetName(mode,"神秘商店次数方式");
            System.Windows.Automation.AutomationProperties.SetName(preference,"神秘商店选购偏好");
            System.Windows.Automation.AutomationProperties.SetName(countBox,"神秘商店固定次数");
            System.Windows.Automation.AutomationProperties.SetName((TextBox)price.Children[0],"神秘商店单笔灵魂上限");
            mode.SelectionChanged+=(_,_)=>{
                if(mode.SelectedIndex<0)return;
                options.SecretShopFixed=mode.SelectedIndex==1;
                if(mode.SelectedIndex==0){countBox.Text="3";options.Count=3;}
                field.Visibility=mode.SelectedIndex==0?Visibility.Collapsed:Visibility.Visible;
                changed();
            };
            preference.SelectionChanged+=(_,_)=>{options.SecretHighStall=preference.SelectedIndex==1;changed();};
            field.Visibility=mode.SelectedIndex==0?Visibility.Collapsed:Visibility.Visible;
            panel.Children.Add(FormGrid([Field("次数方式",mode),Field("选购偏好",preference)]));
            panel.Children.Add(field);
            panel.Children.Add(Field("单笔灵魂上限（0 表示不另设上限）",price));
            var explanation=HelpText("最省灵魂会比较当前摊位的单笔总价。优先高摊位会先选上限内已开放的最高档。没有符合条件的商品时停止购买。");
            explanation.Margin=new(0,0,0,12);
            panel.Children.Add(explanation);
        }
        if(op.StartsWith("dice-"))
        {
            var alchemyMode = new ComboBox
            {
                ItemsSource = new[] { "沿用当前存档设置", "获取丹药材料（允许掉落）", "不获取丹药材料（屏蔽掉落）" },
                SelectedIndex = options.ReceiveAlchemyMaterials switch { true => 1, false => 2, _ => 0 }
            };
            System.Windows.Automation.AutomationProperties.SetName(alchemyMode, "骰子丹药材料设置");
            alchemyMode.SelectionChanged += (_, _) =>
            {
                options.ReceiveAlchemyMaterials = alchemyMode.SelectedIndex switch { 1 => true, 2 => false, _ => null };
                changed();
            };
            panel.Children.Add(Field("丹药材料（螺旋地狱 1–4 阶）", alchemyMode));
            bool? currentAlchemy = AccountState.ResourceContext is { } ctx && resourceReadback?.Save == ctx.Save
                ? resourceReadback.ReceiveAlchemyMaterials : null;
            string currentText = currentAlchemy switch
            {
                true => "当前存档设置：获取丹药材料（允许掉落）。",
                false => "当前存档设置：不获取丹药材料（已屏蔽）。",
                _ => "当前存档设置：进入存档同步后可读取。"
            };
            var alchemyHint = HelpText(currentText + " 若修改此项，助手会在投掷前同步保存到游戏系统设置，并同时影响「螺旋地狱」的丹药材料掉落。");
            alchemyHint.Margin = new(0, -6, 0, 12);
            panel.Children.Add(alchemyHint);
        }
        if(op!="dungeon-recipe" && op!="secret-shop" && op is not ("three-stars" or "spiral-five" or "rescue-npc" or "fish-notes" or "fishing" or "summer-points" or "forum" or "time-reset") && !op.StartsWith("wanted") && !op.StartsWith("quest-") && !task.Values.ContainsKey("count"))
            panel.Children.Add(Field(op is "arena" or "pet-arena"?"计划次数（仅固定次数时生效）":"计划次数",NumberEditor(options.Count,task.InstanceId+".daily.count",v=>{ options.Count=v;changed(); },trackDirty:false,maximum:10000,owner:task)));
        if(op=="pet-arena")
        {
            var teams=new List<FrameworkElement>();var selectors=new List<ComboBox>();
            for(int n=0;n<3;n++)
            {
                int index=n;var input=new ComboBox { ItemsSource=HasDailyPetReadback?dailyPets:[],SelectedValuePath="EntityId",SelectedValue=options.PetTeam[n] };
                input.SelectionChanged+=(_,_)=>{if(input.SelectedItem is DailyPet pet){options.PetTeam[index]=pet.EntityId;changed();}};
                selectors.Add(input);teams.Add(Field("出战宠物 "+(n+1),input));
            }
            panel.Children.Add(FormGrid(teams,3));
            var petStatus=Text("请选择三只出战宠物。留空时会使用名为「斗宠1」「斗宠2」「斗宠3」的宠物。",11,false,"MutedBrush");panel.Children.Add(petStatus);
            var load=Button("读取宠物列表",()=>{});load.Click+=async(_,_)=>{
                if(captureDirectory is not null)return;
                if(materialTrialActive || readingResources || AccountState.Account is not {} account || AccountState.ResourceContext is not {} context){petStatus.Text="请先登录并进入存档。";return;}
                load.IsEnabled=false;
                try
                {
                    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(120));
                    var pets=await accountAdapter.ReadDailyPetsAsync(account,context.Save,timeout.Token);if(AccountState.ResourceContext!=context)return;
                    dailyPets=pets;dailyPetsContext=context;
                    if(options.PetTeam.All(string.IsNullOrEmpty) && Enumerable.Range(1,3).All(n=>pets.Count(p=>p.Name=="斗宠"+n)==1))
                    { options.PetTeam=Enumerable.Range(1,3).Select(n=>pets.Single(p=>p.Name=="斗宠"+n).EntityId).ToArray();changed(); }
                    for(int n=0;n<selectors.Count;n++){selectors[n].ItemsSource=pets;selectors[n].SelectedValue=options.PetTeam[n];}
                    petStatus.Text=$"已读取 {pets.Count} 只宠物。"+(options.PetTeam.All(string.IsNullOrEmpty)?"请在上方选择三只不同的宠物。":"请核对上方三只出战宠物。");
                }
                catch(GameAccountSessionExpiredException)
                {
                    if(!accountUiClosed && AccountState.ResourceContext==context) await accountSession.LogoutAsync();
                    petStatus.Text="游戏连接已断开，请重新登录后再读取宠物列表。";
                }
                catch(Exception ex) when(ex is IOException or InvalidDataException or InvalidOperationException or TimeoutException or OperationCanceledException)
                {petStatus.Text="宠物列表读取失败。请同步存档后再试。";}
                finally{load.IsEnabled=true;}
            };load.Loaded+=(_,_)=>{if(captureDirectory is null && !HasDailyPetReadback && AccountState.ResourceContext is not null && !materialTrialActive && !readingResources)load.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));};load.Margin=new(0,10,0,16);panel.Children.Add(load);
        }
        StackPanel destination=panel;
        void Toggle(string label,bool initial,Action<bool> set)
        {
            var box=new CheckBox { Content=label,IsChecked=initial,Margin=new(0,8,0,10) };
            box.Click+=(_,_)=>{set(box.IsChecked==true);changed();};destination.Children.Add(box);
        }
        bool battle=op is "dungeon-recipe" or "theme" or "three-stars" or "spiral-five" or "rescue-npc";
        if(battle && !DailyExecutionCatalog.IsSpiral(task.Kind,task.DefinitionId))
        {
            if(task.DefinitionId is not ("RCP-001" or "RCP-019") && op!="three-stars")
                Toggle("不通关",settings.DoNotClear,v=>settings.DoNotClear=v);
            panel.Children.Add(Field("保留体力",NumberEditor(settings.ReserveStamina,task.InstanceId+".daily.reserve",v=>{settings.ReserveStamina=v;changed();},0,false)));
        }
        if(op=="secret-shop")
            panel.Children.Add(Field("每笔购买间隔 ms",NumberEditor(settings.BetweenRoundsMs,task.InstanceId+".daily.between",v=>{settings.BetweenRoundsMs=v;changed();},0,false,60000,task)));
        else if(op is "arena" or "pet-arena")
            panel.Children.Add(Field("场次间隔 ms",NumberEditor(settings.BetweenRoundsMs,task.InstanceId+".daily.between",v=>{settings.BetweenRoundsMs=v;changed();},0,false,60000,task)));
        else panel.Children.Add(FormGrid([
            Field("结算间隔 ms",SettlementEditor(task, null, changed, trackDirty: false)),
            Field("步骤间等待 ms",NumberEditor(settings.BetweenRoundsMs,task.InstanceId+".daily.between",v=>{settings.BetweenRoundsMs=v;changed();},0,false,60000,task))]));
        var budgets=new StackPanel();destination=budgets;
        if(op!="secret-shop")
        {
            Toggle("允许使用点券",settings.AllowPointCurrency,v=>settings.AllowPointCurrency=v);
            budgets.Children.Add(Field("本项点券上限",NumberEditor(settings.PointBudget,task.InstanceId+".daily.points",v=>{settings.PointBudget=v;changed();},0,false)));
            Toggle("允许消耗道具",options.AllowItems,v=>options.AllowItems=v);
            budgets.Children.Add(Field("道具消耗数量上限",NumberEditor(options.ItemLimit,task.InstanceId+".daily.items",v=>{options.ItemLimit=v;changed();},0,false,10000,task)));
            Toggle("允许消耗联盟贡献",options.AllowContribution,v=>options.AllowContribution=v);
            budgets.Children.Add(Field("贡献消耗上限",NumberEditor(options.ContributionBudget,task.InstanceId+".daily.contribution",v=>{options.ContributionBudget=v;changed();},0,false)));
        }
        var policy=new ComboBox { ItemsSource=new[]{"跳过当前任务，继续下一项","停止整份方案"},SelectedIndex=settings.OnInsufficient=="stop"?1:0 };
        policy.SelectionChanged+=(_,_)=>{settings.OnInsufficient=policy.SelectedIndex==1?"stop":"skip";changed();};budgets.Children.Add(Field("资源或消耗权限不足时",policy));
        panel.Children.Add(new Expander { Header=op=="secret-shop"?"资源不足处理":"消耗与预算",Content=budgets,IsExpanded=settings.AllowPointCurrency || options.AllowItems || options.AllowContribution,Margin=new(0,8,0,16) });
        destination=panel;
        if(task.DefinitionId=="RCP-019")Toggle("每次挑战后自动分解低品质羽毛（雪鸟绿、蓝凫蓝、紫燕紫）",options.DisassembleFeathers,v=>options.DisassembleFeathers=v);
        if(op=="three-stars")Toggle("挑战前提升福禄寿难度",options.UpgradeDifficulty,v=>options.UpgradeDifficulty=v);
    }

    private void EditDailyOperation(TaskInstance source,bool runDirect)
    {
        if(!EditsValid())return;
        var task=source.Copy();task.Enabled=true;var dialog=new AppDialog(this,"配置任务 · "+TaskLabel(task),740);
        BuildDailyOptions(dialog.Body,task,()=>{});
        dialog.AddAction("取消",DialogChoice.Cancel);
        void Finish(DialogChoice choice){ if(!EditsValid() || choice==DialogChoice.Secondary && !CheckDailyTeam(task))return;if(CheckPlanInputs(new RoutinePlan { Tasks=[task] }))dialog.Finish(choice); }
        var join=Button("加入执行方案",()=>Finish(DialogChoice.Primary),!runDirect);join.Margin=new(8,0,0,0);dialog.Actions.Children.Add(join);
        var run=Button("单独启动",()=>Finish(DialogChoice.Secondary),runDirect);run.Margin=new(8,0,0,0);dialog.Actions.Children.Add(run);
        void CheckInputs()
        {
            var invalid = HasInputErrors(task);
            join.IsEnabled = run.IsEnabled = !invalid;
            join.ToolTip = run.ToolTip = invalid ? "请修正标红的参数。" : null;
        }
        dialog.Body.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((_, _) => CheckInputs()), true);
        CheckInputs();
        dialog.ShowDialog();inputErrors.RemoveWhere(k=>k.StartsWith(task.InstanceId.ToString(),StringComparison.Ordinal));
        if(dialog.Choice==DialogChoice.Primary)AddToCurrentPlan(task);
        else if(dialog.Choice==DialogChoice.Secondary)StartStandalone(task);
    }

    private async Task ShowQuestTasksAsync(string group)
    {
        if(captureDirectory is not null)return;
        if(materialTrialActive || readingResources || AccountState.Busy || AccountState.Account is not { } account || AccountState.ResourceContext is not { } context)
        {Notice("进入存档后可读取任务。若有操作正在进行，请完成后再试。");return;}
        readingResources=true;
        QuestOverview board;
        try
        {
            RefreshMaterialIndicators();
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(120));
            board=await accountAdapter.ReadQuestOverviewAsync(account,context.Save,timeout.Token);
        }
        catch(GameAccountSessionExpiredException)
        {
            if(!accountUiClosed && AccountState.ResourceContext==context)
            {
                await accountSession.LogoutAsync();
                Notice("游戏连接已断开，请重新登录后再读取任务。");
            }
            return;
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException or InvalidOperationException or OperationCanceledException or TimeoutException)
        {if(!accountUiClosed)Notice("本次任务列表未能核对，请同步资源后重新读取。");return;}
        finally {readingResources=false;if(!accountUiClosed)RefreshMaterialIndicators();}
        if(!accountUiClosed && AccountState.ResourceContext==context)
            ShowQuestBoard(group,board,context);
    }

    private void ShowQuestBoard(string group,QuestOverview board,GameResourceContext? context,Dictionary<int,QuestSample>? preview=null)
    {
        Dictionary<int,QuestSample> samples=captureDirectory!=null && preview!=null ? preview : [];
        string note="配置奖励来自本地资料，实际以交付回执为准。上次交付仅列同一存档收到的物品，不含战斗掉落。";
        if(context!=null && context==AccountState.ResourceContext)
        {
            try { samples=QuestReceipt.Latest(board,context.Save,ExecutionJournal.Read()); }
            catch(Exception ex) when(ex is IOException or System.Text.Json.JsonException or InvalidDataException or UnauthorizedAccessException)
            { note="历史交付记录读取失败。仍可查看配置奖励编号。"; }
        }
        var dialog=new AppDialog(this,group=="daily"?"日常任务列表":"支线任务列表",840);
        var search=new TextBox {Tag="搜索任务、目标、地点、奖励或编号",MaxLength=96};
        var filter=new ComboBox {ItemsSource=new[]{"全部状态","可交付","已接取，未完成","未接取","已有部分进度","进度待核"},SelectedIndex=0};
        dialog.Body.Children.Add(FormGrid([search,filter]));
        var tally=Text("",13,true,"AccentBrush");tally.Margin=new(0,10,0,8);
        dialog.Body.Children.Add(tally);
        dialog.Body.Children.Add(AppDialog.Label(note+" 右键任务可查看当前操作。"));
        var items=new StackPanel();
        var viewport=Scroll(items);viewport.Height=Math.Min(465,Math.Max(180,SystemParameters.WorkArea.Height-390));
        dialog.Body.Children.Add(viewport);
        bool SameSave()=>context!=null && AccountState.ResourceContext==context && CanReadInventory && captureDirectory==null && !readOnlyUseBuild;
        void Draw()
        {
            items.Children.Clear();
            var visible=board.Filter(group,search.Text,filter.SelectedIndex,samples).ToArray();
            tally.Text=$"显示 {visible.Length} 项 · 可交付 {visible.Count(r=>r.Completed)} 项";
            if(group=="daily")tally.Text+=board.Quota is {} quota ?
                $" · 今日已接取 {quota.Used} 次 · 预计剩余 {quota.Remaining}/{quota.Maximum} 次" :
                " · 今日剩余次数未核实";
            foreach(var row in visible)
            {
                var body=new StackPanel();
                body.Children.Add(Text($"{row.Name} · {row.Id} · {row.StateLabel}",15,true));
                body.Children.Add(Text(row.Description.Replace("<br>","\n"),12,false,"MutedBrush"));
                var reward=row.RewardId is int id ? $"奖励编号 {id}" : "奖励待核";
                body.Children.Add(Text($"目标  {row.Target}  ·  {reward}",12,true));
                if(QuestReward.For(row) is {} prize)
                {
                    body.Children.Add(Text(prize.Place(row.Manual),13,true));
                    var rewardText=Text(prize.Label,13,true,"AccentBrush");
                    if(prize.Items.Length>0)rewardText.ToolTip=string.Join("\n",prize.Items.Select(p=>$"{p.Name}  #{p.Id}"));
                    body.Children.Add(rewardText);
                }
                if(samples.TryGetValue(row.Id,out var sample))body.Children.Add(Text(sample.Label,13,true,"AccentBrush"));
                if(row.Required!=null)body.Children.Add(Text(row.ProgressText,13,true,"AccentBrush"));
                if(row.NeedsProgressCheck)body.Children.Add(Text("请先重新读取任务进度，避免重复挑战。",12,false,"MutedBrush"));
                else if(row.Manual && !row.Completed)body.Children.Add(Text("此项需在游戏内完成，完成后重新读取并交付。",12,false,"AccentBrush"));
                void Submit(string action)
                {
                    if(!SameSave()) { Notice("当前存档已变化或正在执行，请重新读取任务。");return; }
                    dialog.Finish(DialogChoice.Primary);
                    StartStandalone(row.Draft(action));
                }
                var tools=new WrapPanel {Margin=new(0,10,0,0)};
                var accept=Button("接取",()=>Submit("accept"));accept.IsEnabled=SameSave() && !row.Accepted;
                var claim=Button("交付",()=>Submit("claim"));claim.IsEnabled=SameSave() && row.Completed;
                tools.Children.Add(accept);tools.Children.Add(claim);
                if(row.CanComplete)
                {
                    var run=Button("启动功能",()=>{
                        if(!SameSave())return;
                        dialog.Finish(DialogChoice.Primary);EditDailyOperation(row.Draft("complete"),true);
                    },true);
                    run.IsEnabled=SameSave();tools.Children.Add(run);
                }
                var add=Button("加入方案",()=>{
                    if(captureDirectory!=null || context==null || AccountState.ResourceContext!=context)return;
                    dialog.Finish(DialogChoice.Primary);
                    if(row.Manual)AddToCurrentPlan(row.Draft(row.Completed?"claim":"accept"));
                    else EditDailyOperation(row.Draft("complete"),false);
                });
                add.IsEnabled=context!=null && !row.NeedsProgressCheck && (!row.Manual || !row.Accepted || row.Completed) && Plan.Tasks.Count<500;
                if(row.Manual)add.Content=row.Completed?"加入交付":"加入接取";
                tools.Children.Add(add);body.Children.Add(tools);
                var card=Card(body);card.Margin=new(0,8,0,0);items.Children.Add(card);
                var menu=new ContextMenu();
                menu.Items.Add(new MenuItem {Header=$"{row.Name} · #{row.Id}",IsEnabled=false});
                foreach(Button operation in tools.Children)
                {
                    var command=new MenuItem {Header=operation.Content};
                    command.SetBinding(MenuItem.IsEnabledProperty,new System.Windows.Data.Binding("IsEnabled"){Source=operation});
                    command.Click+=(_,_)=>{
                        if(operation.IsEnabled && dialog.IsVisible && card.IsVisible)
                            operation.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    };
                    menu.Items.Add(command);
                }
                card.ContextMenu=menu;
            }
            if(visible.Length==0)items.Children.Add(AppDialog.Label("当前没有符合条件的任务。"));
            viewport.ScrollToTop();
        }
        search.TextChanged+=(_,_)=>Draw();filter.SelectionChanged+=(_,_)=>Draw();
        Draw();dialog.AddAction("关闭",DialogChoice.Cancel);dialog.ShowDialog();
    }
}
