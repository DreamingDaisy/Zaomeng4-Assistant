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
Check("capture_release_filters_identity_and_rechecks_after_each",()=>
{
    var rule=new CompanionCaptureSettings(5,500,null,null,Target:"咕咕兔");
    var oldPet=new GameCompanion(2000300,"同名","兔仔",1,410,510,430,3,2,2,false,"old");
    var a=oldPet with {ComparisonTag="a"};
    var b=a with {ComparisonTag="b"};
    var good=a with {ComparisonTag="good",HealthAptitude=510};
    var origin=new GameInventoryReadback(new("test","user","s","1"),DateTimeOffset.UtcNow,null,null,
        Pets:new(12,1,[oldPet],"scope"));
    GameInventoryReadback Read(params GameCompanion[] rows)=>origin with {ObservedAt=origin.ObservedAt.AddSeconds(1),
        Pets=new(12,rows.Length,rows,"scope",rows.DistinctBy(x=>x.ComparisonTag).ToDictionary(x=>x.ComparisonTag!,
            x=>new CompanionActions(0,Release:Guid.NewGuid().ToString("N"))))};
    var current=Read(oldPet,a,b,good);
    var plan=CaptureRelease.Prepare(origin,current,rule,false,3)!;
    Assert(plan.Candidates.Select(c=>c.Slot).SequenceEqual([2,3]),"protect prior and matched");
    foreach(var bad in new[]{a with {IsBaby=null},a with {HealthAptitude=0},a with {Bone=null},
        a with {Level=2},a with {SpeciesName="鼠仔"},a with {ComparisonTag="old"},a with {Spirit=8}})
        Assert(CaptureRelease.Prepare(origin,Read(oldPet,bad),rule,false,1)==null,"incomplete or wrong target");
    foreach(var bad in new[]{current with {SaleProtected=true},current with {Save=origin.Save with {SaveId="2"}},
        Read(oldPet with {Level=3},a,b,good),Read(oldPet,a,a,good),Read(oldPet,a,b)})
        Assert(CaptureRelease.Prepare(origin,bad,rule,false,3)==null,"invalid baseline or count");
    var protectedView=Read(oldPet,a);
    Assert(CaptureRelease.Prepare(origin,protectedView with {Pets=protectedView.Pets! with {Actions=null}},rule,false,1)==null,"no release authorization");
    Assert(CaptureRelease.Prepare(origin with {SaleProtected=true},current,rule,false,3)==null &&
        CaptureRelease.Prepare(origin,current with {Pets=current.Pets! with {Capacity=14}},rule,false,3)==null &&
        CaptureRelease.Prepare(origin,current,rule with {Attempts=2},false,3)==null,"protection, capacity or budget changed");
    var next=Read(b,good,oldPet);
    foreach(string mode in new[]{"ok","stop","changed","uncertain","wrong","missing","stale","protected","other-save","reused-key"})
    {
        int calls=0,confirmed=0;
        var response=plan.ExecuteAsync(plan.Candidates,key=>{
            calls++;
            var expected=calls==1?current.Pets!.Actions!["a"]:next.Pets!.Actions!["b"];
            Assert(key==expected.Release,"stale or wrong release action");
            var after=calls==2?Read(good,oldPet):mode switch {
                "changed"=>Read(b with {Level=2},good,oldPet),"wrong"=>Read(a,good,oldPet),
                "missing"=>next with {Pets=next.Pets! with {Actions=null}},
                "protected"=>next with { SaleProtected=true },
                "other-save"=>next with { Save=next.Save with { SaveId="2" } },
                "reused-key"=>next with { Pets=next.Pets! with { Actions=new Dictionary<string,CompanionActions>{{"b",new(0,Release:key)}} } },
                _=>next};
            if(mode!="stale")after=after with {ObservedAt=current.ObservedAt.AddSeconds(calls)};
            return Task.FromResult(new GameInventoryActionResult(mode=="uncertain"?"accepted":"completed",after));
        },()=>mode=="stop" && confirmed==1,n=>confirmed=n).GetAwaiter().GetResult();
        Assert(calls==(mode=="ok"?2:1) && response.Count==confirmed &&
            confirmed==(mode=="ok"?2:mode is "stop" or "missing" or "reused-key"?1:0),mode);
    }
    var ride=new GameCompanion(1000400,"熊山君","熊山君",1,500,320,390,ComparisonTag:"m");
    var mountBefore=origin with {Pets=null,Mounts=new(8,0,[],"scope")};
    var mountAfter=mountBefore with {ObservedAt=current.ObservedAt,Mounts=new(8,1,[ride],"scope",
        new Dictionary<string,CompanionActions>{{"m",new(0,Release:Guid.NewGuid().ToString("N"))}})};
    Assert(CaptureRelease.Prepare(mountBefore,mountAfter,rule with {Target="熊山君",Health=601},true,1)?.Candidates.Count==1,"mount");
    Assert(CaptureRelease.Prepare(mountBefore,mountAfter with {
        Mounts=mountAfter.Mounts! with {Rows=[ride with {SpeciesId=1000500}]} },
        rule with {Target="熊山君",Health=601},true,1)==null,"wrong mount id");
    Assert(CaptureReport.Snapshot(origin with {SaleProtected=true},false).SaleProtected,"snapshot protection");
    foreach(bool mount in new[]{false,true})
    {
        var prior=CaptureReport.Snapshot((mount?mountBefore:origin) with
            {SaleProtected=true,DisposalProtection="default"},mount);
        var report=(mount?mountAfter:current) with {SaleProtected=true,DisposalProtection="default"};
        var condition=mount?rule with {Target="熊山君",Health=601}:rule;
        var total=mount?1:3;
        var scoped=CaptureRelease.Prepare(prior,report,condition,mount,total);
        Assert(prior.SaleProtected && !prior.DisposalBlocked && (prior.Mounts??prior.Pets)!.Actions==null &&
            scoped?.Candidates.Count==(mount?1:2),"snapshot retains scoped decision, never action keys");
        Assert(CaptureRelease.Prepare(prior with {PasswordRequired=true},report,condition,mount,total)==null &&
            CaptureRelease.Prepare(prior,report with {DisposalProtection="unknown"},condition,mount,total)==null,
            "each side of release must be verified");
        int sent=0;
        var stopped=scoped!.ExecuteAsync(scoped.Candidates,key=>{
            sent++;
            var after=(mount?mountBefore:next) with {ObservedAt=report.ObservedAt.AddSeconds(1),
                DisposalProtection="protected", SaleProtected=true};
            return Task.FromResult(new GameInventoryActionResult("completed",after));
        },()=>false,_=>{}).GetAwaiter().GetResult();
        Assert(sent==1 && stopped.Latest==null && stopped.Count==0,"new protection stops remaining releases");
    }
});
Check("capture_auto_release_requires_finite_capacity_and_explicit_filters",()=>
{
    foreach(var target in CaptureSpecies.All)
    {
        var rule=new CompanionCaptureSettings(2,1,null,null,Target:target.Name);
        foreach(var (filter,slots) in new (CompanionCaptureSettings,int?)[]{
            (rule,null),(rule,0),(rule with {Health=null},1),(rule with {Target="不匹配"},1)})
        {
            var watcher=new CaptureWatcher(target,filter,3){AutoRelease=true,AvailableSlots=slots};
            watcher.Begin(0);
            Assert(watcher.Ended && !watcher.Running && watcher.Sent==0 && watcher.Released==0,"must not start");
        }
    }
});
Check("capture_result_conflicts_and_paid_item_miss_stop",()=>
{
    var bear=CaptureSpecies.Find("熊山君",true)!;
    var rule=new CompanionCaptureSettings(3,400,null,null,Target:bear.Name);
    var run=new CaptureWatcher(bear,rule,3,true){UseItem=true};
    int presses=0;
    void Feed(long now,string text)=>run.Observe(CaptureFrame.Read(text,bear,rule,run.Inspecting),now,()=>{presses++;return true;});
    run.Begin(0);
    Feed(100,"熊山君 道具捕捉");Feed(350,"熊山君 道具捕捉");Feed(800,"坐骑捕捉失败");
    Feed(4000,"熊山君 道具捕捉");Feed(4300,"熊山君 道具捕捉");
    Assert(run.Ended && run.Failures==1 && presses==1 && run.Status.Contains("消耗待核"),"no repeated item key");
    run=new CaptureWatcher(bear,rule,3,true);
    run.Begin(0);
    Feed(100,"熊山君 普通捕捉");Feed(350,"熊山君 普通捕捉");Feed(800,"坐骑捕捉成功");
    Assert(run.Inspecting,"waiting stats");
    Feed(1000,"熊山君 捕捉失败 生命资质300");
    Assert(run.Ended && presses==2 && !run.Status.Contains("达标"),"contradiction");
    Assert(CaptureFrame.Read("金毛吼 坐骑捕捉成功",bear,rule).Cue==CaptureCue.Blocked,"different species");
});
Check("capture_route_archive_integrity_and_scope",()=>
{
    var folder=Store("routes").DirectoryPath;
    var mount=CaptureSpecies.Find("金毛吼",true)!;
    var other=CaptureSpecies.Find("熊山君",true)!;
    var archive=new CaptureRouteStore(folder,mount);
    var bear=new CaptureRouteStore(folder,other);
    RouteStep Step(RouteTask action,int seed)
    {
        var pixels=new byte[48*30*4];
        new Random(seed).NextBytes(pixels);
        for(int i=3;i<pixels.Length;i+=4)pixels[i]=255;
        return new(action,new RouteMark(pixels,48,30),"private-file-name");
    }
    var steps=new[]{Step(RouteTask.Waypoint,4),Step(RouteTask.Strike,1),Step(RouteTask.Door,2),Step(RouteTask.Interior,5),Step(RouteTask.Ice,3)};
    archive.Save(steps);
    Assert(bear.Load().Length==0,"cross mount");
    try{archive.Save([steps[0]]);throw new Exception("missing door accepted");}catch(ArgumentException){}
    var restored=new CaptureRouteStore(folder,mount).Load();
    Assert(restored.Length==5 && restored[3].Label=="门内路标" && restored[0].Label=="路标" && restored.Zip(steps).All(pair=>pair.First.Task==pair.Second.Task &&
        pair.First.Label!=pair.Second.Label && pair.First.Mark.Width==48 && pair.First.Mark.Height==30 &&
        pair.First.Mark.Find(pair.Second.Mark.CopyPixels(),48,30,out bool ambiguous)!=null && !ambiguous),"pattern roundtrip");
    var dir=Path.Combine(folder,"CaptureRoutes");
    var file=Directory.GetFiles(dir).Single();
    File.Copy(file,Path.Combine(dir,other.ToolId+".route"));
    Reject(()=>bear.Load());
    var bytes=File.ReadAllBytes(file);
    bytes[22]^=1;
    File.WriteAllBytes(file,bytes);
    Reject(()=>archive.Load());
    File.WriteAllBytes(file,[0]);
    Reject(()=>archive.Load());
    archive.Forget();
    Assert(archive.Load().Length==0,"forget");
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
Check("capture_quality_specific_initial_limits",()=>
{
    foreach(var target in CaptureSpecies.All)
    {
        var ranges=CaptureRanges.For(target);
        Assert(target.Maximum.Length==(target.Mount?3:6) && ranges.Normal.Maximum.Zip(target.Maximum).All(p=>p.First<=p.Second),"verified caps");
        if(target.Name=="咴咴马")
            Assert(target.Maximum[2]==760 && !target.ExceedsRange(new(1,null,null,760)) &&
                target.ExceedsRange(new(1,null,null,761)),"horse defense ceiling");
        if(target.Mount){Assert(ranges.Baby==null,"mount");continue;}
        var ordinary=ranges.Normal;
        var baby=ranges.Baby!;
        Assert(ordinary.Minimum.Skip(3).All(x=>x==1) && ordinary.Maximum.Skip(3).All(x=>x==4) &&
            baby.Minimum.Skip(3).All(x=>x==2) && baby.Maximum.Skip(3).All(x=>x==5),"training");
        var rule=new CompanionCaptureSettings(2,ordinary.Maximum[0],null,null,Target:target.Name);
        string label=$"宠物捕捉成功 {target.YoungName} 生命资质{ordinary.Maximum[0]+1}";
        Assert(CaptureFrame.Read(label+" 普通品质",target,rule).Assessment=="资质缺失" &&
            CaptureFrame.Read(label+" 宝宝",target,rule).Assessment=="达标","ordinary upper bound");
    }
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
Check("local_companion_capture_settings_roundtrip_independently", () =>
{
    var workspace = WorkspaceState.Create(catalog);
    var previous = JsonSerializer.Deserialize<WorkspaceState>(JsonSerializer.Serialize(workspace, JsonFormat.Options), JsonFormat.Options)!;
    Assert(previous.ActiveProfile.PetCapture is null && previous.ActiveProfile.MountCapture is null, "old profiles have no capture settings");
    workspace.ActiveProfile.PetCapture = new(4, 500, 400, null, 2, 3, 4, true, "咕咕兔");
    workspace.ActiveProfile.MountCapture = new(2, 300, null, 250, Target: "熊山君");
    workspace.ActiveProfile.QuickSlots[2] = new(369394274, 4, false);
    var restored = JsonSerializer.Deserialize<WorkspaceState>(JsonSerializer.Serialize(workspace, JsonFormat.Options), JsonFormat.Options)!;
    Assert(restored.ActiveProfile.QuickSlots[2] == workspace.ActiveProfile.QuickSlots[2], "quick slots roundtrip");
    Assert(restored.ActiveProfile.PetCapture == workspace.ActiveProfile.PetCapture &&
        restored.ActiveProfile.MountCapture == workspace.ActiveProfile.MountCapture, "pet and mount settings survive independently");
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
Check("capture_initial_species_baby_and_exact_target_rules", () =>
{
    foreach(var species in CaptureSpecies.All)
    {
        var rule = new CompanionCaptureSettings(2,1,2,3,BabyOnly:!species.Mount,Target:species.Name);
        var sample = new GameCompanion(1000400,"昵称",species.Name,1,1,2,3,IsBaby:true);
        Assert(rule.Evaluate(sample,species.Mount)=="达标","target match");
        Assert(rule.Evaluate(sample with {SpeciesName=species.Name+"跑酷"},species.Mount)==null,"no partial names");
        Assert(species.ExceedsRange(rule with { Health=species.Maximum[0]+1 }),"max health");
        if (species.Mount) continue;
        var baby = sample with { SpeciesId=species.YoungId+1,SpeciesName=species.YoungName };
        Assert(rule.Evaluate(baby,false)=="达标","pre-evolution baby");
        Assert(rule.Evaluate(baby with {IsBaby=false},false)==null,"wrong quality");
        Assert(rule.Evaluate(baby with {IsBaby=null},false)=="身份待核","unknown quality");
        Assert(rule.Evaluate(baby with {SpeciesId=42},false)==null,"name not sufficient");
    }
});
Check("capture_ocr_target_identity_aptitudes_and_prompts", () =>
{
    var pet=CaptureSpecies.Find("咕咕兔",false)!;
    var rule=new CompanionCaptureSettings(2,410,480,310,2,3,4,true,pet.Name);
    CaptureFrame Parse(string text)=>CaptureFrame.Read(text,pet,rule);
    Assert(Parse("兔 仔").Cue==CaptureCue.Target && Parse("兔仔  雪团").Cue==CaptureCue.None,"ambiguous creatures");
    Assert(Parse("聊天 兔仔").Cue==CaptureCue.None && Parse("宠物背包已满").Cue==CaptureCue.Blocked,"wrong area");
    Assert(Parse("你没有捕捉宠物的葫芦").Cue==CaptureCue.Blocked && Parse("没有捕捉到该宠物").Cue==CaptureCue.Miss,"messages");
    const string ok="恭喜你！宠物捕捉成功\n兔仔 宝宝\n生命资质：４１０ 攻击资质 500 防御资质 360\n潜力 2 根骨 3 灵力 4";
    Assert(Parse(ok).Assessment=="达标","normalized stats");
    Assert(Parse(ok.Replace("500","470")).Assessment=="未达标","low stat");
    Assert(Parse(ok.Replace("500","990")).Assessment=="资质缺失","impossible stat");
    Assert(Parse(ok.Replace("宝宝","")).Assessment=="身份待核","missing grade");
    Assert(Parse("宠物捕捉成功").Assessment=="身份待核","unknown subject");
    var mount=CaptureSpecies.Find("熊山君",true)!;
    Assert(CaptureFrame.Read("熊山君",mount,rule).Cue==CaptureCue.Encounter &&
        CaptureFrame.Read("熊山君 普通捕捉",mount,rule).Cue==CaptureCue.Target &&
        CaptureFrame.Read("熊山君跑酷 普通捕捉",mount,rule).Cue==CaptureCue.None,"mount prompt");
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
Check("mount_selected_prompt_requires_two_matching_frames",()=>
{
    foreach(var target in CaptureSpecies.All.Where(c=>c.Mount))
    foreach(bool item in new[]{false,true})
    foreach(bool approach in new[]{false,true})
    {
        var rule=new CompanionCaptureSettings(2,null,null,null,Target:target.Name);
        var run=new CaptureWatcher(target,rule,3,approach:approach){UseItem=item,AttackEnabled=true};
        run.Begin(0);
        if(item && target.ToolId==0){Assert(run.Ended,"unsupported item");continue;}
        int sent=0;
        string selected=item?"道具抓捕":"普通捕捉", wrong=item?"普通捕捉":"道具捕捉";
        void See(long t,string label)=>run.Observe(CaptureFrame.Read(target.Name+" "+label,target,rule) with {Distance=new(.01,0)},t,
            ()=>++sent==1,attack:()=>throw new Exception("unexpected attack"));
        See(0,wrong);See(250,wrong);See(500,selected);See(750,wrong);See(1000,selected);
        Assert(sent==0 && run.Running,"mismatch breaks streak");
        See(1250,"普通抓捕 道具捕捉");
        Assert(sent==1,"selected mode present");
        Assert(CaptureFrame.Read(target.Name+" "+selected+"不可用",target,rule).Cue==CaptureCue.Blocked,"disabled");
    }
});
Check("pet_diagonal_approach_rechecks_level_direction_and_progress",()=>
{
    foreach(var species in CaptureSpecies.All)
    foreach(int sign in new[]{-1,1})
    foreach(var mode in new[]{"drop","walk","lost","changed","stuck","cross","height","disabled","denied"})
    {
        var rule=new CompanionCaptureSettings(1,null,null,null,Target:species.Name);
        var run=new CaptureWatcher(species,rule,3,approach:true){AlignBeforeDrop=true,DescendEnabled=mode!="disabled",PatrolEnabled=true,HopEnabled=true};
        run.Begin(0);
        int moves=0,drops=0,captured=0;
        void Feed(int t,double x,double y,string? name=null)
        {
            var frame=CaptureFrame.Read((name??species.Name)+(species.Mount?" 普通捕捉":""),species,rule) with {Distance=new(sign*x,y)};
            run.Observe(frame,t,()=>++captured>0,move:d=>{Assert(d==sign,"wrong direction");moves++;return mode!="denied";},descend:()=>++drops>0);
        }
        Feed(0,.32,.25);Feed(250,.32,.25);
        if(species.Mount || mode=="disabled"){Assert(moves+drops+captured==0,"inactive");continue;}
        Assert(moves==1 && drops+captured==0,"one step");
        if(mode=="denied"){Assert(run.Ended,"failed input");continue;}
        if(mode=="lost")
        {
            foreach(int t in new[]{800,1100,1400,61000})
                run.Observe(new(CaptureCue.None,ClearScene:true,PlayerX:.45),t,()=>false,move:_=>throw new Exception("unexpected patrol"));
            Assert(run.Ended && moves==1,"lost");continue;
        }
        double gap=mode switch {"stuck"=>.32,"cross"=>-.17,_=>.18};
        Feed(800,gap,mode=="height"?.33:.25,mode=="changed"?species.YoungName:null);
        Feed(1100,gap,mode=="height"?.33:.25);
        if(mode is not ("walk" or "drop")){Assert(run.Ended && moves==1 && drops+captured==0,mode);continue;}
        Assert(moves==2 && drops+captured==0,"continue");
        Feed(1650,.05,mode=="walk"?0:.25);Feed(1900,.05,mode=="walk"?0:.25);
        if(mode=="walk"){Assert(captured==1 && drops==0,"already level");continue;}
        Assert(drops==1 && captured==0,"aligned before drop");
        Feed(3200,.05,0);Feed(3450,.05,0);
        Assert(captured==1 && moves==2 && drops==1,"landing");
    }
});
Check("pet_descent_requires_fresh_matched_pair_no_mount_or_unsafe_prompt",()=>
{
    foreach(var species in CaptureSpecies.All)
    foreach(var mode in new[]{"off","normal","far","deep","edge","noise","prompt","denied","same","lost","changed"})
    {
        var rule=new CompanionCaptureSettings(2,null,null,null,Target:species.Name);
        var run=new CaptureWatcher(species,rule,3,approach:true){DescendEnabled=mode!="off",PatrolEnabled=true,JumpEnabled=true};
        run.Begin(0);
        int drops=0,sent=0;
        void Feed(long time,double x,double y,string? label=null)
        {
            var name=label??species.Name;
            var frame=CaptureFrame.Read(name+(species.Mount?" 普通捕捉":""),species,rule) with {Distance=new(x,y)};
            if(mode=="prompt") frame=frame with {ItemPrompt=true};
            run.Observe(frame,time,()=>++sent>0,move:_=>throw new Exception("unexpected approach"),
                jump:()=>throw new Exception("unexpected jump"),descend:()=>++drops>0 && mode!="denied");
        }
        double x=mode=="far"?.3:.03,y=mode=="deep"?.42:mode=="edge"?.15:.25;
        Feed(0,x,y);Feed(250,x,mode=="noise"?.33:y);
        if(species.Mount || mode is "off" or "far" or "deep" or "edge" or "noise" or "prompt")
        { Assert(drops==0 && sent==0 && run.Jumps==0,"forbidden "+mode);continue; }
        Assert(drops==1 && sent==0 && run.Jumps==1,"once");
        if(mode=="denied"){Assert(run.Ended,"failed input");continue;}
        Feed(500,.02,0);Feed(800,.02,0);
        Assert(sent==0,"landing delay");
        if(mode=="lost")
        {
            foreach(int t in new[]{1800,2050,2300,61000})
                run.Observe(new(CaptureCue.None,PlayerX:.3,ClearScene:true),t,()=>false,
                    move:_=>throw new Exception("patrol while landing"));
        }
        else if(mode=="changed")Feed(1700,.02,0,species.YoungName);
        else
        {
            Feed(1700,.02,mode=="same"?.26:0);Assert(sent==0,"fresh pair required");
            Feed(1950,.02,mode=="same"?.26:0);
        }
        Assert(drops==1 && (mode=="normal"?sent==1:sent==0 && run.Ended),mode);
    }
});
Check("pet_descent_limit_is_per_batch_and_uses_jump_budget",()=>
{
    var a=new CaptureApproach();
    ApproachAction See(long now,double y)=>a.Decide(new(.04,y),now,true,false,true);
    See(0,.2);Assert(See(300,.2)==ApproachAction.Descend,"drop");
    See(1700,0);Assert(See(2000,0)==ApproachAction.Capture,"same level");
    See(3000,.2);Assert(See(3300,.2)==ApproachAction.Lower && a.Jumps==1,"no repeat");
    a=new();
    for(int i=0;i<3;i++){See(2000*i,-.25);Assert(See(2000*i+250,-.25)==ApproachAction.Jump,"up");}
    See(7000,.25);Assert(See(7300,.25)==ApproachAction.Lower && a.Jumps==3,"budget");
    var rabbit=CaptureSpecies.Find("咕咕兔",false)!;
    Assert(CaptureFrame.Read("兔仔 道具捕捉",rabbit,new(1,null,null,null)).Cue==CaptureCue.Blocked,"mount item collision");
});
Check("capture_lower_platform_waits_for_new_same_level_pair",()=>
{
    var a=new CaptureApproach();
    ApproachAction See(long t,double y)=>a.Decide(new(.03,y),t,true);
    Assert(See(0,.16)==ApproachAction.Wait && See(250,.17)==ApproachAction.Lower && See(500,.16)==ApproachAction.Wait &&
        See(750,.13)==ApproachAction.Wait && See(1000,.12)==ApproachAction.Capture && a.Steps==0 && a.Jumps==0,"manual descent");
});
Check("capture_stat_columns_use_local_baselines_and_reject_uncertain_numbers",()=>
{
    var rabbit=CaptureSpecies.Find("咕咕兔",false)!;
    var settings=new CompanionCaptureSettings(3,500,510,null,Target:rabbit.Name);
    CaptureFrame Parse(int x,int y,string value="５２０")
    {
        var layout=CaptureStatLayout.Read([
            new("攻击资质",20,61,80,20),new("生命",20,20,40,20),new("资质：",61,20,60,20),
            new(value,x,y,36,19),new("530",135,60,34,21)]);
        return CaptureFrame.Read("宠物捕捉成功 兔仔\n生命资质\n攻击资质\n520\n530",rabbit,settings,true,layout);
    }
    Assert(Parse(135,21) is {Assessment:"达标",Observed.HealthAptitude:520,Observed.AttackAptitude:530},"spatial pairs");
    Assert(Parse(430,21).Assessment=="资质缺失" && Parse(135,42).Assessment=="资质缺失","other column or row");
    foreach(var v in new[]{"520%","520.3","5,200","520+40","-520","520生命资质"})
        Assert(Parse(135,21,v).Assessment=="资质缺失",v);
});
Check("capture_ocr_and_bag_share_thresholds_for_all_targets",()=>
{
    foreach(var species in CaptureSpecies.All)
    {
        var rule=new CompanionCaptureSettings(3,350,300,250,2,3,4,!species.Mount,species.Name);
        var name=species.Mount?species.Name:species.YoungName;
        var tag=species.Mount?"坐骑":"宠物";
        foreach(var hp in new[]{349,350,351})
        {
            var observed=CaptureFrame.Read($"{tag}捕捉成功 {name} 宝宝 生命资质{hp} 攻击资质300 防御资质250 潜力2 根骨3 灵力4",species,rule);
            var actual=new GameCompanion(species.YoungId+1,"昵称",name,1,(uint)hp,300,250,2,3,4,true);
            Assert(observed.Assessment==(rule.Evaluate(actual,species.Mount)??"未达标"),name);
        }
    }
});
Check("capture_stale_or_conflicting_result_cannot_start_retry",()=>
{
    var rabbit=CaptureSpecies.Find("咕咕兔",false)!;
    var rule=new CompanionCaptureSettings(3,500,null,null,Target:rabbit.Name);
    var w=new CaptureWatcher(rabbit,rule,3,true);
    w.Begin(0);
    void See(long t,string text)=>w.Observe(CaptureFrame.Read(text,rabbit,rule,w.Inspecting),t,()=>true);
    See(0,"兔仔");See(2000,"兔仔");Assert(w.Sent==0,"stale pair");
    See(2250,"兔仔");See(2500,"兔仔 捕捉成功 生命资质400");
    See(4200,"兔仔 生命资质400");See(4450,"咕咕兔 生命资质400");
    Assert(w.Inspecting && w.Sent==1,"different name or stale result");
    See(4650,"聊天 咕咕兔 生命资质400");Assert(w.Ended && w.Sent==1,"chat");
    foreach(var text in new[]{"兔仔 捕捉成功\n率","兔仔 抓捕失败\n概率","兔仔 未捕捉成功"})
        Assert(CaptureFrame.Read(text,rabbit,rule).Cue==CaptureCue.None,"invalid cue");
    Assert(CaptureFrame.Read("抓捕失败 雪团",rabbit,rule).Cue==CaptureCue.Blocked,"wrong species");
});
Check("capture_rates_and_unrelated_hud_are_not_results",()=>
{
    var pet=CaptureSpecies.Find("咕咕兔",false)!;
    var rule=new CompanionCaptureSettings(2,null,null,null,Target:pet.Name);
    CaptureCue Read(string text)=>CaptureFrame.Read(text,pet,rule).Cue;
    Assert(Read("兔仔 捕捉成功率50%")==CaptureCue.None && Read("抓捕失败率")==CaptureCue.None,"rates");
    Assert(Read("坐骑\n宠物捕捉成功")==CaptureCue.Success && Read("坐骑捕捉成功")==CaptureCue.Blocked,"hud");
    Assert(Read("捕捉成功\n捕捉失败")==CaptureCue.Blocked,"contradiction");
});
Check("route_unique_native_crop_only",()=>
{
    var part=new byte[32*32*4];
    new Random(91).NextBytes(part);
    for(int i=3;i<part.Length;i+=4) part[i]=255;
    var image=new byte[480*320*4];
    var mark=new RouteMark(part,32,32);
    void Put(int x)
    {
        for(int y=0;y<32;y++) Array.Copy(part,y*128,image,4*((120+y)*480+x),128);
    }
    Assert(mark.Find(image,480,320,out bool duplicate)==null && !duplicate,"blank");
    Put(224);
    Assert(mark.Find(image,480,320,out duplicate) is { X:.5, Y:.425 } && !duplicate,"coordinates");
    Put(20);
    Assert(mark.Find(image,480,320,out duplicate)==null && duplicate,"ambiguous");
    Array.Fill(part,(byte)255);
    try { new RouteMark(part,32,32); throw new Exception("flat pattern"); } catch(ArgumentException){}
});
Check("hidden_mount_scene_handoff_and_interior_navigation",()=>
{
    RouteStep Step(RouteTask task,int seed)
    {
        var bytes=new byte[32*32*4];new Random(seed).NextBytes(bytes);
        for(int i=3;i<bytes.Length;i+=4)bytes[i]=255;
        return new(task,new RouteMark(bytes,32,32),"图");
    }
    var door=Step(RouteTask.Door,1);
    var inside=Step(RouteTask.Interior,2);
    foreach(var target in CaptureSpecies.All.Where(s=>s.CanFight))
    {
        var rule=new CompanionCaptureSettings(2,null,null,null,Target:target.Name);
        CaptureFrame Frame(string label)=>CaptureFrame.Read(label,target,rule) with {PlayerX=.45};
        var title=Frame(target.HiddenScene!+"\n小明");
        var empty=Frame("小明");
        var approach=empty with {MarkDistance=new(.01,0)};
        Assert(Frame("前往"+target.HiddenScene).HiddenScene==null &&
            Frame("长安隐藏关\n普陀隐藏").UnsafeScreen,"exact unique scene label");
        foreach(var mode in new[]{"title","wrong","stale","interior","lost","early","late","ice"})
        {
            if(mode=="ice" && target.Name!="金毛吼")continue;
            var route=new CaptureRoute(target,mode=="ice"?[door,inside,Step(RouteTask.Ice,3)]:
                mode is "interior" or "lost"?[door,inside]:[door],false,true);
            var moves=new List<RouteMove>();
            void See(long now,CaptureFrame frame)=>route.Observe(frame,now,m=>{moves.Add(m);return true;});
            See(0,approach);See(250,approach);
            See(600,title);See(950,title);See(1800,empty);See(2100,empty);
            Assert(!route.Finished && moves.SequenceEqual([RouteMove.Enter]),"door once, no blind movement");
            if(mode=="wrong")
            {
                See(2350,Frame((target.Name=="熊山君"?"五台隐藏":"长安隐藏关")+"\n"+target.Name));
                Assert(route.Failure!=null && !route.Finished,"wrong map");continue;
            }
            if(mode=="lost")
            {
                See(2300,empty);See(46000,empty);
                Assert(route.Failure!=null && moves.Count==1,"no patrol without proof");continue;
            }
            See(2350,title);
            if(mode is "stale" or "early" or "late")
            {
                See(mode=="stale"?3900:mode=="early"?2380:2600,mode=="late"?title with {PlayerX=null}:title);
                Assert(!route.Finished && moves.Count==1,"reject unconfirmed pair");continue;
            }
            See(2600,title);
            if(mode=="title"){Assert(route.Finished && moves.Count==1,"handoff");continue;}
            See(2850,empty);See(3100,empty);
            Assert(!route.Finished && moves.SequenceEqual([RouteMove.Enter,RouteMove.Right]),"patrol after confirmation");
            See(3800,approach);See(4050,approach);
            if(mode=="ice")
            {
                Assert(!route.Finished && route.Index==2,"do not skip ice");
                See(4350,approach);See(4600,approach);
                Assert(moves.SequenceEqual([RouteMove.Enter,RouteMove.Right,RouteMove.Hit]),"ice hit");continue;
            }
            Assert(route.Finished && moves.Count==2,"final landmark no key");
        }
        foreach(RouteStep[] invalid in new RouteStep[][]{[inside,door],[door,door with {Task=RouteTask.Interior}]})
            try{new CaptureRoute(target,invalid,false);throw new Exception("bad route");}catch(ArgumentException){}
    }
});
Check("mount_route_dragon_orbs_door_ice_and_handoff",()=>
{
    var creature=CaptureSpecies.Find("金毛吼",true)!;
    var image=new byte[320*180*4];
    RouteMark Pattern(int seed)
    {
        var part=new byte[32*32*4];
        new Random(seed).NextBytes(part);
        for(int i=3;i<part.Length;i+=4) part[i]=255;
        for(int y=0;y<32;y++) Array.Copy(part,y*128,image,4*((74+y)*320+144),128);
        return new(part,32,32);
    }
    var route=new CaptureRoute(creature,[new(RouteTask.Strike,Pattern(1),"珠"),new(RouteTask.Door,Pattern(2),"门"),new(RouteTask.Ice,Pattern(3),"冰")],false);
    var log=new List<RouteMove>();
    var scene=new CaptureFrame(CaptureCue.None,ClearScene:true,PlayerX:.47);
    void See(int t,int mark,CaptureFrame? f=null)
    {
        Pattern(mark);
        route.Observe(route.Locate(f??scene,image,320,180,.47,.5),t,m=>{log.Add(m);return true;});
    }
    See(0,1);See(200,1);See(1000,9);See(1200,9);
    Assert(route.Index==0 && log.SequenceEqual([RouteMove.Hit]),"missing image alone cannot advance");
    See(1600,2);See(1800,2);See(2100,2);See(2350,2);See(3000,2);See(4300,2);See(4600,2);
    Assert(route.Index==2 && log.SequenceEqual([RouteMove.Hit,RouteMove.Enter]),"enter once");
    var animal=scene with {ClearScene=false,Cue=CaptureCue.Encounter};
    See(5000,3,animal);See(5250,3,animal);See(6100,9,animal);See(6400,9,animal);
    Assert(route.Finished && route.Failure==null && log.SequenceEqual([RouteMove.Hit,RouteMove.Enter,RouteMove.Hit]),"ice before handoff");
});
Check("mount_route_waypoints_hops_and_lost_landmarks",()=>
{
    var bear=CaptureSpecies.Find("熊山君",true)!;
    var pixels=new byte[32*32*4];
    new Random(53).NextBytes(pixels);
    for(int i=3;i<pixels.Length;i+=4)pixels[i]=255;
    var mark=new RouteMark(pixels,32,32);
    var waypoint=new RouteStep(RouteTask.Waypoint,mark,"地标");
    var door=new RouteStep(RouteTask.Door,mark,"门");
    try{new CaptureRoute(bear,[door,waypoint],true);throw new Exception("invalid order");}catch(ArgumentException){}
    var scene=new CaptureFrame(CaptureCue.None,PlayerX:.5,ClearScene:true);
    foreach(var mode in new[]{"left","right","lost","stuck","off","jump"})
    {
        var route=new CaptureRoute(bear,[waypoint,door],true,true,mode!="off");
        var log=new List<RouteMove>();
        void Observe(long now,CaptureDistance? distance)=>route.Observe(scene with {MarkDistance=distance},now,move=>{log.Add(move);return true;});
        void Pair(long now,double x,double y=0){Observe(now,new(x,y));Observe(now+250,new(x,y));}
        if(mode=="jump")
        {
            Pair(0,0,-.22);Pair(1500,0,0);
            Assert(route.Index==1 && log.SequenceEqual([RouteMove.Jump]),"jump to higher landmark without hit");
            continue;
        }
        bool left=mode=="left";
        for(int i=0;i<4;i++)Pair(i*750,left?-.28:.28);
        if(mode=="off"){Assert(log.Count==3 && route.Failure!=null,"hop needs opt in");continue;}
        Assert(log.Count==4 && log[^1]==(left?RouteMove.HopLeft:RouteMove.HopRight),"one hop");
        Observe(3850,null);Observe(4100,null);
        Assert(log.Count==4 && route.Index==0,"no patrol without landing proof");
        if(mode=="lost"){Observe(7700,null);Assert(route.Failure!=null && log.Count==4,"lost mark");continue;}
        if(mode=="stuck"){Pair(4500,.28);Assert(route.Failure!=null && log.Count==4,"failed hop");continue;}
        Pair(4500,left?-.06:.06);
        Assert(route.Index==1 && log.Count==4,"waypoint requires no interaction");
        Pair(5200,.01);
        Assert(log.Count==5 && log[^1]==RouteMove.Enter && route.Failure==null,"door after landmark");
    }
});
Check("patrol_requires_recent_pair_and_stops_at_cap",()=>
{
    var scene=new CaptureFrame(CaptureCue.None,PlayerX:.5,ClearScene:true);
    var patrol=new CapturePatrol();
    foreach(long time in new long[]{0,10,2000})
        Assert(patrol.Decide(scene,time)==ApproachAction.Wait,"stale or too close");
    Assert(patrol.Decide(scene,2250)==ApproachAction.Right,"fresh pair");
});
Check("mount_route_stops_on_invalid_or_unsafe_steps",()=>
{
    var part=new byte[32*32*4];new Random(4).NextBytes(part);
    for(int i=3;i<part.Length;i+=4) part[i]=255;
    var mark=new RouteMark(part,32,32);
    var target=CaptureSpecies.Find("熊山君",true)!;
    RouteStep door=new(RouteTask.Door,mark,"门"),hit=new(RouteTask.Strike,mark,"窗");
    foreach(RouteStep[] bad in new RouteStep[][]{[],[hit],[door,door],[door,hit],[door,new(RouteTask.Ice,mark,"冰")]})
        try { new CaptureRoute(target,bad,false);throw new Exception("invalid order"); }catch(ArgumentException){}
    var frame=new CaptureFrame(CaptureCue.None,PlayerX:.4,ClearScene:true,MarkDistance:new(.02,0));
    foreach(var bad in new[]{frame with {UnsafeScreen=true},frame with {AmbiguousMark=true},frame with {Cue=CaptureCue.Blocked}})
    {
        var run=new CaptureRoute(target,[door],false);
        foreach(var (f,t) in new[]{(frame,0),(bad,250),(frame,500)}) run.Observe(f,t,_=>throw new Exception("unexpected action"));
        Assert(run.Failure!=null,"stop");
    }
    foreach(var sequence in new RouteStep[][]{[hit,door],[door]})
    {
        var below=new CaptureRoute(target,sequence,true,true);
        var moves=new List<RouteMove>();
        void See(long t,CaptureDistance? distance)=>below.Observe(frame with {MarkDistance=distance},t,m=>{moves.Add(m);return true;});
        See(0,new(.01,.22));See(250,new(.01,.22));
        See(500,null);See(750,null);See(1000,new(.02,.01));
        Assert(moves.Count==0 && below.Status.Contains("下层"),"no attack, entry or patrol below");
        See(1250,new(.02,.01));
        Assert(moves.SequenceEqual([sequence.Length==1?RouteMove.Enter:RouteMove.Hit]),"fresh same-level mark pair");
    }
    var stuck=new CaptureRoute(target,[hit,door],false);
    int count=0;
    for(int i=0;i<20000;i+=250) stuck.Observe(frame,i,m=>m==RouteMove.Hit && ++count<=12);
    Assert(stuck.Failure!=null && count==12,"strike limit");
});
Check("mount_entry_approach_jump_attack_prompt_and_stop",()=>
{
    var bear=CaptureSpecies.Find("熊山君",true)!;
    var rule=new CompanionCaptureSettings(2,null,null,null,Target:bear.Name);
    var entry=new CaptureEntry();
    int clicks=0;
    var origin=new EntryPoint(.48,.35,1000,700);
    var map=new CaptureFrame(CaptureCue.None,Entry:origin,PlayerX:.3);
    var seen=CaptureFrame.Read("熊山君",bear,rule);
    void See(long t,CaptureFrame f)=>entry.Observe(f,t,_=>++clicks==1);
    See(0,map);See(250,map);See(1900,map with {Entry=null,ClearScene=true});
    See(2200,seen with {Entry=origin});See(2500,seen with {Entry=origin});
    var hud=seen with {Entry=origin with {X=.14}};
    See(2800,hud);
    Assert(!entry.Finished,"stale player, unchanged label, transient movement");
    See(3100,hud);
    Assert(entry.Finished && clicks==1,"scene changed");
    var run=new CaptureWatcher(bear,rule,3,approach:true){AttackEnabled=true,JumpEnabled=true};
    string keys="";
    bool Add(string key){ keys+=key;return true; }
    void Feed(long t,double x,double y,string text="熊山君")=>run.Observe(
        CaptureFrame.Read(text,bear,rule) with {Distance=new(x,y)},t,()=>Add("W"),d=>Add(d>0?"D":"A"),()=>Add("K"),()=>Add("J"));
    run.Begin(3100);
    Feed(3300,.25,-.23);Feed(3550,.25,-.23);
    Feed(4100,.04,-.23);Feed(4350,.04,-.23);
    Feed(4600,.04,0);Feed(5650,.04,0);Feed(5900,.04,0);
    Feed(6800,.04,0);Feed(7050,.04,0,"熊山君 普通捕捉");
    Assert(keys=="DKJ" && run.Sent==0,"fresh prompt required");
    Feed(7300,.04,0,"熊山君 普通捕捉");Feed(7550,0,0,"熊山君 捕捉成功率80%");
    Assert(run.Successes==0 && run.Running,"probability");
    Feed(7800,0,0,"坐骑捕捉成功 熊山君");Feed(8400,.04,0);
    Assert(keys=="DKJW" && run.Successes==1 && run.Ended,"one attempt");
});
Check("mount_actions_require_opt_in_and_have_limits",()=>
{
    foreach(var name in new[]{"熊山君","小羊驼","烈焰羊驼","金毛吼","青鬃狮王"})
    foreach(int mode in new[]{0,1,2})
    {
        var target=CaptureSpecies.Find(name,true)!;
        var rule=new CompanionCaptureSettings(1,null,null,null,Target:name);
        var run=new CaptureWatcher(target,rule,3,approach:true){AttackEnabled=mode==1,JumpEnabled=mode==2};
        run.Begin(0);
        int attacks=0,jumps=0;
        var frame=CaptureFrame.Read(name,target,rule) with {Distance=new(.04,mode==1 ? 0 : -.22)};
        for(int t=0;t<30000;t+=250)
            run.Observe(frame,t,()=>throw new Exception("premature capture"),null,()=>++jumps>0,()=>++attacks>0);
        bool fight=name is "熊山君" or "金毛吼" or "青鬃狮王";
        Assert(attacks==(fight && mode==1?12:0) && jumps==(fight && mode==2?3:0),"bounded");
    }
});
Check("capture_attempts_independent_of_order_but_require_distinct_matches", () =>
{
    var rule=new CompanionCaptureSettings(5,500,null,null,Target:"咕咕兔");
    var a=new GameCompanion(2000300,"灰","兔仔",1,410,510,430,3,2,2,false,"a");
    var b=a with {ComparisonTag="b",AttackAptitude=515};
    var first=new CaptureAttempt(1,"未达标",a with {SpeciesName="咕咕兔",AttackAptitude=null},true);
    var second=new CaptureAttempt(2,"未达标",a with {SpeciesName="咕咕兔"},true);
    bool Match(CaptureAttempt other,params GameCompanion[] rows)=>CaptureAttempt.Agrees(
        [first,other,new(3,"失败",null,true)],new(6,0,[],"p"),new(6,rows.Length,rows,"p"),rule,false);
    Assert(Match(second,a,b) && Match(second,b,a),"distinct even when first reading is ambiguous");
    Assert(!Match(second,b,b with {ComparisonTag="c"}) && !Match(second,a,a) && !Match(second,a),"different, duplicate, missing");
    Assert(!Match(second with {Settled=false},a,b) && !Match(second with {Verdict="达标"},a,b),"pending or contradictory");
    Assert(!Match(second,a,b with {IsBaby=true}) && !Match(second,a,b with {HealthAptitude=510}),"quality or threshold differs");
});
Check("capture_original_locations_and_mount_attempt", () =>
{
    Assert(CaptureSpecies.All.Select(s=>s.OriginalMapId).SequenceEqual(new[]{2033,2021,2021,2021,2021,2021,2021,1003,1005,1010,1008,1023}),"location mapping");
    var species=CaptureSpecies.Find("小羊驼",true)!;
    var row=new GameCompanion(1000600,"白","小羊驼",1,410,510,430,null,null,null,null,"m");
    var entry=new CaptureAttempt(1,"达标",row,true);
    Assert(!entry.Describe(species).Contains("潜力") && entry.Describe(species).Contains("防御 430") &&
        CaptureAttempt.Agrees([entry],new(3,0,[],"m"),new(3,1,[row],"m"),new(3,400,null,null,Target:species.Name),true),"mount stats");
});
Check("release_requires_current_unambiguous_result_and_clean_receipt",()=>
{
    foreach(bool mount in new[]{false,true})
    foreach(var mode in new[]{"history","second","late","mixed","conflict","generic","disconnect","lateConfirmation","lateReceipt"})
    {
        var species=CaptureSpecies.Find(mount?"熊山君":"咕咕兔",mount)!;
        var name=mount?species.Name:"兔仔";
        var rule=new CompanionCaptureSettings(3,500,null,null,Target:species.Name);
        var run=new CaptureWatcher(species,rule,3){AutoRelease=true,AvailableSlots=1};
        var button=new EntryPoint(.5,.64,1000,700);
        int clicks=0,presses=0;
        void See(int t,string text,EntryPoint? point=null)=>run.Observe(
            CaptureFrame.Read(text,species,rule,run.Inspecting,releasePoint:point),t,()=>++presses>0,
            releaseClick:p=>++clicks>0);
        run.Begin(0);
        var label=name+(mount?" 普通捕捉":"");
        See(0,label);See(250,label);
        var prefix=mode switch {"generic"=>"","history"=>"上次","second"=>"2P",_=>"本次"};
        string offer=prefix+(mount?"坐骑":"宠物")+"捕捉成功\n"+name+
            (mount?"\n生命资质480\n攻击资质320\n防御资质390":"\n普通品质\n生命资质480\n攻击资质510\n防御资质430\n潜力3\n根骨2\n灵力2")+"\n放生";
        int start=mode=="late"?22000:500;
        See(start,offer,button);See(start+250,offer,button);
        if(mode is "history" or "second" or "late" or "generic")
        {Assert(clicks==0 && run.Ended && run.Released==0,mode);continue;}
        Assert(clicks==1,"eligible result");
        string question="确定放生"+name+"？\n确定\n取消"+(mode=="conflict"?"\n当前选择：鼠仔":mode=="disconnect"?"\n网络异常":"");
        var at=mode=="lateConfirmation"?9100:1000;
        See(at,question,button);See(at+250,question,button);
        if(mode is "conflict" or "disconnect" or "lateConfirmation")
        {Assert(run.Ended && clicks==1 && run.Released==0,mode);continue;}
        Assert(clicks==2,"real confirmation");
        var receipt=mode=="mixed"?"放生成功\n连接已断开":"放生成功";
        See(mode=="lateReceipt"?9500:1500,receipt);See(10000,receipt);
        See(10500,label);See(10800,label);
        Assert(run.Ended && run.Released==0 && presses==1,mode);
    }
});
Check("capture_auto_release_two_frames_confirmation_resume_and_stop",()=>
{
    foreach(bool mount in new[]{false,true})
    foreach(string mode in new[]{"normal","direct","last","wrong","unknown","manual","changed","timeout","inventory","clickFailed","unverified","noButton","moved","protected","partial-prompt","blank-prompt","old-offer","receipt-before-prompt"})
    {
        var target=CaptureSpecies.Find(mount?"熊山君":"咕咕兔",mount)!;
        var rule=new CompanionCaptureSettings(mode=="last"?1:3,500,null,null,Target:target.Name);
        var run=new CaptureWatcher(target,rule,3){AutoRelease=mode!="manual",AvailableSlots=1};
        var name=mount?target.Name:"兔仔";
        var label=name+(mount?" 普通捕捉":"");
        string result="本次"+(mount?"坐骑":"宠物")+"捕捉成功\n"+name+
            (mount?"\n生命资质480\n攻击资质320\n防御资质390":"\n普通品质\n生命资质480\n攻击资质510\n防御资质430\n潜力3\n根骨2\n灵力2");
        var button=new EntryPoint(.46,.65,1000,700);
        var confirm=button with {X=.33};
        int sent=0,clicks=0;
        void See(int t,string text,EntryPoint? point=null)
        {
            var frame=CaptureFrame.Read(text,target,rule,run.Inspecting,releasePoint:point);
            run.Observe(frame,t,()=>++sent>0,releaseClick:p=>{clicks++;return mode!="clickFailed";});
        }
        run.Begin(0);See(0,label);See(250,label);
        Assert(sent==1,"first press");
        if(mode=="noButton")
        {
            See(500,result);See(750,result);
            Assert(run.Ended && clicks==0 && run.Attempts.Single().Verdict=="未达标","no button defers for inventory");
            continue;
        }
        var offer=result+"\n放生";
        if(mode=="unknown")offer=offer.Replace("防御资质","未知");
        if(mode=="protected")offer+="\n已锁定";
        if(mode=="inventory")offer+="\n背包";
        See(500,offer,button);
        Assert(clicks==0,"one frame");
        See(750,mode=="changed"?offer.Replace("480","485"):offer,mode=="moved"?confirm:button);
        if(mode is "manual" or "unknown" or "changed" or "inventory" or "moved" or "protected")
        {Assert(clicks==0 && run.Released==0,mode);continue;}
        Assert(clicks==1,$"release {mode} {target.Name} {run.Status}");
        if(mode=="clickFailed"){Assert(run.Ended && !run.Attempts.Single().Settled,"failed");continue;}
        if(mode=="timeout"){See(9000,"");Assert(run.Ended && run.Released==0 && clicks==1,"timeout");continue;}
        if(mode!="direct")
        {
            string prompt="确定放生"+(mode=="wrong"?"小白":name)+"？\n确定\n取消";
            if(mode=="receipt-before-prompt")
            {
                See(1000,"放生成功");See(1250,prompt,confirm);See(1500,prompt,confirm);
                Assert(run.Ended && run.Released==0 && clicks==1 && !run.AllowReviewRelease,"confirmation after partial receipt");
                continue;
            }
            See(1000,prompt,confirm);
            if(mode is "partial-prompt" or "blank-prompt" or "old-offer")
            {
                if(mode=="blank-prompt")See(1120,"");
                if(mode=="old-offer")See(1120,offer,button);
                See(1250,"放生成功");See(1500,"放生成功");
                Assert(run.Ended && run.Released==0 && clicks==1 && !run.AllowReviewRelease,"interrupted confirmation");
                continue;
            }
            See(1250,prompt,confirm);See(1500,prompt,confirm);
            if(mode=="wrong"){Assert(run.Ended && clicks==1 && run.Released==0,"wrong");continue;}
            Assert(clicks==2,"one confirmation");
        }
        See(1750,"放生成功");
        Assert(run.Released==0,"one receipt");
        if(mode=="unverified"){See(2000,label);Assert(run.Ended && sent==1,"no verified release");continue;}
        See(2000,"放生成功");See(2250,"放生成功");
        Assert(run.Released==1 && run.Attempts.Single().Verdict=="已放生","verified");
        if(mode=="last"){Assert(run.Ended && sent==1,"attempt limit");continue;}
        See(2600,"场景");See(2850,"场景");See(3500,label);See(3750,label);
        Assert(sent==2,"continue after ack and clear");
        See(4000,offer.Replace("480","510"),button);
        Assert(run.Ended && run.Attempts.Last().Verdict=="达标" && clicks==(mode=="direct"?1:2),"keep match");
    }
});
Check("capture_ocr_waits_for_explicit_outcome_and_stops_on_success", () =>
{
    var target=CaptureSpecies.Find("吱吱鼠",false)!;
    var rule=new CompanionCaptureSettings(2,null,null,null,Target:target.Name);
    int presses=0;
    bool Press(){presses++;return true;}
    var run=new CaptureWatcher(target,rule,3);
    void Frame(string text,int now)=>run.Observe(CaptureFrame.Read(text,target,rule),now,Press);
    run.Begin(0);
    Frame("鼠仔",0);Frame("空",250);Frame("鼠仔",500);
    Assert(presses==0,"must debounce");
    Frame("鼠仔",750);Frame("鼠仔",4000);Frame("鼠仔",4250);
    Assert(presses==1,"no timer-only repeats");
    Frame("没有捕捉到该宠物",4400);Frame("没有捕捉到该宠物",4600);
    Frame("鼠仔",4800);Frame("鼠仔",5000);
    Assert(presses==2 && run.Failures==1 && !run.Ended,"retry after failure");
    Frame("恭喜你！宠物捕捉成功 鼠仔",5600);
    Assert(run.Ended && run.Status.Contains("达标"),"verified target");
    Assert(run.Attempts is [{Number:1,Verdict:"失败",Settled:true},{Number:2,Verdict:"达标",Settled:true}],"one per attempt");
    foreach (var cue in new[]{"未读取","没有捕捉宠物的葫芦","捕捉成功","没有捕捉到该宠物"})
    {
        run=new CaptureWatcher(target,rule with {Attempts=1},3);run.Begin(0);
        Frame("鼠仔",0);Frame("鼠仔",250);Frame(cue,500);Frame("鼠仔",11000);Frame("鼠仔",12000);
        Assert(run.Ended && run.Sent==1,"pending final attempt must not repeat");
    }
});
Check("capture_confirm_miss_twice_preserve_unknown_and_wait_for_new_target", () =>
{
    var target=CaptureSpecies.Find("咕咕兔",false)!;
    var rule=new CompanionCaptureSettings(3,500,520,null,Target:target.Name);
    var run=new CaptureWatcher(target,rule,3,true);
    int sent=0;
    void See(string text,long now)=>run.Observe(CaptureFrame.Read(text,target,rule,run.Inspecting),now,()=>{sent++;return true;});
    run.Begin(0);
    See("兔仔",100);See("兔仔",350);See("宠物捕捉成功",600);
    See("兔仔 生命资质 400",800);
    Assert(run.Inspecting && !run.Ended && sent==1,"incomplete is not a miss");
    See("兔仔 生命资质 410 攻击资质 540",1100);
    See("兔仔 生命资质 420 攻击资质 540",1450);
    Assert(run.Inspecting,"two different values not confirmation");
    See("兔仔 生命资质 420 攻击资质 540",1700);
    See("兔仔",3550);See("兔仔",3900);
    Assert(!run.Inspecting && sent==1,"wait for clear");
    Assert(run.Attempts.Single().Describe(target).Contains("生命 420") && run.Attempts.Single().Settled,"confirmed reading");
    See("",4050);See("宠物背包",4300);See("兔仔",4550);See("兔仔",4800);
    Assert(sent==1,"blank OCR and open bag cannot clear stale result");
    See("神兽森林",5000);See("神兽森林",5250);See("咕咕兔",5500);See("兔仔",5750);
    Assert(sent==1,"do not mix base and evolved nameplates in one detection");
    See("兔仔",6000);See("宠物捕捉成功",6250);See("兔仔 生命资质 580 攻击资质 560",6500);
    Assert(run.Ended && run.Successes==2 && run.Status.Contains("达标") && sent==2,"stop on target");
    run=new CaptureWatcher(target,rule,3,true);
    run.Begin(0);See("兔仔",100);See("兔仔",350);See("宠物捕捉成功",700);
    See("兔仔 生命资质 420",6000);
    Assert(run.Ended && run.Status.Contains("资质缺失") && sent==3,"incomplete result stops");
});
Check("capture_locate_split_characters_ignore_duplicate_target_and_duplicates", () =>
{
    var target=CaptureSpecies.Find("咕咕兔",false)!;
    var rule=new CompanionCaptureSettings(2,null,null,null,Target:target.Name);
    var me=new CaptureWord("小明",0.14,0.5,0.06,0.04);
    var one=new CaptureWord("兔",0.62,0.52,0.03,0.04);
    var two=new CaptureWord("仔",0.653,0.52,0.03,0.04);
    Assert(CaptureDistance.Locate([[me,one,two]],"小明",target) is {X:>0.47 and <0.49,Y:>0 and <0.03},"locator");
    Assert(CaptureDistance.Locate([[one,two],[me],[me]],"小明",target)==null,"duplicate character");
    Assert(CaptureDistance.Locate([[one,two],[me],[one,two]],"小明",target)==null,"duplicate creature");
    Assert(CaptureDistance.Locate([[one,two]],"小明",target)==null && !CaptureDistance.ValidPlayer("小兔仔"),"missing character");
    foreach(var text in new[]{"兔仔 兔仔","兔仔\n咕咕兔","兔仔\n生命资质 480","兔仔 背包","兔仔 放生"})
        Assert(CaptureFrame.Read(text,target,rule).Cue!=CaptureCue.Target,"must not act on ambiguous nameplates or menus");
    Assert(CaptureFrame.Read("没有捕捉到该坐骑",target,rule).Cue==CaptureCue.Blocked,"wrong kind must not authorize a retry");
});
Check("capture_approach_recheck_after_movement_and_stop_on_missing_feedback", () =>
{
    var target=CaptureSpecies.Find("咕咕兔",false)!;
    var watcher=new CaptureWatcher(target,new(2,null,null,null,Target:target.Name),3,approach:true);
    watcher.Begin(0);
    var steps=new List<int>(); int actions=0;
    void Look(long time,double? x,double y=0) => watcher.Observe(
        new(CaptureCue.Target,Distance:x==null?null:new(x.Value,y)),time,()=>{actions++;return true;},
        direction=>{steps.Add(direction);return true;});
    Look(100,null);Look(350,null);Look(600,0.5,0.3);Look(900,0.5,0.3);
    Assert(steps.Count==0 && actions==0,"missing name or vertical offset");
    Look(1200,.4);Look(1450,.39);Look(1550,.03);Look(1750,.03);
    Assert(steps.SequenceEqual([1]) && actions==0,"move right then ignore stale frame");
    Look(2050,-.16);Look(2300,-.15);
    Assert(steps.SequenceEqual([1,-1]),"move left");
    Look(2800,-.06);Look(3050,-.05);Look(5000,.4);Look(5250,.39);
    Assert(actions==1 && steps.Count==2,"no movement while waiting for outcome");
    Look(14000,null);
    Assert(watcher.Ended && actions==1,"feedback timeout");
});
Check("capture_hop_needs_stationary_same_level_continuous_target",()=>
{
    foreach(var mode in new[]{"left","right","off","receding","switch","above","interrupted","late","drift"})
    {
        var a=new CaptureApproach();
        ApproachAction Pair(int i)
        {
            if(i==2 && mode=="interrupted")a.Interrupted();
            double x=mode=="left" || mode=="switch" && i>=2 ? -.5 : mode=="receding" ? .5+i*.02 : .5;
            var d=new CaptureDistance(x,mode=="above"?-.22:mode=="drift"?i*.02:0);
            long t=i*1000+(mode=="late" && i>=1 ? 2500:0);
            a.Decide(d,t,true,mode!="off");
            return a.Decide(d,t+250,true,mode!="off");
        }
        for(int i=0;i<3;i++)Assert(Pair(i) is ApproachAction.Left or ApproachAction.Right,"three steps");
        Assert(Pair(3)==(mode=="left"?ApproachAction.HopLeft:mode=="right"?ApproachAction.HopRight:ApproachAction.Stop),mode);
    }
});
Check("capture_hop_waits_for_landing_and_never_retries_blindly",()=>
{
    foreach(string mode in new[]{"progress","blocked","lost","denied","changed","again"})
    {
        var target=CaptureSpecies.Find("咕咕兔",false)!;
        var w=new CaptureWatcher(target,new(2,null,null,null,Target:target.Name),3,approach:true)
            { HopEnabled=true,PatrolEnabled=true };
        w.Begin(0);
        int moves=0,hops=0,captures=0;
        void Feed(long t,double? x,string label="兔仔")=>w.Observe(
            x==null ? new(CaptureCue.None,ClearScene:true,PlayerX:.3) : new(CaptureCue.Target,Nameplate:label,Distance:new(x.Value,0)),
            t,()=>++captures>0,dir=>dir==1 && ++moves>0,hop:dir=>dir==1 && ++hops==1 && mode!="denied");
        for(int i=0;i<4;i++){Feed(i*1000,.4);Feed(i*1000+250,.4);}
        Assert(moves==3 && hops==1 && w.Steps==4 && w.Jumps==1,"directed once");
        Feed(3500,.02);Feed(3800,.02);
        Assert(captures==0,"settle");
        if(mode=="lost"){Feed(4600,null);Feed(4850,null);Feed(61000,null);}
        if(mode=="blocked"){Feed(4600,.4);Feed(4850,.4);}
        if(mode=="changed")Feed(4600,.02,"咕咕兔");
        if(mode=="again")for(int i=5;i<9;i++){Feed(i*1000,.25);Feed(i*1000+250,.25);}
        if(mode=="progress"){Feed(4600,.02);Feed(4850,.02);}
        Assert(hops==1 && moves==(mode=="again"?6:3) && (mode=="progress" ? captures==1 : w.Ended && captures==0),mode);
    }
});
Check("capture_approach_stall_and_hard_bound", () =>
{
    var a=new CaptureApproach();
    ApproachAction Pair(int index,double x)
    {
        a.Decide(new(x,0),1000*index);
        return a.Decide(new(x,0),1000*index+250);
    }
    for(int i=0;i<3;i++) Assert(Pair(i,.5)==ApproachAction.Right,"step");
    Assert(Pair(3,.5)==ApproachAction.Stop && a.Steps==3,"stall");
    a=new CaptureApproach();
    for(int i=0;i<12;i++) Assert(Pair(i,.8-i*.04)==ApproachAction.Right,"approach");
    Assert(Pair(12,.32)==ApproachAction.Stop && a.Steps==12,"hard bound");
});
Check("capture_entry_one_exact_click_requires_stable_visible_label", () =>
{
    var word=new CaptureWord("神兽森林",.25,.41,.1,.05);
    var point=CaptureEntry.Locate("神兽森林",[[word]],1200,900);
    Assert(point is {X:.3,Y:>.43 and <.44},"map position");
    Assert(CaptureEntry.Locate("神兽森林",[[word],[word]],1200,900)==null &&
        CaptureEntry.Locate("神兽森林",[[word with {Text="神兽森林攻略"}]],1200,900)==null &&
        CaptureEntry.Locate("支付",[[word with {Text="支付"}]],1200,900)==null,"no duplicate or arbitrary menu");
    var entry=new CaptureEntry();
    int clicks=0;
    void See(long time,CaptureFrame frame)=>entry.Observe(frame,time,_=>{clicks++;return true;});
    var found=new CaptureFrame(CaptureCue.None,Entry:point);
    See(0,found); See(250,found with {Entry=point!.Value with {ClientWidth=1400}});
    See(550,found with {Entry=point.Value with {X=.42}}); See(850,found);
    Assert(clicks==0,"resized and unstable map");
    See(1150,found);See(1450,found);See(3350,found);
    Assert(clicks==1 && entry.Clicked && !entry.Finished,"entry only once even when button remains");
    See(3600,new(CaptureCue.None));Assert(!entry.Finished,"loading frame not confirmation");
    See(3950,new(CaptureCue.Target));
    Assert(entry.Finished && clicks==1,"target visible in scene");
    foreach(var bad in new[]{found with {UnsafeScreen=true},new CaptureFrame(CaptureCue.Blocked)})
    {
        entry=new();See(0,found);See(250,bad);See(600,found);See(900,found);
        Assert(entry.Failure!=null && clicks==1,"do not click on dialog");
    }
    entry=new();See(0,found);See(31000,found);
    Assert(entry.Failure!=null && clicks==1,"timeout");
});
Check("capture_search_switches_to_target_and_respects_lost_player", () =>
{
    var target=CaptureSpecies.Find("吱吱鼠",false)!;
    var watcher=new CaptureWatcher(target,new(2,null,null,null,Target:target.Name),3,approach:true){PatrolEnabled=true};
    var steps=new List<int>();int presses=0;
    void See(long time,CaptureFrame frame)=>watcher.Observe(frame,time,()=>{presses++;return true;},d=>{steps.Add(d);return true;});
    var field=new CaptureFrame(CaptureCue.None,ClearScene:true,PlayerX:.81);
    watcher.Begin(0);
    See(200,field);See(450,field with {PlayerX=null});See(700,field);
    Assert(steps.Count==0,"lost nameplate resets detection");
    See(950,field);
    Assert(steps.SequenceEqual([-1]),"turn away from right edge");
    var visible=new CaptureFrame(CaptureCue.Target,Distance:new(.04,.02),Nameplate:"鼠仔");
    See(1700,visible);See(1950,visible);See(2400,field);See(2750,field);
    Assert(presses==1 && steps.Count==1,"no search during result wait");
    See(3000,new(CaptureCue.Miss));See(3200,field);See(3600,field);
    Assert(steps.Count==1,"retry delay");
    See(6000,field with {UnsafeScreen=true});Assert(watcher.Ended,"stop on dialog");
    var patrol=new CapturePatrol();
    for(int n=0;n<13;n++)
    {
        patrol.Decide(field with {PlayerX=.5},n*1000);
        var action=patrol.Decide(field with {PlayerX=.5},n*1000+250);
        Assert(action==(n<6 ? ApproachAction.Right : n<12 ? ApproachAction.Left : ApproachAction.Stop),"bounded sweep");
    }
});
Check("capture_attempt_limit_focus_and_stop_without_real_input", () =>
{
    Assert(CaptureSequence.IsGame("造梦西游4 - 4399") && !CaptureSequence.IsGame("造梦西游4一键日常") &&
        !CaptureSequence.IsGame("造梦西游4攻略") && !CaptureSequence.IsGame("聊天"),"window title check");
    int sent=0;
    bool Press(){sent++;return true;}
    var pet=new CaptureSequence(2,false,3);
    pet.Toggle(0,0);pet.Tick(0,1000,Press);
    Assert(!pet.Active && sent==0,"missing window");
    pet.Toggle(7,1000);pet.Tick(7,1300,Press);pet.Tick(7,1350,Press);pet.Tick(7,4000,Press);
    Assert(sent==1 && pet.Active,"delay and spacing");
    pet.Tick(7,4350,Press);pet.Tick(7,9000,Press);
    Assert(pet.Ended && sent==2,"bounded");
    var changed=new CaptureSequence(3,false,2);
    changed.Toggle(7,0);changed.Tick(9,400,Press);
    Assert(changed.Ended && sent==2,"focus loss");
    var manual=new CaptureSequence(3,false,2);
    manual.Toggle(7,0);manual.Toggle(7,200);manual.Tick(7,800,Press);
    Assert(manual.Ended && sent==2,"manual stop");
    var ride=new CaptureSequence(2,true,5);
    ride.Toggle(7,0);ride.Tick(7,400,Press);ride.Tick(7,8000,Press);
    Assert(!ride.Active && sent==3,"mount waits for fresh cue");
    ride.Toggle(7,8000);ride.Tick(7,8600,()=>false);
    Assert(ride.Ended && ride.Sent==1,"failed input never counted");
});
Check("capture_identity_separates_reset_from_new_equal_pet_and_tracks_consumables",()=>
{
    var pet=new GameCompanion(2000301,"小白","兔仔",1,500,500,500,3,4,5,true,"a");
    var rule=new CompanionCaptureSettings(4,490,null,null,BabyOnly:true,Target:"咕咕兔");
    var tool=new GameInventoryItem(156100001,"木灵葫芦","道具",4,"",null,new Dictionary<string,double>(),ActionKey:"not-retained");
    var before=CaptureReport.Snapshot(new(new("p","a","s","1"),DateTimeOffset.UtcNow,
        new(12,2,[tool,tool with {ItemId=100}]),null,Pets:new(8,1,[pet],"scope")),false);
    Assert(before.Items!.Rows.Count==1 && before.Items.Rows[0].ActionKey==null,"minimal baseline");
    var after=before with {ObservedAt=before.ObservedAt.AddSeconds(2),Items=new(12,1,[tool with {Quantity=2}]),
        Pets=new(8,2,[pet with {Name="小花",Level=8,HealthAptitude=480},pet with {ComparisonTag="b"}],"scope")};
    var report=CaptureReport.Compare(before,after,rule,false);
    Assert(report is {Changed:1,Added:1,Matches:1,Removed:0,Pending:0} &&
        report.ToolChanges.Single().Contains("-2") && report.Details.Any(x=>x.Contains("潜力 3")),"new and reset");
    Assert(report.Positions[1]=="原有变化" && report.Positions[2]=="新增达标","readback positions");
    var reordered=after with {Pets=after.Pets! with { Rows=after.Pets!.Rows.Reverse().ToArray() }};
    var moved=CaptureReport.Compare(before,reordered,rule,false);
    Assert(moved.Positions[1]=="新增达标" && moved.Positions[2]=="原有变化","fresh order");
    var replacement=after with {Pets=new(8,1,[pet with {ComparisonTag="c"}],"scope")};
    Assert(CaptureReport.Compare(before,replacement,rule,false) is {Added:1,Removed:1},"identical replacement");
    Reject(()=>CaptureReport.Compare(before,after with {Pets=after.Pets! with {ComparisonScope="other"}},rule,false));
});
Check("capture_ambiguous_mount_not_marked_qualified",()=>
{
    var row=new GameCompanion(1000400,"甲","熊山君",1,600,380,470,ComparisonTag:"x");
    var before=new GameInventoryReadback(new("p","a","s","1"),DateTimeOffset.UtcNow,null,null,Mounts:new(8,1,[row],"save"));
    var after=before with {ObservedAt=before.ObservedAt.AddSeconds(1),Mounts=new(8,2,[row,row with {Name="乙"}],"save")};
    var report=CaptureReport.Compare(before,after,new(3,500,null,null,Target:"熊山君"),true);
    Assert(report.Positions.Count==2 && report.Positions.Values.All(v=>v=="重复待核") &&
        report.Details.Single().Contains("同组序号 1、2") && !report.Details.Single().Contains("乙"),"no false individual");
    Assert(report is {Added:1,Pending:1,Matches:0,Ambiguous:1} && report.ToolChanges.Single().Contains("无法核对"),"duplicate tag");
});
Check("capture_watcher_respects_free_slots_while_allowing_retry_after_miss",()=>
{
    var species=CaptureSpecies.Find("咕咕兔",false)!;
    var rule=new CompanionCaptureSettings(5,590,null,null,Target:species.Name);
    var watcher=new CaptureWatcher(species,rule,3,true){AvailableSlots=1};
    int sent=0;
    void See(int time,string text)=>watcher.Observe(CaptureFrame.Read(text,species,rule),time,()=>++sent>0);
    watcher.Begin(0);See(100,"兔仔");See(300,"兔仔");See(600,"捕捉失败");
    See(3400,"兔仔");See(3700,"兔仔");See(4000,"兔仔 捕捉成功 生命资质 550");
    See(7200,"兔仔");See(7500,"兔仔");
    Assert(watcher.Ended && watcher.Successes==1 && watcher.Failures==1 && sent==2 && watcher.Status.Contains("空位"),"capacity");
    var full=new CaptureWatcher(species,rule,3,true){AvailableSlots=0};full.Begin(0);
    Assert(full.Ended && !full.Running,"full");
});
Check("capture_before_after_multiset_and_save_boundaries", () =>
{
    var row=new GameCompanion(2000301,"昵称","兔仔",1,500,500,500,IsBaby:true);
    var rule=new CompanionCaptureSettings(2,500,null,null,BabyOnly:true,Target:"咕咕兔");
    var before=new GameInventoryReadback(new("a","b","c","1"),DateTimeOffset.UtcNow,null,null,Pets:new(12,1,[row]));
    var after=before with {ObservedAt=before.ObservedAt.AddSeconds(1),Pets=new(12,4,
        [row with {Name="新昵称",Level=2},row,row with {HealthAptitude=null},row with {HealthAptitude=480}])};
    var result=CaptureReport.Compare(before,after,rule,false);
    Assert(result is {Added:3,Matches:1,Pending:1,Removed:0},"compare equal rows by multiplicity");
    Reject(()=>CaptureReport.Compare(before,after with {Save=new("a","b","c","2")},rule,false));
    Reject(()=>CaptureReport.Compare(before,after with {Pets=null},rule,false));
    Reject(()=>CaptureReport.Compare(after,before,rule,false));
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
    Assert(routes.Count(x=>x.r.Page=="companions" && CaptureSpecies.Find(x.b.Name,x.r.Group=="捕捉坐骑")!=null)==12,"capture species");
});
Check("source_areas_keep_daily_inventory_and_composite_separate", () =>
{
    var placements = catalog.Buttons.Select(b => (Button:b, Placement:FeatureOrganization.Locate(b))).ToList();
    Assert(placements.Count(p => p.Placement.Area == "planner") == 1, "composite launcher mixed into single actions");
    Assert(placements.Single(p => p.Placement.Area == "planner").Button.OriginalControlId == 370062327, "wrong composite entry");
    Assert(placements.Where(p => p.Placement.Area == "inventory").Select(p => p.Placement.Group).Distinct().Count() == 5, "inventory/crafting group missing");
    Assert(placements.Where(p => p.Placement.Area == "companions").Select(p => p.Placement.Group).Distinct().Count() == 4, "companion group missing");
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
Check("imported_daily_uses_one_roll_after_claim_and_free_guardian_before_liveness",()=>
{
    var daily=VisibleRoutineCatalog.Template(catalog,false,rotationDate);
    Assert(daily.Tasks.Select(t=>t.DefinitionId).SequenceEqual(new[]{"RCP-011","RCP-013","BTN-370062323","RCP-004","RCP-005","RCP-008","BTN-371303363","RCP-009","RCP-012","RCP-019","RCP-006"}),"import order");
    Assert(daily.Tasks.All(t=>!t.Enabled && !t.Settings.AllowPointCurrency && !t.Daily.DisassembleFeathers),"dormant");
    var guard=daily.Tasks.Single(DailyExecutionCatalog.IsAllGuardian);
    var roll=daily.Tasks.Single(t=>t.Daily.AllowItems);
    Assert(!guard.Settings.DoNotClear && guard.Values["count"]==1 && roll.DefinitionId=="BTN-371303363" &&
        roll.Daily.ItemLimit==1 && roll.Daily.Count==1 && roll.Daily.ReceiveAlchemyMaterials==null,"bounded");
    foreach(var task in daily.Tasks)task.Enabled=true;
    validator.RequireValid(daily);
    Assert(PlanSafety.Preview(daily,t=>t.DefinitionId)!.Contains("投掷消耗 1 枚骰子"),"confirmation");
    var store=Store("dailyTemplateExport");
    var path=Path.Combine(root,"exportedDaily.json");
    store.ExportPlan(daily,path);
    var imported=store.ImportPlan(path,out _);
    var external=imported.Tasks.Single(t=>t.DefinitionId==roll.DefinitionId);
    Assert(!external.Enabled && !external.Daily.AllowItems && external.Daily.ItemLimit==0,"external import resets");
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
    Assert(VisibleRoutineCatalog.Template(catalog,false,rotationDate).Tasks.Count==11 &&
        VisibleRoutineCatalog.Template(catalog,false,rotationDate.AddDays(12)).Tasks.Count==10 &&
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
