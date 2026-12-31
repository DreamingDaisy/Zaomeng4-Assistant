"""Synthetic, offline regression checks for both liveness entries and the data root."""
import json
import os
import sys
import tempfile
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import official_game_backend as backend
from daily_tasks import DailyTasks, FLOWS
from test_daily_tasks import request


class LivenessTests(unittest.TestCase):
    def test_task_crosses_daily_and_weekly_thresholds_in_one_run(self):
        for key in ('liveness-recipe','liveness-shortcut'):
            for partial in ({},dict(liveness={'dayActivePoint':30})):
                worker=DailyTasks()
                eid=str(uuid4())
                old=dict(tasks={'1':dict(isCompleted=1)},dayActivePoint=20,activePoint=440,
                         dayRewardHistory={},weekRewardHistory={})
                fresh=dict(old,dayActivePoint=30,activePoint=450,tasks={'1':dict(isCompleted=2)})
                record=dict(_id='a',liveness=old)
                reads=[]; sent=[]
                def refresh(force):
                    reads.append(force)
                    if len(reads)>1:
                        record['liveness']=fresh
                session=SimpleNamespace(daily_scene={'curRecord':record},read_resources=refresh)
                def send(route,body):
                    sent.append(body)
                    return dict(code=200, **partial) if len(sent)==1 else dict(code=200,items=[])
                steps=[worker.execute(request(key,i,eid),send,session) for i in range(24)]
                self.assertEqual(sent,[dict(id=1),dict(id=30,type=0),dict(id=450,type=1)])
                self.assertEqual(reads,[True,True])
                self.assertIn('活跃度 +10，今日 30 点，本周 450 点',steps[0]['detail'])

    def test_a_partial_task_table_never_hides_the_next_eligible_task(self):
        key='liveness-shortcut'; eid=str(uuid4()); worker=DailyTasks()
        old=dict(tasks={'1':dict(isCompleted=1),'2':dict(isCompleted=1)},dayActivePoint=20,
                 activePoint=440,dayRewardHistory={},weekRewardHistory={})
        record=dict(_id='a',liveness=old)
        sent=[]
        def refresh(force):
            if sent:
                record['liveness']=dict(old,tasks={'1':dict(isCompleted=2),'2':dict(isCompleted=1)},
                                        dayActivePoint=30,activePoint=450)
        def send(route,body):
            sent.append(body['id'])
            if len(sent)==1:
                return dict(code=200,liveness=dict(old,tasks={'1':dict(isCompleted=2)},
                                                   dayActivePoint=30,activePoint=450))
            return dict(code=200,liveness=dict(old,tasks={'1':dict(isCompleted=2),'2':dict(isCompleted=2)},
                                               dayActivePoint=40,activePoint=460))
        session=SimpleNamespace(daily_scene={'curRecord':record},read_resources=refresh)
        for n in (0,1):
            self.assertEqual(worker.execute(request(key,n,eid),send,session)['status'],'confirmed')
        self.assertEqual(sent,[1,2])

    def test_stale_readback_full_bag_and_changed_save_never_trigger_retry(self):
        for mode in ('full','stale','changed'):
            key='liveness-recipe'; eid=str(uuid4()); worker=DailyTasks()
            record=dict(_id='a',liveness=dict(tasks={'1':dict(isCompleted=1)},dayActivePoint=20))
            if mode=='full':
                record['itemsBag']=dict(itemCount=1,items=[dict(id=100,count=12)])
            sent=[]
            def refresh(force):
                if mode=='changed' and sent:
                    record['_id']='b'
                    record['liveness']=dict(tasks={'1':dict(isCompleted=2)},dayActivePoint=30)
            session=SimpleNamespace(daily_scene={'curRecord':record},read_resources=refresh)
            def send(route,body):
                sent.append(body)
                return dict(code=200)
            step=worker.execute(request(key,0,eid),send,session)
            self.assertEqual(sent,[] if mode=='full' else [dict(id=1)])
            self.assertEqual(step['outcome'],'InsufficientResources' if mode=='full' else 'StateUnverified')
            self.assertEqual(worker.uncertain,mode!='full')

    def run_steps(self, key, state):
        worker = DailyTasks()
        eid = str(uuid4())
        sent = []
        session = SimpleNamespace(daily_scene={'curRecord':{'liveness':state}},read_resources=lambda _:None)
        def send(route,body):
            sent.append((route.split('.')[-1],body['id']))
            if route.endswith('getLivenessPoint'):
                state['tasks'][str(body['id'])]['isCompleted']=2
                state['dayActivePoint']+=10
            return dict(code=200,liveness=state,items=[])
        results=[]
        for i in range(len(FLOWS[key]['steps'])):
            r=worker.execute(request(key,i,eid),send,session)
            results.append(r)
            if r.get('outcome')=='StateUnverified' and not r.get('continueLiveness'): break
        return results,sent

    def test_sparse_and_incomplete_rows_do_not_discard_later_tasks_or_chests(self):
        for key in ('liveness-recipe','liveness-shortcut'):
            for item in (None,{},dict(id=7,isCompleted=1),dict(isCompleted=0)):
                state=dict(tasks={'1':dict(isCompleted=2),'7':dict(isCompleted=1)},
                    dayActivePoint=20,activePoint=450,dayRewardHistory={},weekRewardHistory={})
                if item is not None:state['tasks']['2']=item
                results,sent=self.run_steps(key,state)
                self.assertEqual(len(results),24)
                known=item is None or item==dict(isCompleted=0)
                self.assertEqual(results[1]['outcome'],'LivenessSkipped' if known else 'StateUnverified')
                self.assertEqual(results[1].get('continueLiveness',False),not known)
                self.assertIn('药园浇灌',results[1]['detail'])
                self.assertEqual(sent,[('getLivenessPoint',7),('getReward',30),('getReward',450)])

    def test_incomplete_and_complete_ledgers_do_not_have_the_same_outcome(self):
        for key in ('liveness-recipe','liveness-shortcut'):
            empty=dict(tasks={'1':dict(isCompleted=0)})
            rows,sent=self.run_steps(key,empty)
            self.assertFalse(sent)
            self.assertEqual(len(rows),24)
            self.assertEqual(sum(r.get('continueLiveness',False) for r in rows),23)
            self.assertTrue(all(r['outcome']=='StateUnverified' and r['code']==0 for r in rows[1:]))
            known=dict(tasks={str(i):dict(isCompleted=0) for i in range(1,18)},
                       activePoint=0,dayActivePoint=0,weekRewardHistory={},dayRewardHistory={})
            rows,sent=self.run_steps(key,known)
            self.assertFalse(sent)
            self.assertEqual(len(rows),24)
            self.assertTrue(all(r['outcome']=='LivenessSkipped' and not r.get('continueLiveness') for r in rows))

    def test_three_daily_claims_and_one_chest_without_fourteen_false_warnings(self):
        for key in ('liveness-recipe','liveness-shortcut'):
            state=dict(tasks={str(i):dict(id=i,isCompleted=1) for i in (1,12,14)},
                       dayActivePoint=0,activePoint=30,dayRewardHistory={},weekRewardHistory={})
            rows,sent=self.run_steps(key,state)
            self.assertEqual(len(rows),24)
            self.assertEqual(sent,[('getLivenessPoint',i) for i in (1,12,14)]+[('getReward',30)])
            self.assertEqual(sum(row['status']=='confirmed' for row in rows),4)
            self.assertEqual(sum(row.get('outcome')=='LivenessSkipped' for row in rows),20)
            self.assertFalse(any(row.get('continueLiveness') for row in rows))

    def test_absence_requires_an_identifiable_daily_table(self):
        for tasks, ok in (([],True),({},True),([dict(id=7,isCompleted=0)],True),
                          (None,False),([{}],False),({'1':None},False),
                          ({'01':dict(isCompleted=1)},False),({'2':dict(id=1,isCompleted=1)},False)):
            state=dict(tasks=tasks,dayActivePoint=0,activePoint=0,dayRewardHistory={},weekRewardHistory={})
            rows,sent=self.run_steps('liveness-recipe',state)
            self.assertFalse(sent)
            self.assertEqual(rows[0]['outcome'],'LivenessSkipped' if ok else 'StateUnverified')

    def test_unknown_task_value_does_not_prove_readable_ledger(self):
        rows,sent=self.run_steps('liveness-recipe',dict(tasks={'3':dict(isCompleted=99)}))
        self.assertFalse(sent)
        self.assertEqual(len(rows),1)
        self.assertEqual(rows[0]['outcome'],'StateUnverified')
        self.assertNotIn('continueLiveness',rows[0])

    def test_last_two_tasks_only_collect_points_and_allow_150(self):
        for key in ('liveness-recipe','liveness-shortcut'):
            state=dict(tasks={str(i):dict(id=i,isCompleted=1) for i in (16,17)},
                dayActivePoint=140,activePoint=0,dayRewardHistory={str(n):2 for n in (30,60,90,120)},weekRewardHistory={})
            _,sent=self.run_steps(key,state)
            self.assertEqual(sent,[('getLivenessPoint',17),('getLivenessPoint',16),('getReward',150)])

    def test_wholly_missing_activity_table_stops_safely(self):
        for state in (None,{},dict(tasks=[]),dict(tasks={'2':{}}),
                      dict(tasks={'1':dict(id=2,isCompleted=1)}),
                      dict(tasks=[dict(id=1,isCompleted=1),dict(id=1,isCompleted=2)]),
                      dict(tasks={'1':dict(isCompleted=1),1:dict(isCompleted=2)})):
            results,sent=self.run_steps('liveness-recipe',state)
            self.assertEqual(results[0]['outcome'],'StateUnverified')
            self.assertFalse(sent)

    def test_conflicting_identifiers_do_not_send_claims(self):
        state=dict(tasks=[dict(id=1,isCompleted=1),dict(id=1,isCompleted=0)],
                   dayActivePoint=30,activePoint=450,dayRewardHistory={'30':0,30:1},weekRewardHistory={})
        results,sent=self.run_steps('liveness-recipe',state)
        self.assertEqual(len(results),24)
        self.assertEqual(sent,[('getReward',450)])

    def test_weekly_and_daily_histories_do_not_interfere(self):
        for mark in (0,'0',False,1,2,'1','2',None):
            state=dict(dayActivePoint=30,activePoint=450,dayRewardHistory={'30':mark},weekRewardHistory={})
            _,sent=self.run_steps('liveness-shortcut',state)
            self.assertIn(('getReward',450),sent)
            self.assertEqual(('getReward',30) in sent,mark in (0,'0',False))

    def test_worker_diagnostics_use_explicit_root_or_legacy_default(self):
        with tempfile.TemporaryDirectory() as folder:
            base=Path(folder)
            for location,expected in ((str(base/'模拟档案'),base/'模拟档案'),('relative',base/'UserData')):
                with patch.dict(os.environ,DREAM_ASSISTANT_DATA_DIR=location), patch.object(backend,'__file__',str(base/'backend'/'x.py')):
                    log=backend.install_diagnostics()
                    log('Stage',stage='offline',secret='do-not-log')
                    path=expected/'Diagnostics'/'protocol-wire.json'
                    self.assertEqual(json.loads(path.read_text())['events'][0]['stage'],'offline')
                    self.assertNotIn('do-not-log',path.read_text())
