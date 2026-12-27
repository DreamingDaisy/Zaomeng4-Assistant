"""V59.6 regression fixtures. Only synthetic peers, no accounts."""
import ast
import re
import unittest
from datetime import datetime, timedelta
from types import SimpleNamespace
from unittest.mock import patch
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import daily_operations as ops
import daily_quests as quests
import daily_runtime as runtime
import daily_survival as survival
import official_game_backend as backend
import resource_projection as projection
import west_reward as west
from inventory_actions import CompanionTarget
from test_activity_execution import request as dungeon, peer, resources
from test_current_events import NOW, windows
from test_daily_operations import Context, job
from test_survival_daily import state, run

NORMAL = 'scene.taskHandler.lookupWantedTask'
SHENYU = 'scene.taskHandler.lookupShenYuWantedTask'
GIFT = 'scene.playerThirdHandler.getTimeGiftInfo'
RESET = 'scene.playerThirdHandler.returnTime'
CLOCK = 'scene.playerSecondHandler.getCurDateTime'
THEME = 'scene.copyHandler.getDungeonThemeList'
STAMP = int(NOW.timestamp()*1000)


class ProtocolTests(unittest.TestCase):
    def test_route_coverage_including_dynamic_companions_and_arena(self):
        root = Path(backend.__file__).parent
        routes = set()
        for path in [root/'inventory_actions.py', *root.glob('daily_*.py')]:
            for node in ast.walk(ast.parse(path.read_text(encoding='utf-8-sig'))):
                if isinstance(node, ast.Constant) and isinstance(node.value, str):
                    if re.fullmatch(r'[a-zA-Z]+[.][a-zA-Z]+Handler[.][a-zA-Z0-9_]+', node.value):
                        routes.add(node.value)
        for mount in (True, False):
            for player in (0, 1, 2):
                routes.add(CompanionTarget(mount, 'owned', player, {}, (), frozenset()).request()[0])
        for handler, action in [('rankHandler', 'BTN-370062311'), ('rankDoubleHandler', 'BTN-370062311'),
                                ('rankPetHandler', 'BTN-370062317')]:
            j = job(action, 'action')
            if handler == 'rankDoubleHandler':
                j.ctx.record['p2'] = {'level':1}
            j.ctx.reply = lambda *_: dict(code=200, rivalInfo=[dict(uid='4294967295',rid='1',recordId='rival')])
            j.prepare()
            self.assertEqual(run(j, 0)['status'], 'confirmed')
            actual = {route for route, body in j.ctx.calls}
            self.assertTrue({f'scene.{handler}.getCurRecordRankInfo', f'rank.{handler}.getRivalInfo',
                             f'scene.{handler}.beginBattle', f'scene.{handler}.endBattle'} <= actual)
            self.assertEqual(next(b['pkUid'] for _,b in j.ctx.calls if 'pkUid' in b), 4294967295)
            routes.update(actual)
        self.assertFalse(routes - backend.ALLOWED_ROUTES)
        self.assertNotIn('scene.taskHandler.buyWantedTaskNum', backend.ALLOWED_ROUTES)

    def test_normal_and_shenyu_are_independent_free_reads(self):
        c = Context()
        c.record['task'].update(curTasks=[dict(taskId='10185',taskState='1'),dict(taskId=11002.0,taskState=0.0)],
                                dailyTasks=None,oldTasks=None)
        c.record['copyHistory'] = [dict(id='9001',passNum='1')]
        normal = dict(code=200,remainTime='56000',taskList=dict(taskIdList=['10186',10187.0],completeList=['10187'],
                      doubleReward=['10186'],wantedDayNum='5'))
        for tasks in ({'11001':{}}, ['11001'], [11001.0]):
            c.calls.clear()
            c.reply = lambda r,b: normal if r==NORMAL else dict(code=200,now=STAMP,taskList=dict(
                completeList=None,shenyu=dict(freeCnt='5',tasks=tasks)))
            a,b = quests.wanted_overview(c)
            self.assertEqual(c.calls, [(NORMAL,{'isRefresh':1}),(SHENYU,{'force':0})])
            self.assertEqual([r['status'] for r in a['rows']],['open','claimed','ready'])
            self.assertEqual((a['remainTimeMs'],a['doubleRewardIds']), (56000,[10186]))
            self.assertEqual(b['remainTimeMs'], 43200000)
            self.assertEqual([(r['id'],r['status']) for r in b['rows']],[(11001,'open'),(11002,'accepted')])

    def test_locked_or_rejected_shenyu_does_not_block_normal(self):
        c = Context()
        c.record['task']['curTasks'] = None
        c.reply = lambda r,b: dict(code=200,taskList=dict(taskIdList=None,completeList=None,wantedDayNum='0')) if r==NORMAL else dict(code=403)
        for passed in (0,1):
            c.calls.clear()
            c.record['copyHistory'] = [dict(id=9001,passNum=passed)]
            self.assertEqual(quests.wanted_overview(c), [dict(group='normal',used=0,maximum=5,rows=[])])
            self.assertEqual(len(c.calls), 1+passed)

    def test_double_acceptance_and_existing_assignment_at_cap(self):
        j = job('RCP-017')
        data = dict(taskIdList=[10185],wantedDayNum=4,doubleReward=['10185'],completeList=[])
        j.ctx.reply = lambda *_: dict(code=200,taskList=data)
        with patch.object(quests,'complete') as finish:
            with self.assertRaises(runtime.Condition): quests.wanted(j)
            finish.assert_not_called()
            j.ctx.record['task']['curTasks'] = [dict(taskId='10186',taskState='0')]
            data['wantedDayNum'] = 5
            quests.wanted(j)
            finish.assert_called_once_with(j,10186,True,False)

    def test_projection_normalizes_before_duplicate_check(self):
        history = [dict(id='1014',num='2'),dict(id=2068.0,num=1.0)]
        result = projection.project_resources(dict(curRecord=dict(copyHistory=history)),1,STAMP)
        self.assertEqual(next(q['remaining'] for q in result['quotas'] if q['id']==1014),1)
        for row in (dict(id=1014,num=0),dict(id=True,num=1),dict(id=1,num='-1'),dict(id='4294967296',num='1')):
            self.assertIsNone(projection.history_counts(history+[row]))

    def test_daily_fallback_uses_textual_shared_history_without_buying(self):
        from test_daily_battle_pipeline import SceneContext
        ctx = SceneContext([2068])
        ctx.resources['quotas'] = []
        ctx.record['copyHistory'] = [dict(id='2119',num='3')]
        with self.assertRaises(runtime.Condition) as blocked:
            job('RCP-014',ctx=ctx).battle([2068])
        self.assertEqual(blocked.exception.outcome,'PermissionRequired')
        self.assertFalse(ctx.calls)

    def test_level_equity_including_unfinished_and_invalid_counts(self):
        c = Context()
        for level,base in [(79,4),(80,5)]:
            c.record['p1']['level'] = level
            for vip,extra in enumerate((0,0,0,0,1,1,1,2,2)):
                c.scene['user']['vipLevel']=str(vip)
                c.record['task'].update(dailyTasks=None,dailyTasksNum='1')
                self.assertEqual(quests.daily_quota(c),dict(used=1,maximum=base+extra))
        for invalid in (True, '1.0', -1, 10001, 1.2, '１２'):
            c.record['task']['dailyTasksNum']=invalid
            self.assertIsNone(quests.daily_quota(c))

    def test_learn_uses_server_upper_bound_and_spirit(self):
        for days,identity in [(0,1),(9,1),(10,15),(28,15),(29,15),(30,29),(200,29)]:
            j = job()
            created = NOW - timedelta(days=days)
            stamp = int(created.timestamp()*1000) if days%2 else created.isoformat()
            j.ctx.reply = lambda *_: dict(code=200,info=dict(friends={'t':dict(type=1,createTime=stamp)}))
            with patch.object(ops,'fresh_game_time',return_value=NOW):
                ops.learn(j)
            self.assertEqual(j.ctx.calls[-1], ('scene.socialHandler.learnSkill',dict(learnSkillId=identity,gem=0)))

    def test_textual_theme_and_like_ids(self):
        j = job('RCP-014')
        j.ctx.reply = lambda *_: dict(code=200,id='1',data={'a':dict(uid='4294967296'),'b':dict(uid='14')})
        with patch.object(j,'battle') as battle:
            j.values['target']=3
            ops.theme(j)
            battle.assert_called_once_with([2117])
        ops.likes(j)
        self.assertEqual(j.ctx.calls[-1], ('scene.roleRankHandler.criticiseTop1Like',dict(uid=14)))

    def test_survival_text_resume_float_questions_and_partial_null_delta(self):
        first = state(8,'5')
        first['survivalInfo'].update(aresult='1',question=list(map(float,first['survivalInfo']['question'])))
        nxt = state(9,'5')['survivalInfo']
        replies = [first,dict(code=200,survivalInfo=nxt,rewardTip=dict(health=None))]
        j = job('RCP-007')
        j.ctx.reply=lambda *_:replies.pop(0)
        with patch.object(survival,'game_date',return_value=NOW.date()):
            j.prepare()
            self.assertEqual(run(j,0)['status'],'confirmed')
            self.assertEqual(run(j,1)['status'],'confirmed')
        self.assertEqual([r for r,_ in j.ctx.calls],[survival.INFO,survival.ANSWER])
        self.assertIs(type(j.ctx.calls[-1][1]['day']),int)

    def test_reset_preflight_and_uncertain_ack_never_retried(self):
        for ids,level,ack,outcome in [([19],80,None,'AlreadyCompleted'),([1,2,3,4],80,None,'NoAvailableAttempts'),
            ([],59,None,'ConditionNotMet'),([7,'7'],80,None,'StateUnverified'),('7,',80,None,'StateUnverified'),
            ([],80,dict(id=8,returnTimeList=[19]),'Partial'),([7],80,dict(id=19,returnTimeList=[19]),'Partial'),
            ('7,10',80,dict(id='19',returnTimeList=[7,'10',19]),None)]:
            j = job('BTN-372506524','action')
            j.ctx.record['p1']['level']=level
            j.ctx.reply=lambda r,b:dict(code=200,timeGift=dict(returnTimeList=ids)) if r==GIFT else dict(code=200,**ack)
            j.prepare()
            with patch.object(ops,'fresh_game_time',return_value=NOW):
                result=run(j,0)
            self.assertEqual(result['outcome'],outcome,result)
            self.assertEqual(result['status'],'rejected' if ack is None else 'uncertain' if outcome else 'confirmed')
            self.assertEqual([r for r,b in j.ctx.calls],[GIFT] if ack is None else [GIFT,RESET])


class SessionTests(unittest.TestCase):
    def setUp(self):
        s = self.session = backend.OfficialGameSession()
        s.account={'uid':'synthetic'}
        s.selected=1
        s.identities={1:'fixture'}
        s.activity_windows=windows()
        s.resources=resources()
        s.daily_scene=dict(curRecord=dict(_id='fixture',time=STAMP,p1=dict(level='80')),user={})
        self.record=s.daily_scene['curRecord']
        self.calls=[]
        self.responses={CLOCK:dict(code=200,time=STAMP),THEME:dict(code=200,id='1'),
                        GIFT:dict(code=200,timeGift=dict(returnTimeList='7,10'))}
        def request(route,body):
            self.calls.append((route,body))
            return self.responses[route]
        s.connection=SimpleNamespace(connected=True,request=request,west_observation=west.WeeklyObservation('fixture'))
        clock=patch.object(runtime,'datetime',wraps=datetime).start()
        clock.now.return_value=NOW
        self.addCleanup(patch.stopall)

    def test_time_boat_fresh_and_stale_clock_are_read_only(self):
        for stamp,expected in [(STAMP,[GIFT]),(0,[CLOCK,GIFT])]:
            self.record['time']=stamp
            self.calls.clear()
            result=self.session.command(dict(command='time-boat'))
            self.assertEqual(result.pop('session')['selectedRid'],1)
            self.assertEqual(result,dict(open=True,weekday=5,total=4,used=2,remaining=2,resetIds=[7,10],
                                         observedAt=STAMP,playerLevel=80))
            self.assertEqual(self.calls,[(r,{}) for r in expected])

    def test_events_exact_seven_read_only_even_when_open(self):
        s=self.session
        s.connection.gift_observation=backend.GiftObservation('fixture')
        s.connection.gift_observation.accept(dict(rid='fixture',activeList={'fixture_1468':'1'}))
        s.connection.west_observation.accept(dict(type='onSendRecord',message=dict(rid='fixture',
            everyWeekSetting={'fixture_DungeonTreasure_2173':'4','fixture_DungeonTreasure_2127':1})))
        self.record.update(copyHistory=[dict(id='1014',num='2'),dict(id='2068',num=1),dict(id=2119,num='1')],
                           buffs=[dict(buffId='32014',endTime=STAMP+5000)],zhuXie=dict(cur='8'))
        s.daily_scene['user']['yxSign']=dict(days='11',signDay={'2026/12/25':1})
        rows=s.command(dict(command='events-status'))['events']
        self.assertEqual([r['id'] for r in rows],['371299709','372070188','372263364','RCP-014','BTN-370062323','EVENT-1465','EVENT-1468'])
        self.assertEqual([r['remaining'] for r in rows],[1,None,1,1,None,0,0])
        self.assertEqual([r['completed'] for r in rows],[False,False,False,False,False,True,True])
        self.assertEqual(rows[5]['signedDays'],11)
        self.assertEqual(rows[4]['state'],'unknown')
        self.assertTrue(rows[4]['claimBlocked'])
        self.assertEqual(rows[4]['refreshAfterMs'],5000)
        self.assertIn('灵魂、经验',rows[4]['detail'])
        self.assertEqual(self.calls,[(THEME,{})])
        self.assertEqual(west.weekly_used(s.daily_scene['curRecord']),1)

    def test_absent_state_is_unknown_and_cross_save_is_rejected(self):
        s=self.session
        s.connection.west_observation.accept(dict(rid='other',everyWeekSetting={'fixture_DungeonTreasure_2173':1}))
        self.responses[THEME]=dict(code=500)
        rows=s.command(dict(command='events-status'))['events']
        self.assertEqual(rows[1]['state'], 'closed')
        self.assertTrue(all(r['state']=='unknown' and r['remaining'] is None for r in rows if r['id']!='372070188'))
        self.record['_id']='other'
        for command in ('time-boat','events-status'):
            with self.assertRaises(backend.BackendError):s.command(dict(command=command))
        self.assertEqual(self.calls,[(THEME,{})])

    def test_partial_weekend_reply_never_changes_live_buff_cache_or_replays(self):
        from test_daily_tasks import request
        from daily_tasks import FLOWS
        spec=FLOWS['weekend-buff']['steps'][0]
        self.session.activity_windows['weekend-buff']=('周末双倍',NOW-timedelta(days=1),
                                                       NOW+timedelta(days=3),frozenset((0,5,6)))
        previous=[dict(buffId=999,endTime=-1)]
        self.record['buffs']=previous
        self.responses[spec['route']]=dict(code=200,buffs=[dict(buffId=42014,endTime=7200000)])
        invocation=request('weekend-buff')
        result=self.session.command(invocation)['daily']
        self.assertEqual((result['status'],result['outcome']),('uncertain','StateUnverified'))
        self.assertIn('掉宝率、经验未核实',result['detail'])
        self.assertEqual(self.record['buffs'],previous)
        self.assertNotIn('_weekendBuffObservedAt',self.session.daily_scene)
        self.assertEqual(self.session.command(invocation)['daily'],result)
        self.assertEqual(self.calls,[(spec['route'],spec['body'])])

    def test_complete_weekend_reply_updates_status_and_prevents_another_claim(self):
        from test_daily_tasks import request
        from daily_tasks import FLOWS
        spec=FLOWS['weekend-buff']['steps'][0]
        self.session.activity_windows['weekend-buff']=('周末双倍',NOW-timedelta(days=1),
                                                       NOW+timedelta(days=3),frozenset((0,5,6)))
        self.responses[spec['route']]=dict(code=200,buffs=[dict(buffId=k,endTime=7200000)
                                                          for k in (9900131,9900141,9900151)])
        self.assertEqual(self.session.command(request('weekend-buff'))['daily']['status'],'confirmed')
        self.assertEqual(self.session.daily_scene['_weekendBuffObservedAt'],STAMP)
        self.assertEqual(self.session.command(request('weekend-buff'))['daily']['outcome'],'AlreadyCompleted')
        row=self.session.command(dict(command='events-status'))['events'][4]
        self.assertEqual((row['state'],row['completed']),('active',True))
        self.assertEqual(row['refreshAfterMs'],7_200_000)
        self.assertNotIn('claimBlocked',row)
        self.assertEqual(self.calls,[(spec['route'],spec['body']),(THEME,{})])

    def test_weekend_status_after_two_hours_never_claims_or_restarts_the_timer(self):
        s=self.session
        s.activity_windows['weekend-buff']=('周末双倍',NOW-timedelta(days=1),
                                            NOW+timedelta(days=3),frozenset((0,5,6)))
        s.daily_scene['_weekendBuffObservedAt']=STAMP
        self.record['buffs']=[dict(buffId=k,endTime=7_200_000) for k in (9900131,9900141,9900151)]
        for minutes in (115,120,130):
            runtime.datetime.now.return_value=NOW+timedelta(minutes=minutes)
            self.responses[CLOCK]['time']=STAMP+minutes*60_000
            row=s.command(dict(command='events-status'))['events'][4]
            if minutes==115:
                self.assertEqual((row['state'],row['refreshAfterMs']),('active',300_000))
            else:
                self.assertEqual((row['state'],row['badge']),('unknown','加成已过期'))
                self.assertNotIn('refreshAfterMs',row)
        self.assertEqual(self.calls,[(CLOCK,{}),(THEME,{})]*3)
        self.assertEqual(s.daily_scene['_weekendBuffObservedAt'],STAMP)

    def test_treasure_fifth_reward_then_stop_even_with_budget(self):
        s=self.session
        self.record.update(copyHistory=[dict(id=46,num=1)], itemsBag=dict(itemCount=5,items=[]))
        s.connection.request=peer(self.calls)
        s.connection.west_observation.accept(dict(rid='fixture',everyWeekSetting={'fixture_DungeonTreasure_2173':4}))
        req=dungeon(372263364,2173,False)
        self.assertEqual(s.command(req)['trial']['status'],'entered')
        self.assertEqual(s.command(dict(command='material-settle',runId=req['runId']))['trial']['status'],'confirmed')
        req=dungeon(372263364,2173,False,pointBudget=200,expectedPointCost=200)
        req['allowPointCurrency']=True
        self.assertEqual(s.command(req)['trial']['error'],'QuotaExhausted')
        self.assertEqual(sum(r==backend.ROUTE_CREATE for r,b in self.calls),1)
        self.assertFalse(any(r==west.BUY or b.get('costGem') for r,b in self.calls))

    def test_weekly_push_exhausting_during_battle_blocks_claim_and_replay(self):
        s=self.session
        self.record.update(copyHistory=[dict(id=46,num=1)], itemsBag=dict(itemCount=5,items=[]))
        s.connection.request=peer(self.calls)
        key='fixture_DungeonTreasure_2173'
        self.record['everyWeekSetting']={key:4}
        req=dungeon(372263364,2173,False)
        self.assertEqual(s.command(req)['trial']['status'],'entered')
        s.connection.west_observation.accept(dict(rid='fixture',everyWeekSetting={key:5}))
        settle=dict(command='material-settle',runId=req['runId'])
        result=s.command(settle)['trial']
        self.assertEqual(result['status'],'uncertain')
        self.assertEqual(s.command(settle)['trial'],result)
        self.assertEqual(sum(r==backend.ROUTE_SETTLE for r,b in self.calls),1)
        self.assertFalse(any(r in (west.BUY,'scene.copyHandler.getDungeonTreasure') for r,b in self.calls))

    def test_current_events_use_the_same_sparse_weekly_projection_as_material_preflight(self):
        s = self.session
        s.connection.west_observation.accept(dict(_id='fixture', body={}, everyWeekSetting={}))
        row = next(r for r in s.command(dict(command='events-status'))['events'] if r['id']=='372263364')
        self.assertEqual((row['remaining'],row['limit'],row['state']), (5,5,'available'))
        self.assertEqual(s.resources['featureQuotas']['west-reward']['remaining'], 1)
        s.confirmed_weekly_used['fixture',s.scene_week,2173]=2
        row = next(r for r in s.command(dict(command='events-status'))['events'] if r['id']=='372263364')
        self.assertEqual((row['remaining'],row['state']), (None,'unknown'))
        self.assertIn('冲突',row['detail'])
        self.assertFalse(any(r in (west.BUY,backend.ROUTE_CREATE) for r,b in self.calls))

    def test_unverified_treasure_blocks_before_entry(self):
        self.session.connection.west_observation.accept(dict(everyWeekSetting={'fixture_DungeonTreasure_2127':1}))
        self.assertEqual(self.session.command(dungeon(372263364,2173))['trial']['error'],'ResourceUnverified')
        self.assertFalse(self.calls)

    def test_balance_projection_respects_zero_rejection_and_snapshot_age(self):
        s=self.session
        ctx=runtime.Context(s)
        age=s.resources['observedAt']
        self.responses[THEME]=dict(code=200,spirit=500,collectPower=42.7,gem=0)
        ctx.query(THEME,{})
        self.assertEqual((self.record['spirit'],self.record['collectPower'],s.daily_scene['user']['gem']),(500,42,0))
        self.responses[THEME]=dict(code=200,totalSpirit=400)
        s.scene_request(THEME,{})
        self.assertEqual(self.record['spirit'],400)
        self.responses[THEME]=dict(code=200,add=dict(totalSpirit=300))
        s.scene_request(THEME,{})
        self.responses[THEME]=dict(code=500,gem=100,spirit=100)
        ctx.send(THEME,{})
        self.assertEqual([s.resources['values'][k] for k in ('souls','stamina','points')],[300,42,0])
        self.assertEqual(s.resources['observedAt'],age)

    def test_record_observation_merges_task_and_liveness_for_matching_save_only(self):
        obs = backend.RecordObservation('fixture')
        obs.accept(dict(type='onSendRecord', message=dict(rid='other', task=dict(curTasks=[]), liveness=dict(points=10))))
        self.assertFalse(obs.ready.is_set())
        task_payload = dict(curTasks=[], oldTasks=[101], dailyTasks=[], dailyTasksNum=0)
        liveness_payload = dict(points=60)
        obs.accept(dict(type='onSendRecord', message=dict(rid='fixture', task=task_payload, liveness=liveness_payload)))
        self.assertTrue(obs.ready.is_set())
        merged = obs.merge(dict(_id='fixture', spirit=100), wait=0)
        self.assertEqual(merged['task'], task_payload)
        self.assertEqual(merged['liveness'], liveness_payload)
        self.assertNotIn('task', obs.merge(dict(_id='other', spirit=100), wait=0))

    def test_reenter_and_resources_wait_for_async_weekly_and_record_pushes(self):
        import threading
        s = self.session
        s.entry_version = 596
        s.entry_version_expires = 10**12
        s.connection.west_observation = west.WeeklyObservation('fixture')
        s.connection.record_observation = backend.RecordObservation('fixture')
        s.daily_scene['curRecord'].pop('everyWeekSetting', None)
        s.daily_scene['curRecord'].pop('task', None)
        self.responses[backend.ROUTE_LEAVE] = dict(code=200)
        self.responses[backend.ROUTE_ENTRY] = dict(code=200)
        def delayed_push():
            import time
            time.sleep(0.05)
            s.connection.west_observation.accept(dict(type='onSendRecord', message=dict(
                _id='fixture', everyWeekSetting={'fixture_DungeonTreasure_2173': 2})))
            s.connection.record_observation.accept(dict(type='onSendRecord', message=dict(
                rid='fixture', task=dict(dailyTasksNum=1))))
        def scene_request(route, body):
            self.calls.append((route, body))
            if route == backend.ROUTE_SCENE:
                threading.Thread(target=delayed_push, daemon=True).start()
                return dict(code=200, curRecord=dict(_id='fixture', p1=dict(level=80), copyHistory=[]),
                            user=dict(gem=10, vipLevel=0))
            return self.responses[route]
        s.connection.request = scene_request
        snapshot = s.command(dict(command='resources', refresh=True))
        jile = next((q for q in snapshot['resources']['quotas'] if q['id'] == 2173), None)
        self.assertIsNotNone(jile)
        self.assertEqual((jile['used'], jile['remaining'], jile['limit']), (2, 3, 5))
        self.assertEqual(snapshot['resources']['featureQuotas']['daily-quest']['used'], 1)
