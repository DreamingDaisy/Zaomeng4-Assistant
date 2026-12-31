using System.Text.Json;
using DreamAssistant.Core;

static class DailyExecutionChecks
{
    static void Require(bool value){if(!value)throw new InvalidOperationException("Daily execution check failed.");}
    static Task Delay(int _,CancellationToken token)=>Task.CompletedTask;
    static TaskInstance Daily(Catalog catalog,string id="RCP-006")
    {var t=id.StartsWith("BTN-")?FeatureOrganization.CreateAction(catalog.Button(id)):catalog.Task(id).Create();t.Enabled=true;return t;}
    static TaskInstance Dungeon(Catalog c)
    {var f=c.Families[0];var r=f.Regions[0];return new() { Kind="dungeon",DefinitionId="DUNGEON",Enabled=true,Dungeon=new() { FamilyId=f.Id,RegionId=r.Id,StageId=r.Stages[0].Id } };}
    public static void Run(Catalog catalog,Action<string,Action> check,string root)
    {
        void Test(string name,Func<Task> f)=>check(name,()=>f().GetAwaiter().GetResult());
        Test("history_full_is_a_clean_stop_without_pending_costs",async()=>
        {
            foreach(bool dungeon in new[]{false,true})
            {
                var backend=new Backend { Full=true };
                var t=dungeon ? Dungeon(catalog) : Daily(catalog);
                var journal=new List<MaterialRunRecord>();
                var result=await new DungeonPlanRunner(backend,journal.Add,_=>{},Delay,backend).RunAsync(new(){Tasks=[t]});
                Require(result.Status=="stopped" && result.Reason!.Contains("重新登录") &&
                    result.Tasks[0].UnknownPointCharges==0 && result.Tasks[0].Status=="stopped");
                if(dungeon)Require(journal.Last().Status=="rejected" && journal.Last().PointStatus=="free" && !journal.Last().Attempted && result.Attempts==0);
                else Require(result.Attempts==0 && result.Tasks[0].DailySteps!.Count==0);
            }
        });
        Test("wanted_rejection_stops_batch_and_alias_but_not_other_board",async()=>
        {
            foreach (var normal in new[]{true,false})
            foreach (var size in new[]{5,6})
            {
                var task = Daily(catalog,normal?"RCP-017":"RCP-018");
                var other = Daily(catalog,normal?"RCP-018":"RCP-017");
                int id=normal?10031:11001;
                var board=normal?"normal":"shenyu";
                var alias=new WantedRow(id,QuestReward.Wanted(id,board)!.TaskName,"",true,"open")
                    .SelectedTask(board) ?? throw new InvalidOperationException("Missing wanted task fixture");
                foreach (var direct in new[]{false,true})
                {
                    var backend=new Backend { WantedSteps=size, RefuseFirst=true };
                    var plan=new RoutinePlan {Tasks=direct?[alias,task,other]:[task,alias,other]};
                    var run=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay,backend).RunAsync(plan);
                    Require(run.Status=="partial" && run.Tasks[0].Attempts==1 && run.Tasks[1].Attempts==0 &&
                        run.Tasks[1].EndReason?.Contains("跳过重复操作")==true && run.Tasks[2].Confirmed==size &&
                        backend.DailyCalls.Count==1+size && run.Tasks.All(DailyHistory.Valid));
                }
            }
        });
        Test("wanted_empty_result_is_one_query_and_skip_without_reward_warning",async()=>
        {
            foreach (var def in new[]{"RCP-017","RCP-018"})
            {
                var b = new Backend { RefuseFirst=true, WantedSteps=6, Refusal="NoMatchingWanted", OverrideCode=0 };
                var tracker = new TaskRewardTracker();
                TaskRewardSummary? summary = null;
                var run=await new DungeonPlanRunner(b,_=>{},r=>summary=tracker.Observe(r)??summary,Delay,b)
                    .RunAsync(new(){Tasks=[Daily(catalog,def)]});
                Require(run.Status=="completed" && run.Confirmed==0 && run.Attempts==1 && b.DailyCalls.Count==1 &&
                    ExecutionPresentation.IsSkipped(run.Tasks.Single()) && run.Stage.Contains("已跳过") &&
                    !run.Stage.Contains("已完成") && !run.Stage.Contains("已用完") &&
                    summary is {Skipped:true} && !summary.Text.Contains("奖励") && !summary.Text.Contains("0 / 1") &&
                    summary.Text.Contains("本次操作未执行") && DailyHistory.Valid(run.Tasks[0]));
            }
        });
        Test("wanted_skip_does_not_stop_independent_actions_or_mask_remote_failures",async()=>
        {
            foreach(var code in new[]{0,500})
            {
                var b = new Backend {RefuseFirst=true,WantedSteps=5,Refusal="NoMatchingWanted",OverrideCode=code};
                var run=await new DungeonPlanRunner(b,_=>{},_=>{},Delay,b)
                    .RunAsync(new(){Tasks=[Daily(catalog,"RCP-017"),Daily(catalog,"RCP-008")]});
                if(code==0)
                    Require(run.Status=="completed" && run.Tasks[1].Confirmed==1 && run.Confirmed==1);
                else
                    Require(run.Status=="uncertain" && run.Tasks[1].Attempts==0);
            }
        });
        check("wanted_empty_board_only_accepts_a_clean_no_action_receipt",()=>
        {
            var flow=DailyExecutionCatalog.Find(Daily(catalog,"RCP-017"))!;
            var row=new DailyStepReply(Guid.NewGuid(),flow.Key,0,"rejected",0,null,"NoMatchingWanted",
                Detail:"本次筛选没有可接取任务，今日剩余 1 次。");
            DailyStepReply Parse(DailyStepReply r)=>OfficialGameAccountAdapter.ParseDailyReply(
                JsonSerializer.SerializeToElement(r,JsonFormat.Options),flow,0,row.RunId);
            Require(Parse(row).Outcome=="NoMatchingWanted");
            foreach(var wrong in new[]{row with {Code=500},row with {Status="confirmed",Code=200},
                row with {Detail=null},row with {Costs=[new("souls",1)]},row with {StopSameOperation=true},
                row with {PointStatus="unknown",PointsSpent=null},row with {UnknownRewardParts=1}})
            {
                try { Parse(wrong); }
                catch(InvalidDataException){continue;}
                throw new InvalidDataException("A skipped selection cannot report settlement or a charge.");
            }
        });
        Test("repeat_action_rejection_stops_current_and_alias_only",async()=>
        {
            foreach (var (first,alias,planSize) in new[]{
                ("RCP-002","BTN-370062311",10),("BTN-370062311","RCP-002",10),
                ("RCP-003","BTN-370062317",10),("BTN-370062317","RCP-003",10),
                ("RCP-012","RCP-012",3),("BTN-371240294","BTN-371240294",200)})
            foreach (int fail in new[]{0,1})
            {
                var b=new Backend { RepeatFixture=true, RejectCall=fail+1 };
                var other=Daily(catalog,"RCP-008");
                var result=await new DungeonPlanRunner(b,_=>{},_=>{},Delay,b).RunAsync(
                    new(){Tasks=[Daily(catalog,first),Daily(catalog,alias),other]});
                var row=result.Tasks[0];
                Require(result.Status=="partial" && row.Attempts==fail+1 && row.Planned==planSize &&
                    row.Confirmed==fail && row.Status==(fail==0?"not-eligible":"partial") &&
                    row.DailySteps![^1].Code==500 && row.EndReason!.Contains("停止") &&
                    result.Tasks[1].Attempts==0 && result.Tasks[1].EndReason!.Contains("跳过重复操作") &&
                    !result.Tasks[1].EndReason!.Contains("周末双倍") && result.Tasks[2].Confirmed==1 &&
                    b.DailyCalls.Count==fail+2 && result.Tasks.All(DailyHistory.Valid));
            }
        });
        Test("repeated_success_and_independent_targets_still_run",async()=>
        {
            var b=new Backend { RepeatFixture=true };
            var runner=new DungeonPlanRunner(b,_=>{},_=>{},Delay,b);
            var result=await runner.RunAsync(new(){Tasks=[Daily(catalog,"RCP-002"),Daily(catalog,"RCP-003"),
                Daily(catalog,"RCP-012"),Daily(catalog,"BTN-371240294")]});
            Require(result.Status=="completed" && result.Confirmed==223);
            foreach(var t in new[]{Daily(catalog,"RCP-001"),DailyExecutionCatalog.CreateFreeGuardian(catalog)})
            {
                var backend=new Backend {RepeatFixture=true,RefuseFirst=true};
                var run=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay,backend).RunAsync(new(){Tasks=[t]});
                var n=t.DefinitionId=="RCP-001"?3:4;
                Require(run.Status=="partial" && run.Attempts==n && run.Confirmed==n-1);
            }
        });
        Test("local_team_check_allows_another_row_but_server_completion_stops_duplicates",async()=>
        {
            foreach(var (reason,code,remote) in new[]{("PetTeamInvalid",0,false),("ConditionNotMet",0,false),
                ("ConditionNotMet",0,true),("AlreadyCompleted",500,true)})
            {
                var b=new Backend {RepeatFixture=true,RefuseFirst=true,Refusal=reason,OverrideCode=code,RemoteStop=remote};
                var run=await new DungeonPlanRunner(b,_=>{},_=>{},Delay,b).RunAsync(
                    new(){Tasks=[Daily(catalog,"RCP-003"),Daily(catalog,"BTN-370062317")]});
                Require(run.Tasks[0].Attempts==1 && run.Tasks[1].Attempts==(remote?0:10) &&
                    (run.Status=="completed")== (reason=="AlreadyCompleted"));
            }
        });
        check("pet_arena_stop_flag_requires_an_actual_refusal",()=>
        {
            var flow=DailyExecutionCatalog.Find(Daily(catalog,"RCP-003"))!;
            var id=Guid.NewGuid();
            var row=new DailyStepReply(id,flow.Key,0,"rejected",0,null,"ConditionNotMet"){StopSameOperation=true};
            DailyStepReply Parse(DailyStepReply value)=>OfficialGameAccountAdapter.ParseDailyReply(
                JsonSerializer.SerializeToElement(value,JsonFormat.Options),flow,0,id);
            Require(Parse(row).StopSameOperation);
            try { Parse(row with { Status="confirmed",Code=200,Outcome=null }); }
            catch(InvalidDataException){ return; }
            throw new InvalidOperationException("Accepted a stop marker on a successful operation.");
        });
        Test("repeat_refusal_honors_stop_or_skip_and_resets_each_run",async()=>
        {
            foreach(var policy in new[]{"stop","skip"})
            {
                var b=new Backend {RepeatFixture=true,RefuseFirst=true,Refusal="InsufficientResources"};
                var row=Daily(catalog,"BTN-371240294");row.Settings.OnInsufficient=policy;
                var plan=new RoutinePlan {Tasks=[row,row.Copy(),Daily(catalog,"RCP-008")]};
                var result=await new DungeonPlanRunner(b,_=>{},_=>{},Delay,b).RunAsync(plan);
                Require(result.Status=="partial" && result.Tasks[0].Attempts==1 &&
                    result.Tasks[1].Attempts==0 && result.Tasks[2].Confirmed==(policy=="stop"?0:1));
                var again=await new DungeonPlanRunner(b,_=>{},_=>{},Delay,b).RunAsync(new(){Tasks=[row]});
                Require(again.Status=="completed" && again.Confirmed==200);
            }
        });
        Test("unverified_purchase_or_quest_cannot_resume_on_balance_refresh_alone",async()=>
        {
            foreach(var task in new[]{Daily(catalog,"BTN-371240294"),
                new DailyQuest(20002,"测试日常","daily",true,true,"","").Draft("claim"),
                new DailyQuest(110071,"测试支线","side",true,true,"","").Draft("claim")})
            {
                var b=new Backend {Recover=true,UnknownAt=0};
                var result=await new DungeonPlanRunner(b,_=>{},_=>{},Delay,b).RunAsync(
                    new(){Tasks=[task,Daily(catalog,"RCP-008")]});
                Require(result.Status=="uncertain" && result.Tasks[1].Attempts==0 && b.Refreshes==0);
            }
        });
        Test("selected_quest_rejects_other_quest_receipt_before_journaling_rewards",async()=>
        {
            foreach (var target in new[]{20002,110071})
            foreach (var mismatch in new[]{false,true})
            {
                var task=new DailyQuest(target,"测试",target==20002?"daily":"side",true,true,"","").Draft("claim");
                var b=new Backend {QuestId=mismatch?20004:target};
                var result=await new DungeonPlanRunner(b,_=>{},_=>{},Delay,b).RunAsync(
                    new(){Tasks=[task,Daily(catalog,"RCP-008")]});
                var step=result.Tasks[0].DailySteps!.Single();
                if(mismatch)
                    Require(result.Status=="uncertain" && result.Confirmed==0 && result.Drops.Count==0 &&
                        step.QuestReceipt==null && step.Rewards==null && step.Detail!.Contains("编号") &&
                        result.Tasks[1].Attempts==0);
                else Require(result.Status=="completed" && step.QuestReceipt?.TaskId==target);
            }
        });
        check("wanted_and_weekend_details_show_one_reason_with_original_code",()=>
        {
            foreach(var stage in new[]{"普通悬赏 #10031 · 接取被拒绝","神域悬赏 · 查询列表被拒绝","周末双倍领取被拒","游戏未接受本次操作"})
            {
                var step=new DailyStepRecord(Guid.NewGuid(),"执行","rejected",500,null,"ConditionNotMet",
                    Detail:stage+"（代码 500），请核对。");
                var line=ExecutionPresentation.StepLine(step);
                Require(line.Contains(stage) && line.Split("500").Length==2 && !line.Contains("游戏未接受操作"));
                Require(ExecutionPresentation.StepLine(step with {Detail=null}).Contains("游戏未接受操作（代码 500）"));
            }
        });
        Test("wanted_partial_and_no_attempts_never_repeat_selection",async()=>
        {
            foreach (var outcome in new[]{"Partial","StateUnverified","AlreadyCompleted","NoAvailableAttempts"})
            {
                var b=new Backend { WantedSteps=6, RefuseFirst=true, Refusal=outcome };
                var run=await new DungeonPlanRunner(b,_=>{},_=>{},Delay,b).RunAsync(new(){Tasks=[Daily(catalog,"RCP-018")]});
                Require(b.DailyCalls.Count==1 && run.Tasks[0].Attempts==1 &&
                    (run.Status=="completed")== (outcome is "AlreadyCompleted" or "NoAvailableAttempts"));
            }
        });
        Test("weekend_refusal_does_not_reclaim_or_block_unrelated_daily",async()=>
        {
            var b=new Backend {RefuseFirst=true};
            var t=Daily(catalog,"BTN-370062323");
            var run=await new DungeonPlanRunner(b,_=>{},_=>{},Delay,b).RunAsync(
                new(){Tasks=[t,t.Copy(),Daily(catalog,"RCP-006")]});
            Require(run.Status=="partial" && run.Tasks[0].Attempts==1 && run.Tasks[1].Attempts==0 &&
                run.Tasks[1].EndReason?.Contains("周末双倍")==true && run.Tasks[2].Confirmed>0);
        });
        Test("native_competition_defaults_add_no_extra_round_delay",async()=>
        {
            foreach(var id in new[]{"RCP-002","RCP-003","BTN-370062311","BTN-370062317"})
            {
                var task=Daily(catalog,id);Require(task.Settings.BetweenRoundsMs==0);
                task.Settings.BetweenRoundsMs=123;Require(task.Copy().Settings.BetweenRoundsMs==123);
            }
            Require(Daily(catalog,"RCP-001").Settings.BetweenRoundsMs==1000);
            await Task.CompletedTask;
        });
        Test("daily_all_seven_bindings_share_source_flows_and_standalone_snapshot",async()=>
        {
            Require(DailyExecutionCatalog.Workflows.Count==6 && DailyExecutionCatalog.Workflows.Sum(f=>f.Bindings.Count)==7);
            foreach(var b in DailyExecutionCatalog.Workflows.SelectMany(f=>f.Bindings))
            {
                var t=Daily(catalog,b.DefinitionId);var flow=DailyExecutionCatalog.Find(t)!;var backend=new Backend();
                var result=await new DungeonPlanRunner(backend,_=>throw new Exception("daily must not create dungeon"),_=>{},Delay,backend).RunAsync(new() { Tasks=[t] });
                Require(result.Status=="completed" && result.Confirmed==flow.Steps.Count && backend.DailyCalls.Count==flow.Steps.Count && backend.Entries==0);
                Require(result.Tasks[0].DailySteps!.All(s=>s.Status=="confirmed"));
            }
        });
        Test("daily_recipe_and_shortcut_cover_all_24_steps",async()=>
        {
            foreach(var pair in new[]{("RCP-006",24),("BTN-370062326",24)})
            {
                var t=Daily(catalog,pair.Item1);var backend=new Backend();
                var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay,backend).RunAsync(new() { Tasks=[t] });
                Require(result.Confirmed==pair.Item2 && result.Tasks[0].Planned==pair.Item2);
            }
        });
        Test("adventure_claim_then_stock_uses_two_ordered_invocations",async()=>
        {
            foreach(var board in new[]{4399,9981,2026})
            foreach(var code in new[]{200,0,500})
            {
                var backend=new Backend { RepeatFixture=true,RefuseFirst=code!=200,Refusal=code==0?"AlreadyCompleted":"ConditionNotMet",OverrideCode=code };
                var row=Daily(catalog,"RCP-008");
                DailyExecutionCatalog.NewAdventure(row);
                row.Enabled=true;row.Daily.AllowItems=true;row.Daily.ItemLimit=9999;
                row.Daily.AdventureBoard=board;
                var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay,backend).RunAsync(new(){Tasks=[row]});
                var task=result.Tasks.Single();
                Require(backend.AdventureStages.Select(x=>x.Mode).SequenceEqual(code==500 ? new[]{"claim-stock"} : new[]{"claim-stock","stock"}));
                Require(backend.AdventureStages.All(x=>x.Board==board) && backend.AdventureStages.Select(x=>x.Id).Distinct().Count()==backend.AdventureStages.Count);
                Require(backend.DailyCalls.Count==(code==500?1:4) && task.Confirmed==(code==500 ? 0:code==0 ? 3:4) &&
                        task.Planned==task.Attempts && DailyHistory.Valid(task));
            }
        });
        Test("dice_shortage_policy_applies_only_to_rolls_on_all_boards",async()=>
        {
            foreach(var id in new[]{"RCP-008","BTN-370062314"})
            foreach(var board in new[]{4399,9981,2026})
            foreach(var mode in new[]{"roll","stock","claim-roll","claim-stock"})
            foreach(var policy in new[]{"stop","skip"})
            foreach(int alreadyRolled in new[]{0,1})
            {
                var row=Daily(catalog,id);
                row.Daily.AdventureMode=mode;row.Daily.AdventureBoard=board;
                row.Daily.AllowItems=true;row.Daily.Count=row.Daily.ItemLimit=3;
                row.Settings.OnInsufficient=policy;
                int confirmed=(mode.StartsWith("claim-")?1:0)+alreadyRolled;
                var backend=new Backend { RepeatFixture=true,RejectCall=confirmed+1,Refusal="NoAvailableAttempts" };
                var next=Daily(catalog,"RCP-004");
                var run=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay,backend).RunAsync(new(){Tasks=[row,next]});
                var task=run.Tasks[0];
                Require(DailyHistory.Valid(task) && task.Confirmed==confirmed && task.Attempts==confirmed+1);
                if(policy=="stop")
                    Require(run.Status=="partial" && run.Reason?.Contains("骰子不足")==true &&
                        task.Status=="insufficient" && run.Tasks[1].Attempts==0 && backend.DailyCalls.Count==confirmed+1);
                else Require(run.Status=="completed" && task.Status=="completed" && run.Tasks[1].Confirmed==1);
            }
        });
        Test("free_claim_and_arena_skip_do_not_trigger_dice_shortage_policy",async()=>
        {
            foreach(var id in new[]{"RCP-008","BTN-370062314","RCP-002","RCP-003"})
            {
                var task=Daily(catalog,id);task.Settings.OnInsufficient="stop";
                var backend=new Backend { RepeatFixture=true,RefuseFirst=true,Refusal="NoAvailableAttempts" };
                var run=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay,backend).RunAsync(
                    new(){Tasks=[task,Daily(catalog,"RCP-004")]});
                Require(run.Status=="completed" && run.Tasks[1].Confirmed==1 && ExecutionPresentation.IsSkipped(run.Tasks[0]));
            }
            foreach(var mode in new[]{"claim-roll","claim-stock"})
            {
                var task=Daily(catalog,"RCP-008");
                task.Daily.AdventureMode=mode;task.Daily.AllowItems=true;
                task.Daily.Count=task.Daily.ItemLimit=3;task.Settings.OnInsufficient="stop";
                var backend=new Backend {RepeatFixture=true,RefuseFirst=true,Refusal="AlreadyCompleted"};
                var run=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay,backend).RunAsync(
                    new(){Tasks=[task,Daily(catalog,"RCP-004")]});
                Require(run.Status=="completed" && run.Tasks[0].Confirmed==3 && run.Tasks[1].Confirmed==1);
            }
        });
        Test("adventure_rolls_after_local_skip_but_never_after_refusal",async()=>
        {
            foreach (var code in new[]{0,500})
            {
                var backend=new Backend {RepeatFixture=true,RefuseFirst=true,Refusal=code==0?"AlreadyCompleted":"ConditionNotMet",OverrideCode=code};
                var row=Daily(catalog,"RCP-008");
                row.Daily.AdventureMode="claim-roll";row.Daily.AllowItems=true;
                row.Daily.Count=row.Daily.ItemLimit=2;
                var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay,backend).RunAsync(new(){Tasks=[row]});
                Require(backend.DailyCalls.Count==(code==0?3:1) && result.Tasks.Single().Confirmed==(code==0?2:0));
            }
        });
        Test("liveness_local_skip_preserves_following_steps_and_journal",async()=>
        {
            foreach (string id in new[]{"RCP-006","BTN-370062326"})
            {
                var backend=new Backend {RefuseFirst=true,Refusal="LivenessSkipped",OverrideCode=0};
                var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay,backend).RunAsync(new() {Tasks=[Daily(catalog,id)]});
                var task=result.Tasks.Single();
                Require(result.Status=="completed" && task.Confirmed==23 && backend.DailyCalls.Count==24 &&
                    task.DailySteps![0].Outcome=="LivenessSkipped" && DailyHistory.Valid(task));
            }
        });
        Test("liveness_uncertain_receipt_blocks_both_aliases_only_for_this_batch",async()=>
        {
            string[] entries=["RCP-006","BTN-370062326"];
            foreach(var first in entries)
            foreach(var second in entries)
            foreach(var lost in new[]{0,15,16})
            {
                var b=new Backend {UnknownAt=lost,Recover=true};
                b.OnRefresh=()=>b.UnknownAt=-1;
                var result=await new DungeonPlanRunner(b,_=>{},_=>{},Delay,b)
                    .RunAsync(new(){Tasks=[Daily(catalog,first),Daily(catalog,second),Daily(catalog,"RCP-008")]});
                Require(result.Status=="partial" && b.Refreshes==1 && result.Tasks[0].Status=="uncertain" &&
                    result.Tasks[1] is {Attempts:0,Status:"not-eligible"} && result.Tasks[2].Confirmed==1 &&
                    b.DailyCalls.Count==lost+2);
                var next=await new DungeonPlanRunner(b,_=>{},_=>{},Delay,b)
                    .RunAsync(new(){Tasks=[Daily(catalog,second)]});
                Require(next.Status=="completed" && next.Confirmed==24);
            }
        });
        Test("sparse_liveness_both_entries_collect_four_and_skip_twenty",async()=>
        {
            foreach(var id in new[]{"RCP-006","BTN-370062326"})
            {
                var backend=new Backend {SparseTable=true};
                var tracker=new TaskRewardTracker();
                TaskRewardSummary? summary=null;
                var run=await new DungeonPlanRunner(backend,_=>{},r=>summary=tracker.Observe(r)??summary,Delay,backend)
                    .RunAsync(new(){Tasks=[Daily(catalog,id)]});
                var task=run.Tasks.Single();
                Require(run.Status=="completed" && task.Attempts==24 && task.Confirmed==4 &&
                    DailyHistory.Valid(task) && ExecutionPresentation.MissingLivenessChecks(run)==0 &&
                    ExecutionPresentation.RunTone(run)==OutputTone.Success && summary?.Tone==OutputTone.Success &&
                    summary.Text.Contains("已提交 4 次") && summary.Text.Contains("宝石结晶 × 5") &&
                    !summary.Text.Contains("待核实") && !summary.Text.Contains("未发送领取请求"));
            }
        });
        Test("liveness_partial_readback_retains_counts_and_never_misreports_a_claim",async()=>
        {
            foreach(var id in new[]{"RCP-006","BTN-370062326"})
            foreach(var n in new[]{0,1,23})
            {
                var b=new Backend {MissingLiveness=n};
                var tracker=new TaskRewardTracker();
                TaskRewardSummary? summary=null;
                var result=await new DungeonPlanRunner(b,_=>{},r=>summary=tracker.Observe(r)??summary,Delay,b)
                    .RunAsync(new(){Tasks=[Daily(catalog,id)]});
                var row=result.Tasks.Single();
                Require(row.Attempts==24 && DailyHistory.Valid(row) && b.Refreshes==0 && summary!=null);
                string text=summary!.Text;
                Require(summary.Tone==(n==0 ? OutputTone.Info : OutputTone.Review) &&
                    summary.Tone==ExecutionPresentation.RunTone(result));
                if(n==0)
                    Require(result.Status=="completed" && ExecutionPresentation.IsSkipped(row) &&
                        !text.Contains("待核实") && text.Contains("已提交 0 次"));
                else
                {
                    Require(result.Status=="partial" && result.Stage.Contains($"{n} 项待核实") &&
                        !ExecutionPresentation.IsSkipped(row) &&
                        ExecutionPresentation.Progress(result).Contains($"{n} 项待核实") &&
                        ExecutionPresentation.TaskLine(row).Contains($"{n} 项待核实") &&
                        text.Contains($"{n} 项待核实") && text.Contains(n==1?"已提交 1 次":"已提交 0 次"));
                    Require(n==1 ? row.Confirmed==1 && row.Status=="partial" :
                        row.Confirmed==0 && summary.NoSettlement && !text.Contains("累计收益"));
                }
            }
        });
        check("liveness_missing_preflight_marker_rejects_other_workflows_and_remote_results",()=>
        {
            var flow=DailyExecutionCatalog.Find(Daily(catalog))!;
            var other=DailyExecutionCatalog.Find(Daily(catalog,"RCP-008"))!;
            var row=new DailyStepReply(Guid.NewGuid(),flow.Key,0,"rejected",0,null,"StateUnverified",
                Detail:"记录不完整"){ContinueLiveness=true};
            DailyStepReply Parse(DailyStepReply r,DailyWorkflow source) =>
                OfficialGameAccountAdapter.ParseDailyReply(JsonSerializer.SerializeToElement(r,JsonFormat.Options),source,0,r.RunId);
            Require(Parse(row,flow).ContinueLiveness);
            foreach(var invalid in new[]{row with {Code=500},row with {Outcome="AlreadyCompleted"},
                row with {StopSameOperation=true},row with {PointsSpent=2},row with {Status="uncertain",Code=null},
                row with {Workflow=other.Key}})
            {
                bool rejected=false;
                try{Parse(invalid,invalid.Workflow==other.Key?other:flow);}catch(InvalidDataException){rejected=true;}
                Require(rejected);
            }
        });
        Test("daily_mixed_queue_preserves_order_and_combines_actual_rewards",async()=>
        {
            var backend=new Backend();var ids=new[]{Daily(catalog,"RCP-008"),Dungeon(catalog),Daily(catalog,"BTN-370062322")};
            var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay,backend).RunAsync(new() { Tasks=ids.ToList() });
            Require(result.Status=="completed" && result.Tasks.Select(t=>t.TaskId).SequenceEqual(ids.Select(t=>t.InstanceId)));
            Require(backend.Order.SequenceEqual(new[]{"grid-dice","dungeon","vip-daily"}) && result.Drops.Single().Quantity==6);
        });
        Test("daily_pending_journal_precedes_mutation_and_source_edits_do_not_change_queue",async()=>
        {
            var backend=new Backend();var source=new RoutinePlan { Tasks=[Daily(catalog)] };DungeonExecutionRecord? persisted=null;
            backend.BeforeDaily=()=>{Require(persisted?.Tasks[0].DailySteps?.Last().Status=="pending");source.Tasks.Clear();};
            var result=await new DungeonPlanRunner(backend,_=>{},r=>persisted=r,Delay,backend).RunAsync(source);
            Require(result.Confirmed==24 && source.Tasks.Count==0);
        });
        Test("daily_rejected_steps_remain_rejected_and_other_claims_continue",async()=>
        {
            var backend=new Backend { RejectAt=3 };var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay,backend).RunAsync(new() { Tasks=[Daily(catalog),Daily(catalog,"RCP-008")] });
            Require(result.Status=="partial" && result.Tasks[0].Status=="partial" && result.Tasks[0].Confirmed==23 && result.Tasks[1].Status=="completed");
            Require(result.Tasks[0].DailySteps![3].Status=="rejected" && result.Tasks[0].DailySteps![3].Rewards is null);
        });
        Test("daily_unknown_or_lost_reply_stops_whole_queue_without_retry",async()=>
        {
            foreach(bool throws in new[]{false,true})
            {
                var backend=new Backend { UnknownAt=2,Throw=throws };var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay,backend).RunAsync(new() { Tasks=[Daily(catalog),Dungeon(catalog)] });
                Require(result.Status=="uncertain" && backend.DailyCalls.Count==3 && backend.Entries==0 && result.Tasks[1].Status=="waiting");
                Require(result.Tasks[0].DailySteps![2].Status=="uncertain" && result.Confirmed==2 && result.Drops.Single().Quantity==4);
            }
        });
        Test("daily_shop_uncertain_refresh_then_skip_alias_and_continue",async()=>
        {
            foreach(var scenario in new[]{"ok","failed","stop","points"})
            {
                var backend=new Backend{UnknownAt=0,Recover=scenario!="failed"};
                var shop=Daily(catalog,"BTN-370062315");
                if(scenario=="points"){shop.Settings.AllowPointCurrency=true;shop.Settings.PointBudget=100;}
                DungeonExecutionRecord? written=null;
                var runner=new DungeonPlanRunner(backend,_=>{},r=>written=r,Delay,backend);
                backend.OnRefresh=()=>{
                    Require(written?.Tasks[0].Status=="uncertain");
                    backend.UnknownAt=-1;
                    if(scenario=="stop")runner.RequestStop();
                };
                var result=await runner.RunAsync(new(){Tasks=[shop,Daily(catalog,"RCP-005"),Daily(catalog,"BTN-370062317")]});
                if(scenario=="ok")
                {
                    Require(result.Status=="partial" && result.Tasks[0].Status=="uncertain" &&
                        result.Tasks[1].Attempts==0 && result.Tasks[1].EndReason!.Contains("跳过") &&
                        result.Tasks[2].Status=="completed" && backend.DailyCalls.Count==2 && backend.Refreshes==1);
                }
                else Require(result.Status=="uncertain" && result.Tasks[2].Attempts==0 &&
                    backend.DailyCalls.Count==1 && backend.Refreshes==(scenario=="points"?0:1));
            }
        });
        Test("uncertain_league_buff_skips_shared_allowance_but_not_donation",async()=>
        {
            string[] buffs=["BTN-370777457","BTN-370777458","BTN-370777459","BTN-370777460"];
            foreach(var first in buffs)
            {
                var backend=new Backend {UnknownAt=0,Recover=true};
                backend.OnRefresh=()=>backend.UnknownAt=-1;
                var runner=new DungeonPlanRunner(backend,_=>{},_=>{},Delay,backend);
                var result=await runner.RunAsync(new(){Tasks=[
                    Daily(catalog,first), Daily(catalog,"BTN-370062312"),
                    ..buffs.Select(id=>Daily(catalog,id)), Daily(catalog,"BTN-370062317")]});
                Require(result.Status=="partial" && result.Tasks[0].Status=="uncertain" &&
                    result.Tasks[1].Status=="completed" && result.Tasks[^1].Status=="completed" &&
                    result.Tasks.Skip(2).Take(4).All(t=>t.Attempts==0 && t.Status=="not-eligible" &&
                        t.EndReason?.Contains("跳过其余联盟增益")==true) &&
                    backend.DailyCalls.Count==3 && backend.Refreshes==1);
            }
            var normal=new Backend();
            var completed=await new DungeonPlanRunner(normal,_=>{},_=>{},Delay,normal)
                .RunAsync(new(){Tasks=buffs.Select(id=>Daily(catalog,id)).ToList()});
            Require(completed.Status=="completed" && normal.DailyCalls.Count==4 && normal.Refreshes==0);
        });
        Test("maze_stops_on_prize_or_refusal_and_skips_duplicate_entry",async()=>
        {
            foreach(var scenario in new[]{"prize","opened","finished","refused","uncertain"})
            {
                var backend=new Backend {MazeScenario=scenario,Recover=true};
                var runner=new DungeonPlanRunner(backend,_=>{},_=>{},Delay,backend,
                    ()=>new RoutineMoment(new DateTimeOffset(2026,12,26,12,0,0,TimeSpan.FromHours(8))));
                var result=await runner.RunAsync(new(){Tasks=[
                    Daily(catalog,"RCP-009"),Daily(catalog,"BTN-370062318"),Daily(catalog,"BTN-370062312")]});
                bool awarded=scenario is "prize" or "opened";
                Require(result.Tasks[0].Attempts==(scenario=="opened"?2:1) && result.Tasks[1].Attempts==0 &&
                    result.Tasks[2].Status=="completed" && backend.DailyCalls.Count==(scenario=="opened"?3:2));
                Require(result.Drops.Any(d=>d.ItemId==197100003 && d.Quantity==1)==awarded &&
                    result.Status==(scenario is "refused" or "uncertain"?"partial":"completed") &&
                    backend.Refreshes==(scenario=="uncertain"?1:0));
            }
        });
        Test("daily_stop_waits_for_inflight_reply_then_starts_no_more_steps",async()=>
        {
            var backend=new Backend();DungeonPlanRunner? runner=null;backend.BeforeDaily=()=>runner!.RequestStop();
            runner=new(backend,_=>{},_=>{},Delay,backend);var result=await runner.RunAsync(new() { Tasks=[Daily(catalog),Dungeon(catalog)] });
            Require(result.Status=="stopped" && backend.DailyCalls.Count==1 && result.Confirmed==1 && backend.Entries==0);
        });
        Test("daily_stop_before_send_removes_unsent_pending_marker",async()=>
        {
            var backend=new Backend();var runner=new DungeonPlanRunner(backend,_=>{},_=>{},Delay,backend);
            runner.Changed+=r=>{if(r.Tasks[0].Attempts>0)runner.RequestStop();};
            var result=await runner.RunAsync(new() { Tasks=[Daily(catalog)] });
            Require(result.Status=="stopped" && backend.DailyCalls.Count==0 && result.Attempts==0 && result.Tasks[0].DailySteps!.Count==0);
        });
        Test("daily_journal_failure_blocks_request_and_unsupported_plan_blocks_all",async()=>
        {
            var backend=new Backend();
            try{await new DungeonPlanRunner(backend,_=>{},_=>throw new IOException("fixture"),Delay,backend).RunAsync(new() { Tasks=[Daily(catalog)] });}catch(IOException){}
            Require(backend.DailyCalls.Count==0);
            try{await new DungeonPlanRunner(backend,_=>{},_=>{},Delay,backend).RunAsync(new() { Tasks=[Daily(catalog,"RCP-008"),new TaskInstance { DefinitionId="RCP-unsupported",Enabled=true }] });throw new Exception("accepted unsupported");}
            catch(InvalidOperationException){}
            Require(backend.DailyCalls.Count==0);
        });
        check("daily_parser_rejects_mismatch_missing_fields_and_invalid_rewards",()=>
        {
            var flow=DailyExecutionCatalog.Workflows[0];var id=Guid.NewGuid();var good=new DailyStepReply(id,flow.Key,0,"confirmed",200,[new(102000015,"桃木枝",2)]);
            var parsed=OfficialGameAccountAdapter.ParseDailyReply(JsonSerializer.SerializeToElement(good,JsonFormat.Options),flow,0,id);Require(parsed.Rewards!.Single().Quantity==2);
            foreach(var bad in new[]{good with { RunId=Guid.NewGuid() },good with { Step=1 },good with { Code=500 },good with { Status="uncertain" },good with { Rewards=[new(1,"bad",0)] }})
            {try{OfficialGameAccountAdapter.ParseDailyReply(JsonSerializer.SerializeToElement(bad,JsonFormat.Options),flow,0,id);throw new Exception("bad accepted");}catch(InvalidDataException){}}
            var obj=JsonSerializer.SerializeToNode(good,JsonFormat.Options)!.AsObject();obj.Remove("rewards");
            try{OfficialGameAccountAdapter.ParseDailyReply(JsonSerializer.SerializeToElement(obj),flow,0,id);throw new Exception("missing accepted");}catch(InvalidDataException){}
        });
        Test("secret_shop_goal_price_or_unknown_quote_does_not_repeat",async()=>
        {
            foreach(var outcome in new[]{"AlreadyCompleted","NoAvailableAttempts","StateUnverified"})
            {
                var backend=new Backend {ShopSkip=outcome};
                var run=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay,backend).RunAsync(
                    new(){Tasks=[Daily(catalog,"RCP-005"),Daily(catalog,"RCP-008")]});
                Require(run.Tasks[0].Attempts==1 && run.Tasks[1].Confirmed==1 &&
                    run.Tasks[0].Confirmed==0 && run.Tasks[0].Planned==1 && backend.DailyCalls.Count==2);
                Require(!ExecutionPresentation.TaskState(run.Tasks[0]).Contains("挑战"));
            }
        });
        Test("daily_history_roundtrip_interrupted_pending_and_unknown_reward_are_distinct",async()=>
        {
            var journal=new DungeonExecutionJournal(Path.Combine(root,"daily-history-"+Guid.NewGuid().ToString("N")));var backend=new Backend { NoRewards=true };
            var result=await new DungeonPlanRunner(backend,_=>{},journal.Write,Delay,backend).RunAsync(new() { Tasks=[Daily(catalog,"RCP-008")] });
            Require(result.UnknownDropRounds==0 && result.UnknownDailyParts==1 && journal.Read().Single().Tasks[0].DailySteps!.Single().Rewards is null);
            var task=result.Tasks[0] with { Status="running",Confirmed=0,DailySteps=[new(Guid.NewGuid(),"领取步骤","pending",null,null)] };
            journal.Write(result with { EndedAt=null,Status="running",Tasks=[task] });
            var read=journal.Read().Single();Require(read.Status=="uncertain" && read.Tasks[0].DailySteps!.Single().Status=="uncertain");
        });
    }
    sealed class Backend:IDailyStepBackend,IDungeonRoundBackend
    {
        public bool Full;
        public bool SparseTable;
        public int MissingLiveness=-1;
        public string? MazeScenario, ShopSkip;
        public int WantedSteps,QuestId,RejectCall;
        public int? OverrideCode;
        public readonly List<(string Mode,int Board,Guid Id)> AdventureStages=[];
        public bool RepeatFixture,RemoteStop;
        public bool RefuseFirst;
        public string Refusal="ConditionNotMet";
        public Task<DailyWorkflow> PrepareAsync(TaskInstance task,Guid executionId,CancellationToken token)
        {
            var flow=DailyExecutionCatalog.Find(task)!;
            if(RepeatFixture)
            {
                var op=DailyExecutionCatalog.Definition(task)?.Operation;
                if(task.Daily.AdventureMode is { } mode)
                    AdventureStages.Add((mode,DailyExecutionCatalog.Board(task),executionId));
                var count=op switch
                {
                    "spend-souls" or "arena" or "pet-arena" or "likes" => DailyExecutionCatalog.Definition(task)!.DefaultCount,
                    "dice-4399" or "dice-9981" or "dice-2026" when task.Daily.AdventureMode=="stock"=>3,
                    "dice-4399" or "dice-9981" or "dice-2026" when task.Daily.AdventureMode is "claim-roll" or "roll" =>
                        Math.Min(task.Daily.Count,task.Daily.ItemLimit)+(task.Daily.AdventureMode=="claim-roll"?1:0),
                    _ when task.DefinitionId=="RCP-001"=>3,
                    _ when DailyExecutionCatalog.IsAllGuardian(task)=>4,
                    _=>0
                };
                if(count>0)flow=flow with {Steps=Enumerable.Repeat(flow.Steps[0],count).ToArray()};
            }
            if(WantedSteps>0 && task.DefinitionId is "RCP-017" or "RCP-018")
                flow=flow with {Key="wanted-test",Steps=Enumerable.Repeat(flow.Steps[0],WantedSteps).ToArray()};
            if(ShopSkip!=null && DailyExecutionCatalog.Definition(task)?.Operation=="secret-shop")
                flow=flow with {Key="shop-test",Steps=Enumerable.Repeat(flow.Steps[0],3).ToArray()};
            if(MazeScenario!=null && DailyExecutionCatalog.Definition(task)?.Operation=="maze")
                flow=flow with {Key="maze-test",Steps=Enumerable.Repeat(flow.Steps[0],3).ToArray()};
            return Task.FromResult(flow);
        }
        public bool Recover;public int Refreshes;public Action? OnRefresh;
        public Task<bool> RefreshSameSaveAsync(CancellationToken token)
        {Refreshes++;OnRefresh?.Invoke();return Task.FromResult(Recover);}
        public int RejectAt=-1,UnknownAt=-1,Entries;public bool Throw,NoRewards;public Action? BeforeDaily;
        public List<int> DailyCalls=[];public List<string> Order=[];
        public Task<DailyStepReply> ExecuteAsync(DailyWorkflow flow,int step,Guid execution,Guid id,CancellationToken token)
        {
            if(Full)throw new SessionHistoryFullException();
            DailyCalls.Add(step);if(step==0)Order.Add(flow.Key);BeforeDaily?.Invoke();
            if(SparseTable)
                return Task.FromResult(step is 0 or 11 or 13 or 17
                    ? new DailyStepReply(id,flow.Key,step,"confirmed",200,step==17?[new(173000001,"宝石结晶",5)]:[])
                    : new DailyStepReply(id,flow.Key,step,"rejected",0,null,"LivenessSkipped",Detail:"未发送领取请求，已跳过。"));
            if(MissingLiveness>=0)
            {
                if(MissingLiveness==1 && step==1)
                    return Task.FromResult(new DailyStepReply(id,flow.Key,step,"confirmed",200,[]));
                bool missing=step<MissingLiveness;
                return Task.FromResult(new DailyStepReply(id,flow.Key,step,"rejected",0,null,
                    missing?"StateUnverified":"LivenessSkipped",Detail:missing?"记录缺失":"未达标"){ContinueLiveness=missing});
            }
            if(RefuseFirst && DailyCalls.Count==1 || DailyCalls.Count==RejectCall)
                return Task.FromResult(new DailyStepReply(id,flow.Key,step,"rejected",
                    OverrideCode ?? (Refusal is "AlreadyCompleted" or "NoAvailableAttempts" ? 0 : 500),null,Refusal,Detail:"本次操作未执行。"){StopSameOperation=RemoteStop});
            if(QuestId>0 && DailyCalls.Count==1)
            {
                MaterialDrop[] items=[new(102000015,"桃木枝",2)];
                return Task.FromResult(new DailyStepReply(id,flow.Key,step,"confirmed",200,items,
                    QuestReceipt:new(QuestId,40002,items)));
            }
            if(flow.Key=="shop-test")
                return Task.FromResult(new DailyStepReply(id,flow.Key,step,"rejected",0,null,ShopSkip,Detail:"库存或今日购买条件提示"));
            if(flow.Key=="maze-test")
            {
                DailyStepReply reply=MazeScenario switch
                {
                    "opened" when step==0=>new(id,flow.Key,step,"rejected",0,null,"AlreadyCompleted"),
                    "finished"=>new(id,flow.Key,step,"rejected",0,null,"NoAvailableAttempts"),
                    "refused"=>new(id,flow.Key,step,"rejected",500,null,"ConditionNotMet"),
                    "uncertain"=>new(id,flow.Key,step,"uncertain",null,null,"StateUnverified"),
                    _=>new(id,flow.Key,step,"confirmed",200,[new(197100003,"迷宫宝箱",1)])
                };
                return Task.FromResult(reply);
            }
            if(step==UnknownAt && Throw)throw new IOException("fixture lost reply");
            var status=step==UnknownAt?"uncertain":step==RejectAt?"rejected":"confirmed";
            return Task.FromResult(new DailyStepReply(id,flow.Key,step,status,status=="confirmed"?200:status=="rejected"?500:null,status=="confirmed" && !NoRewards?[new(102000015,"桃木枝",2)]:null));
        }
        public Task<DungeonRoundPermit> PreflightAsync(ExecutableDungeon map,ExecutionSettings settings,CancellationToken token)=>Task.FromResult(DungeonRoundPermit.Free);
        public Task<MaterialTrialReply> BeginAsync(ExecutableDungeon map,Guid id,CancellationToken token){if(Full)throw new SessionHistoryFullException();Entries++;Order.Add("dungeon");return Task.FromResult(new MaterialTrialReply(id,"entered",null,null));}
        public Task<MaterialTrialReply> SettleAsync(ExecutableDungeon map,Guid id,CancellationToken token)=>Task.FromResult(new MaterialTrialReply(id,"confirmed",null,1,[new(102000015,"桃木枝",2)]));
    }
}
