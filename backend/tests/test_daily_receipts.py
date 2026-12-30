"""Offline callback, repeat and current-save checks for daily jobs."""
import sys
import unittest
from pathlib import Path
from types import SimpleNamespace
from uuid import uuid4
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import daily_runtime as runtime
from daily_tasks import DailyTasks
from test_daily_operations import Context as Sample, job, options, request
from test_daily_tasks import request as step

FIRE = 105700004
PRICE = 5_000_000
SHOP = 'scene.itemHandler.generalShop'
ACCEPT = 'scene.taskHandler.startTask'
CLAIM = 'scene.taskHandler.handoverTask'


class Peer:
    """Synthetic user and record, with separate direct and readback balances."""
    def __init__(self):
        sample = Sample()
        self.record = sample.record
        self.record.update(spirit=4*PRICE, copyHistory=[dict(id=n, num=1) for n in (1, 65, 2002, 2014, 9001)],
                           itemsBag=dict(itemCount=25, items=[dict(id=FIRE, count=3)]))
        self.record['task'].update(oldTasks=[110070], dailyTasks=[], dailyTasksNum=0)
        sample.resources['values']['souls'] = self.record['spirit']
        sample.scene['user'].update(arenaChallengeNum=10, petArenaChallengeNum=10)
        self.calls = []
        self.returned = dict(code=200)
        self.readback = self.late = None
        self.readbacks = 0
        self.session = SimpleNamespace(selected=0, daily_scene=sample.scene, resources=sample.resources,
                                       daily_tasks=DailyTasks(), connection=SimpleNamespace(request=self.send),
                                       read_resources=self.refresh, capture_record=self.capture,
                                       activity_windows={'shop-offers': frozenset({45})})
        self.ctx = runtime.Context(self.session)

    def send(self, route, body, **kwargs):
        self.calls.append((route, body))
        if route.endswith('getAllTop1'):
            return dict(code=200, data={'a': dict(uid=101), 'b': dict(uid=102)})
        if route.endswith('getRivalInfo'):
            return dict(code=200, rivalInfo=[dict(recordId='rival', uid=105, rid=3)])
        if route.endswith(('getCurRecordRankInfo', 'getNpcChangeInfo')):
            return dict(code=200)
        if isinstance(self.returned, Exception):
            raise self.returned
        return self.returned

    def refresh(self, force):
        if self.calls:
            self.readbacks += 1
            if self.readback:
                self.readback()

    def observe(self, *, qty=4, balance=3*PRICE):
        self.record['itemsBag']['items'][0]['count'] = qty
        self.record['spirit'] = self.ctx.resources['values']['souls'] = balance

    def capture(self, wait, fields, *, wait_for_task_update=False):
        if wait_for_task_update and wait and self.late:
            self.late()

    def prepare(self, name, kind='daily', count=2, **kw):
        j = job(name, kind, ctx=self.ctx, options=options(count=count), **kw)
        j.prepare()
        return j

    def fire(self):
        return self.prepare('BTN-371240294', 'action')

    def quest(self, key=20002, action='accept', branch='QUEST-DAILY'):
        q = request(branch, 'quest', values={'taskId': key}, options=options(taskAction=action))
        worker = self.session.daily_tasks
        flow = worker.prepare(q, self.session)
        return worker.execute(step(flow['key'], 0, q['executionId']), self.send, self.session)


def run(j, index=0):
    return j.execute(index, str(uuid4()))


class DailyReceiptTests(unittest.TestCase):
    def test_price_and_quantity_credited_once_for_each_wallet_shape(self):
        for key in ('spirit', 'totalSpirit', 'add'):
            b = Peer()
            j = b.fire()
            for n in (0, 1):
                balance = (3-n)*PRICE
                b.returned = dict(code=200, goodsId='45', goodsNum=1,
                                  items=[dict(id=FIRE, count=1)])
                b.returned[key] = dict(totalSpirit=balance) if key=='add' else balance
                result = run(j, n)
                self.assertEqual(result['status'], 'confirmed', result)
                self.assertNotIn('stopSameOperation', result)
                self.assertEqual(result['costs'], [dict(resource='souls', amount=PRICE)])
                self.assertEqual(result['rewards'][0]['quantity'], 1)
                self.assertEqual(b.record['spirit'], balance)
                self.assertEqual(b.ctx.resources['values']['souls'], balance)
            self.assertEqual((len(b.calls), b.readbacks), (2, 0))

    def test_inconsistent_receipts_never_project_balances_or_repeat(self):
        for conflict in (dict(goodsId=99), dict(goodsNum=False), dict(itemId=1), dict(itemNum=2),
                         dict(items=[dict(id=FIRE, count=2)]), dict(addItem=dict(id=123, count=1)),
                         dict(itemsBag=dict(itemCount=25, items=[dict(id=FIRE, count=3)])),
                         dict(totalSpirit=2*PRICE), dict(add=dict(totalSpirit=2*PRICE)),
                         dict(spirit=False), dict(gem=2)):
            with self.subTest(conflict=conflict):
                b = Peer()
                j = b.fire()
                b.returned = dict(code=200, goodsId=45, goodsNum=1, spirit=3*PRICE) | conflict
                result = run(j)
                self.assertEqual(result['status'], 'uncertain', result)
                self.assertNotIn('stopSameOperation', result)
                self.assertFalse(result['rewards'])
                self.assertFalse(result['costs'])
                self.assertEqual((b.record['spirit'], b.ctx.resources['values']['souls']), (4*PRICE, 4*PRICE))
                self.assertEqual(b.ctx.current_points(), 1000)
                self.assertEqual(run(j, 1)['outcome'], 'StateUnverified')
                self.assertEqual((len(b.calls), b.readbacks), (1, 0))

    def test_unlimited_offer_optional_fields_and_cumulative_count_require_readback(self):
        for receipt in ({}, dict(goodsId=45), dict(goodsNum=1), dict(totalSpirit=3*PRICE),
                        dict(goodsId=45, goodsNum=0, spirit=3*PRICE), dict(goodsId=45, goodsNum=9)):
            with self.subTest(receipt=receipt):
                b = Peer()
                b.returned.update(receipt)
                b.readback = b.observe
                result = run(b.fire())
                self.assertEqual(result['status'], 'confirmed', result)
                self.assertEqual((len(b.calls),b.readbacks), (1,1))
                self.assertEqual(result['rewards'][0]['itemId'], FIRE)
                self.assertEqual(result['rewards'][0]['quantity'], 1)
                self.assertEqual(result['costs'], [dict(resource='souls', amount=PRICE)])

    def test_cumulative_count_never_counts_previously_confirmed_items_twice(self):
        b = Peer()
        j = b.fire()
        b.returned.update(goodsId=45, goodsNum=1, spirit=3*PRICE)
        self.assertEqual(run(j)['status'], 'confirmed')
        b.returned = dict(code=200, goodsNum=2, goodsId=45)
        b.readback = lambda: b.observe(qty=4, balance=2*PRICE)
        result = run(j, 1)
        self.assertEqual(result['status'], 'uncertain')
        self.assertFalse(result['rewards'])
        self.assertEqual((len(b.calls), b.readbacks), (2, 1))

    def test_second_sparse_receipt_uses_the_first_confirmed_item_and_wallet_as_baseline(self):
        b = Peer()
        j = b.fire()
        b.returned.update(goodsId=45, goodsNum=1, totalSpirit=3*PRICE)
        self.assertEqual(run(j)['status'], 'confirmed')
        b.returned = dict(code=200)
        b.readback = lambda: b.observe(qty=5, balance=2*PRICE)
        result = run(j, 1)
        self.assertEqual(result['status'], 'confirmed', result)
        self.assertEqual((len(b.calls), b.readbacks, j.souls), (2, 1, 2*PRICE))
        self.assertEqual(result['rewards'][0]['quantity'], 1)

    def test_ambiguous_or_changed_save_cannot_confirm_a_purchase(self):
        for fault in ('save', 'record', 'timeout', 'balance', 'wallet-conflict', 'quantity', 'missing-before'):
            with self.subTest(fault=fault):
                b = Peer()
                j = b.fire()
                if fault == 'missing-before':
                    del b.record['itemsBag']
                def observe():
                    if fault == 'timeout':
                        raise TimeoutError()
                    if fault == 'save':
                        b.session.selected = 1
                    if fault == 'record':
                        b.record['_id'] = 'other-save'
                    if fault == 'missing-before':
                        b.record['itemsBag'] = dict(itemCount=25, items=[dict(id=FIRE,count=4)])
                    b.observe(qty=5 if fault=='quantity' else 4, balance=(2 if fault=='balance' else 3)*PRICE)
                    if fault == 'wallet-conflict':
                        b.record['spirit'] = 4*PRICE
                b.readback = observe
                self.assertEqual(run(j)['status'], 'uncertain')
                self.assertNotEqual(run(j,1)['status'], 'confirmed')
                self.assertEqual((len(b.calls),b.readbacks), (1,1))

    def test_first_remote_refusal_blocks_all_later_steps_of_that_job(self):
        for ident,kind,target in [('RCP-012','daily','criticiseTop1Like'), ('BTN-371240294','action','generalShop'),
                                  ('RCP-002','daily','beginBattle'), ('RCP-003','daily','beginBattle'),
                                  ('BTN-370062311','action','beginBattle'), ('BTN-370062317','action','beginBattle')]:
            with self.subTest(ident=ident):
                b = Peer()
                j = b.prepare(ident, kind)
                b.returned = dict(code=500, error='SYNTHETIC_PRIVATE')
                first = run(j)
                self.assertEqual((first['status'],first['code']), ('rejected',500))
                self.assertIs(first.get('stopSameOperation'), True)
                self.assertNotIn('SYNTHETIC_PRIVATE',str(first))
                self.assertIn('已停止',first['detail'])
                self.assertNotIn(j.steps[0][0],first['detail'])
                self.assertEqual(run(j,1)['outcome'], 'StateUnverified')
                self.assertEqual(sum(r.endswith(target) for r,_ in b.calls), 1)

    def test_pet_business_refusal_stops_without_making_up_a_server_code(self):
        for kind in (1,2):
            b = Peer()
            j = b.prepare('RCP-003')
            b.returned = dict(code=200,type=kind)
            first = run(j)
            self.assertEqual((first['status'],first['code'],first['outcome']),('rejected',0,'ConditionNotMet'))
            self.assertIs(first.get('stopSameOperation'), True)
            self.assertEqual(run(j,1)['outcome'], 'StateUnverified')
            self.assertEqual(sum(r.endswith('beginBattle') for r,_ in b.calls), 1)

    def test_local_preflight_does_not_mark_other_entries_as_refused(self):
        b = Peer()
        b.record['copyHistory'] = []
        first = b.quest(20002, 'complete')
        self.assertEqual((first['status'], first['code']), ('rejected', 0))
        self.assertNotIn('stopSameOperation', first)
        b.observe(balance=0)
        result = run(b.fire())
        self.assertEqual(result['outcome'], 'InsufficientResources')
        self.assertNotIn('stopSameOperation', result)
        self.assertFalse(b.calls)

    def test_unrelated_stage_can_continue(self):
        b = Peer()
        j = b.prepare('RCP-001')
        seen = []
        def fight(phases,*args):
            seen.append(phases[0])
            if len(seen)==1:
                raise runtime.Condition('ConditionNotMet',500)
        j.battle = fight
        first = run(j)
        self.assertEqual(first['status'],'rejected')
        self.assertNotIn('stopSameOperation', first)
        self.assertEqual(run(j,1)['status'],'confirmed')
        self.assertNotEqual(seen[0],seen[1])


class QuestReceiptTests(unittest.TestCase):
    def test_full_daily_quota_blocks_only_new_accepts(self):
        for action in ('accept','complete'):
            b = Peer()
            b.record['task']['dailyTasksNum'] = 5
            result = b.quest(action=action)
            self.assertEqual(result['outcome'], 'NoAvailableAttempts', result)
            self.assertFalse(b.calls)
        b = Peer()
        b.record['task'].update(dailyTasksNum=5,curTasks=[dict(taskId=20002,taskState=1)])
        self.assertEqual(b.quest(action='claim')['status'], 'confirmed')
        self.assertEqual(b.calls, [(CLAIM,{'taskId':20002})])
        for vip,used in [(0,None),(0,4),(7,5)]:
            b=Peer()
            b.ctx.scene['user']['vipLevel']=vip
            b.record['task']['dailyTasksNum']=used
            self.assertEqual(b.quest()['status'],'confirmed')
            self.assertEqual(b.calls,[(ACCEPT,{'taskId':20002})])
        b=Peer()
        b.record['task']['dailyTasksNum']=5
        self.assertEqual(b.quest(110071,'accept','QUEST-SIDE')['status'],'confirmed')


    def test_conflicting_assignment_never_starts_a_fight_or_a_claim(self):
        for key,branch in ((20002,'QUEST-DAILY'),(110071,'QUEST-SIDE')):
            for act in ('accept','complete'):
                for data in ([dict(taskId=20004)], [dict(taskId=key)]*2, [dict(taskId=True)], {'id':key}):
                    b = Peer()
                    b.returned.update(taskData=data, totalSpirit=1)
                    r = b.quest(key, act, branch)
                    self.assertEqual(r['status'], 'uncertain', r)
                    self.assertIn('编号',r['detail'])
                    self.assertEqual(b.calls,[(ACCEPT,{'taskId':key})])
                    self.assertEqual(b.ctx.resources['values']['souls'], 4*PRICE)

    def test_acceptance_supports_omitted_list_or_unique_match_with_other_tasks(self):
        for fields in ({}, dict(taskData=[]), dict(taskData=[dict(taskId=20004),dict(taskId='20002')])):
            b = Peer()
            b.returned.update(fields)
            self.assertEqual(b.quest()['status'],'confirmed')
            self.assertEqual(b.calls,[(ACCEPT,{'taskId':20002})])

    def test_explicit_handover_mismatch_does_not_project_items_or_wallet(self):
        for key,branch in ((20002,'QUEST-DAILY'),(110071,'QUEST-SIDE')):
            for other in (True,0,'20004',None):
                b = Peer()
                b.record['task']['curTasks'] = [dict(taskId=key,taskState=1)]
                b.returned.update(taskId=other,items=[dict(id=102000015,count=9)],totalSpirit=12)
                r = b.quest(key,'claim',branch)
                self.assertEqual(r['status'],'uncertain',r)
                self.assertFalse(r['rewards'])
                self.assertIsNone(r['questReceipt'])
                self.assertEqual(b.ctx.resources['values']['souls'],4*PRICE)
                self.assertEqual(b.calls,[(CLAIM,{'taskId':key})])

    def test_late_same_save_confirmation_is_accepted_without_repeating_the_battle(self):
        for mode in ('ready','completed','other','switched'):
            b=Peer()
            b.record['task']['curTasks']=[dict(taskId=20002,taskState=0)]
            b.returned.update(items=[dict(id=102000015,count=2)])
            def late():
                if mode=='completed':
                    b.record['task'].update(dailyTasks=[20002],curTasks=[])
                else:
                    b.record['task']['curTasks']=[dict(taskId=20004 if mode=='other' else 20002,taskState=1)]
                    if mode=='switched':
                        b.session.selected=1
            b.late=late
            with patch.object(runtime.Job,'battle') as fight:
                r=b.quest(20002,'complete')
                fight.assert_called_once()
            self.assertEqual([route for route,_ in b.calls],[CLAIM] if mode=='ready' else [])
            self.assertEqual(r['status']=='confirmed',mode in ('ready','completed'),r)

    def test_ineligible_other_save_is_not_already_completed(self):
        for key,branch,field,value,why in (
                (20002,'QUEST-DAILY','p1',{'level':20},'29 级'),
                (20002,'QUEST-DAILY','copyHistory',[],'#2002'),
                (110071,'QUEST-SIDE','copyHistory',[],'#65'),
                (110071,'QUEST-SIDE','task',dict(oldTasks=[]),'#110070'),
                (20002,'QUEST-DAILY','p1',{},'未核实'),
                (20002,'QUEST-DAILY','task',None,'未核实'),
                (999999,'QUEST-DAILY','task',None,'类别'),
                (20002,'QUEST-SIDE','task',None,'类别'),
                (20001,'QUEST-DAILY','p1',{'level':120},'已关闭')):
            with self.subTest(key=key, why=why):
                b = Peer()
                b.record[field] = value
                r = b.quest(key,'complete',branch)
                self.assertNotEqual(r.get('outcome'),'AlreadyCompleted',r)
                self.assertEqual(r['status'],'rejected')
                self.assertIn(why,r['detail'])
                self.assertFalse(b.calls)

    def test_only_actual_completion_records_are_skipped_as_already_done(self):
        for key,branch,field in ((20002,'QUEST-DAILY','dailyTasks'),(110071,'QUEST-SIDE','oldTasks')):
            b = Peer()
            b.record['task'][field] = [key]
            b.record['copyHistory'] = []
            result = b.quest(key,'complete',branch)
            self.assertEqual(result['outcome'],'AlreadyCompleted',result)
            self.assertIn('交付记录',result['detail'])
            self.assertFalse(b.calls)

    def test_missing_evidence_and_empty_overview_are_not_completed(self):
        b = Peer()
        del b.record['copyHistory']
        r = b.quest(20002,'complete')
        self.assertEqual(r['outcome'],'StateUnverified',r)
        b = Peer()
        b.record.update(p1=dict(level=1),copyHistory=[])
        r = b.quest(0,'complete')
        self.assertEqual(r['outcome'],'ConditionNotMet',r)
        self.assertFalse(b.calls)
