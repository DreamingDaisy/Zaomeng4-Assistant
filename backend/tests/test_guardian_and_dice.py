import json
import sys
import unittest
import uuid
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from test_daily_operations import job, options
from test_guardian_ancient_forest import sender, resources
import daily_runtime as runtime
import material_trial as trial
from official_game_backend import RecordObservation
from west_reward import WeeklyObservation, weekly_used


class AdventureTests(unittest.TestCase):
    def make(self, mode, stock=3, limit=2, count=3, legacy=False):
        from test_daily_operations import Context,request
        req=request('BTN-371303363','action',options=options(
            adventureMode=mode,count=count,allowItems=True,itemLimit=limit))
        if not legacy:
            req.update(kind='daily',definitionId='RCP-008')
        else:
            req.update(kind='action',definitionId='BTN-370062314')
        spec,values,opts,settings,eid=runtime.validate_request(req)
        j=runtime.Job(spec,values,opts,settings,Context(),eid)
        j.ctx.record['itemsBag']=dict(itemCount=5,items=[dict(id=143200006,count=stock)] if stock else [])
        def reply(route,body):
            if route.endswith('getGridActiveInfoNew'):
                return dict(code=200,gridInfo=dict(time=180,gridIds={'11':1}))
            if route.endswith('getGridActiveItemNew'):
                return dict(code=200,itemId=143200006,itemNum=1)
            return dict(code=200,gridKey=4399,costItem=143200006)
        j.ctx.reply=reply
        return j

    def test_claim_then_inventory_on_each_board_includes_the_actual_grant_once(self):
        from types import SimpleNamespace
        from test_daily_operations import request
        from daily_tasks import DailyTasks
        from test_daily_tasks import request as step_request
        for board in (4399,9981,2026):
            for kind,binding in (('daily','RCP-008'),('action','BTN-370062314')):
                j=self.make('claim-stock',stock=2,limit=9999)
                worker=DailyTasks()
                log=[]
                def reply(route,body):
                    log.append((route.split('.')[-1],body))
                    if route.endswith('getGridActiveInfoNew'):
                        return dict(code=200,gridInfo=dict(time=900,gridIds={}))
                    if route.endswith('getGridActiveItemNew'):
                        return dict(code=200,itemId=143200006,itemNum=3)
                    return dict(code=200,costItem=143200006,gridKey=board)
                def refresh(force):
                    self.assertEqual(log[-1],('getGridActiveItemNew',{'isAll':0}))
                    j.ctx.record['itemsBag']['items'][0]['count']=5
                session=SimpleNamespace(daily_scene=j.ctx.scene,selected='4',resources=j.ctx.resources,
                    read_resources=refresh,daily_tasks=worker,connection=SimpleNamespace(request=reply))
                for mode,expected in [('claim-stock',1),('stock',5)]:
                    req=request('BTN-371303363','action',options=dict(j.options,adventureBoard=board,adventureMode=mode))
                    req.update(kind=kind,definitionId=binding)
                    flow=worker.prepare(req,session)
                    self.assertEqual(flow['name'],f'{board} 冒险')
                    self.assertEqual(len(flow['steps']),expected)
                    for i in range(expected):
                        step=step_request(flow['key'],i,req['executionId'])
                        r=worker.execute(step,None,session)
                        self.assertEqual(r['status'],'confirmed',r)
                        self.assertEqual(worker.execute(step,None,session),r)
                self.assertEqual(log,[('getGridActiveInfoNew',dict(gridKey=board)),('getGridActiveItemNew',dict(isAll=0))]
                                 +[('goGrid',dict(gridKey=board))]*5)

    def test_adventure_board_must_be_known_and_match_receipt(self):
        from test_daily_operations import request
        req=request('BTN-371303363','action',options=options(adventureMode='roll',allowItems=True,itemLimit=1))
        req.update(kind='daily',definitionId='RCP-008')
        for board in (True,4399.0,'9981',0,9999,2025,None):
            with self.assertRaises(ValueError):
                runtime.validate_request(req | {'options':dict(req['options'],adventureBoard=board)})
        req['options']['adventureBoard']=9981
        spec,values,opts,settings,eid=runtime.validate_request(req)
        ctx=self.make('roll').ctx
        j=runtime.Job(spec,values,opts,settings,ctx,eid)
        j.prepare()
        self.assertEqual(run_step(j,0)['status'],'uncertain')
        self.assertTrue(j.repeat_blocked)
        self.assertEqual(ctx.calls,[('scene.holidayHandler.goGrid',{'gridKey':9981})])

    def test_daily_adapter_rechecks_bag_and_never_replays(self):
        from types import SimpleNamespace
        from test_daily_operations import request
        from daily_tasks import DailyTasks
        from test_daily_tasks import request as step_request
        from official_game_backend import ALLOWED_ROUTES
        j=self.make('claim-roll')
        tasks=DailyTasks()
        session=SimpleNamespace(daily_scene=j.ctx.scene,selected='4',resources=j.ctx.resources,
            read_resources=lambda _:None,daily_tasks=tasks,connection=SimpleNamespace(request=j.ctx.send))
        req=request('BTN-371303363','action',options=j.options)
        req.update(kind='daily',definitionId='RCP-008')
        flow=tasks.prepare(req,session)
        self.assertEqual(flow['name'],'4399 冒险')
        self.assertEqual(len(flow['steps']),3)
        for i in range(3):
            step=step_request(flow['key'],i,req['executionId'])
            r=tasks.execute(step,None,session)
            self.assertEqual(r['status'],'confirmed',r)
            self.assertEqual(tasks.execute(step,None,session),r)
        self.assertEqual(len(j.ctx.calls),4)
        self.assertTrue(all(route in ALLOWED_ROUTES for route,body in j.ctx.calls))

    def test_claim_preflight_timeout_does_not_grant_or_lock(self):
        for failure in (TimeoutError(),runtime.Uncertain()):
            j=self.make('claim-roll')
            j.prepare()
            def fail(route,body):
                raise failure
            j.ctx.reply=fail
            result=run_step(j,0)
            self.assertEqual((result['status'],result['outcome']),('rejected','StateUnverified'))
            self.assertEqual(j.ctx.calls,[('scene.holidayHandler.getGridActiveInfoNew',{'gridKey':4399})])

    def test_no_budget_or_board_override(self):
        from test_daily_operations import request, settings
        j=self.make('roll')
        req=request('BTN-371303363','action',options=j.options)
        with self.assertRaises(ValueError):runtime.validate_request(req)
        req.update(kind='daily',definitionId='RCP-008')
        for extras in (dict(settings=settings(allowPointCurrency=True,pointBudget=1)),
                       dict(options=dict(j.options,receiveAlchemyMaterials=True)),
                       dict(values={'gridKey':9981})):
            with self.assertRaises(ValueError):runtime.validate_request(req|extras)
        j.options['allowItems']=False
        with self.assertRaises(runtime.Condition):j.prepare()
        self.assertFalse(j.ctx.calls)

    def test_last_free_slot_rechecked_after_drop(self):
        j=self.make('stock')
        bag=j.ctx.record['itemsBag']
        bag['itemCount']=2
        def reply(route,body):
            bag['items'].append(dict(id=102000015,count=1))
            return dict(code=200,costItem=143200006,itemId=102000015,itemNum=1)
        j.ctx.reply=reply
        j.prepare()
        self.assertEqual(run_step(j,0)['status'],'confirmed')
        self.assertEqual(run_step(j,1)['outcome'],'InsufficientResources')
        self.assertEqual(len(j.ctx.calls),1)

    def test_new_modes_never_buy_and_cap_rolls(self):
        for mode in ('claim-roll','roll','stock'):
            for legacy in (False,True):
                j=self.make(mode,legacy=legacy)
                j.prepare()
                expected=[('getGridActiveInfoNew',dict(gridKey=4399)),('getGridActiveItemNew',dict(isAll=0))] if mode=='claim-roll' else []
                expected += [('goGrid',dict(gridKey=4399))]*2
                replies=[run_step(j,n) for n in range(len(j.steps))]
                self.assertEqual([(r.split('.')[-1],b) for r,b in j.ctx.calls],expected,replies)
                self.assertTrue(all(r['status']=='confirmed' for r in replies),replies)
                self.assertEqual((j.points,j.items),(0,2))

    def test_free_tiers_and_empty_or_full_bag(self):
        from daily_conditions import dice_claim_condition
        for i,minute in enumerate((0,3,6,9,12,15)):
            def condition(t):
                return dice_claim_condition(lambda r,b:dict(code=200,gridInfo=dict(
                    time=t,gridIds={str(11+n):1 for n in range(i)})))
            if i:self.assertEqual(condition(minute*60-1)[0],'ConditionNotMet')
            self.assertIsNone(condition(minute*60))
        for stock in (0,1):
            j=self.make('roll',stock=stock)
            if stock:j.ctx.record['itemsBag']['itemCount']=1
            j.prepare()
            r=run_step(j,0)
            self.assertEqual(r['outcome'],'InsufficientResources' if stock else 'NoAvailableAttempts')
            self.assertFalse(j.ctx.calls)

    def test_no_repeat_after_refusal_or_bad_receipt(self):
        for reply in (dict(code=500),dict(code=200,costItem=42)):
            j=self.make('roll')
            j.ctx.reply=lambda r,b:reply
            j.prepare()
            r=run_step(j,0)
            self.assertEqual(r['status'],'rejected' if reply['code']==500 else 'uncertain')
            self.assertTrue(j.repeat_blocked)
            self.assertEqual(len(j.ctx.calls),1)

    def test_late_free_tier_not_required_to_roll_existing_stock(self):
        j=self.make('claim-roll')
        j.prepare()
        send=j.ctx.reply
        j.ctx.reply=lambda r,b: dict(code=200,gridInfo=dict(time=10,gridIds={'11':1})) if r.endswith('getGridActiveInfoNew') else send(r,b)
        self.assertEqual(run_step(j,0)['outcome'],'AlreadyCompleted')
        self.assertEqual(run_step(j,1)['status'],'confirmed')
        self.assertEqual([r.split('.')[-1] for r,b in j.ctx.calls],['getGridActiveInfoNew','goGrid'])

def run_step(j, index):
    return j.execute(index, str(uuid.uuid4()))


@patch('daily_runtime.time.sleep', return_value=None)
class GuardianTests(unittest.TestCase):
    def guardian(self, spent=(), level=80, west=None, disassemble=False):
        j = job('RCP-019', values={'target':4, 'count':1}, options=options(disassembleFeathers=disassemble))
        history = [dict(id=i,num=1) for i in (2002,28,46,*spent)]
        j.ctx.record.update(copyHistory=history, p1={'level':level})
        if west is not None:
            j.ctx.record['everyWeekSetting'] = {'synthetic-record_DungeonTreasure_2127':west}
        j.ctx.resources = resources(history)
        j.ctx.send = sender(j.ctx.calls)
        j.prepare()
        return j

    def strict_guardian(self, feather_free=60, item_free=14, **options):
        from types import SimpleNamespace
        j = self.guardian(**options)
        j.ctx.session = SimpleNamespace(strict_eligibility=True)
        j.ctx.record.update(featherBag={'itemCount':60, 'items':[{'itemId':691000001}]*(60-feather_free)},
                            itemsBag={'itemCount':item_free})
        return j

    def test_recheck_capacity_after_south_stops_before_east_without_clearing(self, _):
        j = self.strict_guardian(feather_free=13)
        send = j.ctx.send
        def play(route, body):
            if route == trial.SETTLE:
                j.ctx.record['featherBag']['items'].extend([{'itemId':691000001}]*10+[{'itemId':692000001}])
            return send(route, body)
        j.ctx.send = play
        self.assertEqual(run_step(j, 0)['status'], 'confirmed')
        east = run_step(j, 1)
        self.assertEqual((east['status'],east['outcome'],east['pointsSpent']), ('rejected','InsufficientResources',0))
        for label in ('城东','预留 10 格','剩余 2 格','道具背包预留 1 格','剩余 14 格','未入场'):
            self.assertIn(label, east['detail'])
        for index in (1,2,3):
            self.assertEqual(run_step(j, index)['outcome'], 'StateUnverified')
        self.assertEqual([b['mid'] for r,b in j.ctx.calls if r==trial.CREATE], [2034])
        self.assertFalse(any(r.endswith('oneKeyDisassembledFeather') for r,b in j.ctx.calls))

    def test_gate_reserves_and_required_bags_only(self, _):
        for index, feathers, items in ((0,11,0), (1,10,1), (2,5,2), (3,0,3)):
            for key, amount in (('featherBag',feathers),('itemsBag',items)):
                with self.subTest(index=index, key=key):
                    j = self.strict_guardian(feathers,items)
                    j.ctx.record.pop(key)
                    result = run_step(j,index)
                    if not amount:
                        self.assertEqual(result['status'],'confirmed')
                        continue
                    self.assertEqual(result['outcome'],'StateUnverified')
                    self.assertIn('剩余未核实',result['detail'])
                    self.assertFalse(j.ctx.calls)
                    j = self.strict_guardian(feathers-int(key=='featherBag'),items-int(key=='itemsBag'))
                    self.assertEqual(run_step(j,index)['outcome'],'InsufficientResources')
                    self.assertFalse(j.ctx.calls)
            j = self.strict_guardian(feathers,items)
            self.assertEqual(run_step(j,index)['status'],'confirmed')

    def test_only_present_stackable_materials_reduce_reserve(self, _):
        for index, rows, item_free, ok in (
            (1,[dict(id='105000008', count=300)],0,True),
            (1,[dict(id=105000008, count=0)],0,False),
            (2,[dict(id=105300013, count=10)],0,False),
            (2,[dict(id=105000008, count=300)],1,True),
            (2,[dict(id=105000008, count=3),dict(id=105300013,count=8)],0,True),
            (3,[dict(id=105000008, count=300)],2,False)):
            with self.subTest(index=index,rows=rows,item_free=item_free):
                j = self.strict_guardian()
                j.ctx.record['itemsBag'] = dict(itemCount=str(len(rows)+item_free),items=dict(enumerate(rows)))
                self.assertEqual(run_step(j,index)['status'],'confirmed' if ok else 'rejected')
                self.assertEqual(bool(j.ctx.calls),ok)
        for bag in ({'items':[]},{'itemCount':True},{'itemCount':60,'items':None},
                    {'itemCount':60,'items':[None]},{'itemCount':2,'items':[{}]*3},{'itemCount':2049}):
            j=self.strict_guardian()
            j.ctx.record['featherBag']=bag
            self.assertEqual(run_step(j,0)['outcome'],'StateUnverified')
            self.assertFalse(j.ctx.calls)

    def test_strict_eligibility_and_used_gates_precede_bag_checks(self, _):
        j = self.strict_guardian(0,3,spent=(2034,2054,2067))
        for index in range(3):
            self.assertEqual(run_step(j,index)['outcome'],'NoAvailableAttempts')
        self.assertEqual(run_step(j,3)['status'],'confirmed')
        self.assertEqual([b['mid'] for r,b in j.ctx.calls if r==trial.CREATE],[2126])

    def test_stale_snapshot_stops_before_any_gate(self, _):
        for index in range(4):
            j = self.strict_guardian()
            j.ctx.resources['observedAt'] -= 300000
            self.assertEqual(run_step(j,index)['status'],'rejected')
            self.assertFalse(j.ctx.calls)

    def test_success_without_same_save_readback_keeps_rewards_but_forbids_clearing_and_next_gate(self, _):
        for fault in ('missing','switched'):
            j = self.strict_guardian(disassemble=True)
            def refresh():
                if j.ctx.calls:
                    if fault=='missing':return None
                    j.ctx.record['_id']='different'
                return j.ctx.resources
            j.ctx.refresh=refresh
            result=run_step(j,0)
            self.assertEqual(result['status'],'confirmed')
            self.assertTrue(result['rewards'])
            self.assertIn('同一存档',result['detail'])
            self.assertEqual(run_step(j,1)['outcome'],'AlreadyCompleted')
            self.assertEqual(run_step(j,2)['outcome'],'StateUnverified')
            self.assertEqual(sum(route==trial.SETTLE for route,_ in j.ctx.calls),1)
            self.assertFalse(any(r.endswith('oneKeyDisassembledFeather') for r,b in j.ctx.calls))

    def test_west_and_east_explicit_rejections_keep_distinct_status_and_snapshot(self, _):
        from test_special_farming import request
        for route,mid,control,status in ((trial.SETTLE,2054,369413929,'uncertain'),(trial.CREATE,2126,369413931,'rejected')):
            j=self.strict_guardian()
            t=trial.MaterialTrial()
            def deny(r,b):
                if r==route:
                    j.ctx.calls.append((r,b))
                    return {'code':500,'error':'道具背包已满'}
                return j.ctx.send(r,b)
            result=t.begin(request(control,mid,False),deny,j.ctx.resources,record=j.ctx.record,strict=True)
            if result['status']=='entered':
                result=t.settle(result['runId'],deny)
            self.assertEqual((result['error'],result['status']),('BagSpaceInsufficient',status))
            self.assertEqual(result['guardianCapacity']['itemFree'],14)
            self.assertEqual(t.settle(result['runId'],deny),result)
            self.assertEqual(sum(r==route for r,_ in j.ctx.calls),1)

    def test_settlement_failure_reports_only_explicit_bag_rejection_and_blocks_later_steps(self, _):
        for failure, explicit in (({'code':500},False), ({'code':500,'msg':'opaque-private'},False),
                                  ({'code':500,'message':'羽毛背包已满'},True), (None,False)):
            with self.subTest(failure=failure):
                j=self.strict_guardian(disassemble=True)
                send=j.ctx.send
                def reject(route,body):
                    reply=send(route,body)
                    if route==trial.FINISH:return dict(code=501,error='背包已满')
                    if route==trial.SETTLE:
                        if failure is None:raise TimeoutError()
                        return failure
                    return reply
                j.ctx.send=reject
                result=run_step(j,2)
                self.assertEqual(result['status'],'uncertain')
                self.assertIn('城东：结算未确认',result['detail'])
                self.assertIn('未重试',result['detail'])
                self.assertEqual('服务器代码 500' in result['detail'],failure is not None)
                self.assertEqual('背包空间不足' in result['detail'],explicit)
                self.assertNotIn('opaque-private',result['detail'])
                self.assertNotIn('501',result['detail'])
                self.assertEqual(run_step(j,3)['outcome'],'AlreadyCompleted')
                self.assertEqual(run_step(j,4)['outcome'],'StateUnverified')
                self.assertEqual(sum(route==trial.SETTLE for route,_ in j.ctx.calls),1)
                self.assertFalse(any(r.endswith('oneKeyDisassembledFeather') for r,b in j.ctx.calls))

    def test_trial_capacity_snapshot_replay_and_linked_north(self, _):
        from test_special_farming import request
        j=self.strict_guardian(2,14)
        t=trial.MaterialTrial()
        def begin(control,mid):
            return t.begin(request(control,mid,False),j.ctx.send,j.ctx.resources,record=j.ctx.record,strict=True)
        east=begin(369413929,2054)
        self.assertEqual(east['error'],'BagSpaceInsufficient')
        self.assertEqual(east['guardianCapacity'],dict(featherRequired=10,featherFree=2,itemRequired=1,itemFree=14))
        self.assertFalse(j.ctx.calls)
        j.ctx.record['featherBag']['items']=j.ctx.record['featherBag']['items'][:55]
        north=begin(369413930,2067)
        self.assertEqual(north['status'],'entered')
        self.assertEqual(t.settle(north['runId'],j.ctx.send)['status'],'confirmed')
        j.ctx.record['featherBag']['items'].extend([{'itemId':691000001}]*5)
        boss=begin(369413930,2080)
        self.assertEqual(boss['status'],'entered')
        self.assertEqual(boss['guardianCapacity'],north['guardianCapacity'])
        failed=t.settle(boss['runId'],sender(j.ctx.calls,reject=trial.SETTLE))
        self.assertEqual((failed['status'],failed['error']),('uncertain','SettlementRejected'))
        self.assertEqual(t.settle(boss['runId'],j.ctx.send),failed)
        self.assertEqual(t.recovered().settle(boss['runId'],j.ctx.send),failed)
        self.assertEqual(t.settle(east['runId'],j.ctx.send),east)
        self.assertEqual(sum(route==trial.SETTLE for route,_ in j.ctx.calls),2)
        with self.assertRaises(ValueError):
            begin(369413931,2126)

    def test_all_free_normal_clear_north_linked_west_counter_absent(self, _):
        j = self.guardian()
        for (name, _), gate in zip(j.steps, ['城南','城东','城北','城西'], strict=True):
            self.assertIn(gate,name)
        self.assertEqual([run_step(j,i)['status'] for i in range(4)], ['confirmed']*4)
        self.assertEqual([b['mid'] for r,b in j.ctx.calls if r==trial.CREATE], [2034,2054,2067,2080,2126])
        self.assertTrue(all(b['completed']==16777217 for r,b in j.ctx.calls if r==trial.SETTLE))
        self.assertTrue(all(b['costGem']==0 for r,b in j.ctx.calls if r==trial.CREATE))

    def test_spent_gates_never_enter_or_disassemble(self, _):
        j = self.guardian((2034,2054,2067), west=1, disassemble=True)
        for i in range(0,8,2):
            result = run_step(j,i)
            self.assertEqual(result['outcome'],'NoAvailableAttempts')
            self.assertIn(['城南','城东','城北','城西'][i//2],result['detail'])
            self.assertIn('本周' if i==6 else '今日',result['detail'])
            self.assertEqual(run_step(j,i+1)['outcome'],'AlreadyCompleted')
        self.assertFalse(j.ctx.calls)

    def test_new_save_partial_and_prerequisite_detail(self, _):
        j = self.guardian((2034,),level=50)
        results = [run_step(j,i) for i in range(4)]
        self.assertEqual([r['outcome'] for r in results], ['NoAvailableAttempts',None,'NoAvailableAttempts','NoAvailableAttempts'])
        self.assertIn('70',results[2]['detail'])
        self.assertIn('80',results[3]['detail'])
        self.assertEqual([b['mid'] for r,b in j.ctx.calls if r==trial.CREATE],[2054])
        j = self.guardian(west=0)
        j.ctx.record['copyHistory'].pop()
        self.assertIn('不周山',run_step(j,3)['detail'])

    def test_west_observation_is_independent_of_jile(self, _):
        obs = WeeklyObservation('synthetic-record')
        obs.accept({'rid':'other','everyWeekSetting':{'synthetic-record_DungeonTreasure_2127':1}})
        self.assertFalse(obs.west_received.is_set())
        obs.accept({'everyWeekSetting':{'synthetic-record_DungeonTreasure_2127':1}})
        self.assertFalse(obs.received.is_set())
        j = self.guardian()
        record = obs.merge(j.ctx.record,0,target=2127)
        self.assertEqual(weekly_used(record),1)
        self.assertIsNone(weekly_used(record,2173))
        j.ctx.record.update(record)
        self.assertEqual(run_step(j,3)['outcome'],'NoAvailableAttempts')
        self.assertFalse(j.ctx.calls)

    def test_direct_west_entry_checks_weekly_before_create(self, _):
        from test_special_farming import request
        j = self.guardian(west=2)
        result = trial.MaterialTrial().begin(request(369413931,2126,False), j.ctx.send, j.ctx.resources,
                                             record=j.ctx.record)
        self.assertEqual(result['error'],'QuotaExhausted')
        self.assertFalse(j.ctx.calls)

    def test_opaque_feather_receipt_needs_confirmed_same_save_inventory_delta(self, _):
        for mode in ('ok','unknown-bag','different-save','unchanged','extra','replaced','other-grant','wrong-grade'):
            with self.subTest(mode=mode):
                j=self.guardian()
                bag={'itemCount':60,'items':[{'itemId':692000001}]}
                if mode!='unknown-bag':j.ctx.record['featherBag']=bag
                def send(route,body):
                    j.ctx.calls.append((route,body))
                    if route==trial.CREATE:
                        return {'code':200,'drops':{'id':body['mid'],'copyId':7,
                            'newDrops':[{'monsterId':2,'index':'0','feather':{'691000001':['pick']}}]}}
                    if route==trial.SETTLE:
                        if mode=='different-save':j.ctx.record['_id']='other-save'
                        if mode=='replaced':bag['items'].clear()
                        if mode!='unchanged':bag['items'].append({'itemId':691000001})
                        if mode=='extra':bag['items'].append({'itemId':691000001})
                        add={'newFeatherInfo':[{'entityId':'fresh'}]}
                        if mode=='other-grant':add['newSouls']=[{}]
                        if mode=='wrong-grade':add['newFeatherInfo']=[{'itemId':692000001}]
                        return {'code':200,'add':add}
                    return {'code':200}
                j.ctx.send=send
                result=run_step(j,0)
                self.assertEqual(result['status'],'confirmed')
                self.assertEqual([d['quantity'] for d in result['rewards']],[1])
                self.assertEqual(result['unknownRewardParts'],0 if mode=='ok' else 1)
                self.assertIn('同一存档' if mode=='ok' else '背包',result['detail'])
                self.assertEqual(sum(route==trial.SETTLE for route,_ in j.ctx.calls),1)

    def test_auto_disassembly_verifies_the_same_save_and_kept_feathers(self, _):
        for mode in ('normal', 'stale', 'changed', 'capacity', 'other-save', 'no-capacity', 'timeout'):
            with self.subTest(mode=mode):
                j = self.guardian(disassemble=True)
                j.ctx.scene['user']['isPassword']=0
                bag={'itemCount':60, 'items':[{'itemId':691000001}, {'itemId':694000001}]}
                if mode=='no-capacity':del bag['itemCount']
                j.ctx.record['featherBag']=bag
                self.assertEqual(run_step(j,0)['status'],'confirmed')
                def reread():
                    if mode=='timeout':raise TimeoutError()
                    if mode!='stale':bag['items'].pop(0)
                    if mode=='changed':bag['items'].clear()
                    if mode=='other-save':j.ctx.record['_id']='changed'
                    if mode=='capacity':bag['itemCount']=80
                j.ctx.reenter_phase=reread
                result=run_step(j,1)
                sent=[b for r,b in j.ctx.calls if r.endswith('oneKeyDisassembledFeather')]
                if mode=='no-capacity':
                    self.assertEqual((result['status'],sent),('rejected',[]))
                else:
                    self.assertEqual(sent,[{'qualitys':[1,2,3]}])
                    self.assertEqual(result['status'],'confirmed' if mode=='normal' else 'uncertain')
                    if mode!='normal':self.assertIn('勿重复',result['detail'])
                run_step(j,1)
                self.assertEqual(sum(r.endswith('oneKeyDisassembledFeather') for r,b in j.ctx.calls),len(sent))

    def test_guardian_feather_step_uses_verified_account_only_when_opted_in(self, _):
        from types import SimpleNamespace
        for status in ("default","clear","unknown","protected"):
            with self.subTest(status=status):
                job=self.guardian(disassemble=True)
                bag={"items":[dict(itemId=691000001),dict(itemId=694000001)],"itemCount":60}
                job.ctx.record["featherBag"]=bag
                self.assertEqual(run_step(job,0)["status"],"confirmed")
                job.ctx.session=SimpleNamespace(inventory_status=lambda:status)
                job.ctx.reenter_phase=lambda:bag["items"].pop(0)
                result=run_step(job,1)
                sent=[b for r,b in job.ctx.calls if r.endswith("oneKeyDisassembledFeather")]
                if status in ("default","clear"):
                    self.assertEqual(sent,[{"qualitys":[1,2,3]}])
                    self.assertEqual(result["status"],"confirmed")
                    self.assertEqual(bag["items"],[dict(itemId=694000001)])
                else:
                    self.assertEqual(sent,[])
                    self.assertEqual(len(bag["items"]),2)
        self.assertEqual(len(self.guardian(disassemble=False).steps),4)

    def test_auto_disassembly_requires_known_unlocked_unprotected_bag(self, _):
        for lock, protected in [(1,0),(0,2),(0,0)]:
            j = self.guardian(disassemble=True)
            j.ctx.scene['user']['isPassword']=protected
            j.ctx.record['featherBag']={'itemCount':60,'items':[{'itemId':691000001,'lock':lock}]}
            self.assertEqual(run_step(j,0)['status'],'confirmed')
            run_step(j,1)
            sent = [b for r,b in j.ctx.calls if r.endswith('oneKeyDisassembledFeather')]
            self.assertEqual(sent, [] if lock or protected else [{'qualitys':[1,2,3]}])


class DiceTests(unittest.TestCase):
    def test_real_context_save_setting_readback_and_privacy(self):
        from types import SimpleNamespace
        from official_game_backend import OfficialGameSession, ROUTE_SCENE, ROUTE_ENTRY, ROUTE_LEAVE
        from test_daily_operations import request
        session = OfficialGameSession(version_resolver=lambda:596)
        session.account = {'uid':'test'}
        session.identities = {1:'save'}
        session.saves = [dict(rid=1,canEnter=True)]
        settings = '{"luoXuanNodrop":0,"saveData":{"private":42}}'
        calls = []
        def send(route,body):
            nonlocal settings
            if route == ROUTE_SCENE:
                session.connection.record_observation.accept(dict(rid='save',clientStore={'SYS_SET':settings}))
                return dict(code=200,curRecord=dict(_id='save',task={},everyWeekSetting={'save_DungeonTreasure_2173':0}),user={})
            if route not in (ROUTE_ENTRY,ROUTE_LEAVE):
                calls.append(route)
                if route.endswith('saveClientStore'):
                    settings = body['value']
            return dict(code=200)
        session.connection = SimpleNamespace(connected=True,request=send,close=lambda:None)
        self.assertTrue(session.select(1)['resources']['receiveAlchemyMaterials'])
        prep=request('BTN-371303363','action',options=options(allowItems=True,itemLimit=1,receiveAlchemyMaterials=False))
        flow=session.command(prep)['workflow']
        reply=session.command(dict(command='daily-step',workflow=flow['key'],executionId=prep['executionId'],
                                   step=0,runId=str(uuid.uuid4())))
        self.assertEqual(reply['daily']['status'],'confirmed')
        self.assertFalse(reply['session']['resources']['receiveAlchemyMaterials'])
        self.assertNotIn('private',repr(reply))
        self.assertEqual(calls,['scene.playerHandler.saveClientStore','scene.holidayHandler.goGrid'])

    def dice(self, receive):
        j = job('BTN-372052385','action',options=options(count=2,allowItems=True,itemLimit=2,
                                                        receiveAlchemyMaterials=receive))
        j.prepare()
        return j

    def test_pet_arena_partial_store_push_preserves_sys_set_and_save_identity(self):
        observer=RecordObservation('a',2)
        settings='{"luoXuanNodrop":1}'
        lineup=['p2','p3','p1']
        observer.accept({'rid':'a','clientStore':{'petArena':lineup,'unrelated':'private'}})
        observer.accept({'rid':'b','clientStore':{'petArena':['wrong']}})
        observer.accept({'rid':'a','clientStore':{'SYS_SET':settings}})
        rec=observer.merge({'_id':'a'},0,('clientStore',))
        self.assertEqual(rec['clientStore'],{'SYS_SET':settings,'petArena':lineup})
        observer.accept({'rid':'a','clientStore':{'petArena':[]}})
        rec=observer.merge(rec,0,('clientStore',))
        self.assertEqual(rec['clientStore'],{'SYS_SET':settings,'petArena':[]})
        observer.accept({'rid':'a','clientStore':{'petArena':lineup}})
        self.assertNotIn('clientStore',observer.merge({'_id':'b'},0,('clientStore',)))
        self.assertEqual(observer.merge(rec,0)['clientStore'],{'SYS_SET':settings,'petArena':lineup})

    def test_save_bound_push_and_strict_readback(self):
        obs = RecordObservation('a')
        store = {'SYS_SET':'{"luoXuanNodrop":1}', 'other':'private'}
        obs.accept({'rid':'b','clientStore':store})
        self.assertIsNone(runtime.system_settings(obs.merge({'_id':'a'},0)))
        obs.accept({'type':'onSendRecord','message':{'rid':'a','clientStore':store}})
        record = obs.merge({'_id':'a'},0)
        self.assertNotIn('private',repr(record))
        self.assertEqual(runtime.system_settings(record),{'luoXuanNodrop':1})

    def test_explicit_switch_preserves_other_settings_rolls_twice(self):
        for receive in (True, False):
            j = self.dice(receive)
            store = j.ctx.record['clientStore'] = {'SYS_SET':json.dumps({'luoXuanNodrop':int(receive),'saveData':{'x':2}})}
            def reply(route, body):
                if route.endswith('saveClientStore'):
                    store['SYS_SET'] = body['value']
                return {'code':200}
            j.ctx.reply = reply
            for i in range(2):
                self.assertEqual(run_step(j,i)['status'],'confirmed')
            self.assertEqual(j.ctx.calls[0][0],'scene.playerHandler.saveClientStore')
            self.assertEqual(j.ctx.calls[0][1]['key'],'SYS_SET')
            self.assertEqual(json.loads(store['SYS_SET']),{'luoXuanNodrop':int(not receive),'saveData':{'x':2}})
            self.assertEqual(j.ctx.calls[1:], [('scene.holidayHandler.goGrid',{'gridKey':2026})]*2)

    def test_missing_malformed_unverified_or_no_permission_never_rolls(self):
        for raw in [None,'{}','bad','[]','{"luoXuanNodrop":true}','{"luoXuanNodrop":0,"luoXuanNodrop":1}']:
            j = self.dice(True)
            j.ctx.record['clientStore']={'SYS_SET':raw}
            self.assertEqual(run_step(j,0)['outcome'],'StateUnverified')
            self.assertFalse(j.ctx.calls)
        j = self.dice(True)
        j.ctx.record['clientStore']={'SYS_SET':'{"luoXuanNodrop":1}'}
        j.options['allowItems']=False
        self.assertEqual(run_step(j,0)['outcome'],'PermissionRequired')
        self.assertFalse(j.ctx.calls)
        j.options['allowItems']=True
        self.assertEqual(run_step(j,0)['status'],'uncertain')
        self.assertEqual(len(j.ctx.calls),1)

    def test_only_boolean_and_dice_bindings(self):
        for invalid in [0,1,'true',None,{}]:
            with self.assertRaises(ValueError):
                self.dice(invalid)
        with self.assertRaises(ValueError):
            job('RCP-019',options=options(receiveAlchemyMaterials=True))
        j = self.dice(True)
        j.ctx.record['clientStore']={'SYS_SET':'{"luoXuanNodrop":0}'}
        self.assertEqual(run_step(j,0)['status'],'confirmed')
        self.assertEqual(j.ctx.calls,[('scene.holidayHandler.goGrid',{'gridKey':2026})])
