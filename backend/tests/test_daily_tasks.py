import copy,json,sys,unittest,uuid
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent.parent))
from daily_tasks import DailyTasks,FLOWS,rewards
import official_game_backend as b

def request(flow='grid-dice',step=0,execution=None):
    return dict(id=1,command='daily-step',workflow=flow,step=step,executionId=execution or str(uuid.uuid4()),runId=str(uuid.uuid4()))

class DailyTests(unittest.TestCase):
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

    def test_both_liveness_orders_keep_source_difference(self):
        for key,ids in [('liveness-recipe',list(range(1,16))),('liveness-shortcut',list(range(1,16))+[17,16])]:
            calls=[];worker=DailyTasks();execution=str(uuid.uuid4())
            for i in range(len(FLOWS[key]['steps'])):worker.execute(request(key,i,execution),lambda r,p:(calls.append((r,p)) or {'code':200}))
            self.assertEqual([p['id'] for r,p in calls if r.endswith('getLivenessPoint')],ids)
            self.assertEqual([p['id'] for r,p in calls if r.endswith('getReward')],[30,60,90,120,150,450,1050])
            self.assertTrue(all(p['type']==(1 if r.endswith('getReward') and p['id']>300 else 0) for r,p in calls))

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
        self.assertNotIn('buffs',self.record)
        self.assertEqual(len(self.calls),1)
        self.assertFalse(self.worker.uncertain)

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

    def test_active_marker_and_ambiguous_clock_never_send(self):
        for marker,expect in [(-1,'AlreadyCompleted'), ('-1','AlreadyCompleted'),
                              (self.stamp+1,'AlreadyCompleted'), (None,'StateUnverified'), ('bad','StateUnverified')]:
            with self.subTest(marker=marker):
                self.record['buffs']=[dict(buffId=42014,endTime=marker)]
                self.assertEqual(self.send(None)['outcome'],expect)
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
        for reason,outcome in [('活动未开放','NotOpen'),('该礼包已领取','AlreadyCompleted')]:
            self.assertEqual(self.send({'code':500,'msg':reason})['outcome'],outcome)
        self.assertEqual(len(self.calls),2)
