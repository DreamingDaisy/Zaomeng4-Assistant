import copy,json,sys,time,unittest,uuid
from datetime import datetime, timedelta
from pathlib import Path
from unittest.mock import patch
sys.path.insert(0,str(Path(__file__).resolve().parent.parent))
import daily_runtime as d
from daily_tasks import DailyTasks
from daily_operations import build,maze,spend,secret,time_reset
from daily_quests import overview,complete
from daily_survival import best_answers,QUESTIONS,transition
from daily_eliminate import best_swap
import official_game_backend as backend

def options(**updates):
    return dict(count=1,challengeCountMode='fixed',day=0,answerMode='optimal',answers=[1]*10,allowItems=False,itemLimit=0,allowSouls=False,soulBudget=0,allowContribution=False,contributionBudget=0,allowCooldownPurchase=False,disassembleFeathers=False,upgradeDifficulty=False,petTeam=['']*3,taskAction='complete')|updates
def settings(**updates):return dict(doNotClear=True,allowPointCurrency=False,pointBudget=0,settlementDelayMs=1,betweenRoundsMs=0,reserveStamina=0)|updates
def request(identity='RCP-001',kind='daily',**updates):
    spec=d.DEFINITIONS[kind,identity]
    return dict(command='daily-prepare',executionId=str(uuid.uuid4()),kind=kind,definitionId=identity,values={f['key']:f['initialValue'] for f in spec['fields'] if f['key']!='enabled'},options=options(),settings=settings())|updates
class Context:
    def __init__(self):
        self.calls=[];self.resources={'observedAt':int(time.time()*1000),'values':{'souls':2_000_000_000,'points':1000,'stamina':600},'quotas':[]}
        self.scene={'curRecord':{'_id':'synthetic-record','p1':{'level':120},'task':{'curTasks':[],'oldTasks':[{'taskId':1}],'dailyTasks':[]},'petList':{'pets':[{'entityId':f'pet-{n};斗宠{n}','level':30} for n in range(1,4)]}},'user':{'vipLevel':0,'arenaChallengeNum':2,'petArenaChallengeNum':2}}
        self.record=self.scene['curRecord'];self.reply=lambda r,b:{'code':200}
    def refresh(self):return self.resources
    def reenter_phase(self):return self.refresh()
    def send(self,r,b):self.calls.append((r,copy.deepcopy(b)));return self.reply(r,b)
    def query(self,r,b):
        reply=self.send(r,b)
        if reply.get('code')!=200:raise d.Condition(code=reply.get('code',0))
        return reply
    def current_points(self):return self.resources['values']['points']
def job(identity='RCP-001',kind='daily',ctx=None,**changes):
    r=request(identity,kind,**changes);spec,values,opts,sett,eid=d.validate_request(r)
    return d.Job(spec,values,opts,sett,ctx or Context(),eid)

class DailyOperationsTests(unittest.TestCase):
    def test_time_reset_uses_server_weekday_even_during_holidays(self):
        from activity_calendar import CHINA
        for monday in (datetime(2026,7,6,12,tzinfo=CHINA), datetime(2026,12,21,12,tzinfo=CHINA)):
            for offset in range(7):
                now = monday + timedelta(days=offset)
                with self.subTest(date=now.date()), patch('daily_operations.fresh_game_time', return_value=now) as clock:
                    j = job('BTN-372506524', 'action')
                    j.ctx.reply = lambda r,b: (dict(code=200,timeGift=dict(returnTimeList=[]))
                        if r.endswith('getTimeGiftInfo') else dict(code=200,id=19,returnTimeList=[19]))
                    j.prepare()
                    result = j.execute(0, str(uuid.uuid4()))
                    clock.assert_called_once_with(j.ctx)
                    if offset >= 4:
                        self.assertEqual(result['status'], 'confirmed')
                        self.assertEqual(j.ctx.calls, [('scene.playerThirdHandler.getTimeGiftInfo', {}), ('scene.playerThirdHandler.returnTime', {'id':19})])
                    else:
                        self.assertEqual(result['outcome'], 'NotOpen')
                        self.assertIn('每周五、周六、周日', result['detail'])
                        self.assertEqual(j.ctx.calls, [])

    def test_time_reset_requires_verified_clock(self):
        j = job('BTN-372506524', 'action')
        with self.assertRaises(d.Condition) as caught:
            time_reset(j)
        self.assertEqual(caught.exception.outcome, 'StateUnverified')
        self.assertEqual(j.ctx.calls, [])

    def test_all_original_selector_combinations_use_audited_paths(self):
        import json
        from pathlib import Path
        ROHAN_MAPS=json.loads((Path(__file__).resolve().parents[1]/"rohan-execution-maps.json").read_text(encoding="utf8"))
        for row in d.DATA['cases']:
            with self.subTest(case=(row['definitionId'],row['target'],row['mode'])):
                j=job(row['definitionId']);j.values.update(target=row['target'])
                if 'mode' in j.values:j.values['mode']=row['mode']
                j.values['count']=2
                calls=[];j.battle=lambda phases,entrance=0:calls.append((phases,entrance))
                j.prepare()
                for n in range(len(j.steps)):j.execute(n,str(uuid.uuid4()))
                expected=[(b['phases'],b['entranceId']) for b in row['battles'] for _ in range(2 if b['countFromField'] else b['count'])]
                if row['definitionId']=='RCP-020':
                    actual=6002+row['target']+100*row['mode']
                    if not any(m['mapId']==actual for m in ROHAN_MAPS):
                        expected=[]
                self.assertEqual(calls,expected)
                if not expected:self.assertEqual(j.execute(0,str(uuid.uuid4()))['outcome'],'SelectionUnavailable')

    def test_glacier_four_phases_obey_user_count_instead_of_third_map_id(self):
        routes=[[2001,2004,2005,2006],[2026,2028,2031,2032],[2044,2045,2047,2048]]
        for target in range(4):
            for repeats in (1,3):
                j=job('RCP-021');j.values.update(target=target,count=repeats)
                calls=[]
                j.battle=lambda phases,entrance:calls.append(phases)
                j.prepare()
                expected=routes if target==3 else [routes[target]]
                self.assertEqual(len(j.steps),len(expected)*repeats)
                for index in range(len(j.steps)):j.execute(index,str(uuid.uuid4()))
                self.assertEqual(calls,[route for route in expected for _ in range(repeats)])

    def test_invalid_fixed_count_and_oversized_expansion_stop_before_first_step(self):
        j=job('RCP-021');j.values.update(target=3,count=3334)
        with self.assertRaises(d.Condition):j.prepare()
        self.assertEqual(j.steps,[])
        with patch.dict(d.CASES,{('RCP-021',0,0):[dict(countFromField=False,count=2005)]}):
            j=job('RCP-021');j.values.update(target=0,count=1)
            with self.assertRaises(d.Condition):j.prepare()
            self.assertEqual(j.steps,[])

    def test_nightmare_choices_match_independent_phase_and_cost_catalog(self):
        maps=json.loads(Path(d.__file__).with_name("nightmare-execution-maps.json").read_text(encoding="utf8"))
        entrances={r['name']:r for r in maps if not r['continuation']}
        choices=next(f['options'] for f in d.DEFINITIONS['daily','RCP-032']['fields'] if f['key']=='target')
        self.assertEqual(len(choices),35)
        for option in choices:
            name='噩梦'+option['text'].strip().replace('钟暑','钟晷')
            expected=entrances[name]
            routes=d.CASES['RCP-032',option['index'],0]
            self.assertEqual(len(routes),1)
            self.assertEqual(routes[0]['phases'],expected['phases'])
            self.assertTrue(routes[0]['countFromField'])
        self.assertEqual(entrances['噩梦夙夜径']['staminaCost'],60)
        j=job('RCP-032');j.values.update(target=6,count=3)
        j.prepare()
        self.assertEqual(len(j.steps),3)
        self.assertTrue(all('噩梦夙夜径' in name for name,_ in j.steps))

    def test_every_registered_operation_builds_or_returns_a_named_condition(self):
        for kind,identity in d.DEFINITIONS:
            with self.subTest(identity=identity):
                r=request(identity,kind)
                if kind=='quest':r['values']={'taskId':0}
                spec,values,opts,sett,eid=d.validate_request(r);j=d.Job(spec,values,opts,sett,Context(),eid)
                try:j.prepare()
                except d.Condition:pass
                self.assertTrue(all(len(n)<=96 for n,_ in j.steps))
        self.assertEqual(len(d.DEFINITIONS),89)
        self.assertEqual((Path(__file__).resolve().parents[2] / 'backend/daily-operations.json').read_bytes(),(Path(__file__).resolve().parents[2] / 'src/DreamAssistant.Core/Data/daily-operations.json').read_bytes())

    def test_v596_main_quest_continuation_and_updated_catalog(self):
        tables = Path(__file__).resolve().parent.parent
        def load(name):
            return json.loads((tables / ('daily-config-'+name+'.json')).read_text(encoding='utf8'))
        main = {q['id']:q for q in load('tasktype') if q['taskClass']=='0'}
        self.assertEqual(main['65']['nextTaskId'], '66')
        self.assertEqual((main['66']['preTaskId'],main['66']['targetId']),('65','1053'))
        common=load('common')[0]
        self.assertEqual((common['levelMax'],common['skillLevelMax']),('140','31'))
        self.assertEqual(common['featherResolveQuality'],'1;2;3;4')
        self.assertIn('31级',next(row for row in load('learnskill') if row['id']=='22')['describe'])

    def test_permission_budgets_block_before_mutation(self):
        for identity in ['BTN-370062325','BTN-371303363']:
            j=job(identity,'action');j.prepare();result=j.execute(0,str(uuid.uuid4()))
            self.assertEqual(result['outcome'],'PermissionRequired');self.assertEqual(j.ctx.calls,[])
        j=job('BTN-370062325','action',options=options(count=2,allowItems=True,itemLimit=1));j.prepare()
        self.assertEqual(j.execute(0,str(uuid.uuid4()))['status'],'confirmed')
        self.assertEqual(j.execute(1,str(uuid.uuid4()))['outcome'],'PermissionRequired')
        self.assertEqual(len(j.ctx.calls),1)

    def test_spirit_purchase_auto_allows_old_flags_but_checks_real_balance(self):
        c=Context();c.resources['values']['souls']=1_000_000_000;c.reply=lambda *_:{'code':200,'spirit':c.resources['values']['souls']-5_000_000,'goodsId':45,'goodsNum':1}
        j=job('BTN-371240294','action',c,options=options(count=201,allowSouls=False,soulBudget=0));j.prepare()
        results=[j.execute(n,str(uuid.uuid4())) for n in range(201)]
        self.assertTrue(all(r['status']=='confirmed' for r in results[:200]));self.assertEqual(results[200]['outcome'],'InsufficientResources')
        self.assertEqual(len(c.calls),200);self.assertEqual(sum(r['costs'][0]['amount'] for r in results[:200]),1_000_000_000)
        self.assertEqual(sum(r['rewards'][0]['quantity'] for r in results[:200]),200)

    def _maze_fixture(self, info=None, *, souls=30000, prize=None, failure=None, shortcut=False):
        from activity_calendar import CHINA
        from types import SimpleNamespace
        ctx=Context()
        ctx.now=datetime(2026,12,26,12,0,tzinfo=CHINA)
        ctx.session=SimpleNamespace(activity_windows={
            'maze':('迷宫寻宝',ctx.now-timedelta(days=1),datetime(2027,1,6,23,59,59,tzinfo=CHINA),range(7))})
        ctx.record['time']=int(ctx.now.timestamp()*1000)
        ctx.resources['values']['souls']=souls
        board={'openNum':[], 'itemId':0} if info is None else info
        ctx.record['treasureInfo']=board
        def reply(route,body):
            if route.endswith('cancelTreasuresCd'):
                if failure=='timeout':raise TimeoutError()
                if failure!='still-cooling':
                    board.pop('cdTime',None)
                    board['nextTime']=0
                if failure!='no-debit':
                    ctx.resources['values']['souls']-=10000
                if failure=='wrong-slot':
                    ctx.record['_id']='other'
                if failure=='changed-board':
                    board['openNum'].append(8)
                if failure=='wrong-receipt':
                    return {'code':200,'spirit':ctx.resources['values']['souls']-100}
                if failure=='explicit':
                    return {'code':200,'spirit':ctx.resources['values']['souls']}
                return {'code':200}
            self.assertTrue(route.endswith('getTreasures'))
            n=body['openNum']
            if failure=='rejected' or (failure=='post-cancel' and n==2):
                return {'code':500,'error':'拒绝'}
            if failure=='empty':return {'code':200}
            if failure=='other':return {'code':200,'openNum':[8],'itemId':0}
            if failure=='bad-prize':return {'code':200,'itemId':123}
            board['openNum'].append(n)
            board['cdTime']=0 if failure=='no-cooldown' else 5000
            board['itemId']=197100003 if n==prize else 0
            return {'code':200,**copy.deepcopy(board)}
        ctx.reply=reply
        j=job('BTN-370062318','action',ctx) if shortcut else job('RCP-009',ctx=ctx)
        j.prepare()
        return j

    def _maze_step(self,j,n):
        with patch('activity_calendar.datetime',wraps=datetime) as cal, patch('daily_runtime.datetime',wraps=datetime) as dt:
            cal.now.return_value=dt.now.return_value=j.ctx.now
            return j.execute(n-1,str(uuid.uuid4()))

    def test_maze_three_positions_charge_only_verified_cooldowns(self):
        for mode in (None,'explicit','no-cooldown'):
            j=self._maze_fixture(prize=3, failure=mode, shortcut=mode=='explicit')
            results=[self._maze_step(j,n) for n in (1,2,3)]
            self.assertTrue(all(r['status']=='confirmed' for r in results),results)
            self.assertEqual([r['unknownRewardParts'] for r in results],[0,0,0])
            self.assertEqual([len(r['rewards']) for r in results],[0,0,1])
            self.assertEqual(results[-1]['rewards'][0]['itemId'],197100003)
            self.assertEqual(results[-1]['rewards'][0]['quantity'],1)
            self.assertEqual(sum(c['amount'] for r in results for c in r['costs']),
                             0 if mode=='no-cooldown' else 20000)
            self.assertEqual([b['openNum'] for r,b in j.ctx.calls if r.endswith('getTreasures')],[1,2,3])
            self.assertEqual(len(j.ctx.calls),3 if mode=='no-cooldown' else 5)

    def test_maze_skips_open_boxes_and_stops_at_the_first_chest(self):
        for prize in (1,2):
            j=self._maze_fixture(prize=prize)
            results=[self._maze_step(j,n) for n in (1,2,3)]
            self.assertEqual(len(j.ctx.calls),2*prize-1)
            self.assertEqual(sum(len(r['rewards'] or []) for r in results),1)
        for info in ({'itemId':197100003},{'openNum':[1,'2',3],'cdTime':4500}):
            j=self._maze_fixture(info)
            for n in (1,2,3):self._maze_step(j,n)
            self.assertFalse(j.ctx.calls)
        j=self._maze_fixture({'openNum':[8,1],'cdTime':0,'nextTime':2000000000000})
        self.assertEqual(self._maze_step(j,1)['outcome'],'AlreadyCompleted')
        self.assertEqual(self._maze_step(j,2)['status'],'confirmed')
        self.assertEqual(j.ctx.calls,[('scene.playerSecondHandler.getTreasures',{'openNum':2})])

    def test_maze_blocks_rejected_or_unverified_first_box_and_malformed_state(self):
        for failure in ('rejected','empty','other','bad-prize'):
            j=self._maze_fixture(failure=failure)
            first=self._maze_step(j,1)
            self.assertEqual(first['status'],'rejected' if failure=='rejected' else 'uncertain')
            for n in (2,3):self._maze_step(j,n)
            self.assertEqual(len(j.ctx.calls),1)
        for info in ({'openNum':[1,1]},{'openNum':['9']},{'openNum':None},{'itemId':False},
                     {'cdTime':True},{'cdTime':8000},{'nextTime':9999999999999}):
            j=self._maze_fixture(info)
            for n in (1,2,3):self._maze_step(j,n)
            self.assertFalse(j.ctx.calls)

    def test_maze_unverified_fee_ends_job_without_a_second_debit(self):
        for mode in ('timeout','still-cooling','wrong-slot','no-debit','wrong-receipt','changed-board','post-cancel'):
            with self.subTest(mode=mode):
                j=self._maze_fixture(failure=mode)
                self.assertEqual(self._maze_step(j,1)['status'],'confirmed')
                second=self._maze_step(j,2)
                self.assertEqual(second['status'],'uncertain',second)
                self.assertIn('冷却',second['detail'])
                self._maze_step(j,3)
                self.assertEqual(sum(r.endswith('cancelTreasuresCd') for r,b in j.ctx.calls),1)
                self.assertEqual(len(j.ctx.calls),3 if mode=='post-cancel' else 2)

    def test_maze_remaining_souls_same_day_slot_and_price_are_rechecked(self):
        j=self._maze_fixture(souls=10000)
        self.assertEqual(self._maze_step(j,1)['status'],'confirmed')
        self.assertEqual(self._maze_step(j,2)['status'],'confirmed')
        self.assertEqual(self._maze_step(j,3)['outcome'],'InsufficientResources')
        self.assertEqual(len(j.ctx.calls),3)
        for change in ('day','closed','slot','board','price'):
            j=self._maze_fixture()
            self._maze_step(j,1)
            if change in ('day','closed'):
                j.ctx.now+=timedelta(days=1 if change=='day' else 12)
                j.ctx.record['time']=int(j.ctx.now.timestamp()*1000)
            if change=='slot':j.ctx.record['_id']='other'
            if change=='board':j.ctx.record['treasureInfo']['openNum']=[2]
            with patch('daily_operations.common',return_value=1234 if change=='price' else 10000):
                result=self._maze_step(j,2)
            self.assertEqual(result['status'],'rejected')
            self.assertEqual(len(j.ctx.calls),1)

    def test_maze_active_absolute_cooldown_can_only_charge_after_first_box(self):
        j=self._maze_fixture({'openNum':[1]})
        j.ctx.record['treasureInfo']['nextTime']=j.ctx.record['time']+5000
        self.assertEqual(self._maze_step(j,1)['outcome'],'AlreadyCompleted')
        self.assertEqual(self._maze_step(j,2)['costs'],[dict(resource='souls',amount=10000)])
        self.assertEqual(len(j.ctx.calls),2)
        j=self._maze_fixture()
        j.ctx.session.activity_windows={}
        self.assertEqual(self._maze_step(j,1)['outcome'],'StateUnverified')
        self.assertFalse(j.ctx.calls)

    def test_long_detail_does_not_invalidate_an_otherwise_valid_step(self):
        j = job()
        j.steps=[('synthetic',lambda:j.details.extend(['核对成功\n','补充🔍'*140]))]
        result=j.execute(0,str(uuid.uuid4()))
        self.assertEqual(result['status'],'confirmed')
        self.assertLessEqual(len(result['detail'].encode('utf-16-le')),512)
        self.assertTrue(result['detail'].endswith('…'))
        self.assertNotIn('\n',result['detail'])

    def test_changed_official_quote_blocks_secret_and_soul_purchases(self):
        from types import SimpleNamespace
        for task,kind in [('RCP-005','daily'),('BTN-371240294','action')]:
            c=Context()
            c.session=SimpleNamespace(activity_windows={'secret-offers':frozenset(),'shop-offers':frozenset()})
            c.reply=lambda *_:{'code':200,'stallData':[{'stallId':1,'goodsId':1001}]}
            j=job(task,kind,ctx=c);j.prepare()
            r=j.execute(0,str(uuid.uuid4()))
            self.assertEqual(r['outcome'],'StateUnverified',r)
            self.assertIn('未提交购买',r['detail'])
            self.assertFalse(any(route.endswith(('.generalShop','.secretShop')) for route,_ in c.calls))

    def test_shop_preferences_are_optional_and_shop_only(self):
        prefs=dict(secretHighStall=True,secretPriceLimit=75000,secretShopFixed=True)
        for identity,kind in [('RCP-005','daily'),('BTN-370062315','action')]:
            d.validate_request(request(identity,kind,options=options(count=3)))
            self.assertEqual(d.validate_request(request(identity,kind,options=options(**prefs)))[2]['secretPriceLimit'],75000)
            for bad in [dict(secretHighStall=1),dict(secretPriceLimit=True),dict(secretPriceLimit=-1),
                        dict(secretPriceLimit=2**31),dict(secretShopFixed="true"),dict(secretShopFixed=None)]:
                with self.assertRaises(ValueError):d.validate_request(request(identity,kind,options=options(**bad)))
        for k,v in prefs.items():
            with self.assertRaises(ValueError):d.validate_request(request('RCP-004',options=options(**{k:v})))

    def test_hotfix_shop_visibility_accepts_only_two_verified_variants(self):
        import json
        from pathlib import Path
        from xml.etree import ElementTree as ET
        from shop_exchange import verified_rows
        rows=json.loads((Path(__file__).parents[1]/'daily-config-shopitem.json').read_text('utf8'))
        variants={'1043','1044','1045','2043','2044','2045','3065','3066','3067'}
        def verify(data):
            root=ET.Element('rows')
            for r in data:
                source=ET.SubElement(root,'RECORD')
                for k,v in r.items(): ET.SubElement(source,k).text=v
            return verified_rows(ET.tostring(root),secret=True)
        self.assertEqual(len(verify(rows)),280)
        for item in ('4047','4048'):
            current=next(r for r in rows if r['id']==item)
            self.assertEqual(current['hideAfterDungeonId'],'603')
            self.assertFalse(verify([dict(current,consumePointTicket='1')]))
        for item in ('4051','4052'):
            current=next(r for r in rows if r['id']==item)
            self.assertEqual((current['visibleAfterDungeonId'],current['consumeSpirit'],current['consumePointTicket']),('603','1000','-1'))
            self.assertFalse(verify([dict(current,num='2')]))
        for item in variants:
            row=next(r for r in rows if r['id']==item)
            self.assertEqual(row['hideAfterDungeonId'],'1053')
            before=dict(row,hideAfterDungeonId='-1')
            self.assertEqual(verify([before]),{int(item)})
            self.assertFalse(verify([row,before]))
            for change in (dict(hideAfterDungeonId='1052'),dict(consumeSpirit='1'),dict(consumePointTicket='1'),
                           dict(num='99'),dict(itemId='99999999')):
                self.assertFalse(verify([row|change]))
                self.assertFalse(verify([before|change]))

    def test_secret_shop_after_donation_no_wallet_three_distinct_purchases(self):
        c=Context()
        wallet=10000
        c.resources['values']['souls']=wallet
        def readback():
            c.resources['values']['souls']=wallet
            return c.resources
        c.reenter_phase=readback
        def reply(route,body):
            nonlocal wallet
            if route.endswith('enterSecretShop'):
                used = sum(r.endswith('.secretShop') for r, _ in c.calls)
                return {'code':200, 'secretStallNum':5-used, 'stallData':[{'stallId':1,'goodsId':1001}]}
            wallet-=1000
            return {'code':200} if route.endswith('playerDevoteLeague') else {
                'code':200,'spirit':wallet,'items':[{'id':102000001,'count':5}]}
        c.reply=reply
        donation=job('BTN-370062312','action',ctx=c);donation.prepare()
        self.assertEqual(donation.execute(0,str(uuid.uuid4()))['status'],'confirmed')
        self.assertEqual(c.resources['values']['souls'],10000)
        j=job('BTN-370062315','action',ctx=c,options=options(count=3));j.prepare()
        for i in range(3):
            result=j.execute(i,str(uuid.uuid4()))
            self.assertEqual(result['status'],'confirmed',result)
            self.assertEqual(result['costs'],[{'resource':'souls','amount':1000}])
        self.assertEqual((wallet,c.resources['values']['souls']),(6000,6000))
        self.assertEqual(sum(r.endswith('.secretShop') for r,_ in c.calls),3)

    def test_secret_shop_cheapest_verified_or_highest_affordable_stall_with_per_purchase_limit(self):
        from types import SimpleNamespace
        goods = {int(r['id']): r for r in d.config('shopitem')}
        for high, limit, balance, expected in [
            (False, 0, 100000, 2), (True, 0, 100000, 5), (True, 4000, 100000, 3),
            (True, 0, 2500, 2), (False, 1999, 100000, None), (False, 0, 1999, None)
        ]:
            with self.subTest(high=high, limit=limit, balance=balance):
                c = Context()
                c.resources['values']['souls'] = balance
                c.session = SimpleNamespace(activity_windows={'secret-offers': frozenset(goods)})
                items = {1:1046, 2:2001, 3:3001, 5:5008, 6:6001}
                stalls = {str(k): {'stallId':str(k), 'goodsId':str(v)} for k,v in items.items()}
                def reply(route, body):
                    if route.endswith('enterSecretShop'):
                        return {'code':200, 'stallData':stalls, 'secretStallNum':5}
                    self.assertEqual((route, body), ('scene.itemHandler.secretShop', {'type':1, 'stallId':expected}))
                    row = goods[items[expected]]
                    return {'code':200, 'spirit':balance-int(row['consumeSpirit']), 'secretStallNum':4,
                            'stallData':stalls, 'blackMarket':{'open':0},
                            'addItem':{'id':row['itemId'], 'count':row['num']}}
                c.reply = reply
                j = job('RCP-005', ctx=c, options=options(secretHighStall=high, secretPriceLimit=limit),
                        settings=settings(allowPointCurrency=True, pointBudget=10000))
                j.prepare()
                result = j.execute(0, str(uuid.uuid4()))
                if expected is None:
                    self.assertEqual(result['outcome'], 'NoAvailableAttempts' if limit else 'InsufficientResources', result)
                    self.assertEqual(len(c.calls), 1)
                else:
                    self.assertEqual(result['status'], 'confirmed', result)
                    self.assertEqual(result['unknownRewardParts'], 0)
                    self.assertEqual(result['costs'], [{'resource':'souls','amount':int(goods[items[expected]]['consumeSpirit'])}])
                    self.assertEqual(len(c.calls), 2)
                self.assertEqual(result['pointsSpent'], 0)

    def test_secret_shop_filters_placeholders_duplicates_stale_and_paid_quotes_without_refresh(self):
        from types import SimpleNamespace
        for pairs, verified, reason, buy in [
            ([(1,0), (2,2001)], {2001}, '空摊位', True),
            ([(1,1001), (2,2001)], {2001}, '未匹配', True),
            ([(1,1001), (1,1002), (2,2001)], {1001,1002,2001}, '重复', True),
            ([(1,1001)], None, '缺少本次报价表', False),
            ([(1,1001)], set(), '本次无可核价商品', False),
            ([(1,1001)], {1002}, '#1001', False),
            ([(1,1999)], {1001}, '#1999未收录', False),
            ([(1,0)], {1001}, '当前无已开放商品', False),
            ([(1,2001)], {2001}, '与摊位不符', False),
            ([(6,6001)], {6001}, '点券', False),
            ([(1,'sensitive-placeholder')], {1001}, '编号无效', False),
        ]:
            with self.subTest(pairs=pairs, verified=verified):
                c = Context()
                c.session = SimpleNamespace(activity_windows={} if verified is None else {'secret-offers':verified})
                c.reply = lambda route, body: ({'code':200,'secretStallNum':5,
                    'stallData':[{'stallId':s,'goodsId':g} for s,g in pairs]} if route.endswith('enterSecretShop') else
                    {'code':200,'spirit':1_999_998_000,'addItem':{'id':102000001,'count':10}})
                j = job('RCP-005', ctx=c, options=options(count=3),
                        settings=settings(allowPointCurrency=True, pointBudget=10000))
                j.prepare()
                r = j.execute(0,str(uuid.uuid4()))
                self.assertEqual(r['status'], 'confirmed' if buy else 'rejected', r)
                self.assertIn(reason, r['detail'])
                self.assertNotIn('sensitive-placeholder', r['detail'])
                self.assertEqual(len(c.calls), 2 if buy else 1)
                if buy:
                    self.assertEqual(c.calls[-1], ('scene.itemHandler.secretShop',{'type':1, 'stallId':2}))

    def test_secret_shop_live_remaining_and_liveness_only_buy_the_gap_once(self):
        from types import SimpleNamespace
        for start, live, left, fixed, expected in [
            (0, False, True, False, 3), (1, True, False, False, 2),
            (2, False, True, False, 1), (3, True, True, False, 0),
            (2, True, True, True, 3), (4, False, True, True, 1)
        ]:
            with self.subTest(start=start, live=live, left=left, fixed=fixed):
                c = Context()
                bought = []
                def capture(wait, fields):
                    self.assertEqual(fields, ('liveness',))
                    if live:
                        c.record['liveness'] = {'tasks':{'7':{'progress':str(min(3, start+len(bought)))}}}
                c.session = SimpleNamespace(activity_windows={'secret-offers':{1001}}, capture_record=capture)
                def reply(route, body):
                    if route.endswith('enterSecretShop'):
                        data = {'code':200,'stallData':[{'stallId':1,'goodsId':1001}]}
                        if left:
                            data['secretStallNum'] = str(5-start-len(bought))
                        return data
                    bought.append(body)
                    return {'code':200,'spirit':2_000_000_000-len(bought)*1000,'addItem':{'id':102000001,'count':5}}
                c.reply = reply
                j = job('RCP-005', ctx=c, options=options(count=3, secretShopFixed=fixed))
                j.prepare()
                results = [j.execute(i,str(uuid.uuid4())) for i in range(3)]
                self.assertEqual(len(bought), expected, results)
                self.assertEqual(sum(r['status']=='confirmed' for r in results), expected)
                if expected < 3:
                    self.assertEqual(results[expected]['outcome'], 'NoAvailableAttempts' if fixed else 'AlreadyCompleted')

    def test_secret_shop_stale_or_missing_counter_never_repeats_and_vip_allowance_is_explicit(self):
        for left, progress, vip, fixed, expected in [
            (None, None, None, False, 0), (5, 0, None, False, 1),
            (0, 3, 4, True, 1), (0, 3, 5, True, 0), (0, 0, 0, False, 0),
            (6, None, None, False, 0), (5, 1, None, False, 1)
        ]:
            with self.subTest(left=left, progress=progress, vip=vip, fixed=fixed):
                c = Context()
                if progress is not None:
                    c.record['liveness'] = {'tasks':[{'id':7,'progress':progress}]}
                if vip is not None:
                    c.scene['user']['vipLevel'] = 1
                    c.record['vipInfo'] = {'secretStallNum':vip}
                def reply(route, body):
                    if route.endswith('enterSecretShop'):
                        data = {'code':200,'stallData':[{'stallId':1,'goodsId':1001}]}
                        if left is not None:
                            data['secretStallNum'] = 4 if progress == 1 and len(c.calls) > 1 else left
                        return data
                    return {'code':200,'spirit':1_999_999_000,'addItem':{'id':102000001,'count':5}}
                c.reply = reply
                j = job('RCP-005', ctx=c, options=options(count=3, secretShopFixed=fixed))
                j.prepare()
                results = [j.execute(i,str(uuid.uuid4())) for i in range(2)]
                self.assertEqual(sum(r.endswith('.secretShop') for r,_ in c.calls), expected, results)
                if expected:
                    self.assertEqual(results[-1]['outcome'], 'StateUnverified', results)

    def test_secret_shop_real_context_applies_bound_push_and_verified_public_quote_without_vip(self):
        from types import SimpleNamespace
        from shop_exchange import verified_rows
        offer = next(row for row in d.config('shopitem') if row['id']=='2001')
        def xml(fields):
            return '<s><r>'+''.join(f'<{k}>{v}</{k}>' for k,v in fields.items())+'</r></s>'
        self.assertFalse(verified_rows(xml(offer | {'consumeSpirit':'1'}), secret=True))
        s = backend.OfficialGameSession(lambda: None)
        s.activity_windows['secret-offers'] = verified_rows(xml(offer), secret=True)
        s.selected = 1
        s.daily_scene = Context().scene
        s.daily_scene['user'] = {}
        s.resources = Context().resources
        record = s.daily_scene['curRecord']
        calls = []
        def readback():
            s.scene_generation += 1
            observation = backend.RecordObservation(record['_id'], s.scene_generation)
            observation.accept({'_id':record['_id'], 'liveness':{'tasks':{'7':{'progress':'2'}}}})
            s.connection.record_observation = observation
        def mock_request(route, body):
            calls.append((route, body))
            if route.endswith('enterSecretShop'):
                return {'code':200, 'stallData':[{'stallId':1,'goodsId':0},{'stallId':'02','goodsId':'2001'}]}
            return {'code':200, 'addItem':{'id':102000001,'count':10}, 'spirit':1_999_998_000,
                    'blackMarket':{'open':0},'stallData':[{'stallId':1,'goodsId':1001}]}
        s.reenter_daily_phase = readback
        s.connection = SimpleNamespace(request=mock_request, supports_record_push=False)
        j = job('RCP-005',ctx=d.Context(s),options=options(count=3));j.prepare()
        r = j.execute(0,str(uuid.uuid4()))
        self.assertEqual(r['status'],'confirmed',r)
        self.assertEqual(r['unknownRewardParts'],0)
        self.assertEqual(r['costs'],[{'resource':'souls','amount':2000}])
        self.assertEqual(r['rewards'][0]['quantity'],10)
        self.assertEqual(j.execute(1,str(uuid.uuid4()))['outcome'],'AlreadyCompleted')
        self.assertEqual(calls,[('scene.itemHandler.enterSecretShop',{}),
                                ('scene.itemHandler.secretShop',{'type':1,'stallId':2})])

    def test_secret_shop_readback_cannot_replay_or_ignore_unverified_cost(self):
        for mode in ('missing','wrong_reply','wrong_delta','read_failed','pre_failed','timeout','low'):
            with self.subTest(mode=mode):
                c=Context()
                reads=[]
                def refresh():
                    reads.append(1)
                    if mode=='pre_failed' or len(reads)>1 and mode=='read_failed':raise OSError()
                    c.resources['values']['souls']=500 if mode=='low' else 8000 if len(reads)==1 else 6999 if mode=='wrong_delta' else 7000
                    return c.resources
                c.reenter_phase=refresh
                def reply(route,body):
                    if route.endswith('enterSecretShop'):return {'code':200,'stallData':[{'stallId':1,'goodsId':1001}]}
                    if mode=='timeout':raise TimeoutError()
                    return {'code':200,'spirit':0} if mode=='wrong_reply' else {'code':200}
                c.reply=reply
                j=job('RCP-005',ctx=c);j.prepare()
                result=j.execute(0,str(uuid.uuid4()))
                self.assertEqual(sum(r.endswith('.secretShop') for r,_ in c.calls),0 if mode in ('pre_failed','low') else 1)
                success=mode in ('missing','wrong_reply')
                self.assertEqual(result['status'],'confirmed' if success else 'rejected' if mode=='low' else 'uncertain',result)
                self.assertEqual(result['costs'],[{'resource':'souls','amount':1000}] if success else [])
                if mode in ('wrong_delta','read_failed','timeout'):
                    self.assertIn('勿重复购买',result['detail'])
                    self.assertEqual(j.execute(0,str(uuid.uuid4()))['outcome'],'StateUnverified')
                    self.assertEqual(sum(r.endswith('.secretShop') for r,_ in c.calls),1)

    def test_secret_shop_uses_current_goods_price_before_purchasing(self):
        j=job('RCP-005',options=options(allowSouls=True,soulBudget=1000));j.prepare()
        j.ctx.reply=lambda route,body:({'code':200,'stallData':[{'stallId':1,'goodsId':1001}]} if route.endswith('enterSecretShop') else {'code':200,'spirit':1_999_999_000})
        result=j.execute(0,str(uuid.uuid4()));self.assertEqual(result['status'],'confirmed')
        self.assertIsNone(result['rewards'])
        self.assertEqual(result['costs'][0]['amount'],1000)
        self.assertIn('摊位报价',result['detail'])
        self.assertIn('到账待核',result['detail'])
        self.assertEqual(result['unknownRewardParts'],1)
        self.assertEqual(j.ctx.calls[-1],('scene.itemHandler.secretShop',{'type':1,'stallId':1}))
        self.assertEqual(j.execute(1,str(uuid.uuid4()))['outcome'],'StateUnverified')
        self.assertEqual(sum(route.endswith('.secretShop') for route,_ in j.ctx.calls),1)

    def test_secret_receipt_and_verified_same_save_quantity_are_distinct_sources(self):
        for case in ('receipt','bag','wallet-and-bag','wrong-save','wrong-count','wrong-item','missing','unreadable','amount'):
            with self.subTest(case=case):
                c=Context()
                reads=[]
                def readback():
                    reads.append(1)
                    if case=='unreadable' and len(reads)>1:raise OSError()
                    c.record={'_id':'other' if case=='wrong-save' and len(reads)>1 else 'role'}
                    qty=4 if len(reads)==1 else 10 if case=='wrong-count' else 9
                    if case not in ('missing','amount'):c.record['itemsBag']={'items':[{'id':102000001,'count':qty}],'itemCount':60}
                    c.resources['values']['souls']=10000 if len(reads)==1 else 9000
                    return c.resources
                c.reenter_phase=readback
                def reply(route,body):
                    if route.endswith('enterSecretShop'):return {'code':200,'stallData':[{'stallId':1,'goodsId':1001}]}
                    result={'code':200}
                    if case!='wallet-and-bag':result['spirit']=9000
                    if case=='amount':result['addItem']={'id':102000001,'amount':5}
                    if case in ('receipt','wrong-item'):result['items']=[{'id':102000001 if case=='receipt' else 102000002,'count':5}]
                    return result
                c.reply=reply
                j=job('RCP-005',ctx=c);j.prepare()
                r=j.execute(0,str(uuid.uuid4()))
                self.assertEqual(r['status'],'confirmed',r)
                if case in ('bag','wallet-and-bag','receipt'):
                    self.assertEqual([(i['itemId'],i['quantity']) for i in r['rewards']],[(102000001,5)])
                    self.assertIn('商品回执' if case=='receipt' else '背包已核实',r['detail'])
                    self.assertEqual(len(reads),1 if case=='receipt' else 2)
                else:
                    self.assertIsNone(r['rewards'])
                    self.assertIn('到账待核',r['detail'])
                self.assertEqual(sum(route.endswith('.secretShop') for route,_ in c.calls),1)

    def test_paid_unknown_does_not_replay_or_continue_and_keeps_partial_rewards(self):
        j=job('RCP-009',settings=settings(allowPointCurrency=True,pointBudget=100),options=options(allowCooldownPurchase=True,allowSouls=True,soulBudget=20000))
        def broken():
            j.act('scene.holidayHandler.goGrid',{'gridKey':'4399'},'dice')
            j.act('scene.holidayHandler.beginSurvival',{'day':1,'type':2},points=50)
        j.add('synthetic composite',broken);j.ctx.reply=lambda route,_: {'code':200,'itemId':1,'itemNum':2} if route.endswith('goGrid') else (_ for _ in ()).throw(TimeoutError())
        r=j.execute(0,str(uuid.uuid4()));self.assertEqual(r['status'],'uncertain');self.assertEqual(r['outcome'],'Partial');self.assertEqual(r['rewards'][0]['quantity'],2);self.assertEqual(r['pointStatus'],'unknown')

    def test_prepared_protocol_identity_validation_and_no_resend(self):
        c=Context();session=type('Session',(),{'selected':3,'daily_scene':c.scene,'resources':c.resources,'connection':type('Connection',(),{'request':c.send})()})()
        session.connection.request=c.send
        worker=DailyTasks();r=request('BTN-370062325','action',options=options(allowItems=True,itemLimit=1));flow=worker.prepare(r,session)
        with self.assertRaises(ValueError):worker.prepare(r,session)
        call=dict(command='daily-step',runId=str(uuid.uuid4()),executionId=r['executionId'],workflow=flow['key'],step=0)
        first=worker.execute(call,c.send);self.assertEqual(first,worker.execute(call,lambda *_:self.fail('replayed')))
        self.assertEqual(len(c.calls),1)
        for mutation in [dict(route='scene.any'),dict(values={'count':-1}),dict(options=options(count=True)),dict(options=options(petTeam=['x'])),dict(kind='quest',definitionId='QUEST-DAILY',values={'taskId':-1})]:
            with self.assertRaises((ValueError,TypeError)):d.validate_request(request()|mutation)

    def test_all_72_repeat_goals_use_only_remaining_count(self):
        from daily_quests import TASKS,progress
        checked=0
        for key,row in TASKS.items():
            needed=int(row['targetNum'])
            if row['taskClass'] not in ('1','2') or needed<2:continue
            j=job("QUEST-DAILY" if row['taskClass']=='2' else "QUEST-SIDE","quest",values={"taskId":key})
            field='dungeonCnt' if row['taskType']=='0' else 'mobKilled'
            active=dict(taskId=key,taskState=0,taskData={field:needed-1})
            j.ctx.record['task']['curTasks']=[active]
            self.assertEqual(progress(row,active),(needed,needed-1))
            calls=[]
            def battle(phases,entrance):
                calls.append(phases)
                active['taskState']=1
            j.battle=battle
            checked+=1
            complete(j,key,True,False)
            self.assertEqual(len(calls),1)
            self.assertEqual(j.ctx.calls,[('scene.taskHandler.handoverTask',{'taskId':key})])
            if key==110071:self.assertEqual(calls,[[66,1053]])
        self.assertEqual(checked,72)

    def test_moyin_quest_requires_audited_entry_and_boss(self):
        for missing in (66,1053):
            j=job("QUEST-SIDE","quest",values={"taskId":110071})
            j.battle=lambda *_:self.fail("unavailable route")
            with patch.dict(d.RULES):
                del d.RULES[missing]
                with self.assertRaises(d.Condition) as caught:complete(j,110071)
                self.assertEqual(caught.exception.outcome,'SelectionUnavailable')
                self.assertEqual(j.ctx.calls,[])

    def test_quest_rechecks_progress_each_round_and_does_not_repeat_on_unknown(self):
        for next_count in (None,0,1,3,4,True):
            j=job('QUEST-DAILY','quest',values={'taskId':20019})
            current=dict(taskId=20019,taskState=0,taskData=dict(mobKilled=1))
            j.ctx.record['task']['curTasks']=[current]
            calls=[]
            def battle(*args):
                calls.append(args)
                current['taskData']['mobKilled']=next_count
            j.battle=battle
            with self.assertRaises(d.Condition):complete(j,20019,True,False)
            self.assertEqual(len(calls),1)
            self.assertFalse(j.ctx.calls)
            self.assertTrue(j.settings['doNotClear'])

    def test_quest_progress_rejects_ambiguous_or_missing_before_spending(self):
        for data in (None,{},dict(dungeonCnt=2),dict(mobKilled=-1),dict(mobKilled=3),dict(mobKilled=True)):
            j=job('QUEST-DAILY','quest',values={'taskId':20019})
            current=dict(taskId=20019,taskState=0,taskData=data)
            j.ctx.record['task']['curTasks']=[current]
            j.battle=lambda *_:self.fail("unexpected battle")
            with self.assertRaises(d.Condition):complete(j,20019,True,False)
            self.assertFalse(j.ctx.calls)
            j.ctx.record['task']['curTasks'].append(current)
            with self.assertRaises(d.Condition):overview(j.ctx)

    def test_quest_progress_jumps_and_auto_delivery_do_not_repeat(self):
        j=job('QUEST-SIDE','quest',values={'taskId':100048})
        active=dict(taskId=100048,taskState=0,taskData=dict(mobKilled=4))
        task=j.ctx.record['task'];task['curTasks']=[active]
        calls=[]
        def battle(*args):
            calls.append(args)
            if len(calls)==1:active['taskData']['mobKilled']=9
            else:task.update(curTasks=[],oldTasks=[100048])
        j.battle=battle
        complete(j,100048,True,False)
        self.assertEqual(len(calls),2)
        self.assertFalse(j.ctx.calls)

    def test_partial_quest_shows_battle_and_handover_rewards_without_double_count(self):
        j=job("QUEST-DAILY","quest",values={"taskId":20019})
        current=dict(taskId=20019,taskState=0,taskData=dict(mobKilled=2))
        j.ctx.record['task']['curTasks']=[current]
        item=next(r for r in overview(j.ctx) if r['id']==20019)
        self.assertEqual((item["progress"],item["required"]),(2,3))
        calls=[]
        def battle(*args):
            calls.append(args)
            j.read_rewards(dict(items=[dict(id=102000015,count=4)]))
            current.update(taskState=1,taskData=dict(mobKilled=3))
        j.battle=battle
        j.ctx.reply=lambda *_:dict(code=200,items=[dict(id=102000015,count=2)])
        j.prepare(); result=j.execute(0,str(uuid.uuid4()))
        self.assertEqual(len(calls),1)
        self.assertEqual(result["status"],"confirmed")
        self.assertEqual(result["rewards"][0]["quantity"],6)
        receipt=result["questReceipt"]
        self.assertEqual((receipt["taskId"],receipt["rewardId"]),(20019,40019))
        self.assertEqual(receipt["items"],[dict(result["rewards"][0],quantity=2)])
        self.assertIn("开始进度 2/3",result["detail"])
        self.assertIn("× 2",result["detail"])
        self.assertNotIn("× 6",result["detail"])

    def test_quest_finished_after_preparation_does_not_restart(self):
        j=job("QUEST-DAILY","quest",values={"taskId":20019})
        j.ctx.record["task"]["curTasks"]=[dict(taskId=20019,taskState=0,taskData=dict(mobKilled=1))]
        j.prepare()
        self.assertEqual(len(j.steps),1)
        j.ctx.record["task"].update(curTasks=[],dailyTasks=[20019])
        j.battle=lambda *_:self.fail("duplicate battle")
        result=j.execute(0,str(uuid.uuid4()))
        self.assertEqual(result['outcome'],'AlreadyCompleted')
        self.assertFalse(j.ctx.calls)

    def test_daily_quest_remaining_requires_matching_history_and_vip(self):
        from daily_quests import daily_quota
        ctx=Context()
        self.assertIsNone(daily_quota(ctx))
        ctx.record['task'].update(dailyTasks=[20001,20002],dailyTasksNum=2)
        ctx.record['p1']['level']=79
        for vip,limit in [(0,4),(3,4),(4,5),(6,5),(7,6),(8,6)]:
            ctx.scene['user']['vipLevel']=vip
            self.assertEqual(daily_quota(ctx),dict(used=2,maximum=limit))
        ctx.record['p1']['level']='80'
        ctx.record['task']['dailyTasks']=['20001']
        self.assertEqual(daily_quota(ctx),dict(used=2,maximum=7))
        for rows in [[20001,20002,20003],[20001,20001],[20001,100039]]:
            ctx.record['task']['dailyTasks']=rows
            self.assertIsNone(daily_quota(ctx))

    def test_nonbattle_side_quests_cannot_launch_unrelated_maps(self):
        from daily_quests import manual_goal,TASKS
        self.assertEqual({key for key,row in TASKS.items() if manual_goal(row)},{100011,100020,100039})
        for key in (100011,100020,100039):
            j=job("QUEST-SIDE","quest",values={"taskId":key})
            j.battle=lambda *_:self.fail("unexpected dungeon")
            with self.assertRaises(d.Condition):complete(j,key)
            self.assertFalse(j.ctx.calls)
            j.options['taskAction']='accept'
            complete(j,key)
            self.assertEqual(j.ctx.calls,[('scene.taskHandler.startTask',{'taskId':key})])
            j.options['taskAction']='claim'
            j.ctx.reply=lambda *_:dict(code=200,items=[dict(id=102000015,count=2)])
            complete(j,key,True,True)
            self.assertIn('交付奖励',j.details[-1])
            self.assertIn('× 2',j.details[-1])

    def test_quest_two_phase_nightmares_and_no_delivery_after_failure(self):
        routes={460:461,501:10260,504:10300,507:10350,510:10360,513:10390,515:516,601:10400}
        from daily_quests import TASKS
        count=0
        for key,row in TASKS.items():
            mid=int(row["dungeonId"])
            if row["taskClass"] not in ("1","2") or mid not in routes:continue
            count+=1
            j=job("QUEST-SIDE" if row["taskClass"]=="1" else "QUEST-DAILY","quest",values={"taskId":key})
            calls=[]
            total=max(1,int(row["targetNum"]))
            current=dict(taskId=key,taskState=0,taskData=dict(mobKilled=0))
            j.ctx.record["task"]["curTasks"]=[current]
            def battle(phases,entrance):
                calls.append(phases)
                current["taskData"]["mobKilled"]=len(calls)
                current["taskState"]=int(len(calls)==total)
            j.battle=battle
            complete(j,key,True,False)
            self.assertEqual(calls,[[mid,routes[mid]]]*max(1,int(row["targetNum"])))
            self.assertEqual(j.ctx.calls,[('scene.taskHandler.handoverTask',{'taskId':key})])
            j.ctx.calls.clear()
            current.update(taskState=0,taskData=dict(mobKilled=0))
            def interrupted(phases,entrance):
                self.assertEqual(phases[-1],routes[mid])
                raise d.Condition("StateUnverified")
            j.battle=interrupted
            with self.assertRaises(d.Condition):complete(j,key,True,False)
            self.assertFalse(j.ctx.calls)
            self.assertTrue(j.settings['doNotClear'])
        self.assertEqual(count,17)

    def test_quest_list_uses_real_task_arrays_and_state_one_is_complete(self):
        c=Context();c.record['task']['curTasks']=[{'taskId':110001,'taskState':1,'taskData':{}}]
        c.record['task']['oldTasks']=[{'taskId':1},{'taskId':3}]
        row=next(r for r in overview(c) if r['id']==110001)
        self.assertTrue(row['accepted'] and row['completed'])
        j=job('RCP-001',ctx=c);j.definition={'kind':'quest'};j.options['taskAction']='claim'
        complete(j,110001,True,True);self.assertEqual(c.calls[-1],('scene.taskHandler.handoverTask',{'taskId':110001}))
        c.record['task']['oldTasks'].append({'taskId':110001});self.assertFalse(any(r['id']==110001 for r in overview(c)))

    def test_survival_tie_preserves_score_and_keeps_more_health(self):
        questions=[3013,3007,3008,4006,2006,1002,2010,3002,2008,3010]
        start=(4,5,4,3,4,4)
        score,choices=best_answers(questions,start)
        self.assertEqual((score,choices),(60,(2,1,2,3,1,4,2,2,3,3)))
        for route,health in ((choices,5),((1,1,1,1,1,1,1,2,1,2),3)):
            state=start; total=0
            for qid,answer in zip(questions,route):
                gain,state=transition(QUESTIONS[qid],state,answer)
                total+=gain
            self.assertEqual((total,state[0]),(60,health))

    def test_survival_lexicographic_optimum_against_exhaustive_routes(self):
        from itertools import product
        from daily_survival import STATS
        for questions,stats in (((1002,3007,4006,2005,5001),(1,2,3,4,4,6)),
                                ((2001,1001,1003,2005,3002),(4,5,4,3,4,4))):
            def evaluate(path):
                current=stats
                score=done=passed=spare=0
                for q,answer in zip(questions,path):
                    if current[0]==0:break
                    row=QUESTIONS[q]
                    margin=min(current[STATS.index(k)]-int(v) for k,v in zip(
                        row['attributeT'+str(answer)].split(';'),row['attributV'+str(answer)].split(';')))
                    gain,current=transition(row,current,answer)
                    score+=gain;done+=1;passed+=margin>=0;spare+=margin>0
                return score,done,current[0],passed,spare
            grade,chosen=best_answers(questions,stats)
            optimum=max(evaluate(route) for route in product(range(1,5),repeat=len(questions)))
            self.assertEqual(evaluate(chosen),optimum)
            self.assertEqual(grade,optimum[0])

    def test_local_survival_planner_matches_exhaustive_small_route(self):
        from itertools import product
        questions=[1001,1002,1003];stats=(5,4,2,3,4,2)
        actual=best_answers(questions,stats)
        values=[]
        for path in product(range(1,5),repeat=3):
            state=stats;score=0
            for q,a in zip(questions,path):
                if state[0]<=0:break
                gain,state=transition(QUESTIONS[q],state,a);score+=gain
            values.append(score)
        self.assertEqual(actual[0],max(values));self.assertEqual(len(actual[1]),3)

    def test_elimination_only_returns_adjacent_valid_board_coordinates(self):
        board=[[1,2,1],[2,1,2],[3,1,3]];swap=best_swap(board);a,b=swap.values()
        self.assertEqual(abs(a['x']-b['x'])+abs(a['y']-b['y']),1);self.assertEqual(board,[[1,2,1],[2,1,2],[3,1,3]])
        for bad in [None,[[1]],[[1,2,3],[1,2]],[[True]*3]*3]:
            with self.assertRaises(d.Condition):best_swap(bad)

    def test_fixed_routes_remain_narrow_and_encode_with_actual_codec(self):
        client,_=backend.load_schemas();codec=backend.RequestCodec(client)
        for route in d.ROUTES:
            self.assertIn(route,backend.ALLOWED_ROUTES)
            codec.encode_body(route,{'taskId':110001} if route in ('scene.taskHandler.startTask','scene.taskHandler.handoverTask') else {})
        self.assertNotIn('scene.gmHandler.completeTask',backend.ALLOWED_ROUTES)
        self.assertNotIn('scene.taskHandler.buyWantedTaskNum',backend.ALLOWED_ROUTES)

    def test_all_question_options_include_multi_attribute_requirements(self):
        for row in QUESTIONS.values():
            for option in range(1,5):transition(row,(5,5,5,5,5,5),option)
        row=next(r for r in QUESTIONS.values() if ';' in r['attributeT1'])
        self.assertEqual(transition(row,(100,100,100,100,100,100),1)[0],int(row['integralSuc']))
        self.assertEqual(transition(row,(0,0,0,0,0,0),1)[0],int(row['integralFail']))

    def test_activity_payloads_preserve_native_integer_dice_keys_and_claim_order(self):
        for identity,key in [('BTN-371303363',4399),('BTN-371303364',9981),('BTN-372052385',2026)]:
            j=job(identity,'action',options=options(allowItems=True,itemLimit=1));j.prepare();j.ctx.reply=lambda *_:{'code':200,'itemId':1,'itemNum':2}
            self.assertEqual(j.execute(0,str(uuid.uuid4()))['status'],'confirmed');self.assertEqual(j.ctx.calls,[('scene.holidayHandler.goGrid',{'gridKey':key})])
        j=job('BTN-369941438','action');j.prepare()
        for n in range(len(j.steps)):j.execute(n,str(uuid.uuid4()))
        self.assertEqual([b for _,b in j.ctx.calls],[{'qId':i} for i in range(9001,9007)]+[{'progress':i} for i in ('2','4','5')])

    def test_theme_queries_current_rotation_and_keeps_selected_position(self):
        j=job('RCP-014');j.values['target']=2;j.values['count']=2;j.prepare();j.ctx.reply=lambda *_:{'code':200,'id':1}
        battles=[];j.battle=lambda p,entrance=0:battles.append(p)
        for n in range(len(j.steps)):self.assertEqual(j.execute(n,str(uuid.uuid4()))['status'],'confirmed')
        self.assertEqual(battles,[[2073],[2073]]);self.assertEqual(len(j.ctx.calls),2)

    def test_spiral_shortcut_visits_five_distinct_targets_not_first_five_times(self):
        for saved_count in (1,5,10):
            j=job('BTN-370062320','action',options=options(count=saved_count));j.prepare();calls=[];j.battle=lambda p,entrance=0:calls.append(p)
            for n in range(len(j.steps)):self.assertEqual(j.execute(n,str(uuid.uuid4()))['status'],'confirmed')
            self.assertEqual(calls,[[2007,i] for i in range(2008,2013)])

    def test_arena_uses_remaining_count_and_original_begin_exit_finish_end(self):
        from daily_competition import build as prepare
        j=job('RCP-002',options=options(count=10))
        j.ctx.reply=lambda r,b:{'code':200,'rivalInfo':[{'recordId':'synthetic-rival','uid':23,'rid':2}]} if r.startswith('rank.') else {'code':200,'addArenaCoin':100}
        prepare(j,'arena');self.assertEqual(len(j.steps),2)
        with patch('daily_competition.time.sleep'):
            r=j.execute(0,str(uuid.uuid4()))
        self.assertEqual(r['status'],'confirmed');self.assertIn('本次竞技积分：100',r['detail'])
        self.assertEqual(j.ctx.calls[-4:],[('scene.rankHandler.beginBattle',{'rid':2,'pkRecordId':'synthetic-rival','pkUid':23}),('scene.mapHandler.exit',{}),('scene.copyHandler.finishDungeon',{'dungeonId':1006}),('scene.rankHandler.endBattle',{'isSuccess':1,'pkRecordId':'synthetic-rival'})])

    def test_paid_arena_settles_before_wallet_readback_and_stops_on_mismatch(self):
        j=job('RCP-002',options=options(count=1),settings=settings(allowPointCurrency=True,pointBudget=20));j.ctx.scene['user']['arenaChallengeNum']=0
        j.ctx.reply=lambda r,b:{'code':200,'rivalInfo':[{'recordId':'rival','uid':23,'rid':2}]} if r.startswith('rank.') else {'code':200}
        def refresh():
            if any(r.endswith('endBattle') for r,_ in j.ctx.calls):j.ctx.resources['values']['points']=970
            return j.ctx.resources
        j.ctx.refresh=refresh;j.prepare()
        with patch('daily_competition.time.sleep'):r=j.execute(0,str(uuid.uuid4()))
        self.assertTrue(any(r.endswith('endBattle') for r,_ in j.ctx.calls));self.assertEqual(r['pointStatus'],'mismatch');self.assertEqual(r['pointsSpent'],30);self.assertEqual(r['status'],'uncertain')

    def test_native_single_remaining_count_and_batch_fixed_ten_are_distinct(self):
        for identity,kind in [('RCP-002','daily'),('RCP-003','daily'),('BTN-370062311','action'),('BTN-370062317','action')]:
            for mode,expected in [('fixed',10),('available',15)]:
                j=job(identity,kind,options=options(count=10,challengeCountMode=mode));j.ctx.scene['user'].update(arenaChallengeNum=15,petArenaChallengeNum=15)
                j.prepare();self.assertEqual(len(j.steps),expected)
        j=job('BTN-370062311','action',options=options(challengeCountMode='available'),settings=settings(allowPointCurrency=True,pointBudget=200));j.ctx.scene['user']['arenaChallengeNum']=0;j.prepare();self.assertEqual(j.steps,[])

    def test_arena_and_pet_keep_server_100_or_150_and_wallet_delta_separate(self):
        for identity,kind,pet in [('RCP-002','daily',False),('BTN-370062311','action',False),('RCP-003','daily',True),('BTN-370062317','action',True)]:
            for amount in (100,150):
                with self.subTest(identity=identity,amount=amount):
                    j=job(identity,kind);coin='petArenaCoin' if pet else 'arenaCoin';gain='addPetArenaCoin' if pet else 'addArenaCoin'
                    j.ctx.record[coin]=1000;j.ctx.record['petList']={'pets':[{'entityId':f'pet-{n};斗宠{n}','level':30} for n in range(1,4)]}
                    j.ctx.reply=lambda r,b:{'code':200,'rivalInfo':[{'recordId':'synthetic-rival','uid':23,'rid':2}]} if r.startswith('rank.') else {'code':200,gain:amount,coin:1150}
                    j.prepare()
                    with patch('daily_competition.time.sleep'):result=j.execute(0,str(uuid.uuid4()))
                    self.assertEqual(result['status'],'confirmed');self.assertIn(('本次斗宠积分' if pet else '本次竞技积分')+'：'+str(amount),result['detail'])
                    self.assertIn(('斗宠积分余额增加' if pet else '竞技币余额增加')+'：150',result['detail'])
                    self.assertEqual(j.ctx.calls[-1][1],{'isSuccess':1,'pkRecordId':'synthetic-rival'})

    def test_pet_choices_decode_real_entity_name_and_validate_ownership(self):
        from daily_competition import pets
        c=Context();c.record['petList']={'pets':{'a':{'entityId':'owned-1;斗宠1','id':1,'level':20}}}
        self.assertEqual(pets(c),[{'entityId':'owned-1','name':'斗宠1','level':20}])
        j=job('RCP-003',ctx=c,options=options(petTeam=['not-owned','other','third']))
        with self.assertRaises(d.Condition) as caught:j.prepare()
        self.assertEqual(caught.exception.outcome,'PetTeamInvalid');self.assertEqual(c.calls,[])

    def test_context_cannot_execute_a_prepared_job_after_save_switch(self):
        c=Context();session=type('Session',(),{'selected':3,'daily_scene':c.scene,'resources':c.resources,'connection':None})()
        ctx=d.Context(session);ctx.validate();session.selected=0
        with self.assertRaises(d.Condition):ctx.send('scene.holidayHandler.goGrid',{'gridKey':4399})

    def test_legacy_weekday_and_custom_survival_buttons_are_not_executable(self):
        retired = [('action', 'BTN-372052514'), ('action', 'BTN-371056325')]
        retired.extend(('action', f'BTN-{control}') for control in range(369431616, 369431623))
        for kind, identity in retired:
            with self.assertRaises(ValueError):
                d.validate_request(request() | {'kind': kind, 'definitionId': identity})

    def test_daily_task_uses_complete_ice_chain_and_restores_nonclearing_preference(self):
        j=job();j.definition={'kind':'quest'}
        def battle(p,entrance=0):
            j.ctx.calls.append(('battle',p))
            j.ctx.record['task']['curTasks']=[dict(taskId=20001,taskState=1)]
        j.battle=battle
        complete(j,20001)
        self.assertEqual(j.ctx.calls[1],('battle',[2001,2004,2005,2006]));self.assertTrue(j.settings['doNotClear'])

    def test_wanted_3011_keeps_native_boss_body_without_generic_finish(self):
        from material_trial import MaterialTrial,CREATE,BOSS,FINISH,SETTLE
        calls=[]
        def send(r,b):
            calls.append((r,b))
            return {'code':200,'drops':{'id':3011,'copyId':123,'newDrops':[{'monsterId':3011,'index':0,'item':{}}]}} if r==CREATE else {'code':200}
        t=MaterialTrial(rules=d.RULES);rid=str(uuid.uuid4());req=dict(runId=rid,mapId=3011,doNotClear=False,allowPointCurrency=False)
        self.assertEqual(t.begin(req,send)['status'],'entered');self.assertEqual(t.settle(rid,send)['status'],'confirmed')
        self.assertEqual([r for r,_ in calls],[CREATE,BOSS,SETTLE]);self.assertEqual(calls[1][1],{'pNum':1})

    def test_all_daily_extra_maps_use_existing_drop_settlement_parser(self):
        from material_trial import MaterialTrial,CREATE
        for rule in d.DATA['extraMaps']:
            with self.subTest(map=rule['mapId']):
                mid=rule['mapId'];resources=Context().resources
                if rule.get('quotaLimit'):
                    qid=rule.get('quotaId',mid);limit=rule['quotaLimit']
                    resources['quotas']=[dict(id=qid,poolId=rule['quotaPool'],period=rule.get('quotaPeriod','daily'),used=0,remaining=limit,limit=limit)]
                def send(r,b):return {'code':200,'drops':{'id':b['mid'],'copyId':123,'newDrops':[{'monsterId':1,'index':0,'item':{'102000015':[1,2]}}]}} if r==CREATE else {'code':200}
                t=MaterialTrial(rules=d.RULES);rid=str(uuid.uuid4());req=dict(runId=rid,mapId=mid,doNotClear=False,allowPointCurrency=False)
                if rule.get('continuation'):
                    with self.assertRaisesRegex(ValueError, 'continuation'):
                        t.begin(req,send,resources)
                    previous=str(uuid.uuid4())
                    self.assertEqual(t.begin(dict(req,runId=previous,mapId=rule['previousMap']),send,resources)['status'],'entered')
                    self.assertEqual(t.settle(previous,send)['status'],'confirmed')
                self.assertEqual(t.begin(req,send,resources)['status'],'entered');self.assertEqual(t.settle(rid,send)['status'],'confirmed')

    def test_wanted_overview_reads_both_groups_once_and_never_acts(self):
        from daily_quests import wanted_overview
        ctx=Context()
        ctx.scene['user']['vipLevel']=1
        ctx.record['task']['curTasks']=[{'taskId':10142,'taskState':1},{'taskId':999991,'taskState':0}]
        ctx.reply=lambda *_:dict(code=200,taskList=dict(taskIdList=[10142,999991,999992],wantedDayNum=3,
            completeList=[999992],shenyu=dict(tasks=[999993],freeCnt=5)))
        normal,divine=wanted_overview(ctx)
        self.assertEqual((normal['maximum'],normal['used'],divine['maximum'],divine['used']),(6,3,5,5))
        self.assertEqual([r['status'] for r in normal['rows']],['ready','accepted','claimed'])
        self.assertTrue(normal['rows'][0]['known'])
        self.assertEqual(divine['rows'][0]['status'],'open')
        self.assertFalse(divine['rows'][0]['known'])
        self.assertEqual(ctx.calls,[('scene.taskHandler.lookupWantedTask',{'isRefresh':1}),
                                    ('scene.taskHandler.lookupShenYuWantedTask',{'force':0})])

    def test_wanted_overview_distinguishes_missing_branch_and_bad_counters(self):
        from daily_quests import wanted_overview
        ctx=Context()
        data=dict(taskIdList=[],wantedDayNum=5,completeList=[])
        ctx.reply=lambda *_:dict(code=200,taskList=data)
        self.assertEqual(wanted_overview(ctx),[dict(group='normal',maximum=5,used=5,rows=[])])
        for invalid in [dict(taskIdList=[1,1]),dict(wantedDayNum=-1),dict(wantedDayNum=True),dict(wantedDayNum='-1')]:
            ctx.reply=lambda *_:dict(code=200,taskList=data|invalid)
            with self.assertRaises(d.Condition):wanted_overview(ctx)
        ctx.reply=lambda *_:dict(code=200,taskList=data|dict(shenyu={}))
        self.assertEqual(wanted_overview(ctx),[dict(group='normal',maximum=5,used=5,rows=[])])
        from daily_quests import wanted
        with self.assertRaises(d.Condition):wanted(job('RCP-018',ctx=ctx),True)
        self.assertEqual(ctx.calls[-1],('scene.taskHandler.lookupShenYuWantedTask',{'force':0}))

    def test_wanted_used_up_with_omitted_choices_reports_quota_not_handover(self):
        from daily_quests import wanted
        j=job('RCP-017')
        j.ctx.reply=lambda *_:dict(code=200,taskList=dict(wantedDayNum=5,completeList=[]))
        with self.assertRaises(d.Condition) as error:wanted(j)
        self.assertEqual(error.exception.outcome,'NoAvailableAttempts')

    def test_single_wanted_exact_after_list_changes(self):
        for definition,key,other in [("QUEST-WANTED",10031,10032),("QUEST-SHENYU",11002,11001)]:
            for state in ("present","missing","restored","claimed","exhausted","not-ready"):
                j=job(definition,"quest",values={"taskId":key},options=options(taskAction="claim"))
                j.ctx.record["task"]["curTasks"]=[dict(taskId=key,taskState=0 if state=="not-ready" else 1)]
                j.prepare()
                self.assertEqual(len(j.steps),1)
                self.assertIn(str(key),j.steps[0][0])
                self.assertEqual(j.ctx.calls,[])
                if state=="missing":j.ctx.record["task"]["curTasks"]=[]
                selected=[other] if state in ("missing","restored") else [other,key]
                used=5 if state=="exhausted" else 0
                j.ctx.reply=lambda *_:dict(code=200,items=[],taskList=dict(taskIdList=selected,wantedDayNum=used,
                    completeList=[key] if state=="claimed" else [],shenyu=dict(tasks=selected,freeCnt=used)))
                result=j.execute(0,str(uuid.uuid4()))
                ready=state in ("present","restored","exhausted")
                self.assertEqual(result["status"],"confirmed" if ready else "rejected")
                self.assertEqual(j.ctx.calls[1:],[("scene.taskHandler.handoverTask",{"taskId":key})] if ready else [])
                if state=="missing":self.assertIn("未改做其他任务",result["detail"])

    def test_direct_wanted_does_not_replace_current_assignment(self):
        for definition,target,other in [("QUEST-WANTED",10031,10032),("QUEST-SHENYU",11002,11001)]:
            j=job(definition,"quest",values={"taskId":target},options=options(taskAction="complete"))
            j.ctx.record["task"]["curTasks"]=[dict(taskId=other,taskState=0)]
            j.ctx.reply=lambda *_:dict(code=200,taskList=dict(taskIdList=[target],wantedDayNum=0,
                    completeList=[],shenyu=dict(tasks=[target],freeCnt=0)))
            j.prepare()
            result=j.execute(0,str(uuid.uuid4()))
            self.assertEqual(result["status"],"rejected")
            self.assertEqual(len(j.ctx.calls),1)
            self.assertIn("未接取新任务",result["detail"])

    def test_single_wanted_accept_and_complete_are_independent(self):
        for action in ("accept","complete"):
            j=job("QUEST-WANTED","quest",values={"taskId":10031},options=options(taskAction=action))
            j.ctx.reply=lambda *_:dict(code=200,items=[],taskList=dict(taskIdList=[10032,10031],wantedDayNum=0,completeList=[]))
            hits=[]
            def battle(phases,entrance=0):
                hits.append(phases)
                j.ctx.record['task']['curTasks']=[dict(taskId=10031,taskState=1)]
            j.battle=battle
            j.prepare()
            result=j.execute(0,str(uuid.uuid4()))
            self.assertEqual(result["status"],"confirmed",result)
            self.assertEqual(j.ctx.calls[1],("scene.taskHandler.startTask",{"taskId":10031}))
            self.assertEqual(len(j.ctx.calls),2 if action=="accept" else 3)
            self.assertEqual(len(hits),0 if action=="accept" else 1)
        for invalid in (0,20001,11002):
            j=job("QUEST-WANTED","quest",values={"taskId":invalid})
            with self.assertRaises(d.Condition):j.prepare()
            self.assertEqual(j.ctx.calls,[])

    def test_wanted_rejects_unrelated_classes_and_duplicate_or_invalid_current(self):
        from daily_quests import wanted,wanted_overview
        for divine in (False,True):
            j=job("RCP-018" if divine else "RCP-017")
            wanted_id=11001 if divine else 10031
            tasks=[20001,100039,10031 if divine else 11001]
            j.ctx.reply=lambda *_:dict(code=200,taskList=dict(taskIdList=tasks,wantedDayNum=0,
                completeList=[],shenyu=dict(tasks=tasks,freeCnt=0)))
            branch=wanted_overview(j.ctx)[int(divine)]
            self.assertFalse(any(r["known"] for r in branch["rows"]))
            with patch("daily_quests.complete") as finish:
                with self.assertRaises(d.Condition):wanted(j,divine)
                tasks.append(wanted_id)
                for values in ([0,1],[True],[2]):
                    j.ctx.record["task"]["curTasks"]=[dict(taskId=wanted_id,taskState=v) for v in values]
                    with self.assertRaises(d.Condition):wanted(j,divine)
                finish.assert_not_called()
                j.ctx.record["task"]["curTasks"]=[dict(taskId=wanted_id,taskState=1)]
                wanted(j,divine)
                finish.assert_called_once_with(j,wanted_id,True,True)

    def test_wanted_used_counters_and_vip_sixth_entry_match_original(self):
        for shenyu,vip,used,count in [(False,0,0,5),(False,1,5,6),(True,0,0,5),(True,7,5,6)]:
            j=job('RCP-018' if shenyu else 'RCP-017');j.ctx.scene['user']['vipLevel']=vip;j.prepare();self.assertEqual(len(j.steps),count)
            j.ctx.reply=lambda *_:{'code':200,'taskList':{'taskIdList':[10142],'wantedDayNum':used,'completeList':[],'shenyu':{'tasks':[11001],'freeCnt':used}}}
            with patch('daily_quests.complete') as finish:
                r=j.execute(0,str(uuid.uuid4()));self.assertEqual(r['status'],'confirmed');self.assertEqual(finish.call_args.args[1],11001 if shenyu else 10142)

    def test_alliance_queries_personal_free_counter_before_any_spending(self):
        for used,allowed in [(0,False),(1,False),(1,True)]:
            j=job('BTN-370777457','action',options=options(allowContribution=allowed,contributionBudget=10));j.prepare()
            maxnum=int(d.config('union')[0]['numMax'])
            def response(route,body):
                if route.endswith('getLeagueInfo1'):return {'code':200,'leagueInfo':{'numMax':maxnum}}
                if route.endswith('getUserLeagueInfo'):return {'code':200,'unionBuffDayNum':used,'userInfo':{'totalContribution':20}}
                return {'code':200,'contribution':10 if used else 20}
            j.ctx.reply=response;r=j.execute(0,str(uuid.uuid4()))
            self.assertEqual(r['status'],'rejected' if used and not allowed else 'confirmed')
            self.assertEqual(len(j.ctx.calls),2 if used and not allowed else 3)
            if used and allowed:self.assertEqual(r['costs'],[{'resource':'contribution','amount':10}])

    def _alliance_claim(self, person, receipt, *, ctx=None, budget=0):
        j=job('BTN-370777457','action',ctx=ctx,
              options=options(allowContribution=budget>0,contributionBudget=budget))
        j.prepare()
        def respond(route,body):
            if route.endswith('getLeagueInfo1'):
                return {'code':200,'leagueInfo':{'numMax':int(d.config('union')[0]['numMax'])}}
            if route.endswith('getUserLeagueInfo'):
                return {'code':200,**person}
            self.assertTrue(route.endswith('getLeagueWelfare'))
            return {'code':200,**receipt}
        j.ctx.reply=respond
        return j.execute(0,str(uuid.uuid4()))

    def test_alliance_sparse_free_counter_only_allows_one_free_claim(self):
        for field in ({},{'unionBuffDayNum':'0'}):
            ctx=Context()
            person={'userInfo':{},**field}
            first=self._alliance_claim(person,{},ctx=ctx)
            self.assertEqual((first['status'],first['costs']),('confirmed',[]))
            second=self._alliance_claim(person,{},ctx=ctx)
            self.assertEqual(second['status'],'rejected')
            self.assertEqual(sum(r.endswith('getLeagueWelfare') for r,_ in ctx.calls),1)

    def test_alliance_known_usage_or_invalid_counter_never_grants_unapproved_debit(self):
        for source in ('scene','record','nested'):
            for field in ({},{'unionBuffDayNum':0}):
                ctx=Context()
                person={'userInfo':{'totalContribution':20},**field}
                where={'scene':ctx.scene['user'],'record':ctx.record,'nested':person['userInfo']}[source]
                where['unionBuffDayNum']='1'
                result=self._alliance_claim(person,{'contribution':10},ctx=ctx)
                self.assertEqual(result['status'],'rejected')
                self.assertEqual(len(ctx.calls),2)
        for field in (None,False,'?',-1):
            ctx=Context()
            result=self._alliance_claim({'userInfo':{},'unionBuffDayNum':field},{},ctx=ctx,budget=10)
            self.assertEqual(result['outcome'],'StateUnverified')
            self.assertEqual(len(ctx.calls),2)

    def test_alliance_spending_needs_verified_funds_and_budget(self):
        for funds,budget in ((9,10),(20,9),(None,10)):
            ctx=Context()
            person={'userInfo':{} if funds is None else {'totalContribution':funds},'unionBuffDayNum':1}
            result=self._alliance_claim(person,{},ctx=ctx,budget=budget)
            self.assertEqual(result['status'],'rejected')
            self.assertEqual(len(ctx.calls),2)
        paid=self._alliance_claim({'userInfo':{'totalContribution':'10'},'unionBuffDayNum':'1'},
                                  {'contribution':'0'},budget=10)
        self.assertEqual((paid['status'],paid['costs']),
                         ('confirmed',[{'resource':'contribution','amount':10}]))

    def test_alliance_debit_disagreement_is_not_success_or_retried(self):
        for used,receipt,observed in ((0,{'contribution':10},10),(1,{'contribution':9},11),
                                     (1,{},0),(1,{'contribution':False},0),(1,{'contribution':20},0)):
            ctx=Context()
            person={'userInfo':{'totalContribution':20},'unionBuffDayNum':used}
            result=self._alliance_claim(person,receipt,ctx=ctx,budget=10 if used else 0)
            self.assertEqual((result['status'],result['outcome']),('uncertain','Partial'))
            self.assertEqual(result['costs'],[{'resource':'contribution','amount':observed}] if observed else [])
            self.assertIn('贡献',result['detail'])
            self.assertEqual(len(ctx.calls),3)

    def test_missing_pet_team_is_one_preparation_failure_without_queries_or_battle(self):
        from types import SimpleNamespace
        c=Context();c.record['petList']={'pets':[{'entityId':'owned;普通宠物','level':3}]}
        session=SimpleNamespace(selected=3,daily_scene=c.scene,resources=c.resources,read_resources=lambda _:None)
        tasks=DailyTasks();r=request('BTN-370062317','action',options=options(count=10))
        flow=tasks.prepare(r,session);self.assertEqual(len(flow['steps']),1)
        result=tasks.execute(dict(command='daily-step',runId=str(uuid.uuid4()),executionId=r['executionId'],workflow=flow['key'],step=0),lambda *_:self.fail('must not send'))
        self.assertEqual(result['outcome'],'PetTeamRequired');self.assertEqual(result['status'],'rejected');self.assertEqual(c.calls,[])

    def test_partial_or_duplicate_explicit_pet_team_never_silently_uses_named_team(self):
        from daily_competition import select_team
        for team in (['pet-1','',''],['pet-1','pet-1','pet-3'],['pet-1','pet-2','foreign']):
            with self.assertRaises(d.Condition) as caught:select_team(Context(),team)
            self.assertEqual(caught.exception.outcome,'PetTeamInvalid')

    def test_pet_layout_saved_order_beats_nicknames_manual_beats_game(self):
        from daily_competition import select_team,automatic_team,pets
        c=Context()
        c.record['clientStore']={'petArena':['pet-3','pet-1','pet-2'],'petTrain':['pet-2','pet-3','pet-1']}
        self.assertEqual(select_team(c,['','','']),['pet-3','pet-1','pet-2'])
        self.assertEqual(select_team(c,['pet-2','pet-1','pet-3']),['pet-2','pet-1','pet-3'])
        for p in c.record['petList']['pets']:
            p['entityId']=p['entityId'].split(';')[0]+';普通名字'
        self.assertEqual(automatic_team(c.record,pets(c)),('game',['pet-3','pet-1','pet-2']))
        c.record['clientStore']['petArena']=[]
        self.assertEqual(automatic_team(c.record,pets(c)),('none',[]))

    def test_both_arena_entries_read_fresh_formation_and_verify_each_round(self):
        for identity,kind in [('BTN-370062317','action'),('RCP-003','daily')]:
            c=Context()
            ids=['pet-3','pet-2','pet-1']
            def refresh():
                c.record['clientStore']={'petArena':list(ids)}
                return c.resources
            c.refresh=refresh
            def reply(route,body):
                if route.endswith('getCurRecordRankInfo'):
                    return dict(code=200,curInfo={'petList':[{'eId':'other'}]})
                if route.endswith('getRivalInfo'):
                    return dict(code=200,rivalInfo=[dict(recordId='rival',uid=111,rid=2)])
                return dict(code=200,addPetArenaCoin=100)
            c.reply=reply
            j=job(identity,kind,ctx=c,options=options(count=2))
            j.prepare()
            self.assertEqual(j.execute(0,str(uuid.uuid4()))['status'],'confirmed')
            self.assertEqual([payload['eIdArray'] for route,payload in c.calls if route.endswith('beginBattle')],
                             [[{'eId':i} for i in ids]])
            before=len(c.calls)
            c.record['clientStore']['petArena'].reverse()
            self.assertEqual(j.execute(1,str(uuid.uuid4()))['outcome'],'PetTeamInvalid')
            self.assertEqual(len(c.calls),before)
            self.assertFalse(any('saveClientStore' in r for r,v in c.calls))

    def test_broken_game_lineup_cannot_silently_change_participants(self):
        from daily_competition import select_team
        c=Context()
        for bad in (None,False,'[]',{},[1,2,3],['pet-1','pet-2'],['pet-1','pet-1','pet-2'],
                    ['pet-1','pet-2','foreign'],['pet-1','pet-2','pet-3','pet-4']):
            c.record['clientStore']={'petArena':bad}
            with self.assertRaises(d.Condition) as failure: select_team(c,['','',''])
            self.assertEqual(failure.exception.outcome,'PetTeamInvalid')
        c.record['clientStore']={'petArena':['pet-2','pet-1','pet-3']}
        c.record['petList']['pets'][2]['level']=29
        with self.assertRaises(d.Condition) as failure:select_team(c,['','',''])
        self.assertEqual(failure.exception.outcome,'ConditionNotMet')
        self.assertEqual(c.calls,[])

    def test_named_or_selected_owned_pet_team_keeps_exact_entity_ids(self):
        from daily_competition import select_team
        self.assertEqual(select_team(Context(),['','','']),['pet-1','pet-2','pet-3'])
        self.assertEqual(select_team(Context(),['pet-3','pet-2','pet-1']),['pet-3','pet-2','pet-1'])

    def test_pet_list_displays_public_pet_config_name_when_not_renamed(self):
        from daily_competition import pets
        c=Context();c.record['petList']={'pets':[{'id':2000100,'entityId':'pet-id','level':3}]}
        self.assertEqual(pets(c),[{'entityId':'pet-id','name':'鼠仔','level':3}])

    def test_pet_begin_type_rejects_missing_pets_even_on_code200(self):
        for mode in (1,2,'1','2',0):
            j=job('BTN-370062317','action');j.ctx.reply=lambda r,b:{'code':200,'rivalInfo':[{'recordId':'rival','uid':23,'rid':2}]} if r.startswith('rank.') else {'code':200,'type':mode,'addPetArenaCoin':150}
            j.prepare()
            with patch('daily_competition.time.sleep'):result=j.execute(0,str(uuid.uuid4()))
            if mode:
                self.assertEqual(result['status'],'rejected')
                self.assertTrue(j.ctx.calls[-1][0].endswith('beginBattle'))
                self.assertEqual(result['gains'],[])
            else:
                self.assertEqual(result['status'],'confirmed');self.assertIn('本次斗宠积分：150',result['detail']);self.assertTrue(j.ctx.calls[-1][0].endswith('endBattle'))

    def test_rejected_exit_notice_uses_final_end_battle_result(self):
        for identity,kind in [('RCP-002','daily'),('BTN-370062317','action')]:
            j=job(identity,kind)
            j.ctx.reply=lambda r,b:{'code':200,'rivalInfo':[{'recordId':'rival','uid':23,'rid':2}]} if r.startswith('rank.') else {'code':500 if r=='scene.mapHandler.exit' else 200}
            j.prepare()
            with patch('daily_competition.time.sleep'):result=j.execute(0,str(uuid.uuid4()))
            self.assertEqual(result['status'],'confirmed');self.assertIn('500',result['detail'])
            self.assertTrue(j.ctx.calls[-1][0].endswith('endBattle'))

if __name__=='__main__':unittest.main()
