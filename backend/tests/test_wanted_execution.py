"""Offline bounty regression tests. No network or player data."""
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch
import sys
import unittest
import uuid

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from daily_quests import TASKS, wanted_overview
from daily_runtime import Context, RULES
from daily_tasks import DailyTasks
from material_trial import CREATE, SETTLE, MaterialTrial
from resource_projection import project_resources
from test_daily_operations import Context as Sample, job, options

LOOKUP = 'scene.taskHandler.lookupWantedTask'
DIVINE = 'scene.taskHandler.lookupShenYuWantedTask'
ACCEPT = 'scene.taskHandler.startTask'
CLAIM = 'scene.taskHandler.handoverTask'


class Board:
    def __init__(self, task):
        self.task = task
        self.divine = TASKS[task]['taskClass'] == '4'
        self.lookup = DIVINE if self.divine else LOOKUP
        self.calls = []
        self.maps = []
        self.overrides = {}
        self.map_failures = set()
        self.pool = [task]
        self.used = 0
        self.claimed = []
        self.doubles = []
        self.after = [dict(taskId=str(task), taskState='1')]
        self.late = None
        sample = Sample()
        self.record = sample.record
        self.record['copyHistory'] = [{'id': 9001, 'passNum': 1}]
        self.session = SimpleNamespace(
            daily_scene=sample.scene, resources=sample.resources, selected=0,
            connection=SimpleNamespace(request=self.reply), daily_tasks=DailyTasks(),
            read_resources=lambda *_: None, capture_record=self.capture,
        )

    def capture(self, wait, fields, *, wait_for_task_update=False):
        if wait_for_task_update and wait and self.late:
            self.late()

    def reply(self, route, body):
        self.calls.append(route)
        if route == CREATE:
            self.maps.append(body['mid'])
        if route in (CREATE, SETTLE) and (route, self.maps[-1]) in self.map_failures:
            return dict(code=500)
        if route in self.overrides:
            result = self.overrides[route]
            if isinstance(result, Exception):
                raise result
            return result
        if route in (LOOKUP, DIVINE):
            return dict(code=200, taskList=dict(
                taskIdList=self.pool, wantedDayNum=self.used,
                shenyu=dict(tasks={str(key): {} for key in self.pool}, freeCnt=self.used),
                completeList=self.claimed, doubleReward=self.doubles))
        if route == ACCEPT:
            return dict(code=200, taskData=[dict(taskId=str(body['taskId']))])
        if route == CREATE:
            return dict(code=200, drops=dict(id=body['mid'], copyId=123,
                        newDrops=[dict(monsterId=1, index=0, item={})]))
        if route == SETTLE:
            self.record['task']['curTasks'] = self.after
        if route == CLAIM:
            return dict(code=200, taskId=str(body['taskId']), items=[])
        return dict(code=200)

    def prepare(self, action=None):
        ctx = Context(self.session)
        if action:
            item = job('QUEST-SHENYU' if self.divine else 'QUEST-WANTED', 'quest',
                       ctx=ctx, values={'taskId': self.task}, options=options(taskAction=action))
        else:
            item = job('RCP-018' if self.divine else 'RCP-017', ctx=ctx)
        item.prepare()
        return item

    def run(self, action=None):
        return execute(self.prepare(action))


def execute(item, index=0):
    with patch('daily_runtime.time.sleep'):
        return item.execute(index, str(uuid.uuid4()))


class WantedExecutionTests(unittest.TestCase):
    def test_real_record_observation_waits_for_fresh_same_save_after_settlement(self):
        from official_game_backend import OfficialGameSession, RecordObservation
        for owner in ('synthetic-record', 'another-save'):
            b = Board(10031)
            b.after = [dict(taskId=b.task, taskState=0)]
            b.session.scene_generation = 7
            observation = RecordObservation(b.record['_id'], 7)
            b.session.connection.record_observation = observation
            b.session.capture_record = OfficialGameSession.capture_record.__get__(b.session)
            def arrive(_):
                observation.accept(dict(_id=owner, task=dict(curTasks=[dict(taskId=b.task, taskState=1)])))
            with patch.object(observation.task_ready, 'wait', side_effect=arrive) as wait:
                result = b.run()
            wait.assert_called_once_with(0.6)
            self.assertEqual(b.calls.count(CLAIM), int(owner == b.record['_id']), result)
            self.assertEqual(result['status']=='confirmed', owner == b.record['_id'], result)

    def test_shenyu_9001_prefers_explicit_num_in_ui_and_execution(self):
        for fields, allowed in ((dict(num='0', passNum=1), False),
                                (dict(num='1', passNum=0), True),
                                (dict(num=False, passNum=1), False),
                                (dict(num=None, passNum=1), False),
                                (dict(passNum='2'), True), (dict(passNum=0), False)):
            with self.subTest(fields=fields):
                b = Board(11001)
                b.record['copyHistory'] = [dict(id='9001', **fields), dict(id=2, num=0, passNum=1)]
                projected = project_resources(b.session.daily_scene, 0, 1)
                self.assertEqual(projected['passedMapIds'], [2, 9001] if allowed else [2])
                groups = wanted_overview(Context(b.session))
                self.assertEqual(len(groups), 2 if allowed else 1)
                self.assertEqual(DIVINE in b.calls, allowed)
                b.calls.clear()
                result = b.run('accept')
                self.assertEqual(b.calls, [DIVINE, ACCEPT] if allowed else [])
                self.assertEqual(result['status'], 'confirmed' if allowed else 'rejected')

    def test_each_configured_wanted_target_waits_for_its_own_ready_flag(self):
        for key, row in TASKS.items():
            if row['taskClass'] not in ('3', '4'):
                continue
            with self.subTest(key=key):
                b = Board(key)
                item = b.prepare()
                reply = execute(item)
                self.assertEqual(reply['status'], 'confirmed', reply)
                self.assertEqual(b.calls[:2], [b.lookup, ACCEPT])
                self.assertEqual(b.calls[-2:], [SETTLE, CLAIM])
                self.assertEqual(b.maps, [100013, 100014] if key==13002 else [int(row['dungeonId'])])
                self.assertTrue(item.settings['doNotClear'])

    def test_missing_other_unfinished_and_invalid_states_never_handover(self):
        for key in (10031, 11001):
            for rows in ([], [dict(taskId=key+1, taskState=1)], [dict(taskId=key, taskState=0)],
                         [dict(taskId=key, taskState=True)], [dict(taskId=key)],
                         [dict(taskId=key, taskState=1)]*2):
                with self.subTest(key=key, rows=rows):
                    b = Board(key)
                    b.after = rows
                    reply = b.run()
                    self.assertEqual((reply['status'], reply['outcome']), ('rejected', 'Partial'))
                    self.assertIn('战后核对', reply['detail'])
                    self.assertEqual(b.calls.count(CREATE), 1)
                    self.assertNotIn(CLAIM, b.calls)

    def test_late_task_push_must_match_the_same_save(self):
        for switch in (False, True):
            b = Board(11001)
            b.after = []
            def late():
                b.record['task']['curTasks'] = [dict(taskId=b.task, taskState=1)]
                if switch:
                    b.session.selected = 1
            b.late = late
            result = b.run()
            self.assertEqual(CLAIM in b.calls, not switch)
            self.assertEqual(result['status'], 'rejected' if switch else 'confirmed')

    def test_unfinished_cliff_target_explains_the_remaining_boss(self):
        b = Board(13002)
        b.after = [dict(taskId=b.task, taskState=0)]
        self.assertIn('首领战', b.run()['detail'])
        self.assertNotIn(CLAIM, b.calls)

    def test_cliff_links_both_phases_before_handover_and_stops_on_any_failure(self):
        b = Board(13002)
        self.assertEqual(b.run()['status'], 'confirmed')
        self.assertEqual([r for r in b.calls if r in (CREATE, SETTLE, ACCEPT, CLAIM)],
                         [ACCEPT, CREATE, SETTLE, CREATE, SETTLE, CLAIM])
        for mid in (100013, 100014):
            for route in (CREATE, SETTLE):
                with self.subTest(mid=mid, route=route):
                    b = Board(13002)
                    b.map_failures.add((route, mid))
                    self.assertNotEqual(b.run()['status'], 'confirmed')
                    self.assertEqual(b.maps, [100013] if mid==100013 else [100013, 100014])
                    self.assertNotIn(CLAIM, b.calls)
                    self.assertEqual(b.calls.count(ACCEPT), 1)

    def test_cliff_room_is_not_standalone_and_invalid_links_cannot_accept(self):
        request = dict(runId=str(uuid.uuid4()), mapId=100014, doNotClear=False,
                       allowPointCurrency=False)
        with self.assertRaises(ValueError):
            MaterialTrial(rules=RULES).begin(request, lambda *_: self.fail('standalone boss'))
        for change in (dict(continuation=False), dict(previousMap=100012)):
            b = Board(13002)
            with patch.dict(RULES[100014], change):
                self.assertEqual(b.run()['outcome'], 'SelectionUnavailable')
            self.assertEqual(b.calls, [DIVINE])

    def test_stale_pool_or_completed_assignment_never_repeats_in_a_batch(self):
        for key in (10031, 11001):
            for stale in ('active', 'pool'):
                b = Board(key)
                item = b.prepare()
                self.assertEqual(execute(item)['status'], 'confirmed')
                if stale == 'pool':
                    b.record['task']['curTasks'] = []
                result = execute(item, 1)
                self.assertEqual(result['outcome'], 'StateUnverified')
                self.assertEqual((b.calls.count(CREATE), b.calls.count(CLAIM)), (1, 1))
                self.assertEqual(b.calls.count(ACCEPT), 1)

    def test_shenyu_continues_after_same_save_stale_ready_and_verified_quota(self):
        ids = [12001, 13001, 11001, 12002, 14001]
        for retain in (True, False):
            b = Board(ids[0])
            job = b.prepare()
            for i, identity in enumerate(ids):
                b.pool = ids[:] if retain else ids[i:]
                b.used = i
                b.after = [dict(taskId=identity, taskState=1)]
                result = execute(job, i)
                self.assertEqual(result['status'], 'confirmed', result)
                self.assertIn(f'#{identity}', result['detail'])
            self.assertEqual((b.calls.count(ACCEPT), b.calls.count(CLAIM)), (5, 5))

    def test_shenyu_stale_assignment_needs_a_consistent_same_save_debit(self):
        for mode in ('unchanged', 'two-debits', 'not-ready', 'wrong-save', 'only-old'):
            b = Board(12001)
            job = b.prepare()
            self.assertEqual(execute(job)['status'], 'confirmed')
            b.pool = [12001] if mode == 'only-old' else [12001, 13001]
            b.used = {'unchanged':0, 'two-debits':2}.get(mode, 1)
            if mode == 'not-ready':
                b.record['task']['curTasks'][0]['taskState'] = 0
            if mode == 'wrong-save':
                b.session.read_resources = lambda *_: setattr(b.session, 'selected', 2)
            result = execute(job, 1)
            self.assertNotEqual(result['status'], 'confirmed', (mode, result))
            self.assertEqual((b.calls.count(ACCEPT),b.calls.count(CLAIM)), (1,1))

    def test_shenyu_rechecks_current_assignment_before_selecting_from_pool(self):
        b = Board(12001)
        job = b.prepare()
        self.assertEqual(execute(job)['status'], 'confirmed')
        b.pool = [13001, 11001]
        b.used = 1
        def late():
            b.record['task']['curTasks'] = [dict(taskId=11001,taskState=1)]
        b.late = late
        answer = execute(job, 1)
        self.assertEqual(answer['status'],'confirmed',answer)
        self.assertIn('#11001',answer['detail'])
        self.assertEqual((b.calls.count(ACCEPT),b.calls.count(CLAIM)),(1,2))

    def test_batch_can_advance_after_a_confirmed_handover(self):
        b = Board(10031)
        b.pool.append(10032)
        item = b.prepare()
        self.assertEqual(execute(item)['status'], 'confirmed')
        b.claimed.append(b.task)
        b.used += 1
        b.after = [dict(taskId=10032, taskState=1)]
        self.assertEqual(execute(item, 1)['status'], 'confirmed')
        self.assertEqual(b.calls.count(CLAIM), 2)

    def test_attempts_are_charged_per_board_and_accepted_tasks_resume_at_cap(self):
        for key in (10031, 11001):
            b = Board(key)
            b.used, b.doubles = 4, [key]
            groups = wanted_overview(Context(b.session))
            self.assertEqual(groups[int(b.divine)]['doubleRewardIds'], [key])
            result = b.run('accept')
            self.assertEqual(ACCEPT in b.calls, b.divine)
            self.assertEqual(result['status'], 'confirmed' if b.divine else 'rejected')
            self.assertNotIn(CREATE, b.calls)
            b = Board(key)
            b.used = 5
            b.record['task']['curTasks'] = [dict(taskId=key, taskState=0)]
            self.assertEqual(b.run()['status'], 'confirmed')
            self.assertNotIn(ACCEPT, b.calls)
            self.assertEqual(b.calls.count(CLAIM), 1)

    def test_rejections_and_timeouts_explain_the_stage_without_raw_messages(self):
        for key in (10031, 11001):
            for route, text in ((None, '查询列表'), (ACCEPT, '接取'), (CREATE, '进入'),
                                (SETTLE, '结算'), (CLAIM, '交付')):
                for err in (dict(code=500, error='synthetic-private'), TimeoutError('synthetic-private')):
                    with self.subTest(key=key, route=route, error=type(err)):
                        b = Board(key)
                        b.overrides[route or b.lookup] = err
                        item = b.prepare()
                        result = execute(item)
                        self.assertNotEqual(result['status'], 'confirmed')
                        self.assertIn(text, result['detail'])
                        self.assertNotIn('synthetic-private', str(result))
                        before = list(b.calls)
                        self.assertNotEqual(execute(item, 1)['status'], 'confirmed')
                        self.assertEqual(before, b.calls)

    def test_rejection_never_confuses_already_accepted_with_a_completed_task(self):
        for text,label in [('已经接取','已有任务'), ('等待神域悬赏任务刷新','等待刷新'),
                           ('任务未完成','交付条件'), ('参数错误','请求参数')]:
            b = Board(10177)
            b.overrides[ACCEPT] = {'code':500,'error':text+'-private-text'}
            result = b.run()
            self.assertEqual((result['status'],result['outcome']),('rejected','ConditionNotMet'))
            self.assertIn(label,result['detail'])
            self.assertNotIn('private',str(result))
            self.assertEqual(b.calls,[LOOKUP,ACCEPT])

    def test_handover_grants_once_and_ignores_matched_state_for_both_boards(self):
        for identity in (10031,11001,12001,13002):
            b = Board(identity)
            item = dict(id=110000001,count=1)
            b.overrides[CLAIM] = dict(code=200, taskId=str(identity), taskData=[dict(taskId=identity)],
                items=[item],equips=None, addExp='1110340',addSpirit=1792070,totalSpirit=900000000,
                newItem=[dict(id=item['id'],count=52)],shows=[item])
            result = b.run()
            self.assertEqual(result['status'],'confirmed',result)
            self.assertEqual(result['unknownRewardParts'],0)
            self.assertEqual([(d['itemId'],d['quantity']) for d in result['rewards']],[(110000001,1)])
            self.assertEqual(result['gains'],[])
            self.assertEqual(b.calls.count(CLAIM),1)

    def test_task_progress_conflict_keeps_verified_items_with_one_review(self):
        b = Board(11001)
        events = []
        b.session.daily_tasks.trace=lambda name,**kw:events.append((name,kw))
        b.overrides[CLAIM] = dict(code=200,taskId=11001,taskData=[dict(taskId=11002)],
            items=[dict(id=110000001,count=1)],addExp=10000,addSpirit=4)
        result=b.run()
        self.assertEqual(result['status'],'confirmed')
        self.assertEqual(result['gains'],[])
        self.assertEqual(result['unknownRewardParts'],1)
        self.assertTrue(result['partialDropDetails'])
        self.assertEqual({f['reason'] for name,f in events if name=='DailyGrantReview'},{'task-state'})
        self.assertEqual(b.calls.count(CLAIM),1)

    def test_handover_only_reports_items_even_with_experience_and_spirit(self):
        for extra in (dict(spirit=99999,totalSpirit=88888,exp=12345),
                      dict(addExp=555,addSpirit=2000),dict(addExp=None,addSpirit=None)):
            b = Board(10031)
            b.overrides[CLAIM] = dict(dict(code=200,taskId=10031,items=[]),**extra)
            result = b.run()
            self.assertEqual(result['gains'],[])
            self.assertEqual(result['rewards'],[])
            self.assertEqual(result['unknownRewardParts'],0)
            self.assertEqual(b.calls.count(CLAIM),1)

    def test_conflicting_receipts_do_not_start_or_credit_another_task(self):
        for route in (ACCEPT, CLAIM):
            b = Board(10031)
            b.overrides[route] = dict(code=200, taskData=[dict(taskId=10032)],
                                      taskId=10032, items=[dict(id=102000015, num=9)])
            result = b.run()
            self.assertEqual(result['status'], 'uncertain')
            self.assertIn('编号不符', result['detail'])
            self.assertFalse(result['rewards'])
            self.assertEqual(b.calls[-1], route)
