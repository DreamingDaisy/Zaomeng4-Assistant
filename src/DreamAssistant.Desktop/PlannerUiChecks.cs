using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    // In-process control/event checks on the capture-only in-memory fixture.
    // This does not automate the OS or connect to any game process.
    private sealed class IconFixture(byte[] png):System.Net.Http.HttpMessageHandler
    {
        internal readonly List<Uri> Calls=[];
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request,CancellationToken token)
        {
            var url=request.RequestUri!;
            Calls.Add(url);
            return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK){
                Content=new System.Net.Http.ByteArrayContent(url.AbsolutePath.EndsWith("/999.png")?[1,2,3]:png)
            });
        }
    }

    private async Task RunPlannerUiChecksAsync()
    {
        var results = new List<string>();
        var tasks = Plan.Tasks.ToList();
        var selected = selectedTask;
        var events = localEvents.ToList();
        bool previousDirty = dirty;
        string previousStatus = FooterStatus.Text;
        void Require(bool condition, string name)
        { if (!condition) throw new InvalidDataException("UI check failed: " + name); results.Add(name); }
        try
        {
            foreach (var pair in new[] { (RoutineNav, "routine"), (EventsNav, "events"), (InventoryNav, "inventory"), (CompanionsNav, "companions"), (FarmingNav, "farming"), (DailyNav, "daily") })
            {
                pair.Item1.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Require(page == pair.Item2 && PageHost.Children.Count == 1, "navigation_" + pair.Item2);
            }
            await CheckWorkAreasAsync(Require);
            await CheckShellPolishAsync(Require);
            CheckEventCards(Require);
            dirty = previousDirty;
            FooterStatus.Text = previousStatus;
            await CheckLivePagesAsync(Require);
            Go("routine"); UpdateLayout();
            var tabs = Descendants<Button>(PageHost).Where(b => b.Style == Resource<Style>("UnderlineTabButton"))
                .Select(b => b.Content as string);
            Require(tabs.SequenceEqual(["普通任务", "生存大冒险", "悬赏任务", "联盟增益", "次数重置", "方案任务库"]) &&
                !Descendants<Button>(PageHost).Any(b => b.Content is "活动任务" or "九转炼丹" or "炼丹练习") &&
                !VisibleFeatures().Any(f=>f.OriginalControlId==372553779) &&
                !BuildJumpCommands().Any(c=>c.Label=="九转炼丹"),
                "expired_activity_and_alchemy_tabs_hidden_from_routine_ui");
            Require(Descendants<TextBlock>(PageHost).Select(t => t.Text).Where(RoutineOrder.Contains).SequenceEqual(RoutineOrder),
                "ordinary_daily_cards_follow_priority_order");
            // Exercise the archived tool only under a synthetic open period.
            var alchemyTime=RoutineNow.At;
            testMoment=new RoutineMoment(alchemyTime,RoutineCalendar.Parse(System.Text.Json.JsonSerializer.SerializeToElement(
                new[]{new {key="alchemy",start=alchemyTime.AddMinutes(-1),end=alchemyTime.AddMinutes(1),days=new[]{0,1,2,3,4,5,6}}})));
            RenderPage(); UpdateLayout();
            Require(VisibleFeatures().Any(f=>f.OriginalControlId==372553779) &&
                BuildJumpCommands().Any(c=>c.Label=="九转炼丹"),"alchemy_verified_window_has_one_destination");
            Descendants<Button>(PageHost).Single(b=>Equals(b.Content,"九转炼丹"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            UpdateLayout();
            var alchemyInput = Descendants<TextBox>(PageHost).Single(t => AutomationProperties.GetName(t) == "炼丹棋盘输入");
            Require(Descendants<Button>(PageHost).Where(b=>b.Content is "免费正式局" or "在线练习" or "继续正式局" or "核对对局")
                .All(b=>!b.IsEnabled),"alchemy_fixture_cannot_start_real_game");
            Require(Descendants<TextBlock>(PageHost).Any(t=>t.Text.Contains("已读取活动档期")),
                "alchemy_verified_window_disclosure");
            WithAutoDialog(() => Descendants<Button>(PageHost).Single(b=>Equals(b.Content,"计时练习"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)), "关闭", dialog =>
            {
                void Tap(string name) => Descendants<Button>(dialog).Single(b=>Equals(b.Content,name))
                    .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Tap("开始");
                var cells=Descendants<Button>(dialog).Where(b=>AutomationProperties.GetName(b).StartsWith("丹炉位置 ")).ToArray();
                Require(cells.Length==30 && cells.All(c=>c.IsEnabled),"alchemy_practice_has_thirty_active_tiles");
                cells[0].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("丹气 1 ·")),"alchemy_manual_tile_updates_score");
                Tap("自动落子"); Tap("停止自动");
                var progressLog=(TextBox)Descendants<Expander>(dialog).Single(t=>Equals(t.Header,"本局落子记录")).Content;
                Require(progressLog.IsReadOnly && progressLog.Text.Contains("第 1 步") &&
                    progressLog.Text.Contains("最高 1 阶") && progressLog.Text.Contains("已停止自动落子"),"alchemy_move_feedback");
                Require(Descendants<ComboBox>(dialog).Single(t=>AutomationProperties.GetName(t)=="达标结算").SelectedIndex==4 &&
                    Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("常规模式")),"alchemy_goal_and_strategy");
                Descendants<Expander>(dialog).Single(t=>Equals(t.Header,"本局落子记录")).IsExpanded=true;
                dialog.UpdateLayout();
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"alchemy-practice.png"));
                Tap("结算本局");
                Require(!Descendants<Button>(dialog).Any(b=>Equals(b.Content,"核对奖励到账") && b.IsVisible),
                    "alchemy_practice_cannot_verify_real_rewards");
                Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("练习结束")),"alchemy_practice_finishes_without_reward");
            });
            alchemyInput.Text = "1 1\nX .";
            Require(Descendants<TextBlock>(PageHost).Any(t => t.Text == "2 行 × 2 列 · 空格 1 · 丹渣 1") &&
                Descendants<TextBlock>(PageHost).Any(t => t.Text == "1 阶 × 2"), "alchemy_preview_counts_board_slots_and_tiers");
            alchemyInput.Text = "1 2\n3";
            Require(Descendants<TextBlock>(PageHost).Any(t => t.Text.Contains("相同的格数")), "alchemy_preview_rejects_uneven_boards");
            testMoment=null;
            RenderPage(); UpdateLayout();
            Require(routineGroup=="普通任务" && !Descendants<Button>(PageHost).Any(b=>b.Content is "计时练习" or "九转炼丹" or "炼丹练习"),
                "alchemy_expiry_returns_to_daily_without_stale_preview");
            Descendants<Button>(PageHost).Single(b => Equals(b.Content, "生存大冒险"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            UpdateLayout();
            var manualSurvival=Descendants<Expander>(PageHost).Single(e=>Equals(e.Header,"高级工具 · 手动离线推算（可选）"));
            Require(!manualSurvival.IsExpanded && !Descendants<Button>(PageHost).Single(b=>Equals(b.Content,"一键完成今日冒险")).IsEnabled,
                "survival_free_action_visible_and_gated_when_offline");
            Require(Descendants<TextBlock>(PageHost).Any(t => t.Text == "请先在右上角「登录游戏」并选定存档，即可一键完成今日冒险。") &&
                SurvivalResult(new(Guid.NewGuid(), "生存大冒险", 2, 2, 2, "completed", DailySteps:
                [new(Guid.NewGuid(), "题目", "confirmed", null, [], Detail: "第 10 题选 2；本题积分：19；累计积分：94；本局已结束，未重开。")]))
                == "已完成 · 累计积分：94。详细逐题记录可在「运行记录」查看。", "survival_offline_hint_and_final_score");
            manualSurvival.IsExpanded=true;
            UpdateLayout();
            // CalculateAsync ignores a result when its dynamically added panel hasn't loaded.
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Require(Descendants<ComboBox>(PageHost).Single(c => AutomationProperties.GetName(c) == "初始属性模板").Items.Count == 7,
                "survival_preview_opens_with_official_starting_attributes");
            Require(Descendants<Button>(PageHost).All(button => !Equals(button.Content, "生存冒险")),
                "survival_deduplicates_routine_navigation");
            var survivalQuestions = Descendants<TextBox>(PageHost).Single(t => AutomationProperties.GetName(t) == "推衍题目编号");
            var questionIndex = Descendants<ComboBox>(PageHost).Single(c => AutomationProperties.GetName(c) == "题目索引");
            Require(questionIndex.Items.Count == 41 && survivalQuestions.Text.Length == 0,
                "survival_local_question_index_and_empty_input");
            questionIndex.SelectedIndex = 0;
            Descendants<Button>(PageHost).Single(b => Equals(b.Content, "加入题目"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Require(survivalQuestions.Text == "1001", "survival_picks_a_question_in_order");
            var calculate = Descendants<Button>(PageHost).Single(b => Equals(b.Content, "开始本地推衍"));
            survivalQuestions.Text = "0";
            calculate.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Require(Descendants<TextBlock>(PageHost).Any(t => t.Text.Contains("本地规则表中的题目编号")),
                "survival_preview_warns_about_unknown_questions");
            var ids = new[] { 1001, 2005, 2008, 3003, 3004, 3009, 4001, 4002, 4006, 5004 };
            var route = SurvivalPreview.Solve(ids, SurvivalAttributes.From(SurvivalPreview.Starters[0].Values));
            Require(route is { Score: 94, FinalAttributes.Health: 3 } &&
                route.Steps.Select(step => step.Answer).SequenceEqual(new[] { 1, 1, 2, 1, 1, 2, 1, 1, 2, 2 }) &&
                route.Steps.Sum(step => step.Score) == route.Score &&
                route.Steps.Zip(route.Steps.Skip(1)).All(pair => pair.First.After == pair.Second.Before) &&
                SurvivalPreview.Solve([1001], new(0, 4, 4, 4, 4, 4)) is null,
                "survival_local_solves_ten_question_replay_and_respects_zero_health");
            survivalQuestions.Text = string.Join("，", ids);
            calculate.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (!calculate.IsEnabled && DateTime.UtcNow < deadline) await Task.Delay(15);
            UpdateLayout();
            Require(calculate.IsEnabled &&
                Descendants<TextBlock>(PageHost).Count(t => t.Text.StartsWith("最高分路线 ·", StringComparison.Ordinal)) == 1 &&
                Descendants<TextBlock>(PageHost).Any(t => t.Text.Contains("预计 94 分 · 剩余生命 3")) &&
                Descendants<Button>(PageHost).All(button => !Equals(button.Content, "比较候选路线") && !Equals(button.Content, "采用为本地路线")),
                "survival_shows_only_the_highest_score_route");
            Descendants<Expander>(PageHost).Single(expander => Equals(expander.Header, "逐题推衍明细")).IsExpanded = true;
            UpdateLayout();
            Require(Descendants<TextBlock>(PageHost).Any(t => t.Text.Contains("题目 5004 · 选项 2 · 成功 · +19 分 · 累计 94 分")),
                "survival_shows_the_selected_route_steps");
            var survivalScroll = Descendants<ScrollViewer>(PageHost).Single(v => v.Content == routineItems);
            survivalScroll.ScrollToVerticalOffset(manualSurvival.TranslatePoint(new Point(), routineItems!).Y - 12);
            UpdateLayout();
            Capture(Path.Combine(captureDirectory!, "survival-local-light.png"));
            var practiceChoices=Descendants<TextBox>(PageHost).Single(t=>AutomationProperties.GetName(t)=="离线试算答案");
            practiceChoices.Text="1121121122";
            calculate.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            deadline = DateTime.UtcNow.AddSeconds(5);
            while (!calculate.IsEnabled && DateTime.UtcNow < deadline) await Task.Delay(15);
            UpdateLayout();
            Require(Descendants<TextBlock>(PageHost).Any(t=>t.Text.StartsWith("离线自选路线") && t.Text.Contains("94 分")),
                "survival_selected_answers_offline_only");
            practiceChoices.Clear();
            survivalQuestions.Text = "1002, 1003";
            Require(Descendants<TextBlock>(PageHost).All(t => !t.Text.StartsWith("最高分路线 ·", StringComparison.Ordinal)),
                "survival_input_change_clears_stale_route");
            routineGroup = "普通任务";
            await CheckOnboardingAsync(Require);
            Go("settings"); UpdateLayout();
            Require(onlineIcons==null && Descendants<CheckBox>(PageHost).Any(b=>b.Content?.ToString()?.StartsWith("缺图时从 4399")==true &&
                b.IsChecked==false && !b.IsEnabled),"online_icons_opt_in_and_offline_isolation");
            Require(Descendants<Expander>(PageHost).Any(expander => Equals(expander.Header, "旧版 日常迁移")),
                "legacy_daily_migration_is_available_in_settings");
            RoutinePlan? adoptedLegacyPlan = null;
            var migrationPane = BuildLegacyMigrationPane(plan => adoptedLegacyPlan = plan);
            PageHost.Children.Clear(); PageHost.Children.Add(migrationPane); UpdateLayout();
            var legacyInput = Descendants<TextBox>(migrationPane).Single(t => AutomationProperties.GetName(t) == "旧版 日常键值");
            var legacyPreview = Descendants<Button>(migrationPane).Single(button => Equals(button.Content, "预览迁移"));
            var legacySave = Descendants<Button>(migrationPane).Single(button => Equals(button.Content, "另存本地方案"));
            var legacyRows = Descendants<ListBox>(migrationPane).Single();
            legacyInput.Text = ".自动周末双倍.是否开启=1\n.周末双倍.是否开启=0\n[未知节]\n未知键=代表原始输入的样例";
            legacyPreview.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Require(!legacySave.IsEnabled && legacyRows.Items.Cast<string>().Count(line => line.Contains("键值冲突")) == 2 &&
                !legacyRows.Items.Cast<string>().Any(line => line.Contains("代表原始输入的样例")),
                "legacy_daily_preview_blocks_alias_conflicts_and_masks_unknown_values");
            legacyInput.Text = ".自动周末双倍.是否开启=1\n.周末双倍.是否开启=1\n.自动竞技场.是否开启=0";
            legacyPreview.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Require(legacySave.IsEnabled && legacyRows.Items.Cast<string>().Count(line => line.Contains("重复值已合并")) == 1,
                "legacy_daily_preview_merges_identical_aliases");
            legacySave.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Require(adoptedLegacyPlan is { Tasks.Count: 35 } &&
                adoptedLegacyPlan.Tasks.Single(task => task.DefinitionId == "BTN-370062323").Enabled &&
                !adoptedLegacyPlan.Tasks.Single(task => task.DefinitionId == "RCP-002").Enabled,
                "legacy_daily_preview_creates_a_separate_plan_with_verified_values");
            legacyInput.Text = ".自动周末双倍.是否开启=9";
            Require(!legacySave.IsEnabled, "legacy_daily_input_change_invalidates_the_previous_preview");
            Go("companions");
            Require(companionGroup == "宠物背包" && !Descendants<Button>(PageHost).Any(b =>
                b.Content is "捕捉宠物" or "捕捉坐骑" or "开始前台捕捉" or "记录捕捉前背包" or "核对捕捉结果"),
                "companions_default_to_bag_without_capture_actions");
            foreach (var tab in new[] { "宠物背包", "坐骑背包" })
            {
                Descendants<Button>(PageHost).Single(b => Equals(b.Content, tab))
                    .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                UpdateLayout();
                Require(inventoryRefreshButton is { IsEnabled: false } &&
                    Descendants<TextBlock>(PageHost).Any(t => t.Text == "进入存档后即可读取背包。") &&
                    !Descendants<DataGrid>(PageHost).Any(), "companion_tab_requires_selected_save_" + tab);
            }
            companionGroup = "宠物背包";
            var companions = new GameCompanionBag(12, 1, [new(2000100, "样例宠物", "样例品种", 17, 204, 0, null)]);
            foreach(var kind in new[]{"宠物","坐骑"})
            {
                var raw=companions.Rows[0] with { Name=kind+" #2000100",SpeciesName=kind+" #2000100" };
                var unknown=new CompanionBagRow(raw,"",1,null);
                var nicknamed=unknown with {Companion=raw with {Name="昵称"}};
                Require(unknown.NameLabel=="未知"+kind && unknown.SpeciesLabel=="未知"+kind &&
                    nicknamed.NameLabel=="昵称" && nicknamed.SpeciesLabel=="未知"+kind &&
                    unknown.Companion.SpeciesId==2000100,"companion_unknown_species_no_numeric_fallback_"+kind);
            }
            var companionBrowser = BuildCompanionBagBrowser(companions, "宠物", new());
            PageHost.Children.Clear(); PageHost.Children.Add(Card(companionBrowser)); UpdateLayout();
            var companionTable = Descendants<DataGrid>(companionBrowser).Single();
            var companionValues = Descendants<TextBlock>(companionTable).Select(t => t.Text).ToArray();
            Require(companionTable.IsReadOnly && companionTable.Items.Count == 1 &&
                new[] { "样例宠物", "样例品种", "17", "204", "0", "—", "资质缺失" }.All(companionValues.Contains),
                "companion_table_displays_aptitudes_and_unknown_values");
            CaptureVisual(this, Path.Combine(captureDirectory!, "companion-inventory-fixture-light.png"));
            {
                var tag=new string('a',64);
                var unit=companions.Rows[0] with {ComparisonTag=tag};
                var individual=companions with {Rows=[unit],ComparisonScope=new string('b',64),
                    Actions=new Dictionary<string,CompanionActions>{{tag,new(0,Guid.NewGuid().ToString("N"),null,Guid.NewGuid().ToString("N"))}}};
                var panel=BuildCompanionBagBrowser(individual,"宠物",new());
                PageHost.Children.Clear();PageHost.Children.Add(Card(panel));UpdateLayout();
                var visual=Descendants<DataGridRow>(panel).Single();
                var selectedUnit=(CompanionBagRow)visual.Item;
                Require(visual.ContextMenu!=null && visual.ContextMenu.Items.OfType<MenuItem>().Count(m=>!m.IsEnabled)==4 &&
                    visual.ContextMenu.Items.OfType<MenuItem>().Any(m=>Equals(m.Header,"放生…")),"companion_row_menu_offline_disabled");
                WithAutoDialog(()=>CompanionConfirmation(selectedUnit,true,0,"1").ShowDialog(),"取消",dialog=>{
                    var field=Descendants<TextBox>(dialog).Single();
                    var confirm=Descendants<Button>(dialog).Single(b=>Equals(b.Content,"确认放生"));
                    Require(!confirm.IsEnabled && Descendants<Button>(dialog).Single(b=>Equals(b.Content,"取消")).IsDefault,
                        "companion_release_defaults_cancel");
                    field.Text="放生2";
                    Require(!confirm.IsEnabled,"companion_release_rejects_wrong_slot");
                    field.Text="放生1";
                    Require(confirm.IsEnabled,"companion_release_typed_slot");
                    CaptureVisual(dialog,Path.Combine(captureDirectory!,"companion-release.png"));
                });
                WithAutoDialog(()=>CompanionConfirmation(selectedUnit,true,2,"1").ShowDialog(),"取消",dialog=>{
                    Require(Descendants<Button>(dialog).Any(b=>Equals(b.Content,"确认为 2P 出战")) &&
                        !Descendants<TextBox>(dialog).Any(),"companion_fight_confirms_role");
                });
            }
            var filterBag = new GameCompanionBag(30, 4,
            [
                new(2020001, "小雪", "雪鸟", 22, 200, 100, 80, Potential: 8, Bone: 10, Spirit: 12),
                new(2020001, "雪影", "雪鸟", 24, 210, 110, null, Potential: 9, Bone: 12),
                new(2020001, "雪斑", "雪鸟", 18, 205, 115, null),
                new(2020002, "夜羽", "夜鸟", 25, 220, 130, 95)
            ]);
            var filteredPets = BuildCompanionBagBrowser(filterBag, "宠物", petBagFilters);
            PageHost.Children.Clear(); PageHost.Children.Add(Card(filteredPets)); UpdateLayout();
            var petTable = Descendants<DataGrid>(filteredPets).Single();
            var petSearch = Descendants<TextBox>(filteredPets).Single(t => AutomationProperties.GetName(t) == "搜索宠物");
            petSearch.Text = "小雪";
            bool nicknameMatches = petTable.Items.Cast<CompanionBagRow>().Single().Companion.Name == "小雪";
            petSearch.Text = "2020002";
            Require(nicknameMatches && petTable.Items.Cast<CompanionBagRow>().Single().Companion.Name == "夜羽",
                "companion_search_matches_nickname_species_and_id");
            petSearch.Text = "雪鸟";
            Descendants<TextBox>(filteredPets).Single(t => AutomationProperties.GetName(t) == "最低等级").Text = "20";
            Descendants<TextBox>(filteredPets).Single(t => AutomationProperties.GetName(t) == "最低生命资质").Text = "200";
            Descendants<TextBox>(filteredPets).Single(t => AutomationProperties.GetName(t) == "最低攻击资质").Text = "100";
            var defenseFilter = Descendants<TextBox>(filteredPets).Single(t => AutomationProperties.GetName(t) == "最低防御资质");
            defenseFilter.Text = "70";
            Require(petTable.Items.Cast<CompanionBagRow>().Select(row => row.Status).SequenceEqual(new[] { "达标", "资质缺失" }) &&
                Descendants<TextBlock>(filteredPets).Any(t => t.Text == "达标 1 项 · 资质缺失 1 项"),
                "companion_thresholds_exclude_known_failures_and_keep_unknown_stats_pending");
            defenseFilter.Text = "-1";
            Require(petTable.Items.Count == 0 && Descendants<TextBlock>(filteredPets).Any(t => t.Text.Contains("请输入非负整数")),
                "companion_thresholds_report_invalid_input_without_showing_stale_counts");
            defenseFilter.Text = "";
            Descendants<TextBox>(filteredPets).Single(t => AutomationProperties.GetName(t) == "最低潜力").Text = "8";
            Descendants<TextBox>(filteredPets).Single(t => AutomationProperties.GetName(t) == "最低根骨").Text = "10";
            Descendants<TextBox>(filteredPets).Single(t => AutomationProperties.GetName(t) == "最低灵力").Text = "12";
            var trainedPets = petTable.Items.Cast<CompanionBagRow>().ToArray();
            Require(trainedPets.Select(row => row.Status).SequenceEqual(new[] { "达标", "资质缺失" }) && trainedPets[0].Companion is { Potential:8,Bone:10,Spirit:12 } &&
                new[]{"潜力","根骨","灵力","品种"}.All(label=>petTable.Columns.Any(c=>Equals(c.Header,label) && c.CanUserSort)),
                "pet_training_filters_apply_together_and_keep_missing_values_pending");
            var filteredMounts = BuildCompanionBagBrowser(filterBag, "坐骑", mountBagFilters);
            PageHost.Children.Clear(); PageHost.Children.Add(Card(filteredMounts)); UpdateLayout();
            var mountTable = Descendants<DataGrid>(filteredMounts).Single();
            foreach(var table in new[]{petTable,mountTable})
                Require(table.Columns.All(column=>!Equals(column.Header,"品种编号") && column.SortMemberPath!="Companion.SpeciesId") &&
                    new[]{"序号","品种","等级","筛选状态"}.All(name=>table.Columns.Any(column=>Equals(column.Header,name))) &&
                    table.FrozenColumnCount==2,table==petTable ? "pet_species_id_hidden" : "mount_species_id_hidden");
            CaptureVisual(this,Path.Combine(captureDirectory!,"mount-table-clean.png"));
            var mountSearch = Descendants<TextBox>(filteredMounts).Single(t => AutomationProperties.GetName(t) == "搜索坐骑");
            Require(mountTable.Items.Count == 4 && mountSearch.Text == "" && petTable.Items.Count == 2 &&
                !Descendants<TextBox>(filteredMounts).Any(t => AutomationProperties.GetName(t) == "最低潜力"),
                "pet_and_mount_filters_are_independent");
            mountSearch.Text = "夜鸟";
            Descendants<TextBox>(filteredMounts).Single(t => AutomationProperties.GetName(t) == "最低等级").Text = "25";
            Require(mountTable.Items.Cast<CompanionBagRow>().Single().Status == "达标",
                "mount_filters_match_species_and_inclusive_thresholds");
            Descendants<Button>(filteredMounts).Single(b => Equals(b.Content, "清空筛选"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Require(mountTable.Items.Count == 4 && mountSearch.Text == "" && petTable.Items.Count == 2,
                "clearing_mount_filters_restores_rows_without_touching_pet_filters");
            Go("inventory");
            Require(inventoryRefreshButton is { IsEnabled: false }, "inventory_refresh_requires_selected_save");
            var itemBag = new GameInventoryBag(8, 2,
            [
                new(110000003, "蜈蚣皮", "材料", 150, "螺旋地狱掉落的制作材料。", null, new Dictionary<string, double>()),
                new(119310001, "风廉麟甲制作书", "制作书", 2, "制作悟空防具。", null, new Dictionary<string, double>())
            ]);
            var bagPanel = BuildInventoryList(itemBag);
            PageHost.Children.Clear();
            PageHost.Children.Add(bagPanel);
            UpdateLayout();
            var bagRows = Descendants<ListBox>(bagPanel).Single();
            var bagSearch = Descendants<TextBox>(bagPanel).Single();
            var bagFilter = Descendants<ComboBox>(bagPanel).Single();
            {
                var singleRoleItem=itemBag.Rows[0] with { ActionKey=Guid.NewGuid().ToString("N"),PrimaryRole="悟空 Lv.35" };
                var dual=singleRoleItem with { SecondRole="唐僧 Lv.42",SecondActionKey=Guid.NewGuid().ToString("N") };
                var player=UsePlayerSelector(dual);
                Require(UsePlayerSelector(singleRoleItem) is { IsEnabled:false,SelectedIndex:0 } &&
                    player.IsEnabled && player.SelectedIndex==-1 && player.Items.Count==2,"inventory_two_players_require_explicit_selection");
                player.SelectedIndex=1;
                Require(player.SelectedItem is UsePlayer pick && pick.Key==dual.SecondActionKey &&
                    UsePlayerSelector(dual with { SecondActionKey=dual.ActionKey }).Items.Count==0,"inventory_role_key_binding");
                int useRole=0,useCount=0;
                WithAutoDialog(()=>UseItemsDialog(dual,12,2,(p,n)=>{useRole=p;useCount=n;}).ShowDialog(),"取消",dialog=>{
                    var number=Descendants<TextBox>(dialog).Single(t=>AutomationProperties.GetName(t)=="使用次数");
                    var send=Descendants<Button>(dialog).Single(b=>Equals(b.Content,"确认使用"));
                    Require(useRole==2 && useCount==1 && send.IsEnabled,"item_count_uses_requested_role_and_default_one");
                    number.Text="13";
                    Require(!send.IsEnabled && useCount==0,"item_count_cannot_exceed_stock");
                    number.Text="3";
                    Require(send.IsEnabled && useCount==3 && Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("预计剩余 9 个")),
                        "item_count_updates_remaining");
                    dialog.UpdateLayout();
                    CaptureVisual(dialog,Path.Combine(captureDirectory!,"item-use-count.png"));
                    Descendants<ComboBox>(dialog).Single().SelectedIndex=0;
                    Require(useRole==1 && useCount==3,"item_count_preserves_player_choice");
                });
                var bookChest=dual with {ItemId=199000618,Name="武器宝箱",Quantity=51,PrimaryBookId=119410031,SecondBookId=119420031};
                WithAutoDialog(()=>UseItemsDialog(bookChest,51,null,(p,n)=>{useRole=p;useCount=n;}).ShowDialog(),"取消",dialog=>{
                    var confirm=Descendants<Button>(dialog).Single(b=>Equals(b.Content,"确认领取"));
                    var recipients=Descendants<ComboBox>(dialog).Single();
                    Require(!confirm.IsEnabled && recipients.SelectedIndex==-1 && useRole==0,"scroll_chest_no_default_dual");
                    recipients.SelectedIndex=0;
                    Require(confirm.IsEnabled && useRole==1 && useCount==1 &&
                        Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("伽岚九霄棍制作书")),"scroll_chest_1p_book");
                    recipients.SelectedIndex=1;
                    Require(confirm.IsEnabled && useRole==2 &&
                        Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("伽岚千禅杖制作书")),"scroll_chest_2p_book");
                });
                var itemMenu=bagRows.ContextMenu!;
                var propRow=dual with {Quantity=12,SaleKey=Guid.NewGuid().ToString("N"),SalePrice=50};
                var saleView=new GameInventoryReadback(new("fixture","fixture","s","1"),DateTimeOffset.UtcNow,
                    new(12,1,[propRow]),null,Souls:101);
                var saleDefault=saleView with {SaleProtected=true,DisposalProtection="default"};
                Require(new PropSale(propRow,saleDefault).Available && saleDefault.SaleHint==null &&
                    !new PropSale(propRow,saleDefault with {DisposalProtection="protected"}).Available,
                    "prop_sale_account_default_and_restriction");
                FillItemMenu(itemMenu,new InventoryListRow(propRow,null));
                Require(itemMenu.Items.Cast<MenuItem>().Any(m=>Equals(m.Header,"出售整组（12 个）…") && !m.IsEnabled) &&
                    itemMenu.Items.Cast<MenuItem>().Count(m=>m.Header.ToString()!.StartsWith("给 "))==2,"prop_sale_separate_from_role_use");
                WithAutoDialog(()=>PropSaleDialog(new PropSale(propRow,saleDefault)).ShowDialog(),"取消",dialog=>{
                    var field=Descendants<TextBox>(dialog).Single();
                    var accept=Descendants<Button>(dialog).Single(b=>Equals(b.Content,"确认出售整组"));
                    Require(!accept.IsEnabled && Descendants<Button>(dialog).Single(b=>Equals(b.Content,"取消")).IsDefault &&
                        Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("预计合计 120 灵魂")),"prop_sale_total_and_default_cancel");
                    field.Text="出售1个";
                    Require(!accept.IsEnabled,"prop_sale_reject_partial");
                    field.Text="出售12个";
                    Require(accept.IsEnabled,"prop_sale_requires_explicit_stack");
                    CaptureVisual(dialog,Path.Combine(captureDirectory!,"prop-sale.png"));
                });
                FillItemMenu(itemMenu,new InventoryListRow(dual,null));
                var choices=itemMenu.Items.Cast<MenuItem>().ToArray();
                Require(choices.Length==3 && choices[1].Header.ToString()!.Contains("1P") &&
                    choices[2].Header.ToString()!.Contains("2P") && !choices[1].IsEnabled && !choices[2].IsEnabled,
                    "inventory_context_roles_disabled_for_detached_rows");
                Require(UsePlayerSelector(dual,2).SelectedItem is UsePlayer chosenRole && chosenRole.Key==dual.SecondActionKey &&
                    UsePlayerSelector(singleRoleItem,2).SelectedIndex==-1,"inventory_context_no_role_fallback");
                var folder=Path.Combine(store.DirectoryPath,"ItemIcons");
                Directory.CreateDirectory(folder);
                var sampleIcon=new DrawingVisual();
                using(var dc=sampleIcon.RenderOpen())
                {
                    dc.DrawEllipse(Brushes.MediumSeaGreen,null,new Point(20,20),18,18);
                    dc.DrawGeometry(Brushes.White,null,Geometry.Parse("M9,22 L17,13 L27,12 L30,18 L19,29 Z"));
                }
                var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(40,40,96,96,PixelFormats.Pbgra32);
                bitmap.Render(sampleIcon);
                var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using(var target=File.Create(Path.Combine(folder,"110000003.png"))) encoder.Save(target);
                var pngSample=File.ReadAllBytes(Path.Combine(folder,"110000003.png"));
                var transport=new IconFixture(pngSample);
                using(var source=new OnlineIcons(transport))
                {
                    var resolver=new ItemPictures(folder,source);
                    Require(resolver.Get(itemBag.Rows[0] with {ItemId=110000003}) is System.Windows.Media.Imaging.BitmapSource &&
                        source.Get("../22.png",false)==null && source.Get("7.png?other",true)==null && transport.Calls.Count==0,
                        "online_icon_local_first_and_filename_constraints");
                    var prop=resolver.Get(itemBag.Rows[0] with {ItemId=105200006});
                    var pet=resolver.Portrait(1000500);
                    var gear=resolver.Gear(200001002);
                    var fallback=resolver.Get(itemBag.Rows[0] with {ItemId=0});
                    var failed=source.Get("999.png",false,fallback);
                    var same=source.Get("6898.png",false);
                    for(int i=0;i<150 && source.Pending>0;i++)await Task.Delay(20);
                    bool Loaded(ImageSource? image)=>image is DrawingImage {Drawing:ImageDrawing {ImageSource:System.Windows.Media.Imaging.BitmapSource {PixelWidth:40}}};
                    Require(source.Pending==0 && Loaded(prop) && Loaded(gear) && Loaded(pet) &&
                        ReferenceEquals(prop,same) && transport.Calls.Count==4,"online_icon_fixture_decode_and_shared_cache");
                    Require(transport.Calls.All(u=>u.Scheme=="https" && u.Host=="sbai.4399.com" && u.Query=="" && u.UserInfo=="") &&
                        transport.Calls.Any(u=>u.AbsolutePath.EndsWith("/petHeadIcon/1000500V1.png")) &&
                        transport.Calls.Any(u=>u.AbsolutePath.EndsWith("/prop/6864.png")) &&
                        failed is DrawingImage {Drawing:ImageDrawing d} && d.ImageSource==fallback,"online_icon_fixed_paths_and_invalid_fallback");
                    var oversize=(byte[])pngSample.Clone();
                    oversize[18]=3;
                    Require(!OnlineIcons.PngHeader(oversize) && !OnlineIcons.PngHeader(new byte[33]),"online_icon_rejects_oversized_or_invalid_header");
                    source.Dispose();
                    Require(source.Get("888.png",false)==null && transport.Calls.Count==4,"online_icon_disabled_no_more_requests");
                }
                Directory.CreateDirectory(Path.Combine(folder,"resource"));
                File.Copy(Path.Combine(folder,"110000003.png"),Path.Combine(folder,"resource","420.png"),true);
                Require(new ItemPictures(folder).Get(itemBag.Rows[1]) is System.Windows.Media.Imaging.BitmapSource {PixelWidth:40},
                    "bag_resource_png_without_direct_match");
                File.Move(Path.Combine(folder,"resource","420.png"),Path.Combine(folder,"resource","unused-420.png"),true);
                var tree=Path.Combine(folder,"test-tree");
                var iconsRoot=Path.Combine(tree,"assets","icon");
                foreach(var (group,filename) in new[]{("prop","6898.png"),("petHeadIcon","2000800.png"),("challengeIcon","1000500V1.png")})
                {
                    Directory.CreateDirectory(Path.Combine(iconsRoot,group));
                    File.Copy(Path.Combine(folder,"110000003.png"),Path.Combine(iconsRoot,group,filename),true);
                }
                var mappedPictures=new ItemPictures(tree);
                Require(mappedPictures.Portrait(2000801)!=null && mappedPictures.Portrait(1000500)!=null &&
                    mappedPictures.Portrait(0)==null,"portrait_shared_and_versioned_resources");
                Require(new[]{tree,Path.Combine(tree,"assets"),iconsRoot,Path.Combine(iconsRoot,"prop")}.All(root=>
                    new ItemPictures(root).Get(itemBag.Rows[0] with {ItemId=105200006}) is System.Windows.Media.Imaging.BitmapSource {PixelWidth:40}),
                    "bag_nested_complete_resources");
                var petFolder=Path.Combine(store.DirectoryPath,"PetIcons");
                Directory.CreateDirectory(petFolder);
                File.Copy(Path.Combine(folder,"110000003.png"),Path.Combine(petFolder,"2000301.png"),true);
                var fire=ShopPreviewCatalog.Offers.First(o=>o.ItemId==105700004);
                File.Copy(Path.Combine(folder,"110000003.png"),Path.Combine(folder,"resource",$"{fire.IconId}.png"),true);
                Require(new ItemPictures(folder).Get(fire) is System.Windows.Media.Imaging.BitmapSource {PixelWidth:40},
                    "shop_fallback_resource_number");
                File.Copy(Path.Combine(folder,"110000003.png"),Path.Combine(folder,"105700004.png"),true);
                File.Copy(Path.Combine(folder,"110000003.png"),Path.Combine(folder,"156100001.png"),true);
                File.WriteAllBytes(Path.Combine(folder,"119310001.png"),new byte[80]);
                var toggle=Descendants<CheckBox>(bagPanel).Single(c=>Equals(c.Content,"加载道具图片"));
                Require(bagRows.SelectedItem is InventoryListRow {Picture:null},"inventory_no_image_by_default");
                toggle.IsChecked=true;toggle.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));UpdateLayout();
                Require(bagRows.Items[0] is InventoryListRow {HasLocalImage:true} &&
                    bagRows.Items[1] is InventoryListRow {Picture:DrawingImage},"inventory_png_and_invalid_picture_fallback");
                FillItemMenu(itemMenu,(InventoryListRow)bagRows.SelectedItem);
                Require(itemMenu.Items.Count==2 && !((MenuItem)itemMenu.Items[1]).IsEnabled,"inventory_unusable_item_has_no_role_action");
                WithAutoDialog(()=>((MenuItem)itemMenu.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)),"关闭",dialog=>
                {
                    string words=string.Join(" ",Descendants<TextBlock>(dialog).Select(t=>t.Text));
                    Require(words.Contains("图片资源 #518") && words.Contains("螺旋地狱掉落") && words.Contains("#110000003"),
                        "inventory_context_shows_current_item_and_picture_number");
                    CaptureVisual(dialog,Path.Combine(captureDirectory!,"item-context.png"));
                });
                CaptureVisual(bagPanel as FrameworkElement ?? PageHost,Path.Combine(captureDirectory!,"item-pictures.png"));
                bagRows.SelectedIndex=1;
                toggle.IsChecked=false;toggle.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));UpdateLayout();
                Require(bagRows.SelectedIndex==1 && bagRows.SelectedItem is InventoryListRow {Picture:null},"inventory_picture_toggle_keeps_selection");
            }
            bagSearch.Text="螺旋地狱";
            Require(bagRows.Items.Count==1 && bagRows.SelectedItem is InventoryListRow { Item.ItemId:110000003 },
                "inventory_search_description");
            bagSearch.Text = "119310001";
            bool foundBook = bagRows.SelectedItem is InventoryListRow { Item.Category: "制作书" };
            bagSearch.Text = "";
            bagFilter.SelectedItem = "材料";
            Require(foundBook && bagRows.Items.Count == 1 && bagRows.SelectedItem is InventoryListRow { Item.Quantity: 150 },
                "inventory_search_and_type_filter_select_real_rows");
            inventoryCategory = "全部类型";
            var equipmentBag = new GameInventoryBag(20, 1,
            [
                new(200001002, "守心棒", "武器", 1, "守心系列武器", 2,
                    new Dictionary<string, double> { ["atk"] = 13, ["hit"] = 2.75 }, Guid.NewGuid().ToString("N"),
                    QualityCode: 0, EquipmentPart: "weapon", Locked: false, InstanceToken: Guid.NewGuid().ToString("N"))
            ]);
            var gearRoot=Path.Combine(store.DirectoryPath,"ItemIcons");
            var gearTree=Path.Combine(gearRoot,"assets","icon","equipment");
            Directory.CreateDirectory(gearTree);
            foreach(string fileName in new[]{"6864.png","28.png"})
                File.Copy(Path.Combine(gearRoot,"110000003.png"),Path.Combine(gearTree,fileName),true);
            var gearPanel = BuildEquipmentOrganizer(equipmentBag, current: true);
            PageHost.Children.Clear();
            PageHost.Children.Add(gearPanel);
            UpdateLayout();
            Require(Descendants<TextBlock>(gearPanel).Any(t => t.Text == "攻击  13") &&
                Descendants<TextBlock>(gearPanel).Any(t => t.Text.StartsWith("命中", StringComparison.Ordinal)) &&
                Descendants<Button>(gearPanel).Any(b => Equals(b.Content, "出售这件装备…") && !b.IsEnabled),
                "inventory_equipment_selection_displays_server_attributes");
            CaptureVisual(this, Path.Combine(captureDirectory!, "inventory-equipment-fixture-light.png"));
            var gearToggle=Descendants<CheckBox>(gearPanel).Single(c=>Equals(c.Content,"显示装备图片"));
            var gearList=Descendants<ListBox>(gearPanel).Single(box=>AutomationProperties.GetName(box)=="装备列表");
            var priorGear=gearList.SelectedItem;
            Require(gearList.ContextMenu?.Items.OfType<MenuItem>().Any(m=>Equals(m.Header,"出售此件…") && !m.IsEnabled)==true,
                "gear_context_single_sale_offline_blocked");
            gearToggle.IsChecked=true;
            gearToggle.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));UpdateLayout();
            Require(gearList.SelectedItem==priorGear && Descendants<Image>(gearPanel).Count(i=>i.Source is System.Windows.Media.Imaging.BitmapSource {PixelWidth:40})>=2 &&
                Descendants<TextBlock>(gearPanel).Any(t=>t.Text.Contains("图片资源 #6864")),"gear_list_and_detail_local_image");
            Require(gearPictures?.Gear(419000001)!=null && gearPictures.Gear(110000003)==null,"gear_treasure_no_unrelated_prop");
            CaptureVisual(this,Path.Combine(captureDirectory!,"gear-pictures.png"));
            var equipment = equipmentBag.Rows[0];
            {
                var jadeBag = new GameInventoryBag(20, 3,
                [
                    equipment with { ItemId=213024001, Name="贪妄灵钰", Category="灵钰", EquipmentPart="ornamentMo", QualityCode=1302, ActionKey=null },
                    equipment with { ItemId=212013041, Name="贪妄纳宝环", Category="饰品", EquipmentPart="ornamentMo", QualityCode=1201, ActionKey=null },
                    equipment with { ItemId=212023041, Name="欲·贪妄纳宝环", Category="饰品", EquipmentPart="ornamentMo", QualityCode=1202, ActionKey=null }
                ]);
                var jadeView=BuildEquipmentOrganizer(jadeBag,current:false);
                PageHost.Children.Clear(); PageHost.Children.Add(jadeView); UpdateLayout();
                var jadePart=Descendants<ComboBox>(jadeView).Single(c=>AutomationProperties.GetName(c)=="装备部位");
                var jadeItems=Descendants<ListBox>(jadeView).Single(l=>AutomationProperties.GetName(l)=="装备列表");
                jadePart.SelectedItem="灵钰";
                Require(jadeItems.Items.Count==1 && jadeItems.Items[0] is EquipmentOrganizerRow { Index:0, Part:"灵钰" },
                    "jade_bag_filter_is_distinct_from_ornaments");
                jadePart.SelectedItem="饰品";
                Require(jadeItems.Items.Count==2 && jadeItems.Items.Cast<EquipmentOrganizerRow>().All(r=>r.Index!=0 && r.Part=="饰品"),
                    "jade_bag_keeps_both_tanwang_rings_in_ornaments");
                jadePart.SelectedItem="全部部位";
                Require(jadeItems.Items.Count==3,"jade_bag_all_parts_restores_both_kinds");
            }
            var organizerBag = new GameInventoryBag(20, 5,
            [
                equipment,
                equipment with { Quantity = 1, Level = 4, ActionKey = Guid.NewGuid().ToString("N"), InstanceToken = Guid.NewGuid().ToString("N"), Attributes=new Dictionary<string,double>{{"atk",105},{"hit",0},{"reduceMagDef",2.5}} },
                equipment with { ItemId = 235000007, Name = "锁定样例", InstanceToken=Guid.NewGuid().ToString("N"), Category = "饰品", Description = "", Quantity = 1, ActionKey = null,
                    QualityCode = 31, EquipmentPart = "ornament", Locked = true },
                equipment with { ItemId = 211011001, Attributes=new Dictionary<string,double>(), Name = "锁定状态未知样例", InstanceToken=Guid.NewGuid().ToString("N"), Category = "防具", Description = "", Quantity = 1, ActionKey = null,
                    QualityCode = 1101, EquipmentPart = "armor", Locked = null },
                equipment with { ItemId = 215000005, Name = "可整理饰品", Category = "饰品", Description = "", Quantity = 1, ActionKey = Guid.NewGuid().ToString("N"), InstanceToken = Guid.NewGuid().ToString("N"),
                    QualityCode = 3, EquipmentPart = "ornament", Locked = false }
            ]);
            var noToken = equipment with { ActionKey=Guid.NewGuid().ToString("N"), InstanceToken = null };
            Require(SaleableItems(new(20,2,[equipment,equipment with {ActionKey=Guid.NewGuid().ToString("N")}])).Count==0 &&
                SaleableItems(new(20,2,[equipment,equipment with {InstanceToken=Guid.NewGuid().ToString("N")}])).Count==0 &&
                SaleableItems(new(20,1,[equipment with {Quantity=2}])).Count==0,
                "ambiguous_sale_tickets_and_equipment_stacks_are_excluded");
            var mixed = BuildEquipmentOrganizer(new GameInventoryBag(20,2,[equipment,noToken]),current:true);
            PageHost.Children.Clear();PageHost.Children.Add(mixed);UpdateLayout();
            Descendants<Button>(mixed).Single(b=>Equals(b.Content,"勾选筛选结果"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Require(equipmentOrganizer.Selected.SetEquals([0]) &&
                Descendants<TextBlock>(mixed).Any(t=>t.Text=="已选 1 件 · 预计腾出 1 格") &&
                Descendants<TextBlock>(mixed).Any(t=>t.Text.Contains("仅可查看")), "only_saleable_items_count_towards_freed_slots");
            var organizer = BuildEquipmentOrganizer(organizerBag, current: true);
            PageHost.Children.Clear(); PageHost.Children.Add(organizer); UpdateLayout();
            var checkBoxes = Descendants<CheckBox>(organizer).Where(c=>c.DataContext is EquipmentOrganizerRow).ToArray();
            Require(checkBoxes.Length == 5 && checkBoxes.Count(c => c.IsEnabled) == 3 &&
                Descendants<TextBlock>(organizer).Any(t => t.Text == "已锁定"),
                "equipment_organizer_labels_locked_and_excludes_unverified_lock_states");
            foreach (var box in checkBoxes.Where(c => c.IsEnabled && c.DataContext is EquipmentOrganizerRow { Item.ItemId: 200001002 }))
            {
                box.SetCurrentValue(CheckBox.IsCheckedProperty, true);
                box.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            }
            var queue = Descendants<ListBox>(organizer).Single(l => AutomationProperties.GetName(l) == "待整理装备清单");
            Require(queue.Items.Count == 2 && Descendants<TextBlock>(organizer).Any(t => t.Text == "已选 2 件 · 预计腾出 2 格"),
                "equipment_organizer_counts_units_and_distinct_slots_for_duplicate_item_ids");
            UpdateLayout();
            CaptureVisual(this, Path.Combine(captureDirectory!, "equipment-organizer-fixture-light.png"));

            WithAutoDialog(()=>Descendants<Button>(organizer).Single(b=>Equals(b.Content,"属性对比"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)),"定位到背包",dialog=>
            {
                var grid=Descendants<DataGrid>(dialog).Single();
                var picker=Descendants<ComboBox>(dialog).Single();
                var only=Descendants<CheckBox>(dialog).Single();
                Require(grid.IsReadOnly && grid.FrozenColumnCount==2 && grid.Items.Count==5 &&
                    grid.Columns.Skip(7).Take(16).Select(c=>c.Header).SequenceEqual(new[]{"生命","魔法","攻击","防御","魔抗","命中","闪避","暴击","回血","回魔","吸血","反伤","幸运","破魔","守护","韧性"}),
                    "gear_compare_all_original_columns");
                picker.SelectedIndex=3;
                dialog.UpdateLayout();
                var sorted=grid.Items.Cast<GearComparisonRow>().ToArray();
                Require(sorted.First().Slot==2 && sorted.Last().Slot==4 && sorted[0].Stats["hit"]==0 &&
                    sorted[^1].Stats["hit"]==null && grid.Columns.Single(c=>Equals(c.Header,"攻击")).DisplayIndex==2 &&
                    Descendants<TextBlock>(grid).Any(t=>t.Text=="105"),"gear_compare_numeric_missing_last_zero_known");
                grid.SelectedItem=sorted[0];
                dialog.UpdateLayout();
                Require(grid.Columns.Any(c=>Equals(c.Header,"图片资源")) &&
                    Descendants<Image>(dialog).Any(i=>i.Source is System.Windows.Media.Imaging.BitmapSource {PixelWidth:40}),"gear_comparison_resource_preview");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"gear-comparison.png"));
                only.IsChecked=true;
                Require(grid.Items.Count==2 && grid.SelectedItem==sorted[0] &&
                    !Descendants<Button>(dialog).Any(b=>b.Content?.ToString()?.Contains("出售")==true),
                    "gear_compare_readonly_selection");
            });
            Require(Descendants<ListBox>(organizer).Single(l=>AutomationProperties.GetName(l)=="装备列表")
                .SelectedItem is EquipmentOrganizerRow {Index:1} && queue.Items.Count==2 &&
                equipmentOrganizer.Selected.SetEquals([0,1]),"gear_comparison_locates_duplicate_by_slot");
            var qualityFilter = Descendants<ComboBox>(organizer).Single(c => AutomationProperties.GetName(c) == "装备品质");
            var partFilter = Descendants<ComboBox>(organizer).Single(c => AutomationProperties.GetName(c) == "装备部位");
            var gearSearch = Descendants<TextBox>(organizer).Single(t => AutomationProperties.GetName(t) == "搜索装备");
            qualityFilter.SelectedItem = "史诗（紫）";
            partFilter.SelectedItem = "饰品";
            gearSearch.Text = "锁定样例";
            UpdateLayout();
            var equipmentList = Descendants<ListBox>(organizer).Single(l => AutomationProperties.GetName(l) == "装备列表");
            Require(equipmentList.Items.Count == 1 && queue.Items.Count == 2 &&
                !Descendants<CheckBox>(equipmentList).Single().IsEnabled,
                "equipment_organizer_combines_filters_without_dropping_hidden_selections");
            var includeVisible = Descendants<Button>(organizer).Single(b => Equals(b.Content,"勾选筛选结果"));
            var excludeVisible = Descendants<Button>(organizer).Single(b => Equals(b.Content,"取消筛选结果的勾选"));
            Require(!includeVisible.IsEnabled && !excludeVisible.IsEnabled, "equipment_bulk_selection_disables_locked_only_results");
            gearSearch.Text = "";
            UpdateLayout();
            Require(includeVisible.IsEnabled && equipmentList.Items.Count == 2, "equipment_bulk_selection_uses_combined_filters");
            includeVisible.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            UpdateLayout();
            Require(queue.Items.Count == 3 && !includeVisible.IsEnabled && excludeVisible.IsEnabled &&
                Descendants<TextBlock>(organizer).Any(t => t.Text == "已选 3 件 · 预计腾出 3 格") &&
                Descendants<TextBlock>(organizer).Any(t => t.Text == "整理后预计剩余 18 格") &&
                Descendants<CheckBox>(equipmentList).Count(c => c.IsChecked == true && c.IsEnabled) == 1,
                "equipment_bulk_selection_adds_only_eligible_visible_rows_and_recounts_slots");
            CaptureVisual(this, Path.Combine(captureDirectory!, "equipment-bulk-preview-fixture-light.png"));
            excludeVisible.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Require(queue.Items.Count == 2 && includeVisible.IsEnabled && !excludeVisible.IsEnabled,
                "equipment_bulk_selection_clears_only_the_current_filter");
            var refreshed = BuildEquipmentOrganizer(organizerBag with { Capacity = null }, current: true);
            PageHost.Children.Clear(); PageHost.Children.Add(refreshed); UpdateLayout();
            Require(Descendants<TextBlock>(refreshed).Any(t => t.Text == "已选 0 件 · 预计腾出 0 格"),
                "equipment_organizer_discards_selections_when_snapshot_changes");
            Descendants<Button>(refreshed).Single(b => Equals(b.Content,"勾选筛选结果"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Require(Descendants<TextBlock>(refreshed).Any(t => t.Text == "已选 1 件 · 预计腾出 1 格") &&
                !Descendants<TextBlock>(refreshed).Any(t => t.Text.StartsWith("整理后预计剩余", StringComparison.Ordinal)),
                "equipment_bulk_selection_keeps_remaining_capacity_unknown");
            equipmentOrganizer.Search = "";
            equipmentOrganizer.Quality = "全部品质";
            equipmentOrganizer.Part = "全部部位";
            equipmentOrganizer.Bag = null;

            var amuletBag = new GameInventoryBag(75, 5,
            [
                equipment,
                new(419000001, "究天古剑", "法宝", 1, "", null, new Dictionary<string, double>(), QualityCode: 1, EquipmentPart: "amulet", Locked: false, ActionKey: Guid.NewGuid().ToString("N"), InstanceToken: Guid.NewGuid().ToString("N")),
                new(439000002, "风廉羽扇", "法宝", 1, "", null, new Dictionary<string, double>(), QualityCode: 3, EquipmentPart: "amulet", Locked: false, ActionKey: Guid.NewGuid().ToString("N"), InstanceToken: Guid.NewGuid().ToString("N")),
                new(439000007, "二阶罗悲净瓶", "法宝", 1, "", null, new Dictionary<string, double>(), QualityCode: 3, EquipmentPart: "amulet", Locked: true),
                new(449000014, "烛时金轮", "法宝", 1, "", null, new Dictionary<string, double>(), QualityCode: 6, EquipmentPart: "amulet", Locked: false, ActionKey: Guid.NewGuid().ToString("N"), InstanceToken: Guid.NewGuid().ToString("N"))
            ]);
            var amuletPanel = BuildEquipmentOrganizer(amuletBag, current: true);
            PageHost.Children.Clear(); PageHost.Children.Add(amuletPanel); UpdateLayout();
            var amuletList = Descendants<ListBox>(amuletPanel).Single(l => AutomationProperties.GetName(l) == "装备列表");
            var amuletPart = Descendants<ComboBox>(amuletPanel).Single(c => AutomationProperties.GetName(c) == "装备部位");
            amuletPart.SelectedItem = "法宝";
            Require(amuletList.Items.Cast<EquipmentOrganizerRow>().Select(r => r.Item.ItemId)
                    .SequenceEqual(new uint[] { 419000001, 439000002, 439000007, 449000014 }),
                "equipment_organizer_shows_configured_amulet_slot");
            var amuletQuality = Descendants<ComboBox>(amuletPanel).Single(c => AutomationProperties.GetName(c) == "装备品质");
            amuletQuality.SelectedItem = "史诗（紫）";
            var amuletSearch = Descendants<TextBox>(amuletPanel).Single(t => AutomationProperties.GetName(t) == "搜索装备");
            amuletSearch.Text = "风廉羽扇";
            bool matchedName = amuletList.Items.Cast<EquipmentOrganizerRow>().Single().Item.ItemId == 439000002;
            amuletSearch.Text = "439000007";
            UpdateLayout();
            Require(matchedName && amuletList.Items.Cast<EquipmentOrganizerRow>().Single().Item.Name == "二阶罗悲净瓶" &&
                !Descendants<CheckBox>(amuletList).Single().IsEnabled,
                "equipment_organizer_finds_amulets_by_name_or_id_and_keeps_locked_ones_disabled");
            amuletQuality.SelectedItem = "全部品质";
            amuletSearch.Text = "烛时金轮";
            Descendants<Button>(amuletPanel).Single(b => Equals(b.Content, "勾选筛选结果"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Descendants<Button>(amuletPanel).Single(b => Equals(b.Content, "按品质生成清单"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            var legacyEquipment = Descendants<ListBox>(amuletPanel).Single(l => AutomationProperties.GetName(l) == "待整理装备清单").Items.Cast<string>().ToArray();
            Require(amuletSearch.Text == "" && Equals(amuletQuality.SelectedItem, "白、绿、蓝、紫、橙") &&
                legacyEquipment.Any(x => x.Contains("究天古剑")) && legacyEquipment.Any(x => x.Contains("风廉羽扇")) &&
                legacyEquipment.All(x => !x.Contains("烛时金轮") && !x.Contains("二阶罗悲净瓶")),
                "equipment_legacy_rebuild_replaces_old_selection_and_excludes_locked_and_high_quality_items");
            equipmentOrganizer.Search = "";
            equipmentOrganizer.Quality = "全部品质";
            equipmentOrganizer.Part = "全部部位";
            equipmentOrganizer.Bag = null;
            Go("inventory");
            Descendants<Button>(PageHost).Single(b => Equals(b.Content, "羽毛背包"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            UpdateLayout();
            Require(inventoryRefreshButton is { IsEnabled: false } &&
                Descendants<TextBlock>(PageHost).Any(t => t.Text == "进入存档后即可读取背包。"),
                "feather_inventory_requires_a_selected_save");
            var featherBag = new GameInventoryBag(20, 6,
            [
                equipment with { ItemId = 691000001, Name = "雪鸟之羽", Quantity = 2, QualityCode = 1, Attributes = new Dictionary<string, double> { ["atk"] = 12 } },
                equipment with { ItemId = 692000001, Name = "蓝凫之羽", QualityCode = 2, Locked = true },
                equipment with { ItemId = 693000001, Name = "紫燕之羽", QualityCode = 3, Locked = null },
                equipment with { ItemId = 694000001, Name = "金鹏之羽", QualityCode = 4, Attributes = new Dictionary<string, double> { ["critical"] = 0.05 } },
                equipment with { ItemId = 696000001, Name = "彤鹤之羽", QualityCode = 6 },
                equipment with { ItemId = 697000001, Name = "赤乌之羽", QualityCode = 7 }
            ]);
            var featherPane = BuildEquipmentOrganizer(featherBag, current: true, feathers: true);
            PageHost.Children.Clear(); PageHost.Children.Add(featherPane); UpdateLayout();
            var featherList = Descendants<ListBox>(featherPane).Single(l => AutomationProperties.GetName(l) == "羽毛列表");
            var featherRows = featherList.Items.Cast<EquipmentOrganizerRow>().ToArray();
            var toolbar=Descendants<WrapPanel>(featherPane).Single(p=>AutomationProperties.GetName(p)=="羽毛选择操作");
            var secondRow=Descendants<WrapPanel>(featherPane).Single(p=>AutomationProperties.GetName(p)=="羽毛整理与显示");
            var listTop=secondRow.TranslatePoint(new Point(),featherPane).Y;
            Require(toolbar.Children.Count==3 && secondRow.Children.Count==3 &&
                toolbar.Children.OfType<FrameworkElement>().All(b=>b.TranslatePoint(new Point(0,b.ActualHeight),featherPane).Y<=listTop-8) &&
                secondRow.Children.OfType<FrameworkElement>().All(b=>b.Margin.Bottom>=8 && b.Margin.Right>=8),
                "feather_toolbar_groups_wrap_with_spacing");
            Require(featherRows.Select(r => r.Quality).SequenceEqual([
                "雪鸟之羽（优秀·绿）", "蓝凫之羽（精良·蓝）", "紫燕之羽（史诗·紫）",
                "金鹏之羽（传说·金）", "彤鹤之羽（神器·红）", "赤乌之羽（上古·橙）"
            ]) && featherRows.Select(r => r.QualityBadge).SequenceEqual([
                "优秀·绿", "精良·蓝", "史诗·紫", "传说·金", "神器·红", "上古·橙"
            ]) && !featherRows[4].CanInclude && featherRows[4].LockLabel == "受保护" &&
                !featherRows[5].CanInclude && featherRows[5].LockLabel == "受保护",
                "feather_list_shows_all_six_official_qualities_and_protects_high_tiers");
            var validKey123 = Guid.NewGuid().ToString("N");
            var validKey1234 = Guid.NewGuid().ToString("N");
            var cleanFeathers = new GameInventoryBag(20, 5,
            [
                equipment with { ItemId = 691000001, Name = "雪鸟之羽", Quantity = 2, QualityCode = 1, Locked = false, Attributes = new Dictionary<string, double> { ["atk"] = 18 } },
                equipment with { ItemId = 692000001, Name = "蓝凫之羽", Quantity = 1, QualityCode = 2, Locked = false },
                equipment with { ItemId = 693000001, Name = "紫燕之羽", Quantity = 1, QualityCode = 3, Locked = false },
                equipment with { ItemId = 694000001, Name = "金鹏之羽", Quantity = 1, QualityCode = 4, Locked = false, Attributes = new Dictionary<string, double> { ["critical"] = 0.08 } },
                equipment with { ItemId = 696000001, Name = "彤鹤之羽", Quantity = 1, QualityCode = 6, Locked = false }
            ]);
            var validFeatherSnap = new GameInventoryReadback(new("fixture", "1", "test", "1"), DateTimeOffset.UtcNow,
                null, null, SaleProtected: false, Feathers: cleanFeathers,
                FeatherKeys: new Dictionary<string, string> { ["1,2,3"] = validKey123, ["1,2,3,4"] = validKey1234 });
            var lowPreview = EquipmentOrganization.PreviewFeatherDisassembly(validFeatherSnap);
            var goldPreview = EquipmentOrganization.PreviewFeatherDisassembly(validFeatherSnap, [1, 2, 3, 4]);
            var lockedSnap = validFeatherSnap with { Feathers = cleanFeathers with { Rows = cleanFeathers.Rows.Select((r, i) => i == 1 ? r with { Locked = true } : r).ToArray() } };
            var protectedSnap = validFeatherSnap with { SaleProtected = true };
            var sampleBag=new GameInventoryBag(60,47,Enumerable.Range(0,47)
                .Select(i=>cleanFeathers.Rows[i<33 ? 0 : 1] with {Quantity=1}).ToArray());
            var sampleView=validFeatherSnap with {Feathers=sampleBag,
                FeatherKeys=new Dictionary<string,string>{{"1,2",validKey123}}};
            foreach(var mode in new[]{"clear","default","account","missing","protected","invalid","ticket","shared"})
            {
                var sample=mode switch {
                    "shared"=>sampleView with {SaleProtected=true,DisposalProtection="default"},
                    "default"=>sampleView with {SaleProtected=true,FeatherProtection="default"},
                    "account"=>sampleView with {SaleProtected=true,FeatherProtection="clear"},
                    "invalid"=>sampleView with {SaleProtected=true,FeatherProtection="unknown"},
                    "missing"=>sampleView with {SaleProtected=true},
                    "protected"=>sampleView with {SaleProtected=true,PasswordRequired=true},
                    "ticket"=>sampleView with {FeatherKeys=null},
                    _=>sampleView
                };
                var (featherDialog,readSelection)=QuickFeatherDialog(sampleBag,sample);
                WithAutoDialog(()=>featherDialog.ShowDialog(), "取消", current=>
                {
                    current.UpdateLayout();
                    var choices=Descendants<CheckBox>(current).Where(c=>AutomationProperties.GetName(c).StartsWith("分解羽毛品质_")).ToArray();
                    var words=string.Join(" ", Descendants<TextBlock>(current).Select(t=>t.Text));
                    Require(choices.Length==4 && choices.Take(2).All(c=>c.IsChecked==true && c.IsEnabled) &&
                        choices.Skip(2).All(c=>c.IsChecked==false && !c.IsEnabled) &&
                        words.Contains("33 格 / 33 件") && words.Contains("14 格 / 14 件") &&
                        !Descendants<Button>(current).Single(b=>Equals(b.Content,"确认一键分解")).IsEnabled &&
                        (mode is "clear" or "default" or "account" or "shared" ? readSelection()?.Rows.Count==47 &&
                            words.Contains("预计分解 47 格") && !words.Contains("二级密码") :
                         readSelection()==null && words.Contains(mode switch {
                            "protected"=>"游戏要求二级密码", "missing"=>"暂未核实", "invalid"=>"已暂停分解", _=>"分解凭据" })),
                        "feather_47_units_"+mode);
                    if(mode is "clear" or "default" or "missing")
                        CaptureVisual(current,Path.Combine(captureDirectory!,"feather-47-"+mode+".png"));
                });
            }
            var formattedGold = FormatFeatherDisassemblyLines(goldPreview!.Rows);
            Require(lowPreview is { ActionKey: var lk, Rows.Count: 3 } && lk == validKey123 &&
                goldPreview is { ActionKey: var gk, Rows.Count: 4 } && gk == validKey1234 &&
                EquipmentOrganization.PreviewFeatherDisassembly(lockedSnap) == null &&
                EquipmentOrganization.PreviewFeatherDisassembly(protectedSnap) == null &&
                EquipmentOrganization.PreviewFeatherDisassembly(validFeatherSnap, [6]) == null &&
                EquipmentOrganization.PreviewFeatherDisassembly(validFeatherSnap, [7]) == null &&
                formattedGold.Contains("【传说】") && formattedGold.Contains("攻击 18") && formattedGold.Contains("暴击 0.08"),
                "feather_disassembly_preview_validates_keys_locks_protection_and_formats_attributes");
            WithAutoDialog(() => Descendants<Button>(featherPane).Single(b => Equals(b.Content, "一键分解低品质羽毛"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)), "取消", dialog =>
            {
                var checks = Descendants<CheckBox>(dialog).Where(c => AutomationProperties.GetName(c).StartsWith("分解羽毛品质_")).ToArray();
                Require(checks.Length == 4 &&
                    checks[0].IsChecked == true && checks[1].IsChecked == true && checks[2].IsChecked == true &&
                    checks[3].IsChecked == false &&
                    Descendants<TextBlock>(dialog).Any(t => t.Text.Contains("已锁定或锁定状态未读取")) &&
                    Descendants<TextBlock>(dialog).Any(t => t.Text.Contains("彤鹤之羽（神器·红）") && t.Text.Contains("赤乌之羽（上古·橙）")),
                    "feather_quick_disassemble_defaults_low_qualities_and_protects_high_tiers");
            });
            Descendants<ComboBox>(featherPane).Single().SelectedItem = "低品质（绿、蓝、紫）";
            Require(featherList.Items.Cast<EquipmentOrganizerRow>().Select(r => r.Item.ItemId)
                .SequenceEqual(new uint[] { 691000001, 692000001, 693000001 }), "feather_filter_groups_the_original_three_qualities");
            WithAutoDialog(()=>Descendants<Button>(featherPane).Single(b=>Equals(b.Content,"属性对比"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)),"关闭",dialog=>
            {
                var table=Descendants<DataGrid>(dialog).Single();
                Require(table.Items.Count==3,"feather_compare_filtered_rows");
                Descendants<CheckBox>(dialog).Single().IsChecked=true;
                Require(table.Items.Count==0 && !Descendants<Button>(dialog).Single(b=>Equals(b.Content,"定位到背包")).IsEnabled,
                    "feather_compare_empty_selection");
            });
            Descendants<Button>(featherPane).Single(b => Equals(b.Content, "勾选筛选结果"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            UpdateLayout();
            Require(Descendants<TextBlock>(featherPane).Any(t => t.Text == "已选 2 件 · 预计腾出 1 格") &&
                Descendants<ListBox>(featherPane).Single(l => AutomationProperties.GetName(l) == "待整理羽毛清单").Items.Count == 1 &&
                !Descendants<Button>(featherPane).Any(b => Equals(b.Content, "出售这件装备…")),
                "feather_preview_counts_only_selected_eligible_rows_and_has_no_sale_action");
            var featherSearch = Descendants<TextBox>(featherPane).Single();
            featherSearch.Text = "691000001";
            Require(featherList.Items.Cast<EquipmentOrganizerRow>().Single().Item.Name == "雪鸟之羽",
                "feather_search_matches_item_id");
            Descendants<Button>(featherPane).Single(b => Equals(b.Content, "按品质生成清单"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Require(featherSearch.Text == "" && Descendants<TextBlock>(featherPane).Any(t => t.Text == "当前有 2 项已锁定或锁定状态未读取。") &&
                Descendants<ListBox>(featherPane).Single(l => AutomationProperties.GetName(l) == "待整理羽毛清单").Items.Count == 1,
                "feather_legacy_rebuild_reports_withheld_items_and_excludes_other_qualities");
            var featherReloaded = BuildEquipmentOrganizer(featherBag with { Capacity = null }, current: true, feathers: true);
            PageHost.Children.Clear(); PageHost.Children.Add(featherReloaded); UpdateLayout();
            Require(Descendants<TextBlock>(featherReloaded).Any(t => t.Text == "已选 0 件 · 预计腾出 0 格"),
                "feather_snapshot_change_clears_the_checklist");
            inventoryGroup = "道具背包";
            inventoryCategory = "全部类型";
            Go("inventory"); UpdateLayout();
            Descendants<Button>(PageHost).Single(b => Equals(b.Content, "装备打造"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            UpdateLayout();
            var recipeSearch = Descendants<TextBox>(PageHost).Single(t => AutomationProperties.GetName(t) == "搜索配方");
            recipeSearch.Text = "119310001";
            UpdateLayout();
            Require(Descendants<TextBlock>(PageHost).Any(t=>t.Text.StartsWith("图片资源 #")) &&
                Descendants<CheckBox>(PageHost).Any(c=>Equals(c.Content,"显示装备图片") && c.IsChecked==true),"craft_product_resource_preview");
            Require(Descendants<ListBox>(PageHost).Single().SelectedItem is CraftingRecipe { Id: 119310001 } &&
                Descendants<TextBlock>(PageHost).Any(t => t.Text == "刷新背包后可估算尝试次数") &&
                inventoryRefreshButton is { IsEnabled: false }, "crafting_equipment_can_browse_without_a_save");
            recipeSearch.Text = "金蚕丝";
            var roles = Descendants<ComboBox>(PageHost).Single(c => AutomationProperties.GetName(c) == "适用角色");
            var slots = Descendants<ComboBox>(PageHost).Single(c => AutomationProperties.GetName(c) == "装备部位");
            var suites = Descendants<ComboBox>(PageHost).Single(c => AutomationProperties.GetName(c) == "装备套装");
            roles.SelectedItem = "孙悟空";
            slots.SelectedItem = "防具";
            var filtered = Descendants<ListBox>(PageHost).Single().ItemsSource.Cast<CraftingRecipe>().ToArray();
            Require(filtered.Any(r => r.Id == 119310001) && filtered.All(r => r.Role == "孙悟空" && r.Slot == "armor" && r.MatchesQuery("金蚕丝")),
                "crafting_filters_by_role_slot_and_ingredient");
            suites.SelectedItem = "风廉";
            var suiteRows = Descendants<ListBox>(PageHost).Single().Items.Cast<CraftingRecipe>().ToArray();
            Require(suiteRows.Any(r => r.Id == 119310001) && suiteRows.All(r => r.Suite == "风廉" && r.Role == "孙悟空" && r.Slot == "armor"),
                "crafting_suite_filter_combines_with_role_and_equipment_slot");
            {
                var recipesView = Descendants<ListBox>(PageHost).Single();
                recipeSearch.Text = "";
                roles.SelectedItem = "全部角色";
                suites.SelectedItem = "贪妄";
                slots.SelectedItem = "全部部位";
                Require(!suites.Items.Contains("未归类") && recipesView.Items.Count==23,
                    "tanwang_suite_has_all_pieces_and_no_unclassified_filter");
                slots.SelectedItem = "灵钰";
                UpdateLayout();
                Require(recipesView.Items.Count==1 && recipesView.SelectedItem is CraftingRecipe
                    { Id:119400037, Role:"通用", Name:"贪妄灵钰", Suite:"贪妄", Slot:"lingyu" } &&
                    Descendants<TextBlock>(recipesView).Any(t=>t.Text==" · 灵钰") &&
                    Descendants<TextBlock>(PageHost).Any(t=>t.Text=="贪妄套装") &&
                    Descendants<TextBlock>(PageHost).Any(t=>t.Text.StartsWith("贪妄灵钰熔模",StringComparison.Ordinal)),
                    "tanwang_jade_slot_renders_row_and_details");
                CaptureVisual(this,Path.Combine(captureDirectory!,"tanwang-jade.png"));
                roles.SelectedItem = "孙悟空";
                recipeSearch.Text = "贪妄灵液";
                Require(recipesView.Items.Count==1 && recipesView.SelectedItem is CraftingRecipe { Id:119400037 },
                    "tanwang_jade_is_common_and_searchable_by_material");
                suites.SelectedItem = "风廉";
                Require(recipesView.Items.Count==0 && recipesView.SelectedItem==null,"other_suites_do_not_show_tanwang_jade");
                recipeSearch.Text = "";
                suites.SelectedItem = "贪妄";
                slots.SelectedItem = "饰品";
                Require(recipesView.Items.Count==1 && recipesView.SelectedItem is CraftingRecipe
                    { Id:119400036, Name:"贪妄纳宝环", Slot:"ornament" },"tanwang_ring_still_an_ornament");
                suites.SelectedItem = "全部套装";
                roles.SelectedItem = "全部角色";
                Require(recipesView.Items.Count==15 && recipesView.Items.Cast<CraftingRecipe>().All(r=>r.Slot=="ornament"),
                    "other_ornaments_stay_in_their_slot");
                slots.SelectedItem = "全部部位";
                Require(recipesView.Items.Count==317,"reset_equipment_filters_restores_317_recipes");
            }
            recipeSearch.Text = "119310001";
            var preview = new GameInventoryReadback(new("fixture", "fixture", "fixture", "fixture"),
                DateTimeOffset.UtcNow, new(8, 3, [itemBag.Rows[1],
                    new(102000001, "材料一", "材料", 90, "", null, new Dictionary<string, double>()),
                    new(104000001, "材料二", "材料", 80, "", null, new Dictionary<string, double>())]),
                equipmentBag, Souls: 5000);
            var make = BuildCraftingBrowser(treasure: false, preview);
            PageHost.Children.Clear(); PageHost.Children.Add(make); UpdateLayout();
            Require(Descendants<TextBlock>(make).Any(t => t.Text == "按材料与灵魂估算可尝试 2 次") &&
                Descendants<TextBlock>(make).Any(t => t.Text == "5,000"), "crafting_preview_uses_inventory_and_souls");
            var planned = Descendants<TextBox>(make).Single(t => AutomationProperties.GetName(t) == "计划次数");
            planned.Text = "0";
            Require(Descendants<TextBlock>(make).Any(t => t.Text.StartsWith("请输入 1 到", StringComparison.Ordinal)),
                "crafting_preview_rejects_an_invalid_plan_count");
            planned.Text = "3";
            Require(Descendants<TextBlock>(make).Any(t => t.Text == "6,000") &&
                Descendants<TextBlock>(make).Any(t => t.Text == "1,000") &&
                Descendants<TextBlock>(make).Any(t => t.Text == "按材料与灵魂估算可尝试 2 次"),
                "crafting_preview_updates_totals_and_shortages_without_changing_the_limit");
            Require(!Descendants<Button>(make).Single(b => Equals(b.Content, "开始打造")).IsEnabled,
                "craft_make_requires_active_save");
            CaptureVisual(this, Path.Combine(captureDirectory!, "equipment-recipe-fixture-light.png"));
            var targetBag = new GameInventoryBag(75, 4,
            [
                equipment with { ItemId = 231001002, Attributes = new Dictionary<string, double> { ["phyDef"] = 42 } },
                equipment with { ItemId = 231001002, Attributes = new Dictionary<string, double> { ["phyDef"] = 44, ["hpMax"] = 1280 } },
                equipment with { ItemId = 231001002, Attributes = new Dictionary<string, double> { ["hpMax"] = 1290 } },
                equipment with { ItemId = 231001002, Attributes = new Dictionary<string, double> { ["phyDef"] = 46, ["hpMax"] = 1150 } }
            ]);
            var targetPreview = BuildCraftingBrowser(treasure: false, preview with { Equipment = targetBag });
            PageHost.Children.Clear(); PageHost.Children.Add(targetPreview); UpdateLayout();
            Descendants<Expander>(targetPreview).Single(e => Equals(e.Header, "装备属性预览")).IsExpanded = true;
            UpdateLayout();
            Descendants<TextBox>(targetPreview).Single(t => AutomationProperties.GetName(t) == "最低防御").Text = "43";
            Descendants<TextBox>(targetPreview).Single(t => AutomationProperties.GetName(t) == "最低生命").Text = "1200";
            var allGear=Descendants<CheckBox>(targetPreview).Single(c=>Equals(c.Content,"要求全部词条达标"));
            Require(allGear.IsChecked==false && Descendants<TextBlock>(targetPreview).Any(t=>t.Text=="同款装备 4 项 · 达标 3 项 · 未达标 0 项 · 属性缺失 1 项"),"equipment_any_goal_default");
            allGear.IsChecked=true;
            Require(Descendants<TextBlock>(targetPreview).Any(t => t.Text == "同款装备 4 项 · 达标 1 项 · 未达标 2 项 · 属性缺失 1 项"),
                "crafting_equipment_target_distinguishes_matching_missing_and_below_threshold");
            var equipmentEvaluations = Descendants<ListBox>(targetPreview).Single(l => AutomationProperties.GetName(l) == "同款装备逐件判定");
            var evaluationRows = equipmentEvaluations.Items.Cast<string>().ToArray();
            Require(evaluationRows.Length == 4 && evaluationRows.Any(row => row.Contains("属性缺失") && row.Contains("未读取")) &&
                evaluationRows.All(row => row.Contains("要求 ≥ 43") && row.Contains("要求 ≥ 1200")), "equipment_target_exposes_each_copy_and_threshold");
            Descendants<TextBox>(targetPreview).Single(t => AutomationProperties.GetName(t) == "最低防御").Text = "?";
            Require(equipmentEvaluations.Visibility == Visibility.Collapsed && equipmentEvaluations.Items.Count == 0,
                "invalid_equipment_threshold_removes_stale_evaluations");
            var isolated=new CraftingSelection();
            var limitsDialog=new AppDialog(this,"贪妄云甲 · 属性目标",820);
            var rangeEditor=(Expander)BuildEquipmentTarget(212011041,null,isolated);
            rangeEditor.IsExpanded=true;
            limitsDialog.Body.Children.Add(rangeEditor);
            limitsDialog.AddAction("关闭",DialogChoice.Cancel);
            WithAutoDialog(()=>limitsDialog.ShowDialog(),"关闭",dialog=>
            {
                var boxes=Descendants<TextBox>(dialog).ToDictionary(b=>AutomationProperties.GetName(b));
                Require(boxes.Count==10 && boxes.ContainsKey("最低魂御率") && !boxes.ContainsKey("最低攻击"),"craft_dynamic_available_stats");
                var life=boxes["最低生命"];
                life.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,Environment.TickCount,
                    System.Windows.Input.MouseButton.Left){RoutedEvent=Control.PreviewMouseDoubleClickEvent});
                Require(life.Text=="7088" && isolated.TargetsFor(231001002).Count==0,"craft_fill_cap_isolated_by_result");
                life.Text="7089";
                Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("配置上限 7088")),"craft_over_cap_warning");
                life.Text="7088";
                boxes["最低幸运"].Text="4";boxes["最低吸血"].Text="30";
                var strict=Descendants<CheckBox>(dialog).Single();
                Require(!Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("最多出现 1 项随机属性")) &&
                    strict.IsChecked==false,"gear_random_alternatives_allowed");
                life.Text="999999";
                Require(!Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("超出范围")),"ignore_legacy_sentinel");
                dialog.UpdateLayout();
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"equipment-any.png"));
                strict.IsChecked=true;
                Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("最多出现 1 项随机属性")),"craft_random_conflict_warning");
                dialog.UpdateLayout();
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"equipment-limits.png"));
            });
            Go("inventory"); UpdateLayout();
            Descendants<Button>(PageHost).Single(b => Equals(b.Content, "法宝合成"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            UpdateLayout();
            Descendants<TextBox>(PageHost).Single(t => AutomationProperties.GetName(t) == "搜索配方").Text = "究天古剑";
            var recipePicker = Descendants<ComboBox>(PageHost).Single(c => AutomationProperties.GetName(c) == "选择配方");
            var firstRecipe = (CraftingRecipeVariant)recipePicker.SelectedItem;
            recipePicker.SelectedIndex = 1;
            var secondRecipe = (CraftingRecipeVariant)recipePicker.SelectedItem;
            UpdateLayout();
            Require(recipePicker.Items.Count == 7 && !firstRecipe.Requirements.SequenceEqual(secondRecipe.Requirements) &&
                secondRecipe.Requirements.All(row => Descendants<TextBlock>(PageHost).Any(t => t.Text == row.Name)),
                "crafting_treasure_picker_updates_the_materials");
            Descendants<Expander>(PageHost).Single(e => Equals(e.Header, "法宝条件预览")).IsExpanded = true;
            UpdateLayout();
            Descendants<CheckBox>(PageHost).Single(c => AutomationProperties.GetName(c) == "五行火").IsChecked = true;
            var growthTarget = Descendants<TextBox>(PageHost).Single(t => AutomationProperties.GetName(t) == "最低成长率");
            growthTarget.Text = 1.4m.ToString(CultureInfo.CurrentCulture);
            Require(Descendants<TextBlock>(PageHost).Any(t => t.Text.Contains("五行目标 火") && t.Text.Contains("目标高于配置上限")),
                "crafting_treasure_preview_flags_a_growth_target_above_the_official_limit");
            growthTarget.Text = 1.3m.ToString(CultureInfo.CurrentCulture);
            Require(Descendants<TextBlock>(PageHost).Any(t => t.Text.Contains("目标在配置上限内")),
                "crafting_treasure_preview_accepts_the_official_growth_boundary");
            var selectedGoal=treasureCrafting.TreasureFor(419000001);
            var otherGoal=treasureCrafting.TreasureFor(419000002);
            Require(selectedGoal.TargetElements.SetEquals([4u]) && selectedGoal.MinimumGrowth==growthTarget.Text &&
                otherGoal.TargetElements.Count==0 && otherGoal.MinimumGrowth=="" && !otherGoal.ExactElements,"treasure_goals_isolated_per_item");
            CaptureVisual(this, Path.Combine(captureDirectory!, "treasure-recipe-offline-light.png"));

            var treasureInventory = preview with
            {
                Equipment = new(20, 3, firstRecipe.Requirements.Select(row => new GameInventoryItem(row.ItemId,
                    row.Name, "装备", 1, "", 0, new Dictionary<string, double>(),Locked:false,InstanceToken:Guid.NewGuid().ToString("N"))).ToArray()),
                Souls = 200
            };
            var compose = BuildCraftingBrowser(treasure: true, treasureInventory);
            PageHost.Children.Clear(); PageHost.Children.Add(compose); UpdateLayout();
            var composePicker = Descendants<ComboBox>(compose).Single(c=>AutomationProperties.GetName(c)=="选择配方");
            Require(!Descendants<Button>(compose).Single(b => Equals(b.Content, "开始合成")).IsEnabled,
                "craft_compose_requires_active_save");
            Descendants<TextBox>(compose).Single(t => AutomationProperties.GetName(t) == "计划次数").Text = "2";
            composePicker.SelectedIndex = 0;
            Require(Descendants<TextBlock>(compose).Any(t => t.Text == "按材料与灵魂估算可尝试 1 次"),
                "crafting_treasure_preview_counts_equipment_for_the_selected_formula");
            composePicker.SelectedIndex = 1;
            Require(Descendants<TextBlock>(compose).Any(t => t.Text == "按材料与灵魂估算可尝试 0 次") &&
                Descendants<TextBox>(compose).Single(t => AutomationProperties.GetName(t) == "计划次数").Text == "2",
                "crafting_treasure_switch_preserves_plan_and_recalculates_the_shortage");
            UpdateLayout();
            CaptureVisual(this, Path.Combine(captureDirectory!, "treasure-recipe-fixture-light.png"));
            var compare=Descendants<Button>(compose).Single(b=>Equals(b.Content,"对比合成公式"));
            WithAutoDialog(()=>compare.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)),"取消",dialog=>
            {
                Require(Descendants<Button>(dialog).Count(b=>Equals(b.Content,"选择此公式"))==7 &&
                    Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("材料与灵魂可供 1 次")) &&
                    Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("缺 1）")),"treasure_compare_shows_all_material_gaps");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"treasure-formulas.png"));
            });
            WithAutoDialog(()=>compare.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)),null,dialog=>
            {
                var card=Descendants<ContentControl>(dialog).Single(c=>AutomationProperties.GetName(c)=="双击选择 "+firstRecipe.Label);
                var materials = Descendants<TextBlock>(card).Select(t=>t.Text).ToArray();
                Require(firstRecipe.Requirements.All(material=>materials.Any(s=>s.Contains(material.Name+" × "))) &&
                    Descendants<TextBlock>(dialog).All(t=>!System.Text.RegularExpressions.Regex.IsMatch(t.Text,@"#\s*\d+|\d{8,}")),
                    "treasure_formulas_show_names_and_quantities_without_item_ids");
                card.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,
                    Environment.TickCount,System.Windows.Input.MouseButton.Left){RoutedEvent=Control.MouseDoubleClickEvent});
                Require(!dialog.IsVisible && dialog.Choice==DialogChoice.Primary,"treasure_double_click_applies_selection_only");
            });
            UpdateLayout();
            Require(treasureCrafting.VariantIndex==0 && Descendants<TextBox>(compose).Single(t=>AutomationProperties.GetName(t)=="计划次数").Text=="2",
                "treasure_double_click_preserves_plan");
            var materialRole=Descendants<ComboBox>(compose).Single(c=>AutomationProperties.GetName(c)=="法宝材料角色");
            materialRole.SelectedItem="唐三藏";
            UpdateLayout();
            var narrowed=Descendants<ComboBox>(compose).Single(c=>AutomationProperties.GetName(c)=="选择配方");
            Require(narrowed.Items.Count==1 && narrowed.SelectedIndex==0 && treasureCrafting.VariantIndex==1 &&
                secondRecipe.Requirements.All(r=>Descendants<TextBlock>(compose).Any(t=>t.Text==r.Name)),
                "treasure_role_filtered_index_retains_original_variant");
            var switchSearch=Descendants<TextBox>(compose).Single(t=>AutomationProperties.GetName(t)=="搜索配方");
            switchSearch.Text="摩愿佛珠";UpdateLayout();
            Require(Descendants<ComboBox>(compose).Single(c=>AutomationProperties.GetName(c)=="选择配方").SelectedItem
                is CraftingRecipeVariant picked && picked.Label.StartsWith("唐三藏") &&
                treasureCrafting.PlannedAttempts=="2","treasure_switch_keeps_material_role_and_plan");
            materialRole.SelectedIndex=0;
            switchSearch.Text="究天古剑";UpdateLayout();
            var exactPreview = BuildCraftingBrowser(treasure: true, preview with
            {
                Equipment = new(20, 4,
                [
                    equipment with { ItemId = 419000001, FiveElements = [4, 2], Attributes = new Dictionary<string, double> { ["growthRate"] = 1.3 } },
                    equipment with { ItemId = 419000001, FiveElements = [1, 2, 4], Attributes = new Dictionary<string, double> { ["growthRate"] = 1.3 } },
                    equipment with { ItemId = 419000001, FiveElements = [2, 4], Attributes = new Dictionary<string, double> { ["growthRate"] = 1.29 } },
                    equipment with { ItemId = 419000001, Attributes = new Dictionary<string, double> { ["growthRate"] = 1.3 } }
                ])
            });
            PageHost.Children.Clear(); PageHost.Children.Add(exactPreview); UpdateLayout();
            Descendants<Expander>(exactPreview).Single(e => Equals(e.Header, "法宝条件预览")).IsExpanded = true;
            UpdateLayout();
            Descendants<CheckBox>(exactPreview).Single(c => AutomationProperties.GetName(c) == "五行木").IsChecked = true;
            var exactElements = Descendants<CheckBox>(exactPreview).Single(c => AutomationProperties.GetName(c) == "完全匹配五行");
            exactElements.IsChecked = true;
            Require(Descendants<TextBlock>(exactPreview).Any(t => t.Text == "同款法宝 4 项 · 达标 1 项 · 未达标 2 项 · 属性缺失 1 项") &&
                CraftingTargets.GrowthMeets(1.3 - 0.00000005, 1.3m) && !CraftingTargets.GrowthMeets(1.3 - 0.000001, 1.3m),
                "treasure_exact_elements_distinguish_supersets_and_keep_the_original_growth_tolerance");
            var treasureEvaluations = Descendants<ListBox>(exactPreview).Single(l => AutomationProperties.GetName(l) == "同款法宝逐件判定");
            Require(treasureEvaluations.Items.Cast<string>().Any(row => row.Contains("未达标") && row.Contains("五行")) &&
                treasureEvaluations.Items.Cast<string>().Any(row => row.Contains("属性缺失") && row.Contains("未读取")),
                "treasure_target_exposes_actual_elements_and_unknown_readback_per_copy");
            var reasons=treasureEvaluations.Items.Cast<string>().ToArray();
            Require(reasons[0].Contains("五行完全匹配") && reasons[1].Contains("多出金") &&
                reasons[2].Contains("成长率低于") && reasons[3].Contains("五行待核") && !reasons[3].Contains("五行 五行"),"treasure_per_copy_reasons");
            UpdateLayout();
            CaptureVisual(this,Path.Combine(captureDirectory!,"treasure-reasons.png"));
            exactElements.IsChecked = false;
            Require(Descendants<TextBlock>(exactPreview).Any(t => t.Text == "同款法宝 4 项 · 达标 4 项 · 未达标 0 项 · 属性缺失 0 项"),
                "treasure_any_mode_accepts_growth_or_element_alone");
            Require(Descendants<TextBlock>(exactPreview).Any(t=>t.Text.Contains("预留至少 4 个") && t.Text.Contains("16 格")),
                "treasure_space_guidance");
            Descendants<TextBox>(exactPreview).Single(t=>AutomationProperties.GetName(t)=="最低成长率").Text="";
            Require(Descendants<TextBlock>(exactPreview).Any(t=>t.Text=="同款法宝 4 项 · 达标 3 项 · 未达标 0 项 · 属性缺失 1 项"),
                "treasure_empty_growth_uses_elements_only");

            inventoryGroup = "道具背包";
            equipmentCrafting.Query = treasureCrafting.Query = "";
            equipmentCrafting.PlannedAttempts = treasureCrafting.PlannedAttempts = "1";

            Go("inventory"); UpdateLayout();
            Descendants<Button>(PageHost).Single(b => Equals(b.Content, "商城兑换"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            UpdateLayout();
            Require(inventoryRefreshButton is { IsEnabled: false } &&
                Descendants<ComboBox>(PageHost).Single(c=>AutomationProperties.GetName(c)=="商城类型").Items.Count == 3 &&
                Descendants<ListBox>(PageHost).Single().Items.Count == 31,
                "shop_preview_opens_offline_with_active_stores");
            var shopPicker = Descendants<ComboBox>(PageHost).Single(c => AutomationProperties.GetName(c) == "商城类型");
            var shopQuery = Descendants<TextBox>(PageHost).Single(t => AutomationProperties.GetName(t) == "搜索商品");
            var goodsFilter=Descendants<ComboBox>(PageHost).Single(c=>AutomationProperties.GetName(c)=="兑换物品");
            var statusFilter=Descendants<ComboBox>(PageHost).Single(c=>AutomationProperties.GetName(c)=="兑换条件");
            goodsFilter.SelectedItem=goodsFilter.Items.Cast<ShopProduct>().Single(p=>p.Id==156100001);
            statusFilter.SelectedIndex=4;
            UpdateLayout();
            var prices=Descendants<ListBox>(PageHost).Single().Items.Cast<ShopOffer>().ToArray();
            Require(prices.Length==2 && prices.All(o=>o.ItemId==156100001) && prices.Select(o=>o.Id).Distinct().Count()==2 &&
                prices.SequenceEqual(prices.OrderBy(o=>(decimal)o.Price/o.Quantity)),"shop_filter_preserves_all_matching_offer_ids");
            var offerList=Descendants<ListBox>(PageHost).Single();
            var shopImages=Descendants<CheckBox>(PageHost).Single(c=>Equals(c.Content,"加载道具图片"));
            var numbers=Descendants<ComboBox>(PageHost).Single(c=>AutomationProperties.GetName(c)=="商城商品编号");
            Require(numbers.Items.Cast<ShopOffer>().SequenceEqual(prices),"shop_numbers_keep_sorted_tier_order");
            var chosen=prices[1];
            numbers.SelectedIndex=1;UpdateLayout();
            Require(ReferenceEquals(offerList.SelectedItem,chosen) &&
                Descendants<TextBlock>(PageHost).Any(t=>t.Text.Contains($"商品编号 {chosen.Id} ·")),"shop_number_selects_exact_tier");
            offerList.SelectedItem=prices[0];
            Require(ReferenceEquals(numbers.SelectedItem,prices[0]),"shop_number_follows_row");
            offerList.SelectedItem=chosen;
            Require(offerList.Tag==null && !state.ActiveProfile.LoadShopIcons,"shop_icons_off_by_default");
            shopImages.IsChecked=true;shopImages.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            UpdateLayout();
            Require(Descendants<System.Windows.Controls.Image>(offerList).Any(i=>i.IsVisible &&
                i.Source is System.Windows.Media.Imaging.BitmapSource {PixelWidth:40}) &&
                !state.ActiveProfile.LoadItemIcons && state.ActiveProfile.LoadShopIcons &&
                Equals(offerList.SelectedItem,chosen),"shop_icons_use_item_not_offer_id_and_preserve_selection");
            var contextOptions=offerList.ContextMenu!.Items.Cast<MenuItem>().ToArray();
            WithAutoDialog(()=>contextOptions[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)),"关闭",dialog=>
            {
                Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("神兽森林") && t.Text.Contains($"#{chosen.Id}")),
                    "shop_context_description_matches_selected_offer");
            });
            var buyOption=contextOptions.Single(o=>Equals(o.Header,"购买…"));
            WithAutoDialog(()=>buyOption.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)),"填入预算",dialog=>{
                var amount=Descendants<TextBox>(dialog).Single(t=>AutomationProperties.GetName(t)=="购买份数");
                var apply=Descendants<Button>(dialog).Single(b=>Equals(b.Content,"填入预算"));
                var submit=Descendants<Button>(dialog).Single(b=>Equals(b.Content,"下一步核对"));
                bool HasLabel(string term)=>Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains(term));
                Require(amount.Text=="1" && HasLabel($"商品 #{chosen.Id}") && HasLabel($"物品 #{chosen.ItemId}") &&
                    !submit.IsEnabled && Descendants<Button>(dialog).Single(b=>Equals(b.Content,"取消")).IsDefault,
                    "shop_context_purchase_identity_cancel_and_offline");
                foreach(string bad in new[]{"0","-2","2.5","10001",""})
                {
                    amount.Text=bad;
                    Require(!apply.IsEnabled && !submit.IsEnabled && !HasLabel("预计扣除"),"shop_quantity_invalid_"+bad);
                }
                amount.Text="3";
                Require(HasLabel($"共 {chosen.Quantity*3:N0} 件 · 预计扣除 {chosen.Price*3:N0}") &&
                    apply.IsEnabled && !submit.IsEnabled,"shop_context_budget_bundle_count");
                dialog.UpdateLayout();
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"shop-buy-quantity.png"));
            });
            Require(Descendants<TextBox>(PageHost).Single(t=>AutomationProperties.GetName(t)=="预算份数").Text=="3" &&
                shopBudgets[chosen.Id]=="3" && shopBudgets.GetValueOrDefault(prices[0].Id)!="3","shop_right_click_budget_only_selected_price_tier");
            contextOptions[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));UpdateLayout();
            Require(offerList.Items.Count==2 && Equals(offerList.SelectedItem,chosen) && statusFilter.SelectedIndex==0,
                "shop_context_all_tiers_keep_offer");
            CaptureVisual(this,Path.Combine(captureDirectory!,"shop-price-tiers.png"));
            shopImages.IsChecked=false;shopImages.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));UpdateLayout();
            Require(offerList.Tag==null && !Descendants<System.Windows.Controls.Image>(offerList).Any(i=>i.IsVisible &&
                AutomationProperties.GetName(i)=="商城道具图"),"shop_icons_disable_clears_visuals");
            statusFilter.SelectedIndex=1;
            Require(Descendants<ListBox>(PageHost).Single().Items.Count==0,"shop_offline_never_shows_ready_offers");
            Require(!numbers.IsEnabled && numbers.SelectedItem==null && numbers.Items.Count==0,"shop_number_clears_on_empty");
            statusFilter.SelectedIndex=0;
            shopPicker.SelectedValue = "arena";
            shopQuery.Text = "幻响魔晶";
            Require(numbers.Items.Count==1 && numbers.SelectedItem is ShopOffer { Id:2121, Shop:"arena", Price:1000 },
                "arena_shop_has_only_the_verified_crystal");
            shopQuery.Text = "";
            shopPicker.SelectedValue = "theme";
            Require(goodsFilter.SelectedIndex==0 && !goodsFilter.Items.Cast<ShopProduct>().Any(p=>p.Id==156100001),
                "shop_item_filter_resets_on_shop_change");
            shopQuery.Text = "13008";
            var themeItem = Descendants<ListBox>(PageHost).Single().SelectedItem as ShopOffer;
            Require(numbers.IsEnabled && numbers.SelectedItem is ShopOffer {Id:13008} &&
                numbers.Items.Cast<ShopOffer>().All(o=>o.Shop=="theme"),"shop_number_tracks_category_and_search");
            Require(themeItem is { Id: 13008 } &&
                Descendants<TextBlock>(PageHost).Any(t => t.Text == "每份 30 主题币") &&
                Descendants<TextBlock>(PageHost).Any(t => t.Text == "主题币余额未读取"),
                "shop_preview_search_and_price_do_not_depend_on_login");
            CaptureVisual(this, Path.Combine(captureDirectory!, "shop-preview-theme-light.png"));
            shopPicker.SelectedValue = "theme";
            shopQuery.Text = "13008";
            var shopInventory = preview with { Items = new(8, 1, [new(143200009,"样例货币","道具",80,"",null,new Dictionary<string,double>())]) };
            var shopPane = BuildShopPreviewBrowser(shopInventory, new DateTimeOffset(2026,11,24,0,0,0,TimeSpan.FromHours(8)));
            PageHost.Children.Clear(); PageHost.Children.Add(shopPane); UpdateLayout();
            var shopDetails = Descendants<TextBlock>(shopPane).Select(t => t.Text).ToArray();
            Require(shopDetails.Contains("每份 30 主题币") && shopDetails.Contains("当前持有 80 主题币") &&
                shopDetails.Contains("每周限购 1 份 · 本周剩余未读取"), "shop_preview_shows_currency_balance_and_configured_weekly_limit");
            var shopBudget = Descendants<TextBox>(shopPane).Single(t => AutomationProperties.GetName(t) == "预算份数");
            Require(!Descendants<Button>(shopPane).Single(b => Equals(b.Content, "兑换所选商品")).IsEnabled &&
                shopDetails.Contains("本周已购记录未读取。"), "shop_exchange_disabled_for_unverified_weekly_balance");
            shopBudget.Text = "3";
            shopDetails = Descendants<TextBlock>(shopPane).Select(t => t.Text).ToArray();
            Require(shopDetails.Contains("预算 3 件 · 合计 90 主题币") &&
                shopDetails.Contains("还缺 10 主题币 · 按余额最多负担 2 份") &&
                shopDetails.Contains("预算份数超过限购上限 1 份。"), "shop_budget_shows_shortfall_and_limit_separately");
            CaptureVisual(this, Path.Combine(captureDirectory!, "shop-preview-fixture-light.png"));
            shopBudget.Text = "0";
            Require(Descendants<TextBlock>(shopPane).Any(t => t.Text.StartsWith("请输入 1 到", StringComparison.Ordinal)) &&
                !Descendants<TextBlock>(shopPane).Any(t => t.Text == "预算 3 件 · 合计 90 主题币"),
                "shop_budget_rejects_invalid_quantities_and_clears_stale_totals");
            var shopCategoryPicker = Descendants<ComboBox>(shopPane).Single(c => AutomationProperties.GetName(c) == "商城类型");
            var visibleShops = shopCategoryPicker.Items.Cast<ShopCategory>().Select(c => c.Id).ToArray();
            Require(!visibleShops.Contains("mid-autumn") && visibleShops.Contains("souls") && visibleShops.Contains("theme") &&
                !Descendants<CheckBox>(shopPane).Any(b => Equals(b.Content, "隐藏未上架、过期和关闭项")),
                "shop_automatically_hides_closed_categories_and_toggle");
            Descendants<TextBox>(shopPane).Single(t => AutomationProperties.GetName(t) == "搜索商品").Text = "13011";
            Require(Descendants<ListBox>(shopPane).Single().Items.Count == 0 &&
                Descendants<TextBlock>(shopPane).Any(t => t.Text == "没有匹配的商品。"),
                "shop_automatically_hides_expired_theme_offers");
            shopCategoryPicker.SelectedValue = "souls";
            Descendants<TextBox>(shopPane).Single(t => AutomationProperties.GetName(t) == "搜索商品").Text = "44";
            Require(!Descendants<ListBox>(shopPane).Single().Items.Cast<ShopOffer>().Any(o => o.Id == 44),
                "shop_automatically_hides_expired_souls_offers");
            shopCategoryId = "theme";
            shopSearch = "13008";
            shopBudgets[13008] = "1";
            var weeklyOffer = ShopPreviewCatalog.Offers.Single(offer => offer.Id == 13008);
            var boughtInventory = shopInventory with
            {
                WeeklyShopPurchases = new Dictionary<uint, uint> { [weeklyOffer.ItemId] = 1 }
            };
            var boughtPane = BuildShopPreviewBrowser(boughtInventory, DateTimeOffset.UtcNow);
            PageHost.Children.Clear(); PageHost.Children.Add(boughtPane); UpdateLayout();
            Require(Descendants<TextBlock>(boughtPane).Any(t => t.Text.Contains("本周剩余 0 份")) &&
                Descendants<TextBlock>(boughtPane).Any(t => t.Text == "预算份数超过本周剩余 0 份。"),
                "shop_preview_marks_exhausted_current_save_quota");
            shopCategoryId = "souls";
            shopSearch = "";
            selectedShopOffer = null;
            shopBudgets.Clear();
            inventoryGroup = "道具背包";
            var previousDraft=state.ActiveProfile.FarmingDraft;
            try
            {
                var family=catalog.Families[2];
                state.ActiveProfile.FarmingDraft=new() { Kind="dungeon",DefinitionId="DUNGEON",Dungeon=new() { FamilyId=family.Id,RegionId=family.Regions[0].Id,StageId=370391366 } };
                Go("farming");UpdateLayout();
                Require(string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text)).Contains("共用每周 10 次"),"mythic_mirror_exposes_shared_weekly_limit");
                CaptureVisual(this,Path.Combine(captureDirectory!,"mythic-mirror-light.png"));
                state.ActiveProfile.FarmingDraft.Dungeon=new() { FamilyId=family.Id,RegionId=family.Regions[3].Id,StageId=369431328 };
                RenderPage();UpdateLayout();
                Require(string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text)).Contains("神域每轮消耗 120 体力。完成所选关卡和后续关卡计 1 轮。"),"mythic_hidden_entrance_exposes_120_stamina_and_complete_round");
                var springDrops = Descendants<TextBlock>(PageHost).Select(t => t.Text).ToArray();
                Require(springDrops.Contains("永生魂环") && !springDrops.Contains("永生魂锥"), "preview_uses_selected_spring_route");
                CaptureVisual(this,Path.Combine(captureDirectory!,"mythic-hidden-light.png"));
                Require(catalog.Families[3].ToString()=="主题挑战","family_picker_displays_theme_challenge");
                var spiralFamily=catalog.Families.Single(f=>f.Regions.Any(r=>r.Stages.Any(s=>s.Id==369433209)));
                var spiralRegion=spiralFamily.Regions.Single(r=>r.Stages.Any(s=>s.Id==369433209));
                state.ActiveProfile.FarmingDraft.Dungeon=new() { FamilyId=spiralFamily.Id,RegionId=spiralRegion.Id,StageId=369433209 };
                RenderPage();UpdateLayout();
                var spiralFarmingText=string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text));
                Require(!Descendants<CheckBox>(PageHost).Any(c=>Equals(c.Content,"不通关")) && spiralFarmingText.Contains("通关领奖") && spiralFarmingText.Contains("次数副本，不消耗体力") && !spiralFarmingText.Contains("保留体力"),"spiral_farming_shows_clear_and_claim");
                var spiralInline=new StackPanel();BuildPlanDungeonEditor(spiralInline,state.ActiveProfile.FarmingDraft);
                Require(!Descendants<CheckBox>(spiralInline).Any(c=>Equals(c.Content,"不通关")) && Descendants<TextBlock>(spiralInline).Any(t=>t.Text=="通关领奖") && !Descendants<TextBlock>(spiralInline).Any(t=>t.Text=="保留体力"),"spiral_inline_plan_editor_shows_clear_and_claim");
                Require(spiralFarmingText.Contains("主要掉落") && spiralFarmingText.Contains("蟾衣") &&
                    Descendants<TextBlock>(spiralInline).Any(t => t.Text == "五毒印"), "drops_in_farming_and_plan_editors");
                CaptureVisual(this,Path.Combine(captureDirectory!,"spiral-prerequisite-light.png"));
                family=catalog.Families[6];
                var ancient=family.Regions.Single(r=>r.Id==DungeonCatalogCompatibility.AncientRegionId);
                state.ActiveProfile.FarmingDraft.Dungeon=new() { FamilyId=family.Id,RegionId=ancient.Id,StageId=ancient.Stages.Last().Id };
                RenderPage();UpdateLayout();
                var regionPicker=Descendants<ComboBox>(PageHost).Single(c=>c.ItemsSource is List<MapRegion>);
                var stagePicker=Descendants<ComboBox>(PageHost).Single(c=>c.ItemsSource is List<StageDefinition>);
                Require(regionPicker.Items.OfType<MapRegion>().Count(r=>r.Name.Contains("太古秘境"))==1 && ((MapRegion)regionPicker.SelectedItem).Name=="太古秘境","ancient_region_picker_has_one_flat_group");
                Require(stagePicker.Items.Count==10 && ((StageDefinition)stagePicker.SelectedItem).Id==ancient.Stages.Last().Id,"ancient_small_map_picker_keeps_all_ten_and_selection");
                CaptureVisual(this,Path.Combine(captureDirectory!,"ancient-flat-light.png"));
                Require(string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text)).Contains("10 个祭坛共用每日 2 次"),"ancient_ui_exposes_shared_two_use_pool");
                state.ActiveProfile.FarmingDraft.Dungeon=new() { FamilyId=family.Id,RegionId=family.Regions.Single(r=>r.Stages.Any(s=>s.Id==369413930)).Id,StageId=369413930 };
                RenderPage();UpdateLayout();
                Require(string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text)).Contains("所选关卡和三才祖巫计 1 轮"),"guardian_north_ui_exposes_complete_chain");
                CaptureVisual(this,Path.Combine(captureDirectory!,"guardian-north-light.png"));
                var guardianPicker = Descendants<ComboBox>(PageHost).Single(c => c.ItemsSource is List<StageDefinition>);
                guardianPicker.SelectedItem = guardianPicker.Items.Cast<StageDefinition>().Single(s => s.Id == 369413931);
                UpdateLayout();
                var westText = Descendants<TextBlock>(PageHost).Select(t => t.Text).ToArray();
                Require(westText.Contains("城西羽毛宝箱") && !westText.Contains("雪鸟之羽") &&
                    westText.Any(t => t.Contains("单刷仅结算城西主关卡") && t.Contains("两仪祖巫结算")),
                    "stage_change_refreshes_west_chest_and_constraints");
                CaptureVisual(this, Path.Combine(captureDirectory!, $"guardian-west-{state.Theme}.png"));
                state.ActiveProfile.FarmingDraft.Dungeon=new() { FamilyId=family.Id,RegionId=family.Regions.Single(r=>r.Stages.Any(s=>s.Id==369433331)).Id,StageId=369433331 };
                RenderPage();UpdateLayout();
                Require(string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text)).Contains("森林水底 → 赤鲤巢穴"),"forest_ui_exposes_entry_and_selected_nest");
                CaptureVisual(this,Path.Combine(captureDirectory!,"forest-nest-light.png"));

                var activityRegion=family.Regions.Single(r=>r.Stages.Any(s=>s.Id==369540338));
                try
                {
                    testMoment=new RoutineMoment(RoutineNow.At,RoutineCalendar.Parse(System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>("[]")));
                    Require(!PickerRegions(family).Contains(activityRegion) && PickerRegions(family,activityRegion).Contains(activityRegion) &&
                        PickerStages(activityRegion).Count==0, "unknown_calendar_keeps_saved_but_no_empty_selection");
                }
                finally { testMoment=null; }
                regionPicker=Descendants<ComboBox>(PageHost).Single(c=>c.ItemsSource is List<MapRegion>);
                regionPicker.SelectedItem=activityRegion; UpdateLayout();
                stagePicker=Descendants<ComboBox>(PageHost).Single(c=>c.ItemsSource is List<StageDefinition>);
                Require(family.Name=="其他副本" && activityRegion.Name=="活动副本" &&
                    stagePicker.Items.Cast<StageDefinition>().Select(s=>s.Id).SequenceEqual(new uint[] {371299709,372263364}) &&
                    stagePicker.SelectedItem is StageDefinition { Id:371299709 } && Draft().Dungeon?.StageId==371299709,
                    "expired_activity_dungeons_hidden_in_farming_picker");
                state.ActiveProfile.FarmingDraft=new() { Kind="dungeon",DefinitionId="DUNGEON",Dungeon=new() { FamilyId=family.Id,RegionId=activityRegion.Id,StageId=369540338 } };
                RenderPage();UpdateLayout();
                var variantPicker=Descendants<ComboBox>(PageHost).Single(c=>c.ItemsSource is List<ActivityVariant>);
                Require(((ActivityVariant)variantPicker.SelectedItem).Id=="default" && variantPicker.Items.Count==2,"activity_flower_preserves_original_default_nightmare");
                variantPicker.SelectedIndex=0;UpdateLayout();
                Require(state.ActiveProfile.FarmingDraft.Dungeon.VariantId=="normal" && DungeonExecutionCatalog.Find(state.ActiveProfile.FarmingDraft)!.MapId==2083,"activity_difficulty_picker_changes_execution_binding");
                CaptureVisual(this,Path.Combine(captureDirectory!,"activity-flower-light.png"));
                stagePicker=Descendants<ComboBox>(PageHost).Single(c=>c.ItemsSource is List<StageDefinition>);
                Require(stagePicker.SelectedItem is StageDefinition { Id:369540338 } && stagePicker.Items.Count==3 &&
                    !stagePicker.Items.Cast<StageDefinition>().Any(s=>s.Id==371149108),"saved_flower_is_only_archived_farming_option");
                Require(!Descendants<Button>(PageHost).Single(b=>Equals(b.Content,"加入当前方案")).IsEnabled &&
                    !materialStartButton!.IsEnabled && CurrentPlanBlocker(new() { Tasks = [QuickStage.Options(catalog)
                        .Single(s=>s.Map.ControlId==369540338).TaskFor(1,true)] })?.Contains("待核") == true,
                    "archive_blocks_add_and_start_before_login");
                stagePicker.SelectedItem=activityRegion.Stages.Single(s=>s.Id==371299709);UpdateLayout();
                Require(Descendants<Button>(PageHost).Single(b=>Equals(b.Content,"加入当前方案")).IsEnabled,
                    "current_event_can_be_added_after_archived_selection");
                Require(state.ActiveProfile.FarmingDraft.Dungeon.VariantId=="default" && !state.ActiveProfile.FarmingDraft.Settings.AllowActivityItems,"activity_target_change_resets_variant_and_consumable");
                state.ActiveProfile.FarmingDraft.Dungeon.StageId=371149108;
                RenderPage(); UpdateLayout();
                stagePicker=Descendants<ComboBox>(PageHost).Single(c=>c.ItemsSource is List<StageDefinition>);
                Require(stagePicker.SelectedItem is StageDefinition { Id:371149108 } && stagePicker.Items.Count==3,
                    "saved_basket_is_only_archived_farming_option");
                var basket=Descendants<CheckBox>(PageHost).Single(c=>Equals(c.Content,"尝试使用 1 个蟠桃篮领取额外奖励"));
                basket.IsChecked=true;basket.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Require(state.ActiveProfile.FarmingDraft.Settings.AllowActivityItems,"activity_consumable_requires_explicit_checkbox");
                CaptureVisual(this,Path.Combine(captureDirectory!,"activity-basket-light.png"));
                state.ActiveProfile.FarmingDraft.Dungeon.StageId=372070188;
                state.ActiveProfile.FarmingDraft.Settings.AllowActivityItems=false;
                state.ActiveProfile.FarmingDraft.Settings.DoNotClear=false;
                RenderPage();UpdateLayout();
                Require(!state.ActiveProfile.FarmingDraft.Settings.AllowActivityItems && !state.ActiveProfile.FarmingDraft.Settings.DoNotClear,"zhu_xie_selection_clears_inapplicable_settings");
                Require(!Descendants<CheckBox>(PageHost).Single(c=>Equals(c.Content,"不通关")).IsEnabled && string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text)).Contains("前八关"),"zhu_xie_ui_explains_cap_and_disables_nonclear");
                CaptureVisual(this,Path.Combine(captureDirectory!,"activity-zhu-xie-light.png"));

                state.ActiveProfile.FarmingDraft=new() { Kind="dungeon",DefinitionId="DUNGEON",Dungeon=new() { FamilyId=family.Id,RegionId=activityRegion.Id,StageId=371149055 } };
                var activityTask=state.ActiveProfile.FarmingDraft.Copy();Plan.Tasks.Add(activityTask);selectedTask=activityTask;page="daily";RenderPage();UpdateLayout();
                variantPicker=Descendants<ComboBox>(PageHost).Single(c=>c.ItemsSource is List<ActivityVariant>);
                variantPicker.SelectedIndex=0;UpdateLayout();
                stagePicker=Descendants<ComboBox>(PageHost).Single(c=>c.ItemsSource is List<StageDefinition>);
                Require(stagePicker.Items.Count==3 && stagePicker.SelectedItem is StageDefinition { Id:371149055 },
                    "inline_plan_editor_keeps_only_selected_archive");
                Require(activityTask.Dungeon!.VariantId=="normal" && DungeonSummary(activityTask).Contains("普通"),"activity_inline_plan_editor_keeps_difficulty_and_summary");
                activityTask.Enabled = true;
                stagePicker.SelectedItem = activityRegion.Stages.Single(s=>s.Id==371299709); UpdateLayout();
                Require(!activityTask.Enabled && VisibleTasks().Contains(activityTask) && activityTask.Dungeon.StageId==371299709,
                    "archive_replacement_requires_fresh_selection");
                Plan.Tasks.Remove(activityTask);selectedTask=selected;page="farming";

                state.ActiveProfile.FarmingDraft.Dungeon=new() { FamilyId=family.Id,RegionId=family.Regions.Single(r=>r.Stages.Any(s=>s.Id==369432056)).Id,StageId=369432056 };
                RenderPage();UpdateLayout();
                Require(string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text)).Contains("本组每日共用 3 次"),"mount_exposes_shared_quota_and_chain");
                CaptureVisual(this,Path.Combine(captureDirectory!,"mount-four-stage-light.png"));
                state.ActiveProfile.FarmingDraft.Dungeon=new() { FamilyId=family.Id,RegionId=family.Regions.Single(r=>r.Stages.Any(s=>s.Id==369432386)).Id,StageId=369432386 };
                RenderPage();UpdateLayout();
                Require(string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text)).Contains("结算后领取训练奖励"),"pet_training_exposes_reward_step");
                CaptureVisual(this,Path.Combine(captureDirectory!,"pet-training-light.png"));
                family=catalog.Families[0];
                state.ActiveProfile.FarmingDraft.Dungeon=new() { FamilyId=family.Id,RegionId=family.Regions[6].Id,StageId=372446793 };
                RenderPage();UpdateLayout();
                Require(string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text)).Contains("完成材料关卡，随后结算"),"material_only_explains_skipped_boss");
                CaptureVisual(this,Path.Combine(captureDirectory!,"special-materials-light.png"));
                state.ActiveProfile.FarmingDraft.Dungeon=new() { FamilyId=family.Id,RegionId=family.Regions[7].Id,StageId=372446803 };
                RenderPage();UpdateLayout();
                Require(string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text)).Contains("幽冥鬼子"),"second_art_exposes_exact_hidden_branch");
                Require(Descendants<Button>(PageHost).Any(b=>Equals(b.Content,"开始刷取")) && Descendants<Button>(PageHost).Any(b=>Equals(b.Content,"加入当前方案")),"special_entrances_have_single_and_plan_actions");
                CaptureVisual(this,Path.Combine(captureDirectory!,"special-weapon-light.png"));

                var moyin = QuickStage.Mainline(catalog).Single(s => s.Map.MapId == 66);
                state.ActiveProfile.FarmingDraft = moyin.TaskFor(1, true);
                RenderPage(); UpdateLayout();
                var moyinText = Descendants<TextBlock>(PageHost).Select(t => t.Text).ToArray();
                Require(Descendants<ComboBox>(PageHost).Any(c => c.SelectedItem is StageDefinition { Id: 372600066 }) &&
                    moyinText.Contains("Boss：香音神") && moyinText.Contains("幻响防具制作书") &&
                    moyinText.Contains("自动续打 Boss 房") && !moyinText.Any(t => t.Contains("#66") || t.Contains("#1053")) &&
                    moyinText.Any(t => t.Contains("两段均结算后计 1 轮")), "moyin_farming_preview_and_settlement");
                var moyinDelay = Descendants<TextBox>(PageHost).Single(t => AutomationProperties.GetName(t) == "结算间隔 ms");
                var safeDelay = Descendants<Button>(PageHost).Single(b => Equals(b.Content, "设为 3,000 ms"));
                const string moyinWarning = "结算间隔低于当前关卡参考耗时 3,000 ms。该数值不能保证账号安全。";
                Require(moyinDelay.Text == "1000" && safeDelay.IsVisible && moyinText.Contains(moyinWarning),
                    "moyin_reference_is_not_an_account_safety_guarantee");
                safeDelay.BringIntoView();
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                CaptureVisual(this, Path.Combine(captureDirectory!, $"moyin-farming-{state.Theme}.png"));
                moyinDelay.Text = "999";
                UpdateLayout();
                Require(safeDelay.IsVisible && Descendants<TextBlock>(PageHost).Any(t => t.IsVisible && t.Text == SettlementReminder),
                    "moyin_keeps_subsecond_reminder");
                moyinDelay.Text = "2999";
                UpdateLayout();
                Require(Descendants<TextBlock>(PageHost).Any(t => t.IsVisible && t.Text == moyinWarning),
                    "moyin_warning_just_below_reference");
                safeDelay.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                UpdateLayout();
                Require(moyinDelay.Text == "3000" && state.ActiveProfile.FarmingDraft.Settings.SettlementDelayMs == 3000 &&
                    !safeDelay.IsVisible && !Descendants<TextBlock>(PageHost).Any(t => t.IsVisible && t.Text == moyinWarning),
                    "moyin_one_click_sets_delay_and_clears_warning");

                var flowerSea = DungeonExecutionCatalog.Maps.Single(m => m.MapId == 507);
                family = catalog.Families[1];
                state.ActiveProfile.FarmingDraft.Dungeon = new()
                {
                    FamilyId = family.Id, RegionId = family.Regions.Single(r => r.Stages.Any(s => s.Id == flowerSea.ControlId)).Id,
                    StageId = flowerSea.ControlId
                };
                RenderPage(); UpdateLayout();
                var nightmareText = Descendants<TextBlock>(PageHost).Select(t => t.Text).ToArray();
                Require(nightmareText.Contains("Boss：叶妖沙华") && nightmareText.Contains("各职业那刹武器制作书") &&
                    nightmareText.Contains("当前路线自动续打「噩梦叶妖沙华」Boss 房") && !nightmareText.Any(t => t.Contains("#10350")),
                    "nightmare_preview_shows_executed_boss_room");
                CaptureVisual(this, Path.Combine(captureDirectory!, $"nightmare-drops-{state.Theme}.png"));

                var pointMap=DungeonExecutionCatalog.Maps.Single(m=>m.MapId==2068);
                family=catalog.Families.Single(f=>f.Regions.Any(r=>r.Stages.Any(s=>s.Id==pointMap.ControlId)));
                var pointRegion=family.Regions.Single(r=>r.Stages.Any(s=>s.Id==pointMap.ControlId));
                state.ActiveProfile.FarmingDraft=new() { Kind="dungeon",DefinitionId="DUNGEON",Dungeon=new() { FamilyId=family.Id,RegionId=pointRegion.Id,StageId=pointMap.ControlId } };
                RenderPage();UpdateLayout();
                var points=Descendants<CheckBox>(PageHost).Single(c=>Equals(c.Content,"允许点券刷图"));
                Require(points.IsEnabled && points.IsChecked!=true,"point_switch_is_available_but_off_by_default");
                points.IsChecked=true;points.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));UpdateLayout();
                Require(DungeonExecutionCatalog.Blocker(state.ActiveProfile.FarmingDraft)?.Contains("支出上限")==true && string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text)).Contains("每轮花费 200 点券"),"point_switch_exposes_price_and_requires_positive_budget");
                state.ActiveProfile.FarmingDraft.Settings.PointBudget=700;RenderPage();UpdateLayout();
                var budgetInput=Descendants<TextBox>(PageHost).Single(t=>t.Text=="700");budgetInput.Text="400";
                Require(state.ActiveProfile.FarmingDraft.Settings.PointBudget==400 && DungeonExecutionCatalog.Blocker(state.ActiveProfile.FarmingDraft) is null,"point_budget_editor_commits_valid_amount");
                budgetInput.BringIntoView();UpdateLayout();CaptureVisual(this,Path.Combine(captureDirectory!,"point-budget-light.png"));
                var pointTask=state.ActiveProfile.FarmingDraft.Copy();Plan.Tasks.Add(pointTask);selectedTask=pointTask;page="daily";RenderPage();UpdateLayout();
                points=Descendants<CheckBox>(PageHost).Single(c=>Equals(c.Content,"允许点券刷图"));points.IsChecked=false;points.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));UpdateLayout();
                Require(!pointTask.Settings.AllowPointCurrency && pointTask.Settings.PointBudget==400 && DungeonExecutionCatalog.Blocker(pointTask) is null,"inline_point_switch_can_disable_spending_without_erasing_budget");
                Plan.Tasks.Remove(pointTask);selectedTask=selected;page="farming";RenderPage();UpdateLayout();
                var pointFamilyPicker=Descendants<ComboBox>(PageHost).Single(c=>c.ItemsSource is List<FeatureFamily>);pointFamilyPicker.SelectedIndex=0;UpdateLayout();
                Require(!state.ActiveProfile.FarmingDraft.Settings.AllowPointCurrency && state.ActiveProfile.FarmingDraft.Settings.PointBudget==400,"changing_feature_does_not_inherit_point_spending_authorization");
                Require(!Descendants<CheckBox>(PageHost).Single(c=>Equals(c.Content,"允许点券刷图")).IsEnabled,"stamina_or_free_only_target_does_not_offer_unverified_point_payment");
            }
            finally { state.ActiveProfile.FarmingDraft=previousDraft; }
            routineGroup = "普通任务"; Go("routine"); UpdateLayout();
            var add = Descendants<Button>(PageHost).First(b => Equals(b.Content, "配置并加入"));
            WithAutoDialog(() => add.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)), "加入执行方案");
            Require(page == "daily" && Plan.Tasks.Count == tasks.Count + 1 && Plan.Tasks[^1].Kind == "action", "daily_card_adds_action_to_active_plan");
            Plan.Tasks.RemoveAt(Plan.Tasks.Count - 1);

            var recipe = Plan.Tasks.First(t => t.Kind == "daily" && t.Values.ContainsKey("count"));
            selectedTask = recipe; RefreshTasks(); UpdateLayout();
            var countInput = Descendants<TextBox>(PageHost).Single(t => t.Text == recipe.Values["count"].ToString());
            int countBefore = recipe.Values["count"];
            countInput.Text = "0";
            Require(inputErrors.Contains(recipe.InstanceId + ".count") && recipe.Values["count"] == countBefore, "invalid_inline_count_is_visible_and_does_not_commit");
            countInput.Text = "9";
            Require(inputErrors.Count == 0 && recipe.Values["count"] == 9 && rowSummaries[recipe.InstanceId].Text.Contains("9 次"), "inline_count_updates_model_and_card_summary");
            recipe.Values["count"] = countBefore;

            var dungeon = Plan.Tasks.First(t => t.Kind == "dungeon");
            var before = dungeon.Dungeon!.Copy(); selectedTask = dungeon; RefreshTasks(); UpdateLayout();
            var familyPicker = Descendants<ComboBox>(PageHost).Single(c => c.ItemsSource is List<FeatureFamily>);
            familyPicker.SelectedIndex = 1;
            var nextFamily = catalog.Families[1];
            Require(dungeon.Dungeon.FamilyId == nextFamily.Id && dungeon.Dungeon.RegionId == nextFamily.Regions[0].Id && dungeon.Dungeon.StageId == nextFamily.Regions[0].Stages[0].Id, "inline_family_change_resets_region_and_stage");
            dungeon.Dungeon = before;

            bool[] flags = Plan.Tasks.Select(t => t.Enabled).ToArray();
            var uncheckedDaily = Plan.Tasks.First(t => t.Kind == "action"); uncheckedDaily.Enabled = false;
            var beforeDelete = System.Text.Json.JsonSerializer.Serialize(Plan.Tasks, JsonFormat.Options);
            planFacet = "日常任务"; dailyQuery = ""; onlyEnabled = false; page = "daily"; RenderPage();
            var expired=catalog.Task("RCP-010").Create();
            expired.Enabled=false;
            Plan.Tasks.Add(expired);
            RefreshTasks();
            Require(!VisibleTasks().Contains(expired),"planner_excludes_expired_saved_tasks");
            bool hiddenFlag = dungeon.Enabled;
            var initial = Plan.Tasks.Select(t=>t.Enabled).ToArray();
            selectVisible!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Require(!expired.Enabled && uncheckedDaily.Enabled && dungeon.Enabled == hiddenFlag && Equals(selectVisible.Content,"取消全选"), "plan_select_all_visible");
            selectVisible.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Require(!uncheckedDaily.Enabled && !recipe.Enabled && dungeon.Enabled == hiddenFlag && Equals(selectVisible.Content,"全选"), "plan_deselect_visible");
            dailyQuery="__empty_filter_for_check__"; RefreshTasks();
            Require(!selectVisible.IsEnabled,"plan_empty_filter_disables_select_all");
            dailyQuery="";
            for (int i=0;i<initial.Length;i++) Plan.Tasks[i].Enabled=initial[i];
            RefreshTasks();
            Require(planCapacity!.Content.ToString()!.Contains($"{Plan.Tasks.Count}/500 · 非当期 1 项") &&
                planCapacity.IsEnabled, "planner_capacity_counts_hidden_daily");
            planCapacity.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Require(archivedTasks!.IsExpanded && !Descendants<CheckBox>(archivedTasks).Any() &&
                !Descendants<ComboBox>(archivedTasks).Any(), "hidden_daily_read_only");
            var priorIndex = Plan.Tasks.IndexOf(expired);
            Descendants<Button>(archivedTasks).Single(b=>Equals(b.Content,"移出方案"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Require(!Plan.Tasks.Contains(expired) && !planCapacity!.IsEnabled &&
                lastRemoval?.Items.Single().Task == expired, "hidden_daily_removed_individually");
            RestoreLastRemoval();
            Require(Plan.Tasks[priorIndex]==expired && !expired.Enabled && lastRemoval==null, "hidden_daily_undo");
            Plan.Tasks.Remove(expired);
            var menu = BuildBatchMenu();
            var labels = menu.Items.OfType<MenuItem>().Select(m => m.Header.ToString() ?? "").ToList();
            Require(labels.Count == 3 && labels.Any(n => n.StartsWith("删除已勾选")) && labels.All(n => !n.Contains("启用") && !n.Contains("停用")), "batch_menu_offers_delete_and_undo_without_enable_disable");
            selectedTask=recipe; RefreshTasks();UpdateLayout();
            await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            Border Row(TaskInstance item)=>(Border)planRows!.Children[VisibleTasks().ToList().IndexOf(item)];
            void RightClick(UIElement element)=>element.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Right)
                {RoutedEvent=Mouse.MouseUpEvent});
            RightClick(Row(uncheckedDaily));
            Require(activeBatchMenu==null && !uncheckedDaily.Enabled,"right_click_unchecked_does_not_select_or_delete");
            var editor=Descendants<TextBox>(Row(recipe)).First();
            RightClick(editor);
            Require(activeBatchMenu==null,"batch_menu_leaves_editor_context_alone");
            RightClick(Row(recipe));
            var popup=activeBatchMenu;
            Require(popup is {IsOpen:true},"checked_row_right_click_opens_menu");
            Require(popup!.PlacementTarget==Row(recipe) && popup.Placement==System.Windows.Controls.Primitives.PlacementMode.MousePoint,
                "checked_row_right_click_anchors_at_pointer");
            Require(popup.Items.OfType<MenuItem>().Select(m=>m.Header).SequenceEqual(labels) &&
                popup.Items.OfType<MenuItem>().Select(m=>m.IsEnabled).SequenceEqual(menu.Items.OfType<MenuItem>().Select(m=>m.IsEnabled)) &&
                System.Text.Json.JsonSerializer.Serialize(Plan.Tasks,JsonFormat.Options)==beforeDelete,
                "checked_row_right_click_has_same_batch_menu_without_changing_tasks");
            await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            popup.UpdateLayout();
            CaptureVisual(popup,Path.Combine(captureDirectory!,"batch-right-click.png"));
            popup.IsOpen=false;
            popup.Items.OfType<MenuItem>().First().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Require(!Plan.Tasks.Contains(recipe) && Plan.Tasks.Contains(uncheckedDaily) && Plan.Tasks.Contains(dungeon), "delete_respects_filter_and_keeps_unchecked_and_hidden_tasks");
            RestoreLastRemoval();
            Require(System.Text.Json.JsonSerializer.Serialize(Plan.Tasks, JsonFormat.Options) == beforeDelete && lastRemoval is null, "undo_restores_exact_order_identity_options_and_flags");
            for (int i = 0; i < flags.Length; i++) Plan.Tasks[i].Enabled = flags[i];

            var resources = string.Join("\n", Descendants<TextBlock>(MonitorHost).Select(t => t.Text));
            Require(resources.Contains("灵魂数") && resources.Contains("体力值") && !resources.Contains("共享体力"), "monitor_exposes_souls_and_plain_stamina_label");
            string queueBefore = System.Text.Json.JsonSerializer.Serialize(Plan.Tasks, JsonFormat.Options);
            routineGroup = "普通任务"; Go("routine"); UpdateLayout();
            var single = Descendants<Button>(PageHost).First(b => Equals(b.Content, "单独启动"));
            WithAutoDialog(() => single.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)), "取消", dialog =>
            {
                if (!dialog.Title.StartsWith("配置任务 · ") || dialog.WindowStyle != WindowStyle.None) throw new InvalidDataException("Unexpected standalone dialog");
                CaptureVisual(dialog, Path.Combine(captureDirectory!, "single-start-light.png"));
            });
            Require(System.Text.Json.JsonSerializer.Serialize(Plan.Tasks, JsonFormat.Options) == queueBefore, "standalone_button_preflights_without_adding_or_changing_plan");
            Require(!CheckStandalone(catalog.Task("RCP-020").Create()).Available, "standalone_respects_unconnected_backend");
            WithAutoDialog(() => EditRecipe(catalog.Task("RCP-020"), true), "取消", dialog =>
            {
                Descendants<Expander>(dialog).Single(e=>Equals(e.Header,"消耗与预算")).IsExpanded=true;dialog.UpdateLayout();
                if (dialog.WindowStyle != WindowStyle.None || Descendants<ComboBox>(dialog).Count() != 3) throw new InvalidDataException("Recipe form lost style, original selectors or resource policy");
                var third=Descendants<Button>(dialog).Single(b=>Equals(b.Content,"三阶 · 1 ▾"));
                var fuhu=third.ContextMenu!.Items.Cast<MenuItem>().Single();
                fuhu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                dialog.UpdateLayout();
                Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("配置等级 90 · 挑战顺序：伏虎罗汉3阶")) && fuhu.InputGestureText=="Lv.90" &&
                    Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("四阶风廉羽扇")),"recipe_select_exact_third");
                CaptureVisual(dialog, Path.Combine(captureDirectory!, "recipe-dialog-light.png"));
            });
            Require(System.Text.Json.JsonSerializer.Serialize(Plan.Tasks, JsonFormat.Options) == queueBefore, "styled_recipe_form_cancel_keeps_plan_unchanged");
            WithAutoDialog(()=>EditRecipe(catalog.Task("RCP-001")),"取消",dialog=>
            {
                Require(!Descendants<CheckBox>(dialog).Any(c=>Equals(c.Content,"不通关")) && string.Join("\n",Descendants<TextBlock>(dialog).Select(t=>t.Text)).Contains("通关后结算"),"three_stars_recipe_exposes_completion_policy");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"three-stars-daily-light.png"));
            });
            var threeStarsButton=catalog.Buttons.Single(b=>b.Id=="BTN-370062310");
            WithAutoDialog(()=>EditDailyOperation(FeatureOrganization.CreateAction(threeStarsButton),false),"取消",dialog=>
            {
                Require(!Descendants<CheckBox>(dialog).Any(c=>Equals(c.Content,"不通关")) && string.Join("\n",Descendants<TextBlock>(dialog).Select(t=>t.Text)).Contains("通关后结算"),"three_stars_single_uses_same_completion_policy");
            });
            WithAutoDialog(()=>EditRecipe(catalog.Task("RCP-016")),"取消",dialog=>
            {
                var text=string.Join("\n",Descendants<TextBlock>(dialog).Select(t=>t.Text));
                Require(!Descendants<CheckBox>(dialog).Any(c=>Equals(c.Content,"不通关")) && text.Contains("通关领奖") && text.Contains("次数副本，不消耗体力") && !text.Contains("保留体力"),"spiral_recipe_shows_clear_and_claim");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"spiral-daily-prerequisite-light.png"));
            });
            var spiralButton=catalog.Buttons.Single(b=>b.Id=="BTN-370062320");
            WithAutoDialog(()=>EditDailyOperation(FeatureOrganization.CreateAction(spiralButton),false),"取消",dialog=>
            {
                var text=string.Join("\n",Descendants<TextBlock>(dialog).Select(t=>t.Text));
                Require(!Descendants<CheckBox>(dialog).Any(c=>Equals(c.Content,"不通关")) && text.Contains("通关领奖") && text.Contains("次数副本，不消耗体力") && !text.Contains("保留体力"),"spiral_five_shortcut_shows_clear_and_claim");
            });
            WithAutoDialog(() => EditRecipe(catalog.Task("RCP-003")), "取消", dialog =>
            {
                Require(Descendants<ComboBox>(dialog).Count(c=>c.SelectedValuePath=="EntityId")==3 && Descendants<Button>(dialog).Any(b=>Equals(b.Content,"读取宠物列表")),"pet_daily_exposes_three_real_pet_selectors");
                var timingText=string.Join("\n",Descendants<TextBlock>(dialog).Select(t=>t.Text));
                Require(timingText.Contains("场次间隔 ms") && !timingText.Contains("结算间隔 ms"),"pet_arena_shows_round_gap_without_unused_settlement_delay");
                Descendants<Expander>(dialog).Single(e=>Equals(e.Header,"消耗与预算")).IsExpanded=true;dialog.UpdateLayout();
                var follow=Descendants<CheckBox>(dialog).Single(x=>Equals(x.Content,"跟随游戏内斗宠阵容"));
                Require(follow.IsChecked==true && Descendants<ComboBox>(dialog).Where(c=>c.SelectedValuePath=="EntityId").All(c=>!c.IsEnabled),
                    "pet_arena_defaults_to_current_save_layout");
                Require(Descendants<CheckBox>(dialog).Where(b=>b!=follow).All(b=>b.IsChecked!=true),"daily_consumption_permissions_are_off_by_default");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"daily-pet-team-light.png"));
            });
            Require(System.Text.Json.JsonSerializer.Serialize(Plan.Tasks, JsonFormat.Options)==queueBefore,"daily_extended_dialog_cancel_keeps_saved_plan_unchanged");
            WithAutoDialog(()=>EditDailyOperation(FeatureOrganization.CreateAction(catalog.Button("BTN-370062311")),false),"取消",dialog=>
            {
                Require(Descendants<ComboBox>(dialog).Any(c=>Equals(c.SelectedItem,"按当前剩余免费次数")),"arena_shortcut_defaults_to_current_free_challenges");
                var timingText=string.Join("\n",Descendants<TextBlock>(dialog).Select(t=>t.Text));
                Require(timingText.Contains("场次间隔 ms") && !timingText.Contains("结算间隔 ms"),"arena_shows_round_gap_without_unused_settlement_delay");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"arena-shortcut-light.png"));
            });
            var planBeforeDelete=Plan;
            WithAutoDialog(DeleteCurrentPlan,"取消",dialog=>
            {
                Require(dialog.Title=="删除当前方案" && Descendants<Button>(dialog).Any(b=>Equals(b.Content,"取消") && b.IsDefault),
                    "delete_plan_safe_cancel_default");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"delete-plan.png"));
            });
            Require(ReferenceEquals(planBeforeDelete,Plan),"delete_plan_cancel_keeps_current_plan");
            WithAutoDialog(()=>EditRecipe(catalog.Task("RCP-008")),"取消",dialog=>
            {
                var choice=Descendants<ComboBox>(dialog).Single(x=>AutomationProperties.GetName(x)=="冒险执行方式");
                var board=Descendants<ComboBox>(dialog).Single(x=>AutomationProperties.GetName(x)=="投掷棋盘");
                Require(choice.SelectedIndex==3 && choice.Items.Cast<string>().SequenceEqual(new[]{"仅领取","仅投掷","领取后投掷指定次数","领取后投掷全部已有骰子"}),
                    "new_adventure_default_claim_all");
                Require(board.SelectedIndex==0 && board.Items.Cast<string>().SequenceEqual(new[]{"4399 冒险","9981 冒险","2026 冒险"}),
                    "unified_board_choices");
                var join=Descendants<Button>(dialog).Single(b=>Equals(b.Content,"加入执行方案"));
                var run=Descendants<Button>(dialog).Single(b=>Equals(b.Content,"单独启动"));
                Require(!join.IsEnabled && !run.IsEnabled,"dice_unapproved_neither_joins_nor_starts");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"adventure-default.png"));
                choice.SelectedIndex=0;dialog.UpdateLayout();
                Require(join.IsEnabled && run.IsEnabled,"dice_claim_only_works_without_item_permission");
                Require(!board.IsEnabled && !Descendants<CheckBox>(dialog).Any(x=>Equals(x.Content,"允许消耗背包中的骰子") && x.IsVisible),
                    "claim_only_hides_authorization");
                choice.SelectedIndex=1; board.SelectedIndex=1;
                dialog.UpdateLayout();
                Require(Descendants<CheckBox>(dialog).Any(x=>Equals(x.Content,"允许消耗背包中的骰子") && x.IsVisible && x.IsChecked==false),
                    "adventure_roll_requires_explicit_opt_in");
                choice.SelectedIndex=2;board.SelectedIndex=2;dialog.UpdateLayout();
                Require(board.IsEnabled && Descendants<TextBlock>(dialog).Any(x=>x.Text=="计划投掷次数" && x.IsVisible),"bounded_adventure_count_visible");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"adventure-count.png"));
                choice.SelectedIndex=3;
                dialog.UpdateLayout();
                Require(board.SelectedIndex==2 && !Descendants<TextBlock>(dialog).Any(x=>x.Text=="计划投掷次数" && x.IsVisible),"adventure_stock_keeps_selected_board");
            });
            var diceDraft=catalog.Task("RCP-008").Create();
            DailyExecutionCatalog.NewAdventure(diceDraft);
            var adventureDialog=new AppDialog(this,"冒险骰子",680);
            BuildDailyOptions(adventureDialog.Body,diceDraft,()=>{});
            adventureDialog.AddAction("取消",DialogChoice.Cancel);
            WithAutoDialog(()=>adventureDialog.ShowDialog(),"取消",dialog=>
            {
                var choice=Descendants<ComboBox>(dialog).Single(x=>AutomationProperties.GetName(x)=="冒险执行方式");
                var board=Descendants<ComboBox>(dialog).Single(x=>AutomationProperties.GetName(x)=="投掷棋盘");
                var use=Descendants<CheckBox>(dialog).Single(x=>Equals(x.Content,"允许消耗背包中的骰子"));
                use.IsChecked=true;use.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                board.SelectedIndex=1;
                Require(diceDraft.Daily.AdventureBoard==9981 && diceDraft.Daily.ItemLimit==9999 &&
                    DailyExecutionCatalog.Blocker(diceDraft)==null,"adventure_all_authorized_after_consent");
                choice.SelectedIndex=2;
                Require(diceDraft.Daily.ItemLimit==1 && diceDraft.Daily.Count==1 &&
                    diceDraft.Daily.AdventureMode=="claim-roll","adventure_stock_budget_removed_on_mode_change");
                choice.SelectedIndex=1;
                dialog.UpdateLayout();
                var numbers=Descendants<TextBox>(dialog).Where(t=>t.IsVisible).ToArray();
                var stock=Descendants<CheckBox>(dialog).Single(x=>x.Content?.ToString()?.StartsWith("仅投掷时")==true);
                void UseStock(bool selected)
                {
                    stock.IsChecked=selected;
                    stock.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                    dialog.UpdateLayout();
                }
                numbers[0].Text="8";
                Require(numbers.Length==2 && numbers[1].Text=="8" && diceDraft.Daily.Count==8 &&
                    diceDraft.Daily.ItemLimit==8,"dice_manual_count_still_tracks_equal_limit");
                UseStock(true);
                Require(diceDraft.Daily.AdventureMode=="stock" && diceDraft.Daily.ItemLimit==8 &&
                    !numbers[0].IsVisible && numbers[1].IsVisible && numbers[1].Text=="8" &&
                    diceDraft.Copy().Daily.ItemLimit==8 && diceDraft.Daily.AdventureBoard==9981,
                    "dice_stock_retains_equal_cap_in_ui_and_copy");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"dice-stock-preserved.png"));
                UseStock(false);
                numbers[0].Text="6";
                numbers[1].Text="3";
                UseStock(true);
                Require(diceDraft.Daily.ItemLimit==3 && numbers[1].Text=="3","dice_stock_retains_independent_cap");
                UseStock(false);
                numbers[0].Text="0";
                Require(HasInputErrors(diceDraft),"dice_invalid_visible_count_is_blocked");
                UseStock(true);
                Require(!HasInputErrors(diceDraft) && diceDraft.Daily.ItemLimit==3,"dice_stock_resets_hidden_invalid_count_only");
                choice.SelectedIndex=3;
                Require(!diceDraft.Daily.AllowItems && diceDraft.Daily.ItemLimit==0,"adventure_never_escalates_a_fixed_budget");
                choice.SelectedIndex=0;
                Require(diceDraft.Daily.AdventureBoard==null && DailyExecutionCatalog.Find(diceDraft)?.Key=="grid-dice",
                    "adventure_claim_only_restores_legacy_workflow");
            });
            CheckPlanCorrections(Require);
            CheckCapacityAndHidden(Require);
            string? renamed = "unset";
            WithAutoDialog(() => renamed = AskName("重命名方案", "方案名称", Plan.Name), "取消", dialog =>
            {
                if (dialog.WindowStyle != WindowStyle.None) throw new InvalidDataException("Native name dialog returned");
                CaptureVisual(dialog, Path.Combine(captureDirectory!, "name-dialog-light.png"));
            });
            Require(renamed is null, "styled_name_dialog_cancel_keeps_name_unchanged");

            dirty = true;
            WithAutoDialog(Close, "继续编辑", dialog =>
            {
                if (dialog.Title != "保存更改后退出？" || dialog.WindowStyle != WindowStyle.None) throw new InvalidDataException("Native exit prompt returned");
                CaptureVisual(dialog, Path.Combine(captureDirectory!, "exit-dialog-light.png"));
            });
            Require(IsVisible && dirty, "styled_exit_cancel_keeps_window_open_and_unsaved_edits");
            DialogChoice result = DialogChoice.Cancel;
            WithAutoDialog(() => result = AppDialog.ShowMessage(this, "保存更改后退出？", "你有未保存的更改。", "保存并退出", "不保存退出", "继续编辑"), "不保存退出");
            Require(result == DialogChoice.Secondary, "styled_dialog_discard_result_is_distinct_from_cancel");
            WithAutoDialog(() => result = AppDialog.ShowMessage(this, "保存更改后退出？", "你有未保存的更改。", "保存并退出", "不保存退出", "继续编辑"), "保存并退出");
            Require(result == DialogChoice.Primary, "styled_dialog_save_result_is_distinct_from_discard");
            WithAutoDialog(ShowResourceDetails, "关闭", dialog =>
            {
                if (dialog.WindowStyle != WindowStyle.None || !Descendants<TextBox>(dialog).Any()) throw new InvalidDataException("Resource details dialog unavailable");
                Require(Descendants<Button>(dialog).Single(b => Equals(b.Content, "重新同步")) is { IsEnabled: false, ActualWidth: > 0 },
                    "resource_dialog_sync_requires_live_save");
                CaptureVisual(dialog, Path.Combine(captureDirectory!, "resource-details-light.png"));
            });
            Require(AccountState.Resources is null, "resource_details_without_game_session_does_not_fabricate_balances");
            Go("farming"); UpdateLayout();
            Require(!Descendants<Button>(PageHost).Single(b => Equals(b.Content,"开始刷取")).IsEnabled,
                "material_trial_button_stays_disabled_without_real_selected_save");
            WithAutoDialog(() => Descendants<Button>(PageHost).Single(b=>Equals(b.Content,"城西购买次数"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)), "取消", dialog =>
            {
                Require(!Descendants<Button>(dialog).Single(b=>Equals(b.Content,"支付 400 点券购买 1 次")).IsEnabled,
                    "west_reward_offline_never_charges");
            });
            WithAutoDialog(() => WestDialog(new WestReward(400,0,1,860,80,true,5,false,true,Guid.NewGuid().ToString("N")),
                "离线样例 · 存档槽位 2",null).ShowDialog(),"取消",dialog=>
            {
                Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("剩余 460 点券")) &&
                    Descendants<Button>(dialog).Single(b=>Equals(b.Content,"取消")).IsDefault &&
                    !Descendants<Button>(dialog).Single(b=>Equals(b.Content,"支付 400 点券购买 1 次")).IsEnabled,
                    "west_reward_confirmation_preview_no_default_purchase");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"west-reward-preview.png"));
            });
            var taskPreview=new QuestOverview([
                new(20001,"战二头虫","daily",true,true,"打败二头虫获得冰晶。","战胜二头虫",false,40001),
                new(20019,"战天蝉若虫","daily",true,false,"完成指定挑战。","战天蝉若虫",false,40019,3,2),
                new(20021,"战四翅巨蝉","daily",true,false,"完成指定挑战。","战四翅巨蝉",false,40021,3,null),
                new(20002,"战四头虫","daily",false,false,"前往悲鸣冰川。","战胜四头虫",false,40002),
                new(100039,"究天古剑","side",true,false,"合成法宝。","合成法宝究天古剑",true,70039)
            ],new(1,4));
            WithAutoDialog(()=>ShowQuestBoard("daily",taskPreview,null,new(){[20019]=new(DateTimeOffset.UtcNow,[new(987654321,"示例物品",2)])}),"关闭",dialog=>
            {
                string Lines()=>string.Join(" ",Descendants<TextBlock>(dialog).Select(t=>t.Text));
                Require(Lines().Contains("预计剩余 3/4") && Lines().Contains("奖励编号 40001"),"quest_remaining_and_reward_reference");
                Require(Lines().Contains("今日已接取 1 次"), "daily_quota_counts_acceptances");
                var searchReceipt=Descendants<TextBox>(dialog).Single();
                searchReceipt.Text="沙底层";dialog.UpdateLayout();
                Require(Lines().Contains("任务地点  沙底层 #2094") && Lines().Contains("战天蝉若虫") &&
                    !Lines().Contains("战二头虫"),"quest_search_location_in_current_board");
                searchReceipt.Text="沙晶";dialog.UpdateLayout();
                Require(Lines().Contains("沙晶 × 6") && Lines().Contains("配置奖励") && Lines().Contains("上次交付物品") &&
                    !Lines().Contains("战二头虫"),"quest_search_config_rewards_separate_from_receipt");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"quest-reward-preview.png"));
                searchReceipt.Text="示例物品";dialog.UpdateLayout();
                Require(Lines().Contains("上次交付物品") && Lines().Contains("示例物品 × 2") && !Lines().Contains("战二头虫"),"quest_search_previous_handover");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"quest-receipt.png"));
                searchReceipt.Text="";dialog.UpdateLayout();
                var questMenus=Descendants<Border>(dialog).Where(b=>b.ContextMenu!=null).Select(b=>b.ContextMenu!).ToArray();
                var readyMenu=questMenus.Single(m=>m.Items[0] is MenuItem title && title.Header.ToString()!.Contains("#20001"));
                Require(readyMenu.Items.Cast<MenuItem>().Any(m=>Equals(m.Header,"交付") && !m.IsEnabled) &&
                    questMenus.Length==4 && questMenus.All(m=>m.Items.Cast<MenuItem>().All(op=>!op.IsEnabled)),
                    "quest_context_matches_card_and_offline_guard");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"quest-overview.png"));
                var filter=Descendants<ComboBox>(dialog).Single();
                filter.SelectedIndex=4;dialog.UpdateLayout();
                Require(Lines().Contains("进度 2/3 · 还需 1") && !Lines().Contains("战四翅巨蝉"),"quest_filter_partial_progress");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"quest-progress.png"));
                filter.SelectedIndex=5;dialog.UpdateLayout();
                Require(Lines().Contains("进度未读取") && !Descendants<Button>(dialog).Any(b=>Equals(b.Content,"启动功能")),
                    "quest_unconfirmed_progress_disables_battle");
                filter.SelectedIndex=1;
                dialog.UpdateLayout();
                Require(!Lines().Contains("战四头虫") && Lines().Contains("战二头虫"),"quest_filter_ready_to_hand_over");
                Descendants<TextBox>(dialog).Single().Text="40002";dialog.UpdateLayout();
                Require(Lines().Contains("没有符合条件"),"quest_search_combines_reward_and_state");
            });
            WithAutoDialog(()=>ShowQuestBoard("side",taskPreview,null),"关闭",dialog=>
                Require(!Descendants<Button>(dialog).Any(b=>Equals(b.Content,"启动功能")) &&
                    Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("需在游戏内完成")),"quest_manual_goal_not_a_battle"));
            var sampleSlot=new GameSaveDescriptor(new("fixture","fixture","fixture","101"),2,"悟空样例",72);
            var priorSession=AccountState;
            var slotRoles=new List<int>();
            WithAutoDialog(()=>NewSlotDialog("离线样例",2,slotRoles).ShowDialog(),"取消",dialog=>{
                var firstRole=Descendants<ComboBox>(dialog).Single(b=>AutomationProperties.GetName(b)=="1P 角色");
                var secondRole=Descendants<ComboBox>(dialog).Single(b=>AutomationProperties.GetName(b)=="2P 角色");
                var dualSlot=Descendants<CheckBox>(dialog).Single();
                var createSlot=Descendants<Button>(dialog).Single(b=>Equals(b.Content,"确认创建"));
                Require(!createSlot.IsEnabled && !secondRole.IsEnabled && firstRole.Items.Count==7,"slot_role_no_default");
                firstRole.SelectedIndex=5;
                Require(createSlot.IsEnabled && slotRoles.SequenceEqual([20001]),"slot_single_role");
                dualSlot.IsChecked=true;
                Require(!createSlot.IsEnabled && slotRoles.Count==0,"slot_second_required");
                secondRole.SelectedIndex=6;
                Require(createSlot.IsEnabled && slotRoles.SequenceEqual([20001,20002]),"slot_preserves_role_order");
                dialog.UpdateLayout();
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"slot-create.png"));
                dualSlot.IsChecked=false;
                Require(slotRoles.SequenceEqual([20001]),"slot_disable_second");
            });
            var eraseInput=new TextBox();
            WithAutoDialog(()=>DeleteSlotDialog("离线样例",sampleSlot,eraseInput).ShowDialog(),"取消",dialog=>{
                var deleteSlot=Descendants<Button>(dialog).Single(b=>Equals(b.Content,"删除整个存档"));
                Require(!deleteSlot.IsEnabled && Descendants<Button>(dialog).Single(b=>Equals(b.Content,"取消")).IsDefault,
                    "slot_delete_cancel_default");
                eraseInput.Text="删除";
                Require(!deleteSlot.IsEnabled,"slot_reject_partial_phrase");
                eraseInput.Text="确认删除 ";
                Require(!deleteSlot.IsEnabled && dialog.Choice==DialogChoice.Cancel,"delete_rejects_trailing_characters");
                eraseInput.Text="确认删除";
                Require(deleteSlot.IsEnabled && Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("悟空样例")) &&
                    Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("槽位 2")) &&
                    !Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains(sampleSlot.Key.SaveId)),"slot_delete_exact_phrase");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"slot-delete.png"));
            });
            var loginErrorSample=AccountState with {Phase=AccountSessionPhase.Error,Issue=new(AccountSessionErrorCode.LoginFailed)};
            foreach(var (sampleCode, badge) in new[]{
                (OfficialGameConnectionCode.ServerMaintenance,"官方维护中"),
                (OfficialGameConnectionCode.EntryClientVersionRejected,"版本不匹配"),
                (OfficialGameConnectionCode.NetworkUnavailable,"连接异常"),
                (OfficialGameConnectionCode.TimedOut,"连接超时")})
            {
                PageHost.Children.Clear();
                var sampleHint=OfficialGameAccountAdapter.ConnectionHint(sampleCode);
                RenderAccount(loginErrorSample,sampleHint,code:sampleCode);
                UpdateLayout();
                var contentLabels=Descendants<TextBlock>(PageHost).ToArray();
                bool isMaintenance=sampleCode==OfficialGameConnectionCode.ServerMaintenance;
                Require(contentLabels.Any(t=>t.Text==badge) &&
                    contentLabels.Any(t=>t.Text==sampleHint && Equals(t.Foreground,Resource<Brush>(isMaintenance?"WarningBrush":"ErrorBrush"))) &&
                    !contentLabels.Any(t=>t.Text.Contains("正在连接游戏")) && sampleHint.Contains("维护")==isMaintenance,
                    "account_connection_hint_"+sampleCode);
                if(isMaintenance) CaptureVisual(this,Path.Combine(captureDirectory!,"account-maintenance.png"));
            }
            var slotPanel=AccountState with {Phase=AccountSessionPhase.SignedIn,Account=new("fixture","fixture","离线账号"),
                SavesStatus=AccountSaveListStatus.Loaded,Saves=[sampleSlot]};
            PageHost.Children.Clear();
            RenderAccount(slotPanel,"存档状态样例",[new(3,false),new(1,true)]);
            UpdateLayout();
            var labelsForSlots=Descendants<TextBlock>(PageHost).Select(t=>t.Text).ToList();
            Require(labelsForSlots.Where(t=>t.StartsWith("槽位 ")).SequenceEqual(["槽位 1","槽位 2","槽位 3"]) &&
                labelsForSlots.Contains("此位置无存档数据") && labelsForSlots.Contains("此存档暂不可进入") &&
                Descendants<Button>(PageHost).Count(b=>Equals(b.Content,"进入此存档"))==1,
                "slot_summary_preserves_server_order_and_only_one_entry");
            RenderPage();UpdateLayout();
            WithAutoDialog(()=>ConfirmSaveEntry(sampleSlot).ShowDialog(),"取消",dialog=>{
                Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("槽位 2")) &&
                    Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("悟空样例") && t.Text.Contains("等级 72")) &&
                    !Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains(sampleSlot.Key.SaveId)) &&
                    Descendants<Button>(dialog).Single(b=>Equals(b.Content,"取消")).IsDefault,"save_confirmation_names_and_cancel");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"save-confirmation.png"));
            });
            Require(priorSession==AccountState,"save_confirmation_cancel_no_change");
            var directRow=new WantedRow(10031,"挑战化蛇","守卫须弥",true,"open");
            WithAutoDialog(()=>ConfirmWantedAction(this,directRow,new("normal",5,1,[directRow]),"101").ShowDialog(),"取消",dialog=>{
                Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("接取、完成并交付")) &&
                    Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("挑战化蛇") && t.Text.Contains("#10031")) &&
                    Descendants<Button>(dialog).Single(b=>Equals(b.Content,"取消")).IsDefault,"direct_wanted_review_and_cancel");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"wanted-direct.png"));
            });
            WithAutoDialog(()=>ShowWantedBoard([
                new("normal",6,2,[new(10031,"挑战化蛇","守卫须弥",true,"accepted"),new(10032,"捉拿大盗","捉拿大盗",true,"ready")])
                    { RemainTimeMs = 4_500_000, DoubleRewardIds = [10031] },
                new("shenyu",5,5,[new(11001,"深海逃脱","深海逃脱",true,"claimed")]) { DoubleRewardIds = [11001] }]),"取消",dialog=>
            {
                var checkboxes=Descendants<CheckBox>(dialog).ToArray();
                var a=checkboxes.Single(c=>Equals(c.Content,"普通悬赏"));
                var b=checkboxes.Single(c=>Equals(c.Content,"神域悬赏"));
                var combo=Descendants<ComboBox>(dialog).Single();
                var join=Descendants<Button>(dialog).Single(c=>Equals(c.Content,"加入执行方案"));
                string Content()=>string.Join(" ",Descendants<TextBlock>(dialog).Select(t=>t.Text));
                Require(Content().Contains("剩余 4/6") && Content().Contains("剩余 0/5") &&
                    !Descendants<Button>(dialog).Single(c=>Equals(c.Content,"查询当前悬赏")).IsEnabled,"wanted_board_counts_offline");
                Require(Content().Contains("普通悬赏  ·  今日剩余 4/6 次  ·  距下次自动刷新约 1 小时 15 分钟") &&
                    Content().Contains("神域悬赏  ·  本周剩余 0/5 次") && FormatCountdown(1) == "1 分钟",
                    "wanted_countdown_and_shenyu_weekly_limit");
                Require(Content().Contains("双倍奖励 · 接取计 2 次") && Content().Contains("双倍奖励 · 交付计 1 次") &&
                    Content().Contains("查询实时列表不消耗点券"),
                    "wanted_double_cost_and_free_query");
                Require(Content().Contains("1级宝石袋 × 1") && Content().Contains("莲珠宝箱 × 1"),"wanted_config_rewards_both_groups");
                var individual=Descendants<Button>(dialog).Where(b=>Equals(b.Content,"配置此条悬赏…")).ToArray();
                Require(individual.Length==2 && individual.All(b=>!b.IsEnabled),"single_wanted_offline_and_quota_gate");
                var actions=Descendants<Border>(dialog).Where(p=>p.ContextMenu!=null)
                    .SelectMany(p=>p.ContextMenu!.Items.OfType<MenuItem>()).ToArray();
                Require(new[]{"完成此任务","交付此任务","已经完成"}.All(c=>actions.Any(m=>Equals(m.Header,c) && !m.IsEnabled)),
                    "wanted_right_click_status_and_offline_guard");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"wanted-board.png"));
                var wantedSearch=Descendants<TextBox>(dialog).Single(t=>AutomationProperties.GetName(t)=="搜索悬赏和奖励");
                wantedSearch.Text="碧落海南岸";dialog.UpdateLayout();
                Require(Content().Contains("任务地点  碧落海南岸 #100001") && !Content().Contains("挑战化蛇"),
                    "wanted_search_by_map_name");
                wantedSearch.Text="莲珠宝箱";dialog.UpdateLayout();
                Require(Content().Contains("11001") && !Content().Contains("10031") && Content().Contains("将加入 2 项任务") &&
                    a.IsChecked==true && b.IsChecked==true && combo.SelectedIndex==0,"wanted_reward_search_display_only");
                wantedSearch.Text="";
                combo.SelectedIndex=1;dialog.UpdateLayout();
                Require(!Content().Contains("10032") && Content().Contains("10031") && Content().Contains("11001"),"wanted_normal_filter_preserves_shenyu");
                var wantedMenu=Descendants<Border>(dialog).Single(panel=>panel.ContextMenu?.Items[0] is MenuItem title &&
                    title.Header.ToString()!.Contains("#10031")).ContextMenu!;
                ((MenuItem)wantedMenu.Items[2]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));dialog.UpdateLayout();
                Require(a.IsChecked==true && b.IsChecked==false && combo.SelectedIndex==1 &&
                    !Content().Contains("11001") && Content().Contains("10031") && dialog.IsVisible,"wanted_context_filters_no_execution");
                a.IsChecked=b.IsChecked=false;
                Require(!join.IsEnabled && !combo.IsEnabled,"wanted_none_blocks_append");
            });
            var exhausted = new WantedGroup("normal", 6, 6,
                [new(10031,"挑战化蛇","守卫须弥",true,"accepted"), new(10032,"捉拿大盗","捉拿大盗",true,"ready")]);
            WithAutoDialog(() => ShowWantedBoard([exhausted]), "取消", dialog =>
                Require(Descendants<Button>(dialog).Count(b => Equals(b.Content, "配置此条悬赏…")) == 2 &&
                    exhausted.Rows.All(r => exhausted.DirectTask(r) != null), "wanted_existing_tasks_survive_zero_quota"));
            var fixedWanted=new WantedRow(10031,"挑战化蛇","守卫须弥",true,"open").SelectedTask("normal")!;
            WithAutoDialog(()=>EditDailyOperation(fixedWanted,false),"取消",dialog=>
            {
                var action=Descendants<ComboBox>(dialog).Single(c=>c.Items.Contains("仅接取"));
                Require(dialog.Title.Contains("挑战化蛇") && dialog.Title.Contains("10031") && action.SelectedIndex==1,
                    "single_wanted_name_and_action");
                action.SelectedIndex=2;
                Require(fixedWanted.Daily.TaskAction=="accept","single_wanted_cancel_preserves_action");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"wanted-single.png"));
            });
            WithAutoDialog(()=>ShowQuickDungeon(-1,new("normal",5,4,[
                new(10018,"守卫太宗","守卫太宗",true,"open"),new(10021,"守卫太宗","守卫太宗",true,"accepted"),
                new(10039,"守卫太宗","守卫太宗",true,"open"),
                new(10017,"护送公主","护送公主",true,"open"),new(10026,"守卫太宗","守卫太宗",true,"claimed")])),
                "取消",dialog=>{
                    var route=Descendants<ComboBox>(dialog).Single(c=>c.Items.Contains(PalaceSouls.Title));
                    Require(route.SelectedIndex==0,"soul_palace_first_default");
                    var choices=Descendants<CheckBox>(dialog).Where(c=>c.Content?.ToString()?.StartsWith("#")==true).ToArray();
                    Require(choices.Length==3 && choices.All(c=>c.IsChecked==false),"soul_palace_available_tasks_only");
                    choices[0].IsChecked=true;
                    Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("已选 1 条")) &&
                        !Descendants<Button>(dialog).Single(b=>Equals(b.Content,"确认完成并交付")).IsEnabled,"soul_palace_guard");
                    CaptureVisual(dialog,Path.Combine(captureDirectory!,"palace-souls.png"));
                    choices[1].IsChecked=true;
                    Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("已选 2 条")),"soul_palace_accepted_costs_no_new_attempt");
                    choices[2].IsChecked=true;
                    Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("超出可用次数")),"soul_palace_quota");
                });
            foreach (var quickLabel in new[] { "刷灵魂", "一键通关", "位置 1 · 设置副本", "位置 2 · 设置副本", "位置 3 · 设置副本" })
            {
                WithAutoDialog(() => Descendants<Button>(PageHost).Single(b => Equals(b.Content, quickLabel))
                    .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)), "取消", dialog =>
                {
                    if(quickLabel=="刷灵魂")
                    {
                        Descendants<ComboBox>(dialog).Single(c=>c.Items.Contains(PalaceSouls.Title)).SelectedIndex=1;
                        dialog.UpdateLayout();
                    }
                    var selectors = Descendants<ComboBox>(dialog).Where(b => b.ItemsSource is QuickStage[]).ToArray();
                    bool disabled = !Descendants<Button>(dialog).Single(b => Equals(b.Content, "确认并运行")).IsEnabled;
                    if (quickLabel == "一键通关")
                    {
                        var order=Descendants<TextBox>(dialog).Single(t=>AutomationProperties.GetName(t)=="主线执行顺序");
                        var clearDelay = Descendants<TextBox>(dialog).Single(t => AutomationProperties.GetName(t) == "快捷结算间隔");
                        var resetButton = Descendants<Button>(dialog).Single(b => b.Content is string s && s.StartsWith("恢复推荐值"));
                        selectors[0].SelectedIndex = 0;
                        selectors[1].SelectedIndex = 9;
                        dialog.UpdateLayout();
                        string earlyExpected = QuickStage.RecommendedClearRangeDelayMs(catalog, 1, 10).ToString();
                        Require(Descendants<TextBlock>(dialog).Any(t => t.Text.Contains("注意须知")) &&
                            clearDelay.Text == earlyExpected && resetButton.Visibility == Visibility.Collapsed,
                            "quick_clear_shows_notice_and_exact_early_recommended_delay");
                        selectors[0].SelectedIndex = 39;
                        selectors[1].SelectedIndex = 43;
                        dialog.UpdateLayout();
                        string westExpected = QuickStage.RecommendedClearRangeDelayMs(catalog, 40, 44).ToString();
                        Require(clearDelay.Text == westExpected && westExpected == "20000",
                            "quick_clear_auto_matches_west_20000ms");
                        clearDelay.Text = "7777";
                        dialog.UpdateLayout();
                        selectors[0].SelectedIndex = 62;
                        selectors[1].SelectedIndex = 65;
                        dialog.UpdateLayout();
                        string lateExpected = QuickStage.RecommendedClearRangeDelayMs(catalog, 63, 66).ToString();
                        Require(clearDelay.Text == "7777" && resetButton.Visibility == Visibility.Visible &&
                            Descendants<TextBlock>(dialog).Any(t => t.Text.Contains("已手动调整")),
                            "quick_clear_preserves_manual_override_and_shows_reset");
                        resetButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                        dialog.UpdateLayout();
                        Require(clearDelay.Text == lateExpected && lateExpected == "6000" &&
                            resetButton.Visibility == Visibility.Collapsed,
                            "quick_clear_reset_restores_exact_recommended_delay");
                        Require(order.IsReadOnly && order.Text.Split(Environment.NewLine).Length==4 &&
                            order.Text.Contains("伏龙宝树") && order.Text.Contains("金蟾宝宫 → Boss 房") &&
                            order.Text.Contains("魔音幽谷 → Boss 房") && !order.Text.Contains("#1053") && order.Text.Contains("香音神") &&
                            order.Text.Contains("幻响防具制作书"),"quick_clear_preview_lists_config_links");
                        CaptureVisual(dialog,Path.Combine(captureDirectory!,"quick-clear-range.png"));
                        selectors[0].SelectedIndex = 5;
                        selectors[1].SelectedIndex = 2;
                        Require(order.Text.Length==0,"quick_invalid_range_clears_preview");
                        Require(disabled && selectors[0].Items.Count == 66 &&
                            !Descendants<Button>(dialog).Single(b => Equals(b.Content, "加入当前方案")).IsEnabled,
                            "quick_mainline_invalid_range_disables_append");
                    }
                    else
                    {
                        var fields=Descendants<TextBox>(dialog).ToList();
                        var edit=fields.Single(t=>AutomationProperties.GetName(t)=="快捷次数");
                        var timing=fields.Single(t=>AutomationProperties.GetName(t)=="快捷结算间隔");
                        var gap=fields.Single(t=>AutomationProperties.GetName(t)=="快捷轮间等待");
                        var save = Descendants<Button>(dialog).Single(b => Equals(b.Content, "仅保存"));
                        timing.Text="0";
                        bool invalid=!save.IsEnabled;
                        timing.Text="1555"; gap.Text="60001";
                        Require(invalid && !save.IsEnabled,"quick_invalid_intervals_"+quickLabel);
                        gap.Text="0";
                        if (quickLabel.StartsWith("位置"))
                        {
                            var stagePicker=selectors.Single();
                            var lookup=fields.Single(t=>AutomationProperties.GetName(t)=="查找关卡和奖励");
                            var previewLabel=Descendants<TextBlock>(dialog).Single(t=>AutomationProperties.GetName(t)=="关卡奖励预览");
                            var expanded=Descendants<CheckBox>(dialog).Single(c=>Equals(c.Content,"含扩展副本"));
                            Require(stagePicker.Items.Count==66 && expanded.IsChecked==false,"quick_mainline_default_"+quickLabel);
                            lookup.Text="寅将军";
                            Require(stagePicker.Items.Count==1 && previewLabel.Text.Contains("究天防具"),"quick_boss_filter_"+quickLabel);
                            lookup.Text="贪妄饰品制作书";
                            Require(stagePicker.SelectedItem is QuickStage {Map.MapId:65} && previewLabel.Text.Contains("贪欲魔主"),
                                "quick_prize_filter_"+quickLabel);
                            if(quickLabel.StartsWith("位置 1"))
                            {
                                dialog.UpdateLayout();
                                CaptureVisual(dialog,Path.Combine(captureDirectory!,"quick-mainline-rewards.png"));
                            }
                            lookup.Text="幻响防具制作书";
                            Require(stagePicker.SelectedItem is QuickStage {Map.MapId:66} && previewLabel.Text.Contains("香音神") &&
                                previewLabel.Text.Contains("魔音幽谷 → Boss 房") && !previewLabel.Text.Contains("#1053"), "quick_moyin_filter_"+quickLabel);
                            lookup.Text="不存在的副本奖励";
                            Require(!save.IsEnabled && stagePicker.SelectedItem==null && !previewLabel.Text.Contains("贪欲魔主") && !previewLabel.Text.Contains("香音神"),
                                "quick_empty_search_no_stale_plan_"+quickLabel);
                            lookup.Clear();
                            expanded.IsChecked=true;
                            var stages=(QuickStage[])selectors.Single().ItemsSource;
                            Require(stages.Where(s=>s.Map.ExecutionCategory=="activity").Select(s=>s.Map.ControlId)
                                .SequenceEqual(new uint[] {371299709,372263364}), "quick_hides_archived_activities_"+quickLabel);
                            lookup.Text="伽岚第二心法武器制作书";
                            Require(stagePicker.Items.Cast<QuickStage>().Any(s=>s.Map.ControlId==372446803) &&
                                !stagePicker.Items.Cast<QuickStage>().Any(s=>s.Map.ControlId==372446793),"quick_book_search_"+quickLabel);
                            stagePicker.SelectedItem=stages.Single(s=>s.Map.ControlId==372446803);
                            Require(previewLabel.Text.Contains("幽冥鬼子") && previewLabel.Text.Contains("伽岚第二心法武器制作书"),
                                "quick_book_preview_"+quickLabel);
                            lookup.Text="摩多材料";
                            stagePicker.SelectedItem=stages.Single(s=>s.Map.ControlId==372446793);
                            Require(previewLabel.Text.Contains("青藤刺") && !previewLabel.Text.Contains("幽冥鬼子"),
                                "quick_material_preview_"+quickLabel);
                            lookup.Clear();
                            selectors.Single().SelectedItem=stages.Single(stage=>stage.Map.ControlId==371299709);
                            Require(fields.Any(t=>t.IsReadOnly && t.Text.Contains("暂无运行记录")) && save.IsEnabled,
                                "quick_independent_drops_and_variant_"+quickLabel);
                            if (quickLabel.StartsWith("位置 1"))
                            {
                                dialog.UpdateLayout();
                                CaptureVisual(dialog,Path.Combine(captureDirectory!,"quick-slot.png"));
                            }
                        }
                        edit.Text = "10001";
                        bool rejected = !save.IsEnabled;
                        edit.Text = "2";
                        Require(disabled && rejected && save.IsEnabled && selectors.Single().Items.Count >= 66,
                            "quick_repetition_and_offline_guard_" + quickLabel);
                    }
                });
            }
            var reviewTest = AppDialog.Review(this, "确认消耗与存档变更", "待核费用", "确认执行");
            WithAutoDialog(() => reviewTest.ShowDialog(), "取消", d =>
                Require(Descendants<Button>(d).Single(b => b.IsDefault).IsCancel, "cost_review_defaults_to_cancel"));
            Require(reviewTest.Choice == DialogChoice.Cancel, "review_cancel_does_not_confirm");
            var priorSlots = state.ActiveProfile.QuickSlots;
            try
            {
                state.ActiveProfile.QuickSlots = new() { [1] = new(371119356, 2, false, "normal") };
                WithAutoDialog(() => ShowQuickDungeon(1), "取消", dialog =>
                {
                    var slot = Descendants<ComboBox>(dialog).Single(c => c.ItemsSource is QuickStage[]);
                    Require(slot.SelectedItem is QuickStage { Map.ControlId:371119356, VariantId:"normal" } &&
                        slot.Items.Cast<QuickStage>().Count(s => s.Map.ExecutionCategory == "activity") == CurrentEvents.Count(e => e.ControlId.HasValue) + 1 &&
                        Descendants<Button>(dialog).Single(b => Equals(b.Content, "仅保存")).IsEnabled,
                        "quick_saved_archived_variant_remains_selectable");
                    Require(!Descendants<Button>(dialog).Single(b => Equals(b.Content, "确认并运行")).IsEnabled &&
                        Descendants<TextBlock>(dialog).Any(t => t.Text.Contains("档期待核")),
                        "archived_quick_slot_explains_no_execution");
                });
            }
            finally { state.ActiveProfile.QuickSlots = priorSlots; }
            try
            {
                Require(materialStopButton!.Visibility == Visibility.Collapsed, "monitor_stop_hidden_when_idle");
                materialTrialActive = true; materialStopRequested = false;
                RefreshMaterialIndicators();
                UpdateLayout();
                Require(materialStopButton.IsVisible && materialStopButton.IsEnabled, "monitor_stop_available_when_running");
                materialStopButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Require(materialStopRequested && !materialStopButton.IsEnabled,"material_stop_is_boundary_request_and_disables_repeat_click");
                var closing = new System.ComponentModel.CancelEventArgs(); OnClosing(this,closing);
                Require(closing.Cancel,"window_close_waits_for_active_material_round");
            }
            finally { materialTrialActive = false; materialStopRequested = false; RefreshMaterialIndicators(); }
            try
            {
                var at = DateTimeOffset.UtcNow;
                var sample = new MaterialRunRecord(Guid.NewGuid(),at,at,"completed","ended",true,true,null,0,
                    [new(102000015,"桃木枝",3),new(103000015,"丹霞土",2),new(104000015,"赤焰葛",1)]);
                MaterialJournal.Write(sample);
                MaterialJournal.Write(sample with { RunId = Guid.NewGuid(), Drops = null });
                MaterialJournal.Write(sample with { RunId = Guid.NewGuid(), Status = "uncertain", Confirmed = false, Drops = null });
                Go("history"); UpdateLayout();
                var history = string.Join("\n",Descendants<TextBlock>(PageHost).Select(t => t.Text));
                Require(history.Contains("桃木枝 × 3") && history.Contains("丹霞土 × 2") && history.Contains("赤焰葛 × 1"),"history_displays_material_names_and_round_quantities");
                Require(history.Contains("此记录未保存掉落明细。") && !history.Contains("本次无物品掉落。"),"legacy_history_is_unknown_not_empty");
                var legacyNamedDrop = new MaterialDrop(439000007, "未识别物品（439000007）", 2);
                var oldNameRecord = sample with { RunId = Guid.NewGuid(), Drops = [legacyNamedDrop, new(uint.MaxValue, "未识别物品", 1)] };
                MaterialJournal.Write(oldNameRecord);
                Go("history"); UpdateLayout();
                history = string.Join("\n", Descendants<TextBlock>(PageHost).Select(t => t.Text));
                Require(history.Contains("二阶罗悲净瓶 × 2") && history.Contains("未识别物品 × 1") &&
                    MaterialJournal.Read().Single(r => r.RunId == oldNameRecord.RunId).Drops![0] == legacyNamedDrop,
                    "history_recovers_official_names_without_rewriting_saved_drops");
                MaterialJournal.Write(sample with { RunId = Guid.NewGuid(), PartialDropDetails = true });
                MaterialJournal.Write(sample with { RunId = Guid.NewGuid(), Drops = [] });
                Go("history"); UpdateLayout();
                var partialCard = Descendants<TextBlock>(PageHost).Single(t => t.Text == "掉落明细待核，合计仅含已确认物品。");
                Require(partialCard.Parent is StackPanel contents && Descendants<TextBlock>(contents).Any(t => t.Text == "桃木枝 × 3"),"partial_history_keeps_known_quantities_and_warns");
                Require(Descendants<TextBlock>(PageHost).Any(t => t.Text == "本次无物品掉落。"),"complete_empty_history_has_no_drops");
                CaptureVisual(this,Path.Combine(captureDirectory!,"material-history-light.png"));
                var batch=new DungeonExecutionRecord(Guid.NewGuid(),"材料方案",at,at,"completed","方案已完成",1,2,
                    [new(Guid.NewGuid(),"幽都鬼城",3,3,3,"completed"),new(Guid.NewGuid(),"桃止山",2,2,2,"completed",PointBudget:200,PointsSpent:100)],
                    [new(102000015,"桃木枝",15),new(103000015,"丹霞土",7)],1);
                ExecutionJournal.Write(batch);
                MaterialJournal.Write(sample with { RunId=Guid.NewGuid(),BatchId=batch.BatchId,MapName="桃止山",Round=2,ExpectedPointCost=100,PointsSpent=100,PointStatus="confirmed",PartialDropDetails=true });
                Go("history");UpdateLayout();
                history=string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text));
                Require(history.Contains("累计收益") && history.Contains("桃木枝 × 15") && history.Contains("确认成功 5 轮"),"batch_history_shows_total_rounds_and_aggregated_drops");
                var summary = Descendants<TextBlock>(PageHost).Single(t => t.Text.Contains("确认成功 5 轮"));
                var elapsed = Descendants<TextBlock>(summary.Parent).Single(t => t.Text == QuickCompletion.Duration(batch));
                Require(summary.Parent is WrapPanel && summary.TranslatePoint(new(), PageHost).Y == elapsed.TranslatePoint(new(), PageHost).Y &&
                    elapsed.TranslatePoint(new(), PageHost).X > summary.TranslatePoint(new(), PageHost).X + summary.ActualWidth,
                    "history_duration_beside_summary");
                CaptureVisual(this,Path.Combine(captureDirectory!,"execution-history-light.png"));
                Descendants<Expander>(PageHost).Single(e=>e.Header?.ToString()?.StartsWith("查看逐轮明细")==true).IsExpanded=true;UpdateLayout();
                history=string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text));
                Require(history.Contains("点券支出：100") && history.Contains("实扣 100 点券"),"history_shows_actual_entry_fee_and_task_budget");
                Require(history.Contains("有 1 次奖励缺少明细") && history.Contains("桃木枝 × 3、丹霞土 × 2、赤焰葛 × 1\n掉落明细待核，合计仅含已确认物品。"),"partial_batch_history_shows_totals_and_round_warning");
                CaptureVisual(this,Path.Combine(captureDirectory!,"point-history-light.png"));
                ExecutionJournal.Write(batch with { UnknownDropRounds = 0 });
                Go("history"); UpdateLayout();
                history = string.Join("\n", Descendants<TextBlock>(PageHost).Select(t => t.Text));
                Require(history.Contains("有 1 次奖励缺少明细") && history.Contains("桃木枝 × 15"),
                    "legacy_batch_history_reports_unread_retained_rounds_without_changing_totals");
                var pendingBatch=new DungeonExecutionRecord(Guid.NewGuid(),"点券待核对示例",at,at,"uncertain","执行已停止，需要核对",0,1,
                    [new(Guid.NewGuid(),"造梦花园",1,1,1,"uncertain",PointBudget:100,UnknownPointCharges:1)],[],0);
                ExecutionJournal.Write(pendingBatch);
                MaterialJournal.Write(sample with { RunId=Guid.NewGuid(),BatchId=pendingBatch.BatchId,ExpectedPointCost=100,PointsSpent=null,PointStatus="unknown" });
                Go("history");UpdateLayout();
                Descendants<Expander>(PageHost).First(e=>e.Header?.ToString()?.StartsWith("查看逐轮明细")==true).IsExpanded=true;UpdateLayout();
                history=string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text));
                Require(history.Contains("另有 1 次扣费未确认") && history.Contains("扣费未确认（预计 100 点券）") && !history.Contains("实扣 0 点券"),"unknown_point_charge_is_never_rendered_as_zero_actual_expense");
                CaptureVisual(this,Path.Combine(captureDirectory!,"point-uncertain-history-light.png"));
                CheckHistoryFilter(batch,Require);
                executionRun=batch with { EndedAt=null,Status="running",Stage="正在结算 · 桃止山" };
                materialStage=executionRun.Stage;materialTrialActive=true;RefreshMaterialIndicators();
                Require(monitorStage!.Text=="桃止山 · 2 / 2" && !monitorIdentity!.Text.Contains("桃止山"),"monitor_displays_task_name_once_with_compact_progress");
                Require(FooterStatus.Text=="正在执行 · 第 2 / 2 项" && !FooterStatus.Text.Contains("桃止山"),"footer_does_not_repeat_task_plan_and_step_names");
                Require(!StartPlanButton.IsEnabled,"second_plan_start_is_disabled_during_execution");
                Require(!monitorIdentity!.Text.Contains("本项点券") && !monitorIdentity.Text.Contains("方案点券支出") && !monitorIdentity.Text.Contains("累计尝试"),"monitor_hides_detailed_counters_and_fees");
                UpdateLayout();
                var eventViewport=MonitorHost.Children.OfType<ScrollViewer>().Single();
                Require(eventViewport.ActualHeight>MonitorHost.ActualHeight*0.45,"monitor_gives_events_substantial_space_during_execution");
                CaptureVisual(this,Path.Combine(captureDirectory!,"monitor-running-light.png"));
            }
            finally
            {
                executionRun=null;materialTrialActive=false;materialStopRequested=false;
                File.Delete(Path.Combine(store.DirectoryPath,"material-runs.json"));
                File.Delete(Path.Combine(store.DirectoryPath,"execution-runs.json"));
                RefreshMaterialIndicators();
            }
            var previousReadback = resourceReadback;
            try
            {
                resourceReadback = new(new("synthetic", "123", "test", "3"), DateTimeOffset.UtcNow,
                    new Dictionary<string, ResourceObservation>(), [
                    new(10, "合成计数记录", "副本", 2, 1, 3, "daily", "quota:10", true),
                    new(11, "合成配置参考", "副本", 3, 0, 3, "daily", "quota:11", false),
                    new(12, "合成内部阶段", "副本", 999, 0, 999, "daily", "quota:12", true)]);
                WithAutoDialog(ShowResourceDetails, "关闭", dialog =>
                {
                    var text = string.Join("\n", Descendants<TextBlock>(dialog).Select(t => t.Text));
                    Require(text.Contains("预计剩余 2 / 3") && !text.Contains("合成配置参考") && !text.Contains("999 / 999"), "quota_default_shows_recorded_estimates_not_internal_or_reference_rows");
                    Descendants<CheckBox>(dialog).Single().IsChecked = true;
                    text = string.Join("\n", Descendants<TextBlock>(dialog).Select(t => t.Text));
                    Require(text.Contains("合成配置参考") && text.Contains("每日上限 3 次 · 剩余次数未读取"), "quota_reference_requires_opt_in_and_explicit_unknown_label");
                    CaptureVisual(dialog, Path.Combine(captureDirectory!, "resource-quota-reference-light.png"));
                });
            }
            finally { resourceReadback = previousReadback; }
            routineGroup="普通任务";Go("routine");UpdateLayout();
            var claimCards=string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text));
            Require(claimCards.Contains("懒人一键日常") && claimCards.Contains("导入当期 10 项日常") &&
                claimCards.Contains("守卫须弥山") && !claimCards.Contains("领取航海礼包") &&
                DailyExecutionCatalog.CreateDailyTemplate(catalog).Tasks.Count == 10 &&
                DailyExecutionCatalog.CreateCurrentTemplate(catalog).Tasks.Count == 35,"current_daily_template_exposes_legacy_weekend_extension");
            try
            {
                testMoment=new RoutineMoment(RoutineNow.At.AddDays(12));
                RenderPage(); UpdateLayout();
                Require(Descendants<TextBlock>(PageHost).Any(t=>t.Text.Contains("导入当期 9 项日常")) &&
                    VisibleRoutineCatalog.Template(catalog,false,RoutineNow).Tasks.Count==9,"template_card_count_after_maze_expiry");
            }
            finally { testMoment=null; RenderPage(); UpdateLayout(); }
            Require(claimCards.Contains("项操作") && claimCards.Contains("仅领取已完成任务的活跃度及达标宝箱"),"daily_library_shows_claims_without_performing_tasks");
            Require(Descendants<TextBlock>(routineItems!).Count(x=>x.Text=="冒险骰子")==1 &&
                !Descendants<TextBlock>(routineItems!).Any(x=>x.Text is "投掷4399骰子" or "投掷9981骰子" or "投掷2026骰子"),
                "one_public_dice_entry");
            foreach(string query in new[]{"投掷4399骰子","9981","2026冒险"})
            {
                routineQuery=query;RefreshRoutineItems();UpdateLayout();
                Require(Descendants<TextBlock>(routineItems!).Count(x=>x.Text=="冒险骰子")==1,"dice_legacy_query_"+query);
            }
            routineQuery="";RefreshRoutineItems();UpdateLayout();
            foreach (var diceId in new[] { "BTN-371303363", "BTN-371303364", "BTN-372052385" })
            {
                var diceAction = FeatureOrganization.CreateAction(catalog.Button(diceId));
                WithAutoDialog(() => EditDailyOperation(diceAction, true), "取消", dialog =>
                {
                    var alchemyPicker = Descendants<ComboBox>(dialog).Single(c => AutomationProperties.GetName(c) == "骰子丹药材料设置");
                    Require(alchemyPicker.Items.Count == 3 && alchemyPicker.SelectedIndex == 0 &&
                        Descendants<TextBlock>(dialog).Any(t => t.Text.Contains("螺旋地狱")),
                        "dice_operation_exposes_alchemy_material_selector_" + diceId);
                });
            }
            WithAutoDialog(()=>EditDailyOperation(catalog.Task("RCP-005").Create(),true),"取消",dialog=>
            {
                ComboBox ShopMode(string label)=>Descendants<ComboBox>(dialog).Single(x=>AutomationProperties.GetName(x)==label);
                var mode=ShopMode("神秘商店次数方式");
                var pref=ShopMode("神秘商店选购偏好");
                var cap=Descendants<TextBox>(dialog).Single(x=>AutomationProperties.GetName(x)=="神秘商店单笔灵魂上限");
                var count=Descendants<TextBox>(dialog).Single(x=>AutomationProperties.GetName(x)=="神秘商店固定次数");
                Require(mode.SelectedIndex==0 && pref.SelectedIndex==0 && cap.Text=="0" && !count.IsVisible &&
                    !Descendants<CheckBox>(dialog).Any(x=>Equals(x.Content,"允许使用点券")),"secret_shop_defaults_target_and_no_points");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"secret-shop-activity.png"));
                mode.SelectedIndex=1;pref.SelectedIndex=1;count.Text="4";cap.Text="75000";dialog.UpdateLayout();
                Require(count.IsVisible && count.Text=="4" && pref.SelectedIndex==1 && cap.Text=="75000","secret_shop_fixed_count_and_high_stall");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"secret-shop-fixed.png"));
                mode.SelectedIndex=0;dialog.UpdateLayout();
                Require(!count.IsVisible && count.Text=="3" && cap.Text=="75000","secret_shop_restore_goal_keeps_cap");
            });
            WithAutoDialog(() => EditDailyOperation(DailyExecutionCatalog.CreateFreeGuardian(catalog), true), "取消", dialog =>
            {
                Require(!Descendants<CheckBox>(dialog).Any(c => Equals(c.Content, "不通关")) &&
                    Descendants<TextBlock>(dialog).Any(t => t.Text.Contains("自动跳过")),
                    "free_guardian_hides_nonclear_and_explains_skip");
            });
            routineGroup = "方案任务库"; Go("routine"); UpdateLayout();
            Require(!Descendants<TextBlock>(PageHost).Any(t => t.Text == "航海寻宝") &&
                Descendants<TextBlock>(PageHost).Any(t => t.Text == "守卫须弥山"),
                "routine_library_hides_expired_sailing");
            routineGroup = "普通任务"; Go("routine"); UpdateLayout();
            var priorPlan=Plan;
            WithAutoDialog(()=>Descendants<Button>(PageHost).Single(b=>Equals(b.Content,"一键日常"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)),"保存配置",dialog=>
            {
                var toggles=Descendants<CheckBox>(dialog).Where(b=>AutomationProperties.GetName(b).StartsWith("RCP-") ||
                    AutomationProperties.GetName(b).StartsWith("BTN-")).ToArray();
                var fields=Descendants<ComboBox>(dialog).Where(c=>AutomationProperties.GetName(c).StartsWith("RCP-")).ToArray();
                var counts=Descendants<TextBox>(dialog).Where(c=>AutomationProperties.GetName(c).StartsWith("RCP-")).ToArray();
                Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.StartsWith("离线模板")) &&
                    state.ActiveProfile.SaveDailyPlans.Count==0,"quick_daily_offline_template_identified");
                Require(toggles.Length==34 && !toggles.Any(b => AutomationProperties.GetName(b) == "RCP-010") &&
                    toggles.Length+fields.Length+counts.Length==75 &&
                    !Descendants<Button>(dialog).Single(b=>Equals(b.Content,"开始执行")).IsEnabled,"quick_daily_fields_and_offline_gate");
                var filter=Descendants<TextBox>(dialog).Single(t=>AutomationProperties.GetName(t)=="一键日常搜索");
                foreach(var query in new[]{"4399","投掷9981骰子","2026冒险"})
                {
                    filter.Text=query;dialog.UpdateLayout();
                    Require(toggles.Any(x=>x.IsVisible && AutomationProperties.GetName(x)=="RCP-008"),"quick_daily_adventure_query_"+query);
                }
                filter.Clear();
                var number=counts.Single(t=>AutomationProperties.GetName(t)=="RCP-020.count");
                number.Text="0";
                Require(!Descendants<Button>(dialog).Single(b=>Equals(b.Content,"保存配置")).IsEnabled,"quick_daily_invalid_count");
                number.Text="6";
                toggles.Single(b=>AutomationProperties.GetName(b)=="RCP-020").IsChecked=true;
                filter.Text="9981";dialog.UpdateLayout();
                Require(Descendants<TextBlock>(dialog).Any(t=>t.IsVisible && t.Text.Contains("被筛选隐藏")) &&
                    toggles.Single(b=>AutomationProperties.GetName(b)=="RCP-020").IsChecked==true,"quick_daily_filter_preserves_hidden_selection");
                filter.Clear();
                var mode=fields.Single(c=>AutomationProperties.GetName(c)=="RCP-020.mode");
                var target=fields.Single(c=>AutomationProperties.GetName(c)=="RCP-020.target");
                target.SelectedValue=0;
                mode.SelectedValue=0;
                mode.SelectedValue=2;
                Require(mode.SelectedValue is 0 && mode.Items[2] is ChoiceOption { IsSelectable:false } &&
                    mode.ToolTip?.ToString()?.Contains("三阶究天古剑")==true, "quick_daily_blocks_unavailable_tier");
                target.SelectedValue=11; mode.SelectedValue=2; target.SelectedValue=0;
                Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("没有对应路线")),"quick_daily_missing_route_notice");
                var secondTier=Descendants<Button>(dialog).Single(b=>Equals(b.Content,"二阶 · 9 ▾"));
                secondTier.ContextMenu!.Items.Cast<MenuItem>().Single(m=>Equals(m.Header,"坐鹿罗汉2阶")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Require(mode.SelectedValue is 1 && target.SelectedValue is 0 && number.Text=="6" &&
                    !Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("没有对应路线")),"quick_daily_choose_exact_tier_preserves_count");
                target.SelectedValue=11; mode.SelectedValue=2;
                target.SelectedValue=2;
                Require(mode.SelectedValue is 2 && mode.SelectedItem is ChoiceOption { IsSelectable:false } alias && alias.Text.Contains("实际执行二阶"),
                    "daily_rohan_mode_discloses_lower_tier");
                target.SelectedValue=11;
                Require(mode.SelectedValue is 2 && mode.SelectedItem is ChoiceOption real && real.Text=="三阶" &&
                    mode.ToolTip?.ToString()?.Contains("伏虎罗汉3阶")==true,"daily_rohan_fuhu_real_third_tier");
                var nightmare=fields.Single(c=>AutomationProperties.GetName(c)=="RCP-032.target");
                nightmare.SelectedValue=6;
                Require(nightmare.ToolTip?.ToString()?.Contains("噩梦夙夜径")==true,"daily_nightmare_suye_path");
                var glacier=fields.Single(c=>AutomationProperties.GetName(c)=="RCP-021.target");
                glacier.SelectedValue=3;
                var sand=fields.Single(c=>AutomationProperties.GetName(c)=="RCP-022.target");
                sand.SelectedValue=5;
                var sandCount=counts.Single(t=>AutomationProperties.GetName(t)=="RCP-022.count");
                Require(!sandCount.IsEnabled && Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("共 9 轮")) &&
                    Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("固定各 1 次")),"daily_multi_and_fixed_rounds_shown");
                sand.SelectedValue=0;
                Require(sandCount.IsEnabled,"daily_single_target_restores_input");
                foreach(string id in new[]{"RCP-013","BTN-370062323","RCP-014","RCP-021","RCP-025","RCP-017","RCP-032"})
                    toggles.Single(b=>AutomationProperties.GetName(b)==id).IsChecked=true;
                Descendants<CheckBox>(dialog).Single(b=>Equals(b.Content,"只看已选")).IsChecked=true;
                dialog.UpdateLayout();
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"quick-daily.png"));
            });
            Require(ReferenceEquals(Plan,priorPlan) && state.ActiveProfile.QuickDaily?.Tasks.Count(t=>t.Enabled)==8,
                "quick_daily_save_preserves_current_plan");
            WithAutoDialog(ShowQuickDaily,"取消",dialog=>
            {
                var dice=Descendants<CheckBox>(dialog).Single(t=>AutomationProperties.GetName(t)=="RCP-008");
                WithAutoDialog(()=>dice.IsChecked=true,"取消",null,dialog);
                Require(dice.IsChecked==false,"quick_dice_cancelling_settings_leaves_row_unchecked");
                WithAutoDialog(()=>dice.IsChecked=true,"应用设置",view=>
                    Descendants<ComboBox>(view).Single(c=>AutomationProperties.GetName(c)=="冒险执行方式").SelectedIndex=0,dialog);
                Require(dice.IsChecked==true && Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("仅领取已达成的免费骰子")),
                    "quick_dice_explicit_claim_only_enables_without_spending");
                var number=Descendants<TextBox>(dialog).Single(t=>AutomationProperties.GetName(t)=="RCP-020.count");
                Require(number.Text=="6","quick_daily_reopens_saved_config");
                number.Text="9";
            });
            Require(state.ActiveProfile.QuickDaily!.Tasks.Single(t=>t.DefinitionId=="RCP-020").Values["count"]==6,
                "quick_daily_cancel_does_not_edit_saved_settings");
            CaptureVisual(this,Path.Combine(captureDirectory!,"daily-claims-light.png"));
            routineGroup="方案任务库";Go("routine");UpdateLayout();
            Require(string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text)).Contains("24 项操作"),"daily_recipe_shows_all_liveness_steps");
            var claimRecipe=catalog.Task("RCP-006").Create();claimRecipe.Enabled=true;
            Require(DailyExecutionCatalog.PlanBlocker(new() { Tasks=[claimRecipe,Draft().Copy()] }) is null,"daily_recipe_and_dungeon_can_share_plan");
            var moment=DateTimeOffset.UtcNow;var dailyTask=new DungeonTaskProgress(Guid.NewGuid(),"活跃宝箱",22,3,1,"partial",Kind:"daily",DailySteps:[
                new(Guid.NewGuid(),"领取活跃度 30 奖励","confirmed",200,[new(102000015,"桃木枝",2)]),
                new(Guid.NewGuid(),"领取活跃度 60 奖励","rejected",500,null),
                new(Guid.NewGuid(),"领取活跃度 90 奖励","uncertain",null,null)]);
            var dailyRecord=new DungeonExecutionRecord(Guid.NewGuid(),"日常领取示例",moment,moment,"partial","方案部分完成",0,3,[dailyTask],[new(102000015,"桃木枝",2)],0);
            ExecutionJournal.Write(dailyRecord);Go("history");UpdateLayout();
            Descendants<Expander>(PageHost).Single(e=>Equals(e.Header,"活跃宝箱 · 查看执行步骤")).IsExpanded=true;UpdateLayout();
            var dailyHistory=string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text));
            Require(dailyHistory.Contains("1 / 22 步") && dailyHistory.Contains("游戏未接受操作（代码 500") && dailyHistory.Contains("结果未确认"),"daily_history_separates_confirmed_rejected_and_uncertain_steps");
            Require(dailyHistory.Contains("桃木枝 × 2") && dailyHistory.Contains("次操作"),"daily_history_displays_rewards_and_appropriate_units");
            CaptureVisual(this,Path.Combine(captureDirectory!,"daily-claim-history-light.png"));
            var oldRun=executionRun;var oldContext=materialLastContext;
            executionRun=dailyRecord with { Status="running",EndedAt=null,Round=3 };materialLastContext=AccountState.ResourceContext;RefreshMaterialIndicators();
            Require(monitorStage?.Text=="活跃宝箱 · 3 / 22" && !monitorIdentity!.Text.Contains("活跃宝箱"),"daily_monitor_displays_name_and_progress_once");
            executionRun=oldRun;materialLastContext=oldContext;
            page = "daily";
            var monitorText=string.Join("\n",Descendants<TextBlock>(MonitorHost).Select(t=>t.Text));
            Require(!monitorText.Contains("副本次数") && !monitorText.Contains("计划值") && Descendants<Button>(MonitorHost).Any(b=>Equals(b.Content,"查看资源详情")),"monitor_keeps_resource_details_button_without_redundant_quota_line_or_note");
            Require(Equals(InventoryNav.Content,"物资管理") && Equals(CompanionsNav.Content,"宠物坐骑") && Equals(CatalogNav.Content,"账号存档") && !Descendants<TextBlock>(this).Any(t=>t.Text=="让日常简单一点"),"navigation_uses_compact_names_and_settings_without_slogan");

            var donation=FeatureOrganization.CreateAction(catalog.Button("BTN-370062312"));
            var soulFields=new StackPanel();BuildDailyOptions(soulFields,donation,()=>{});
            Require(!Descendants<CheckBox>(soulFields).Any(c=>c.Content?.ToString()?.Contains("灵魂")==true) && !Descendants<TextBlock>(soulFields).Any(t=>t.Text=="灵魂消耗上限"),"daily_soul_spending_does_not_need_checkbox_or_budget");
            var themeFamily=catalog.Families[3];var previousThemeDraft=state.ActiveProfile.FarmingDraft;
            try
            {
                var themeRegion=themeFamily.Regions[2];
                state.ActiveProfile.FarmingDraft=new(){Kind="dungeon",DefinitionId="DUNGEON",Dungeon=new(){FamilyId=themeFamily.Id,RegionId=themeRegion.Id,StageId=themeRegion.Stages[0].Id}};
                page="farming";RenderPage();UpdateLayout();
                Require(Descendants<ComboBox>(PageHost).Single(c=>c.ItemsSource is List<MapRegion>).Items.Count==4 && Descendants<ComboBox>(PageHost).Single(c=>c.ItemsSource is List<StageDefinition>).Items.Count==4,"theme_picker_groups_all16_fixed_maps_into_four_groups");
                CaptureVisual(this,Path.Combine(captureDirectory!,"theme-groups-light.png"));
            }
            finally { state.ActiveProfile.FarmingDraft=previousThemeDraft; }
            var previousExecution=executionRun;var previousExecutionContext=materialLastContext;var previousActive=materialTrialActive;
            try
            {
                var petSteps=Enumerable.Range(1,10).Select(n=>new DailyStepRecord(Guid.NewGuid(),"斗宠大会 · 第"+n+"次","confirmed",200,[],Gains:[new("pet-arena-points",200)])).ToArray();
                var petTask=new DungeonTaskProgress(Guid.NewGuid(),"一键斗宠大会",10,10,10,"completed",Kind:"daily",DailySteps:petSteps);
                var petRun=new DungeonExecutionRecord(Guid.NewGuid(),"一键斗宠大会",moment,moment,"completed","方案已完成",0,10,[petTask],[],0);
                var rewardTracker=new TaskRewardTracker();rewardTracker.Observe(petRun with { Tasks=[petTask with {Status="running",DailySteps=[]}],Status="running",Drops=[] });
                var rewardSummary=rewardTracker.Observe(petRun)!;
                LogLocal(rewardSummary.Text,rewardSummary.Tone);executionRun=petRun;materialStage=petRun.Stage;materialLastContext=AccountState.ResourceContext;materialTrialActive=false;
                page="history";ExecutionJournal.Write(petRun);RenderPage();RefreshMaterialIndicators();UpdateLayout();
                Require(string.Join("\n",Descendants<TextBlock>(monitorEvents!).Select(t=>t.Text)).Contains("斗宠积分 +2,000"),"task_completion_event_shows_total_pet_reward");
                Require(string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text)).Contains("斗宠积分 +2,000"),"history_shows_structured_currency_rewards");
                CaptureVisual(this,Path.Combine(captureDirectory!,"task-reward-summary-light.png"));
                var noWork=petTask with { Name="一键竞技场",Confirmed=0,Attempts=1,Planned=1,DailySteps=[new(Guid.NewGuid(),"剩余免费挑战次数已用完","rejected",0,null,"NoAvailableAttempts")] };
                var noWorkTracker=new TaskRewardTracker();noWorkTracker.Observe(petRun with {Tasks=[noWork with {Status="running"}]});
                var noWorkSummary=noWorkTracker.Observe(petRun with {Tasks=[noWork]})!;LogLocal(noWorkSummary.Text,noWorkSummary.Tone);
                var failedTask=noWork with {Name="螺旋地狱五次",Planned=5,Status="not-eligible",DailySteps=[new(Guid.NewGuid(),"螺旋地狱前置关 → 蟾之地狱","rejected",500,[],"Partial",Detail:"蟾之地狱：进入未确认（服务器代码 500）")]};
                var failedTracker=new TaskRewardTracker();failedTracker.Observe(petRun with {Tasks=[failedTask with {Status="running"}]});
                var failedSummary=failedTracker.Observe(petRun with {Tasks=[failedTask]})!;
                LogLocal(failedSummary.Text,failedSummary.Tone);UpdateLayout();
                var eventText=string.Join("\n",Descendants<TextBlock>(monitorEvents!).Select(t=>t.Text));
                Require(eventText.Contains("一键竞技场 · 已跳过") && eventText.Contains("剩余免费挑战次数已用完"),"skipped_daily_event_explains_exhaustion_instead_of_success_zero");
                Require(eventText.Contains("服务器代码 500") && !eventText.Contains("无物品或积分奖励"),"failed_chain_event_explains_stage_and_does_not_claim_no_drops");
                Require(Descendants<Button>(MonitorHost).Any(b=>Equals(b.Content,"独立输出")),"output_monitor_has_detached_view");
                Descendants<Button>(MonitorHost).Single(b=>Equals(b.Content,"独立输出"))
                    .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                var demo=outputWindow??throw new InvalidOperationException("output window missing");
                demo.UpdateLayout();
                Require(demo.IsVisible && demo.Owner==this && IsEnabled,"output_window_nonmodal_and_owned");
                var outputSearch=Descendants<TextBox>(demo).Single(t=>AutomationProperties.GetName(t)=="搜索运行输出");
                var outputText=Descendants<RichTextBox>(demo).Single(t=>AutomationProperties.GetName(t)=="运行输出内容");
                static string ReadLog(RichTextBox box)=>new TextRange(box.Document.ContentStart,box.Document.ContentEnd).Text;
                string LogText()=>ReadLog(outputText);
                bool HasColor(string marker,string brush) =>
                    outputText.Document.Blocks.OfType<Paragraph>().Any(p=>
                        new TextRange(p.ContentStart,p.ContentEnd).Text.Contains(marker) &&
                        Equals(p.Foreground,Resource<Brush>(brush))) &&
                    Descendants<TextBlock>(monitorEvents!).Any(t=>t.Text.Contains(marker) &&
                        Equals(t.Foreground,Resource<Brush>(brush)));
                var warningToggle=Descendants<CheckBox>(demo).Single(c=>Equals(c.Content,"只看提示和异常"));
                outputSearch.Text="斗宠积分";
                Require(outputText.IsReadOnly && LogText().Contains("斗宠积分") && !LogText().Contains("服务器代码 500"),"output_search_is_local");
                outputSearch.Text="";warningToggle.IsChecked=true;
                Require(LogText().Contains("服务器代码 500") && !LogText().Contains("斗宠积分 +2,000"),"output_warning_filter");
                warningToggle.IsChecked=false;
                var selectedLogParagraph=outputText.Document.Blocks.OfType<Paragraph>().First(p=>
                    new TextRange(p.ContentStart,p.ContentEnd).Text.Contains("斗宠积分 +2,000"));
                outputText.Selection.Select(selectedLogParagraph.ContentStart,selectedLogParagraph.ContentEnd);
                AppendOutput(ExecutionPresentation.StepLine(petSteps[0]),ExecutionPresentation.StepTone(petSteps[0]));
                var phaseOutput=DungeonOutput.Describe(new(Guid.NewGuid(),moment,moment,"completed","ended",true,true,null,1,
                    [new(987654321,"阶段素材",2)],"测试副本 · 阶段 1/2",PartialDropDetails:true));
                LogLocal(phaseOutput.Text,phaseOutput.Tone);
                await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                demo.UpdateLayout();
                Require(LogText().Contains("斗宠积分 +200"),"output_updates_step_gains");
                Require(HasColor("斗宠积分 +2,000","SuccessBrush") && HasColor("阶段素材 × 2","WarningBrush")
                    && HasColor("服务器代码 500","ErrorBrush") && HasColor("剩余免费挑战次数已用完","TextBrush"),
                    "monitor_and_detached_log_share_success_review_error_and_skip_colors");
                Require(outputText.Selection.Text.Contains("斗宠积分 +2,000") && !LogText().Contains("[异常]  正在停止"),
                    "output_selection_survives_append_and_stop_is_not_error");
                outputText.Selection.Select(outputText.Document.ContentEnd,outputText.Document.ContentEnd);
                CaptureVisual(demo,Path.Combine(captureDirectory!,"execution-output.png"));
                warningToggle.IsChecked=true;outputSearch.Text="阶段素材";
                Require(LogText().Contains("阶段 1/2") && LogText().Contains("掉落明细待核") && LogText().Contains("[提示]"),"phase_in_warning_filter");
                var beforeClose=executionRun;
                Descendants<Button>(demo).Single(b=>Equals(b.Content,"关闭输出")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Require(ReferenceEquals(beforeClose,executionRun) && !demo.IsVisible,"output_close_keeps_active_run");
                Require(outputWindow==null && redrawOutput==null,"output_window_close_releases_subscription");
                ShowExecutionOutput();
                var reopened=outputWindow!;
                reopened.UpdateLayout();
                Require(Descendants<RichTextBox>(reopened).Any(t=>ReadLog(t).Contains("阶段素材 × 2")),"output_reopen_keeps_phase_history");
                reopened.Close();
                CaptureVisual(this,Path.Combine(captureDirectory!,"daily-rejected-and-skipped-light.png"));
            }
            finally { executionRun=previousExecution;materialLastContext=previousExecutionContext;materialTrialActive=previousActive; }

            var previousPage=page;
            page="settings";RenderPage();UpdateLayout();
            int logCount=executionOutput.Count;
            ShowReleaseNotice(true," ");
            Require(releaseNotice==null,"empty_news_does_not_open");
            var previousMute=Path.Combine(store.DirectoryPath,"hidden-notice-version.txt");
            File.WriteAllText(previousMute,"0.77.3");
            ShowReleaseNotice(true);
            Require(releaseNotice!=null && File.ReadAllText(previousMute)=="0.77.3",
                "previous_release_mute_does_not_hide_current_news");
            var news=releaseNotice!;
            news.UpdateLayout();
            var shippedNotes=Path.Combine(store.DirectoryPath,$"notice-{ReleaseUpdate.Current}.txt");
            var expectedText=File.Exists(shippedNotes)?NoticeBody(File.ReadAllText(shippedNotes),ReleaseUpdate.Current):LocalNews;
            static string AnnouncementText(TextBlock block) => string.Concat(block.Inlines.Select(inline => inline switch
            {
                Run run => run.Text,
                InlineUIContainer { Child: Viewbox icon } => AutomationProperties.GetName(icon),
                _ => ""
            }));
            var announcement = Descendants<TextBlock>(news).Single(t => AnnouncementText(t) == expectedText);
            Require(news.IsVisible && news.Owner==this && IsEnabled && AutomationProperties.GetName(announcement)==expectedText,
                "startup_notice_is_local_and_nonmodal");
            var icons = BuildRichAnnouncementText("🎄✨🎁🎉🔥🎲").Inlines.OfType<InlineUIContainer>().ToArray();
            Require(icons.Length == 6 && icons.All(i => i.Child is Viewbox { Height: 16, Child: Canvas { Children.Count: >= 3 } }) &&
                (!expectedText.Contains("🎄") || announcement.Inlines.OfType<InlineUIContainer>().Any(i =>
                    i.Child is Viewbox { Child: Canvas tree } && AutomationProperties.GetName(i.Child).StartsWith("🎄") &&
                    tree.Children.OfType<System.Windows.Shapes.Shape>().Select(shape => shape.Fill.ToString()).Distinct().Count() >= 5)),
                "announcement_has_multicolor_inline_vectors");
            Require(announcement.Parent is Border latest && latest.Background == Resource<Brush>("HeroSurfaceBrush") &&
                latest.BorderBrush == Resource<Brush>("TintBorderBrush") && latest.BorderThickness == new Thickness(1) &&
                latest.CornerRadius == new CornerRadius(10) && latest.Padding == new Thickness(16,14,16,14),
                "latest_notice_highlight");
            var olderNotices = Descendants<Expander>(news).Single(e => Equals(e.Header, $"查看历史公告（{PreviousNotices.Length} 个版本）"));
            var newsLines = LocalNews.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Require(newsLines.Length==4 &&
                newsLines[0]=="- 修复了近期 Issues 中反馈的多个问题。" &&
                newsLines[1]=="- 优化了部分功能的执行逻辑与界面体验。" &&
                newsLines[2]=="- 精简了部分功能，修复了其他已知 Bug。" &&
                newsLines[3]=="感谢大家的使用与反馈！如遇问题或有改进建议，欢迎通过 GitHub Issues 反馈。❤️" &&
                Descendants<Viewbox>(news).Count(v => v.IsVisible && AutomationProperties.GetName(v)=="🎉")==1 &&
                Descendants<TextBlock>(news).Any(t=>t.Text=="更新公告" && t.IsVisible),
                "current_notice_matches_three_updates_and_feedback");
            Require(BuildRichAnnouncementText(LocalNews).Inlines.OfType<InlineUIContainer>().Single().Child
                is Viewbox { Child:Canvas { Children.Count: >0 } } heart && AutomationProperties.GetName(heart)=="❤️",
                "current_notice_renders_heart_without_emoji_font");
            var published = $"# 🎉 造梦行囊 v{ReleaseUpdate.Current} 更新公告\r\n\r\n{LocalNews}\r\n";
            Require(NoticeBody(published,ReleaseUpdate.Current)==LocalNews &&
                NoticeBody(LocalNews,ReleaseUpdate.Current)==LocalNews &&
                NoticeBody(published,new Version(0,77,3))==published,
                "notice_only_strips_the_matching_published_heading");
            string[] VisibleVersions() => Descendants<TextBlock>(news)
                .Where(t => t.IsVisible && Version.TryParse(t.Text.StartsWith('v') ? t.Text[1..] : "", out _))
                .Select(t => t.Text).ToArray();
            Require(!olderNotices.IsExpanded && VisibleVersions().SequenceEqual(["v0.77.4"]),
                "only_latest_notice_by_default");
            File.WriteAllText(Path.Combine(captureDirectory!,"notice-body.txt"),AnnouncementText(announcement));
            CaptureVisual(news,Path.Combine(captureDirectory!,"latest-notice.png"));
            olderNotices.IsExpanded = true;
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            news.UpdateLayout();
            CaptureVisual(news,Path.Combine(captureDirectory!,"expanded-notice.png"));
            Require(VisibleVersions().SequenceEqual(["v0.77.4", "v0.77.3", "v0.77.2", "v0.77.1", "v0.77.0", "v0.76.4", "v0.76.3", "v0.76.2"]),
                "all_five_past_notices_available");
            var licenseText=Descendants<TextBlock>(olderNotices).First(t=>t.IsVisible && AnnouncementText(t).Contains("GPL-3.0"));
            licenseText.BringIntoView();
            await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            Require(licenseText.TranslatePoint(new Point(), news).Y < news.ActualHeight - 100,
                "older_notice_expands_to_original_open_source_statement");
            olderNotices.IsExpanded=false;
            news.UpdateLayout();
            Require(VisibleVersions().SequenceEqual(["v0.77.4"]) && announcement.IsVisible,
                "news_returns_to_latest_after_collapsing_history");
            Descendants<Button>(news).Single(b=>Equals(b.Content,"我知道了")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            ShowReleaseNotice(true);
            var retryNews=releaseNotice!;
            ShowReleaseNotice(false);
            Require(retryNews.IsVisible && ReferenceEquals(releaseNotice,retryNews),"unacknowledged_news_reopens_without_duplicates");
            var muteNews=Descendants<CheckBox>(retryNews).Single(b=>Equals(b.Content,"下次更新前不再显示"));
            Require(muteNews.IsChecked==false,"announcement_default_repeats");
            muteNews.IsChecked=true;
            Descendants<Button>(retryNews).Single(b=>Equals(b.Content,"我知道了")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            ShowReleaseNotice(true);
            Require(releaseNotice==null && logCount==executionOutput.Count,"news_acknowledged_without_clearing_output");
            Descendants<Button>(PageHost).Single(b=>Equals(b.Content,"版本公告")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Require(releaseNotice?.IsVisible==true,"news_reopened_from_settings");
            releaseNotice!.Close();
            CaptureVisual(this,Path.Combine(captureDirectory!,"github-updates.png"));
            var repository=Descendants<TextBox>(PageHost).Single(b=>AutomationProperties.GetName(b)=="GitHub 更新仓库");
            var sourceSave=Descendants<Button>(PageHost).Single(b=>Equals(b.Content,"保存来源"));
            repository.Text="https://github.com/example/Zaomeng";
            sourceSave.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Require(updates.Repository=="example/Zaomeng" && UpdatePreferences.Load(store.DirectoryPath,AppContext.BaseDirectory)==updates,"github_source_saved_offline");
            var automatic=Descendants<CheckBox>(PageHost).Single(b=>b.Content?.ToString()?.StartsWith("启动时检查并下载")==true);
            automatic.IsChecked=false;automatic.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Require(!updates.Automatic,"github_auto_check_can_disable");
            CheckUpdateDialogs(Require);
            repository.Text="";sourceSave.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Require(availableUpdate==null && ReadSkippedUpdateVersion()==null,"changing_repository_resets_update_and_skip");
            Require(updates.Repository==UpdatePreferences.BuiltIn && repository.Text=="" && !Descendants<Button>(PageHost).Single(b=>Equals(b.Content,"检查更新")).IsEnabled,"restore_default_source_offline");
            Require(UpdatePreferences.Load(store.DirectoryPath,AppContext.BaseDirectory)==updates && (updates.Repository=="" || !File.ReadAllText(Path.Combine(store.DirectoryPath,"updates.json")).Contains(updates.Repository)), "default_source_not_in_preferences");
            ShowReleaseNotice(true,"同版本更改公告");
            Require(releaseNotice==null,"announcement_same_version_hidden");
            ShowReleaseNotice(true,expectedText,new Version(ReleaseUpdate.Current.Major+1,0,0));
            Require(releaseNotice?.IsVisible==true,"updated_notice_visible");
            releaseNotice!.Close();
            page=previousPage;RenderPage();UpdateLayout();
            CheckFeatureLinks(Require);
            results.Add("catalog_search_links_restore_draft_and_open_guides");
            var comparisonTime = DateTimeOffset.UtcNow;
            new InventoryComparisonJournal(store.DirectoryPath, state.ActiveProfileId).Write(new(comparisonTime,
                comparisonTime.AddMinutes(1), [new(42, "对账测试物品", "道具", 3)]));
            Go("history"); UpdateLayout();
            Require(Descendants<Expander>(PageHost).Any(e => Equals(e.Header, "查看已保存的背包对账")) &&
                Descendants<ListBox>(PageHost).Any(box => box.Items.Cast<object>().Any(item => item is string label && label.Contains("对账测试物品") && label.EndsWith("+3"))),
                "history_shows_saved_inventory_deltas_without_logging_in");
            Plan.Tasks = []; selectedTask = null; planFacet = "全部"; page="daily"; RenderPage(); UpdateLayout();
            Require(Descendants<Button>(PageHost).Any(b => Equals(b.Content, "创建日常方案")), "empty_plan_exposes_daily_template_entry");
            var imports=Descendants<Button>(PageHost).Select(b=>b.Content as string).ToList();
            Require(imports.IndexOf("导入日常方案")>=0 && imports.IndexOf("导入全部活动")==imports.IndexOf("导入日常方案")+1,"plan_daily_import_before_all_activities");
            Require(!File.Exists(store.FilePath), "capture_fixture_never_saved_as_workspace");
        }
        finally
        {
            Plan.Tasks = tasks; selectedTask = selected; planFacet = "全部"; dailyQuery = ""; onlyEnabled = false;
            inputErrors.Clear(); localEvents.Clear(); localEvents.AddRange(events); dirty = previousDirty; page = "daily"; RenderPage(); FooterStatus.Text = previousStatus;
        }
        File.WriteAllText(Path.Combine(captureDirectory!, "ui-checks.json"), System.Text.Json.JsonSerializer.Serialize(new { total = results.Count, passed = results.Count, method = "in_process_WPF_control_events_not_OS_mouse", results }, JsonFormat.Options));
    }
    // Composite the backing, fill and smooth sheen at the center of the button.
    private static double GlassContrast(Color foreground, Color surface, Color backing, Color tint, LinearGradientBrush sheen)
    {
        static double Linear(double value) => value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        static double Luminance(double r, double g, double b) =>
            0.2126 * Linear(r / 255) + 0.7152 * Linear(g / 255) + 0.0722 * Linear(b / 255);
        var middle = sheen.GradientStops[1];
        var end = sheen.GradientStops[2];
        double amount = (0.5 - middle.Offset) / (end.Offset - middle.Offset);
        double Interpolate(Func<Color, byte> get) => get(middle.Color) * (1 - amount) + get(end.Color) * amount;
        double Channel(Func<Color, byte> channel)
        {
            double value = channel(surface);
            foreach (var layer in new[] { backing, tint })
                value += (channel(layer) - value) * layer.A / 255.0;
            return value + (Interpolate(channel) - value) * Interpolate(c => c.A) / 255.0;
        }
        double text = Luminance(foreground.R, foreground.G, foreground.B);
        double glass = Luminance(Channel(c => c.R), Channel(c => c.G), Channel(c => c.B));
        return (Math.Max(text, glass) + 0.05) / (Math.Min(text, glass) + 0.05);
    }

    private async Task CheckWorkAreasAsync(Action<bool,string> require)
    {
        var prior=(Width,Height,MinWidth,MinHeight,page,monitorDrawerOpen);
        var prefs=Path.Combine(captureDirectory!,"window-size-test.json");
        static bool Fits(FrameworkElement child,FrameworkElement parent)
        {
            var bounds=child.TransformToVisual(parent).TransformBounds(new Rect(child.RenderSize));
            return child.IsVisible && bounds.Width>1 && bounds.Height>1 &&
                Rect.Inflate(new Rect(parent.RenderSize),1.5,1.5).Contains(bounds);
        }
        try
        {
            WindowSizing.Save(prefs,new(1360,824,true));
            require(WindowSizing.Read(prefs)==new WindowSizing.Preference(1360,824,true),"window_size_restore_valid");
            File.WriteAllText(prefs,"{}");
            require(WindowSizing.Read(prefs)==null,"window_size_reject_invalid");
            File.WriteAllText(prefs,"{");
            require(WindowSizing.Read(prefs)==null,"window_size_reject_truncated");
            // Exercise a real WPF window without showing a second taskbar entry.
            var sample=new Window { Width=5000,Height=4000,MinWidth=640,MinHeight=400,ShowActivated=false,
                Opacity=0,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterScreen };
            WindowSizing.Attach(sample,prefs);
            sample.Show();
            try
            {
                await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                var available=WindowSizing.Area(sample);
                require(sample.ActualWidth<=available.Width+1 && sample.ActualHeight<=available.Height+1,"window_first_show_fits_work_area");
                sample.Width=780;sample.Height=475;
                await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                sample.WindowState=WindowState.Maximized;
                await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            }
            finally { sample.Close(); }
            var saved=WindowSizing.Read(prefs);
            require(saved is {Maximized:true} && Math.Abs(saved.Width-780)<1 && Math.Abs(saved.Height-475)<1,"window_remembers_normal_size_and_maximized");
            var reopened=new Window { Width=1200,Height=840,MinWidth=640,MinHeight=400,ShowActivated=false,
                Opacity=0,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterScreen };
            WindowSizing.Attach(reopened,prefs);
            reopened.Show();
            try
            {
                await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                require(reopened.WindowState==WindowState.Maximized,"window_restore_maximized_on_reopen");
                reopened.WindowState=WindowState.Normal;
                await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                require(Math.Abs(reopened.Width-780)<1 && Math.Abs(reopened.Height-475)<1,"window_normal_size_after_restore");
            }
            finally { reopened.Close(); }
            // A drag away and back must persist the last size, even if it equals the first fit.
            WindowSizing.Save(prefs,new(800,500,false));
            var resize=new Window {Width=800,Height=500,MinWidth=600,MinHeight=380,ShowActivated=false,
                Opacity=0,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterScreen};
            WindowSizing.Attach(resize,prefs);resize.Show();
            try
            {
                await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                resize.Width=700;resize.Height=420;
                await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                resize.Width=800;resize.Height=500;
                await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            }
            finally { resize.Close(); }
            require(WindowSizing.Read(prefs)==new WindowSizing.Preference(800,500,false),"window_return_to_initial_size_remembered");
            WindowSizing.Save(prefs,new(5000,4000,false));
            var clipped=new Window {Width=800,Height=500,MinWidth=600,MinHeight=380,ShowActivated=false,
                Opacity=0,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterScreen};
            WindowSizing.Attach(clipped,prefs);clipped.Show();
            try
            {
                await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                clipped.Height=450;
                await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            }
            finally { clipped.Close(); }
            require(WindowSizing.Read(prefs)==new WindowSizing.Preference(5000,450,false),"window_clipped_width_preserved_after_height_change");
            foreach(var (x,y,scale) in new[]{(1280,720,100),(1366,768,100),(1366,768,125),
                    (1920,1080,125),(1920,1080,150),(1920,1080,200),(2560,1440,150),(3840,2160,200)})
            {
                double factor=scale/100d;
                var area=WindowSizing.LogicalArea(new Rect(-x,0,x,y-48*factor),new DpiScale(factor,factor));
                var key=$"{x}x{y}_{scale}";
                PreviewWorkArea=area;
                var size=WindowSizing.Fit(new(1440,900),new(980,600),area);
                var limits=WindowSizing.Limits(area);
                MinWidth=Math.Min(980,limits.Width);
                MinHeight=Math.Min(600,limits.Height);
                Width=size.Width;Height=size.Height;
                monitorDrawerOpen=scale==150;RefreshMonitorDrawer();
                Go("routine");
                await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                UpdateLayout();
                require(ActualWidth<=area.Width+1 && ActualHeight<=area.Height+1 && area.Left<0 &&
                    (area.Height<916 || area.Width<1456 || size==new Size(1440,900)),"adaptive_bounds_"+key);
                require(new FrameworkElement[]{AccountButton,ProfilePicker,ThemeToggle,SettingsNav,DailyNav,PageHost,StartPlanButton,SaveButton,MonitorToggle}
                    .All(e=>Fits(e,ShellFrame)) && (!monitorDrawerOpen || Fits(MonitorDrawer,ShellFrame)),"adaptive_controls_"+key);
                double factorNow=ShellLayout.LayoutTransform.Value.M11;
                double oldScale=Math.Min(1,Math.Min((ActualWidth-2)/1218,(ActualHeight-2)/758));
                require(ShellLayout.ActualWidth>=1155 && ShellLayout.ActualHeight>=595 && PageHost.ActualWidth>=680 &&
                    PageHost.ActualHeight>=460 && Fits(HistoryNav,ShellFrame) && Fits(QuickJump,ShellFrame) &&
                    HistoryNav.TranslatePoint(new Point(0,HistoryNav.ActualHeight),this).Y<=SettingsNav.TranslatePoint(new Point(),this).Y,"adaptive_content_"+key);
                require(factorNow>=oldScale-0.002 && (oldScale>=0.98 || factorNow>oldScale+0.01) &&
                    (scale!=200 || factorNow>=0.78),"adaptive_readability_"+key);
                CaptureVisual(this,Path.Combine(captureDirectory!,"adaptive-"+key+".png"));
                if (scale==200 && x==1920)
                {
                    monitorDrawerOpen=true;RefreshMonitorDrawer();
                    Go("daily");UpdateLayout();
                    require(Fits(MonitorDrawer,ShellFrame) && Fits(planScroll!,ShellFrame) && planScroll!.ActualHeight>100 &&
                        Fits(selectVisible!,ShellFrame) && Fits(StartPlanButton,ShellFrame),"compact_plan_and_monitor_visible");
                    CaptureVisual(this,Path.Combine(captureDirectory!,"compact-plan-monitor.png"));
                    monitorDrawerOpen=false;RefreshMonitorDrawer();Go("routine");UpdateLayout();
                    WithAutoDialog(()=>EditRecipe(catalog.Task("RCP-003")),"取消",dialog=>
                    {
                        dialog.UpdateLayout();
                        require(dialog.ActualHeight<=area.Height+1 && dialog.ActualWidth<=area.Width+1 && Fits(dialog.Actions,dialog),
                                "adaptive_pet_dialog_"+key);
                        CaptureVisual(dialog,Path.Combine(captureDirectory!,"adaptive-team.png"));
                    });
                }
            }
        }
        finally
        {
            PreviewWorkArea=null;
            MinWidth=prior.MinWidth;MinHeight=prior.MinHeight;Width=prior.Width;Height=prior.Height;
            monitorDrawerOpen=prior.monitorDrawerOpen;RefreshMonitorDrawer();Go(prior.page);
            await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            UpdateLayout();
        }
    }

    private async Task CheckShellPolishAsync(Action<bool, string> require)
    {
        var original = (state.Theme, Width, Height, page, routineGroup, routineQuery);
        static Rect Bounds(FrameworkElement element, Visual parent) =>
            element.TransformToVisual(parent).TransformBounds(new Rect(element.RenderSize));
        static bool Fits(FrameworkElement element, FrameworkElement parent) =>
            element.IsVisible && element.ActualWidth > 0 && element.ActualHeight > 0 &&
            Rect.Inflate(new Rect(parent.RenderSize), 0.5, 0.5).Contains(Bounds(element, parent));
        void KeyPress(Key key)
        {
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this), 0, key)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            CommandSearch.RaiseEvent(args);
            if (!args.Handled) throw new InvalidDataException($"Unhandled palette key: {key}");
            UpdateLayout();
        }
        string[] Matches() => CommandResults.Items.Cast<JumpCommand>().Select(c => c.Label).ToArray();
        try
        {
            CommandSearch.CaretBrush = Brushes.Transparent;
            foreach (var theme in new[] { "light", "dark" })
            {
                state.Theme = theme;
                ApplyTheme(theme);
                (Width, Height) = theme == "dark" ? (MinWidth, MinHeight) : (1440, 900);
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                var amounts = (SoulValue.Text, StaminaValue.Text, PointValue.Text);
                (SoulValue.Text, StaminaValue.Text, PointValue.Text) = ("999,999,999,999,999", "999,999", "999,999,999");
                UpdateLayout();
                var balances = (TextBlock)SoulValue.Parent;
                require(Fits(balances, ResourcePill) && balances.TextTrimming == TextTrimming.None &&
                    Bounds(balances, ResourcePill).Height >= 14 &&
                    Bounds(QuickJump, this).Right < Bounds(ResourcePill, this).Left &&
                    Bounds(ResourcePill, this).Right < Bounds(AccountButton, this).Left &&
                    Bounds(AccountButton, this).Right < Bounds(ProfilePicker, this).Left, "long_resource_balances_fit_" + theme);
                (SoulValue.Text, StaminaValue.Text, PointValue.Text) = amounts;
                UpdateLayout();
                require(ThemePalette.Preview(theme).Values.All(b => b.IsFrozen) && Fits(QuickJump, this) &&
                    Bounds(QuickJump, this).Right < Bounds(ResourcePill, this).Left &&
                    Bounds(ResourcePill, this).Right < Bounds(AccountButton, this).Left &&
                    Descendants<TextBlock>(QuickJump).Where(t => t.IsVisible).All(t => Fits(t, QuickJump)),
                    "frozen_palette_and_titlebar_spacing_" + theme);

                var chrome = (Border)SaveButton.Template.FindName("Chrome", SaveButton);
                require(SaveButton.Style == Resource<Style>("PrimaryButton") &&
                    SaveButton.BorderThickness == new Thickness(1) && chrome.BorderThickness == new Thickness(1) &&
                    chrome.BorderBrush == Resource<Brush>("PrimaryGlassBorderBrush"), "primary_uniform_edge_" + theme);
                var palette = ThemePalette.Preview(theme);
                require(new[] { "Fill", "HoverFill", "PressedFill", "Border", "HoverBorder", "Sheen", "Refraction" }
                    .All(key => palette["PrimaryGlass" + key + "Brush"] is LinearGradientBrush gradient &&
                        gradient.GradientStops.Any(stop => stop.Color.A < 255)) &&
                    palette["PrimaryGlassKeycapBrush"] is SolidColorBrush { Color.A: < 255 } &&
                    chrome.Background == palette["PrimaryGlassFillBrush"] && SaveButton.Foreground == palette["PrimaryTextBrush"] &&
                    SaveButton.FocusVisualStyle == Resource<Style>("KeyboardFocusVisual") &&
                    PageHost.FindResource("EmphasisButton") is Style emphasis && emphasis.BasedOn == SaveButton.Style,
                    "primary_layered_glass_palette_" + theme);
                var backing = (Border)SaveButton.Template.FindName("Backing", SaveButton);
                var mist = Descendants<Border>(SaveButton).Single(b => b.Background == palette["PrimaryGlassSheenBrush"]);
                var sheen = (LinearGradientBrush)mist.Background;
                require(mist.ActualHeight >= chrome.ActualHeight - 2.7 && mist.CornerRadius == chrome.CornerRadius &&
                    sheen.GradientStops.Select(s => s.Offset).SequenceEqual([0, theme == "dark" ? 0.38 : 0.42, 1]) &&
                    sheen.GradientStops[2].Color.A == 0 && Math.Abs(Descendants<Border>(SaveButton).Single(b =>
                        b.Background == palette["PrimaryGlassRefractionBrush"]).ActualHeight - 2) <= 0.7,
                    "primary_full_surface_mist_and_fine_reflection_" + theme);
                require(new[] { "Fill", "HoverFill", "PressedFill" }.All(key =>
                    GlassContrast(((SolidColorBrush)SaveButton.Foreground).Color, ((SolidColorBrush)palette["ElevatedBrush"]).Color,
                        ((SolidColorBrush)backing.Background).Color,
                        ((LinearGradientBrush)palette["PrimaryGlass" + key + "Brush"]).GradientStops.Single(s => s.Offset == 0.5).Color,
                        sheen) > (theme == "dark" ? 9 : 7)),
                    "primary_glass_center_contrast_" + theme);
                require(ProfilePicker.Template.FindName("Toggle", ProfilePicker) is
                    System.Windows.Controls.Primitives.ToggleButton { FocusVisualStyle: null, Focusable: false },
                    "combo_toggle_no_system_focus_rectangle_" + theme);
                require(QuickJump.FocusVisualStyle == Resource<Style>("KeyboardFocusVisual") &&
                    ProfilePicker.FocusVisualStyle == QuickJump.FocusVisualStyle && DailyNav.FocusVisualStyle == null,
                    "keyboard_only_focus_styles_" + theme);

                foreach (var (target, count) in new[] { ("daily", 3), ("inventory", 6), ("companions", 2), ("routine", 6) })
                {
                    routineGroup = "普通任务";
                    Go(target);
                    UpdateLayout();
                    var track = Descendants<Border>(PageHost).Single(b => b.Style == Resource<Style>("SegmentedTrack"));
                    var tabs = Descendants<Button>(track).ToArray();
                    var bounds = tabs.Select(t => Bounds(t, track)).ToArray();
                    require(track.CornerRadius == new CornerRadius(9) && track.Padding == new Thickness(3) &&
                        track.Background == Resource<Brush>("SegmentedTrackBrush") &&
                        tabs.Length == count && tabs.Count(UiProps.GetIsActive) == 1 && Fits(track, PageHost) &&
                        tabs.All(t => Fits(t, track) && Descendants<TextBlock>(t).Any(label =>
                            label.Text == (string)t.Content && Fits(label, t) && label.DesiredSize.Width <= label.ActualWidth + 0.5)) &&
                        bounds.Zip(bounds.Skip(1)).All(pair => pair.First.Right <= pair.Second.Left && pair.First.Top == pair.Second.Top),
                        "segmented_tabs_fit_" + target + "_" + theme);
                }
                var search = Descendants<TextBox>(PageHost).Single(t => UiProps.GetIconData(t) == UiProps.Search);
                search.Text = "福禄寿";
                UpdateLayout();
                var clear = Descendants<Button>(search).Single(UiProps.GetClearSearch);
                require(Fits(clear, search) && routineQuery == search.Text &&
                    Descendants<TextBlock>(routineItems!).Count(t => RoutineOrder.Contains(t.Text)) == 1,
                    "search_clear_visible_filtered_" + theme);
                clear.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                UpdateLayout();
                require(search.Text.Length == 0 && routineQuery.Length == 0 && !clear.IsVisible &&
                    Descendants<TextBlock>(routineItems!).Count(t => RoutineOrder.Contains(t.Text)) == RoutineOrder.Length,
                    "search_clear_restores_rows_" + theme);

                // Offline captures may start in the background. Establish focus before testing restoration.
                if (!IsActive) Activate();
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                require(search.Focus() && search.IsKeyboardFocused, "palette_input_has_initial_focus_" + theme);
                Open();
                KeyPress(Key.Escape);
                require(search.IsKeyboardFocused, "palette_restores_text_input_" + theme);
                // Resizing the shell must keep the live search field, text and focus intact.
                var beforeResize=(Width,Height,MinWidth,MinHeight);
                Width=MinWidth=980;Height=MinHeight=600;
                await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                UpdateLayout();
                bool sameSearch=ReferenceEquals(search,Descendants<TextBox>(PageHost).Single(t=>UiProps.GetIconData(t)==UiProps.Search));
                if(!search.IsKeyboardFocused || !search.IsVisible || !Fits(search,PageHost) || !sameSearch)
                    File.WriteAllText(Path.Combine(captureDirectory!,"compact-search-state.txt"),
                        $"active={IsActive} focus={search.IsKeyboardFocused} visible={search.IsVisible} same={sameSearch} fit={Fits(search,PageHost)}");
                require(search.IsKeyboardFocused && search.IsVisible && Fits(search,PageHost) && sameSearch,
                    "compact_resize_keeps_search_field_"+theme);
                Open();KeyPress(Key.Escape);
                require(search.IsKeyboardFocused && !CommandLayer.IsVisible,"compact_palette_restores_text_input_"+theme);
                (Width,Height,MinWidth,MinHeight)=beforeResize;
                await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                UpdateLayout();
                PageHost.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                    { RoutedEvent = Mouse.PreviewMouseDownEvent });
                require(!search.IsKeyboardFocused && FocusManager.GetFocusedElement(this) == null &&
                    IsInteractiveTarget(SoulValue) && IsInteractiveTarget(search), "background_click_clears_focus_" + theme);

                routineGroup = "悬赏任务";
                Go("routine");
                UpdateLayout();
                var hero = routineItems!.Children.OfType<Border>().Single(b => b.Background == Resource<Brush>("HeroSurfaceBrush"));
                var wanted = Descendants<Button>(hero).Single(b => Equals(b.Content, "悬赏列表与批量设置"));
                var copy = Descendants<TextBlock>(hero).Where(t => t.Text.StartsWith("悬赏")).ToArray();
                require(Fits(hero, PageHost) && Fits(wanted, hero) && wanted.Style == Resource<Style>("AccentTintButton") &&
                    copy.Length == 3 && copy[0].Text == "悬赏任务 · 实时列表" && copy[1].Text.Contains("双倍奖励与剩余次数") &&
                    copy.Take(2).All(t => Fits(t, hero) && Bounds(t, hero).Right < Bounds(wanted, hero).Left) &&
                    Fits(copy[2], wanted), "wanted_hero_fits_" + theme);
                Capture(Path.Combine(captureDirectory!, $"wanted-hero-{theme}.png"));

                QuickJump.Focus();
                QuickJump.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                UpdateLayout();
                require(CommandLayer.IsVisible && FocusManager.GetFocusedElement(this) == CommandSearch,
                    "quick_jump_click_opens_search_" + theme);
                DismissJump.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                UpdateLayout();
                require(!CommandLayer.IsVisible && !QuickJump.IsKeyboardFocused &&
                    FocusManager.GetFocusedElement(this) != QuickJump, "quick_jump_close_clears_focus_" + theme);

                void Open()
                {
                    HandleShortcut(Key.K, ModifierKeys.Control);
                    UpdateLayout();
                }
                Open();
                require(CommandLayer.IsVisible && Fits(CommandResults, CommandLayer) &&
                    FocusManager.GetFocusedElement(this) == CommandSearch &&
                    CommandResults.SelectedIndex == 0 && !Matches().Contains("九转炼丹") &&
                    JumpPages.All(nav=>Matches().Contains((string)nav.Content)) &&
                    InventoryGroups.Select(InventoryTitle).Concat(CompanionGroups).Concat(RoutineGroups.Where(g=>g!="九转炼丹"))
                        .Concat(new[]{"导入全部活动","检查方案","活动指南","版本公告","检查更新","刷灵魂","一键通关","城西购买次数","快捷副本 3"})
                        .All(name=>Matches().Contains(name)) &&
                    EventGuide.At(RoutineNow).All(g=>Matches().Contains(g.Name)) &&
                    !Matches().Contains("魔渊诛邪") &&
                    CurrentEvents.All(spec => Matches().Contains(spec.Name)),
                    "ctrl_k_opens_all_destinations_" + theme);
                Capture(Path.Combine(captureDirectory!, $"command-palette-{theme}.png"));
                foreach (var (query, label) in new[] { ("时光之舟", "次数重置"), ("掉落", "运行记录"),
                    ("化蛇", "悬赏任务"), ("夜间", "切换深浅主题"), ("羽毛", "羽毛背包"), ("登录", "账号存档"), ("答题", "生存大冒险") })
                {
                    CommandSearch.Text = query;
                    require(Matches().SequenceEqual([label]), $"palette_keyword_{query}_{theme}");
                }
                foreach(var (query,label) in new[]{("9981","冒险骰子"),("投掷2026骰子","冒险骰子"),("极限装备","装备打造"),
                    ("合成公式","法宝合成"),("坐骑放生","坐骑背包"),("神域悬赏","神域悬赏"),("活跃度","活跃宝箱")})
                {
                    CommandSearch.Text=query;
                    require(Matches().Length>0 && Matches()[0]==label,"quick_jump_exact_"+query+"_"+theme);
                }
                CommandSearch.Text="捕捉";
                require(Matches().Length==0,"quick_jump_excludes_removed_capture_"+theme);
                CommandSearch.Text = "快捷操作";
                require(Matches().Length > 0 && CommandResults.Items.Cast<JumpCommand>().All(c => c.Category == "快捷操作"),
                    "palette_category_" + theme);
                CommandSearch.Text = "圣诞";
                UpdateLayout();
                require(Matches().SequenceEqual(["热闹圣诞节", "圣诞奇遇礼包", "圣诞送礼与称号", "当期活动"]), "palette_christmas_" + theme);
                KeyPress(Key.Down);
                require(CommandResults.SelectedIndex == 1, "palette_down_" + theme);
                KeyPress(Key.Up);
                require(CommandResults.SelectedIndex == 0, "palette_up_" + theme);
                CommandSearch.Text = "主题";
                UpdateLayout();
                File.WriteAllLines(Path.Combine(captureDirectory!,"jump-theme-"+theme+".txt"),Matches());
                require(Matches().SequenceEqual(["主题挑战", "切换深浅主题", "当期活动"]) &&
                    Descendants<ListBoxItem>(CommandResults).All(item => Fits(item, CommandResults) &&
                        Descendants<TextBlock>(item).Where(t => t.IsVisible).All(t => Fits(t, item))),
                    "palette_theme_" + theme);
                Capture(Path.Combine(captureDirectory!, $"command-palette-filtered-{theme}.png"));
                KeyPress(Key.Enter);
                require(!CommandLayer.IsVisible && page == "events" && CommandSearch.Text.Length == 0 &&
                    Fits(Descendants<Border>(PageHost).Single(b => b.Tag is CurrentEventSpec { Id: "theme" }), PageHost),
                    "palette_enter_reveals_event_" + theme);
                Open();
                CommandSearch.Text = "生存";
                UpdateLayout();
                require(Matches().SequenceEqual(["生存大冒险"]), "palette_survival_" + theme);
                var row = (ListBoxItem)CommandResults.ItemContainerGenerator.ContainerFromIndex(0);
                row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    { RoutedEvent = PreviewMouseLeftButtonUpEvent });
                require(!CommandLayer.IsVisible && page == "routine" && routineGroup == "生存大冒险",
                    "palette_click_navigates_" + theme);
                Open();
                CommandSearch.Text = "ctrl+3";
                require(Matches().SequenceEqual(["当期活动"]), "palette_case_insensitive_" + theme);
                CommandSearch.Text = "no match";
                KeyPress(Key.Enter);
                require(NoCommands.IsVisible && CommandResults.SelectedIndex == -1, "palette_empty_" + theme);
                KeyPress(Key.Escape);
                require(!CommandLayer.IsVisible && !ToastHud.IsVisible && CommandResults.Items.Count == 0 &&
                    page == "routine" && routineGroup == "生存大冒险", "palette_escape_" + theme);
            }
            File.WriteAllLines(Path.Combine(captureDirectory!,"jump-destinations.txt"),BuildJumpCommands()
                .Select(c=>c.Category+" · "+c.Label+(c.SearchOnly?" · 搜索":"")));
            var beforeJump=(inventoryGroup,companionGroup);
            var originalFlags=Plan.Tasks.Select(t=>(t.InstanceId,t.Enabled)).ToArray();
            void ChooseDestination(string query)
            {
                HandleShortcut(Key.K,ModifierKeys.Control);
                CommandSearch.Text=query; UpdateLayout();
                if(CommandResults.SelectedIndex!=0)throw new InvalidDataException("Missing jump: "+query);
                KeyPress(Key.Enter);
            }
            foreach(var group in InventoryGroups)
            {
                ChooseDestination(InventoryTitle(group));
                require(page=="inventory" && inventoryGroup==group && !CommandLayer.IsVisible,"jump_opens_inventory_"+group);
            }
            foreach(var group in CompanionGroups)
            {
                ChooseDestination(group);
                require(page=="companions" && companionGroup==group && !CommandLayer.IsVisible,"jump_opens_companion_"+group);
            }
            foreach(var (query,group,title) in new[]{("9981","普通任务","冒险骰子"),("神域悬赏","悬赏任务","神域悬赏"),
                ("群组签到","方案任务库","群组签到"),("守卫须弥山","普通任务","守卫须弥山")})
            {
                ChooseDestination(query);
                require(page=="routine" && routineGroup==group && routineQuery==title &&
                    Descendants<TextBlock>(routineItems!).Any(t=>t.Text==title),"jump_to_card_"+query);
            }
            void PickTab(string name)
            {
                Descendants<Button>(PageHost).Single(b=>Equals(b.Content,name))
                    .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                UpdateLayout();
            }
            int CardCount()=>Descendants<Button>(routineItems!).Count(b=>Equals(b.Content,"配置并加入"));
            TextBox RoutineSearch()=>Descendants<TextBox>(PageHost).Single(t=>UiProps.GetIconData(t)==UiProps.Search);
            ChooseDestination("普通任务");
            int ordinaryCount=CardCount();
            PickTab("联盟增益");
            int leagueCount=CardCount();
            PickTab("方案任务库");
            int libraryCount=CardCount();
            require(ordinaryCount>1 && leagueCount>1 && libraryCount>1,"routine_initial_tabs_have_multiple_cards");
            ChooseDestination("9981");
            RenderPage();UpdateLayout();
            require(routineQuery=="冒险骰子" && CardCount()==1,"jump_survives_same_page_refresh");
            PickTab("联盟增益");
            require(routineQuery=="" && CardCount()==leagueCount,"jump_dice_does_not_filter_league");
            foreach(var query in new[]{"神域悬赏","群组签到"})
            {
                ChooseDestination(query);PickTab("普通任务");
                require(routineQuery=="" && CardCount()==ordinaryCount,"jump_card_does_not_filter_normal_"+query);
            }
            ChooseDestination("9981");
            Go("daily");UpdateLayout();
            PickTab("＋ 日常任务");
            require(page=="routine" && routineGroup=="方案任务库" && routineQuery=="" && CardCount()==libraryCount,
                "jump_dice_does_not_filter_planner_add");
            RoutineSearch().Text="竞技场";
            ChooseDestination("9981");PickTab("普通任务");
            require(RoutineSearch().Text=="竞技场" && CardCount()==1,"jump_restores_manual_search");
            ChooseDestination("9981");
            RoutineSearch().Text="福禄寿";
            PickTab("方案任务库");
            require(RoutineSearch().Text=="福禄寿" && CardCount()==1,"jump_user_edit_becomes_manual_search");
            RoutineSearch().Clear();
            foreach(var shortcut in RoutineJumps(RoutineNow))
            {
                shortcut.Execute();
                UpdateLayout();
                var title=shortcut.Label=="日常任务列表" ? "日常任务" : shortcut.Label;
                require(page=="routine" && routineGroup==shortcut.Category &&
                    Descendants<TextBlock>(routineItems!).Any(t=>t.Text==title && t.IsVisible),
                    "palette_live_card_"+shortcut.Category+"_"+shortcut.Label);
            }
            ChooseDestination("联盟增益");
            require(page=="routine" && routineGroup=="联盟增益" && routineQuery=="","jump_resets_previous_routine_query");
            ChooseDestination("活动指南");
            require(page=="events" && showEventGuide,"jump_guide_opens_real_tab");
            ChooseDestination("城西购买次数");
            require(page=="farming" && Descendants<Button>(PageHost).Any(b=>Equals(b.Content,"城西购买次数")),"jump_west_only_locates_button");
            ChooseDestination("检查更新");
            require(page=="settings" && Descendants<Button>(PageHost).Any(b=>Equals(b.Content,"检查更新")) &&
                Plan.Tasks.Select(t=>(t.InstanceId,t.Enabled)).SequenceEqual(originalFlags) && !materialTrialActive,"jump_updates_only_locates_button");
            (inventoryGroup,companionGroup)=beforeJump;
            string[] destinations = ["daily", "routine", "events", "farming", "inventory", "history"];
            for (int i = 0; i < destinations.Length; i++)
                require(HandleShortcut(Key.D1 + i, ModifierKeys.Control) && page == destinations[i], "ctrl_number_" + destinations[i]);
            require(HandleShortcut(Key.F5, ModifierKeys.None) && HandleShortcut(Key.R, ModifierKeys.Control) &&
                !readingResources && !ToastHud.IsVisible, "offline_refresh_shortcuts_are_inert");
        }
        finally
        {
            if (CommandLayer.IsVisible) CloseCommandPalette();
            CommandSearch.ClearValue(TextBox.CaretBrushProperty);
            FocusManager.SetFocusedElement(this, null);
            Keyboard.ClearFocus();
            (state.Theme, Width, Height, page, routineGroup, routineQuery) = original;
            ApplyTheme(state.Theme);
            RenderPage();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }
    }

    private sealed class LivePageFixture : IGameAccountAdapter
    {
        internal readonly GameSaveDescriptor Save = new(new("fixture", "1", "test", "3"), 1, "离线角色", 40);
        public bool Available => true;
        public string DisplayName => "离线示例";
        public Task<GameAccountIdentity> LoginAsync(CancellationToken token) => Task.FromResult(new GameAccountIdentity("fixture", "1", "离线示例"));
        public Task<IReadOnlyList<GameSaveDescriptor>> GetSavesAsync(GameAccountIdentity account, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<GameSaveDescriptor>>([Save]);
        public Task<GameSaveDescriptor> SelectSaveAsync(GameAccountIdentity account, GameSaveKey save, CancellationToken token) => Task.FromResult(Save);
        public Task<GameAccountReadback?> RefreshAsync(GameAccountIdentity account, CancellationToken token) => throw new NotSupportedException();
        public Task LogoutAsync(CancellationToken token) => Task.CompletedTask;
    }

    private void CheckHistoryFilter(DungeonExecutionRecord seed,Action<bool,string> require)
    {
        var first=new GameSaveKey("fixture","account-A","zone","4");
        var second=first with {AccountId="account-B"};
        var a=QuestReceipt.Scope(first);var b=QuestReceipt.Scope(second);
        var primary=seed with { BatchId=Guid.NewGuid(),Name="甲档任务",QuestScope=a };
        var oldQuick=seed with {BatchId=Guid.NewGuid(),Name="乙档快捷任务",QuickSource=new(Guid.NewGuid(),1,b)};
        var conflict=primary with {BatchId=Guid.NewGuid(),Name="归属冲突",QuickSource=oldQuick.QuickSource};
        var slot=new GameSaveDescriptor(first,4,"示例",60);
        var account=AccountState with { Phase=AccountSessionPhase.SaveSelected,SelectedSave=slot,Saves=[slot] };
        var options=HistoryOptions([primary,oldQuick,conflict,seed],1,account);
        require(options.Single(x=>x.Key==a) is {Count:1,Label:"当前存档 · 槽位 4"} &&
            options.Single(x=>x.Key==b).Count==1 && options.Single(x=>x.Key==UntaggedHistory).Count==3 &&
            options[0].Count==5,"history_groups_by_full_save_not_slot_number");
        require(options.Single(x=>x.Key==b).Label.StartsWith("历史组 ") &&
            !options.Single(x=>x.Key==b).Label.Contains("槽位"),"history_offline_group_never_guesses_a_slot");
        require(HistoryKey(primary with {QuestScope="invalid"})==UntaggedHistory &&
            HistoryKey(primary with {QuestScope=null})==UntaggedHistory,"history_untrusted_legacy_scope_not_guessed");
        foreach(var row in new[]{primary,oldQuick,conflict})ExecutionJournal.Write(row);
        string file=Path.Combine(store.DirectoryPath,"execution-runs.json");
        var before=File.ReadAllBytes(file);
        Go("history");UpdateLayout();
        var picker=Descendants<ComboBox>(PageHost).Single(c=>AutomationProperties.GetName(c)=="按游戏存档筛选运行记录");
        string Choose(string key)
        {
            picker.SelectedItem=picker.Items.Cast<HistoryOption>().Single(x=>x.Key==key);
            UpdateLayout();
            return string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text));
        }
        string text=Choose(a);
        require(text.Contains("甲档任务") && !text.Contains("乙档快捷任务") && !text.Contains("归属冲突") &&
            !text.Contains(a) && !text.Contains("account-A"),"history_current_save_isolated_no_identifiers");
        CaptureVisual(this,Path.Combine(captureDirectory!,"history-filter.png"));
        text=Choose(b);
        require(!text.Contains("甲档任务") && text.Contains("乙档快捷任务"),"history_old_quick_scope_supported");
        text=Choose(UntaggedHistory);
        require(text.Contains("归属冲突") && text.Contains("材料方案") && !text.Contains("乙档快捷任务") &&
            text.Contains("此记录未保存掉落明细"),"history_standalone_and_unknown_retained");
        text=Choose(AllHistory);
        require(text.Contains("甲档任务") && text.Contains("乙档快捷任务") && text.Contains("材料方案") &&
            before.SequenceEqual(File.ReadAllBytes(file)),"history_filter_does_not_rewrite_records");
    }

    private void CheckCapacityAndHidden(Action<bool,string> require)
    {
        var original=(Plan.Tasks,selectedTask,page,planFacet,dailyQuery,onlyEnabled,dirty);
        var profile=state.ActiveProfile;
        int savedCount=profile.Plans.Count;
        try
        {
            var active=catalog.Task("RCP-002").Create();
            var hidden=catalog.Task("RCP-003").Create();
            var inactive=catalog.Task("RCP-010").Create();
            active.Enabled=hidden.Enabled=inactive.Enabled=true;
            Plan.Tasks=[active,hidden,inactive];
            selectedTask=active;dailyQuery=TaskLabel(active);onlyEnabled=false;planFacet="全部";
            Go("daily");UpdateLayout();
            require(planFilterHint!.IsVisible && planFilterHint.Text.Contains("当前显示 1 项") &&
                planFilterHint.Text.Contains("隐藏的 1 项") && SelectedPlanCount==2,"plan_counts_hidden_not_archived");
            CaptureVisual(this,Path.Combine(captureDirectory!,"plan-filter.png"));
            dailyQuery="__no_match__";RefreshTasks();
            require(planFilterHint.Text.Contains("隐藏的 2 项") && !selectVisible!.IsEnabled &&
                Plan.Tasks.All(t=>t.Enabled),"plan_empty_filter_leaves_all_selected");
            dailyQuery="";RefreshTasks();UpdateLayout();
            require(planFilterHint.Visibility==Visibility.Collapsed && SelectedPlanCount==2,"plan_hidden_warning_resets");
            rowSummaries[hidden.InstanceId].RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Right)
                {RoutedEvent=Mouse.MouseUpEvent});
            require(activeBatchMenu is {IsOpen:true} && activeBatchMenu.Items.OfType<MenuItem>().First().Header is "删除已勾选任务（2 项）" &&
                active.Enabled && hidden.Enabled && inactive.Enabled && selectedTask==active,
                "right_click_two_checked_rows_retains_selection_and_excludes_archived");
            activeBatchMenu!.IsOpen=false;
            var copyButton=Descendants<Button>(PageHost).Single(b=>Equals(b.Content,"复制"));
            while(Plan.Tasks.Count<499)Plan.Tasks.Add(active.Copy());
            require(TaskCapacityReason(1)==null && TaskCapacityReason(2)?.Contains("还可加入 1 项")==true,
                "range_join_reserves_all_slots_or_none");
            Plan.Tasks.Add(hidden.Copy());
            int checks=0;
            void Full(Action action,string limit)=>WithAutoDialog(action,"知道了",dialog=>
                require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains(limit)),"capacity_message_"+limit+"_"+checks++));
            Full(()=>AddToCurrentPlan(active.Copy()),"500 项");
            Full(()=>copyButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)),"500 项");
            require(Plan.Tasks.Count==500 && selectedTask==active,"task_limit_preserves_selection_and_rows");
            while(profile.Plans.Count<100)profile.Plans.Add(new RoutinePlan());
            Full(()=>CreatePlan(false),"100 个方案");
            Full(()=>CreatePlan(true),"100 个方案");
            Full(ImportPlan,"100 个方案");
            Full(()=>ImportTemplate(false),"100 个方案");
            require(profile.Plans.Count==100 && Plan.Tasks.Count==500,"plan_limit_never_creates_or_overwrites");
        }
        finally
        {
            profile.Plans.RemoveRange(savedCount,profile.Plans.Count-savedCount);
            (Plan.Tasks,selectedTask,page,planFacet,dailyQuery,onlyEnabled,dirty)=original;
            RenderPage();UpdateLayout();
        }
    }

    private void CheckPlanCorrections(Action<bool,string> require)
    {
        var old=(Plan.Tasks,selectedTask,page,planFacet,dailyQuery,onlyEnabled,dirty);
        try
        {
            var dice=catalog.Task("RCP-008").Create();
            DailyExecutionCatalog.NewAdventure(dice);
            var other=catalog.Task("RCP-002").Create();other.Enabled=false;
            Plan.Tasks=[other,dice];
            page="daily";planFacet="全部";dailyQuery="";onlyEnabled=false;selectedTask=null;
            RenderPage();UpdateLayout();
            selectVisible!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            require(other.Enabled && !dice.Enabled && !dice.Daily.AllowItems && Equals(selectVisible.Content,"取消全选"),
                "select_all_keeps_dice_disabled_without_blocking_others");
            selectVisible!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            require(!other.Enabled && !dice.Enabled,"deselect_all_still_works_around_unapproved_dice");
            // Represent a previously saved, enabled task without a grant. Checking must not rewrite it.
            dice.Enabled=true;
            var second=dice.Copy();Plan.Tasks.Add(second);
            dailyQuery="__nothing_visible__";onlyEnabled=true;RefreshTasks();
            WithAutoDialog(()=>CheckPlan(this,new RoutedEventArgs()),null,dialog=>{
                var targets=Descendants<Button>(dialog).Where(b=>Equals(b.Content,"定位")).ToArray();
                require(targets.Length==2 && Descendants<TextBlock>(dialog).Count(t=>t.Text.Contains("允许消耗背包中的骰子"))==2,
                    "check_plan_reports_all_enabled_dice_rows_despite_filters");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"plan-repair.png"));
                targets[1].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            });
            UpdateLayout();
            require(ReferenceEquals(selectedTask,second) && VisibleTasks().Count()==3 && dice.Enabled && second.Enabled &&
                !second.Daily.AllowItems && !other.Enabled,"check_plan_locates_exact_row_without_changing_selection");
            var use=Descendants<CheckBox>(PageHost).Single(b=>Equals(b.Content,"允许消耗背包中的骰子"));
            use.IsChecked=true;use.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            require(second.Daily.AllowItems && second.Enabled && DailyExecutionCatalog.Blocker(second)==null,
                "corrected_dice_row_keeps_selection");
            use.IsChecked=false;use.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            require(!second.Daily.AllowItems && !second.Enabled && dice.Enabled,"revoked_dice_permission_deselects_only_edited_row");
        }
        finally
        {
            (Plan.Tasks,selectedTask,page,planFacet,dailyQuery,onlyEnabled,dirty)=old;
            RenderPage();UpdateLayout();
        }
    }

    private void CheckPetTeamEditor(GameResourceContext context, Action<bool,string> require)
    {
        var examples=new DailyPetRoster([new("private-B","小白虎",39),new("private-A","小白虎",39),new("other","小白虎",45)],
            "game",["private-A","other","private-B"]);
        var options=PetChoices(examples);
        require(options.Select(x=>x.EntityId).SequenceEqual(examples.Pets.Select(x=>x.EntityId)) &&
            options[0].Label.Contains("同名 2") && options[1].Label.Contains("同名 1") &&
            options[1].Label.Contains("阵容 1") && !options.Any(x=>x.Label.Contains("private-")) &&
            options[2].Label==examples.Pets[2].ToString(),"pet_duplicates_display_separately_keep_original_order");
        require(options.Reverse().SequenceEqual(PetChoices(examples with {Pets=examples.Pets.Reverse().ToArray()})),
            "pet_duplicate_labels_stable_on_reorder");
        var saved=(dailyPetRoster,dailyPetsContext);
        var task=catalog.Task("RCP-003").Create();
        var roster=new DailyPetRoster([new("a","鼠仔",35),new("b","咕咕兔",50),new("c","小白虎",39),new("d","火灵",41)],
            "game",["c","b","a"]);
        try
        {
            dailyPetRoster=null;dailyPetsContext=null;
            require(CheckDailyTeam(task),"pet_quick_start_can_read_formation_without_opening_editor");
            dailyPetRoster=roster; dailyPetsContext=context;
            int reads=0;
            var fresh=roster with {Team=["d","b","a"]};
            Task<DailyPetRoster> Read(CancellationToken token)=>++reads switch
            {
                2=>Task.FromException<DailyPetRoster>(new IOException("synthetic read error")),
                _=>Task.FromResult(fresh)
            };
            for(int attempt=1;attempt<=2;attempt++)
            {
                var refresh=new AppDialog(this,"刷新阵容",700);
                BuildDailyOptions(refresh.Body,task,()=>{},Read);
                refresh.AddAction("取消",DialogChoice.Cancel);
                WithAutoDialog(()=>refresh.ShowDialog(),"取消",view=>{
                    var slots=Descendants<ComboBox>(view).Where(x=>x.SelectedValuePath=="EntityId").ToArray();
                    if(attempt==2)
                    {
                        require(reads==2 && CurrentRoster==null && slots.All(s=>s.SelectedItem==null),
                            "pet_reopen_failed_read_discards_old_list");
                        Descendants<Button>(view).Single(b=>Equals(b.Content,"读取宠物列表"))
                            .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    }
                    require(reads==(attempt==1?1:3) && slots.Select(s=>s.SelectedValue as string).SequenceEqual(fresh.Team) &&
                        task.Daily.PetTeam.All(string.IsNullOrEmpty),"pet_reopen_or_retry_reads_same_save_"+attempt);
                });
            }
            dailyPetRoster=roster; dailyPetsContext=context;
            var dialog=new AppDialog(this,"斗宠大会 · 阵容核对",700);
            BuildDailyOptions(dialog.Body,task,()=>{});
            dialog.AddAction("取消",DialogChoice.Cancel);
            WithAutoDialog(()=>dialog.ShowDialog(),"取消",view=>
            {
                var slots=Descendants<ComboBox>(view).Where(x=>x.SelectedValuePath=="EntityId").ToArray();
                var follow=Descendants<CheckBox>(view).Single(x=>Equals(x.Content,"跟随游戏内斗宠阵容"));
                void Toggle(bool value)
                {
                    follow.IsChecked=value;
                    follow.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    view.UpdateLayout();
                }
                require(slots.Length==3 && slots.Select(s=>s.SelectedValue as string).SequenceEqual(roster.Team) &&
                    slots.All(s=>!s.IsEnabled) && task.Daily.PetTeam.All(string.IsNullOrEmpty),"pet_auto_preview_keeps_game_order_without_pinning");
                CaptureVisual(view,Path.Combine(captureDirectory!,"pet-arena-follow.png"));
                Toggle(false);
                require(slots.All(s=>s.IsEnabled) && task.Daily.PetTeam.SequenceEqual(roster.Team),"pet_manual_starts_with_visible_pets");
                slots[0].SelectedValue="a";
                require(HasInputErrors(task),"pet_manual_duplicate_blocked");
                slots[0].SelectedValue="d";
                require(!HasInputErrors(task) && task.Daily.PetTeam.SequenceEqual(new[]{"d","b","a"}) &&
                    CheckDailyTeam(task),"pet_manual_retains_override_order");
                Toggle(true);
                require(task.Daily.PetTeam.All(string.IsNullOrEmpty) && slots.Select(s=>s.SelectedValue as string).SequenceEqual(roster.Team),
                    "pet_return_to_auto_restores_game_order");
                dailyPetsContext=context with { Epoch=context.Epoch+1 };
                require(CurrentRoster is null,"pet_cached_layout_must_match_active_save_and_session");
                Toggle(false);
                require(HasInputErrors(task) && slots.All(s=>s.SelectedItem==null),"pet_empty_manual_never_silently_runs_auto");
                Toggle(true);
                require(!HasInputErrors(task),"pet_auto_clears_manual_error");
            });
        }
        finally
        {
            (dailyPetRoster,dailyPetsContext)=saved;
            inputErrors.RemoveWhere(k=>k.StartsWith(task.InstanceId+".",StringComparison.Ordinal));
        }
    }

    private async Task CheckLivePagesAsync(Action<bool, string> require)
    {
        var original = accountSession;
        var originalSize = (Width, Height);
        var originalFooter = FooterStatus.Text;
        var fixture = new LivePageFixture();
        using var session = new AccountSessionCoordinator(fixture);
        string[] Labels()
        {
            RefreshAccountIndicators();
            UpdateLayout();
            return Descendants<TextBlock>(PageHost).Where(t => t.IsVisible).Select(t => t.Text).ToArray();
        }
        bool RefreshDisabled() => !Descendants<Button>(PageHost).Single(b => Equals(b.Content, "刷新状态")).IsEnabled;
        try
        {
            routineGroup = "次数重置";
            Go("routine");
            var offline = Labels();
            require(offline.Contains("时光之舟 · 实时状态") && offline.Contains("未连接") && RefreshDisabled(),
                "time_boat_offline_hero_and_disabled_refresh");
            var login = Descendants<Button>(PageHost).Single(b => Equals(b.Content, "前往登录"));
            require(login.IsVisible && login.IsEnabled, "time_boat_offline_login_visible");
            Capture(Path.Combine(captureDirectory!, "time-boat-offline.png"));
            login.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            require(page == "account", "time_boat_login_navigates_to_account");
            Go("routine");
            await session.LoginAsync();
            await session.SelectSaveAsync(fixture.Save.Key);
            accountSession = session;
            var context = AccountState.ResourceContext!;
            CheckPetTeamEditor(context,require);
            FooterStatus.Text = "游戏未连接";
            RefreshAccountIndicators();
            require(FooterStatus.Text == "已进入存档", "footer_shows_selected_save_after_authentication");
            FooterStatus.Text = "有未保存的修改";
            RefreshAccountIndicators();
            require(FooterStatus.Text == "有未保存的修改", "balance_refresh_preserves_footer_notice");
            FooterStatus.Text = ConnectionStatusText();
            require(Labels().Contains("待核实") && IsResourceSnapshotStale(), "time_boat_unverified_without_response");
            loadingBoat = true;
            require(Labels().Contains("同步中"), "time_boat_loading");
            loadingBoat = false;
            var rules = catalog.Buttons.Where(b => FeatureOrganization.Locate(b).Group == "次数重置")
                .Select(b => TimeBoatReset.For(b.Id)).ToArray();
            var now = DateTimeOffset.UtcNow;
            FooterStatus.Text = "离线示例 · 当前存档进度";
            var originalInventory = (inventoryContext, inventoryReadback);
            inventoryContext = context;
            inventoryReadback = new(context.Save, now, null, null, Souls:135)
                { BalanceObservedAt=now.AddSeconds(-1), Stamina=49, Points=0 };
            RefreshResourceIndicators();
            require(SoulValue.Text=="135" && StaminaValue.Text=="49" && PointValue.Text=="0" &&
                SaveCaption(context.Save.SaveId)==$"存档槽位 {fixture.Save.Slot}" &&
                !SaveCaption("unknown-key").Contains("unknown-key"), "inventory_balance_and_display_slot_from_confirmed_save");
            var usable = new GameInventoryItem(110000003,"测试道具","道具",1,"",null,new Dictionary<string,double>(),
                Guid.NewGuid().ToString("N"), Locked:false);
            var initialError=inventoryError;
            var needRefresh=inventoryRefreshNeeded;
            Button UseButton()
            {
                var detail=new StackPanel();
                ShowInventoryItemDetails(detail,usable,false);
                return detail.Children.OfType<Button>().Single(b=>Equals(b.Content,"使用…"));
            }
            inventoryRefreshNeeded=false;
            inventoryError=null;
            inventoryReadback=inventoryReadback with {Items=new(5,1,[usable])};
            require(UseButton().IsEnabled,"valid_inventory_action_is_enabled");
            var beforeCraft = inventoryReadback;
            foreach (var recipeId in new uint[] {119310001,419000001})
            {
                var recipe = CraftingRecipeCatalog.Recipes.Single(r=>r.Id==recipeId);
                var selection = new CraftingSelection();
                bool treasure = recipe.Kind=="treasure";
                if (treasure) selection.TreasureFor(recipeId).TargetElements.Add(1);
                else selection.TargetsFor(recipe.ResultItemId)["phyDef"]="45";
                var materials = new List<GameInventoryItem>();
                if (treasure)
                    foreach (var material in recipe.Variants[0].Requirements)
                        for (int k=0;k<material.Quantity;k++)
                            materials.Add(new(material.ItemId,material.Name,"装备",1,"",0,new Dictionary<string,double>(),
                                Locked:false,InstanceToken:Guid.NewGuid().ToString("N")));
                var ticket = new CraftTicket(Guid.NewGuid().ToString("N"),materials.Select(i=>i.InstanceToken!).ToArray());
                foreach (var guard in new[]{false,true})
                {
                    inventoryReadback = new(context.Save,now,new(40,0,[]),new(40,materials.Count,materials),guard,10000000,
                        CraftKeys:new Dictionary<string,CraftTicket>{{recipeId+"-0",ticket}},PasswordRequired:guard)
                        {CraftAndExchangeAvailable=guard};
                    WithAutoDialog(()=>RunCraftAsync(recipe,selection,inventoryReadback).GetAwaiter().GetResult(),"取消",dialog=>
                    {
                        var dispose=Descendants<CheckBox>(dialog).Single(c=>c.Content?.ToString()?.StartsWith("自动")==true);
                        require(dispose.IsChecked==false && dispose.IsEnabled==!guard &&
                            Descendants<Button>(dialog).Single(b=>Equals(b.Content,"确认制作")).IsEnabled &&
                            Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("二级密码保护生效中"))==guard,
                            $"craft_dialog_separates_disposal_{recipeId}_{guard}");
                    });
                }
            }
            inventoryReadback=beforeCraft;
            inventoryError="刷新失败";
            require(UseButton() is {IsEnabled:false,ToolTip:not null} && !CanUseBagItem(usable),
                "failed_inventory_read_disables_detail_and_context_actions");
            inventoryError=null;
            inventoryReadback=inventoryReadback with {Items=new(5,1,[usable with {}])};
            require(!UseButton().IsEnabled,"old_row_cannot_use_reissued_inventory_action");
            inventoryError=initialError;
            inventoryRefreshNeeded=needRefresh;
            (inventoryContext, inventoryReadback) = originalInventory;
            session.TryUpdateResources(context, new Dictionary<string, ResourceObservation>
                { ["souls"] = new(125, now), ["points"] = new(6, now), ["stamina"] = new(50, now) });
            lastResourceAttempt = now;
            require(ResourceSyncCoolingDown(now.AddSeconds(59)) && !ResourceSyncCoolingDown(now.AddSeconds(60)),
                "resource_success_cooldown_sixty_seconds");
            resourceAttemptFailed = true;
            require(ResourceSyncCoolingDown(now.AddSeconds(119)) && !ResourceSyncCoolingDown(now.AddSeconds(120)),
                "resource_failure_cooldown_two_minutes");
            resourceAttemptFailed = false;
            var boat = new TimeBoatStatus(true, 5, 4, 1, 3, [rules.MinBy(r => r.ResetId)!.ResetId], 40, now.ToUnixTimeMilliseconds());
            timeBoatStatus = boat with { Open = false, Weekday = 2 };
            require(Labels().Count(t => t == "今日未开放") == rules.Length + 1, "time_boat_closed_overrides_every_card");
            timeBoatStatus = boat with { Used = 4, Remaining = 0, ResetIds = rules.Take(4).Select(r => r.ResetId).ToArray() };
            var exhausted = Labels();
            require(exhausted.Contains("今日已用完") && exhausted.Contains("次数已用完") && exhausted.Count(t => t == "今日已重置") == 4,
                "time_boat_exhausted_preserves_reset_ids");
            timeBoatStatus = boat;
            var open = Labels();
            require(open.Contains("剩余 3 / 4 次") && open.Contains("今日已重置") && open.Contains("需 Lv.80") &&
                open.Count(t => t == "可重置") == rules.Count(r => r.MinLevel <= boat.PlayerLevel) - 1 &&
                Descendants<Button>(PageHost).Count(b => Equals(b.Content, "配置并加入")) == rules.Length,
                "time_boat_open_uses_embedded_levels_and_keeps_actions");
            require(!Descendants<Button>(PageHost).Any(b => b.IsVisible && Equals(b.Content, "前往登录")) &&
                new[] { SoulValue, StaminaValue, PointValue }.All(r => r.Foreground == Resource<Brush>("AccentBrush")),
                "live_balances_accent_and_login_hidden");
            Capture(Path.Combine(captureDirectory!, "time-boat-live.png"));

            Go("events");
            UpdateLayout();
            var trials = Descendants<TextBox>(PageHost).Single(t => AutomationProperties.GetName(t) == "极乐试炼次数");
            trials.Text = "4";
            CurrentEventLiveStatus[] rows =
            [
                new("371299709", "available", "今日剩余 3/3", "圣诞跑酷免费次数。", 3, 3, false),
                new("372070188", "completed", "目标剩余 0/8", "已完成前 8 关。", 0, 8, true),
                new("372263364", "available", "本周剩余 5/5", "极乐试炼每周可获得 5 次免费奖励。", 5, 5, false),
                new("RCP-014", "unknown", "状态未核实", "未读取到可核实的存档记录。", null, 3, false),
                new("BTN-370062323", "active", "双倍加成生效中", "存档中有尚未到期的周末加成。", null, null, true),
                new("EVENT-1465", "completed", "今日已签到", "累计签到 2 天，目标 10 天。", 8, 10, true, 2),
                new("EVENT-1468", "closed", "礼包未开放", "当前不在圣诞奇遇活动时间内。", null, 1, false)
            ];
            currentEventsStatus = rows.ToDictionary(r => r.Id);
            eventsSyncedAt = RoutineNow.At.ToLocalTime();
            var live = Labels();
            var visibleSpecs = CurrentEvents.Where(s=>s.IncludeInBatch).ToList();
            var visibleRows = visibleSpecs.Select(spec => rows.Single(r => r.Id == (spec.DefinitionId ?? spec.ControlId!.Value.ToString()))).ToArray();
            require(RefreshDisabled() && live.Any(t => t.Contains($"已同步当期活动进度（{eventsSyncedAt:HH:mm:ss}）")) &&
                trials.Text == "4" && visibleSpecs.Count == 6 && visibleSpecs.All(s => s.Id != "moyuan"),
                "events_refresh_preserves_inputs_and_capture_guard");
            require(visibleSpecs.Zip(visibleRows).All(pair => Descendants<WrapPanel>(PageHost).Any(panel =>
                Descendants<TextBlock>(panel).Select(t => t.Text).SequenceEqual([pair.First.Badge, pair.Second.Badge]))) &&
                visibleRows.All(r => live.Any(text=>text.Split('\n').Contains(r.Detail))), "visible_event_cards_pair_static_and_live_badges_with_details");
            Capture(Path.Combine(captureDirectory!, "current-events-live.png"));
            var weekend = rows.Single(r => r.Id == "BTN-370062323");
            var weekendTask = FeatureOrganization.CreateAction(catalog.Button(weekend.Id));
            weekendTask.Enabled = true;
            var partialBuff = weekend with { State="unknown", Badge="部分加成生效", Completed=false,
                Detail="仅核实灵魂加成，掉宝率与经验待核对。", ClaimBlocked=true };
            currentEventsStatus = rows.ToDictionary(r=>r.Id, r=>r.Id==weekend.Id ? partialBuff : r);
            require(Labels().Contains(partialBuff.Detail) && WeekendClaimBlocker(weekendTask)==partialBuff.Detail &&
                Descendants<Button>(PageHost).Any(b=>Equals(b.Content,"一键领取") && Equals(b.ToolTip,partialBuff.Detail)) &&
                CurrentPlanBlocker(new RoutinePlan {Tasks=[weekendTask]})==null,
                "weekend_partial_effect_blocks_only_manual_claim");
            currentEventsStatus = rows.ToDictionary(r=>r.Id, r=>r.Id==weekend.Id ? partialBuff with {ClaimBlocked=false} : r);
            require(WeekendClaimBlocker(weekendTask)==null, "weekend_gate_uses_structured_flag_not_label");
            var savedMoment = testMoment;
            var observed = RoutineNow;
            var savedResources = resourceReadback;
            try
            {
                void ObserveWeekend(CurrentEventLiveStatus row)
                {
                    currentEventsStatus = rows.ToDictionary(r => r.Id, r => r.Id == weekend.Id ? row : r);
                    eventsSyncedAt = RoutineNow.At.ToLocalTime();
                }
                ObserveWeekend(weekend with {RefreshAfterMs = 7_200_000});
                testMoment = observed with {At = observed.At.AddMinutes(120).AddMilliseconds(-1)};
                require(!WeekendRefreshDue && !BeginEventRead(false) && WeekendClaimBlocker(weekendTask) == weekend.Detail,
                    "weekend_active_until_final_millisecond");
                testMoment = observed with {At = observed.At.AddMinutes(120)};
                require(WeekendRefreshDue && WeekendClaimBlocker(weekendTask) == WeekendPending.Detail &&
                    Badges.Resolve(weekendTask)?.Text == WeekendPending.Badge,
                    "weekend_click_and_badge_expire_before_next_tick");
                RefreshRotation();
                require(Labels().Contains(WeekendPending.Detail) && !Labels().Contains(weekend.Detail) &&
                    trials.Text == "4" && BeginEventRead(false), "weekend_same_rotation_rereads_preserving_inputs");
                // A failed lookup leaves the pending row. Neither a new balance
                // nor another timer tick can restore the previous block or claim.
                testMoment = observed with {At = observed.At.AddMinutes(130)};
                resourceReadback = new(context.Save, RoutineNow.At, new Dictionary<string,ResourceObservation>(), []);
                RefreshRotation();
                require(!WeekendRefreshDue && WeekendClaimBlocker(weekendTask) == WeekendPending.Detail &&
                    Labels().Contains("今日已签到") && BeginEventRead(true), "weekend_failed_read_stays_pending_without_poll_loop");
                ObserveWeekend(weekend with { State="unknown", Badge="加成已过期", Detail="以游戏内为准。", Completed=false });
                require(!WeekendRefreshDue && Labels().Contains("加成已过期") && WeekendClaimBlocker(weekendTask)==null,
                    "weekend_confirmed_expiry_allows_normal_server_precheck");
                ObserveWeekend(partialBuff with {RefreshAfterMs=5_000});
                testMoment = observed with {At = RoutineNow.At.AddSeconds(5)};
                require(WeekendRefreshDue && WeekendClaimBlocker(weekendTask)==WeekendPending.Detail &&
                    CurrentPlanBlocker(new RoutinePlan {Tasks=[weekendTask]})==null,
                    "weekend_partial_effect_uses_remaining_time_not_two_new_hours");
                ObserveWeekend(weekend);
                testMoment = observed with {At = RoutineNow.At.AddMinutes(130)};
                require(WeekendRefreshDue && WeekendClaimBlocker(weekendTask)!=weekend.Detail,
                    "weekend_older_snapshot_without_timer_expires");
            }
            finally
            {
                testMoment = savedMoment;
                resourceReadback = savedResources;
                eventsSyncedAt = observed.At.ToLocalTime();
                RefreshRotation();
            }
            currentEventsStatus = rows.ToDictionary(r=>r.Id);
            Labels();
            ApplyTheme("dark");
            Width = MinWidth;
            Height = MinHeight;
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var badges = Descendants<WrapPanel>(PageHost).Where(panel =>
                panel.Children.Count == 2 && panel.Children[1] is Border { Child: TextBlock badge } &&
                visibleRows.Any(r => r.Badge == badge.Text)).ToArray();
            require(badges.Length == visibleRows.Length && badges.All(panel => panel.Children.OfType<Border>().All(pill =>
                pill.TranslatePoint(new Point(pill.ActualWidth, 0), panel).X <= panel.ActualWidth + 1)),
                "compact_event_badges_fit_header");
            Capture(Path.Combine(captureDirectory!, "current-events-live-compact-dark.png"));
            JumpToGuide();
            UpdateLayout();
            require(Descendants<Button>(PageHost).Any(b=>Equals(b.Content,"限时商城") && b.IsVisible) &&
                Descendants<Border>(PageHost).Count(b=>b.Tag is GuideEntry && b.IsVisible)==7,
                "compact_guide_available");
            Capture(Path.Combine(captureDirectory!, "event-guide-compact-dark.png"));
            switchEventSection?.Invoke(false);
            UpdateLayout();
            currentEventsStatus = new Dictionary<string, CurrentEventLiveStatus>
            {
                ["371299709"] = new("371299709", "closed", "活动已结束", "本期圣诞活动已截止。", null, 3, false),
                ["EVENT-1468"] = new("EVENT-1468", "completed", "已领取", "已领取本期礼包。", 0, 1, true)
            };
            Labels();
            var ordered = Descendants<Border>(PageHost).Where(b => b.Tag is CurrentEventSpec)
                .OrderBy(Grid.GetRow).ThenBy(Grid.GetColumn).ToArray();
            require(ordered[^1].Tag is CurrentEventSpec { Id: "christmas" } && ordered[^1].Opacity == 0.78 &&
                ordered.SkipLast(1).All(b => b.Opacity == 1) && trials.Text == "4",
                "closed_event_moves_last_and_preserves_edits");
            ordered[^1].BringIntoView();
            UpdateLayout();
            Capture(Path.Combine(captureDirectory!, "current-events-closed-compact-dark.png"));
            int before = Plan.Tasks.Count;
            bool savedDirty = dirty;
            var batch = Descendants<Button>(PageHost).Single(b => Equals(b.Content, "批量加入免费活动"));
            batch.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            var added = Plan.Tasks.Skip(before).ToList();
            require(!batch.IsEnabled && added.Count == visibleSpecs.Count - 2 && added[0].Settings.RepeatCount == 4 &&
                added.All(t=>t.DefinitionId!="EVENT-1468") && FooterStatus.Text.Contains("已完成或已领取") &&
                added.All(t => DungeonExecutionCatalog.Find(t)?.ControlId != 371299709) &&
                FooterStatus.Text.Contains("已自动跳过 1 项已关闭活动"), "event_batch_skips_closed_and_claimed");
            Plan.Tasks.RemoveRange(before, added.Count);
            dirty = savedDirty;
            RefreshFooter();
            currentEventsStatus = rows.ToDictionary(row => row.Id, row => row with
                { State = "closed", Badge = "已关闭", Completed = false, Remaining = null });
            Labels();
            require(!batch.IsEnabled, "event_batch_disabled_when_all_closed");
            currentEventsStatus = rows.ToDictionary(row => row.Id);
            Labels();
            require(batch.IsEnabled && ordered[^1].Opacity == 1 && Grid.GetRow(ordered[^1]) == 0 &&
                Grid.GetColumn(ordered[^1]) == 0, "event_refresh_restores_catalog_position");

            var savedDraft=state.ActiveProfile.FarmingDraft;
            var savedCatalog=catalogDungeon;
            try
            {
                catalogDungeon=null;
                var profile=state.ActiveProfile;
                profile.FarmingDraft=null;
                Go("farming");
                UpdateLayout();
                require(profile.FarmingDraft is {Enabled:false} && materialStartButton is {IsEnabled:true},
                    "new_unchecked_farming_draft_launches_independently");
                var issueDraft=QuickStage.Mainline(catalog).Single(s=>s.Map.MapId==66).TaskFor(1,true,3000,1);
                issueDraft.Enabled=false;
                issueDraft.Settings.RepeatMode="manual";
                profile.FarmingDraft=issueDraft;
                RenderPage(); UpdateLayout();
                require(materialStartButton is {IsEnabled:true} &&
                    CurrentPlanBlocker(new RoutinePlan {Tasks=[issueDraft]})=="请先勾选需要执行的任务。",
                    "map66_unchecked_draft_enabled_but_unchecked_plan_still_blocked");
                RefreshMaterialIndicators();
                var prepared=FarmingPlan(issueDraft).Tasks.Single();
                require(materialStartButton is {IsEnabled:true} && !issueDraft.Enabled && prepared.Enabled &&
                    prepared.InstanceId!=issueDraft.InstanceId && prepared.Dungeon?.StageId==372600066 &&
                    prepared.Settings.RepeatMode=="manual" && prepared.Settings.SettlementDelayMs==3000 &&
                    prepared.Settings.BetweenRoundsMs==1 && !prepared.Settings.DoNotClear &&
                    !prepared.Settings.AllowPointCurrency && !ReferenceEquals(prepared.Settings,issueDraft.Settings),
                    "farming_preflight_after_refresh_preserves_saved_draft_and_settings");
                var previousSnapshot=resourceReadback;
                resourceReadback=new GameResourceReadback(context.Save,DateTimeOffset.UtcNow,
                    new Dictionary<string,ResourceObservation>(),[])
                    {PlayerLevel=120,FreeItemSlots=10,PassedMapIds=new HashSet<int>(),IsOfficialSession=true};
                RefreshMaterialIndicators();
                require(materialStartButton is {IsEnabled:false} && materialStartButton.ToolTip?.ToString()?.Contains("通关")==true,
                    "farming_launch_reflects_known_missing_prerequisite");
                resourceReadback=resourceReadback with {PassedMapIds=MapEligibilityCatalog.Find(66)!.PrevIds.ToHashSet()};
                RefreshMaterialIndicators();
                require(materialStartButton is {IsEnabled:true} && !issueDraft.Enabled,
                    "farming_launch_recovers_after_verified_sync_without_enabling_saved_row");
                resourceReadback=previousSnapshot;
                int previousCount=issueDraft.Settings.RepeatCount;
                issueDraft.Settings.RepeatMode="fixed";
                var countField=NumberEditor(previousCount,issueDraft.InstanceId+".repeat",v=>issueDraft.Settings.RepeatCount=v,
                    maximum:10000,owner:issueDraft,trackDirty:false);
                countField.Children.OfType<TextBox>().Single().Text="10001";
                require(HasInputErrors(issueDraft) && issueDraft.Settings.RepeatCount==previousCount &&
                    CanChangeRepeat(issueDraft,2) && !HasInputErrors(issueDraft),
                    "manual_repeat_discards_invalid_hidden_count_only");
                issueDraft.Settings.RepeatMode="manual";
                issueDraft.Settings.SettlementDelayMs=0;
                RefreshMaterialIndicators();
                require(materialStartButton is {IsEnabled:false} &&
                    materialStartButton.ToolTip?.ToString()?.Contains("结算间隔")==true,
                    "unchecked_draft_cannot_bypass_invalid_timing");
            }
            finally
            {
                state.ActiveProfile.FarmingDraft=savedDraft;
                catalogDungeon=savedCatalog;
                Go("events"); UpdateLayout();
            }

            var idleSave = new OfficialGameConnectionDiagnostics(OfficialGameConnectionCode.SaveEntered,
                DateTimeOffset.UtcNow, true, 1, true, true);
            require(PreflightIdle(true,"idle",idleSave) &&
                !PreflightIdle(false,"idle",idleSave) &&
                !PreflightIdle(true,"idle",idleSave with { WorkerRunning=false }) &&
                !PreflightIdle(true,"idle",idleSave with { SelectedConfirmed=false }) &&
                !PreflightIdle(true,"idle",idleSave with { Code=OfficialGameConnectionCode.SessionEnded }) &&
                new[] { "entered", "trial-uncertain", "daily-uncertain" }.All(status=>!PreflightIdle(true,status,idleSave)),
                "clean_preflight_requires_same_connected_idle_save");

            // Verify lockout state shows global banner across all 6 core pages, disables farming start button,
            // never flashes warning during active execution, blocks closing during active writes, and clears on logout/re-login.
            materialTrialNeedsReconnect = true;
            var lockedLabels = Labels();
            require(lockedLabels.Any(t => t.Contains("同步并解锁")) &&
                Descendants<Button>(PageHost).Any(b => b.IsVisible && Equals(b.Content, "同步并解锁")) &&
                RecoveryBanner.Visibility == Visibility.Visible && Equals(RecoveryBannerAction.Content, "同步并解锁"),
                "events_lockout_surfaces_sync_and_unlock_action");
            bool bannerAcrossAllPages = true;
            foreach (var p in new[] { "farming", "daily", "routine", "inventory", "account", "events" })
            {
                Go(p);
                RefreshMaterialIndicators();
                UpdateLayout();
                bannerAcrossAllPages &= RecoveryBanner.Visibility == Visibility.Visible;
                if (p == "farming" && materialStartButton != null)
                    bannerAcrossAllPages &= !materialStartButton.IsEnabled;
            }
            require(bannerAcrossAllPages, "global_recovery_banner_and_farming_button_consistent_across_six_pages");
            materialTrialActive = true;
            RefreshMaterialIndicators();
            UpdateLayout();
            require(RecoveryBanner.Visibility == Visibility.Collapsed &&
                !Descendants<TextBlock>(PageHost).Any(t => t.IsVisible && t.Text.Contains("上次运行结果待核实")),
                "active_run_hides_stale_recovery_banner");
            materialTrialActive = false;
            inventoryOperationPending = true;
            var closeCheck = new System.ComponentModel.CancelEventArgs();
            OnClosing(this, closeCheck);
            inventoryOperationPending = false;
            stopBatch = stopCraft = stopExchange = false;
            require(closeCheck.Cancel, "window_close_blocked_during_active_inventory_write");
            await session.LogoutAsync();
            InvalidateResourceReadback();
            RefreshMaterialIndicators();
            require(!materialTrialNeedsReconnect && RecoveryBanner.Visibility == Visibility.Collapsed,
                "logout_or_relogin_clears_stale_reconnect_lock");
            await session.LoginAsync();
            await session.SelectSaveAsync(fixture.Save.Key);
            InvalidateResourceReadback();
            context = AccountState.ResourceContext!;
            session.TryUpdateResources(context, new Dictionary<string, ResourceObservation>
                { ["souls"] = new(125, now), ["points"] = new(6, now), ["stamina"] = new(50, now) });
            timeBoatStatus = boat;
            Go("routine");
            UpdateLayout();
            Capture(Path.Combine(captureDirectory!, "time-boat-live-compact-dark.png"));
            Go("events");
            (Width, Height) = originalSize;
            ApplyTheme(state.Theme);

            var values = new Dictionary<string, ResourceObservation> { ["souls"] = new(125, now), ["points"] = new(6, now) };
            session.TryUpdateResources(context, values);
            RefreshResourceIndicators();
            require(StaminaValue.Text == "—" && StaminaValue.Foreground == Resource<Brush>("DimBrush") &&
                PointValue.Foreground == Resource<Brush>("AccentBrush"), "resource_partial_read_dims_only_missing_balance");
            require(IsResourceSnapshotStale(), "resource_missing_balance_is_stale");
            values["stamina"] = new(50, now.AddMinutes(-3));
            session.TryUpdateResources(context, values);
            RefreshResourceIndicators();
            require(IsResourceSnapshotStale() && StaminaValue.Text == "50" && ResourcePill.ToolTip.ToString()!.Contains("已超过 2 分钟"),
                "resource_stale_hint_preserves_numeric_indicator");
            WithAutoDialog(ShowResourceDetails, "关闭", dialog =>
            {
                var search = Descendants<TextBox>(dialog).Single();
                search.Text = "试炼";
                values["stamina"] = new(78, now.AddSeconds(-25));
                session.TryUpdateResources(context, values);
                // The UI fixture fixes the campaign date. Keep quota day separate from
                // the real clock used to measure balance observation age.
                var quotaTime=RoutineNow.At;
                resourceReadback = new(context.Save, quotaTime, values, [new(2173, "极乐试炼", "活动", 5, 0, 5, "weekly", "quota:2173", true)]);
                RefreshResourceIndicators();
                dialog.UpdateLayout();
                var text = string.Join(" ", Descendants<TextBlock>(dialog).Select(t => t.Text));
                require(search.Text == "试炼" && text.Contains("体力值：78") && text.Contains("预计剩余 5 / 5") &&
                    text.Contains($"读取时间：{quotaTime.ToLocalTime():yyyy-MM-dd HH:mm:ss}") && !text.Contains("已过期") &&
                    !IsResourceSnapshotStale() && IsResourceSnapshotStale(TimeSpan.FromSeconds(15)),
                    "resource_dialog_updates_in_place_and_respects_post_run_age");
                CaptureVisual(dialog, Path.Combine(captureDirectory!, "resource-details-live.png"));
                var currentBoard=resourceReadback;
                resourceReadback=currentBoard with {ObservedAt=quotaTime.AddDays(-1)};
                require(IsResourceSnapshotStale(),"resource_previous_beijing_day_is_stale");
                resourceReadback=currentBoard;
            });
            await CheckQuotaBadgesAsync(require);
            session.TryClearSelectedSave(context);
            require(!Labels().Contains("今日已签到") && timeBoatStatus == null && currentEventsStatus == null &&
                resourceReadback == null && SoulValue.Text == "—" && !ResourceSyncCoolingDown(now),
                "save_change_clears_balances_cooldown_and_both_live_snapshots");
        }
        finally
        {
            accountSession = original;
            (Width, Height) = originalSize;
            ApplyTheme(state.Theme);
            FooterStatus.Text = originalFooter;
            loadingBoat = false;
            routineGroup = "普通任务";
            RefreshAccountIndicators();
        }
    }

    private void CheckRecipeTargetPicker(string id, int alternateGate, int defaultGate,
        string layout, Action<bool, string> require)
    {
        var original = resourceReadback!;
        var definition = catalog.Task(id);
        var card = Descendants<DockPanel>(PageHost).Single(p => p.Children.OfType<WrapPanel>().Any(h =>
            h.Children.OfType<TextBlock>().Any(t => t.Text == definition.Name)));
        var start = Descendants<Button>(card).Single(b => Equals(b.Content, "单独启动"));
        var configure = Descendants<Button>(card).Single(b => Equals(b.Content, "配置并加入"));
        var suffix = id + "_" + layout;
        void ReadGates(params int[] passed)
        {
            resourceReadback = original with { PlayerLevel = 80, FreeItemSlots = 12,
                PassedMapIds = passed.ToHashSet(), IsOfficialSession = true };
            RefreshMaterialIndicators();
        }
        try
        {
            ReadGates();
            require(!start.IsEnabled && configure.IsEnabled, "picker_all_locked_" + suffix);
            ReadGates(alternateGate);
            var draft = definition.Create();
            draft.Enabled = true;
            require(start.IsEnabled && configure.IsEnabled && draft.Values["target"] == 0 &&
                CurrentPlanBlocker(new RoutinePlan {Tasks=[draft]}) != null &&
                Descendants<TextBlock>(card).Any(t => t.Text == "可改选目标"),
                "picker_available_without_unlocking_default_plan_" + suffix);
            WithAutoDialog(() => start.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)),
                "取消", dialog =>
                {
                    var picker = Descendants<ComboBox>(dialog).Single(b => b.SelectedValuePath == "Index");
                    var run = Descendants<Button>(dialog).Single(b => Equals(b.Content, "单独启动"));
                    require(picker.SelectedValue is 0 && !run.IsEnabled && run.ToolTip != null,
                        "picker_keeps_default_selection_blocked_" + suffix);
                    picker.SelectedValue = 1;
                    var selected = draft.Copy();
                    selected.Values["target"] = 1;
                    require(picker.SelectedValue is 1 && run.IsEnabled && run.ToolTip == null &&
                        CurrentPlanBlocker(new RoutinePlan {Tasks=[selected]}) == null,
                        "picker_alternative_passes_same_preflight_" + suffix);
                    var join = Descendants<Button>(dialog).Single(b => Equals(b.Content, "加入执行方案"));
                    var number = Descendants<TextBox>(dialog).First(b => b.IsEnabled && !b.IsReadOnly && int.TryParse(b.Text,out _));
                    string value = number.Text;
                    number.Text = "";
                    require(!run.IsEnabled && !join.IsEnabled, "picker_invalid_number_disables_actions_" + suffix);
                    number.Text = value;
                    require(run.IsEnabled && join.IsEnabled, "picker_valid_number_restores_actions_" + suffix);
                    picker.SelectedValue = 0;
                    number.Text = "";
                    number.Text = value;
                    require(!run.IsEnabled && run.ToolTip != null && join.IsEnabled, "picker_rechecks_original_" + suffix);
                });
            ReadGates(defaultGate);
            require(start.IsEnabled && !Descendants<TextBlock>(card).Any(t => t.Text == "可改选目标"),
                "picker_default_available_after_sync_" + suffix);
            ReadGates();
            require(!start.IsEnabled && configure.IsEnabled, "picker_locks_again_after_sync_" + suffix);
        }
        finally
        {
            resourceReadback = original;
            RefreshMaterialIndicators();
        }
    }

    private async Task CheckQuotaBadgesAsync(Action<bool, string> require)
    {
        var profile = state.ActiveProfile;
        var original = (Plan.Tasks, selectedTask, profile.FarmingDraft, profile.QuickSlots, dirty, routineGroup,
            resourceReadback, currentEventsStatus, Width, Height, FooterStatus.Text);
        var snapshot = resourceReadback! with
        {
            PlayerLevel = 60, PassedMapIds = new HashSet<int> { 1, 46, 2002, 2014 }, FreeItemSlots = 3,
            Quotas =
            [
                new(2173, "极乐试炼", "活动", 4, 1, 5, "weekly", "quota:2173", true),
                new(1014, "圣诞跑酷", "活动", 3, 0, 3, "daily", "quota:1014"),
                new(2007, "螺旋地狱", "副本", 2, 3, 5, "daily", "quota:2007", true),
                new(2003, "福星", "副本", 1, 0, 1, "daily", "quota:2003"),
                new(2014, "绿蔓木牢", "副本", 0, 1, 1, "daily", "quota:2014", true),
                new(2132, "悲鸣冰川", "坐骑", 1, 2, 3, "daily", "quota:2001,2132", true),
                new(2119, "主题挑战", "主题", 2, 1, 3, "daily",
                    "quota:2068,2069,2070,2071,2072,2073,2074,2075,2076,2077,2078,2079,2116,2117,2118,2119", true)
            ],
            FeatureQuotas = new Dictionary<string, FeatureQuotaObservation>
            {
                ["arena"] = new(3, 10, "daily"), ["pet-arena"] = new(10, 10, "daily"),
                ["union-buff"] = new(0, 1, "daily"), ["zhu-xie"] = new(2, 8, "progress"),
                ["west-reward"] = new(0, 1, "weekly"), ["daily-quest"] = new(4, 6, "daily")
            }
        };
        var closed = new CurrentEventLiveStatus("372070188", "closed", "挑战期已结束",
            "本期挑战已截止，回放期限和结算安排见当期活动指南。", null, 8, false);
        var stages = QuickStage.SlotOptions(catalog);
        TaskInstance Stage(int id) => stages.First(s => s.Map.MapId == id).TaskFor(1, true);
        var weekly = Stage(2173);
        var locked = Stage(3);
        var christmas = Stage(1014);
        var challenge = Stage(0);
        bool Has(DependencyObject root, string label) =>
            Descendants<TextBlock>(root).Any(t => t.IsVisible && t.Text == label);
        bool Fits(FrameworkElement root)
        {
            root.UpdateLayout();
            var badges = Descendants<Border>(root).Where(b => b.IsVisible && b.Tag is BadgeInfo).ToArray();
            return badges.Length > 0 && badges.All(b =>
            {
                var parent = (FrameworkElement)VisualTreeHelper.GetParent(b);
                var origin = b.TranslatePoint(new Point(), parent);
                var label = (TextBlock)b.Child;
                return label.FontSize == 11 && label.ActualWidth > 0 && label.ActualHeight is > 0 and <= 20 &&
                    origin.X >= -1 && origin.Y >= -1 && origin.X + b.ActualWidth <= parent.ActualWidth + 1 &&
                    origin.Y + b.ActualHeight <= parent.ActualHeight + 1 &&
                    b.TranslatePoint(new Point(b.ActualWidth, 0), root).X <= root.ActualWidth + 1;
            });
        }
        bool Timing(FrameworkElement root, string name)
        {
            var editor = Descendants<TextBox>(root).Single(t => AutomationProperties.GetName(t) == name);
            editor.Text = "999";
            root.UpdateLayout();
            bool shown = Has(root, SettlementReminder);
            editor.Text = "1000";
            root.UpdateLayout();
            return shown && !Has(root, SettlementReminder);
        }
        try
        {
            resourceReadback = snapshot;
            currentEventsStatus = new Dictionary<string, CurrentEventLiveStatus> { [closed.Id] = closed };
            var stale = new CurrentEventLiveStatus("372263364", "available", "本周剩余 5/5", "上次同步", 5, 5, false);
            var prior = new QuotaBadgeResolver(snapshot, new Dictionary<string, CurrentEventLiveStatus>
                { [stale.Id] = stale }, null, snapshot.ObservedAt.AddMinutes(-1));
            require(prior.Resolve(weekly)?.Text == "本周剩余 4/5" &&
                (prior with { EventsAt = snapshot.ObservedAt.AddMinutes(1) }).Resolve(weekly)?.Text == "本周剩余 5/5",
                "newer_snapshot_wins_between_event_and_resource_reads");
            var spiral = catalog.Task("RCP-016").Create();
            spiral.Values["target"] = 5;
            var shortBag = prior with { Data = snapshot with { FreeItemSlots = 1 } };
            require(shortBag.Resolve(spiral)?.Text == "背包空位不足" && prior.Resolve(spiral)?.Text == "今日剩余 2/5",
                "spiral_checks_selected_target_bag_and_shared_entrance");
            require(Badges.Resolve(369433209u)?.Text == "今日剩余 2/5" &&
                Badges.Resolve(2001, out _)?.Text == "今日剩余 1/3" &&
                Badges.Resolve(catalog.Task("RCP-014"))?.Text == "今日剩余 2/3" &&
                Badges.Resolve(christmas)?.Tone == "locked" &&
                Badges.Resolve(1014, out var estimated) != null && estimated?.Tooltip?.Contains("根据当前存档记录估算") == true,
                "quota_control_shared_pool_recipe_and_estimate");
            var unlocked = new QuotaBadgeResolver(snapshot with { PlayerLevel = 120, FreeItemSlots = 8 }, null, null);
            require(unlocked.Resolve(challenge)?.Text == "目标剩余 6/8" &&
                unlocked.Resolve(2126, out _)?.Text == "本周奖励 1/1" &&
                unlocked.Resolve(catalog.Button("BTN-370062324"))?.Text == "今日已用完 0/1",
                "quota_feature_progress_west_and_rescue");
            locked.Enabled = false;
            require(EligibilityBlocker(new() { Tasks = [locked, weekly] }) == null &&
                EligibilityBlocker(new() { Tasks = [weekly, challenge] })?.Contains(closed.Detail) == true &&
                EligibilityBlocker(new() { Tasks = [christmas] })?.Contains("需 5 个空位") == true,
                "preflight_ignores_disabled_checks_later_events_and_bag");
            locked.Enabled = true;
            require(EligibilityBlocker(new() { Tasks = [locked] })?.Contains("需先通关「朱雀街」") == true,
                "preflight_prerequisite_uses_stage_name");
            var clearRange23 = QuickStage.ClearRange(catalog, 2, 3);
            var clearStage1 = QuickStage.Mainline(catalog).Single(s => s.Map.MapId == 1).TaskFor(1, true);
            var clearStage3 = QuickStage.Mainline(catalog).Single(s => s.Map.MapId == 3).TaskFor(1, true);
            var nonClearStage2 = QuickStage.Mainline(catalog).Single(s => s.Map.MapId == 2).TaskFor(1, false);
            var clearRange910 = QuickStage.ClearRange(catalog, 9, 10);
            var clearRange4045 = QuickStage.ClearRange(catalog, 40, 45);
            require(EligibilityBlocker(clearRange23) == null &&
                EligibilityBlocker(new() { Tasks = [clearStage1, clearStage3] })?.Contains("需先通关「朱雀街」") == true &&
                EligibilityBlocker(new() { Tasks = [nonClearStage2, clearStage3] })?.Contains("需先通关「朱雀街」") == true,
                "preflight_projects_sequential_mainline_clear_without_skipping_gaps");
            resourceReadback = snapshot with { PlayerLevel = 120, PassedMapIds = new HashSet<int> { 8, 39 } };
            require(EligibilityBlocker(clearRange910)?.Contains("法华灵洞-BOSS") == true &&
                EligibilityBlocker(clearRange4045) == null,
                "preflight_blocks_missing_boss_room_and_projects_audited_continuations");
            foreach(int cutoff in new[]{10,20,24})
            {
                var passed=MapEligibilityCatalog.Find(cutoff-1)!.PrevIds.ToHashSet();
                resourceReadback=snapshot with {PlayerLevel=120,FreeItemSlots=10,PassedMapIds=passed};
                var range=QuickStage.ClearRange(catalog,cutoff-1,cutoff);
                var stop=CurrentPlanBlocker(range);
                require(stop?.Contains($"第 {cutoff} 关")==true && stop.Contains($"结束关卡改为第 {cutoff-1} 关"),
                    "quick_range_suggests_end_before_manual_boss_"+cutoff);
                passed.UnionWith(MapEligibilityCatalog.Find(cutoff)!.PrevIds);
                require(CurrentPlanBlocker(range)==null,"quick_range_after_manual_boss_"+cutoff);
            }
            var deferred2 = QuickStage.Mainline(catalog).Single(s => s.Map.MapId == 2).TaskFor(1, true);
            deferred2.Settings.OnInsufficient = "skip";
            resourceReadback = snapshot with { IsOfficialSession = true, PassedMapIds = new HashSet<int>(), ObservedAt = DateTimeOffset.UtcNow };
            require(EligibilityBlocker(new() { Tasks = [deferred2] }) != null &&
                EligibilityBlocker(new() { Tasks = [deferred2, clearStage1] }) == null &&
                EligibilityBlocker(new() { Tasks = [deferred2, clearStage3, clearStage1] })?.Contains("朱雀街") == true &&
                EligibilityBlocker(new() { Tasks = [deferred2, challenge, clearStage1] })?.Contains(closed.Detail) == true,
                "preflight_verified_skip_requires_an_independent_target_and_never_unlocks_next_stage");
            resourceReadback = resourceReadback with { PassedMapIds = null };
            require(EligibilityBlocker(new() { Tasks = [deferred2, clearStage1] })?.Contains("未能核实") == true,
                "preflight_unverified_dependent_stage_does_not_allow_skip");
            resourceReadback = snapshot;
            var freeGuardian = DailyExecutionCatalog.CreateFreeGuardian(catalog);
            var westOnlyGuardian = catalog.Task("RCP-019").Create();
            westOnlyGuardian.Enabled = true;
            westOnlyGuardian.Values["target"] = 3;
            var lv40South = new QuotaBadgeResolver(snapshot with { PlayerLevel = 40, PassedMapIds = new HashSet<int> { 2002 } }, null, null);
            var lv80NoBuzhou = new QuotaBadgeResolver(snapshot with { PlayerLevel = 80, PassedMapIds = new HashSet<int> { 2002, 28 } }, null, null);
            var lv10Locked = new QuotaBadgeResolver(snapshot with { PlayerLevel = 10, PassedMapIds = new HashSet<int>() }, null, null);
            require(lv40South.Resolve(freeGuardian)?.Blocker == null &&
                lv80NoBuzhou.Resolve(freeGuardian)?.Blocker == null &&
                lv80NoBuzhou.Resolve(westOnlyGuardian)?.Blocker != null &&
                lv10Locked.Resolve(freeGuardian)?.Blocker != null,
                "guardian_all_gates_allows_partial_unlock_and_blocks_full_lock");
            var fourGates = snapshot with
            {
                IsOfficialSession = true, PlayerLevel = 80, PassedMapIds = new HashSet<int> { 2002, 28, 46 },
                Quotas = new[] { 2034, 2054, 2067 }.Select(mid => new GameQuotaObservation(
                    mid, "须弥山", "副本", 1, 0, 1, "daily", $"quota:{mid}")).ToList()
            };
            var fourFree = new QuotaBadgeResolver(fourGates, null, null);
            var westSpent = fourFree with { Data = fourGates with
                { FeatureQuotas = new Dictionary<string, FeatureQuotaObservation> { ["west-reward"] = new(1, 1, "weekly") } } };
            var westUnknown = fourFree with { Data = fourGates with { FeatureQuotas = null } };
            require(fourFree.Resolve(freeGuardian)?.Text == "可打 4/4 门" &&
                westSpent.Resolve(freeGuardian)?.Text == "可打 3/4 门" &&
                westUnknown.Resolve(freeGuardian)?.Text == "可打 3 门 · 待核 1 门" &&
                westUnknown.Resolve(freeGuardian)?.Tooltip?.Contains("城西周奖励次数待核实") == true,
                "guardian_west_verified_free_spent_and_unknown_are_distinct");
            var missingWeek = prior with { Data = fourGates };
            var conflictingWeek = prior with { Data = snapshot with { IsOfficialSession = true },
                Events = new Dictionary<string, CurrentEventLiveStatus> {
                    [stale.Id] = new(stale.Id, "unknown", "状态未核实", "周记录冲突", null, 5, false) },
                EventsAt = snapshot.ObservedAt.AddMinutes(1) };
            require(missingWeek.Resolve(weekly)?.Tone == "muted" &&
                conflictingWeek.Resolve(weekly)?.Tooltip == "周记录冲突",
                "jile_newer_missing_or_conflicting_week_supersedes_stale_free_badge");
            var replay=conflictingWeek with { Data=snapshot with { IsOfficialSession=false } };
            require(replay.Resolve(weekly)?.Tooltip=="周记录冲突" &&
                (replay with { EventsAt=snapshot.ObservedAt }).Resolve(weekly)?.Tooltip=="周记录冲突" &&
                (replay with { EventsAt=snapshot.ObservedAt.AddSeconds(-1) }).Resolve(weekly)?.Text=="本周剩余 4/5",
                "jile_fresh_conflict_wins_without_session_flag_but_older_conflict_does_not");
            Plan.Tasks = [weekly, locked, christmas, challenge, catalog.Task("RCP-002").Create()];
            selectedTask = null;
            profile.QuickSlots = new()
            {
                [1] = new(weekly.Dungeon!.StageId, 1, true, DelayMs: 900),
                [2] = new(locked.Dungeon!.StageId, 2, true),
                [3] = new(christmas.Dungeon!.StageId, 3, true)
            };
            profile.FarmingDraft = christmas.Copy();
            profile.FarmingDraft.Settings.SettlementDelayMs = 999;
            foreach (bool compact in new[] { false, true })
            {
                string layout = compact ? "compact-dark" : "light";
                ApplyTheme(compact ? "dark" : "light");
                if (compact) (Width, Height) = (MinWidth, MinHeight);
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                void Show(string target) { Go(target); RefreshAccountIndicators(); UpdateLayout(); }
                void Save(string name) => Capture(Path.Combine(captureDirectory!, $"quota-{name}-{layout}.png"));
                Show("daily");
                require(Fits(PageHost) && planRows!.Children.Cast<Border>().Zip(new[]
                    { "本周剩余 4/5", "未解锁", "背包空位不足", "今日剩余 7/10" })
                    .Count(pair => Has(pair.First, pair.Second)) == 4 && planRows.Children.Count == 4 &&
                    !VisibleTasks().Contains(challenge) && Plan.Tasks.Contains(challenge) && !Has(planRows,closed.Badge), "planner_quota_and_locks_" + layout);
                require(archivedTasks is { Visibility: Visibility.Visible, Content: StackPanel history }
                    && history.Children.Count == 1 && !VisibleTasks().Contains(challenge), "archive_separate_from_selectable_rows_" + layout);
                Save("planner");
                resourceReadback = snapshot with { PassedMapIds = new HashSet<int> { 1, 2, 2014 } };
                RefreshAccountIndicators();
                UpdateLayout();
                require(Has(planRows!.Children[0], "未解锁") && !Has(planRows.Children[1], "未解锁"),
                    "planner_live_refresh_swaps_prerequisites_" + layout);
                resourceReadback = snapshot;
                Show("farming");
                var slots = Descendants<Button>(PageHost).Where(b => b.Content is StackPanel &&
                    Descendants<Border>(b).Any(p => p.Tag is BadgeInfo)).ToArray();
                require(Fits(PageHost) && Has(PageHost, "今日剩余 3/3") && Has(PageHost, "物品背包需 5 个空位，当前剩余 3 个。") &&
                    slots.Length == 3 && Has(slots[0], "本周剩余 4/5") && Has(slots[1], "未解锁") &&
                    Has(slots[2], "背包空位不足") && Has(PageHost, SettlementReminder), "farming_and_slots_" + layout);
                Save("farming");
                slots[^1].BringIntoView();
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                Save("slots");
                require(Timing(PageHost, "结算间隔 ms"), "farming_warning_threshold_" + layout);
                profile.FarmingDraft.Settings.SettlementDelayMs = 999;
                WithAutoDialog(() => slots[0].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)), "取消", dialog =>
                {
                    require(Fits(dialog) && Has(dialog, "本周剩余 4/5") && Has(dialog, SettlementReminder),
                        "quick_saved_quota_warning_" + layout);
                    var picker = Descendants<ComboBox>(dialog).Single(c => c.ItemsSource is QuickStage[]);
                    picker.SelectedItem = picker.Items.Cast<QuickStage>().First(s => s.Map.MapId == 3);
                    dialog.UpdateLayout();
                    require(Fits(dialog) && Has(dialog, "未解锁") && Has(dialog, "未解锁：需先通关「朱雀街」") &&
                        !Has(dialog, "本周剩余 4/5"), "quick_selection_updates_lock_" + layout);
                    CaptureVisual(dialog, Path.Combine(captureDirectory!, $"quota-quick-{layout}.png"));
                    require(Timing(dialog, "快捷结算间隔"), "quick_warning_threshold_" + layout);
                });
                routineGroup = "普通任务";
                Show("routine");
                bool CardHas(string heading, string badge) => Descendants<WrapPanel>(PageHost)
                    .Any(p => Has(p, heading) && Has(p, badge));
                require(Fits(PageHost) && CardHas("一键竞技场", "今日剩余 7/10") &&
                    CardHas("一键斗宠大会", "今日已用完 0/10") && CardHas("一键福禄寿", "今日剩余 1/1") &&
                    CardHas("螺旋地狱五次", "今日剩余 2/5") && CardHas("一键拯救NPC", "今日已用完 0/1"),
                    "daily_feature_and_map_quotas_" + layout);
                Save("routine");
                routineGroup = "联盟增益";
                Show("routine");
                require(Fits(PageHost) && Descendants<TextBlock>(PageHost).Count(t => t.Text == "今日免费 1/1") == 4,
                    "union_buff_shared_free_quota_" + layout);
                Save("union");
                routineGroup = "悬赏任务";
                Show("routine");
                require(Fits(PageHost) && CardHas("日常任务", "今日剩余 2/6") && CardHas("神域悬赏", "未解锁"),
                    "quest_quota_and_lock_" + layout);
                var shenyuCard=Descendants<DockPanel>(PageHost).Single(p=>p.Children.OfType<WrapPanel>().Any(w=>Has(w,"神域悬赏")));
                var shenyuRun=Descendants<Button>(shenyuCard).Single(b=>Equals(b.Content,"单独启动"));
                require(!shenyuRun.IsEnabled && shenyuRun.ToolTip?.ToString()?.Contains("逆星台")==true &&
                    Descendants<Button>(shenyuCard).Single(b=>Equals(b.Content,"配置并加入")).IsEnabled,
                    "shenyu_known_lock_explained_while_configuration_remains_available_"+layout);
                var beforeUnlock=resourceReadback!;
                resourceReadback=beforeUnlock with { PlayerLevel=140,PassedMapIds=MapEligibilityCatalog.FindFeature("wanted-shenyu")!.PrevIds.ToHashSet() };
                RefreshMaterialIndicators();
                require(shenyuRun.IsEnabled,"shenyu_start_refreshes_after_unlock_"+layout);
                resourceReadback=beforeUnlock;
                RefreshMaterialIndicators();
                routineGroup = "方案任务库";
                Show("routine");
                require(Fits(PageHost) && CardHas("主题挑战", "今日剩余 2/3") && CardHas("竞技场", "今日剩余 7/10"),
                    "library_recipe_quota_" + layout);
                CheckRecipeTargetPicker("RCP-019", 28, 2002, layout, require);
                CheckRecipeTargetPicker("RCP-032", 31, 30, layout, require);
                void CheckDailyFields(AppDialog dialog, string key)
                {
                    var run = Descendants<Button>(dialog).Single(b => Equals(b.Content, "单独启动"));
                    var join = Descendants<Button>(dialog).Single(b => Equals(b.Content, "加入执行方案"));
                    var box = Descendants<TextBox>(dialog).First(b => b.IsVisible && b.IsEnabled && !b.IsReadOnly && int.TryParse(b.Text,out _));
                    string before = box.Text;
                    require(run.IsEnabled && join.IsEnabled, "daily_dialog_initial_" + key + layout);
                    foreach (string input in new[] { "", "999999999999" })
                    {
                        box.Text = input;
                        require(!run.IsEnabled && !join.IsEnabled, $"daily_dialog_disabled_{key}_{input.Length}_" + layout);
                        box.Text = before;
                        require(run.IsEnabled && join.IsEnabled, $"daily_dialog_restored_{key}_{input.Length}_" + layout);
                    }
                    box.Text = ""; // cancel with an outstanding error, then open the next dialog
                }
                WithAutoDialog(() => EditRecipe(catalog.Task("RCP-002"),true), "取消", dialog => CheckDailyFields(dialog,"arena"));
                var operation = FeatureOrganization.CreateAction(catalog.Button("BTN-371240294"));
                WithAutoDialog(() => EditDailyOperation(operation,true), "取消", dialog => CheckDailyFields(dialog,"action"));
                require(inputErrors.Count==0, "daily_dialog_cancel_clears_errors_" + layout);
                WithAutoDialog(() => EditRecipe(catalog.Task("RCP-014")), "取消", dialog =>
                    require(Timing(dialog, "结算间隔 ms"), "daily_warning_threshold_" + layout));
                Show("events");
                var closedVisible = new CurrentEventLiveStatus("EVENT-1468", "closed", "礼包未开放", "当前不在圣诞奇遇活动时间内。", null, 1, false);
                currentEventsStatus = new Dictionary<string, CurrentEventLiveStatus>
                {
                    [closed.Id] = closed,
                    [closedVisible.Id] = closedVisible
                };
                resourceReadback = snapshot with { PlayerLevel = 25 };
                RefreshAccountIndicators();
                UpdateLayout();
                Button Start(string text) => Descendants<Button>(PageHost).Single(b => Equals(b.Content, text));
                require(Fits(PageHost) && Has(PageHost, closedVisible.Badge) &&
                    Start("领取免费礼包") is { IsEnabled: false } blocked && Equals(blocked.ToolTip, closedVisible.Detail) &&
                    ToolTipService.GetShowOnDisabled(blocked) && Has(PageHost, "需 Lv.30") &&
                    Equals(Start("立即刷取").ToolTip, "等级不足（当前 Lv.25，需 Lv.30）") &&
                    Start("一键刷完今日").ToolTip.ToString()!.Contains("需 5 个空位") &&
                    Descendants<Button>(PageHost).Count(b => Equals(b.Content, "加入方案") && b.IsEnabled) == CurrentEvents.Count-1 &&
                    Descendants<Button>(Descendants<Border>(PageHost).Single(b=>b.Tag is CurrentEventSpec {Id:"christmas-gift"}))
                        .Any(b=>Equals(b.Content,"加入方案") && !b.IsEnabled),
                    "events_closed_before_level_and_no_closed_add_" + layout);
                require(Has(PageHost, "圣诞奇遇礼包") && Has(PageHost, "每账号一次 · 12 月 31 日截止") &&
                    Has(PageHost, "仅领取免费踏雪礼包，物品以实际回执为准。另售的圣诞礼包需 3,200 点券，助手不会购买。"),
                    "christmas_gift_free_only_" + layout);
                Save("events");
                Start("领取免费礼包").BringIntoView();
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                Save("gift");
                currentEventsStatus = new Dictionary<string, CurrentEventLiveStatus> { [closed.Id] = closed };
                resourceReadback = snapshot;
            }
        }
        finally
        {
            (Plan.Tasks, selectedTask, profile.FarmingDraft, profile.QuickSlots, dirty, routineGroup,
                resourceReadback, currentEventsStatus, Width, Height, FooterStatus.Text) = original;
            ApplyTheme(state.Theme);
            Go("events");
        }
    }

    private void CheckEventCards(Action<bool, string> require)
    {
        Go("events");
        UpdateLayout();
        var buttons = Descendants<Button>(PageHost).ToList();
        var labels = Descendants<TextBlock>(PageHost).Select(t => t.Text).ToArray();
        var batch = buttons.Single(b => Equals(b.Content, "批量加入免费活动"));
        int eventCount = CurrentEvents.Count;
        require(UiProps.GetIsActive(EventsNav) && UiProps.GetBadgeText(EventsNav) == eventCount.ToString() &&
            labels.Contains($"本期开放活动（{eventCount} 项）") &&
            CurrentEvents.All(s => labels.Contains(s.Name) && labels.Contains(s.Badge) &&
                labels.Contains(s.Description) && buttons.Single(b => Equals(b.Content, s.PrimaryAction)) is
                { IsEnabled:false, ActualWidth:>0, ToolTip:EventLoginHint }) &&
            buttons.Count(b => Equals(b.Content, "加入方案") && b.IsEnabled) == eventCount, "current_events_render_with_offline_actions");
        require(CurrentEvents.All(s => buttons.Single(b => Equals(b.Content, s.PrimaryAction)).Style ==
            Resource<Style>("AccentTintButton")), "event_cards_use_tinted_actions");
        var christmas = Descendants<ComboBox>(PageHost).Single(c => AutomationProperties.GetName(c) == "热闹圣诞节次数");
        var theme = Descendants<ComboBox>(PageHost).Single(c => AutomationProperties.GetName(c) == "主题挑战关卡");
        var trials = Descendants<TextBox>(PageHost).Single(c => AutomationProperties.GetName(c) == "极乐试炼次数");
        var rounds = Descendants<TextBox>(PageHost).Single(c => AutomationProperties.GetName(c) == "主题挑战次数");
        var toggles = Descendants<CheckBox>(PageHost).Where(c => Equals(c.Content, "不通关")).ToList();
        require(christmas.SelectedIndex == 0 && theme.SelectedIndex == 3 && trials.Text == "1" && rounds.Text == "3" &&
            toggles.Count == 0, "event_cards_default_settings");
        int before = Plan.Tasks.Count;
        theme.SelectedIndex = -1;
        require(!batch.IsEnabled && buttons.Count(b => Equals(b.Content, "加入方案") && !b.IsEnabled) == 1,
            "event_no_target_cannot_fall_back_to_default");
        theme.SelectedIndex = 3;
        require(batch.IsEnabled, "event_target_refresh_restores_actions");
        trials.Text = "10001";
        require(!batch.IsEnabled && buttons.Count(b => Equals(b.Content,"加入方案") && !b.IsEnabled) == 1,
            "event_invalid_count_blocks_batch_and_affected_card_only");
        trials.Text = "6";
        require(!batch.IsEnabled && Equals(trials.ToolTip, "请输入 1 至 5 的整数"), "jile_weekly_limit_blocks_sixth_run");
        trials.Text = "5";
        rounds.Text = "2";
        theme.SelectedIndex = 1;
        christmas.SelectedIndex = 2;
        require(batch.IsEnabled, "event_batch_recovers_after_correction");
        batch.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        var added = Plan.Tasks.Skip(before).ToList();
        var jileTask = added.Single(t => t.Dungeon?.StageId == 372263364);
        var themeTask = added.Single(t => t.DefinitionId == "RCP-014");
        require(eventCount == 7 && added.Count == eventCount-1 && added.All(t=>t.DefinitionId!="BTN-370062318") && validator.Validate(Plan).Count == 0 &&
            added.All(t => t.Enabled && !t.Settings.DoNotClear && DailyExecutionCatalog.Blocker(t) == null) &&
            added[0].Settings is { RepeatMode:"fixed", RepeatCount:2, DoNotClear:false } &&
            jileTask.Settings is { RepeatCount:5, DoNotClear:false } &&
            themeTask.Values["target"] == 1 && themeTask.Values["count"] == 2 &&
            dirty && FooterStatus.Text == $"已将 {eventCount-1} 项当期活动加入当前方案 · Ctrl+S 保存", "event_batch_adds_valid_custom_tasks");
        require(added.TakeLast(2).Select(t => t.DefinitionId).SequenceEqual(["EVENT-1465", "EVENT-1468"]) &&
            added.TakeLast(2).All(t => !t.Settings.AllowPointCurrency && !t.Daily.AllowItems && t.Daily.Count == 1),
            "free_sign_and_christmas_gift_are_single_claims");
        added[0].Enabled=false;
        batch.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        require(!batch.IsEnabled && Plan.Tasks.Count==before+added.Count && !added[0].Enabled &&
            added[0].Settings.RepeatCount==2,"event_batch_no_repeat_even_if_disabled_or_customized");
        Plan.Tasks.RemoveRange(before, added.Count);
        try
        {
            var originalTime=RoutineNow;
            testMoment=new RoutineMoment(new DateTimeOffset(2027,1,1,14,0,0,TimeSpan.FromHours(8)));
            RefreshRotation(); UpdateLayout();
            require(new[]{"元旦免费礼包","元旦火爆双倍","时光之舟 · 挑战刑天"}.All(name=>
                Descendants<TextBlock>(PageHost).Any(text=>text.Text==name)), "v597_new_event_cards_visible");
            testMoment=new RoutineMoment(new DateTimeOffset(2027,1,4,0,0,0,TimeSpan.FromHours(8)));
            RefreshRotation(); UpdateLayout();
            require(UiProps.GetBadgeText(EventsNav)=="6" && !Descendants<ComboBox>(PageHost).Contains(christmas) &&
                Descendants<ComboBox>(PageHost).Contains(theme) && theme.SelectedIndex==1 &&
                trials.Text=="5" && rounds.Text=="2", "event_rollover_preserves_surviving_edits");
            batch.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            var fresh=Plan.Tasks.Skip(before).ToList();
            require(fresh.Count==4 && fresh.Count(t=>t.Dungeon?.StageId==369575154)==1 && fresh.All(t=>t.DefinitionId!="BTN-370062323" && t.DefinitionId!="EVENT-1468" &&
                t.Dungeon?.StageId!=371299709) && fresh.Single(t=>t.DefinitionId=="RCP-014").Values["count"]==2,
                "monday_batch_skips_weekend_and_expired");
            Plan.Tasks.RemoveRange(before,fresh.Count);
            trials.Text="999";
            testMoment=new RoutineMoment(originalTime.At.AddDays(12));
            RefreshRotation(); UpdateLayout();
            require(trials.Text=="999" && !batch.IsEnabled,"event_invalid_text_survives_rollover");
            trials.Text="5";
        }
        finally { testMoment=null; RefreshRotation(); UpdateLayout(); }
        var oldInventory=eventInventory;
        try
        {
            void Snap(AppDialog dialog,string file)=>CaptureVisual(dialog,Path.Combine(captureDirectory!,file+".png"));
            bool TextIn(DependencyObject root,string value)=>Descendants<TextBlock>(root).Any(t=>t.Text.Contains(value));
            eventInventory=new(80,2,[3,4,3,2,1,0],[5,4,3,2,1],4,[1,2],null,28,57,[1,1,30,0]);
            WithAutoDialog(ShowSignRewards,"关闭",dlg=>{
                require(TextIn(dlg,"12/26 · 今天") && TextIn(dlg,"01/20") && TextIn(dlg,"羽枝 ×10") &&
                    TextIn(dlg,"赤鬃狮王"),"yunxiao_calendar_visible_including_cross_year");
                Snap(dlg,"event-calendar");
            });
            JumpToGuide();
            UpdateLayout();
            require(Descendants<Border>(PageHost).Count(b=>b.Tag is GuideEntry && b.IsVisible)==7 &&
                !batch.IsVisible && TextIn(PageHost,"80 级") && TextIn(PageHost,"库存 4 个") &&
                TextIn(PageHost,"10 件玩具"),"guide_displays_progress_and_hides_batch");
            Capture(Path.Combine(captureDirectory!,"event-guide.png"));
            WithAutoDialog(ShowBeastStages,"取消",dlg=>{
                var list=Descendants<ListBox>(dlg).Single();
                var picker=Descendants<ComboBox>(dlg).Single();
                var search=Descendants<TextBox>(dlg).Single(t=>AutomationProperties.GetName(t)=="搜索凶兽关卡");
                var add=Descendants<Button>(dlg).Single(b=>Equals(b.Content,"加入方案 · 1 次"));
                require(list.Items.Count==82 && add.IsEnabled,"invasion_exact_list");
                Snap(dlg,"event-beast");
                picker.SelectedIndex=1;
                require(list.Items.Count==47,"invasion_filter_main");
                picker.SelectedIndex=2;
                require(list.Items.Count==35,"invasion_filter_nightmare");
                search.Text="噩梦魔音幽谷";
                require(list.Items.Count==1 && add.IsEnabled,"invasion_new_nightmare_selectable");
                search.Text="不存在的地图";
                require(!add.IsEnabled && list.Items.Count==0,"invasion_empty_selection_blocked");
                picker.SelectedIndex=0;
                search.Text="魔音幽谷";
                require(add.IsEnabled && list.Items.Count>0,"invasion_search_new_map");
            });
            WithAutoDialog(ShowChristmasGifts,"关闭",dlg=>{
                require(TextIn(dlg,"拨浪鼓 ×4") && TextIn(dlg,"3 个红苹果") && TextIn(dlg,"传说称号") && TextIn(dlg,"已有 28 颗"),"toy_stars_and_bag");
                Snap(dlg,"event-christmas");
            });
            WithAutoDialog(ShowHorseCollect,"关闭",dlg=>{
                require(TextIn(dlg,"2/3 次") && TextIn(dlg,"还差 10 级") && TextIn(dlg,"100 点券"),"mount_daily_count_and_grade");
                Snap(dlg,"event-horse");
            });
            WithAutoDialog(ShowFlowerExchange,"关闭",dlg=>{
                require(TextIn(dlg,"57 枚") && TextIn(dlg,"单项可换 6 件") && TextIn(dlg,"单项可换 0 件") &&
                    TextIn(dlg,"单项可换 1 件"),"flower_preview_separate_balances_and_limits");
                Snap(dlg,"event-flower");
            });
            WithAutoDialog(ShowPatchGuide,"关闭",dlg=>{
                require(TextIn(dlg,"第 66 个主线任务") && TextIn(dlg,"通关 4 次") && TextIn(dlg,"空谷枝 ×195") &&
                    TextIn(dlg,"142 级村庄悬赏") && TextIn(dlg,"资质果 ×3"),"patch_guide_has_story_reward_and_mentor");
                Snap(dlg,"event-progression");
            });
            WithAutoDialog(ShowLimitedMall,"关闭",dlg=>{
                int Count()=>Descendants<Border>(dlg).Count(b=>b.Tag is EventMallEntry);
                var search=Descendants<TextBox>(dlg).Single(t=>AutomationProperties.GetName(t)=="搜索限时商品");
                require(Count()==38 && TextIn(dlg,"6 款需核价"),"mall_all_limited_offers_readonly");
                Snap(dlg,"event-mall");
                search.Text="灵魂";
                require(Count()==1 && TextIn(dlg,"24,000 灵魂"),"mall_currency_search");
                search.Text="无此物品";
                require(Count()==0 && TextIn(dlg,"没有匹配"),"mall_no_results");
            });
            WithAutoDialog(ShowWeather,"关闭",dlg=>{
                require(TextIn(dlg,"周六") && TextIn(dlg,"17:00–18:00  阴"),"weather_week_dialog");
                Snap(dlg,"event-weather");
            });
            require(Plan.Tasks.Count==before,"viewing_guide_never_mutates_plan");
        }
        finally
        {
            eventInventory=oldInventory;
            switchEventSection?.Invoke(false);
            UpdateLayout();
        }
        require(trials.Text=="5" && rounds.Text=="2" && theme.SelectedIndex==1 && batch.IsVisible,
            "return_to_tasks_preserves_drafts");
        var login = buttons.Single(b => Equals(b.Content, "前往登录"));
        require(login.IsVisible && login.IsEnabled, "events_offline_login_visible");
        login.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        require(page == "account", "events_login_navigates_to_account");
        require(!VisibleFeatures().Any(b => b.OriginalControlId is 369433449 or 372553779 or 372082728) &&
            VisibleFeatures().Any(b => b.OriginalControlId == 371299709), "catalog_filters_expired_activities");
    }

    private void CheckUpdateDialogs(Action<bool,string> require)
    {
        const string repo="example/Zaomeng";
        var version=new Version(ReleaseUpdate.Current.Major+1,2,0);
        string tag=$"https://github.com/{repo}/releases/tag/v{version}";
        string asset=$"https://github.com/{repo}/releases/download/v{version}/Zaomeng-Windows.zip";
        var release=new ReleaseUpdate(repo,version,
            LocalNews,
            new string('A',64),24326963,new Uri(asset));
        static Button Find(DependencyObject root,string label)=>Descendants<Button>(root).Single(b=>Equals(b.Content,label));
        static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        try
        {
            ApplyTheme("dark");
            ClearSkippedUpdateVersion();
            availableUpdate=release;
            lastOpenedUpdateUrl=null;
            bool promptValid=false;
            WithAutoDialog(()=>ShowUpdateAvailableDialog(release,false),"暂不更新",dialog=>{
                var mute=Descendants<CheckBox>(dialog).Single(b=>Equals(b.Content,"下次更新前不再提醒此版本"));
                Click(Find(dialog,"前往发布页"));
                promptValid=dialog.Title=="发现新版本" && dialog.IsVisible && lastOpenedUpdateUrl==tag &&
                    Find(dialog,"暂不更新").IsVisible && Find(dialog,"立即更新").IsDefault && mute.IsChecked==false;
                var expectedIcons = System.Text.RegularExpressions.Regex.Matches(release.Notes, AnnouncementIconPattern)
                    .Select(match => match.Value).ToArray();
                require(Descendants<TextBlock>(dialog).Any(t => AutomationProperties.GetName(t) == release.Notes &&
                    t.Inlines.OfType<InlineUIContainer>().Select(i => AutomationProperties.GetName(i.Child))
                        .SequenceEqual(expectedIcons)), "update_preview_renders_emoji_and_accessible_text");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"update-available-dark.png"));
                mute.IsChecked=true;
            });
            UpdateLayout();
            require(promptValid && File.ReadAllText(Path.Combine(store.DirectoryPath,"skipped-update-version.txt"))==version.ToString()
                && IsUpdateMuted(version) && !IsUpdateMuted(new Version(version.Major,2,1))
                && Find(PageHost,$"查看 v{version} 更新").IsVisible,"update_available_dialog_supports_skip_version_and_release_link");

            bool reopened=false;
            WithAutoDialog(()=>Click(Find(PageHost,$"查看 v{version} 更新")),"暂不更新",dialog=>{
                var mute=Descendants<CheckBox>(dialog).Single(b=>Equals(b.Content,"下次更新前不再提醒此版本"));
                reopened=mute.IsChecked==true;
                mute.IsChecked=false;
            });
            require(reopened && !File.Exists(SkippedUpdatePath),"settings_can_reopen_and_unmute_update");

            var longRelease=release with {Notes=string.Join("\n",Enumerable.Repeat(release.Notes,12))};
            bool scrolls=false;
            WithAutoDialog(()=>ShowUpdateAvailableDialog(longRelease,true),"暂不更新",dialog=>{
                var scroll=Descendants<ScrollViewer>(dialog).Single(s=>s.Content is TextBlock t && AutomationProperties.GetName(t)==longRelease.Notes);
                scrolls=scroll.ActualHeight<=220 && scroll.ScrollableHeight>0 && Find(dialog,"立即重启并安装").IsDefault;
                Descendants<CheckBox>(dialog).Single(b=>Equals(b.Content,"下次更新前不再提醒此版本")).IsChecked=true;
            });
            require(scrolls && IsUpdateMuted(version),"downloaded_update_limits_long_notes_and_offers_restart");

            lastOpenedUpdateUrl=null;
            bool linksValid=false;
            WithAutoDialog(()=>ShowUpdateFailureDialog("下载更新失败","连接 GitHub 时下载中断，请检查网络后重试。",repo,release),
                "前往手动下载",dialog=>{
                    var urls=Descendants<TextBox>(dialog).Where(t=>t.IsReadOnly).Select(t=>t.Text);
                    linksValid=urls.SequenceEqual([tag,asset]) && Find(dialog,"复制链接").IsVisible &&
                        Find(dialog,"前往手动下载").IsDefault && Find(dialog,"关闭").IsVisible;
                    CaptureVisual(dialog,Path.Combine(captureDirectory!,"update-failed-dark.png"));
                });
            require(linksValid && lastOpenedUpdateUrl==tag,"update_failure_dialog_exposes_manual_download_links");

            const string latest="https://github.com/example/Zaomeng/releases/latest";
            Click(Find(PageHost,"前往发布页"));
            bool pageValid=lastOpenedUpdateUrl==latest;
            lastOpenedUpdateUrl=null;
            WithAutoDialog(()=>ShowUpdateFailureDialog("检查更新失败","连接 GitHub 超时，请检查网络后重试。",repo),
                "前往手动下载",dialog=>pageValid &= Descendants<TextBox>(dialog).Single() is {IsReadOnly:true,Text:latest});
            require(pageValid && lastOpenedUpdateUrl==latest,"settings_and_check_failure_link_to_latest_release");
        }
        finally
        {
            lastOpenedUpdateUrl=null;
            ApplyTheme(state.Theme);
        }
    }

    private async Task CheckOnboardingAsync(Action<bool, string> require)
    {
        var original = (state.Theme, dirty, page, FooterStatus.Text, Width, Height, materialTrialActive);
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Button Find(DependencyObject root, string label) => Descendants<Button>(root).Single(b => Equals(b.Content, label));
        void Replay()
        {
            Go("settings");
            UpdateLayout();
            Click(Find(PageHost, "新手引导"));
        }
        async Task CheckStep(int number, string expectedPage, FrameworkElement target)
        {
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Rect Bounds(FrameworkElement element) => element.TransformToVisual(OnboardingLayer).TransformBounds(new Rect(element.RenderSize));
            // WPF rounds the border's size to physical pixels, unlike the scrim geometry.
            static bool Aligned(Rect a, Rect b) => Math.Abs(a.Left - b.Left) <= 0.5 && Math.Abs(a.Top - b.Top) <= 0.5 &&
                Math.Abs(a.Right - b.Right) <= 0.5 && Math.Abs(a.Bottom - b.Bottom) <= 0.5;
            var layer = new Rect(OnboardingLayer.RenderSize);
            var card = Bounds(OnboardingCard);
            var expected = Bounds(target);
            expected.Inflate(5, 5);
            expected.Intersect(new Rect(4, 4, layer.Width - 8, layer.Height - 8));
            var control = target == FooterActions ? SaveButton : target;
            var center = control.TranslatePoint(new Point(control.ActualWidth / 2, control.ActualHeight / 2), this);
            var hit = InputHitTest(center) as DependencyObject;
            if (!OnboardingLayer.IsVisible || page != expectedPage || onboardingStep != number - 1 ||
                OnboardingLayer.InputHitTest(new Point(10, 10)) != OnboardingScrim ||
                !Descendants<TextBlock>(OnboardingCard).Any(t => t.Text == $"新手引导 · {number} / 6") ||
                OnboardingScrim.Data is not CombinedGeometry { GeometryCombineMode: GeometryCombineMode.Exclude,
                    Geometry2: RectangleGeometry { Rect: var hole } } geometry ||
                geometry.Geometry1.Bounds != layer || hole != expected || !Aligned(Bounds(OnboardingSpotlight), hole) ||
                Math.Abs(card.Width - 352) > 0.5 || card.Height <= 0 || !Rect.Inflate(layer, -16, -16).Contains(card) ||
                Rect.Inflate(hole, 13, 13).IntersectsWith(card) || hit == null || (hit != control && !control.IsAncestorOf(hit)))
                throw new InvalidDataException($"Onboarding step {number}: page={page}, layer={layer}, expected={expected}, " +
                    $"spotlight={Bounds(OnboardingSpotlight)}, card={card}, hit={hit}");
        }

        try
        {
            require(WorkspaceState.Create(catalog).Theme == "dark", "default_workspace_theme_is_dark");
            state.Theme = "dark";
            ApplyTheme(state.Theme);
            Go("settings");
            UpdateLayout();
            require(BuildLabel.VerticalAlignment == VerticalAlignment.Center && BuildLabel.ActualHeight is > 0 and < 24 &&
                BuildLabel.Parent is Border { VerticalAlignment: VerticalAlignment.Center, ActualHeight: > 0 and < 24 },
                "titlebar_badge_is_vertically_centered");
            var buttons = Descendants<Button>(PageHost).Select(b => b.Content).ToList();
            require(buttons.IndexOf("玄墨深色") >= 0 && buttons.IndexOf("玄墨深色") < buttons.IndexOf("宣纸浅色") &&
                buttons.Contains("新手引导"), "settings_lists_dark_theme_first_and_has_onboarding_replay");
            Descendants<ScrollViewer>(PageHost).First().ScrollToBottom();
            Capture(Path.Combine(captureDirectory!, "settings-about-dark.png"));
            if (firstRunOnboardingPending || HasCompletedOnboarding()) throw new InvalidDataException("Expected a fresh capture profile.");

            // Simulate first run only in this isolated fixture. Update checks remain offline in capture mode.
            firstRunOnboardingPending = true;
            ShowUnreadNotice(this, EventArgs.Empty);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            if (releaseNotice is not { IsVisible: true } || OnboardingLayer.IsVisible)
                throw new InvalidDataException("Onboarding must wait for the startup notice.");
            releaseNotice.Close();
            await CheckStep(1, "routine", AccountButton);
            Click(Find(OnboardingCard, "跳过引导"));
            if (OnboardingLayer.IsVisible || firstRunOnboardingPending || ShouldAutoStartOnboarding() ||
                File.ReadAllText(OnboardingPath) != "v1") throw new InvalidDataException("First-run skip failed.");

            materialTrialActive = true;
            Replay();
            if (OnboardingLayer.IsVisible || page != "settings") throw new InvalidDataException("Replay interrupted an active run.");
            materialTrialActive = false;
            FooterStatus.Text = original.Text;
            Click(Find(PageHost, "新手引导"));
            await CheckStep(1, "routine", AccountButton);
            Capture(Path.Combine(captureDirectory!, "onboarding-step1-dark.png"));
            Click(AccountButton);
            if (page != "account") throw new InvalidDataException("Account navigation failed during onboarding.");
            Click(Find(OnboardingCard, "下一步"));
            UpdateLayout();
            await CheckStep(2, "routine", Find(PageHost, "一键日常"));
            require(Descendants<TextBlock>(OnboardingCard).Any(t => t.Text.Contains("一键日常")), "onboarding_step2_targets_quick_daily");
            Capture(Path.Combine(captureDirectory!, "onboarding-step2-dark.png"));
            Click(Find(OnboardingCard, "下一步"));
            await CheckStep(3, "events", EventsNav);
            require(Descendants<TextBlock>(OnboardingCard).Any(t=>t.Text.Contains("当期活动")), "onboarding_step3_targets_events");
            Capture(Path.Combine(captureDirectory!, "onboarding-step3-events-dark.png"));
            Width = MinWidth;
            Height = MinHeight;
            await CheckStep(3, "events", EventsNav);
            Click(Find(OnboardingCard, "下一步"));
            await CheckStep(4, "farming", FarmingNav);
            Click(Find(OnboardingCard, "上一步"));
            await CheckStep(3, "events", EventsNav);
            Click(Find(OnboardingCard, "下一步"));
            await CheckStep(4, "farming", FarmingNav);
            Click(Find(OnboardingCard, "下一步"));
            await CheckStep(5, "inventory", InventoryNav);
            Width = original.Width;
            Height = original.Height;
            await CheckStep(5, "inventory", InventoryNav);
            Click(Find(OnboardingCard, "下一步"));
            await CheckStep(6, "routine", ThemeToggle);
            if (state.Theme != "dark" || OnboardingScrim.Fill.ToString() != "#8C090B0E")
                throw new InvalidDataException("Expected dark onboarding.");
            Click(ThemeToggle);
            await CheckStep(6, "routine", ThemeToggle);
            if (state.Theme != "light" || OnboardingScrim.Fill.ToString() != "#5C1B1713")
                throw new InvalidDataException("Onboarding did not switch to light.");
            Capture(Path.Combine(captureDirectory!, "onboarding-step6-light.png"));
            Click(Find(OnboardingCard, "开始使用"));
            if (OnboardingLayer.IsVisible || File.ReadAllText(OnboardingPath) != "v1" || ShouldAutoStartOnboarding())
                throw new InvalidDataException("Onboarding completion was not persisted.");
            Replay();
            await CheckStep(1, "routine", AccountButton);
            var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this), 0, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            RaiseEvent(escape);
            require(escape.Handled && !OnboardingLayer.IsVisible && !ShouldAutoStartOnboarding() && HasCompletedOnboarding(),
                "onboarding_tour_steps_spotlight_bounds_and_persists_completion");
        }
        finally
        {
            if (OnboardingLayer.IsVisible) FinishOnboarding();
            (state.Theme, dirty, page, FooterStatus.Text, Width, Height, materialTrialActive) = original;
            ApplyTheme(state.Theme);
            RenderPage();
            UpdateLayout();
        }
    }

    private void CheckFeatureLinks(Action<bool,string> Require)
    {
        var old=(catalogQuery,catalogGroup,selectedFeature,routineGroup,routineQuery,inventoryGroup,companionGroup);
        var originalDraft=state.ActiveProfile.FarmingDraft;
        void FindAndOpen(string id,string command)
        {
            catalogQuery=id;catalogGroup="全部分类";Go("catalog");UpdateLayout();
            if (featureList?.Items.Count!=1 || selectedFeature?.Id!="BTN-"+id)
                throw new InvalidDataException("Control lookup failed "+id);
            Descendants<Button>(PageHost).Single(b=>Equals(b.Content,command)).RaiseEvent(
                new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            UpdateLayout();
        }
        try
        {
            FindAndOpen("369394274","打开副本设置");
            if(page!="farming" || Draft().Dungeon?.StageId!=369394274) throw new InvalidDataException("stage");
            Require(VisibleFeatures().All(b=>FeatureOrganization.Locate(b).Area!="retired"),
                "catalog_omits_retired_controls");
            FindAndOpen("370330724","打开宠物背包");
            if (!ReferenceEquals(state.ActiveProfile.FarmingDraft,originalDraft) || catalogDungeon!=null ||
                page!="companions" || companionGroup!="宠物背包") throw new InvalidDataException("pet bag");
            FindAndOpen("370747513","打开坐骑背包");
            if (page!="companions" || companionGroup!="坐骑背包") throw new InvalidDataException("mount bag");
            FindAndOpen("370002554","打开羽毛背包");
            if(page!="inventory" || inventoryGroup!="羽毛背包") throw new InvalidDataException("feathers");
            FindAndOpen("370062311","打开日常任务");
            if(page!="routine" || routineQuery!="一键竞技场" || routineGroup!="普通任务") throw new InvalidDataException("daily");
            FindAndOpen("369412258","打开账号存档");
            if(page!="account" || !Descendants<Button>(PageHost).Any(b=>Equals(b.Content,"更新账号信息") && !b.IsEnabled))
                throw new InvalidDataException("account");
            var originalLogins=state.WebLogins;
            try
            {
                var extra=new WebLoginSlot(Guid.NewGuid(),"测试位置 B").Remember("123456");
                state.WebLogins=originalLogins.Select(extra);
                FindAndOpen("372144960","打开账号存档");
                var picker=Descendants<ComboBox>(PageHost).Single(b=>AutomationProperties.GetName(b)=="网页登录位置");
                Require(picker.Items.Count==2 && Equals(picker.SelectedItem,extra) &&
                    Descendants<Button>(PageHost).Any(b=>Equals(b.Content,"快捷登录") && !b.IsEnabled),
                    "saved_web_login_entry_offline_never_authorizes");
                CaptureVisual(this,Path.Combine(captureDirectory!,"web-login-slots.png"));
                var identitySlot=new GameSaveDescriptor(new("fixture","u","r","654321"),2,"测试角色甲",52);
                var identitySample=AccountState with {Phase=AccountSessionPhase.SaveSelected,
                    Account=new("fixture","u","展示账号甲"),SelectedSave=identitySlot,SavesStatus=AccountSaveListStatus.Loaded,
                    Saves=[identitySlot]};
                void DrawIdentity()
                {
                    PageHost.Children.Clear();
                    RenderAccount(identitySample,"离线样例");
                    UpdateLayout();
                }
                DrawIdentity();
                var titleLabel=Descendants<TextBlock>(PageHost).First(t=>t.Text=="展示账号甲");
                titleLabel.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,
                    Environment.TickCount,System.Windows.Input.MouseButton.Left){RoutedEvent=UIElement.MouseLeftButtonUpEvent});
                Require(hideAccountDetails && state.WebLogins.Current==extra && MonitorOwner(identitySample).Contains("槽位 2") &&
                    !MonitorOwner(identitySample).Contains("展示账号甲"),"account_click_masks_without_changing_identity");
                DrawIdentity();
                string shown=string.Join(" ",Descendants<TextBlock>(PageHost).Select(t=>t.Text));
                var maskedSelector=Descendants<ComboBox>(PageHost).Single(b=>AutomationProperties.GetName(b)=="网页登录位置");
                Require(!new[]{"展示账号甲","测试角色甲","654321","测试位置 B","上次退出","本机最近进入"}.Any(shown.Contains) &&
                    shown.Contains("已隐藏信息") && shown.Contains("槽位 2") && maskedSelector.SelectedItem is WebLoginSlot {Label:"登录位置 2"},
                    "hidden_account_page_suppresses_labels_and_timestamps");
                CaptureVisual(this,Path.Combine(captureDirectory!,"account-privacy.png"));
                WithAutoDialog(()=>ConfirmSaveEntry(identitySlot).ShowDialog(),"取消",dialog=>{
                    string lines=string.Join(" ",Descendants<TextBlock>(dialog).Select(t=>t.Text));
                    Require(lines.Contains("槽位 2") && !lines.Contains("654321") && !lines.Contains("测试角色甲"),
                        "hidden_account_confirmation_preserves_slot_only");
                });
                RenderPage();UpdateLayout();
                var privateSlots=Descendants<ComboBox>(PageHost).Single(b=>AutomationProperties.GetName(b)=="网页登录位置");
                privateSlots.SelectedIndex=0;UpdateLayout();
                Require(hideAccountDetails && state.WebLogins.Current==originalLogins.Current && state.WebLogins.Entries.Contains(extra),
                    "masked_switch_does_not_persist_replacement_names");
                Descendants<Button>(PageHost).Single(b=>Equals(b.Content,"显示账号信息")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                UpdateLayout();
                Require(!hideAccountDetails && MonitorOwner(identitySample).Contains("测试角色甲") &&
                    Descendants<ComboBox>(PageHost).Single(b=>AutomationProperties.GetName(b)=="网页登录位置").Items.Contains(extra),
                    "restore_identity_and_login_labels");
                Require(state.WebLogins.CurrentId==Guid.Empty && BrowserFolder==Path.Combine(store.DirectoryPath,"OfficialBrowser"),
                    "web_login_slot_switch_preserves_default_folder");
                materialTrialActive=true;
                try { Require(!SaveLoginSlot(extra),"web_login_slot_switch_blocked_during_execution"); }
                finally { materialTrialActive=false; }
            }
            finally { state.WebLogins=originalLogins; }
            WithAutoDialog(()=>FindAndOpen("371523088","打开刷图说明"),"知道了");
            WithAutoDialog(()=>FindAndOpen("370997113","打开合成说明"),"知道了");
            catalogQuery="宠物背包";Go("catalog");UpdateLayout();
            CaptureVisual(this,Path.Combine(captureDirectory!,"catalog-links.png"));
        }
        finally
        {
            (catalogQuery,catalogGroup,selectedFeature,routineGroup,routineQuery,inventoryGroup,companionGroup)=old;
        }
    }
    private void WithAutoDialog(Action launch, string? clickLabel, Action<AppDialog>? inspect = null, AppDialog? owner=null)
    {
        bool seen = false; Exception? failure = null;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        timer.Tick += (_, _) =>
        {
            var dialog = Application.Current.Windows.OfType<AppDialog>().FirstOrDefault(w => w.IsVisible && (owner==null || w.Owner==owner));
            if (dialog is null) return;
            timer.Stop(); seen = true;
            try
            {
                dialog.UpdateLayout(); inspect?.Invoke(dialog);
                if (clickLabel==null && dialog.IsVisible)throw new InvalidOperationException("Expected the inspected action to close the dialog");
                if (clickLabel!=null)
                    Descendants<Button>(dialog).Single(b => Equals(b.Content, clickLabel)).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            }
            catch (Exception ex) { failure = ex; dialog.Finish(DialogChoice.Cancel); }
        };
        timer.Start();
        try { launch(); } finally { timer.Stop(); }
        if (!seen || failure is not null) throw new InvalidDataException("Dialog interaction failed: " + clickLabel, failure);
    }
    private async Task CaptureStylePreviews(string theme)
    {
        page = "daily"; RenderPage(); UpdateLayout();
        var anchor = Descendants<Button>(PageHost).Single(b => Equals(b.Content, "批量 ▾"));
        var menu = BuildBatchMenu(); menu.PlacementTarget = anchor; menu.IsOpen = true;
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        CaptureVisual(menu, Path.Combine(captureDirectory!, "batch-menu-" + theme + ".png")); menu.IsOpen = false;
        WithAutoDialog(() => AppDialog.ShowMessage(this, "保存更改后退出？", "你有未保存的更改。", "保存并退出", "不保存退出", "继续编辑"), "继续编辑", dialog => CaptureVisual(dialog, Path.Combine(captureDirectory!, "exit-dialog-" + theme + ".png")));
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }
}
