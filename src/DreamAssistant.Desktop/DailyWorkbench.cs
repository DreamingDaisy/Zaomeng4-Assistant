using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    // Only the selector gets the display suffix. Saved teams keep the original entity keys.
    private sealed record PetChoice(string EntityId,string Label)
    {
        public override string ToString()=>Label;
    }
    private static PetChoice[] PetChoices(DailyPetRoster roster)
    {
        var duplicates=roster.Pets.GroupBy(p=>(p.Name,p.Level)).Where(g=>g.Count()>1)
            .SelectMany(g=>g.OrderBy(p=>p.EntityId,StringComparer.Ordinal)
                .Select((p,i)=>(p.EntityId,Index:i+1))).ToDictionary(x=>x.EntityId,x=>x.Index);
        return roster.Pets.Select(p=>{
            string label=p.ToString();
            if (duplicates.TryGetValue(p.EntityId,out int number))
            {
                label+=$" · 同名 {number}";
                int slot=Array.IndexOf(roster.Team,p.EntityId);
                if (slot>=0) label+=$"（阵容 {slot+1}）";
            }
            return new PetChoice(p.EntityId,label);
        }).ToArray();
    }
    private long petReadVersion;
    private DailyPetRoster? dailyPetRoster;
    private GameResourceContext? dailyPetsContext;
    private DailyPetRoster? CurrentRoster=>AccountState.ResourceContext is {} context && dailyPetsContext==context ? dailyPetRoster : null;
    private bool CheckDailyTeam(TaskInstance task)
    {
        if(DailyExecutionCatalog.Definition(task)?.Operation!="pet-arena")return true;
        if(AccountState.ResourceContext is null){Notice("请先登录并进入存档。");return false;}
        var ids=task.Daily.PetTeam;
        // The worker reads the current save again before starting a challenge.
        // Quick daily has no need to open the settings dialog first.
        if(ids.All(string.IsNullOrEmpty))return true;
        if(ids.Any(string.IsNullOrWhiteSpace) || ids.Distinct().Count()!=3 ||
            (CurrentRoster is { } roster && ids.Any(id=>!roster.Pets.Any(p=>p.EntityId==id))))
        {Notice("请选择本存档的三只不同宠物，或改为跟随游戏内斗宠阵容。");return false;}
        return true;
    }
    private static string DailyHint(TaskInstance task)
    {
        var operation=DailyExecutionCatalog.Definition(task)?.Operation??DailyExecutionCatalog.Find(task)?.Key;
        if (DailyExecutionCatalog.IsAdventure(task) && !DailyExecutionCatalog.IsLegacyDice(task.DefinitionId))
            return "可选 4399、9981 或 2026 冒险，默认领取后投掷全部已有骰子。建议放在其他任务后、活跃奖励前。";
        if (operation!=null && DailyExecutionCatalog.IsLiveness(operation))
            return "先领已完成任务的活跃度，再按最新日、周积分领宝箱。建议放在方案末尾。";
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
            "pet-arena"=>"默认按游戏内斗宠阵容出战，也可手动选择三只宠物。追加场次需另行授权并设置点券预算。",
            "arena"=>"可以设置固定场次，或用完剩余免费次数。需要追加时，可单独开启点券并设置预算。",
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

    private ComboBox AddDiceMaterialChoice(StackPanel panel,DailyOptions options,Action changed)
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
        return alchemyMode;
    }

    private void BuildAdventureOptions(StackPanel panel, TaskInstance task, Action changed)
    {
        var options=task.Daily;
        int[] boards=[4399,9981,2026];
        var mode=new ComboBox
        {
            ItemsSource=new[]{"仅领取","仅投掷","领取后投掷指定次数","领取后投掷全部已有骰子"},
            SelectedIndex=options.AdventureMode switch { null=>0,"claim-roll"=>2,"claim-stock"=>3,_=>1 }
        };
        var board=new ComboBox
        {
            ItemsSource=boards.Select(id=>$"{id} 冒险").ToArray(),
            SelectedIndex=Array.IndexOf(boards,DailyExecutionCatalog.Board(task))
        };
        System.Windows.Automation.AutomationProperties.SetName(mode,"冒险执行方式");
        System.Windows.Automation.AutomationProperties.SetName(board,"投掷棋盘");
        panel.Children.Add(FormGrid([Field("执行方式",mode),Field("投掷棋盘",board)]));
        var hint=HelpText("");
        panel.Children.Add(hint);
        var use=new CheckBox { Content="允许消耗背包中的骰子", IsChecked=options.AllowItems, Margin=new(0,12,0,8) };
        panel.Children.Add(use);
        var stock=new CheckBox { Content="仅投掷时用完已有骰子（不超过上限）",IsChecked=options.AdventureMode=="stock",Margin=new(0,4,0,8) };
        panel.Children.Add(stock);
        var cap=NumberEditor(Math.Max(1,options.ItemLimit),task.InstanceId+".daily.items",v=>{options.ItemLimit=v;changed();},1,false,10000,task);
        var count=NumberEditor(options.Count,task.InstanceId+".daily.count",v=>{
            // The hidden count is reset to 1 in stock mode. That programmatic
            // edit must not change the separately authorized spending limit.
            if(options.AdventureMode!="stock" && options.ItemLimit==options.Count && use.IsChecked==true)
                ((TextBox)cap.Children[0]).Text=v.ToString(CultureInfo.InvariantCulture);
            options.Count=v;changed();
        },1,false,10000,task);
        var countField=Field("计划投掷次数",count);
        var inputs=FormGrid([countField,Field("本次最多消耗（枚）",cap)]);
        panel.Children.Add(inputs);
        var policy=new ComboBox { ItemsSource=new[]{"跳过当前任务，继续下一项","停止整份方案"}, SelectedIndex=task.Settings.OnInsufficient=="stop"?1:0 };
        policy.SelectionChanged+=(_,_)=>{task.Settings.OnInsufficient=policy.SelectedIndex==1?"stop":"skip";changed();};
        var policyField=Field("骰子或背包空间不足时",policy);
        panel.Children.Add(policyField);
        var detail=new StackPanel();
        var alchemy=AddDiceMaterialChoice(detail,options,()=>{
            if (options.AdventureMode!=null) options.AdventureBoard=boards[board.SelectedIndex];
            changed();
        });
        var extra=new Expander { Header="丹药材料设置", Content=detail, IsExpanded=options.ReceiveAlchemyMaterials.HasValue };
        panel.Children.Add(extra);
        void ShowMode()
        {
            bool rolls=mode.SelectedIndex>0;
            bool all=mode.SelectedIndex==3;
            board.IsEnabled=rolls;
            use.Visibility=policyField.Visibility=extra.Visibility=rolls?Visibility.Visible:Visibility.Collapsed;
            stock.Visibility=mode.SelectedIndex==1?Visibility.Visible:Visibility.Collapsed;
            inputs.Visibility=rolls && !all?Visibility.Visible:Visibility.Collapsed;
            countField.Visibility=options.AdventureMode=="stock"?Visibility.Collapsed:Visibility.Visible;
            inputs.IsEnabled=stock.IsEnabled=use.IsChecked==true;
            hint.Text=mode.SelectedIndex switch
            {
                0=>"仅领取当前已达成的免费在线奖励，不投掷、不等待，也不购买骰子。",
                1=>"不领取奖励。仅在选定棋盘投掷，按库存和上限停止，不购买骰子。",
                2=>"先领取可领的免费骰子，再按指定次数投掷。暂无可领时只使用已有骰子。",
                _=>"先领取当前免费的骰子，再读取实际库存，在所选棋盘投完已有骰子。暂无可领也会使用库存。每批最多投掷 9,999 次。"
            }+(rolls?" 请预留 1 格道具背包，不花点券。":"");
            if (rolls)
                hint.Text+=(KnownDiceStock is long n ? $" 当前库存 {n:N0} 枚，各棋盘共用。" : " 库存未核实，投掷前会重新读取。")+
                    (use.IsChecked==true ? "" : " 请勾选下方消耗权限，或改为仅领取。");
        }
        void ChangeMode()
        {
            if(mode.SelectedIndex<0)return;
            var previous=options.AdventureMode;
            options.AdventureMode=mode.SelectedIndex switch
            {
                0=>null,1=>stock.IsChecked==true?"stock":"roll",2=>"claim-roll",_=>"claim-stock"
            };
            if(mode.SelectedIndex==0 || (previous!="claim-stock" && mode.SelectedIndex==3))
                use.IsChecked=false;
            options.AdventureBoard=mode.SelectedIndex==0?null:boards[board.SelectedIndex];
            if(mode.SelectedIndex==0)
            {
                options.ReceiveAlchemyMaterials=null;
                alchemy.SelectedIndex=0;
            }
            options.AllowItems=use.IsChecked==true;
            if(previous=="claim-stock" || mode.SelectedIndex is 0 or 3 || !options.AllowItems)
            {
                ((TextBox)count.Children[0]).Text="1";
                ((TextBox)cap.Children[0]).Text="1";
                options.Count=1;
                // Setting Text to an already displayed "1" raises no change event.
                // Discard the stock budget even when the text did not change.
                options.ItemLimit=1;
            }
            if(options.AdventureMode=="stock") ((TextBox)count.Children[0]).Text="1";
            if(!options.AllowItems)options.ItemLimit=0;
            else if(mode.SelectedIndex==3)options.ItemLimit=9999;
            else if(options.ItemLimit==0)options.ItemLimit=1;
            ShowMode();changed();
        }
        mode.SelectionChanged+=(_,_)=>ChangeMode();
        stock.Click+=(_,_)=>ChangeMode();
        use.Click+=(_,_)=>ChangeMode();
        board.SelectionChanged+=(_,_)=>{
            if(board.SelectedIndex<0 || mode.SelectedIndex==0)return;
            options.AdventureBoard=boards[board.SelectedIndex];changed();
        };
        ShowMode();
    }

    private void BuildDailyOptions(StackPanel panel,TaskInstance task,Action changed,
        Func<CancellationToken,Task<DailyPetRoster>>? readPets=null)
    {
        if (DailyExecutionCatalog.IsAdventure(task) && !DailyExecutionCatalog.IsLegacyDice(task.DefinitionId))
        { BuildAdventureOptions(panel,task,changed);return; }
        var definition=DailyExecutionCatalog.Definition(task);
        if(definition is null)
        { panel.Children.Add(Text(task.DefinitionId=="BTN-370062323" || DailyExecutionCatalog.Find(task)?.Key is "liveness-shortcut" or "liveness-recipe" ?DailyHint(task):"按顺序领取免费奖励。",12,false,"MutedBrush"));return; }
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
        if(op.StartsWith("dice-")) AddDiceMaterialChoice(panel,options,changed);
        if(op!="dungeon-recipe" && op!="secret-shop" && op is not ("three-stars" or "spiral-five" or "rescue-npc" or "fish-notes" or "fishing" or "summer-points" or "forum" or "time-reset") && !op.StartsWith("wanted") && !op.StartsWith("quest-") && !task.Values.ContainsKey("count"))
            panel.Children.Add(Field(op is "arena" or "pet-arena"?"计划次数（仅固定次数时生效）":"计划次数",NumberEditor(options.Count,task.InstanceId+".daily.count",v=>{ options.Count=v;changed(); },trackDirty:false,maximum:10000,owner:task)));
        if(op=="pet-arena")
        {
            var teams=new List<FrameworkElement>();var selectors=new List<ComboBox>();
            var follow=new CheckBox { Content="跟随游戏内斗宠阵容", IsChecked=options.PetTeam.All(string.IsNullOrEmpty), Margin=new(0,0,0,12) };
            panel.Children.Add(follow);
            var petStatus=Text("",12,false,"MutedBrush");
            bool displaying=false;
            var teamKey=task.InstanceId+".daily.team";
            void ValidateTeam()
            {
                bool invalid=follow.IsChecked!=true &&
                    (options.PetTeam.Any(string.IsNullOrWhiteSpace) || options.PetTeam.Distinct().Count()!=3);
                if (invalid) inputErrors.Add(teamKey); else inputErrors.Remove(teamKey);
                petStatus.SetResourceReference(TextBlock.ForegroundProperty,invalid?"ErrorBrush":"MutedBrush");
                if(follow.IsChecked!=true)
                    petStatus.Text=invalid ? "请选满三只不同的宠物，或重新勾选「跟随游戏内斗宠阵容」。"
                        : "使用手动指定的三只宠物，每只至少 30 级。";
            }
            void RenderTeam(DailyPetRoster? roster)
            {
                bool auto=follow.IsChecked==true;
                string[] team=auto ? roster?.Team??[] : options.PetTeam;
                PetChoice[] choices=roster==null ? [] : PetChoices(roster);
                displaying=true;
                try
                {
                    for(int i=0;i<selectors.Count;i++)
                    {
                        selectors[i].ItemsSource=choices;
                        selectors[i].SelectedValue=team.ElementAtOrDefault(i);
                        selectors[i].IsEnabled=!auto && roster!=null;
                    }
                }
                finally { displaying=false; }
                petStatus.Text=!auto ? "手动指定优先。请选择当前存档的三只不同宠物，每只至少 30 级。" :
                    roster?.Source switch
                    {
                        "game"=>"已按游戏内斗宠阵容预览。每次开始前重新核对，不会修改游戏布阵。",
                        "named"=>"未设置游戏阵容，将使用名为「斗宠1」「斗宠2」「斗宠3」的宠物。",
                        "invalid"=>"游戏阵容不完整或宠物已不在本存档。请重新布阵或取消勾选后手动选择。",
                        "none"=>"未找到游戏阵容或命名队伍。请在游戏内布阵或取消勾选后手动选择。",
                        _=>"开始时读取当前存档的斗宠阵容。未布阵时尝试「斗宠1」「斗宠2」「斗宠3」命名队伍。"
                    };
            }
            for(int n=0;n<3;n++)
            {
                int index=n;var input=new ComboBox { SelectedValuePath="EntityId" };
                input.SelectionChanged+=(_,_)=>{
                    if(!displaying && follow.IsChecked!=true && input.SelectedItem is PetChoice pet)
                    { options.PetTeam[index]=pet.EntityId;ValidateTeam();changed(); }
                };
                selectors.Add(input);teams.Add(Field("出战宠物 "+(n+1),input));
            }
            follow.Click+=(_,_)=>{
                options.PetTeam=follow.IsChecked!=true && CurrentRoster is {Team.Length:3} roster
                    ? [..roster.Team] : ["","",""];
                RenderTeam(CurrentRoster);ValidateTeam();changed();
            };
            panel.Children.Add(FormGrid(teams,3));
            panel.Children.Add(petStatus);
            RenderTeam(CurrentRoster);
            var load=Button("读取宠物列表",()=>{});
            async Task RefreshPets()
            {
                if(captureDirectory!=null && readPets==null || !load.IsEnabled)return;
                if(materialTrialActive || readingResources || AccountState.Account is not {} account || AccountState.ResourceContext is not {} context){petStatus.Text="请先登录并进入存档。";return;}
                long version=++petReadVersion;
                load.IsEnabled=false;
                dailyPetRoster=null;dailyPetsContext=null;
                RenderTeam(null);
                petStatus.Text="正在读取当前存档的宠物和斗宠阵容…";
                try
                {
                    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(120));
                    var roster=await (readPets?.Invoke(timeout.Token) ??
                        accountAdapter.ReadDailyPetsAsync(account,context.Save,timeout.Token));
                    if(version!=petReadVersion || AccountState.ResourceContext!=context || accountUiClosed) return;
                    dailyPetRoster=roster;dailyPetsContext=context;
                    if(!load.IsLoaded)return;
                    RenderTeam(roster);
                    if(inputErrors.Contains(teamKey))ValidateTeam();
                    if(follow.IsChecked!=true && options.PetTeam.Any(id=>id.Length>0 && !roster.Pets.Any(p=>p.EntityId==id)))
                        petStatus.Text="手动指定的宠物已不在当前列表，请重新选择。";
                }
                catch(GameAccountSessionExpiredException)
                {
                    if(version!=petReadVersion || accountUiClosed || AccountState.ResourceContext!=context)return;
                    await accountSession.LogoutAsync();
                    petStatus.Text="游戏连接已断开，请重新登录后再读取宠物列表。";
                }
                catch(Exception ex) when(ex is IOException or InvalidDataException or InvalidOperationException or TimeoutException or OperationCanceledException)
                {
                    if(version!=petReadVersion || AccountState.ResourceContext!=context)return;
                    RenderTeam(null);
                    petStatus.Text="宠物列表读取失败。请点击「读取宠物列表」重试。";
                }
                finally{load.IsEnabled=true;}
            }
            load.Click+=async(_,_)=>await RefreshPets();
            async void OnFirstLoad(object sender,RoutedEventArgs e)
            {
                load.Loaded-=OnFirstLoad;
                if((captureDirectory==null || readPets!=null) && AccountState.ResourceContext!=null && !materialTrialActive && !readingResources)
                    await RefreshPets();
            }
            load.Loaded+=OnFirstLoad;
            load.Margin=new(0,10,0,16);panel.Children.Add(load);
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

    private static bool ReadyToRoll(AppDialog dialog, TaskInstance task)
    {
        if (DailyExecutionCatalog.AdventureBlocker(task) is not { } reason) return true;
        AppDialog.ShowMessage(dialog,"请核对冒险设置",reason);
        return false;
    }

    private void EditDailyOperation(TaskInstance source,bool runDirect)
    {
        if(!EditsValid())return;
        var task=source.Copy();task.Enabled=true;var dialog=new AppDialog(this,"配置任务 · "+TaskLabel(task),740);
        dialog.AddAction("取消",DialogChoice.Cancel);
        void Finish(DialogChoice choice)
        {
            if(!EditsValid() || choice==DialogChoice.Secondary && !CheckDailyTeam(task))return;
            if(!ReadyToRoll(dialog,task))return;
            if (choice==DialogChoice.Primary && TaskCapacityReason(1) is { } full)
            { AppDialog.ShowMessage(dialog,"方案容量不足",full); return; }
            if(CheckPlanInputs(new RoutinePlan { Tasks=[task] }))dialog.Finish(choice);
        }
        var join=Button("加入执行方案",()=>Finish(DialogChoice.Primary),!runDirect);join.Margin=new(8,0,0,0);dialog.Actions.Children.Add(join);
        var run=Button("单独启动",()=>Finish(DialogChoice.Secondary),runDirect);run.Margin=new(8,0,0,0);dialog.Actions.Children.Add(run);
        void CheckInputs()
        {
            string? reason = HasInputErrors(task) ? "请修正标红的参数。" : DailyExecutionCatalog.AdventureBlocker(task);
            join.IsEnabled = run.IsEnabled = reason==null;
            join.ToolTip = run.ToolTip = reason;
            ToolTipService.SetShowOnDisabled(join,true);
            ToolTipService.SetShowOnDisabled(run,true);
        }
        BuildDailyOptions(dialog.Body,task,CheckInputs);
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
        var viewport=Scroll(items);viewport.Height=Math.Min(465,Math.Max(180,WindowSizing.Area(this).Height-390));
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
