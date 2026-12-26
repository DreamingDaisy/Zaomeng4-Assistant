"""Offline replay only. The fake server never accesses a game account."""
import json
import sys
import unittest
import uuid
from datetime import date, datetime
from pathlib import Path
from tempfile import TemporaryDirectory
from types import SimpleNamespace
from unittest.mock import patch

sys.path.insert(0,str(Path(__file__).resolve().parent.parent))
import daily_survival as s
import daily_runtime as d
import official_game_backend as backend
from test_daily_operations import Context, job, request, options, settings

QUESTIONS = [1001,2005,2008,3003,3004,3009,4001,4002,4006,5004]
START = (4,5,4,3,4,4)


def state(index=0,day=0,stats=START):
    return dict(code=200,day=day,survivalInfo=dict(currDay=day,curQ=index,question=QUESTIONS,
        isAttk=1,aresult=1 if index<10 else 2,curPoint=0,pointList=[0]*8,rewardList={}),survivalAttr=dict(id=1,born='小猴',**dict(zip(s.STATS,stats))))


def empty():
    return dict(code=200,day=0,survivalInfo={'isAttk':0},survivalAttr={})


def run(j,i):
    return j.execute(i,str(uuid.uuid4()))


class SurvivalTests(unittest.TestCase):
    def setUp(self):
        self.date=patch.object(s,'game_date',return_value=date(2026,12,27)).start()
        self.addCleanup(patch.stopall)

    def prepare(self,replies):
        c=Context()
        c.reply=lambda *_:replies.pop(0)
        j=job('RCP-007',ctx=c)
        j.prepare()
        return j

    def test_idle_results_do_not_require_progress_or_attributes(self):
        for result in (-1, None, 0, 2, 3, True, 1.0):
            with self.subTest(result=result):
                first = dict(code=200, day=0, survivalAttr=None,
                             survivalInfo=dict(isAttk=False, aresult=result, currDay=7, curQ=-1))
                j = self.prepare([first, state()])
                self.assertEqual(run(j, 0)['status'], 'confirmed')
                self.assertEqual(j.ctx.calls, [(s.INFO, {}), (s.BEGIN, dict(day=0, type=1))])

    def test_idle_curr_day_and_missing_report_require_verified_date(self):
        for curr in (-1, None):
            for reported in (-1, None, 5):
                with self.subTest(curr=curr, reported=reported):
                    first = dict(code=200, day=reported,
                                 survivalInfo=dict(isAttk=0, aresult=1, currDay=curr, curQ=None))
                    with patch.object(s, 'fresh_game_time', return_value=datetime(2026,12,27,12)) as clock:
                        j = self.prepare([first, state()])
                    clock.assert_called_once_with(j.ctx)
                    self.assertEqual(run(j, 0)['status'], 'confirmed')
                    self.assertEqual(j.ctx.calls, [(s.INFO, {}), (s.BEGIN, dict(day=0, type=1))])

    def test_used_quota_never_replays_idle_state(self):
        for used in (True, 1):
            for result in (-1, None, 0, 1, 2, 3):
                with self.subTest(used=used, result=result):
                    first = dict(code=200, day=-1, survivalInfo=dict(isAttk=used, aresult=result, currDay=-1))
                    j = self.prepare([first])
                    self.assertEqual(run(j, 0)['outcome'], 'AlreadyCompleted')
                    self.assertEqual(j.ctx.calls, [(s.INFO, {})])

    def test_bad_quota_stops_before_clock_or_begin(self):
        for quota in (None, -1, 2, '0', 0.0, 1.0):
            first = empty()
            first['day'] = -1
            first['survivalInfo']['isAttk'] = quota
            with self.subTest(quota=quota), patch.object(s, 'fresh_game_time') as clock:
                with self.assertRaises(d.Condition) as caught:
                    self.prepare([first])
                self.assertEqual(caught.exception.outcome, 'StateUnverified')
                self.assertEqual(caught.exception.detail, '冒险次数状态格式异常，未开始冒险。')
                clock.assert_not_called()

    def test_invalid_progress_and_clock_always_explain_stop(self):
        for key, value in [('currDay', False), ('currDay', 8), ('curQ', None), ('curQ', -1),
                           ('day', False), ('day', -2), ('day', 8), ('day', -1),
                           ('survivalAttr', None), ('survivalAttr', {})]:
            first = state()
            target = first if key in first else first['survivalInfo']
            target[key] = value
            with self.subTest(key=key, value=value), patch.object(s, 'fresh_game_time', side_effect=d.Condition('StateUnverified')):
                with self.assertRaises(d.Condition) as caught:
                    self.prepare([first])
                self.assertEqual(caught.exception.outcome, 'StateUnverified')
                self.assertTrue(caught.exception.detail)

    def test_trace_only_persists_state_flags_small_numbers_and_types(self):
        with TemporaryDirectory() as temp:
            root = Path(temp)
            with patch.object(backend, '__file__', str(root / 'backend' / 'worker.py')):
                trace = backend.install_diagnostics()
            ctx = Context()
            ctx.session = SimpleNamespace(daily_tasks=SimpleNamespace(trace=trace))
            ctx.reply = lambda *_: dict(code=200, day=-1, survivalAttr={'born':'private'},
                survivalInfo=dict(isAttk=True, aresult=None, currDay='private', curQ=123456789, _id='private'))
            job('RCP-007', ctx=ctx).prepare()
            event, = json.loads((root / 'UserData/Diagnostics/protocol-wire.json').read_text())['events']
            event.pop('elapsedMs')
            self.assertEqual(event, dict(event='SurvivalState', hasDay=True, day=-1, isAttk=True,
                                         aresult=None, currDay='str', curQ='int', hasAttr=True))

    def test_friday_173_byte_missing_day_free_start(self):
        # Synthetic compact JSON matching the observed size and rejection
        # branch. The live wire diagnostic contains no response body.
        self.date.return_value=date(2026,12,25)
        first=dict(code=200,survivalInfo=dict(isAttk=0,curQ=0,aresult=0,currDay=-1,
            curPoint=0,pointList=[0]*8,rewardList={},question=None),survivalAttr={'id':0})
        self.assertEqual(len(json.dumps(first,separators=(',',':')).encode()),173)
        begin=state(day=5);begin.pop('day');begin['gem']=1000
        with patch.object(s,'fresh_game_time',return_value=datetime(2026,12,25,12)):
            j=self.prepare([first,begin])
        self.assertEqual(run(j,0)['status'],'confirmed')
        self.assertEqual(j.ctx.calls,[(s.INFO,{}),(s.BEGIN,{'day':5,'type':1})])

    def test_yesterday_attributes_and_unfinished_old_run_are_not_today(self):
        for index in (4,10):
            old=state(index,day=6)
            old['survivalInfo']['isAttk']=0
            with patch.object(s,'fresh_game_time',return_value=datetime(2026,12,27,12)):
                j=self.prepare([old,state(day=7)])
            self.assertEqual(run(j,0)['status'],'confirmed')
            self.assertEqual(j.ctx.calls[-1],(s.BEGIN,{'day':0,'type':1}))

    def test_missing_day_requires_matching_server_clock(self):
        data=empty();data.pop('day')
        with patch.object(s,'fresh_game_time',return_value=datetime(2026,12,26,23)):
            with self.assertRaises(d.Condition):self.prepare([data])

    def test_no_day_or_stale_day_cannot_override_unknown_clock(self):
        for day in (None,-1,5,False,8):
            data=empty()
            data['day']=day
            with self.assertRaises(d.Condition) as caught:self.prepare([data])
            self.assertTrue(caught.exception.detail)

    def test_confirmed_today_with_yesterdays_role_starts_free_once(self):
        first=state(10,day=6)
        first['day']=7
        first['survivalInfo']['isAttk']=0
        j=self.prepare([first,state(day=7)])
        self.assertEqual(run(j,0)['status'],'confirmed')
        self.assertEqual(j.ctx.calls,[(s.INFO,{}),(s.BEGIN,dict(day=0,type=1))])

    def test_begin_does_not_answer_different_day_or_retry(self):
        j=self.prepare([empty(),state(day=4)])
        self.assertEqual(run(j,0)['status'],'uncertain')
        self.assertEqual(run(j,1)['outcome'],'StateUnverified')
        self.assertEqual(j.ctx.calls,[(s.INFO,{}),(s.BEGIN,dict(day=0,type=1))])

    def test_resume_sunday_seven_without_role_id_and_check_echo(self):
        data=state(8,day=7);data['survivalAttr'].pop('id')
        j=self.prepare([data,dict(code=200,aresult=1,curQuestionId=QUESTIONS[7],rewardTip={})])
        self.assertEqual(run(j,0)['status'],'confirmed')
        self.assertEqual(run(j,1)['status'],'uncertain')
        self.assertEqual(j.ctx.calls[-1][1]['day'],7)
        self.assertEqual([r for r,_ in j.ctx.calls],[s.INFO,s.ANSWER])

    def test_free_sunday_and_ten_dynamic_replies(self):
        replies=[empty(),state()]
        j=self.prepare(replies)
        self.assertEqual(len(j.steps),11)
        self.assertEqual(run(j,0)['status'],'confirmed')
        self.assertEqual(j.ctx.calls,[(s.INFO,{}),(s.BEGIN,dict(day=0,type=1))])
        score,route=s.best_answers(QUESTIONS,START)
        self.assertEqual(score,94)
        stats,total=START,0
        for i,qid in enumerate(QUESTIONS):
            gain,after=s.transition(s.QUESTIONS[qid],stats,route[i])
            changes={k:b-a for k,a,b in zip(s.STATS,stats,after)}
            replies.append(dict(code=200,curQuestionId=qid,answer=route[i],isTrue=True,aresult=1 if i<9 else 2,rewardTip=dict(integral=gain,**changes)))
            result=run(j,i+1)
            self.assertEqual(result['status'],'confirmed',result)
            self.assertEqual(result['pointsSpent'],0)
            self.assertEqual(j.ctx.calls[-1],(s.ANSWER,dict(answer=route[i],day=0)))
            total+=gain
            stats=after
        self.assertIn('累计积分：94',result['detail'])
        self.assertEqual(total,94)
        self.assertEqual(len(j.ctx.calls),12)

    def test_resume_full_state_replans_for_changed_attributes(self):
        attrs=(2,1,9,4,4,6)
        j=self.prepare([state(8),state(9,stats=attrs),state(10)])
        self.assertEqual(len(j.steps),3)
        for i in range(3):self.assertEqual(run(j,i)['status'],'confirmed')
        self.assertEqual([r for r,_ in j.ctx.calls],[s.INFO,s.ANSWER,s.ANSWER])
        self.assertEqual(j.ctx.calls[-1][1]['answer'],s.best_answers(QUESTIONS[9:],attrs)[1][0])

    def test_previous_day_and_unverified_quota_not_submitted(self):
        wrong=state(2);wrong['survivalInfo']['currDay']=6
        missing=empty();missing['survivalInfo'].clear()
        unknown=state(6);unknown['survivalInfo']['question']=[999999]*10
        self.assertEqual(run(self.prepare([wrong]),0)['outcome'],'AlreadyCompleted')
        self.assertEqual(run(self.prepare([state(day=5)]),0)['outcome'],'AlreadyCompleted')
        for data in [missing,unknown,{'code':200}]:
            with self.assertRaises(d.Condition):self.prepare([data])

    def test_finished_does_not_restart(self):
        j=self.prepare([state(10)])
        self.assertEqual(run(j,0)['outcome'],'AlreadyCompleted')
        self.assertEqual(j.ctx.calls,[(s.INFO,{})])

    def test_midnight_stops_without_a_second_action(self):
        j=self.prepare([state(2)])
        run(j,0)
        self.date.return_value=date(2026,12,28)
        self.assertEqual(run(j,1)['outcome'],'StateUnverified')
        self.assertEqual(j.ctx.calls,[(s.INFO,{})])

    def test_bad_progress_no_retry(self):
        for reply in [state(2),state(4),state(3,day=1),dict(code=200),dict(code=200,aresult=1,curQ=2,rewardTip={})]:
            j=self.prepare([state(2),reply])
            run(j,0)
            self.assertEqual(run(j,1)['status'],'uncertain')
            self.assertEqual(len(j.ctx.calls),2)

    def test_early_end_does_not_answer_again(self):
        j=self.prepare([state(7),dict(code=200,aresult=2,rewardTip={'health':-4})])
        run(j,0)
        self.assertEqual(run(j,1)['status'],'confirmed')
        self.assertEqual(run(j,2)['outcome'],'AlreadyCompleted')
        self.assertEqual(len(j.ctx.calls),2)

    def test_string_and_csv_questions_and_string_deltas_complete_friday_resume(self):
        self.date.return_value = date(2026, 12, 25)
        for q_payload in ([str(q) for q in QUESTIONS], ','.join(str(q) for q in QUESTIONS)):
            with self.subTest(q_type=type(q_payload).__name__):
                first = state(0, day=5)
                first['survivalInfo']['question'] = q_payload
                first['survivalAttr'] = dict(id=1, born='小猴', **{k: str(v) for k, v in zip(s.STATS, START)})
                replies = [first]
                j = self.prepare(replies)
                self.assertEqual(len(j.steps), 11)
                self.assertEqual(run(j, 0)['status'], 'confirmed')
                score, route = s.best_answers(QUESTIONS, START)
                stats = START
                for i, qid in enumerate(QUESTIONS):
                    gain, after = s.transition(s.QUESTIONS[qid], stats, route[i])
                    changes = {k: str(b - a) for k, a, b in zip(s.STATS, stats, after)}
                    replies.append(dict(
                        code=200, curQuestionId=str(qid), answer=str(route[i]),
                        isTrue=True, aresult='1' if i < 9 else '2',
                        rewardTip=dict(integral=str(gain), **changes),
                    ))
                    result = run(j, i + 1)
                    self.assertEqual(result['status'], 'confirmed', result)
                    self.assertEqual(j.ctx.calls[-1], (s.ANSWER, dict(answer=route[i], day=5)))
                    stats = after
                self.assertIn(f'累计积分：{score}', result['detail'])

    def test_no_manual_paid_repeat_or_historical_modes(self):
        for opts in (options(day=2),options(answerMode='manual'),options(count=2),options(answers=[2]*10),options(allowItems=True,itemLimit=1)):
            with self.assertRaises(ValueError):d.validate_request(request('RCP-007',options=opts))
        for opts in (settings(allowPointCurrency=True,pointBudget=50),settings(repeatCount=2)):
            with self.assertRaises(ValueError):d.validate_request(request('RCP-007',settings=opts))
