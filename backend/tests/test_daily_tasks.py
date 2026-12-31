import copy,json,sys,unittest,uuid
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent.parent))
from daily_tasks import DailyTasks,FLOWS,rewards
import official_game_backend as b

def request(flow='grid-dice',step=0,execution=None):
    return dict(id=1,command='daily-step',workflow=flow,step=step,executionId=execution or str(uuid.uuid4()),runId=str(uuid.uuid4()))

class DailyTests(unittest.TestCase):
    def test_claim_only_free_dice_read_before_writing_and_no_automatic_roll(self):
        for grid,expected,attempts in (
                (dict(time=0,gridIds=[]),'confirmed',2),
                (dict(time=0,gridIds={'11':0}),'confirmed',2),
                (dict(time=179,gridIds={'11':1}),'NoAvailableAttempts',1),
                (dict(time=1000,gridIds={str(i):1 for i in range(11,17)}),'AlreadyCompleted',1),
                (dict(time=9999,gridIds={'99':1}),'StateUnverified',1)):
            calls=[]
            def send(route,body):
                calls.append((route.split('.')[-1],body))
                return dict(code=200,gridInfo=grid) if len(calls)==1 else dict(code=200,itemId=143200006,itemNum=1)
            r=DailyTasks().execute(request(),send,object())
            self.assertEqual(r.get('outcome',r['status']),expected)
            self.assertEqual(calls,[('getGridActiveInfoNew',dict(gridKey=4399)),('getGridActiveItemNew',dict(isAll=0))][:attempts])

    def test_all_seven_bindings_and_exact_original_payloads(self):
        self.assertEqual(sum(len(f['bindings']) for f in FLOWS.values()),7)
        expected={'time-gift':('scene.playerThirdHandler.timeGift',{'isGem':0}),
          'vip-daily':('scene.vipHandler.getDailyReward',{}),
          'weekend-buff':('scene.playerHandler.rewardGiftByFree',dict(type=19,pNum=1,activeId=451,cdkey='')),
          'grid-dice':('scene.holidayHandler.getGridActiveItemNew',{'isAll':0})}
        for key,(route,body) in expected.items():
            with self.subTest(key=key):
                reply={'code':200}
                if key=='weekend-buff':
                    reply['buffs']=[dict(buffId=i,endTime=7200000) for i in (32014,42014,72014)]
                calls=[];result=DailyTasks().execute(request(key),lambda r,p:(calls.append((r,p)) or reply))
                self.assertEqual(calls,[(route,body)]);self.assertEqual(result['status'],'confirmed')
        self.assertEqual((Path(__file__).resolve().parents[2] / 'backend/daily-workflows.json').read_bytes(),(Path(__file__).resolve().parents[2] / 'src/DreamAssistant.Core/Data/daily-workflows.json').read_bytes())

    def test_both_liveness_orders_cover_all_tasks(self):
        for key,ids in [('liveness-recipe',list(range(1,16))+[17,16]),('liveness-shortcut',list(range(1,16))+[17,16])]:
            calls=[];worker=DailyTasks();execution=str(uuid.uuid4())
            for i in range(len(FLOWS[key]['steps'])):worker.execute(request(key,i,execution),lambda r,p:(calls.append((r,p)) or {'code':200}))
            self.assertEqual([p['id'] for r,p in calls if r.endswith('getLivenessPoint')],ids)
            self.assertEqual([p['id'] for r,p in calls if r.endswith('getReward')],[30,60,90,120,150,450,1050])
            for route, body in calls:
                if route.endswith('getReward'):
                    self.assertEqual(body,dict(id=body['id'],type=int(body['id']>300)))
                else:
                    self.assertEqual(body,dict(id=body['id']))

    def test_duplicate_rpc_and_cached_reply_are_not_mutable(self):
        worker=DailyTasks();r=request();calls=[]
        def send(*args):calls.append(args);return {'code':200,'itemId':102000015,'itemNum':3}
        first=worker.execute(r,send);first['rewards'][0]['quantity']=999
        self.assertEqual(worker.execute(r,send)['rewards'][0]['quantity'],3);self.assertEqual(len(calls),1)
        with self.assertRaises(ValueError):worker.execute({**r,'workflow':'time-gift'},send)

    def test_same_execution_cannot_restart_with_new_request_id(self):
        worker=DailyTasks();r=request();worker.execute(r,lambda *_:{'code':200})
        with self.assertRaises(ValueError):worker.execute({**r,'runId':str(uuid.uuid4())},lambda *_:self.fail('replayed'))

    def test_unknown_reply_stops_and_caches_without_replay(self):
        for raw in [None,{}, {'code':True},{'code':'200'},{'code':-1}]:
            worker=DailyTasks();r=request();calls=[]
            self.assertEqual(worker.execute(r,lambda *args:(calls.append(args) or raw))['status'],'uncertain')
            self.assertEqual(worker.execute(r,lambda *_:self.fail('replay'))['status'],'uncertain')
            with self.assertRaises(ValueError):worker.execute(request('vip-daily'),lambda *_:self.fail('continued'))
            self.assertEqual(len(calls),1)

    def test_lost_response_stays_uncertain(self):
        worker=DailyTasks();r=request()
        def lost(*_):raise TimeoutError()
        self.assertEqual(worker.execute(r,lost)['status'],'uncertain')
        self.assertEqual(worker.execute(r,lambda *_:self.fail('replayed'))['status'],'uncertain')

    def test_explicit_rejection_can_continue_but_is_not_success(self):
        worker=DailyTasks();eid=str(uuid.uuid4());raw={'code':500,'error':'private server text','items':[{'id':1,'count':999}]}
        result=worker.execute(request('liveness-recipe',0,eid),lambda *_:raw)
        self.assertEqual(result['status'],'rejected');self.assertEqual(result['code'],500);self.assertIsNone(result['rewards']);self.assertNotIn('error',result)
        self.assertEqual(worker.execute(request('liveness-recipe',1,eid),lambda *_:{'code':200})['status'],'confirmed')

    def test_order_and_arbitrary_route_or_payment_fields_rejected_before_send(self):
        for changed in [dict(step=1),dict(step=True),dict(workflow='unknown'),dict(route='scene.any'),dict(body={}),dict(allowPointCurrency=True),dict(runId='invalid')]:
            with self.assertRaises((ValueError,TypeError)):DailyTasks().execute({**request(),**changed},lambda *_:self.fail('sent'))

    def test_reward_projection_known_unknown_and_final_totals(self):
        self.assertEqual(rewards({'itemId':102000015,'itemNum':2},'dice')[0]['quantity'],2)
        rows=rewards({'items':[{'id':102000015,'count':2},{'id':102000015,'count':3}],'gem':999,'totalSpirit':12345},'reward')
        self.assertEqual(rows[0]['quantity'],5)
        self.assertEqual(rewards({'items':[]},'reward'),[])
        for raw in [{},{'items':None},{'items':[{'id':1,'count':True}]},{'items':[{'id':1,'count':10001}]}]:self.assertIsNone(rewards(raw,'reward'))
        self.assertEqual(rewards({'items':[],'addItems':[{'id':1,'count':100}]},'reward')[0]['quantity'],100)
        self.assertEqual(rewards({'items':[],'equips':[{'id':1}]},'reward')[0]['quantity'],1)

    def test_mixed_grant_fields_count_once_in_both_chests_gifts_and_dice(self):
        item=dict(id=110000001,count=1)
        for key in ('time-gift','vip-daily','grid-dice','liveness-recipe','liveness-shortcut'):
            worker=DailyTasks()
            eid=str(uuid.uuid4())
            step=17 if key.startswith('liveness-') else 0
            for n in range(step):
                worker.execute(request(key,n,eid),lambda *_:dict(code=200))
            receipt=dict(code=200,items=[item],give=[dict(id='110000001',count='1')],
                         addItems=[dict(item=item)],addItem=item,itemId=110000001,itemNum=1,
                         equips=None,shows=[item],newItem=[dict(id=110000001,count=51)])
            req=request(key,step,eid)
            result=worker.execute(req,lambda *_:receipt)
            self.assertEqual(result['status'],'confirmed')
            self.assertEqual([(r['itemId'],r['quantity']) for r in result['rewards']],[(110000001,1)])
            self.assertFalse(result.get('partialDropDetails'))
            self.assertEqual(worker.execute(req,lambda *_:self.fail('replay')),result)

    def test_unknown_optional_empty_and_bad_reward_fields_are_distinct(self):
        for fields,known in (({},False),(dict(items=None),False),(dict(items={}),False),
                             (dict(items=[]),True),(dict(items=[],equips=None),True),
                             (dict(items=None,equips=[]),True),(dict(items=[None]),False),
                             (dict(newItem=[dict(id=1,count=200)]),False)):
            events=[]
            worker=DailyTasks(lambda event,**kw:events.append((event,kw)))
            result=worker.execute(request('time-gift'),lambda *_:dict(code=200,**fields))
            self.assertEqual(result['rewards'],[] if known else None)
            self.assertEqual(any(e=='DailyGrantReview' for e,_ in events),not known)

    def test_diagnostics_keep_causes_and_discard_raw_fields(self):
        events=[]
        worker=DailyTasks(lambda event,**kw:events.append((event,kw)))
        raw=dict(code=200,items=[dict(id=110000001,count=1)],privateKey=[dict(secret='do-not-log')],
                 shows=[dict(id=110000001,count=2)])
        result=worker.execute(request('vip-daily'),lambda *_:raw)
        self.assertEqual(result['unknownRewardParts'],1)
        self.assertIn('不一致',result['detail'])
        self.assertEqual({kw['reason'] for e,kw in events if e=='DailyGrantReview'},
                         {'display-mismatch','unknown-structure'})
        for token in ('privateKey','do-not-log'):
            self.assertNotIn(token,json.dumps([result,events]))

    def test_fixed_route_allowlist_and_actual_codec(self):
        client,_=b.load_schemas();codec=b.RequestCodec(client)
        for flow in FLOWS.values():
            for step in flow['steps']:
                self.assertIn(step['route'],b.ALLOWED_ROUTES)
                encoded=codec.encode_body(step['route'],step['body'])
                if step['route'] not in client: self.assertEqual(json.loads(encoded),step['body'])
        self.assertNotIn('scene.playerHandler.buyItem',b.ALLOWED_ROUTES)
        self.assertIn('scene.playerFourthHandler.petTrainReward',b.ALLOWED_ROUTES)
        self.assertIn('scene.copyHandler.getGuCangRewards',b.ALLOWED_ROUTES)

    def test_session_guards_selected_save_and_active_dungeon(self):
        session=b.OfficialGameSession()
        with self.assertRaises(b.BackendError):session.command(request())
        session.material_trial.status='entered'
        with self.assertRaises(b.BackendError):session.command(request())
        session.daily_tasks.uncertain=True
        with self.assertRaises(b.BackendError):session.command({'command':'material-begin'})
        session.disconnect();self.assertFalse(session.daily_tasks.uncertain)

    def test_bound_cache_limits_and_no_raw_identity_output(self):
        worker=DailyTasks();r=request();raw={'code':200,'items':[],'token':'secret','user':{'uid':123}}
        result=worker.execute(r,lambda *_:raw)
        self.assertEqual(set(result),{'runId','workflow','step','status','code','rewards'})
        self.assertNotIn('secret',json.dumps(result))

    def test_many_batches_keep_only_recent_details_and_never_reissue_expired_runs(self):
        worker=DailyTasks()
        first=request()
        sent=[]
        send=lambda *_: sent.append(1) or {'code':200}
        worker.execute(first,send)
        for i in range(10001):
            last=request()
            worker.execute(last,send)
        self.assertEqual((len(worker.cache),len(worker.expired),worker.uncertain),(10000,2,False))
        self.assertEqual(worker.execute(last,send)['status'],'confirmed')
        for old in (first,request(execution=first['executionId']),request()|{'runId':first['runId']}):
            with self.assertRaises(ValueError):worker.execute(old,send)
        self.assertEqual(len(sent),10002)

    def test_session_history_limit_is_distinct_from_unknown_outcome(self):
        from unittest.mock import patch
        from daily_tasks import SessionHistoryFull
        worker=DailyTasks()
        with patch('daily_tasks.MAX_IDENTITIES',1):
            r=request()
            worker.execute(r,lambda *_:{'code':200})
            with self.assertRaises(SessionHistoryFull):worker.execute(request(),lambda *_:self.fail('sent'))
            self.assertFalse(worker.uncertain)
            self.assertEqual(worker.execute(r,lambda *_:self.fail('resent'))['status'],'confirmed')
            worker.uncertain=True
            with self.assertRaisesRegex(ValueError,'unconfirmed'):worker.execute(request(),lambda *_:self.fail('sent'))


class WeekendBuffTests(unittest.TestCase):
    def setUp(self):
        from activity_calendar import CHINA
        from types import SimpleNamespace
        from datetime import datetime
        from unittest.mock import patch
        self.now = datetime(2026,12,27,1,17,tzinfo=CHINA)
        self.stamp = int(self.now.timestamp()*1000)
        self.record = {'_id':'fixture', 'time':self.stamp}
        self.windows = {'weekend-buff':('周末双倍', datetime(2016,3,18,7,tzinfo=CHINA),
                                        datetime(2099,3,18,23,tzinfo=CHINA),frozenset((0,5,6)))}
        self.worker = DailyTasks()
        self.session = SimpleNamespace(selected=0, identities={0:'fixture'}, daily_scene={'curRecord':self.record},
            activity_windows=self.windows, daily_tasks=self.worker, resources={'rid':0, 'observedAt':self.stamp})
        self.calls = []
        self.clock = patch('daily_runtime.datetime', wraps=datetime).start()
        self.clock.now.return_value = self.now
        self.addCleanup(patch.stopall)

    def send(self, reply):
        def receive(route, body):
            self.calls.append((route, body))
            return reply
        return self.worker.execute(request('weekend-buff'),receive,self.session)

    def test_remaining_milliseconds_not_an_epoch_and_dual_identifiers(self):
        from daily_status import weekend, weekend_effects
        from datetime import timedelta
        self.record['buffs']=[{'buffId':'32014','endTime':'7200000'}, {'buffId':9900131,'endTime':7200000},
                              {'buffId':9900141,'configId':42014,'endTime':7200000},
                              {'buffId':72014,'endTime':7200000}]
        self.assertEqual(weekend_effects(self.record,self.now), (('掉宝率','灵魂','经验'),False))
        self.assertEqual(weekend(self.record,self.now+timedelta(minutes=119),self.windows)['state'],'active')
        self.assertEqual(weekend(self.record,self.now+timedelta(minutes=120),self.windows)['state'],'unknown')
        result=self.send(None)
        self.assertEqual((result['status'],result['code'],result['outcome']),('rejected',0,'AlreadyCompleted'))
        self.assertIn('未重复领取',result['detail'])
        self.assertFalse(self.calls)

    def test_weekend_refresh_uses_earliest_remaining_effect_and_stops_after_expiry(self):
        from datetime import timedelta
        from daily_status import weekend
        self.record['buffs'] = [dict(buffId=32014, endTime=7_200_000),
                                dict(buffId=9900141, endTime=self.stamp+7_100_000),
                                dict(buffId=72014, endTime=7_200_000),
                                dict(buffId=999, endTime=1)]
        def at(ms):
            return weekend(self.record, self.now + timedelta(milliseconds=ms), self.windows)
        self.assertEqual(at(0)['refreshAfterMs'], 7_100_000)
        self.assertEqual(at(7_099_999)['refreshAfterMs'], 1)
        partial = at(7_100_000)
        self.assertTrue(partial['claimBlocked'])
        self.assertEqual(partial['refreshAfterMs'], 100_000)
        expired = at(7_200_000)
        self.assertEqual(expired['badge'], '加成已过期')
        self.assertNotIn('refreshAfterMs', expired)
        self.assertFalse(expired['completed'])
        self.assertFalse(self.calls)

    def test_weekend_permanent_or_ambiguous_times_do_not_invent_a_new_duration(self):
        from daily_status import weekend
        self.record['buffs'] = [dict(buffId=i,endTime=-1) for i in (32014,42014,72014)]
        self.assertNotIn('refreshAfterMs', weekend(self.record,self.now,self.windows))
        self.record['buffs'][0]['endTime'] = True
        view = weekend(self.record,self.now,self.windows)
        self.assertTrue(view['claimBlocked'])
        self.assertNotIn('refreshAfterMs', view)
        self.record['buffs'][0]['endTime'] = self.stamp + 86_400_000
        self.assertEqual(weekend(self.record,self.now,self.windows)['refreshAfterMs'], 7_200_000)

    def test_unambiguous_receipt_and_fresh_observation_prevent_repeat(self):
        from daily_status import weekend, weekend_observed_at
        from daily_runtime import Context
        from datetime import timedelta
        self.record['time']=self.stamp-300000
        self.session.connection=type('Clock',(),{'request':lambda _,route,body:dict(code=200,time=self.stamp)})()
        self.assertEqual(self.send({'code':200,'buffs':[dict(buffId=i,endTime=60000)
                              for i in (32014,42014,72014)]})['status'],'confirmed')
        stamp=weekend_observed_at(Context(self.session))
        self.assertEqual(stamp,self.stamp)
        self.assertEqual(weekend(self.record,self.now+timedelta(seconds=55),self.windows,stamp)['state'],'active')
        self.assertEqual(self.send(None)['outcome'],'AlreadyCompleted')
        self.assertEqual(len(self.calls),1)

    def test_unknown_500_stays_rejected_and_is_not_automatically_retried(self):
        result=self.send({'code':500,'error':'synthetic-private-error'})
        self.assertEqual((result['status'],result['code'],result['outcome']),('rejected',500,'ConditionNotMet'))
        self.assertNotIn('synthetic-private-error',str(result))
        self.assertIn('周末双倍领取被拒（代码 500）', result['detail'])
        self.assertIn('未能识别的提示', result['detail'])
        self.assertIn('未重试', result['detail'])
        self.assertNotIn('buffs',self.record)
        self.assertEqual(len(self.calls),1)
        self.assertFalse(self.worker.uncertain)

    def test_weekend_no_explanation_is_distinct_from_redacted_unrecognized_text(self):
        result = self.send({'code':500})
        self.assertIn('未说明拒绝原因',result['detail'])
        self.assertEqual((result['status'],len(self.calls)),('rejected',1))

    def test_weekend_cannot_infer_success_from_empty_or_conflicting_replies(self):
        for extra in ({},{'buffs':[]},{'buffs':[dict(buffId=999,endTime=-1)]},
                      {'buffs':[dict(buffId=72014,endTime=0)]},
                      {'buffs':[dict(buffId=32014,endTime=self.stamp-1)]},
                      {'buffs':[dict(buffId=9900131,configId=42014,endTime=60000)]},
                      {'buffs':[dict(buffId=32014,endTime=True)]},
                      {'buffs':[dict(buffId=32014,endTime=50000)],'consume':[1]}):
            with self.subTest(extra=extra):
                self.worker=DailyTasks()
                self.calls.clear()
                result=self.send(dict(code=200,**extra))
                self.assertEqual((result['status'],result['code'],result['rewards']),('uncertain',None,None))
                self.assertTrue(self.worker.uncertain)
                self.assertEqual(len(self.calls),1)

    def test_partial_markers_do_not_mean_completed_and_never_send(self):
        from daily_status import weekend
        for marker in (-1, '-1', self.stamp+1, None, 'bad'):
            with self.subTest(marker=marker):
                self.record['buffs']=[dict(buffId=42014,endTime=marker)]
                view=weekend(self.record,self.now,self.windows)
                self.assertEqual((view['state'],view['completed'],view['claimBlocked']),('unknown',False,True))
                result=self.send(None)
                self.assertEqual((result['status'],result['code'],result['outcome']),('rejected',0,'StateUnverified'))
                self.assertIn('未提交',result['detail'])
                self.assertIn('掉宝率',result['detail'])
                self.assertFalse(self.worker.uncertain)
        self.assertFalse(self.calls)

    def test_each_incomplete_combination_is_blocked_on_read_preflight_and_receipt(self):
        from daily_status import weekend
        from itertools import combinations
        components={9900131:'掉宝率',9900141:'灵魂',9900151:'经验'}
        for n in (1,2):
            for subset in combinations(components,n):
                with self.subTest(effects=subset):
                    buffs=[dict(buffId=k,endTime=7200000) for k in subset]
                    self.record['buffs']=buffs
                    view=weekend(self.record,self.now,self.windows)
                    self.assertEqual((view['state'],view['badge'],view['completed'],view['claimBlocked']),
                                     ('unknown','部分加成生效',False,True))
                    for name in components.values():
                        self.assertIn(name, view['detail'])
                    self.calls.clear()
                    self.worker=DailyTasks()
                    self.assertEqual(self.send(None)['outcome'],'StateUnverified')
                    self.assertFalse(self.calls)
                    self.record['buffs']=[]
                    result=self.send(dict(code=200,buffs=buffs))
                    self.assertEqual((result['status'],result['code'],result['outcome']),('uncertain',None,'StateUnverified'))
                    self.assertIn('未核实',result['detail'])
                    self.assertEqual(self.record['buffs'],[])
                    self.assertTrue(self.worker.uncertain)
                    self.assertEqual(len(self.calls),1)

    def test_expired_effects_and_missing_markers_allow_one_manual_attempt(self):
        from daily_status import weekend
        for buffs in ([],[dict(buffId=32014,endTime=0),dict(buffId=72014,endTime=self.stamp-1)]):
            with self.subTest(buffs=buffs):
                self.record['buffs']=buffs
                view=weekend(self.record,self.now,self.windows)
                self.assertNotIn('claimBlocked',view)
                self.assertEqual(view['state'],'unknown')
                self.assertEqual(view['badge'],'加成已过期' if buffs else '状态未核实')
                self.calls.clear()
                expired=copy.deepcopy(buffs)
                self.assertEqual(self.send({'code':500})['status'],'rejected')
                self.assertEqual(self.record['buffs'],expired)
                self.assertEqual(len(self.calls),1)

    def test_mixed_expiry_duplicates_bad_times_and_conflicting_markers(self):
        from daily_status import weekend
        full=[dict(buffId=k,endTime=7200000) for k in (32014,42014,72014)]
        for items in ([full[0]]*3,full[:2]+[dict(buffId=72014,endTime=0)],
                      full+[dict(buffId=32014,configId=42014,endTime=7200000)],
                      full+[dict(buffId=72014,endTime=True)], [None], None):
            with self.subTest(items=items):
                self.record['buffs']=items
                view=weekend(self.record,self.now,self.windows)
                self.assertFalse(view['completed'])
                self.assertTrue(view['claimBlocked'])
                self.assertEqual(self.send(None)['outcome'],'StateUnverified')
        self.assertFalse(self.calls)
        self.record['buffs']=[dict(configId=k,endTime=-1) for k in (32014,42014,72014)]
        self.assertTrue(weekend(self.record,self.now,self.windows)['completed'])
        self.assertEqual(self.send(None)['outcome'],'AlreadyCompleted')
        self.assertFalse(self.calls)

    def test_malformed_or_lost_receipt_remains_uncertain_without_duplication(self):
        for reply in (None,{},dict(code=True),dict(code='200')):
            self.worker=DailyTasks()
            self.calls.clear()
            result=self.send(reply)
            self.assertEqual((result['status'],result['code'],result['outcome']),('uncertain',None,'StateUnverified'))
            self.assertIn('领取回执',result['detail'])
            self.assertEqual(len(self.calls),1)
            with self.assertRaises(ValueError):
                self.send(None)
            self.assertEqual(len(self.calls),1)

    def test_unverified_schedule_and_bad_record_time_are_distinct(self):
        from daily_status import weekend
        self.session.activity_windows={}
        view=weekend(self.record,self.now,{})
        self.assertTrue(view['claimBlocked'])
        self.assertIn('档期',self.send(None)['detail'])
        self.session.activity_windows=self.windows
        self.record['buffs']=[dict(buffId=k,endTime=7200000) for k in (32014,42014,72014)]
        self.session.daily_scene['_weekendBuffObservedAt']=1234
        result=self.send(None)
        self.assertEqual(result['outcome'],'StateUnverified')
        self.assertIn('剩余时间',result['detail'])
        self.assertFalse(self.calls)

    def test_manual_checks_respect_beijing_weekday_and_scene_scope(self):
        from daily_status import weekend
        from datetime import timedelta,timezone
        for delta in (1,2,3,4):
            now=self.now+timedelta(days=delta)
            self.clock.now.return_value=now
            self.record['time']=int(now.timestamp()*1000)
            self.assertEqual(self.send(None)['outcome'],'NotOpen')
            self.assertEqual(weekend(self.record,now.astimezone(timezone.utc),self.windows)['state'],'closed')
        self.session.identities={0:'wrong'}
        self.assertEqual(self.send(None)['outcome'],'StateUnverified')
        self.assertFalse(self.calls)

    def test_stale_clock_failure_is_not_an_uncertain_write(self):
        self.record['time']=0
        def broken(*args):
            raise b.BackendError('Disconnected')
        self.session.connection=type('Clock',(),{'request':broken})()
        result=self.send(None)
        self.assertEqual((result['status'],result['code'],result['outcome']),('rejected',0,'StateUnverified'))
        self.assertFalse(self.calls)
        self.assertFalse(self.worker.uncertain)

    def test_real_server_hint_distinct_from_generic_rejection(self):
        for reason,outcome,detail in [('活动未开放','NotOpen','未开放'),('该礼包已领取','StateUnverified','已领取')]:
            result=self.send({'code':500,'msg':reason})
            self.assertEqual((result['outcome'],result['status'],result['code']),(outcome,'rejected',500))
            self.assertIn(detail,result['detail'])
        self.assertEqual(len(self.calls),2)
