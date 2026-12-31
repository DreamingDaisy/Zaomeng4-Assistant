using System.Text.Json;
using System.Text.Json.Nodes;
using DreamAssistant.Core;

var catalog = Catalog.Load();
var validator = new PlanValidator(catalog);
var root = Path.GetFullPath(args.Length > 0 ? args[0] : "check-data");
Directory.CreateDirectory(root);
var results = new List<object>();
void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
void Reject(Action action)
{
    try { action(); }
    catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException) { return; }
    throw new InvalidOperationException("Expected rejection was not raised.");
}
void Check(string name, Action action)
{
    try { action(); }
    catch(Exception ex) { Console.Error.WriteLine("FAIL "+name+"\n"+ex); Environment.Exit(1); }
    results.Add(new { name, passed = true }); Console.WriteLine("PASS " + name);
}
UpdateChecks.Run(root,Check,Assert,Reject);
WorkspaceStore Store(string suffix) => new(Path.Combine(root, suffix + "-" + Guid.NewGuid().ToString("N")), catalog);
RoutinePlan Fresh() => RoutinePlan.Create(catalog);
WorkspaceState FixtureState() { var state = WorkspaceState.Create(catalog); state.ActivePlan.Tasks = Fresh().Tasks; return state; }

Check("confirmed_west_main_and_weekly_treasure_are_separate",()=>{
    var now=DateTimeOffset.UtcNow;
    var tracker=new TaskRewardTracker();
    var task=new DungeonTaskProgress(Guid.NewGuid(),"守卫须弥山",4,0,0,"waiting",Kind:"daily",DailySteps:[]);
    var run=new DungeonExecutionRecord(Guid.NewGuid(),"守卫须弥山",now,null,"running","准备中",0,0,
        [task],[],0,ExecutionFlowVersion:4);
    Assert(tracker.Observe(run)==null,"start");
    var step=new DailyStepRecord(Guid.NewGuid(),"守卫须弥山·城西 · 第1次","confirmed",200,[]);
    var after=task with {Status="completed",Confirmed=4,Attempts=4,DailySteps=[step]};
    var summary=tracker.Observe(run with {Tasks=[after],Drops=[new(691000001,"雪鸟之羽",16),new(692000001,"蓝凫之羽",9)]});
    Assert(summary!.Text.Contains("每周宝箱需另行核对") && summary.Text.Contains("雪鸟之羽 × 16") &&
        !summary.Text.Contains("缺少明细") &&
        !ExecutionPresentation.WestSettled(after with {DailySteps=[step with {Status="rejected"}]}) &&
        !ExecutionPresentation.WestSettled(after with {DailySteps=[step with {Name="守卫须弥山·城北"}]}),"west confirmation");
});
Check("historic_guardian_warnings_do_not_claim_missing_items",()=>{
    var now=DateTimeOffset.UtcNow;
    var gain=new MaterialDrop(691000001,"雪鸟之羽",10);
    var old=new DungeonExecutionRecord(Guid.NewGuid(),"守卫须弥山",now,now,"completed","完成",0,1,
        [new(Guid.NewGuid(),"守卫须弥山",1,1,1,"completed",Kind:"daily",DailySteps:[
            new(Guid.NewGuid(),"守卫须弥山·城南 · 第1次","confirmed",200,[gain],UnknownRewardParts:1)])],
        [gain],0,ExecutionFlowVersion:3,UnknownDailyParts:1);
    Assert(DropHistory.Warning(old,[])!.Contains("已计入的羽毛") &&
        !DropHistory.Warning(old with {ExecutionFlowVersion=4},[])!.Contains("旧版守卫") &&
        DropHistory.Warning(old with {ExecutionFlowVersion=4,UnknownDailyParts=0},[])==null,"versioned warning");
});
Check("inventory_distinguishes_unknown_protection_and_explicit_lock",()=>
{
    var view=new GameInventoryReadback(new("local","a","1","3"), DateTimeOffset.UtcNow,null,null);
    Assert(view.ProtectionHint==null &&
        (view with {SaleProtected=true}).ProtectionHint!.Contains("暂未核实") &&
        (view with {SaleProtected=true,PasswordRequired=true}).ProtectionHint!.Contains("游戏返回"),"lock reason");
});
Check("verified_account_default_for_disposal_only_and_legacy_feather_scope",()=>
{
    var old=new GameInventoryReadback(new("local","a","1","3"),DateTimeOffset.UtcNow,null,null,
        SaleProtected:true,FeatherProtection:"default");
    Assert(!old.FeatherBlocked && old.DisposalBlocked && old.SaleHint!=null &&
        old.ReleaseHint!=null,"a legacy feather-only worker cannot grant sales or release");
    var view=old with {FeatherProtection=null,DisposalProtection="default"};
    Assert(!view.FeatherBlocked && !view.DisposalBlocked && view.ProtectionHint!=null &&
        view.SaleHint==null && view.ReleaseHint==null,"scoped to disposal");
    Assert((view with {PasswordRequired=true}).DisposalBlocked &&
        (view with {DisposalProtection="protected"}).SaleHint!.Contains("二级密码") &&
        (view with {DisposalProtection="protected"}).ReleaseHint!.Contains("二级密码") &&
        (view with {DisposalProtection="unknown"}).ReleaseHint!.Contains("暂停放生") &&
        (view with {DisposalProtection="unexpected"}).DisposalBlocked,"explicit or invalid state");
});
Check("prop_sale_only_one_stack_and_verified_soul_delta",()=>
{
    var row=new GameInventoryItem(110000003,"蜈蚣皮","材料",12,"",null,new Dictionary<string,double>(),
        SaleKey:Guid.NewGuid().ToString("N"),SalePrice:50);
    var now=DateTimeOffset.UtcNow;
    var before=new GameInventoryReadback(new("fixture","u","s","1"),now,new(12,1,[row]),null,Souls:123);
    var sale=new PropSale(row,before);
    Assert(sale.Available && sale.Expected==120 && !row.ValidPropSale("equipment") &&
        !(row with {ActionKey=row.SaleKey}).ValidPropSale("items"),"sale validation");
    Assert(new PropSale(row with {SalePrice=1,Quantity=6},before).Expected==2 &&
        new PropSale(row with {SalePrice=1,Quantity=2},before).Expected==1,"round up once per stack");
    Assert(!new PropSale(row,before with {Souls=9007199254740991L-119}).Available &&
        new PropSale(row,before with {Souls=9007199254740991L-120}).Available,"exact balance range");
    Assert(!new PropSale(row,before with {Items=new(12,2,[row,row])}).Available &&
        !new PropSale(row with {},before).Available && !new PropSale(row,before with {SaleProtected=true}).Available,"unique current stack");
    var scoped=before with {SaleProtected=true,DisposalProtection="default"};
    Assert(new PropSale(row,scoped).Available && !new PropSale(row,scoped with {PasswordRequired=true}).Available &&
        !new PropSale(row,scoped with {DisposalProtection="unknown"}).Available,"verified disposal status");
    var after=before with {ObservedAt=now.AddSeconds(1),Souls=243,Items=new(12,0,[])};
    Assert(sale.Confirmed(new("completed",after)) && !sale.Confirmed(new("accepted",after)),"confirmed only");
    foreach(var bad in new[]{after with {Save=after.Save with {SaveId="2"}},after with {Souls=122},
        after with {Souls=723},after with {BalanceObservedAt=now.AddSeconds(-10)},
        after with {Items=before.Items},after with {ObservedAt=now},after with {Items=null}})
        Assert(!sale.Confirmed(new("completed",bad)),"unverified sale");
});
Check("item_batch_binds_player_rechecks_stock_and_stops_on_uncertainty",()=>
{
    string Key()=>Guid.NewGuid().ToString("N");
    GameInventoryItem Unit(uint n)=>new(123,"样例","材料",n,"",null,new Dictionary<string,double>(),Key(),
        PrimaryRole:"悟空",SecondRole:"唐僧",SecondActionKey:Key());
    var initial=Unit(2);
    var view=new GameInventoryReadback(new("mock","user","server","1"),DateTimeOffset.UtcNow,
        new(10,2,[initial,Unit(1)]),null);
    foreach(string mode in new[]{"first","second","stock","changed","role","stale","accepted","stop","excess","replay","old-time","locked"})
    {
        int calls=0,verified=0;
        var role=mode=="first"?1:2;
        var source=mode=="locked" ? view with {Items=new(10,2,[initial,Unit(1) with {Locked=true}])} : view;
        var batch=new ItemUseBatch(source,initial,role,mode=="excess"?4:3);
        var next=initial;
        var reason=batch.ExecuteAsync(key=>{
            Assert(key==(role==1?next.ActionKey:next.SecondActionKey),"wrong player or previous key");
            calls++;
            next=Unit(mode=="stock"?3:(uint)(3-calls));
            if(mode=="role")next=next with {SecondRole="沙僧"};
            if(mode=="replay")next=next with {SecondActionKey=key};
            var snapshot=view with {ObservedAt=mode=="old-time" ? view.ObservedAt : view.ObservedAt.AddSeconds(calls),
                Items=new(10,calls==3?0:1,calls==3?[]:[next])};
            if(mode=="changed")snapshot=snapshot with {Save=view.Save with {SaveId="2"}};
            return Task.FromResult(new GameInventoryActionResult(mode is "accepted" or "stale"?mode:"completed",snapshot));
        },()=>mode=="stop" && calls==1,(count,_)=>verified=count).GetAwaiter().GetResult();
        Assert(calls==(mode is "first" or "second"?3:mode is "excess" or "locked"?0:1) &&
            verified==(mode is "first" or "second"?3:mode is "role" or "replay" or "stop"?1:0),mode+reason);
    }
    Assert(ItemUseBatch.Gains(view.Items!,new(10,2,[Unit(1),Unit(2) with {ItemId=88,Name="奖品"}])).Single()=="奖品 × 2","gains");
});
Check("role_chest_selects_exact_scroll_and_stops_on_wrong_or_missing_reward",()=>
{
    string Key()=>Guid.NewGuid().ToString("N");
    GameInventoryItem Chest(uint n)=>new(199000618,"武器宝箱","其他道具",n,"伽岚",null,new Dictionary<string,double>(),Key(),
        PrimaryRole:"悟空 Lv.140",SecondRole:"唐僧 Lv.140",SecondActionKey:Key(),PrimaryBookId:119410031,SecondBookId:119420031);
    GameInventoryItem Book(uint id,uint count)=>new(id,"制作书","制作书",count,"",null,new Dictionary<string,double>());
    foreach(int role in new[]{1,2})
    foreach(string mode in new[]{"normal","wrong","missing","switch"})
    {
        var first=Chest(51);
        var before=new GameInventoryReadback(new("fixture","fixture","fixture","1"),DateTimeOffset.UtcNow,
            new(75,1,[first]),null);
        uint book=role==1?119410031u:119420031u;
        var current=first;
        int sent=0,confirmed=0;
        var note=new ItemUseBatch(before,first,role,2).ExecuteAsync(key=>{
            Assert(key==(role==1?current.ActionKey:current.SecondActionKey),"changed recipient");
            sent++;
            current=Chest((uint)(51-sent));
            if(mode=="switch") current=current with {SecondBookId=119430031};
            GameInventoryItem[] rows=mode=="missing"?[current]:[current,Book(mode=="wrong"?119440031u:book,(uint)sent)];
            return Task.FromResult(new GameInventoryActionResult("completed",before with {
                ObservedAt=before.ObservedAt.AddSeconds(sent),Items=new(75,rows.Length,rows)}));
        },()=>false,(n,_)=>confirmed=n).GetAwaiter().GetResult();
        Assert(sent==(mode=="normal"?2:1) && confirmed==(mode=="normal"?2:mode=="switch"?1:0),mode+note);
        Assert(!(first with {SecondBookId=null}).ValidUseRoles("items"),"ambiguous book");
    }
});
Check("wanted_v596_rewards_and_acceptance_cost",()=>
{
    foreach (int id in new[] {10185,10186,10187,10188})
        Assert(QuestReward.Wanted(id,"normal") is { Items.Length:1, Locations.Length:1 } prize &&
            prize.RewardId==id && prize.DungeonId==prize.Locations[0].Id,"reward binding");
    Assert(QuestReward.Wanted(10185,"normal") is { Souls:21396126, Experience:751160 },"reward totals");
    var row=new WantedRow(10185,"挑战化蛇","守卫须弥",true,"open");
    var group=new WantedGroup("normal",5,4,[row]) { DoubleRewardIds=[10185], RemainTimeMs=35000 };
    Assert(group.DirectTask(row)==null && (group with {Used=3}).DirectTask(row)!=null,"double cost");
    foreach(var state in new[]{"accepted","ready"})
    {
        var active=row with {Status=state};
        Assert((group with {Used=5,Rows=[active]}).DirectTask(active)?.Daily.TaskAction==
            (state=="ready"?"claim":"complete"),"resume at cap");
    }
    Assert(!WantedGroup.Valid([group with {DoubleRewardIds=[10185,10185]}]) &&
        !WantedGroup.Valid([group with {RemainTimeMs=-1}]),"metadata");
});
Check("shenyu_13002_displays_both_rooms_but_only_offers_the_linked_task",()=>
{
    var prize=QuestReward.Wanted(13002,"shenyu")!;
    var row=new WantedRow(13002,prize.TaskName,"",true,"open");
    Assert(prize.DungeonId==100013 && prize.NextRoom?.Id==100014 &&
        prize.Place().Contains("曼陀罗崖北岸 #100013 → 狂·厄夜地宫BOSS #100014") &&
        row.MatchesSearch("100014","shenyu") && row.SelectedTask("shenyu")?.Values["taskId"]==13002,
        "linked target shown without exposing a separate entry");
});
Check("shenyu_double_reward_requires_only_one_free_attempt_for_new_task",()=>
{
    var open=new WantedRow(11001,"深海逃脱","",true,"open");
    var group=new WantedGroup("shenyu",5,4,[open]) {DoubleRewardIds=[open.Id]};
    Assert(group.AcceptanceCost(open)==1 && group.DirectTask(open)!=null,"last free attempt");
    Assert((group with {Used=5}).DirectTask(open)==null,"no extra purchase");
    foreach(var state in new[]{"accepted","ready"})
    {
        var current=open with {Status=state};
        var exhausted=group with {Used=5,Rows=[current]};
        Assert(exhausted.AcceptanceCost(current)==0 && exhausted.DirectTask(current)!=null,"existing assignment");
    }
});
Check("direct_wanted_uses_exact_status_and_category",()=>
{
    foreach(var (category,id,other) in new[]{("normal",10031,10032),("shenyu",11001,11002)})
    {
        var row=new WantedRow(id,QuestReward.Wanted(id,category)!.TaskName,"",true,"open");
        var branch=new WantedGroup(category,5,1,[row]);
        foreach(string status in new[]{"open","accepted","ready","claimed"})
        {
            var item=row with {Status=status};
            var direct=(branch with {Rows=[item]}).DirectTask(item);
            if(status=="claimed"){Assert(direct==null,"claimed");continue;}
            Assert(direct!=null && direct.Daily.TaskAction==(status=="ready"?"claim":"complete") &&
                direct.Values["taskId"]==id && direct.DefinitionId==(category=="normal"?"QUEST-WANTED":"QUEST-SHENYU"),"direct");
            validator.RequireValid(new RoutinePlan {Tasks=[direct!]});
        }
        var pending=new WantedRow(other,QuestReward.Wanted(other,category)!.TaskName,"",true,"accepted");
        Assert((branch with {Rows=[row,pending]}).DirectTask(row)==null &&
            (branch with {Used=5}).DirectTask(row)==null && branch.DirectTask(pending)==null &&
            row.SelectedTask(category)!.Daily.TaskAction=="accept","conflict or draft changed");
    }
});
Check("palace_3006_wanted_quota_and_selected_identity",()=>
{
    var ids=Enumerable.Range(10000,200).Where(id=>QuestReward.Wanted(id,"normal")?.DungeonId==3006).ToArray();
    Assert(ids.Length==19,"guard task coverage");
    var open=new WantedRow(10018,"守卫太宗","守卫太宗",true,"open");
    var taken=open with {Id=10021,Status="accepted"};
    var other=open with {Id=10017,Name="护送公主"};
    var group=new WantedGroup("normal",5,3,[open,taken,other]);
    var pending=group with { Rows=[open,taken,other,open with {Id=10026,Status="ready"}] };
    var day=new DateOnly(2026,12,26);
    Assert(PalaceSouls.Plan(pending,[taken,open])==null && PalaceSouls.Plan(group,[open,taken])==null &&
        PalaceSouls.Plan(group,[open])==null && PalaceSouls.Plan(pending,[taken])!=null &&
        PalaceSouls.Expired(group,day,day.AddDays(1),1) && PalaceSouls.Expired(group with {RemainTimeMs=300},day,day,300) &&
        !PalaceSouls.Expired(group,day,day,300),"pending order, expiry");
    Assert(PalaceSouls.Plan(group with {Used=4,DoubleRewardIds=[open.Id]},[taken,open])==null,"double reward cost");
    var palace=PalaceSouls.Plan(group,[taken,open])!;
    validator.RequireValid(palace);
    Assert(DailyExecutionCatalog.PlanBlocker(palace)==null &&
        palace.Tasks.All(t=>t.DefinitionId=="QUEST-WANTED" && t.Daily.TaskAction=="complete") &&
        palace.Tasks.Select(t=>t.Values["taskId"]).SequenceEqual([10021,10018]),"selected palace only");
    Assert(PalaceSouls.Available(group).Length==2 && PalaceSouls.Plan(group,[other])==null &&
        PalaceSouls.Plan(group,[open,open])==null && PalaceSouls.Plan(group with {Used=4},[taken,open])!=null &&
        PalaceSouls.Plan(group with {Used=5},[taken,open])==null &&
        PalaceSouls.Plan(group,[taken with {Status="open"}])==null,"do not substitute");
});
Check("save_entry_time_persistent_and_scoped",()=>
{
    var path=Store("entries").DirectoryPath;
    var key=new GameSaveKey("provider","account","server","one");
    var now=DateTimeOffset.UtcNow;
    Assert(SaveEntryHistory.Record(path,key,now) && SaveEntryHistory.Record(path,key,now.AddMinutes(-1))
        && SaveEntryHistory.Last(path,key)==now,"last entry");
    foreach(var other in new[]{key with {SaveId="two"},key with {ServerId="two"},key with {AccountId="two"},key with {ProviderId="two"}})
        Assert(SaveEntryHistory.Last(path,other)==null,"entry leaked");
    var file=Directory.GetFiles(Path.Combine(path,"SaveEntries")).Single();
    File.WriteAllText(file,"invalid");
    Assert(SaveEntryHistory.Last(path,key)==null && SaveEntryHistory.Record(path,key,now) &&
        SaveEntryHistory.Last(path,key)==now,"entry repair");
});
Check("equipment_icons_cover_catalog_and_craft_products",()=>
{
    Assert(ItemIconCatalog.GearCount==934 && ItemIconCatalog.Gear(230008005)==16000 && ItemIconCatalog.Gear(200001002)==6864 &&
        ItemIconCatalog.Gear(419000001)==28 && ItemIconCatalog.Gear(110000003)==null,"gear resource IDs");
    Assert(CraftingRecipeCatalog.Recipes.Where(r=>r.ResultItemId.HasValue).All(r=>ItemIconCatalog.Gear(r.ResultItemId!.Value)!=null),
        "missing craft product");
});
Check("inventory_resource_numbers_are_explicit_and_consistent",()=>
{
    Assert(ItemIconCatalog.Count==2754 && ItemIconCatalog.Find(179600030)==16144 && ItemIconCatalog.Find(199000637)==6793 && ItemIconCatalog.Find(110000003)==518 &&
        ItemIconCatalog.Find(119310001)==420 && ItemIconCatalog.Find(105700004)==4970,"reference resources");
    Assert(ItemIconCatalog.Find(0)==null && ItemIconCatalog.Find(196300056)==2415 && ItemIconCatalog.Find(105200006)==6898 &&
        ItemIconCatalog.Find(171300115)==6899 && ItemIconCatalog.Find(171300116)==6912,"complete item resources");
    Assert(ItemIconCatalog.PortraitCount==202 && ItemIconCatalog.PortraitName(2000801)=="2000800.png" &&
        ItemIconCatalog.PortraitName(1000500)=="1000500V1.png" && ItemIconCatalog.PortraitName(0)==null,"portrait filenames");
    Assert(ShopPreviewCatalog.Offers.All(o=>o.IconId==ItemIconCatalog.Find(o.ItemId) && o.IconId>0),"same reference");
});
Check("execution_output_distinguishes_confirmed_partial_prechecks_and_charges",()=>
{
    var now=DateTimeOffset.Now;
    var phase=new MaterialRunRecord(Guid.NewGuid(),now,now,"completed","ended",true,true,null,1,
        [new(110000001,"蟾衣",1)],"蟾之地狱",Guid.NewGuid(),1,false,Guid.NewGuid(),2,PartialDropDetails:true);
    var stream=new DungeonOutput();
    Assert(stream.Observe(phase)!.Tone==OutputTone.Review,"partial phase");
    Assert(stream.Observe(phase with {RunId=Guid.NewGuid(),PartialDropDetails=false})!.Tone==OutputTone.Success,"ok");
    var run=new DungeonExecutionRecord(phase.BatchId!.Value,"测试",now,now,"completed","完成",0,1,
        [new(phase.TaskId!.Value,"蟾之地狱",1,1,1,"completed")],[],1,UnknownDropPhases:1);
    Assert(stream.Summary(run)!.Tone==OutputTone.Review && ExecutionPresentation.RunTone(run)==OutputTone.Review,"round");
    Assert(DungeonOutput.Describe(phase with {PointStatus="unknown"}).Tone==OutputTone.Error,"uncertain charge");
    var step=new DailyStepRecord(Guid.NewGuid(),"核对","rejected",0,null,"StateUnverified");
    Assert(ExecutionPresentation.StepTone(step)==OutputTone.Review &&
        ExecutionPresentation.StepTone(step with {Outcome="LivenessSkipped"})==OutputTone.Info &&
        ExecutionPresentation.StepTone(step with {Code=500})==OutputTone.Error &&
        ExecutionPresentation.StepTone(step with {Status="uncertain"})==OutputTone.Error &&
        ExecutionPresentation.StepTone(step with {Status="confirmed",Code=200,Rewards=[],Outcome=null,UnknownRewardParts=1})==OutputTone.Review,"daily");
});
Check("dungeon_output_records_each_phase_before_chain_failure",()=>
{
    var tracker=new DungeonOutput();
    var at=DateTimeOffset.Now;
    var batch=Guid.NewGuid();var id=Guid.NewGuid();
    var phase=new MaterialRunRecord(Guid.NewGuid(),at,at,"completed","ended",true,true,null,1,
        [new(987654321,"阶段素材",2)],"前置关",batch,1,false,id,2);
    var run=new DungeonExecutionRecord(batch,"测试",at,null,"running","结算",0,1,
        [new(id,"两段副本",2,1,0,"running")],[],0);
    Assert(tracker.Observe(phase with {Status="running",EndedAt=null})==null &&
        tracker.Observe(phase) is {Warning:false} first && first.Text.Contains("阶段素材 × 2") &&
        tracker.Observe(phase)==null && tracker.Summary(run)==null,"intermediate phase once");
    var failed=phase with {RunId=Guid.NewGuid(),MapName="后置关",Status="rejected",Confirmed=false,
        Reason="服务器代码 500",Drops=null,PointStatus="unknown",ExpectedPointCost=8,PointsSpent=null};
    Assert(tracker.Observe(failed) is {Warning:true} error && error.Text.Contains("后置关") &&
        error.Text.Contains("服务器代码 500") && error.Text.Contains("扣费未确认") &&
        !error.Text.Contains("无物品") && tracker.Summary(run)==null,"failed phase never counted");
    var next=phase with {Round=2,RunId=Guid.NewGuid(),PartialDropDetails=true};
    Assert(tracker.Observe(next) is {Warning:true},"partial details");
    var last=next with {RunId=Guid.NewGuid(),MapName="后置关",PointStatus="mismatch",ExpectedPointCost=1,PointsSpent=2};
    Assert(tracker.Observe(last) is {Warning:true} mismatch && mismatch.Text.Contains("实扣 2 点券"),"mismatch");
    var done=run with {Round=2,Tasks=[run.Tasks[0] with {Confirmed=1}]};
    Assert(tracker.Summary(done) is {Warning:true} sum && sum.Text.Contains("阶段素材 × 4") &&
        sum.Text.Contains("掉落明细待核") && tracker.Summary(done)==null,"only current round");
});
Check("rohan_exact_maps_cover_independent_catalog_without_aliases",()=>
{
    var def=catalog.Task("RCP-020");
    var rows=DailyExecutionCatalog.RohanChoices(def).ToArray();
    var maps=DungeonExecutionCatalog.Maps.Where(m=>m.QuotaGameId==6001).ToArray();
    Assert(rows.Length==27 && maps.Length==27 && rows.Select(r=>r.Map).ToHashSet().SetEquals(maps),"all 27");
    Assert(rows.Count(r=>r.Mode==0)==17 && rows.Count(r=>r.Mode==1)==9 && rows.Single(r=>r.Mode==2).Map.MapId==6213,"tiers");
    foreach(var row in rows)
    {
        var task=def.Create();task.Values["target"]=row.Target;task.Values["mode"]=row.Mode;
        Assert(DailyExecutionCatalog.HasRoute(task) && DailyExecutionCatalog.TierNote(task,row.Mode)==null &&
            RohanLevels.For(row.Map.MapId)>0 && DailyExecutionCatalog.RouteHint(task)!.Contains(row.Map.Name),"actual map");
    }
    var quota=new GameQuotaObservation(6001,"罗汉堂","副本",1,2,3,"daily","quota:6001",true);
    var data=new GameResourceReadback(new("a","b","c","d"),DateTimeOffset.Now,new Dictionary<string,ResourceObservation>(),[quota]);
    Assert(DailyExecutionCatalog.RohanQuota(data).Contains("剩 1 次") &&
        DailyExecutionCatalog.RohanQuota(data with {Quotas=[quota with {UsageRecorded=false}]}).Contains("待核") &&
        DailyExecutionCatalog.RohanQuota(data with {Quotas=[quota with {Remaining=3}]}).Contains("待核"),"shared recorded quota");
});
Check("selected_wanted_plan_preserves_single_id_and_action",()=>
{
    var normal=new WantedRow(10031,"挑战化蛇","守卫须弥",true,"open");
    var divine=new WantedRow(11002,"深渊逃脱","深渊逃脱",true,"ready");
    var draft=new RoutinePlan {Tasks=[normal.SelectedTask("normal")!,divine.SelectedTask("shenyu")!]};
    var store=new WorkspaceStore(Path.Combine(root,"pinned-wanted"),catalog);
    var state=WorkspaceState.Create(catalog);
    state.ActivePlan.Tasks=draft.Tasks;
    store.Save(state);
    var loaded=store.Load().ActivePlan.Tasks;
    Assert(loaded[0].Values["taskId"]==10031 && loaded[0].Daily.TaskAction=="accept" &&
        loaded[1].Values["taskId"]==11002 && loaded[1].Daily.TaskAction=="claim" &&
        loaded.All(t=>DailyExecutionCatalog.Blocker(t)==null),"persisted");
    Assert(normal.SelectedTask("shenyu")==null && (divine with {Status="claimed"}).SelectedTask("shenyu")==null &&
        (normal with {Status="accepted"}).SelectedTask("normal")!.Daily.TaskAction=="complete","status");
    draft.Tasks[0].Values["taskId"]=11002;
    Assert(new PlanValidator(catalog).Validate(draft).Any(),"wrong group");
});
Check("wanted_reward_task_class_and_explicit_reward_id",()=>
{
    var normal=new WantedRow(10031,"挑战化蛇","守卫须弥",true,"ready");
    var special=new WantedRow(11002,"深渊逃脱","深渊逃脱",true,"open");
    Assert(QuestReward.WantedCount==193 && QuestReward.For(normal,"normal") is {Souls:13928,Items:[{Name:"1级宝石袋"}]},"normal");
    Assert(QuestReward.For(special,"shenyu") is {RewardId:17001,Items:[{Name:"莲珠珍宝箱"}]} &&
        special.MatchesSearch("199100032","shenyu") && special.MatchesSearch("17001","shenyu"),"different task and reward IDs");
    Assert(QuestReward.For(normal,"shenyu")==null && QuestReward.For(special with {Known=false},"shenyu")==null &&
        QuestReward.For(normal with {Name="捉拿大盗"},"normal")==null && normal.MatchesSearch("可交付","normal"),"guard");
});
Check("wanted_filters_carry_into_selected_daily_tasks",()=>
{
    foreach(bool normal in new[]{true,false})
    foreach(bool shenyu in new[]{true,false})
    foreach(int filter in Enumerable.Range(0,4))
    {
        var tasks=WantedGroup.Draft(catalog,normal,shenyu,filter);
        Assert(tasks.Count==(normal?1:0)+(shenyu?1:0),"group count");
        if (tasks.Count==0) continue;
        validator.RequireValid(new RoutinePlan{Tasks=tasks});
        Assert(tasks.All(t=>t.Enabled && t.Values["target"]==(t.DefinitionId=="RCP-017"?filter:0)
            && DailyExecutionCatalog.Blocker(t)==null),"filter");
    }
    WantedRow row=new(2,"挑战化蛇","",true,"open");
    Assert(row.Matches(1) && !row.Matches(2) && row.Matches(3),"normal types");
    WantedGroup sample=new("normal",5,6,[row]);
    Assert(sample.Remaining==0 && WantedGroup.Valid([sample]) && !WantedGroup.Valid([sample,sample]) &&
        !WantedGroup.Valid([sample with {Rows=[row,row]}]),"ambiguous rows");
});
Check("quest_locations_preserve_main_alternative_and_manual_targets",()=>
{
    var alt=new DailyQuest(20020,"战天蝉若虫或双翅雄蝉","daily",true,false,"","",RewardId:40020);
    var board=new QuestOverview([alt],null);
    var prize=QuestReward.For(alt)!;
    Assert(prize.DungeonId==2096 && prize.Place().Contains("沙暴层 #2096（执行）") &&
        prize.Place().Contains("沙底层 #2094"),"alternate location order");
    foreach(string term in new[]{"沙底层","沙暴层","#2096","#2094"})
        Assert(board.Filter("daily",term,0).Single()==alt,term);
    var manual=new DailyQuest(100039,"究天古剑","side",true,false,"","",true,70039);
    Assert(QuestReward.For(manual)!.Place(true).Contains("参考地点  未央宫 #3") && !manual.CanComplete,"manual remains manual");
    var wanted=new WantedRow(10018,"守卫太宗","守卫太宗",true,"open");
    Assert(wanted.MatchesSearch("皇宫 #3006","normal") && !wanted.MatchesSearch("皇宫","shenyu") &&
        !(wanted with {Known=false}).MatchesSearch("皇宫","normal"),"wanted location identity");
});
Check("quest_rewards_require_matching_task_group_and_reward",()=>
{
    DailyQuest Quest(int id,int reward,string group="side")=>new(id,"测试",group,false,false,"","",RewardId:reward);
    var first=Quest(20001,40001,"daily");
    Assert(QuestReward.Count==179 && QuestReward.For(first) is { Souls:1231,Experience:9880,Items:[{Name:"冰晶",Count:2}] },"first");
    Assert(QuestReward.For(Quest(110071,73072)) is { DungeonId:66, TaskName:"魔音幽谷",
        Souls:23190000, Experience:1447500, Items:[{Id:199000637,Name:"防具宝箱",Count:1}] } &&
        QuestReward.For(Quest(110071,73071))==null,"map 66 quest");
    Assert(QuestReward.For(Quest(110003,73003)) is {Items:[{Name:"2级强化石",Count:2},{Name:"摩愿手环",Count:null}]},"equipment");
    Assert(QuestReward.For(Quest(100020,70020)) is {Items.Length:0,Souls:1580000,Experience:420000},"no item");
    Assert(QuestReward.For(first with {RewardId=40002})==null && QuestReward.For(first with {Group="side"})==null &&
        QuestReward.For(first with {RewardId=null})==null,"never guess");
    var board=new QuestOverview([first,Quest(20019,40019,"daily")],null);
    Assert(board.Filter("daily","沙晶",0).Single().Id==20019 && board.Filter("daily","109000001",0).Single()==first,"search");
});
Check("quick_soul_balance_requires_fresh_post_run_read",()=>
{
    var save=new GameSaveKey("p","a","s","1");
    var now=DateTimeOffset.FromUnixTimeMilliseconds(1700000000000);
    GameResourceReadback Read(int ms,long souls)=>new(save,now.AddMilliseconds(ms),
        new Dictionary<string,ResourceObservation>{{"souls",new(souls,now.AddMilliseconds(ms))}},[]);
    var run=new DungeonExecutionRecord(Guid.NewGuid(),"刷灵魂",now,now.AddMilliseconds(3005),"completed","结束",0,1,[],[],0);
    var before=Read(-50,200);
    long? Delta(GameResourceReadback? after)=>new QuickCompletion(run,after).SoulDelta(before);
    Assert(Delta(null)==null && Delta(Read(2500,260))==null && Delta(Read(3010,260) with {Save=save with {SaveId="2"}})==null,"no intermediate or foreign read");
    Assert(Delta(Read(3010,260) with {ObservedAt=now.AddSeconds(4)})==null && Delta(Read(3010,260))==60 && Delta(Read(3010,150))==-50,"time and signed delta");
    Assert(QuickCompletion.Duration(run)=="耗时 00:00:03.0" && QuickCompletion.Duration(run with {EndedAt=now.AddHours(27)})=="耗时 27:00:00.0","wall time");
});
Check("quick_mainline_partial_range_scoped_to_save_and_profile",()=>
{
    var options=QuickStage.Mainline(catalog);
    var source=new QuickOrigin(Guid.NewGuid(),0,"a");
    var steps=options.Skip(7).Take(4).Select((s,i)=>new DungeonTaskProgress(Guid.NewGuid(),s.Map.Name,1,i<3?1:0,i<2?1:0,
        i<2?"completed":i==2?"uncertain":"waiting")).ToArray();
    var run=new DungeonExecutionRecord(Guid.NewGuid(),"通关",DateTimeOffset.Now,null,"uncertain","停止",2,1,steps,[],0,QuickSource:source);
    Assert(QuickCompletion.Unconfirmed(source,options,[run])==(9,10),"resume first unconfirmed through last");
    Assert(QuickCompletion.Unconfirmed(source,options,[run],true)==(10,10),"exclude attempted");
    foreach (var status in new[] { "not-started", "insufficient", "stopped" })
    {
        var unentered=steps[2] with {Attempts=0, Status=status};
        DungeonExecutionRecord Replay(DungeonTaskProgress step) => run with {Tasks=[steps[0],steps[1],step,steps[3]]};
        Assert(QuickCompletion.Unconfirmed(source,options,[Replay(unentered)],true)==(9,10),status);
        Assert(QuickCompletion.Unconfirmed(source,options,[Replay(unentered with {UnknownPointCharges=1})],true)==null &&
            QuickCompletion.Unconfirmed(source,options,[Replay(unentered with {PointsSpent=2})],true)==null &&
            QuickCompletion.Unconfirmed(source,options,[Replay(unentered with {Status="uncertain"})],true)==null,
            "never suggest retrying a charged or ambiguous round");
    }
    var soul=source with {Slot=-1};
    var prior=run with { QuickSource=soul };
    Assert(QuickCompletion.InterruptedSouls(soul,[prior])?.Contains("已尝试但未确认成功 1 次")==true &&
        QuickCompletion.InterruptedSouls(soul with {SaveScope="other"},[prior])==null &&
        QuickCompletion.InterruptedSouls(soul,[prior,prior with {Status="completed",StartedAt=prior.StartedAt.AddSeconds(1)}])==null,
        "soul continuation stays manual and save-bound");
    Assert(QuickCompletion.Unconfirmed(source with {SaveScope="b"},options,[run])==null &&
        QuickCompletion.Unconfirmed(source with {ProfileId=Guid.NewGuid()},options,[run])==null &&
        QuickCompletion.Unconfirmed(source,options,[run,run with {Status="completed",StartedAt=run.StartedAt.AddMinutes(1)}])==null,"foreign or superseded");
    Assert(QuickCompletion.Unconfirmed(source,options,[run with {Tasks=steps.Reverse().ToArray()}])==null,"invalid order");
    string preview=QuickStage.Preview(options);
    Assert(preview.Split(Environment.NewLine).Length==66 && preview.Contains("伏龙宝树 → 伏藏龙 Boss 房") &&
        preview.Contains("未进入 魔将百臂 Boss 房") && preview.Contains("金蟾宝宫 → Boss 房") &&
        preview.Contains("魔音幽谷 → Boss 房") && !preview.Contains("#1053") && !preview.Contains("#1050"),"linked references");
});
Check("quick_mainline_boss_and_rewards_are_root_specific",()=>
{
    var options=QuickStage.SlotOptions(catalog);
    var roots=options.Where(s=>s.IsMainline).OrderBy(s=>s.Map.MapId).ToArray();
    Assert(roots.Select(s=>s.Map.MapId).SequenceEqual(Enumerable.Range(1,66)),"66 mainline entries");
    Assert(roots[0].Details is {Boss:"寅将军",Reward:"究天防具"} && roots[1].Details?.Boss=="特处士","first stages");
    Assert(roots[59].Matches("幽冥鬼子") && roots[64].Matches("贪妄饰品制作书") &&
        roots[64].Details?.Boss=="贪欲魔主","boss and prize search");
    Assert(roots[65].Map.ControlId==372600066 && roots[65].Matches("香音神") &&
        roots[65].Matches("幻响防具制作书") && roots[65].Map.ContinuationMaps is [1053],"魔音幽谷 search and route");
    var other=roots[0] with {Map=roots[0].Map with {ControlId=999}};
    Assert(other.Details==null && !other.Matches("寅将军") && !other.Description.Contains("究天防具"),"no collision");
    Assert(QuickStage.Preview(roots).Contains("副本奖励 究天防具"),"range preview");
});
Check("all_quick_previews_follow_full_entrance_and_variant",()=>
{
    var stages=QuickStage.SlotOptions(catalog);
    Assert(stages.Length==267 && stages.Count(s=>!s.IsMainline)==201,"quick stage count");
    foreach(var stage in stages)
    {
        var target = DungeonExecutionCatalog.Find(stage.TaskFor(1,true));
        var drops = DungeonDropCatalog.Find(target);
        Assert(drops!=null && drops.Items.Count>0 && stage.Details?.Boss==drops.BossName &&
            stage.Matches(drops.BossName) && drops.Items.All(i=>stage.Matches(i) && stage.Description.Contains(i)) &&
            stage.Description.Contains(drops.Note), stage.Label);
    }
    var material=stages.Single(s=>s.Map.ControlId==372446793);
    var book=stages.Single(s=>s.Map.ControlId==372446803);
    Assert(material.Matches("摩多材料") && !material.Matches("伽岚第二心法武器制作书") &&
        book.Matches("伽岚第二心法武器制作书") && book.Matches("幽冥鬼子") &&
        !book.Matches("摩多材料"),"branch preview collision");
    Assert(stages.Any(s=>s.Label.Contains("噩梦") && s.Details!=null) &&
        stages.Any(s=>s.Label.Contains("主题") && s.Details!=null),"extra families");
});
Check("quick_slot_variants_and_legacy_defaults",()=>
{
    var choices=QuickStage.SlotOptions(catalog);
    foreach(var variant in ActivityExecutionCatalog.Variants)
    {
        var choice=choices.Single(s=>s.Map.ControlId==variant.ControlId && s.VariantId==variant.Id);
        var task=choice.TaskFor(2,variant.Map.ActivityOperation=="zhu-xie",1400,425);
        validator.RequireValid(new RoutinePlan{ Tasks=[task] });
        Assert(DungeonExecutionCatalog.Find(task)==variant.Map,"misdirected activity");
    }
    var old=JsonSerializer.Deserialize<QuickSlot>("""{"stageId":371119356,"count":4,"clear":false}""",JsonFormat.Options)!;
    Assert(old==new QuickSlot(371119356,4,false,"default",1000,1000),"legacy timing");
    var profile=FixtureState();
    profile.ActiveProfile.QuickSlots[3]=new(371119356,3,false,"normal",1300,0);
    var loaded=JsonSerializer.Deserialize<WorkspaceState>(JsonSerializer.Serialize(profile,JsonFormat.Options),JsonFormat.Options)!;
    Assert(profile.ActiveProfile.QuickSlots[3]==loaded.ActiveProfile.QuickSlots[3],"persist");
    Assert(QuickStage.ClearRange(catalog,1,3,1610).Tasks.All(t=>t.Settings.SettlementDelayMs==1610),"range");
});
Check("quick_slot_journal_scopes_batches_profiles_and_partial_drops",()=>
{
    var origin=new QuickOrigin(Guid.NewGuid(),1);
    var id=Guid.NewGuid();
    var at=DateTimeOffset.UtcNow;
    var record=new DungeonExecutionRecord(Guid.NewGuid(),"示例",at,at,"completed","已结束",0,1,
        [new(id,"甲关",1,1,1,"completed")],[new(102000015,"桃木枝",5)],1,ExecutionFlowVersion:2,QuickSource:origin);
    var journal=new DungeonExecutionJournal(Path.Combine(root,"slot-journal"));
    journal.Write(record);
    journal.Write(record with { BatchId=Guid.NewGuid(), StartedAt=at.AddSeconds(1), QuickSource=origin with { Slot=2 }, Drops=[] });
    var item=new MaterialRunRecord(Guid.NewGuid(),at,at,"completed","ended",true,true,null,1,
        [new(102000015,"桃木枝",3)],BatchId:record.BatchId,TaskId:id);
    var rows=journal.Read();
    var output=QuickDrops.Describe(origin,rows,[item,item with {TaskId=Guid.NewGuid()},item with {BatchId=Guid.NewGuid()},
        item with {RunId=Guid.NewGuid(),Drops=[new(102000015,"桃木枝",2)],PartialDropDetails=true}]);
    Assert(output.Contains("第 1 轮 · 桃木枝 × 5") && output.Contains("明细未确认完整") &&
        !output.Contains("无物品掉落"),"round details");
    Assert(QuickDrops.Describe(origin with {ProfileId=Guid.NewGuid()},rows,[item]).Contains("暂无运行记录"),"other profile");
    Assert(QuickDrops.Describe(origin,[record with {QuickSource=null}],[]).Contains("暂无运行记录"),"legacy unattributed");
});
Check("retired_settings_roundtrip_only_on_legacy_profiles", () =>
{
    var workspace = WorkspaceState.Create(catalog);
    var defaults = JsonSerializer.Serialize(workspace, JsonFormat.Options);
    Assert(!defaults.Contains("petCapture") && !defaults.Contains("mountCapture"),"new profile contains unused fields");
    workspace.ActiveProfile.LegacyPetCapture = JsonSerializer.SerializeToElement(new { attempts=4, health=500, target="咕咕兔" });
    workspace.ActiveProfile.LegacyMountCapture = JsonSerializer.SerializeToElement(new { attempts=2, target="熊山君" });
    workspace.ActiveProfile.QuickSlots[2] = new(369394274, 4, false);
    var restored = JsonSerializer.Deserialize<WorkspaceState>(JsonSerializer.Serialize(workspace, JsonFormat.Options), JsonFormat.Options)!;
    Assert(restored.ActiveProfile.QuickSlots[2] == workspace.ActiveProfile.QuickSlots[2], "quick slots roundtrip");
    Assert(restored.ActiveProfile.LegacyPetCapture?.GetProperty("health").GetInt32()==500 &&
        restored.ActiveProfile.LegacyMountCapture?.GetProperty("target").GetString()=="熊山君", "preserve old profile data");
});
Check("city_west_single_paid_reward_eligibility_and_confirmation", () =>
{
    var quote = new WestReward(400,0,1,400,80,true,3,false,true,Guid.NewGuid().ToString("N"));
    Assert(quote.Blocker()==null,"exact minimum conditions");
    foreach (var invalid in new[]{quote with { Level=79 },quote with { Passed=null },quote with { Empty=2 },
        quote with { Price=300 },quote with { Points=399 },quote with { Protected=true },quote with { Used=null },
        quote with { Remaining=1 },quote with { Valid=false },quote with { Key=null }})
        Assert(invalid.Blocker()!=null,"invalid quote must not allow paid action");
    var after=quote with { Points=0, Used=0, Remaining=1, Key=null };
    Assert(quote.ConfirmedBy(after) && !quote.ConfirmedBy(after with { Points=1 }) &&
        !quote.ConfirmedBy(after with { Used=1 }) && !quote.ConfirmedBy(null),"require debit and credit");
});
Check("quest_handover_journal_scoped_and_separate_from_battle",()=>
{
    var save=new GameSaveKey("provider","alice","1","2");
    var board=new QuestOverview([new(20019,"战天蝉若虫","daily",true,false,"测试","目标",false,40019)],null);
    var drop=new MaterialDrop(987654321,"示例物品",2);
    var receipt=new QuestReceipt(20019,40019,[drop]);
    var step=new DailyStepRecord(Guid.NewGuid(),"交付","confirmed",200,[drop with {Quantity=6}],QuestReceipt:receipt);
    var at=DateTimeOffset.UtcNow;
    DungeonExecutionRecord Run(DailyStepRecord row)=>new(Guid.NewGuid(),"测试",at,at,"completed","已结束",0,1,
        [new(Guid.NewGuid(),"日常",1,1,1,"completed",Kind:"daily",DailySteps:[row])],step.Rewards!,0,QuestScope:QuestReceipt.Scope(save));
    var journal=new DungeonExecutionJournal(Path.Combine(root,"quest-receipt-journal"));
    journal.Write(Run(step));
    var records=journal.Read();
    var samples=QuestReceipt.Latest(board,save,records);
    Assert(samples[20019].Items.Single()==drop && board.Filter("daily","987654321",0,samples).Count()==1,"handover only");
    Assert(!QuestReceipt.Latest(board,save with {ServerId="3"},records).Any() &&
        !QuestReceipt.Latest(board,save with {AccountId="eve"},records).Any() &&
        !QuestReceipt.Latest(board,save with {SaveId="8"},records).Any(),"save isolation");
    Assert(!QuestReceipt.Valid(receipt,"rejected",step.Rewards) && !QuestReceipt.Valid(receipt,"confirmed",[drop with {Quantity=1}]),"inconsistent");
    foreach(var newer in new[]{receipt with {RewardId=40100},receipt with {Items=null},receipt with {Items=[]}})
        Assert(!QuestReceipt.Latest(board,save,records.Append(Run(step with {QuestReceipt=newer}) with {StartedAt=at.AddMinutes(1)})).Any(),"avoid stale items");
});
Check("alchemy_one_residue_remains_playable_and_goal_needs_confirmed_score",()=>
{
    var cells=Enumerable.Range(0,42).Select(i=>AlchemyTurn.Playable(i)?1:0).ToArray();
    var full=new AlchemyTurn(cells,1,1,5000,10000);
    Assert(full.ShouldFinish(500,0),"no legal moves");
    cells[14]=-1;
    Assert(full.Empty==0 && full.HasMove && full.Recommend()==14 && !full.ShouldFinish(500,0),"water clears residue");
    Assert((full with {Water=0}).ShouldFinish(500,0) && full.ShouldFinish(0,0),"no water or expired");
    Assert(full.ShouldFinish(500,5000) && !(full with {ScoreKnown=false}).ShouldFinish(500,5000),"unknown score");
});
Check("alchemy_reward_delta_keeps_unknown_and_mismatch_distinct",()=>
{
    var item=new GameInventoryItem(105200006,"老君简令","材料",16,"",null,new Dictionary<string,double>());
    var items=new GameInventoryBag(10,2,[item,item]);
    Assert(AlchemyTurn.RewardCheck(4,items,28).Contains("与回执相符"),"split stacks");
    Assert(AlchemyTurn.RewardCheck(4,items,32).Contains("与回执不符"),"net mismatch");
    Assert(AlchemyTurn.RewardCheck(4,items,null).Contains("未收到明确数量") &&
        AlchemyTurn.RewardCheck(null,items,32).Contains("无法核对"),"unread balance");
});
Check("alchemy_infers_pattern_and_merge_position_from_returned_cells",()=>
{
    AlchemyTurn Probe(params int[] occupied)
    {
        var t=AlchemyTurn.NewPractice();
        foreach(int i in occupied)t.Cells[i]=1;
        return t;
    }
    var elbow=Probe(8,15);
    foreach(var (anchor,site) in new[]{(MergeAnchor.Placed,14),(MergeAnchor.Top,15),(MergeAnchor.Left,8)})
    {
        var advisor=new AlchemyAdvisor();
        var expected=new int[42];expected[site]=2;expected[32]=-1;
        Assert(advisor.Observe(elbow,14,elbow with {Cells=expected}) &&
            advisor.Detected==new AlchemyRule(false,anchor),"connected anchor "+anchor);
        var linear=new AlchemyAdvisor();
        var noMerge=Probe(8,14,15);
        Assert(linear.Observe(elbow,14,noMerge) && linear.Description.Contains("横竖直线") && linear.Detected==null,"no L merge");
        var line=Probe(13,15);
        var board=new int[42];
        board[anchor==MergeAnchor.Top?15:anchor==MergeAnchor.Left?13:14]=2;
        Assert(linear.Observe(line,14,line with {Cells=board}) && linear.Detected==new AlchemyRule(true,anchor),"line anchor");
        Assert(!linear.Observe(line,14,Probe(26)) && linear.Detected==null,"unexpected board invalidates inference");
    }
    var chain=Probe(8,15);
    chain.Cells[21]=chain.Cells[27]=2;
    var move=chain.Preview(14,new(false,MergeAnchor.Top));
    Assert(move.Chains==2 && move.Board[15]==3 && chain.Cells[14]==0,"follow moved anchor");
    var boundary=Probe(12,13);
    Assert(boundary.Preview(14,new(true,MergeAnchor.Placed)).Chains==1,"vertical line");
});
Check("alchemy_timed_advisor_handles_residue_and_fast_boundary",()=>
{
    Assert(!AlchemyAdvisor.Fast(60001) && AlchemyAdvisor.Fast(60000) && AlchemyAdvisor.MaxAutoSteps==600,"time switch");
    var board=AlchemyTurn.NewPractice();
    var advisor=new AlchemyAdvisor();
    board.Cells[15]=-1;
    Assert(advisor.Observe(board,15,AlchemyTurn.NewPractice()) && advisor.Detected==null,"water not evidence");
    var practice=new AlchemyPractice(new Random(109));
    for(int i=0;i<100 && practice.Current.HasMove;i++)
    {
        int time=300000-2600*i;
        int p=advisor.Recommend(practice.Current,time);
        Assert(practice.Current.CanPlay(p),"legal timed decision");
        practice.Play(p,time);
    }
});
Check("alchemy_mask_rotation_chains_and_clear", () =>
{
    var start = AlchemyTurn.NewPractice();
    Assert(start.Empty == 30 && AlchemyTurn.DisplayIndex(0,0)==5 && AlchemyTurn.DisplayIndex(5,6)==36, "map shape");
    var all = Enumerable.Range(0,42).Select(i=>AlchemyTurn.DisplayIndex(i/7,i%7));
    Assert(all.Distinct().Count()==42 && !start.CanPlay(41), "display rotation");
    var cells = new int[42];
    cells[13]=cells[14]=1;
    cells[21]=cells[27]=2;
    var turn = start with { Cells=cells };
    var (board,chains)=turn.Preview(15);
    Assert(chains==2 && board[15]==3 && AlchemyTurn.Total(board)==9 && turn.Cells[15]==0,"chain");
    Assert(turn.Recommend()==15,"find best chain");
    cells[15]=-1;
    Assert(turn.Preview(15).Board[15]==0 && !(turn with { Water=0 }).CanPlay(15),"water required");
});
Check("alchemy_timed_practice_legal_moves_and_timeout", () =>
{
    var practice=new AlchemyPractice(new Random(44));
    var t=practice.Current;
    for(int i=0;i<300 && t.Status=="playing";i++)
    {
        int move=t.Recommend();
        Assert(t.CanPlay(move),"advice on playable cell");
        t=practice.Play(move,300000-500*i);
        Assert(t.Cells.Length==42 && t.Water>=0 && t.Next is >=1 and <=9 && t.Score==AlchemyTurn.Total(t.Cells),"legal turn");
    }
    var fresh=new AlchemyPractice(new Random(21));
    Assert(fresh.Play(14,0).Status=="ended" && fresh.Steps==0,"no move after expiry");
});
Check("alchemy_practice_and_reward_thresholds", () =>
{
    var board = AlchemyBoardPreview.Parse("1 1 1\nX . 2");
    Assert(board.Practice([0,1,2]) == ". . 2\nX . 2", "merge three");
    Assert(board.Practice([3]) == "1 1 1\n. . 2" && board.Practice([4], 4) == "1 1 1\nX 4 2", "clear/place");
    foreach (int[] invalid in new int[][] { [0,0,0], [0,1,5], [0,1,7], [0] })
    {
        try { board.Practice(invalid); throw new Exception("invalid practice move accepted"); }
        catch (ArgumentException) { }
    }
    Assert(new uint[] {0,4999,5000,9999,10000,19999,20000,44999,45000}.Select(AlchemyBoardPreview.RewardEstimate)
        .SequenceEqual([24,24,28,28,32,32,36,36,40]), "reward thresholds");
});
Check("catalog_34_tasks_75_fields_370_entries", () =>
{
    Assert(catalog.Tasks.Count == 34 && catalog.Tasks.Sum(t => t.Fields.Count) == 75 && catalog.Buttons.Count == 370, "coverage");
    Assert(catalog.Tasks.SelectMany(t => t.Fields).Count(f => f.Type == "choice") == 22 && catalog.Tasks.SelectMany(t => t.Fields).Count(f => f.Type == "integer") == 19, "field types");
    Assert(catalog.Buttons.Select(b => b.Id).Distinct().Count() == 370, "button identities");
    Assert(FeatureOrganization.Locate(catalog.Button("BTN-372553779")) == new FeaturePlacement("routine", "九转炼丹"), "alchemy preview placement");
});
Check("original_initial_values_and_order_valid", () =>
{
    var plan = Fresh(); validator.RequireValid(plan);
    Assert(plan.Tasks.Count == 34 && plan.Tasks.All(t => !t.Enabled), "initial flags");
    Assert(plan.Tasks.Select(t => catalog.Task(t.DefinitionId).OriginalOrder).SequenceEqual(Enumerable.Range(1, 34)), "original order");
});
Check("all_75_values_round_trip", () =>
{
    var store = Store("all-fields"); var state = FixtureState();
    foreach (var task in state.ActivePlan.Tasks)
    {
        task.Enabled = true;
        foreach (var f in catalog.Task(task.DefinitionId).Fields.Where(f => f.Key != "enabled")) task.Values[f.Key] = f.Type == "integer" ? 17 : f.Options.Last(o => !o.IsSeparator).Index;
    }
    store.Save(state);
    Assert(JsonSerializer.Serialize(state, JsonFormat.Options) == JsonSerializer.Serialize(store.Load(), JsonFormat.Options), "round trip changed parameters");
});
Check("profiles_with_same_plan_names_are_isolated", () =>
{
    var store = Store("isolation"); var state = FixtureState(); var second = FixtureState().ActiveProfile;
    state.Profiles.Add(second);
    var firstTask = state.ActivePlan.Tasks.First(t => t.Values.ContainsKey("count")); firstTask.Values["count"] = 7;
    var secondTask = second.Plans[0].Tasks.Single(t => t.DefinitionId == firstTask.DefinitionId); secondTask.Values["count"] = 13;
    state.ActiveProfile.Farming.RepeatCount = 9; second.Farming.RepeatCount = 3;
    store.Save(state); var loaded = store.Load();
    Assert(loaded.Profiles[0].Plans[0].Tasks.Single(t => t.DefinitionId == firstTask.DefinitionId).Values["count"] == 7 && loaded.Profiles[1].Plans[0].Tasks.Single(t => t.DefinitionId == firstTask.DefinitionId).Values["count"] == 13, "cross-profile contamination");
    Assert(loaded.Profiles[0].Farming.RepeatCount == 9 && loaded.Profiles[1].Farming.RepeatCount == 3, "farming scope");
});
Check("copy_has_independent_ids_and_parameters", () =>
{
    var original = Fresh(); var copy = original.Copy("副本");
    Assert(copy.PlanId != original.PlanId && !copy.Tasks.Select(t => t.InstanceId).Intersect(original.Tasks.Select(t => t.InstanceId)).Any(), "identity cloning");
    copy.Tasks.First(t => t.Values.ContainsKey("count")).Values["count"] = 91;
    Assert(!original.Tasks.Any(t => t.Values.Values.Contains(91)), "shared dictionary");
});
Check("reorder_and_duplicate_definitions_round_trip", () =>
{
    var store = Store("order"); var state = FixtureState(); state.ActivePlan.Tasks.Reverse(); state.ActivePlan.Tasks.Insert(0, state.ActivePlan.Tasks[1].Copy());
    store.Save(state);
    Assert(state.ActivePlan.Tasks.Select(t => t.InstanceId).SequenceEqual(store.Load().ActivePlan.Tasks.Select(t => t.InstanceId)), "order changed");
});
Check("nonpositive_counts_rejected_even_when_disabled", () =>
{
    foreach (int count in new[] { 0, -1 }) { var plan = Fresh(); plan.Tasks.First(t => t.Values.ContainsKey("count")).Values["count"] = count; Reject(() => validator.RequireValid(plan)); }
});
Check("integer_overflow_import_rejected", () =>
{
    var store = Store("overflow"); var plan = Fresh(); var node = JsonNode.Parse(JsonSerializer.Serialize(plan, JsonFormat.Options))!;
    var task = node["tasks"]!.AsArray().First(t => t!["values"]!["count"] is not null)!; task["values"]!["count"] = 2147483648L;
    var file = Path.Combine(root, "overflow.json"); File.WriteAllText(file, node.ToJsonString()); Reject(() => store.ImportPlan(file));
});
Check("separator_choice_rejected_with_original_index", () =>
{
    var definition = catalog.Tasks.First(t => t.Fields.Any(f => f.Options.Any(o => o.IsSeparator)));
    var field = definition.Fields.First(f => f.Options.Any(o => o.IsSeparator)); var plan = Fresh();
    plan.Tasks.Single(t => t.DefinitionId == definition.Id).Values[field.Key] = field.Options.First(o => o.IsSeparator).Index;
    Reject(() => validator.RequireValid(plan));
});
Check("unknown_task_and_parameter_rejected", () =>
{
    var plan = Fresh(); plan.Tasks[0].DefinitionId = "future-task"; Reject(() => validator.RequireValid(plan));
    plan = Fresh(); plan.Tasks[0].Values["future-field"] = 1; Reject(() => validator.RequireValid(plan));
});
Check("duplicate_instance_identity_rejected", () =>
{
    var plan = Fresh(); plan.Tasks[1].InstanceId = plan.Tasks[0].InstanceId; Reject(() => validator.RequireValid(plan));
});
Check("future_version_rejected", () => { var plan = Fresh(); plan.SchemaVersion = 99; Reject(() => validator.RequireValid(plan)); });
Check("missing_required_json_member_rejected", () =>
{
    var store = Store("missing"); var node = JsonNode.Parse(JsonSerializer.Serialize(Fresh(), JsonFormat.Options))!.AsObject(); node.Remove("tasks");
    var file = Path.Combine(root, "missing.json"); File.WriteAllText(file, node.ToJsonString()); Reject(() => store.ImportPlan(file));
});
Check("unknown_json_member_rejected_without_silent_drop", () =>
{
    var store = Store("unknown"); var node = JsonNode.Parse(JsonSerializer.Serialize(Fresh(), JsonFormat.Options))!.AsObject(); node["newProperty"] = "do not discard";
    var file = Path.Combine(root, "unknown.json"); File.WriteAllText(file, node.ToJsonString()); Reject(() => store.ImportPlan(file));
});
Check("export_import_renews_ids_preserves_choices_order", () =>
{
    var store = Store("export"); var plan = Fresh(); plan.Tasks.Reverse(); var file = Path.Combine(root, "export.json"); store.ExportPlan(plan, file);
    var imported = store.ImportPlan(file); Assert(imported.PlanId != plan.PlanId, "import identity collision");
    Assert(imported.Tasks.Select(t => t.DefinitionId).SequenceEqual(plan.Tasks.Select(t => t.DefinitionId)), "import reordered");
    Assert(!File.ReadAllText(file).Contains("profileId", StringComparison.Ordinal), "profile metadata exported");
});
Check("workspace_null_plan_recovers_backup_without_losing_damaged_input", () =>
{
    var store = Store("null-plan"); var state = FixtureState(); store.Save(state); store.Save(state);
    var backup = File.ReadAllBytes(store.BackupPath);
    var node = JsonNode.Parse(File.ReadAllText(store.FilePath))!;
    node["profiles"]![0]!["plans"]![0] = null;
    string bad = node.ToJsonString();
    File.WriteAllText(store.FilePath, bad);
    var loaded = store.Load();
    Assert(loaded.ActivePlan.PlanId == state.ActivePlan.PlanId && store.RecoveryNotice != null, "no recovery");
    Assert(backup.SequenceEqual(File.ReadAllBytes(store.BackupPath)) &&
        Directory.GetFiles(store.DirectoryPath,"*.damaged-*").Any(p=>File.ReadAllText(p)==bad), "lost original");
    store.Load();
    Assert(store.RecoveryNotice == null, "repeated recovery");
    File.WriteAllText(store.FilePath,bad);
    File.WriteAllText(store.BackupPath,bad);
    Reject(()=>store.Load());
    Assert(File.ReadAllText(store.FilePath)==bad && File.ReadAllText(store.BackupPath)==bad,"overwrote invalid inputs");
});
Check("invalid_save_preserves_last_good_file", () =>
{
    var store = Store("invalid-save"); var state = FixtureState(); store.Save(state); var original = File.ReadAllBytes(store.FilePath);
    state.ActivePlan.Tasks[0].DefinitionId = "invalid"; Reject(() => store.Save(state)); Assert(original.SequenceEqual(File.ReadAllBytes(store.FilePath)), "valid file overwritten");
});
Check("damaged_primary_recovers_backup_and_preserves_damage", () =>
{
    var store = Store("recovery"); var state = FixtureState(); state.ActivePlan.Name = "上一份有效方案"; store.Save(state); state.ActivePlan.Name = "较新方案"; store.Save(state);
    File.WriteAllText(store.FilePath, "{damaged"); var recovered = store.Load(); Assert(recovered.ActivePlan.Name == "上一份有效方案", "backup not restored");
    Assert(Directory.GetFiles(store.DirectoryPath, "*.damaged-*").Any(p => File.ReadAllText(p) == "{damaged"), "damage lost"); Assert(store.RecoveryNotice is not null, "recovery not reported");
});
Check("missing_primary_recovers_existing_backup", () =>
{
    var store = Store("missing-primary"); var state = FixtureState(); store.Save(state); store.Save(state); File.Delete(store.FilePath);
    Assert(store.Load().ActivePlan.PlanId == state.ActivePlan.PlanId, "missing primary reset instead of recovering");
});
Check("two_invalid_files_are_not_silently_reset", () =>
{
    var store = Store("two-invalid"); Directory.CreateDirectory(store.DirectoryPath); File.WriteAllText(store.FilePath, "bad-primary"); File.WriteAllText(store.BackupPath, "bad-backup");
    Reject(() => store.Load()); Assert(File.ReadAllText(store.FilePath) == "bad-primary" && File.ReadAllText(store.BackupPath) == "bad-backup", "bad files destroyed");
});
Check("export_cannot_overwrite_workspace_or_backup", () =>
{
    var store = Store("self-export"); var state = FixtureState(); store.Save(state); Reject(() => store.ExportPlan(state.ActivePlan, store.FilePath)); Reject(() => store.ExportPlan(state.ActivePlan, store.BackupPath));
});
Check("workspace_lease_prevents_concurrent_overwrite", () =>
{
    var store = Store("lease"); using (store.AcquireLease()) Reject(() => { using var duplicate = store.AcquireLease(); }); using var released = store.AcquireLease();
});
Check("backend_remains_unavailable_after_enabling_tasks", () =>
{
    var plan = Fresh(); foreach (var task in plan.Tasks) task.Enabled = true; Assert(!new UnconnectedBackend().Check(plan).Available, "configuration unlocks fake execution");
});
Check("farming_invalid_delay_and_unknown_target_rejected", () =>
{
    var state = FixtureState(); state.ActiveProfile.Farming.SettlementDelayMs = 0; Reject(() => validator.RequireValid(state));
    state.ActiveProfile.Farming.SettlementDelayMs = 1; state.ActiveProfile.Farming.FeatureId = "unknown"; Reject(() => validator.RequireValid(state));
});

Check("drop_preview_covers_all_executable_routes_and_variants", () =>
{
    foreach (var route in DungeonExecutionCatalog.AllMaps)
    {
        var drops = DungeonDropCatalog.Find(route);
        Assert(drops is { Items.Count: > 0 and <= 8 } && drops.Items.All(s => s.Length > 0 && s.Trim() == s),
            $"Missing or malformed preview for {route.ControlId}/{route.MapId}");
    }
});
Check("drop_preview_matches_official_items_and_selected_rooms", () =>
{
    DungeonDropPreview Map(int id) => DungeonDropCatalog.Find(DungeonExecutionCatalog.Maps.First(m => m.MapId == id))!;
    DungeonDropPreview Route(uint id) => DungeonDropCatalog.Find(DungeonExecutionCatalog.Maps.Single(m => m.ControlId == id))!;
    Assert(Map(3).BossName == "金之祖巫" && Map(3).Items.SequenceEqual(["究天链"]), "未央宫");
    Assert(Map(66) is { BossName: "香音神", Note: "自动续打 Boss 房" } &&
        Map(66).Items.SequenceEqual(["空谷枝", "碧潮石", "幽弦绢", "幻响防具制作书"]), "魔音幽谷");
    Assert(Map(507).Items.SequenceEqual(["各职业那刹武器制作书", "那刹寂魄", "冥寂铁", "鬼影叶", "琥珀露", "青冥绡"]), "噩梦彼岸花海");
    foreach (var (id, boss, label) in new[] { (501, "亚窳", "噩梦通冥铁索"), (504, "冥蛊师", "噩梦岁暮荒园"),
        (507, "叶妖沙华", "噩梦叶妖沙华"), (510, "摆渡冥将", "噩梦摆渡冥将"),
        (513, "幽冥鬼子", "噩梦幽冥鬼子"), (601, "伏藏龙", "噩梦伏藏龙") })
    {
        Assert(Map(id).BossName == boss && Map(id).Note == $"当前路线自动续打「{label}」Boss 房" && !Map(id).Note.Contains('#'), boss);
    }
    Assert(Map(9001).Items.SequenceEqual(["九佑玄晶", "九佑莲叶", "九佑魂珏"]) && Map(9009).BossName == "湿婆·善/恶", "神域");
    Assert(Route(369431331).Items.SequenceEqual(["永生玄晶", "永生莲刺", "永生魂锥"]) &&
        Route(369431328).Items.SequenceEqual(["永生玄晶", "永生莲蕊", "永生魂环"]), "永生泉");
    Assert(Map(2008).Items.SequenceEqual(["蟾衣", "蟾酥", "蟾舌", "蟾肝", "蟾胆", "五毒印"]), "蟾之地狱");
    Assert(Map(2023).BossName == "转轮王" && Map(2023).Items.SequenceEqual(["转轮王材料礼包", "转轮王通关礼包"]), "转轮地狱");
    Assert(Map(6021).Items.Contains("宝珠舍利") && Map(2112).Items.Contains("魔猿皮"), "宝珠地藏 / 桃花林");
    Assert(Map(2173).Items.SequenceEqual(["花印", "曼陀罗华香囊"]), "极乐试炼");
    Assert(Map(2034).BossName=="五行祖巫" && Map(2034).Items.SequenceEqual(["雪鸟之羽","蓝凫之羽"]) &&
        Map(2054).BossName=="四象祖巫" && Map(2054).Items.SequenceEqual(["雪鸟之羽","蓝凫之羽","紫燕之羽碎片"]) &&
        Map(2067).BossName=="三才祖巫" && Map(2067).Items.SequenceEqual(["蓝凫之羽","紫燕之羽碎片","金鹏羽丝"]),"守卫三门");
    var gates=QuickStage.Options(catalog).Where(q=>q.Map.ExecutionCategory=="guardian").ToArray();
    Assert(gates.Length==4 && gates.Single(q=>q.Matches("金鹏羽丝")).Map.MapId==2067 &&
        gates.Single(q=>q.Matches("金鹏之羽碎片")).Map.MapId==2126 &&
        gates.Count(q=>q.Matches("紫燕之羽碎片"))==2 && Map(2126).Note.Contains("只结算城西主关"),"gate searches");
    Assert(Map(2126).Items.SequenceEqual(["彤鹤羽绒", "金鹏之羽碎片", "城西羽毛宝箱"]) && Map(2126).Note.Contains("两仪祖巫"), "城西");
    Assert(Route(372446799).Items.Contains("无冥第二心法武器制作书") && !Map(48).Items.Contains("无冥第二心法武器制作书") &&
        !Route(372446793).Items.Any(s => s.Contains("制作书")), "special selectors");
});
Check("corrected_dungeon_labels_keep_legacy_lookup", () =>
{
    var stages = catalog.Families.SelectMany(f => f.Regions).SelectMany(r => r.Stages).ToDictionary(s => s.Id);
    var spiral = catalog.Button("BTN-369433306");
    Assert(catalog.Families.Single(f => f.Id == "family-4").Name == "螺旋地狱" &&
        spiral.OriginalPath.Contains("螺旋地域") && FeatureOrganization.Locate(spiral).Group == "螺旋地狱" &&
        stages[369433306].Name == "转轮地狱+转轮王" && spiral.Name == stages[369433306].Name, "spiral");
    foreach (var id in new uint[] { 369394310, 369394339 }) Assert(stages[id].Name == "钟晷极地", "钟晷极地");
    foreach (var id in new uint[] { 369394308, 369394337, 369394321, 369394349 })
        Assert(stages[id].Name == stages[id].Name.Trim(), "stage whitespace");
});
Check("time_repeat_requires_level_80_on_pet_and_ancient_maps", () =>
{
    var data = new GameResourceReadback(new("a","b","c","d"), DateTimeOffset.Now, new Dictionary<string,ResourceObservation>(), []);
    foreach (var id in DungeonExecutionCatalog.Maps.Where(m => m.ExecutionCategory is "pet" or "ancient")
        .Select(m => m.MapId).Union([2112, 2146]))
        Assert(MapEligibilityCatalog.Check(id, data with { PlayerLevel = 79 }).Code == "LevelNotMet" &&
            MapEligibilityCatalog.Check(id, data with { PlayerLevel = 80 }).Allowed, $"Lv.80 gate {id}");
});

Check("hierarchy_regions_match_exe_and_screenshots", () =>
{
    Assert(catalog.Families.Count == 7 && catalog.Families.SelectMany(f => f.Regions).Sum(r => r.Stages.Count) == 262, "hierarchy coverage");
    Assert(catalog.Families[0].Regions.Take(6).Select(r => r.Stages.Count).SequenceEqual(new[] { 16, 13, 10, 7, 16, 4 }), "main map membership");
    Assert(catalog.Families[0].Regions[0].Stages.First().Name == "玄武门", "visual stage order");
    Assert(catalog.Families[2].Regions.Select(r => r.Name).SequenceEqual(new[] { "镜域", "九佑", "湮灭", "永生" }), "domain groups must follow actual group box captions");
    Assert(!catalog.Families.SelectMany(f => f.Regions).SelectMany(r => r.Stages).Any(s => s.OriginalName == "按钮_分解羽枝" || s.OriginalName == "按钮_守卫须弥山城西1"), "non-stage actions included in stage selector");
    Assert(catalog.Families[0].Regions[0].Stages.Any(s => s.Name == "冥海") && catalog.Families[0].Regions[0].Stages.Any(s => s.Name == "万佛朝堂"), "non-prefix stages lost");
});
TaskInstance Dungeon()
{
    var family = catalog.Families[0]; var region = family.Regions[0];
    return new() { Kind = "dungeon", DefinitionId = "DUNGEON", Enabled = true, Dungeon = new() { FamilyId = family.Id, RegionId = region.Id, StageId = region.Stages[0].Id } };
}
Check("plan_delete_durable_save_and_last_replacement", () =>
{
    var store=Store("delete-durable");
    var state=FixtureState();
    var profile=state.ActiveProfile;
    var keep=state.ActivePlan;
    var copy=keep.Copy("将删除");
    profile.Plans=[keep,copy];
    profile.ActivePlanId=copy.PlanId;
    store.Save(state);
    bool Persist(){ store.Save(state);return true; }
    Assert(PlanTaskEdits.DeleteCurrent(profile,copy.PlanId,Persist),"delete");
    var first=store.Load();
    Assert(first.ActiveProfile.Plans.Single().PlanId==keep.PlanId && first.ActivePlan.PlanId==keep.PlanId,"selection");
    Assert(PlanTaskEdits.DeleteCurrent(profile,keep.PlanId,Persist),"remove last");
    var blank=store.Load();
    Assert(blank.ActiveProfile.Plans.Count==1 && blank.ActivePlan.PlanId!=keep.PlanId && blank.ActivePlan.Tasks.Count==0,"retained blank");
});
Check("plan_delete_by_identity_rollback_and_last_plan", () =>
{
    var a = new RoutinePlan {Name="同名"};
    var b = new RoutinePlan {Name="同名"};
    var other = new RoutinePlan {Name="独立"};
    var profile = new LocalProfile { Plans=[a,b,other], ActivePlanId=b.PlanId, QuickDaily=a.Copy("一键日常") };
    var quick=profile.QuickDaily;
    var original=profile.Plans;
    Assert(!PlanTaskEdits.DeleteCurrent(profile,a.PlanId,()=>throw new Exception("wrong save")), "stale");
    Assert(!PlanTaskEdits.DeleteCurrent(profile,b.PlanId,()=>false) && profile.Plans==original &&
        profile.ActivePlanId==b.PlanId,"save failed");
    Assert(PlanTaskEdits.DeleteCurrent(profile,b.PlanId,()=>true) && profile.Plans.SequenceEqual([a,other]) &&
        profile.ActivePlanId==other.PlanId,"remove by identity");
    Assert(PlanTaskEdits.DeleteCurrent(profile,other.PlanId,()=>true) && profile.ActivePlanId==a.PlanId,"last in list");
    Assert(PlanTaskEdits.DeleteCurrent(profile,a.PlanId,()=>true) && profile.Plans.Single().Tasks.Count==0 &&
        profile.ActivePlanId==profile.Plans.Single().PlanId && profile.ActivePlanId!=a.PlanId && profile.QuickDaily==quick,"empty fallback");
});
Check("new_workspace_is_blank_with_preserved_legacy_reference", () =>
{
    var state = WorkspaceState.Create(catalog); Assert(state.ActivePlan.Tasks.Count == 0, "new plan is cluttered");
    Assert(state.ActiveProfile.Plans.Single(p => p.Name == "原版日常参考").Tasks.Count == 34, "reference lost");
});
Check("hierarchical_selection_round_trip_and_cross_region_rejection", () =>
{
    var store = Store("dungeon"); var state = FixtureState(); var task = Dungeon(); state.ActivePlan.Tasks.Insert(0, task); store.Save(state);
    Assert(store.Load().ActivePlan.Tasks[0].Dungeon!.StageId == task.Dungeon!.StageId, "selection lost");
    task.Dungeon.StageId = catalog.Families[1].Regions[0].Stages[0].Id; Reject(() => validator.RequireValid(state));
});
Check("dungeon_copy_has_independent_options", () =>
{
    var task = Dungeon(); var copy = task.Copy(); copy.Settings.DoNotClear = false; copy.Dungeon!.StageId = catalog.Families[0].Regions[0].Stages[1].Id;
    Assert(task.Settings.DoNotClear && task.Dungeon!.StageId != copy.Dungeon.StageId && task.InstanceId != copy.InstanceId, "shared nested configuration");
});
Check("v1_migration_preserves_all_fields_and_legacy_farming_draft", () =>
{
    var state = FixtureState(); state.SchemaVersion = 1; state.ActivePlan.SchemaVersion = 1; state.ActiveProfile.Farming.RepeatCount = 67;
    var taskIds = state.ActivePlan.Tasks.Select(t => t.InstanceId).ToArray(); ConfigurationMigration.Upgrade(state, catalog); validator.RequireValid(state);
    Assert(state.SchemaVersion == 3 && state.ActivePlan.SchemaVersion == 3 && taskIds.SequenceEqual(state.ActivePlan.Tasks.Select(t => t.InstanceId)), "migration changed plan identities");
    Assert(state.ActiveProfile.FarmingDraft!.Settings.RepeatCount == 67 && state.ActiveProfile.FarmingDraft.Dungeon!.StageId == 0x16276fa8, "legacy draft lost");
});
Check("actual_v1_json_load_migrates_missing_new_members", () =>
{
    var store = Store("v1-file"); var state = FixtureState();
    var node = JsonNode.Parse(JsonSerializer.Serialize(state, JsonFormat.Options))!.AsObject(); node["schemaVersion"] = 1;
    foreach (var profile in node["profiles"]!.AsArray())
    {
        profile!.AsObject().Remove("farmingDraft");
        foreach (var plan in profile["plans"]!.AsArray())
        {
            plan!["schemaVersion"] = 1;
            foreach (var task in plan["tasks"]!.AsArray()) { task!.AsObject().Remove("kind"); task.AsObject().Remove("dungeon"); task.AsObject().Remove("settings"); }
        }
    }
    Directory.CreateDirectory(store.DirectoryPath); File.WriteAllText(store.FilePath,node.ToJsonString());
    var loaded = store.Load();
    Assert(loaded.SchemaVersion == 3 && loaded.ActivePlan.Tasks.Count == 34 && loaded.ActivePlan.Tasks.All(t => t.Kind == "daily" && t.Settings is not null), "v1 on-disk migration failed");
    Assert(File.ReadAllText(store.FilePath) == node.ToJsonString(), "loading silently rewrote the old file");
});
var now = DateTimeOffset.UtcNow;
Check("shared_stamina_not_counted_once_per_task", () =>
{
    var pool = new Dictionary<string,ResourceObservation> { ["stamina"] = new(100,now) };
    var requests = new[] { new ResourceRequest(Guid.NewGuid(),8,new[] { new ResourceCost("stamina",10) }), new ResourceRequest(Guid.NewGuid(),8,new[] { new ResourceCost("stamina",10) }) };
    var result = SharedResourcePlanner.Allocate(requests,pool,new Dictionary<string,int>(),now);
    Assert(result[0].AllocatedRounds == 8 && result[1].AllocatedRounds == 2, "stamina double spent");
});
Check("quota_is_shared_between_maps_with_same_pool", () =>
{
    var pool = new Dictionary<string,ResourceObservation> { ["nightmare"] = new(3,now) };
    var requests = new[] { new ResourceRequest(Guid.NewGuid(),2,new[] { new ResourceCost("nightmare",1) }), new ResourceRequest(Guid.NewGuid(),2,new[] { new ResourceCost("nightmare",1) }) };
    var result = SharedResourcePlanner.Allocate(requests,pool,new Dictionary<string,int>(),now);
    Assert(result[0].AllocatedRounds == 2 && result[1].AllocatedRounds == 1, "quota treated per map");
});
Check("reserve_and_multiple_resource_limits_respected", () =>
{
    var pool = new Dictionary<string,ResourceObservation> { ["stamina"] = new(100,now), ["quota"] = new(5,now) };
    var request = new[] { new ResourceRequest(Guid.NewGuid(),20,new[] { new ResourceCost("stamina",10), new ResourceCost("quota",1) }) };
    var result = SharedResourcePlanner.Allocate(request,pool,new Dictionary<string,int> { ["stamina"] = 70 },now);
    Assert(result[0].AllocatedRounds == 3, "reserve ignored");
});
Check("missing_stale_and_unconfirmed_balances_stay_unknown", () =>
{
    var request = new[] { new ResourceRequest(Guid.NewGuid(),2,new[] { new ResourceCost("stamina",10) }) };
    foreach (var pool in new[] { new Dictionary<string,ResourceObservation>(), new() { ["stamina"] = new(100,now.AddMinutes(-3)) }, new() { ["stamina"] = new(100,now,false) } })
        Assert(SharedResourcePlanner.Allocate(request,pool,new Dictionary<string,int>(),now)[0].Status == "unknown", "unknown treated as free");
});
Check("unknown_cost_is_not_free_but_confirmed_zero_cost_is_supported", () =>
{
    var requests = new[] { new ResourceRequest(Guid.NewGuid(),5,Array.Empty<ResourceCost>()), new ResourceRequest(Guid.NewGuid(),5,Array.Empty<ResourceCost>(),true) };
    var result = SharedResourcePlanner.Allocate(requests,new Dictionary<string,ResourceObservation>(),new Dictionary<string,int>(),now);
    Assert(result[0].Status == "unknown" && result[1].AllocatedRounds == 5, "free inference wrong");
});
Check("invalid_resource_cost_and_duplicate_pool_rejected", () =>
{
    Reject(() => SharedResourcePlanner.Allocate(new[] { new ResourceRequest(Guid.NewGuid(),1,new[] { new ResourceCost("p",0) }) },new Dictionary<string,ResourceObservation>(),new Dictionary<string,int>(),now));
    Reject(() => SharedResourcePlanner.Allocate(new[] { new ResourceRequest(Guid.NewGuid(),1,new[] { new ResourceCost("p",1),new ResourceCost("p",1) }) },new Dictionary<string,ResourceObservation>(),new Dictionary<string,int>(),now));
});
Check("local_profile_never_becomes_an_authenticated_save", () =>
{
    var gateway = new UnconnectedAccountGateway(); Assert(!gateway.Available && !gateway.Snapshot.Authenticated && gateway.Snapshot.ActiveSave is null, "fake account context");
});

Check("all_catalog_destinations_are_mapped_without_reclassifying_survival", () =>
{
    var routes=catalog.Buttons.Select(b=>(b,r:FeatureRoutes.Resolve(b))).ToArray();
    var missing=routes.Where(x=>x.r.Page=="reference").Select(x=>x.b.OriginalName).ToArray();
    Assert(missing.Length==0,"missing destination: "+string.Join(",",missing));
    Assert(routes.Count(x=>x.r.Page=="stage")==261,"dungeon count");
    Assert(routes.Count(x=>x.r.Page=="survival")==9,"separate historical survival controls");
    Assert(routes.Count(x=>x.r.Page=="routine" && x.r.Group!="九转炼丹")==54,"daily shortcuts");
    var options=QuickStage.Options(catalog);
    foreach(var (b,_) in routes.Where(x=>x.r.Page=="stage"))
    {
        var stage=options.Single(x=>x.Map.ControlId==b.OriginalControlId);
        var task=stage.TaskFor(1,b.OriginalControlId==372070188);
        validator.RequireValid(new RoutinePlan { Tasks=[task] });
        Assert(DungeonExecutionCatalog.Find(task)?.ControlId==b.OriginalControlId,"wrong destination "+b.OriginalName);
    }
    Assert(routes.Count(x=>x.r.Page=="companions")==2 &&
        routes.Single(x=>x.b.OriginalControlId==370330724).r.Group=="宠物背包" &&
        routes.Single(x=>x.b.OriginalControlId==370747513).r.Group=="坐骑背包","both bag routes");
    var retired=routes.Where(x=>x.r.Page=="retired").ToList();
    Assert(retired.Count==16 && retired.All(x=>x.b.OriginalPath.Last() is "捕捉宠物" or "捕捉坐骑" &&
        !FeatureOrganization.Locate(x.b).CanQueue),"only historical capture controls retired");
});
Check("source_areas_keep_daily_inventory_and_composite_separate", () =>
{
    var placements = catalog.Buttons.Select(b => (Button:b, Placement:FeatureOrganization.Locate(b))).ToList();
    Assert(placements.Count(p => p.Placement.Area == "planner") == 1, "composite launcher mixed into single actions");
    Assert(placements.Single(p => p.Placement.Area == "planner").Button.OriginalControlId == 370062327, "wrong composite entry");
    Assert(placements.Where(p => p.Placement.Area == "inventory").Select(p => p.Placement.Group).Distinct().Count() == 5, "inventory/crafting group missing");
    Assert(placements.Where(p => p.Placement.Area == "companions").Select(p => p.Placement.Group).Distinct().Count() == 2, "bag group missing");
    Assert(placements.Count(p => p.Placement.Group == "次数重置") == 19 && placements.Where(p => p.Placement.Group == "次数重置").All(p => p.Placement.Area == "routine" && p.Placement.CanQueue), "daily reset sources missing");
});
Check("single_daily_sources_exclude_local_survival_and_composite_launcher", () =>
{
    var actions = catalog.Buttons.Where(b => FeatureOrganization.Locate(b).CanQueue).ToList();
    Assert(actions.Count == 54, "expected 35 single daily buttons and 19 resets; survival has its own local entry");
    foreach (var button in actions) validator.RequireValid(new RoutinePlan { Tasks = [FeatureOrganization.CreateAction(button)] });
    Assert(!actions.Any(b => b.OriginalControlId == 370062327), "composite can recursively enqueue itself");
});
Check("mixed_plan_actions_recipes_dungeons_round_trip_and_copy", () =>
{
    var state = WorkspaceState.Create(catalog); var store = Store("mixed");
    var family = catalog.Families[0]; var region = family.Regions[0];
    state.ActivePlan.Tasks = [FeatureOrganization.CreateAction(catalog.Button("BTN-370062313")), catalog.Task("RCP-020").Create(), new TaskInstance { Kind = "dungeon", DefinitionId = "DUNGEON", Dungeon = new() { FamilyId = family.Id, RegionId = region.Id, StageId = region.Stages[0].Id } }];
    var before = JsonSerializer.Serialize(state, JsonFormat.Options); store.Save(state);
    Assert(JsonSerializer.Serialize(store.Load(), JsonFormat.Options) == before, "mixed plan lost source/parameters/order");
    var copy = state.ActivePlan.Copy("mixed copy"); copy.Tasks[0].Enabled = false;
    Assert(copy.Tasks[0].InstanceId != state.ActivePlan.Tasks[0].InstanceId && state.ActivePlan.Tasks[0].Enabled, "action copies share identity or state");
    string export = Path.Combine(root, "mixed-export.json"); store.ExportPlan(state.ActivePlan, export); var imported = store.ImportPlan(export);
    Assert(imported.Tasks.Select(t => t.Kind).SequenceEqual(new[] { "action", "daily", "dungeon" }) && imported.Tasks[0].DefinitionId == "BTN-370062313", "mixed export/import changed source kinds");
});
Check("parameterized_and_infrastructure_sources_cannot_be_forged_as_actions", () =>
{
    foreach (var button in catalog.Buttons.Where(b => !FeatureOrganization.Locate(b).CanQueue))
    {
        Reject(() => FeatureOrganization.CreateAction(button));
        var historical = new TaskInstance { Kind = "action", DefinitionId = button.Id };
        if (!DailyExecutionCatalog.IsLocalSurvival(historical))
            Reject(() => validator.RequireValid(new RoutinePlan { Tasks = [historical] }));
    }
    Reject(() => validator.RequireValid(new RoutinePlan { Tasks = [new TaskInstance { Kind = "action", DefinitionId = "BTN-unknown" }] }));
});
Check("single_action_rejects_undefined_values_and_extra_repetition", () =>
{
    var action = FeatureOrganization.CreateAction(catalog.Button("BTN-370062313"));
    action.Values["target"] = 1; Reject(() => validator.RequireValid(new RoutinePlan { Tasks = [action] }));
    action.Values.Clear(); action.Settings.RepeatCount = 5; Reject(() => validator.RequireValid(new RoutinePlan { Tasks = [action] }));
    action.Settings.RepeatCount = 1; action.Settings.AllowPointCurrency = true; Reject(() => validator.RequireValid(new RoutinePlan { Tasks = [action] }));
});
Check("v2_disk_migration_preserves_full_plan_and_farming_draft", () =>
{
    var state = FixtureState(); var store = Store("v2-migration");
    var family = catalog.Families[0]; var region = family.Regions[0];
    var draft = new TaskInstance { Kind = "dungeon", DefinitionId = "DUNGEON", Dungeon = new() { FamilyId = family.Id, RegionId = region.Id, StageId = region.Stages[^1].Id }, Settings = new() { RepeatCount = 81, SettlementDelayMs = 1200, BetweenRoundsMs = 3400, PointBudget = 7 } };
    state.ActiveProfile.FarmingDraft = draft; state.ActivePlan.Tasks.Add(draft.Copy());
    var node = JsonNode.Parse(JsonSerializer.Serialize(state, JsonFormat.Options))!; node["schemaVersion"] = 2;
    foreach (var profile in node["profiles"]!.AsArray()) foreach (var plan in profile!["plans"]!.AsArray()) plan!["schemaVersion"] = 2;
    Directory.CreateDirectory(store.DirectoryPath); string text = node.ToJsonString(); File.WriteAllText(store.FilePath, text);
    var loaded = store.Load();
    Assert(loaded.SchemaVersion == 3 && loaded.ActivePlan.SchemaVersion == 3 && loaded.ActivePlan.Tasks.Count == 35, "v2 not upgraded");
    Assert(JsonSerializer.Serialize(loaded.ActiveProfile.FarmingDraft, JsonFormat.Options) == JsonSerializer.Serialize(draft, JsonFormat.Options), "v2 draft overwritten by v1 legacy default");
    Assert(loaded.ActivePlan.Tasks.Select(t => t.InstanceId).SequenceEqual(state.ActivePlan.Tasks.Select(t => t.InstanceId)) && File.ReadAllText(store.FilePath) == text, "v2 identities changed or old file rewritten on read");
});

Check("bulk_remove_and_restore_preserve_noncontiguous_order_and_parameters", () =>
{
    var plan = Fresh(); plan.Tasks[0].Enabled = true; plan.Tasks[3].Enabled = true;
    string before = JsonSerializer.Serialize(plan, JsonFormat.Options);
    var removed = PlanTaskEdits.Remove(plan, new HashSet<Guid> { plan.Tasks[0].InstanceId, plan.Tasks[3].InstanceId, plan.Tasks[^1].InstanceId });
    Assert(plan.Tasks.Count == 31 && removed.Items.Select(i => i.Index).SequenceEqual(new[] { 0, 3, 33 }), "wrong deletion targets");
    PlanTaskEdits.Restore(plan, removed);
    Assert(JsonSerializer.Serialize(plan, JsonFormat.Options) == before, "undo lost order, identity, flags or options");
});
Check("delete_unknown_identity_and_restore_wrong_plan_are_atomic", () =>
{
    var plan = Fresh(); string before = JsonSerializer.Serialize(plan, JsonFormat.Options);
    Reject(() => PlanTaskEdits.Remove(plan, new HashSet<Guid> { plan.Tasks[0].InstanceId, Guid.NewGuid() }));
    Assert(JsonSerializer.Serialize(plan, JsonFormat.Options) == before, "partial delete on stale identity");
    var removed = PlanTaskEdits.Remove(plan, new HashSet<Guid> { plan.Tasks[0].InstanceId });
    var other = Fresh(); string otherBefore = JsonSerializer.Serialize(other, JsonFormat.Options);
    Reject(() => PlanTaskEdits.Restore(other, removed));
    Assert(JsonSerializer.Serialize(other, JsonFormat.Options) == otherBefore, "restore leaked into another plan");
    plan.Tasks.Insert(0, removed.Items[0].Task); before = JsonSerializer.Serialize(plan, JsonFormat.Options);
    Reject(() => PlanTaskEdits.Restore(plan, removed));
    Assert(JsonSerializer.Serialize(plan, JsonFormat.Options) == before, "restore overwrote an existing identity");
});
Check("standalone_preparation_does_not_enqueue_or_mutate_source", () =>
{
    var plan = Fresh(); var source = plan.Tasks.First(t => t.Values.ContainsKey("count"));
    string before = JsonSerializer.Serialize(plan, JsonFormat.Options);
    var request = StandaloneTask.Prepare(catalog, source);
    Assert(request.Tasks.Count == 1 && request.Tasks[0].Enabled && request.Tasks[0].InstanceId != source.InstanceId, "invalid single snapshot");
    request.Tasks[0].Values["count"] = 91;
    Assert(JsonSerializer.Serialize(plan, JsonFormat.Options) == before && !source.Enabled, "single request mutated source/queue");
});
Check("standalone_invalid_parameters_rejected_and_unconnected_backend_blocks", () =>
{
    var source = catalog.Task("RCP-020").Create(); source.Values["count"] = 0;
    Reject(() => StandaloneTask.Prepare(catalog, source)); source.Values["count"] = 3;
    Assert(!new UnconnectedBackend().Check(StandaloneTask.Prepare(catalog, source)).Available, "single request bypassed execution gate");
});

AccountSessionChecks.Run(catalog, Check);
Check("material_trial_scope_blocks_batch_currency_and_other_targets", () =>
{
    var family = catalog.Families.Single(f => f.Regions.Any(r => r.Stages.Any(s => s.Id == MaterialTrialCapability.OriginalControl)));
    var region = family.Regions.Single(r => r.Stages.Any(s => s.Id == MaterialTrialCapability.OriginalControl));
    var task = new TaskInstance { Kind = "dungeon", DefinitionId = "DUNGEON", Dungeon = new() { FamilyId = family.Id, RegionId = region.Id, StageId = MaterialTrialCapability.OriginalControl } };
    Assert(MaterialTrialCapability.Blocker(task) is null,"verified trial unavailable");
    task.Settings.RepeatCount = 2; Assert(MaterialTrialCapability.Blocker(task) is null,"continuous farming unavailable"); task.Settings.RepeatCount = 1;
    task.Settings.AllowPointCurrency = true; Assert(MaterialTrialCapability.Blocker(task) is not null,"point spending admitted"); task.Settings.AllowPointCurrency = false;
    task.Settings.DoNotClear = false; Assert(MaterialTrialCapability.Blocker(task) is null,"clear mode unavailable"); task.Settings.DoNotClear = true;
    task.Dungeon.StageId = 0x1627e538; Assert(DungeonExecutionCatalog.Find(task)?.MapId == 513,"nightmare identity mismatch");
});
Check("unfinished_material_run_remains_uncertain_on_restart_without_replay", () =>
{
    var journal = new MaterialRunJournal(Path.Combine(root,"material-journal-"+Guid.NewGuid().ToString("N")));
    var r = new MaterialRunRecord(Guid.NewGuid(),DateTimeOffset.UtcNow,null,"running","settling",true,false,null,null);
    journal.Write(r);
    var restored = journal.Read().Single();
    Assert(restored.Status == "uncertain" && !restored.Confirmed && restored.RunId == r.RunId,"crash became successful completion");
    journal.Write(r with { Status = "completed", EndedAt = DateTimeOffset.UtcNow, Confirmed = true });
    Assert(journal.Read().Count == 1 && journal.Read()[0].Confirmed,"confirmed terminal record lost or duplicated");
});
Check("material_drops_survive_restart_and_old_records_remain_unknown", () =>
{
    var journal = new MaterialRunJournal(Path.Combine(root,"material-drops-"+Guid.NewGuid().ToString("N")));
    var r = new MaterialRunRecord(Guid.NewGuid(),DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,"completed","ended",true,true,null,0,
        [new(102000015,"桃木枝",3),new(103000015,"丹霞土",2)]);
    journal.Write(r);
    var saved = journal.Read().Single();
    Assert(saved.Drops!.SequenceEqual(r.Drops!) && !saved.PartialDropDetails,"complete drop details changed on disk");
    journal.Write(r with { RunId = Guid.NewGuid(), PartialDropDetails = true });
    var partial = journal.Read()[0];
    Assert(partial.Drops!.SequenceEqual(r.Drops!) && partial.PartialDropDetails,"partial drop details changed on disk");
    journal.Write(r with { RunId = Guid.NewGuid(), Drops = null });
    Assert(journal.Read()[0] is { Drops: null, PartialDropDetails: false },"legacy unknown became zero drops");
    journal.Write(r with { RunId = Guid.NewGuid(), Drops = [] });
    Assert(journal.Read()[0] is { Drops.Count: 0, PartialDropDetails: false },"empty confirmed drops became unknown");
    Reject(() => journal.Write(r with { Drops = [new(1,"bad",0)] }));
    Reject(() => journal.Write(r with { Drops = [new(1,"bad\nname",1)] }));
    Reject(() => journal.Write(r with { Drops = [new(1,"A",1),new(1,"A",2)] }));
    Reject(() => journal.Write(r with { Confirmed = false }));
    Reject(() => journal.Write(r with { Drops = null, PartialDropDetails = true }));
    Reject(() => journal.Write(r with { Drops = [], PartialDropDetails = true }));
    Assert(journal.Read().Count == 4,"invalid projection damaged existing history");
});
Check("journal_bounded_by_whole_records_and_cannot_poison_next_read",()=>{
    var directory=Path.Combine(root,"bounds");
    var journal=new MaterialRunJournal(directory);
    var now=DateTimeOffset.UtcNow;
    var phase=new MaterialRunRecord(Guid.NewGuid(),now,now,"completed","ended",true,true,new string('重',1450000),1,[],DropProjectionVersion:2);
    journal.Write(phase);
    var second=phase with {RunId=Guid.NewGuid()};
    journal.Write(second);
    Assert(journal.Read().Single().RunId==second.RunId,"discard only complete old phase");
    Reject(()=>journal.Write(phase with {RunId=Guid.Empty}));
    Reject(()=>journal.Write(phase with {Reason=new string('超',3000000)}));
    Assert(journal.Read().Single().RunId==second.RunId && Directory.GetFiles(directory,"*.tmp").Length==0,"old file preserved");
    var batches=new DungeonExecutionJournal(directory);
    var drops=Enumerable.Range(1,513).Select(i=>new MaterialDrop((uint)i,"测试",1)).ToArray();
    var run=new DungeonExecutionRecord(Guid.NewGuid(),"批次",now,now,"completed","ended",0,5,
        [new(Guid.NewGuid(),"测试",5,5,5,"completed")],drops,0,ExecutionFlowVersion:3);
    batches.Write(run);
    Reject(()=>batches.Write(run with {UnknownDropRounds=1,UnknownDropPhases=0}));
    Reject(()=>batches.Write(run with {Tasks=[]}));
    Assert(batches.Read().Single().Drops.Count==513,"aggregate can exceed 512 without poisoning history");
});
Check("journal_oversized_batch_preserves_aggregate_and_newest_step_details",()=>{
    var directory=Path.Combine(root,"large-history");
    var journal=new DungeonExecutionJournal(directory);
    var now=DateTimeOffset.UtcNow;
    var drop=Enumerable.Range(1,128).Select(i=>new MaterialDrop((uint)i,new string('测',96),1)).ToArray();
    var steps=Enumerable.Range(1,900).Select(i=>new DailyStepRecord(Guid.NewGuid(),"步骤"+i,"confirmed",200,drop)).ToArray();
    var row=new DungeonExecutionRecord(Guid.NewGuid(),"批次",now,now,"completed","ended",0,900,
        [new(Guid.NewGuid(),"试验",900,900,900,"completed",Kind:"daily",DailySteps:steps)],
        drop.Select(d=>d with {Quantity=900}).ToArray(),0,ExecutionFlowVersion:3);
    journal.Write(row);
    var retained=journal.Read().Single();
    var detail=retained.Tasks[0].DailySteps!;
    Assert(retained.Confirmed==900 && retained.Drops.Count==128 && retained.Drops.All(d=>d.Quantity==900) &&
        detail[0].HistorySummarized && detail[^1].Rewards?.Count==128 && detail[0].RunId==steps[0].RunId &&
        ExecutionPresentation.StepLine(detail[0]).Contains("精简") && DropHistory.Warning(retained,[])!.Contains("精简") &&
        !steps[0].HistorySummarized && new FileInfo(Path.Combine(directory,"execution-runs.json")).Length<=32*1024*1024,
        "whole batch not misleading or partially cut");
});
DungeonPlanRunnerChecks.Run(catalog, Check);
ActivityExecutionChecks.Run(catalog,Check);
var rotationDate = new DateTimeOffset(2026,12,26,12,0,0,TimeSpan.FromHours(8));
Check("visible_routines_preserve_historical_recipes_and_local_time_boundaries", () =>
{
    var full=QuickDailyPlan.Create(catalog);
    var visible=VisibleRoutineCatalog.VisibleTasks(full,rotationDate);
    var sailing=full.Tasks.Single(t=>t.DefinitionId=="RCP-010");
    sailing.Enabled=true;
    var run=QuickDailyPlan.ForExecution(full,rotationDate);
    Assert(sailing.Enabled && !run.Tasks.Single(t=>t.DefinitionId=="RCP-010").Enabled &&
        QuickDailyPlan.HasOriginalOrder(catalog,run),"hidden saved selection");
    Assert(full.Tasks.Count==35 && visible.Count==34 && visible.All(t=>t.DefinitionId!="RCP-010") &&
        visible.Any(t=>t.DefinitionId=="RCP-009") && QuickDailyPlan.HasOriginalOrder(catalog,full),"template");
    var ids=VisibleRoutineCatalog.VisibleButtons(catalog,rotationDate).Select(b=>b.Id).ToHashSet();
    Assert(new[]{"BTN-372052385","BTN-371303364","BTN-371240294","BTN-370062325","BTN-370062318","BTN-370062313"}.All(ids.Contains)
        && !ids.Contains("BTN-370062319") && !ids.Contains("BTN-369941439"),"routine actions");
    var last=new DateTimeOffset(2026,12,23,15,59,59,TimeSpan.Zero);
    Assert(CurrentEventsCatalog.ItemsAt(last).Any(x=>x.Id=="moyuan") &&
        !CurrentEventsCatalog.ItemsAt(last.AddSeconds(1)).Any(x=>x.Id=="moyuan"),"challenge cutoff");
    Assert(!VisibleRoutineCatalog.IsVisible("RCP-009",rotationDate.AddDays(12)) &&
        CurrentEventsCatalog.ItemsAt(rotationDate.AddMonths(1)).Select(x=>x.Id).SequenceEqual(["jile","theme","weekend"]),"expiry");
});
Check("plan_filters_seasonal_tasks_at_beijing_midnight_without_mutating_saved_tasks", () =>
{
    var draft=DailyExecutionCatalog.CreateCurrentTemplate(catalog);
    var sailing=draft.Tasks.Single(t=>t.DefinitionId=="RCP-010");
    sailing.Enabled=true;
    var view=VisibleRoutineCatalog.InSeason(draft,rotationDate);
    Assert(view.Tasks.Count==34 && !view.Tasks.Contains(sailing) && draft.Tasks.Count==35 && sailing.Enabled,"expired template item preserved only in saved draft");
    var available=CurrentEventsCatalog.ItemsAt(rotationDate);
    foreach(var spec in available) draft.Tasks.Add(CurrentEventsCatalog.CreateTask(catalog,spec));
    var regular=QuickStage.Mainline(catalog).Last().TaskFor(1,true);
    draft.Tasks.Add(regular);
    var giftEnd=new DateTimeOffset(2026,12,31,15,59,59,TimeSpan.Zero);
    var raceEnd=giftEnd.AddDays(1);
    var mazeEnd=giftEnd.AddDays(6);
    var signEnd=giftEnd.AddDays(20);
    foreach(var (id,end) in new[]{("EVENT-1468",giftEnd),("EVENT-1465",signEnd),("RCP-009",mazeEnd)})
    {
        var original=draft.Tasks.Single(t=>t.DefinitionId==id);
        Assert(VisibleRoutineCatalog.InSeason(draft,end).Tasks.Contains(original) &&
            !VisibleRoutineCatalog.InSeason(draft,end.AddSeconds(1)).Tasks.Contains(original),id);
    }
    var race=draft.Tasks.Single(t=>t.Dungeon?.StageId==371299709);
    Assert(VisibleRoutineCatalog.IsInSeason(race,raceEnd) && !VisibleRoutineCatalog.IsInSeason(race,raceEnd.AddSeconds(1)),"seasonal dungeon");
    Assert(VisibleRoutineCatalog.InSeason(draft,signEnd.AddSeconds(1)).Tasks.Last()==regular &&
        VisibleRoutineCatalog.InSeason(DailyExecutionCatalog.CreateNonCombatTemplate(catalog),mazeEnd.AddSeconds(1)).Tasks.Count==8,"ordinary map and small template");
    Assert(CurrentEventsCatalog.ItemsAt(giftEnd).Count==9 && CurrentEventsCatalog.ItemsAt(giftEnd.AddSeconds(1)).Count==8 &&
        CurrentEventsCatalog.ItemsAt(raceEnd.AddSeconds(1)).Count==6 && CurrentEventsCatalog.ItemsAt(signEnd.AddSeconds(1)).Count==3,"cross-year rotation");
});
Check("issue6_claim_order_is_stable_without_rewriting_user_plans",()=>
{
    var full=VisibleRoutineCatalog.Template(catalog,true,rotationDate);
    Assert(full.Tasks[^2].DefinitionId=="RCP-008" && full.Tasks[^1].DefinitionId=="RCP-006","all preset");
    var quick=QuickDailyPlan.Create(catalog);
    var sorted=DailyExecutionCatalog.ClaimsLast(quick);
    Assert(QuickDailyPlan.HasOriginalOrder(catalog,quick) && sorted.Tasks[^2].DefinitionId=="RCP-008" &&
        sorted.Tasks[^1].DefinitionId=="RCP-006" && sorted.Tasks.SkipLast(2).SequenceEqual(quick.Tasks.Except(sorted.Tasks.TakeLast(2))),"quick fixed order");
    var custom=new[]{FeatureOrganization.CreateAction(catalog.Button("BTN-370062326")),
        FeatureOrganization.CreateAction(catalog.Button("BTN-370062314")), catalog.Task("RCP-001").Create()};
    foreach(var row in custom)row.Enabled=true;
    Assert(DailyExecutionCatalog.OrderSuggestion(custom,custom[0])!=null && DailyExecutionCatalog.OrderSuggestion(custom,custom[1])!=null,"custom hints");
    custom[2].Enabled=false;
    Assert(DailyExecutionCatalog.OrderSuggestion(custom,custom[1])==null,"ignore inactive");
    Assert(DailyExecutionCatalog.Find(custom[1])?.Key=="grid-dice" && !DailyExecutionCatalog.IsPrepared(custom[1]),"legacy claim");
    custom[1].Daily.AdventureMode="roll";
    Assert(DailyExecutionCatalog.Blocker(custom[1])!=null,"no authorization");
    custom[1].Daily.AllowItems=true;custom[1].Daily.ItemLimit=1;
    Assert(DailyExecutionCatalog.IsPrepared(custom[1]) && DailyExecutionCatalog.Blocker(custom[1])==null,"authorized");
    custom[1].Settings.AllowPointCurrency=true;custom[1].Settings.PointBudget=1;
    Assert(DailyExecutionCatalog.Blocker(custom[1])!=null,"no paid dice");
});
Check("new_daily_claims_then_rolls_stock_after_guardian_before_liveness",()=>
{
    var daily=VisibleRoutineCatalog.Template(catalog,false,rotationDate);
    Assert(daily.Tasks.Select(t=>t.DefinitionId).SequenceEqual(new[]{"RCP-011","RCP-013","BTN-370062323","RCP-004","RCP-005","RCP-009","RCP-012","RCP-019","RCP-008","RCP-006"}),"import order");
    Assert(daily.Tasks.All(t=>!t.Enabled && !t.Settings.AllowPointCurrency && !t.Daily.DisassembleFeathers),"dormant");
    var guard=daily.Tasks.Single(DailyExecutionCatalog.IsAllGuardian);
    var roll=daily.Tasks.Single(t=>t.DefinitionId=="RCP-008");
    Assert(!guard.Settings.DoNotClear && guard.Values["count"]==1 && roll.DefinitionId=="RCP-008" && roll.Daily.AdventureMode=="claim-stock" && roll.Daily.AdventureBoard==4399 &&
        !roll.Daily.AllowItems && roll.Daily.ItemLimit==0 && roll.Daily.Count==1 && roll.Daily.ReceiveAlchemyMaterials==null,"explicit permission");
    foreach(var source in new[]{daily,QuickDailyPlan.Create(catalog),VisibleRoutineCatalog.Template(catalog,true,rotationDate)})
    {
        var draft=source.Tasks.Single(t=>t.DefinitionId=="RCP-008");
        Assert(!draft.Enabled && draft.Daily.AdventureMode=="claim-stock" && !draft.Daily.AllowItems &&
            draft.Daily.ItemLimit==0 && DailyExecutionCatalog.AdventureBlocker(draft)!=null,"unapproved by default");
    }
    roll.Daily.AllowItems=true;roll.Daily.ItemLimit=9999;
    foreach(var task in daily.Tasks)task.Enabled=true;
    validator.RequireValid(daily);
    Assert(PlanSafety.Preview(daily,t=>t.DefinitionId)!.Contains("投掷消耗 1 枚骰子"),"confirmation");
    var rolls=new RoutinePlan { Tasks=[roll,roll.Copy()] };
    var preview=PlanSafety.Preview(rolls,t=>t.DefinitionId,5)!;
    Assert(preview.Contains("库存 5 枚") && preview.Contains("其中 5 枚") && !preview.Contains("9,999") &&
        !preview.Contains("道具上限") && preview.Contains("新领"),"shared stock is counted once");
    Assert(PlanSafety.Preview(rolls,t=>t.DefinitionId)!.Contains("无法估算") &&
        PlanSafety.Preview(rolls,t=>t.DefinitionId,0)!.Contains("库存 0 枚"),"unknown is not zero");
    var capped=roll.Copy();capped.Daily.AdventureMode="roll";capped.Daily.Count=3;capped.Daily.ItemLimit=2;
    Assert(PlanSafety.Preview(new(){Tasks=[capped]},_=>"骰子",6)!.Contains("其中 2 枚"),"bounded by consent");
    var store=Store("dailyTemplateExport");
    var path=Path.Combine(root,"exportedDaily.json");
    store.ExportPlan(daily,path);
    var imported=store.ImportPlan(path,out _);
    var external=imported.Tasks.Single(t=>t.DefinitionId==roll.DefinitionId);
    Assert(!external.Enabled && !external.Daily.AllowItems && external.Daily.ItemLimit==0,"external import resets");
});
Check("adventure_old_entries_are_never_upgraded_to_all_stock_without_consent",()=>
{
    foreach(var (id,board) in new[]{("BTN-371303363",4399),("BTN-371303364",9981),("BTN-372052385",2026)})
    {
        var old=FeatureOrganization.CreateAction(catalog.Button(id));
        old.Daily.AllowItems=true;old.Daily.Count=3;old.Daily.ItemLimit=2;old.Daily.ReceiveAlchemyMaterials=false;
        var copy=JsonSerializer.Deserialize<TaskInstance>(JsonSerializer.Serialize(old,JsonFormat.Options),JsonFormat.Options)!;
        Assert(copy.Daily.AdventureMode==null && DailyExecutionCatalog.Board(copy)==board &&
            DailyExecutionCatalog.Definition(copy)?.Operation==$"dice-{board}" && copy.Daily.ItemLimit==2 &&
            copy.Daily.ReceiveAlchemyMaterials==false && DailyExecutionCatalog.Blocker(copy)==null,"legacy dice");
    }
    var oldClaim=catalog.Task("RCP-008").Create();
    Assert(DailyExecutionCatalog.Find(oldClaim)?.Key=="grid-dice" && !oldClaim.Daily.AllowItems,"legacy claim");
    var oldCombined=oldClaim.Copy();
    oldCombined.Daily.AdventureMode="claim-roll";oldCombined.Daily.Count=oldCombined.Daily.ItemLimit=1;oldCombined.Daily.AllowItems=true;
    Assert(oldCombined.Copy().Daily.AdventureMode=="claim-roll" && DailyExecutionCatalog.Board(oldCombined)==4399 &&
        DailyExecutionCatalog.Blocker(oldCombined)==null,"legacy limited mode");
    foreach(int board in new[]{4399,9981,2026})
    {
        var fresh=oldClaim.Copy();
        DailyExecutionCatalog.NewAdventure(fresh);
        fresh.Daily.AdventureBoard=board;
        Assert(DailyExecutionCatalog.Blocker(fresh)!=null,"explicit consent");
        fresh.Daily.AllowItems=true;fresh.Daily.ItemLimit=9999;
        Assert(fresh.Copy().Daily.AdventureBoard==board && DailyExecutionCatalog.Definition(fresh)?.Name==$"{board} 冒险" &&
            DailyExecutionCatalog.Blocker(fresh)==null,"board routing");
        fresh.Daily.AdventureBoard=999;
        Assert(DailyExecutionCatalog.Blocker(fresh)!=null,"unsupported board");
    }
});
Check("survival_equal_scores_prefer_health_with_unchanged_primary_score",()=>
{
    int[] questions=[3013,3007,3008,4006,2006,1002,2010,3002,2008,3010];
    var starter=new SurvivalAttributes(4,5,4,3,4,4);
    var old=SurvivalPreview.Solve(questions,starter,[1,1,1,1,1,1,1,2,1,2])!;
    var best=SurvivalPreview.Solve(questions,starter)!;
    Assert(old.Score==60 && best.Score==60 && old.FinalAttributes.Health==3 && best.FinalAttributes.Health==5 &&
        best.Steps.Select(x=>x.Answer).SequenceEqual(new[]{2,1,2,3,1,4,2,2,3,3}),"stable tie");
});
Check("shop_fixed_goal_and_cap_survive_copy_without_infecting_other_actions",()=>
{
    var shop=catalog.Task("RCP-005").Create();
    Assert(shop.Daily.FillShopActivity() && shop.Daily.ShopSummary().Contains("最省灵魂"),"default");
    shop.Daily.Count=2;
    Assert(!shop.Daily.FillShopActivity(),"legacy custom count");
    shop.Daily.Count=3;shop.Daily.SecretShopFixed=true;shop.Daily.SecretHighStall=true;shop.Daily.SecretPriceLimit=50000;
    var copy=JsonSerializer.Deserialize<TaskInstance>(JsonSerializer.Serialize(shop.Copy(),JsonFormat.Options),JsonFormat.Options)!;
    Assert(!copy.Daily.FillShopActivity() && copy.Daily.SecretPriceLimit==50000 && copy.Daily.SecretHighStall==true &&
        copy.Daily.ShopSummary().Contains("高摊") && DailyExecutionCatalog.Blocker(copy)==null,"roundtrip");
    var other=catalog.Task("RCP-004").Create();
    other.Daily.SecretPriceLimit=20;
    Assert(DailyExecutionCatalog.Blocker(other)!=null,"out of scope");
});
Check("guardian_capacity_optional_details_are_scoped_and_bounded",()=>
{
    GuardianBagSpace? Read(int id,object data)=>GuardianBagSpace.Read(JsonSerializer.SerializeToElement(new {guardianCapacity=data}),id);
    var east=new {featherRequired=10,featherFree=2,itemRequired=1,itemFree=12};
    Assert(Read(2054,east)?.Describe().Contains("羽毛预留 10 格，剩余 2 格")==true &&
        Read(2034,east)==null && Read(60,east)==null,"east only");
    Assert(Read(2054,east with {featherFree=-1})==null && Read(2054,east with {itemRequired=3})==null &&
        Read(2080,new{featherRequired=5,featherFree=8,itemRequired=2,itemFree=(int?)null})!.Describe().Contains("空位待核实"),"north continues");
});
Check("external_plan_resets_sensitive_rows_only_and_local_copy_keeps_permissions", () =>
{
    var store = Store("external");
    var guard = DailyExecutionCatalog.CreateFreeGuardian(catalog);
    guard.Daily.DisassembleFeathers = true;
    var shop = catalog.Task("RCP-005").Create();
    shop.Enabled = true; shop.Settings.AllowPointCurrency = true; shop.Settings.PointBudget = 123;
    shop.Daily.AllowSouls = shop.Daily.AllowCooldownPurchase = shop.Daily.AllowContribution = true;
    shop.Daily.ContributionBudget = 2; shop.Daily.SoulBudget = 345;
    var dice = FeatureOrganization.CreateAction(catalog.Button("BTN-371303363"));
    dice.Daily.ReceiveAlchemyMaterials = false; dice.Daily.AllowItems = true; dice.Daily.ItemLimit = 1;
    dice.Daily.PetTeam = ["one","two","three"];
    var spend = FeatureOrganization.CreateAction(catalog.Button("BTN-371240294"));
    var map = QuickStage.Mainline(catalog).First().TaskFor(7, true);
    var plan = new RoutinePlan { Tasks = [guard, shop, dice, spend, map] };
    var path = Path.Combine(root, "external.json");
    store.ExportPlan(plan, path);
    var file = File.ReadAllText(path);
    var imported = store.ImportPlan(path, out var reset);
    Assert(reset.Count == 4 && imported.Tasks.Take(4).All(t => !t.Enabled) &&
        imported.Tasks[4].Enabled && imported.Tasks[4].Settings.RepeatCount == 7 &&
        imported.Tasks[4].Dungeon?.StageId == map.Dungeon?.StageId && imported.Tasks[3].Daily.Count == 200,"rows");
    Assert(imported.Tasks.All(t => !t.Settings.AllowPointCurrency && !t.Settings.AllowActivityItems &&
        t.Settings.PointBudget == 0 && !t.Daily.AllowItems && t.Daily.ItemLimit == 0 &&
        !t.Daily.AllowSouls && t.Daily.SoulBudget == 0 && !t.Daily.AllowContribution &&
        t.Daily.ContributionBudget == 0 && !t.Daily.AllowCooldownPurchase && !t.Daily.DisassembleFeathers &&
        !t.Daily.UpgradeDifficulty && t.Daily.ReceiveAlchemyMaterials == null &&
        t.Daily.PetTeam.All(string.IsNullOrEmpty)), "permissions");
    Assert(plan.Copy("local").Tasks[0].Daily.DisassembleFeathers && shop.Settings.PointBudget == 123 &&
        File.ReadAllText(path) == file && store.Load().ActivePlan.PlanId != imported.PlanId, "original or profile modified");
    var state = store.Load();
    imported.Tasks[1].Enabled = imported.Tasks[1].Settings.AllowPointCurrency = true;
    imported.Tasks[1].Settings.PointBudget = 23;
    state.ActiveProfile.Plans.Add(imported); store.Save(state);
    Assert(store.Load().ActiveProfile.Plans.Last().Tasks[1].Settings.PointBudget == 23, "local consent lost");
});
Check("all_activity_controls_and_variants_obey_rotation_on_import_and_execution", () =>
{
    var maps = QuickStage.Options(catalog).Where(s => s.Map.ExecutionCategory == "activity").ToList();
    var draft = new RoutinePlan { Tasks = maps.Select(s => s.TaskFor(1,true)).ToList() };
    var path = Path.Combine(root, "activities.json");
    var store = Store("activities");
    store.ExportPlan(draft, path);
    var historical = store.ImportPlan(path);
    var current = VisibleRoutineCatalog.InSeason(historical, rotationDate);
    Assert(historical.Tasks.Count == 25 && current.Tasks.Count == 2 &&
        current.Tasks.All(t => t.Dungeon!.StageId is 371299709 or 372263364), "current");
    Assert(historical.Tasks.Count(t => VisibleRoutineCatalog.InactiveReason(t,rotationDate)?.Contains("待核") == true) == 21 &&
        historical.Tasks.Count(t => VisibleRoutineCatalog.InactiveReason(t,rotationDate)?.Contains("已关闭") == true) == 2, "reasons");
    foreach (var v in ActivityExecutionCatalog.Variants)
    {
        var t = historical.Tasks.Single(t => t.Dungeon!.StageId == v.ControlId).Copy();
        t.Dungeon!.VariantId = v.Id;
        if (v.ControlId is 371299709 or 372263364) continue;
        Assert(!VisibleRoutineCatalog.IsInSeason(t,rotationDate) &&
            DailyExecutionCatalog.PlanBlocker(new() { Tasks = [t] }, rotationDate) != null &&
            DungeonExecutionCatalog.PlanBlocker(new() { Tasks = [t] }, rotationDate) != null,"variant " + v.Id);
    }
    Assert(VisibleRoutineCatalog.InSeason(historical, rotationDate.AddDays(7)).Tasks.Select(t=>t.Dungeon!.StageId).Order().SequenceEqual(new uint[]{369575154,372263364}) &&
        historical.Tasks.All(t => t.Enabled), "midnight or mutation");
});
Check("cost_preview_matches_backend_configuration", () =>
{
    JsonNode Row(string name) => JsonNode.Parse(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, $"daily-config-{name}.json")))![0]!;
    var goods = Row("shop");
    Assert(goods["id"]!.ToString() == "45" && goods["consumeSpirit"]!.ToString() == PlanSafety.ShopPrice.ToString()
        && Row("common")["cancelMazeCD"]!.ToString() == PlanSafety.MazeCooldown.ToString(), "preview prices changed");
});
Check("progress_changes_require_review_even_without_paid_options", () =>
{
    var stage=QuickStage.Mainline(catalog).First();
    var normal=stage.TaskFor(2,false);
    var clear=stage.TaskFor(3,true);
    var spiral=QuickStage.Options(catalog).First(s=>DungeonExecutionCatalog.IsSpiral(s.Map)).TaskFor(1,false);
    string? Review(params TaskInstance[] items) => PlanSafety.Preview(new(){Tasks=items.ToList()},t=>DungeonExecutionCatalog.Find(t)?.Name??"?");
    Assert(Review(normal)==null && Review(clear)?.Contains("存档进度（计划 3 轮）")==true &&
        Review(spiral)?.Contains("通关模式")==true,"clear and forced clear");
    clear.Enabled=false;
    Assert(Review(normal,clear)==null,"disabled map excluded");
});
Check("cost_preview_counts_per_task_dynamic_unknown_and_inactive_exclusions", () =>
{
    var spend = FeatureOrganization.CreateAction(catalog.Button("BTN-371240294"));
    var gift = catalog.Task("RCP-009").Create();
    var donate = catalog.Task("RCP-004").Create();
    var shop = catalog.Task("RCP-005").Create();
    var learn = catalog.Task("RCP-011").Create();
    var plan = new RoutinePlan { Tasks = [spend,gift,donate,shop,learn] };
    foreach (var t in plan.Tasks) t.Enabled = true;
    donate.Daily.Count = 2;
    string? Preview(DateTimeOffset at) => PlanSafety.Preview(VisibleRoutineCatalog.InSeason(plan, at), t => t.DefinitionId);
    var text = Preview(rotationDate)!;
    Assert(text.Contains($"{1_000_022_000:N0}") && text.Contains("× 200") && text.Contains("待定") &&
        text.Contains("实时商品") && text.Contains("VIP"), "total or quote");
    spend.Enabled = donate.Enabled = false;
    text = Preview(rotationDate.AddDays(15))!;
    Assert(!text.Contains("已知灵魂") && text.Contains("待定") && !text.Contains("解除冷却"), "dynamic only");
    shop.Enabled = learn.Enabled = false;
    Assert(Preview(rotationDate.AddDays(15)) == null, "none");
    spend.Enabled = true; spend.Daily.Count = 10000;
    Assert(Preview(rotationDate)!.Contains($"{50_000_020_000L:N0}"), "64-bit");
});
Check("cost_preview_lists_caps_and_save_changes", () =>
{
    var t = FeatureOrganization.CreateAction(catalog.Button("BTN-371303363"));
    t.Daily.ReceiveAlchemyMaterials = false;
    t.Settings.AllowActivityItems = t.Settings.AllowPointCurrency = t.Daily.AllowItems = t.Daily.AllowContribution = true;
    t.Settings.PointBudget = 123; t.Daily.ItemLimit = 11; t.Daily.ContributionBudget = 42;
    var guard = DailyExecutionCatalog.CreateFreeGuardian(catalog);
    guard.Daily.DisassembleFeathers = true;
    var text = PlanSafety.Preview(new() { Tasks = [t, guard] }, x => x.DefinitionId)!;
    Assert(new[] {"关闭丹药", "分解", "活动道具", "点券上限合计 123", "贡献上限合计 42", "道具上限合计 11"}.All(text.Contains), "caps");
});
Check("hidden_task_capacity_undo_checks_identity_order_and_plan", () =>
{
    var plan=new RoutinePlan { Tasks=Enumerable.Range(0,500).Select(_=>catalog.Task("RCP-010").Create()).ToList() };
    validator.RequireValid(plan);
    var before=plan.Tasks.ToArray();
    var old=before[201]; old.Enabled=true;
    Assert(VisibleRoutineCatalog.InSeason(plan,rotationDate).Tasks.Count==0,"hidden");
    var deleted=PlanTaskEdits.Remove(plan,new HashSet<Guid>{old.InstanceId});
    Assert(plan.Tasks.Count==499 && !plan.Tasks.Contains(old),"release capacity");
    Reject(()=>PlanTaskEdits.Restore(plan.Copy("other"),deleted));
    plan.Tasks.Add(old.Copy());
    Reject(()=>PlanTaskEdits.Restore(plan,deleted));
    Assert(plan.Tasks.Count==500 && !plan.Tasks.Contains(old),"no partial restore");
    plan.Tasks.RemoveAt(499);
    PlanTaskEdits.Restore(plan,deleted);
    Assert(before.SequenceEqual(plan.Tasks) && plan.Tasks[201].Enabled,"undo");
});
Check("live_rotation_overrides_old_cutoffs_and_observes_beijing_weekends", () =>
{
    var begin = new DateTimeOffset(2027,1,9,0,0,0,TimeSpan.FromHours(8));
    var end = begin.AddDays(3).AddSeconds(-1);
    object Slot(string key,DateTimeOffset from,DateTimeOffset to,params int[] days) =>
        new { key, start=from, end=to, days };
    var calendar=RoutineCalendar.Parse(JsonSerializer.SerializeToElement(new [] {
        Slot("map:1014", begin.AddMonths(-1),begin.AddDays(-7),0,1,2,3,4,5,6),
        Slot("map:1014",begin,end,0,1,2,3,4,5,6),Slot("maze",begin,end,0,1,2,3,4,5,6),
        Slot("map:2083",begin,end,0,1,2,3,4,5,6),Slot("weekend-buff",begin,end,0,5,6),
        Slot("spring-ladder",begin,end,0,1,2,3,4,5,6), Slot("sailing",begin,end,0,6) }));
    RoutineMoment At(DateTimeOffset t)=>new(t.ToUniversalTime(),calendar);
    var now=At(begin);
    Assert(CurrentEventsCatalog.ItemsAt(now).Any(s=>s.Id=="christmas") &&
        !CurrentEventsCatalog.ItemsAt(At(begin.AddSeconds(-1))).Any(s=>s.Id=="christmas") &&
        !CurrentEventsCatalog.ItemsAt(At(end.AddSeconds(1))).Any(s=>s.Id=="christmas"),"return");
    Assert(VisibleRoutineCatalog.IsVisible("RCP-009",now) && VisibleRoutineCatalog.IsVisible("BTN-370062318",now) &&
        VisibleRoutineCatalog.IsVisible("RCP-010",now) && !VisibleRoutineCatalog.IsVisible("RCP-010",At(begin.AddDays(2))) &&
        !VisibleRoutineCatalog.WeekendAvailable(At(begin.AddDays(2))),"weekend");
    var t=QuickStage.SlotOptions(catalog).Single(x=>x.Map.MapId==2083).TaskFor(1,true);
    Assert(CurrentEventsCatalog.IsActiveDungeonAt(369540338,now) &&
        VisibleRoutineCatalog.IsInSeason(t,now) && DailyExecutionCatalog.PlanBlocker(new(){Tasks=[t]},now)==null,"return map");
    Assert(VisibleRoutineCatalog.IsVisible("BTN-369941437",now) &&
        !VisibleRoutineCatalog.IsVisible("BTN-371026622",now),"ladder alias");
    t.Dungeon!.VariantId="default";
    Assert(!VisibleRoutineCatalog.IsInSeason(t,now),"variant isolation");
    Assert(!VisibleRoutineCatalog.IsVisible("RCP-009",begin),"offline fallback");
});
Check("missing_live_calendar_does_not_open_unverified_events", () =>
{
    foreach(var raw in new[]{"[]","null","[{}]","[null]","[{\"key\":\"maze\",\"days\":[8]}]"})
    {
        var at=new RoutineMoment(rotationDate,RoutineCalendar.Parse(JsonSerializer.Deserialize<JsonElement>(raw)));
        var maze=catalog.Task("RCP-009").Create();maze.Enabled=true;
        Assert(DailyExecutionCatalog.PlanBlocker(new(){Tasks=[maze]},at)?.Contains("待核")==true &&
            !VisibleRoutineCatalog.IsVisible("RCP-009",at) && !VisibleRoutineCatalog.IsVisible("EVENT-1465",at) &&
            VisibleRoutineCatalog.ActivityBlocker(371299709,at)?.Contains("待核")==true &&
            VisibleRoutineCatalog.IsVisible("RCP-004",at),"unknown");
    }
    Assert(VisibleRoutineCatalog.Template(catalog,false,rotationDate).Tasks.Count==10 &&
        VisibleRoutineCatalog.Template(catalog,false,rotationDate.AddDays(12)).Tasks.Count==9 &&
        VisibleRoutineCatalog.Template(catalog,true,rotationDate.AddDays(12)).Tasks.Count==33,"template counts");
});
Check("survival_local_answers_never_become_online_authorization", () =>
{
    var start=SurvivalAttributes.From(SurvivalPreview.Starters[0].Values);
    var questions=new[]{1001,2005,2008,3003,3004,3009,4001,4002,4006,5004};
    var manual=SurvivalPreview.Solve(questions,start,[1,1,2,1,1,2,1,1,2,2]);
    Assert(manual is { Score:94 } && manual.Steps.Count==10,"replay");
    var alt=SurvivalPreview.Solve(questions,start,Enumerable.Repeat(4,10).ToArray());
    Assert(alt!.Steps.All(s=>s.Answer==4) && alt.Score<=manual!.Score,"chosen path");
    foreach(var values in new[] {new[]{0},new[]{1,2},new[]{5}})
    {
        try { SurvivalPreview.Solve([1001],start,values); throw new Exception("invalid answers"); }
        catch(ArgumentException) { }
    }
    var task=catalog.Task("RCP-007").Create();
    task.Daily.Answers[0]=2;
    Assert(DailyExecutionCatalog.Blocker(task)!=null,"custom answers");
    task.Daily=DailyExecutionCatalog.Defaults(task.Kind,task.DefinitionId);
    Assert(DailyExecutionCatalog.Blocker(task)==null,"today free");
});
Check("alchemy_historical_entry_not_permanent_and_known_return_is_time_bounded", () =>
{
    const string id="BTN-372553779";
    Assert(!VisibleRoutineCatalog.IsVisible(id,rotationDate.AddMonths(-2)) &&
        !VisibleRoutineCatalog.IsVisible(id,rotationDate) &&
        !VisibleRoutineCatalog.VisibleButtons(catalog,rotationDate).Any(b=>b.Id==id),
        "old bundled dates cannot restore the alchemy tab without a verified window");
    var data=JsonSerializer.SerializeToElement(new[]{new { key="alchemy",start=rotationDate,end=rotationDate.AddDays(1),days=new[]{0,6} }});
    var calendar=RoutineCalendar.Parse(data);
    Assert(!VisibleRoutineCatalog.IsVisible(id,rotationDate) &&
        VisibleRoutineCatalog.IsVisible(id,new RoutineMoment(rotationDate,calendar)) &&
        !VisibleRoutineCatalog.IsVisible(id,new RoutineMoment(rotationDate.AddDays(1).AddSeconds(1),calendar)),"alchemy gate");
});
Check("shop_active_windows_preserve_raw_catalog", () =>
{
    Assert(ShopPreviewCatalog.ActiveOffers(rotationDate).Count==46 &&
        ShopPreviewCatalog.ActiveOffers("souls",rotationDate).Count==31 &&
        ShopPreviewCatalog.ActiveOffers("theme",rotationDate).Count==14 &&
        ShopPreviewCatalog.ActiveOffers("mid-autumn",rotationDate).Count==0 &&
        ShopPreviewCatalog.ActiveCategories(rotationDate).Select(x=>x.Id).SequenceEqual(["souls","arena","theme"]) &&
        ShopPreviewCatalog.Categories.Count==4 && ShopPreviewCatalog.Offers.Count==97,"active");
});
Check("mainline_range_respects_reference_and_longer_manual_delays", () =>
{
    Assert(QuickStage.RecommendedClearRangeDelayMs(catalog,1,39)==3000 &&
        QuickStage.RecommendedClearRangeDelayMs(catalog,39,45)==20000,"range defaults");
    var tasks=QuickStage.ClearRange(catalog,1,66,1610).Tasks;
    Assert(QuickStage.Mainline(catalog).All(s=>tasks[s.Map.MapId-1].Settings.SettlementDelayMs ==
        Math.Max(1610,MapEligibilityCatalog.RecommendedSettlementMs(s.Map))),"per map");
    Assert(tasks[39].Settings.SettlementDelayMs==20000 && tasks[43].Settings.SettlementDelayMs==20000 &&
        QuickStage.ClearRange(catalog,40,45,25000).Tasks.All(t=>t.Settings.SettlementDelayMs==25000),"floor");
});
Check("dice_setting_copy_and_binding", () =>
{
    var dice=FeatureOrganization.CreateAction(catalog.Button("BTN-371303364"));
    Assert(dice.Daily.ReceiveAlchemyMaterials==null,"default");
    dice.Daily.ReceiveAlchemyMaterials=false;
    var copy=JsonSerializer.Deserialize<TaskInstance>(JsonSerializer.Serialize(dice.Copy(),JsonFormat.Options),JsonFormat.Options)!;
    Assert(copy.Daily.ReceiveAlchemyMaterials==false && DailyExecutionCatalog.Blocker(copy)==null,"copy");
    copy.DefinitionId="BTN-370062325";
    Assert(DailyExecutionCatalog.Blocker(copy)!=null,"dice only");
});
Check("feather_preview_selects_complete_authorized_quality_sets", () =>
{
    uint[] codes=[1,2,3,4,6,7];
    var rows=codes.Select(q=>new GameInventoryItem(690000001+1000000*q,"羽毛","羽毛",1,"",null,
        new Dictionary<string,double>(),QualityCode:q,Locked:false)).ToArray();
    var keys=new Dictionary<string,string>{{"1,2,3",Guid.NewGuid().ToString("N")},{"2,4",Guid.NewGuid().ToString("N")}};
    var view=new GameInventoryReadback(new("p","a","s","1"),rotationDate,null,null,Feathers:new(60,6,rows),FeatherKeys:keys);
    var plan=EquipmentOrganization.PreviewFeatherDisassembly(view,[2,4])!;
    var keep=rows.Where(r=>r.QualityCode is not (2 or 4)).ToArray();
    var after=view with {ObservedAt=rotationDate.AddSeconds(1),Feathers=new(60,4,keep)};
    Assert(plan.Matches(view) && plan.Confirmed(view,new("completed",after)) &&
        !plan.Confirmed(view,new("accepted",after)) &&
        !plan.Confirmed(view,new("completed",after with {ObservedAt=rotationDate})) &&
        !plan.Confirmed(view,new("completed",after with {Save=view.Save with {SaveId="other"}})) &&
        !plan.Confirmed(view,new("completed",after with {Feathers=new(60,3,keep.Take(3).ToArray())})) &&
        !plan.Confirmed(view,new("completed",after with {Feathers=new(60,4,keep.Select(r=>r with {Locked=true}).ToArray())})) &&
        !plan.Confirmed(view,new("completed",after with {SaleProtected=true})) &&
        !plan.Matches(view with {Feathers=new(null,6,rows)}) &&
        !plan.Matches(view with {SaleProtected=true}) && !plan.Matches(view with {Feathers=new(60,5,rows)}),"reconcile whole tier");
    Assert(EquipmentOrganization.FeatherQualityCodes.SequenceEqual(codes) &&
        EquipmentOrganization.FeatherQualityName(1)=="雪鸟之羽（优秀·绿）" &&
        EquipmentOrganization.FeatherQualityName(7)=="赤乌之羽（上古·橙）" &&
        EquipmentOrganization.FeatherQualityName(5)==EquipmentOrganization.UnknownQuality &&
        EquipmentOrganization.FeatherQualityOrder.Take(6).Select(s=>s[..2]).SequenceEqual(["雪鸟","蓝凫","紫燕","金鹏","彤鹤","赤乌"]),"tiers");
    Assert(EquipmentOrganization.PreviewFeatherDisassembly(view)!.Rows.SequenceEqual(rows.Take(3)) &&
        EquipmentOrganization.PreviewFeatherDisassembly(view,[4,2])!.ActionKey==keys["2,4"],"subsets");
    foreach(uint[] selection in new uint[][]{[],[1,1],[6],[7],[2,3]})
        Assert(EquipmentOrganization.PreviewFeatherDisassembly(view,selection)==null,"unauthorized");
    rows[1]=rows[1] with {Locked=true};
    Assert(EquipmentOrganization.PreviewFeatherDisassembly(view)==null,"locked");
});
Check("guide_phase_boundaries_official_calendar_priority",()=>
{
    DateTimeOffset Time(int year,int month,int day,int hour=0)=>new(year,month,day,hour,0,0,TimeSpan.FromHours(8));
    var current=Time(2026,12,26,20);
    Assert(EventGuide.At(current).Count==7 && EventGuide.At(current).Count(x=>x.Paid)==2,"guide rotation");
    foreach(var (id,start,end) in new[]{
        ("triple-gift",Time(2026,12,25,11),Time(2027,1,11)),("recharge-return",Time(2026,12,17),Time(2027,1,7)),
        ("beast-invasion",Time(2026,12,24),Time(2027,1,21)),("zhuxie-replay",Time(2026,12,24),Time(2027,1,7)),
        ("horse-collect",Time(2026,12,24),Time(2027,1,4)),("box-sign",Time(2026,12,1),Time(2027,1,1)),
        ("christmas-giving",Time(2026,12,17),Time(2027,1,2))})
    {
        bool Has(DateTimeOffset date)=>EventGuide.At(date).Any(x=>x.Id==id);
        Assert(!Has(start.AddSeconds(-1)) && Has(start) && Has(end.AddMilliseconds(-1)) && !Has(end),id);
    }
    Assert(EventGuide.At(Time(2027,1,1)).Single(g=>g.Id=="triple-gift").Name.Contains("达标后") &&
        EventGuide.At(Time(2027,1,21)).Select(g=>g.Id).Order().SequenceEqual(new[]{"box-jan","glacier-boost"}),"registration versus collection");
    var empty=new RoutineMoment(current,RoutineCalendar.Parse(System.Text.Json.JsonSerializer.SerializeToElement(Array.Empty<int>())));
    Assert(EventGuide.At(empty).All(x=>x.Id=="triple-gift") && !EventGuide.WeatherKnown(empty) &&
        !EventGuide.ShowCalendar(empty) && BeastInvasion.Preview(66,empty)==null,"unverified state only permits published announcement");
    var begin=current.AddHours(-1);
    var endAt=current.AddHours(1);
    var cal=RoutineCalendar.Parse(System.Text.Json.JsonSerializer.SerializeToElement(
        new[]{"beast-invasion","yunxiao-sign","yunxiao-rewards","weather-v596"}.Select(key=>new {key,start=begin,end=endAt,days=new[]{6}})));
    var online=new RoutineMoment(current,cal);
    Assert(EventGuide.At(online).Any(x=>x.Id=="beast-invasion") && EventGuide.WeatherKnown(online) &&
        EventGuide.ShowCalendar(online) && BeastInvasion.Preview(66,online)!=null &&
        BeastInvasion.Preview(66,new(endAt.AddSeconds(1),cal))==null,"live dates");
});
Check("event_guide_daily_gifts_weather_and_sanitized_inventory",()=>
{
    var now=new DateTimeOffset(2026,12,26,12,15,0,TimeSpan.Zero);
    Assert(EventGuide.WeatherNow(now).Contains("可获宝石") &&
        EventGuide.WeatherNow(now.AddHours(-3)).Contains("可获强化石") &&
        EventGuide.WeatherNow(now.AddHours(1)).Contains("明天  10:00") &&
        EventGuide.WeatherNow(now.AddDays(1).AddHours(1)).Contains("明天  19:00"),"hour rollover");
    Assert(EventGuide.SignReward(new(2026,12,26))=="羽枝 ×10" &&
        EventGuide.SignReward(new(2027,1,20))=="还魂丹 ×1" &&
        EventGuide.SignReward(new(2027,1,21))==null && EventGuide.SignReward(new(2026,12,23))==null &&
        Enumerable.Range(0,28).All(i=>EventGuide.SignReward(EventGuide.SignStart.AddDays(i))!=null),"28 days");
    EventInventory? Read(object o)=>EventInventory.Read(System.Text.Json.JsonSerializer.SerializeToElement(o));
    var sample=Read(new{gifts=new[]{1,2,3,4,5,6},stars=new[]{5,4,3,2,1},beastBoxes=8,
        mountLevel=90,horseRemaining=0,mazeOpened=new[]{1,8},mazeCooldownUntil=now.AddMinutes(2).ToUnixTimeMilliseconds()});
    Assert(sample?.HorseRemaining==0 && EventGuide.At(now,sample).Single(x=>x.Id=="christmas-giving").Observation!.Contains("20 件") &&
        EventGuide.MazeHint(now,sample)!.Contains("20:17:00") && !EventGuide.MazeHint(now.AddMinutes(2),sample)!.Contains("冷却"),"stock and cooldown");
    Assert(Read(new{horseRemaining=4})==null && Read(new{mazeOpened=new[]{1,1}})==null &&
        Read(new{stars=new[]{1}})==null && Read(new{mountLevel=-1})==null &&
        Read(new{gifts="bad"})==null && Read(new{beastBoxes=-1})==null,"invalid optional data");
});
Check("event_mall_and_flower_preview_expire_and_stay_read_only",()=>
{
    DateTimeOffset At(int month,int day)=>new(month==12 ? 2026:2027,month,day,0,0,0,TimeSpan.FromHours(8));
    var offers=EventMall.At(At(12,26));
    Assert(offers.Count==38 && offers.Select(x=>x.Id).Distinct().Count()==38 &&
        offers.Count(x=>x.Note!=null)==6 && offers.Single(x=>x.Currency=="灵魂").Price==24000 &&
        offers.Single(x=>x.Id==30047).Price==3200,"inventory");
    foreach(var (day,expected) in new[]{(1,38),(2,23),(3,23),(4,15),(10,9),(11,8)})
        Assert(EventMall.At(At(1,day)).Count==expected,"closing dates");
    Assert(EventMall.At(At(12,23)).Count==0 && EventMall.At(At(1,1).AddMilliseconds(-1)).Count==45,"subsecond");
    Assert(EventMall.At(At(12,25).AddHours(11).AddSeconds(-1)).Count==37 &&
        EventMall.At(At(12,25).AddHours(11)).Single(x=>x.Id==30048).Price==1000,"announcement start time");
    var list=EventGuide.FlowerOffers;
    Assert(list[0].Estimate(39,0)==1 && list[1].Estimate(70,1)==0 && list[2].Estimate(71,30)==6 &&
        list[3].Estimate(9,1)==4 && list[3].Estimate(23,null)==null && list[3].Estimate(null,0)==null &&
        list[2].Estimate(99,37)==null,"only complete inputs admit estimates");
    Assert(EventInventory.Read(JsonSerializer.SerializeToElement(new {flowerWeekly=new[]{3,0,0,0}}))==null &&
        EventInventory.Read(JsonSerializer.SerializeToElement(new {flowerWeekly=new[]{1,0,0}}))==null &&
        EventInventory.Read(JsonSerializer.SerializeToElement(new {flowerSeals=-3}))==null,"bounds");
});
Check("beast_invasion_82_real_entrances_only",()=>
{
    var now=rotationDate;
    var found=QuickStage.SlotOptions(catalog).Where(s=>s.Matches("凶兽宝箱",now)).ToArray();
    Assert(BeastInvasion.Count==82 && found.Length==82 && found.Count(s=>s.IsMainline)==47 &&
        found.All(s=>s.Map.SpecialEntranceId==0 && s.Map.ControlId is not (372446793 or 372446803) &&
        s.DescriptionAt(now).Contains("凶兽入侵") && !s.Drops!.Items.Contains("凶兽宝箱")),"map labels");
    foreach(var (id,percent) in new[]{(17,4),(20,5),(23,6),(30,7),(300,8),(360,9),(66,10),(602,10),(603,10)})
        Assert(BeastInvasion.Preview(id,now)?.Contains($"{percent}%")==true,"map probability");
    Assert(new[]{29,39,46,460,1053,999}.All(id=>BeastInvasion.Preview(id,now)==null) &&
        BeastInvasion.Preview(66,now.AddMonths(1))==null && BeastInvasion.Preview(66,now.AddDays(-3))==null,"closed and unrelated");
    foreach(var map in found)validator.RequireValid(new RoutinePlan{Tasks=[map.TaskFor(1,true)]});
});
Check("maze_event_is_individual_only_and_previews_confirmed_cost",()=>
{
    var spec=CurrentEventsCatalog.ItemsAt(rotationDate).Single(x=>x.Id=="maze");
    var task=CurrentEventsCatalog.CreateTask(catalog,spec);
    var plan=new RoutinePlan{Tasks=[task]};
    Assert(!spec.IncludeInBatch && task.Enabled && !task.Settings.AllowPointCurrency &&
        DailyExecutionCatalog.Definition(task)?.Operation=="maze" &&
        PlanSafety.Preview(plan,_=>"迷宫")?.Contains("20,000")==true,"maze opt-in and existing cost gate");
    Assert(!CurrentEventsCatalog.ItemsAt(rotationDate.AddDays(12)).Any(s=>s.Id=="maze"),"maze closed");
});
Check("current_events_active_rotation_and_protocol_bindings", () =>
{
    Assert(CurrentEventsCatalog.ItemsAt(rotationDate).Select(s => s.Id).SequenceEqual(["christmas","jile","theme","weekend","yunxiao","christmas-gift","maze"]), "rotation");
    Assert(CurrentEventsCatalog.ActiveDungeonControlIds.SetEquals(CurrentEventsCatalog.Items.Where(s=>s.Kind=="dungeon").Select(s=>s.ControlId!.Value)) &&
        CurrentEventsCatalog.ActiveDungeonControlIds.All(id => ActivityExecutionCatalog.Choices(id).Any(v => v.Id == "default")) &&
        !CurrentEventsCatalog.IsActiveDungeon(369433449) && ActivityExecutionCatalog.Choices(372070188).Any(v => v.Map.ActivityOperation=="zhu-xie"), "active controls");
});
Check("v597_patch_windows_free_actions_and_paid_offer_separation", () =>
{
    DateTimeOffset At(int day,int hour)=>new(2027,1,day,hour,0,0,TimeSpan.FromHours(8));
    bool Has(string id,DateTimeOffset t)=>CurrentEventsCatalog.ItemsAt(t).Any(x=>x.Id==id);
    for(int i=1;i<=3;i++)
        Assert(!Has("newyear-double",At(i,13).AddMilliseconds(-1)) && Has("newyear-double",At(i,13)) &&
            Has("newyear-double",At(i,17).AddMilliseconds(-1)) && !Has("newyear-double",At(i,17)), "double "+i);
    Assert(!Has("newyear-gift",VisibleRoutineCatalog.NewYearPatch.AddSeconds(-1)) &&
        Has("newyear-gift",At(2,0).AddMilliseconds(-1)) && !Has("newyear-gift",At(2,0)) &&
        Has("xingtian",At(11,0).AddMilliseconds(-1)) && !Has("xingtian",At(11,0)),"patch dates");
    var now=At(1,14);
    var tasks=CurrentEventsCatalog.ItemsAt(now).Where(s=>s.Id is "newyear-gift" or "newyear-double" or "xingtian")
        .Select(s=>CurrentEventsCatalog.CreateTask(catalog,s)).ToList();
    var plan=new RoutinePlan { Tasks=tasks };
    validator.RequireValid(plan);
    Assert(tasks.Count==3 && tasks.All(t=>t.Enabled && !t.Settings.AllowPointCurrency && DailyExecutionCatalog.Blocker(t)==null)
        && DailyExecutionCatalog.PlanBlocker(plan,now)==null && DungeonExecutionCatalog.Find(tasks.Single(t=>t.Dungeon!=null))?.MapId==2081,
        "v597 manual plan");
    Assert(EventMall.At(now).Single(o=>o.Id==13506).Price==2027 && !ShopPreviewCatalog.Offers.Any(o=>o.Id==13506),"paid gift");
});
Check("v597_routes_drops_and_glacier_expiration", () =>
{
    var all=QuickStage.Options(catalog);
    var nightmare=all.Single(s=>s.Map.ControlId==597000603);
    var glacier=all.Single(s=>s.Map.MapId==2044);
    var single=nightmare.TaskFor(1,true);
    validator.RequireValid(new RoutinePlan { Tasks=[single] });
    Assert(DungeonExecutionCatalog.Blocker(single)==null && DungeonExecutionCatalog.Find(single)?.MapId==603 &&
        !single.Settings.AllowPointCurrency,"nightmare stage plan");
    var moment=new DateTimeOffset(2027,2,18,0,0,0,TimeSpan.FromHours(8));
    Assert(nightmare.Map.MapId==603 && nightmare.Matches("幻响魔晶") && nightmare.Matches("香音神") &&
        nightmare.Matches("凶兽入侵",VisibleRoutineCatalog.NewYearPatch),"new map");
    Assert(glacier.Matches("炎晶",moment.AddSeconds(-1)) && !glacier.Matches("炎晶",moment) &&
        !glacier.Matches("凶兽入侵",VisibleRoutineCatalog.NewYearPatch) &&
        all.Count(x=>x.Matches("扫荡",VisibleRoutineCatalog.NewYearPatch) && x.Map.ExecutionCategory=="mount")==9,
        "stage and sweep");
});
Check("current_events_default_plan_valid_and_executable", () =>
{
    var plan = new RoutinePlan { Tasks = CurrentEventsCatalog.ItemsAt(rotationDate).Select(s => CurrentEventsCatalog.CreateTask(catalog,s)).ToList() };
    validator.RequireValid(plan);
    Assert(plan.Tasks.All(t => t.Enabled && !t.Settings.DoNotClear && !t.Settings.AllowPointCurrency && DailyExecutionCatalog.Blocker(t) == null) &&
        DailyExecutionCatalog.PlanBlocker(plan, rotationDate) == null && plan.Tasks.Take(2).All(t => DungeonExecutionCatalog.Blocker(t) == null), "execution");
    Assert(plan.Tasks[0].Settings is { RepeatMode:"available", DoNotClear:false, OnInsufficient:"skip" } &&
        DungeonExecutionCatalog.Find(plan.Tasks[0])?.MapId == 1014 &&
        plan.Tasks[1].Settings is { RepeatMode:"fixed", RepeatCount:1, DoNotClear:false } &&
        DungeonExecutionCatalog.Find(plan.Tasks[1])?.MapId == 2173 &&
        plan.Tasks[2].DefinitionId == "RCP-014" && plan.Tasks[2].Values["count"] == 3 && plan.Tasks[2].Values["target"] == 3 &&
        plan.Tasks[3].DefinitionId == "BTN-370062323", "event defaults");
});
Check("current_events_custom_card_settings_valid_and_independent", () =>
{
    var specs = CurrentEventsCatalog.ItemsAt(rotationDate);
    Assert(specs[1].MaxCount == 5 && specs[1].Badge == "当期试炼 · 每周 5 次奖励", "weekly cap");
    try { CurrentEventsCatalog.CreateTask(catalog,specs[1],6); throw new Exception("sixth reward"); }
    catch (ArgumentOutOfRangeException) { }
    var custom = new RoutinePlan { Tasks = [
        CurrentEventsCatalog.CreateTask(catalog,specs[0],2,"fixed"),
        CurrentEventsCatalog.CreateTask(catalog,specs[1],5),
        CurrentEventsCatalog.CreateTask(catalog,specs[2],1,targetIndex:0)] };
    validator.RequireValid(custom);
    Assert(custom.Tasks.All(t => DailyExecutionCatalog.Blocker(t) == null) &&
        custom.Tasks[0].Settings is { RepeatMode:"fixed", RepeatCount:2, DoNotClear:false } &&
        custom.Tasks[1].Settings is { RepeatCount:5, DoNotClear:false } &&
        custom.Tasks[2].Values["count"] == 1 && custom.Tasks[2].Values["target"] == 0 &&
        CurrentEventsCatalog.CreateTask(catalog,specs[2]).Values["target"] == 3, "custom values");
});
Check("current_event_free_claims_roundtrip_and_reject_spend", () =>
{
    foreach (var id in new[] { "EVENT-1465", "EVENT-1468" })
    {
        var spec = CurrentEventsCatalog.ItemsAt(rotationDate).Single(s => s.DefinitionId == id);
        var task = CurrentEventsCatalog.CreateTask(catalog, spec);
        var copy = JsonSerializer.Deserialize<TaskInstance>(JsonSerializer.Serialize(task, JsonFormat.Options), JsonFormat.Options)!;
        validator.RequireValid(new RoutinePlan { Tasks = [copy] });
        Assert(catalog.Button(id).Name == spec.Name && DailyExecutionCatalog.IsPrepared(copy) &&
            DailyExecutionCatalog.Find(copy)?.Key == "prepare:" + id && DailyExecutionCatalog.Blocker(copy) == null, "free claim");
        copy.Daily.AllowItems = true;
        Assert(DailyExecutionCatalog.Blocker(copy) != null, "no makeup");
        copy.Daily.AllowItems = false;
        copy.Settings.AllowPointCurrency = true;
        copy.Settings.PointBudget = 100;
        Assert(DailyExecutionCatalog.Blocker(copy) != null, "no purchases");
    }
});
PointExecutionChecks.Run(catalog,Check);
DailyExecutionChecks.Run(catalog,Check,root);
PreparedDailyChecks.Run(catalog,Check,root);
ExecutionPresentationChecks.Run(catalog,Check,root);
DungeonCatalogCompatibilityChecks.Run(catalog,Check,root);
Check("large_resource_balances_keep_budget_arithmetic_exact", () =>
{
    var now = DateTimeOffset.UtcNow;
    var observations = new Dictionary<string,ResourceObservation> { ["wallet"] = new(3200000000L,now) };
    var requests = new[] { new ResourceRequest(Guid.NewGuid(),2,[new("wallet",2000000000)]), new ResourceRequest(Guid.NewGuid(),1,[new("wallet",2000000000)]) };
    var result = SharedResourcePlanner.Allocate(requests,observations,new Dictionary<string,int>(),now);
    Assert(result[0].AllocatedRounds == 1 && result[1].AllocatedRounds == 0,"large wallet overflowed or spent twice");
});
LegacyUiProjectionChecks.Run(catalog, Check);
LegacyEntryConfirmationChecks.Run(Check);
OfficialWebLoginChecks.Run(catalog, Check);
CraftingRecipeChecks.Run(Check);
ShopPreviewChecks.Run(Check);
OfficialGameAdapterChecks.Run(catalog, Check, Environment.GetEnvironmentVariable("DREAM_ASSISTANT_TEST_PYTHON")
    ?? throw new InvalidOperationException("Set DREAM_ASSISTANT_TEST_PYTHON to an installed CPython executable for the offline subprocess checks."));

File.WriteAllText(Path.Combine(root, "feature-areas.json"), JsonSerializer.Serialize(catalog.Buttons.Select(b => new { b.Id, b.OriginalControlId, b.Name, b.OriginalPath, placement = FeatureOrganization.Locate(b), destination=FeatureRoutes.Resolve(b) }), JsonFormat.Options));
File.WriteAllText(Path.Combine(root, "checks-result.json"), JsonSerializer.Serialize(new { total = results.Count, passed = results.Count, results }, JsonFormat.Options));
Console.WriteLine($"All {results.Count} checks passed.");
