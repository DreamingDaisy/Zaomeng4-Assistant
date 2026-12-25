"""Offline replays of the two V59.6 event paths and normal clears."""
import json
import unittest
import uuid
from datetime import datetime, timedelta
from types import SimpleNamespace
from unittest.mock import patch

from test_daily_operations import Context, job, request, options, settings
from test_daily_battle_pipeline import SceneContext
from test_activity_execution import resources, request as dungeon_request
from activity_calendar import CHINA, YX_START, parse
from official_game_backend import GiftObservation
import daily_runtime as d
import material_trial as m

SIGN = 'EVENT-1465'
GIFT = 'EVENT-1468'
NOW = datetime(2026,12,25,12,tzinfo=CHINA)


def windows(bad_day=False):
    common = ('<a><RECORD><huaHaoYueYuanID>1468</huaHaoYueYuanID>'
              '<yxSign>{"activityId":1465}</yxSign></RECORD></a>')
    sign = '<a>'
    for i in range(28):
        day = YX_START + timedelta(days=i)
        sign += f'<r><id>{i+1+bad_day}</id><signTime>{day.year}/{day.month}/{day.day}</signTime></r>'
    activity = '<a>'
    for aid,name,child,reward,end,only in [
            (1465,'云霄预热签到',-1,-1,'2027/1/20',0),(1468,'圣诞奇遇',30047,51251,'2026/12/31',1)]:
        activity += (f'<r><id>{aid}</id><name>{name}</name><type>12</type><ticket>-1</ticket>'
                     f'<receiveNum>1</receiveNum><propId>-1</propId><isNeedCode>-1</isNeedCode>'
                     f'<childId>{child}</childId><rewardId>{reward}</rewardId><onlyRecord>{only}</onlyRecord>'
                     f'<shelfTime>2026/12/23-00:00:01</shelfTime><underTime>{end}-23:59:59</underTime>'
                     '<week>0;1;2;3;4;5;6</week></r>')
    return parse(activity+'</a>','<i/>',sign+'</a>',common)


class FreeEventTests(unittest.TestCase):
    def setUp(self):
        self.c = Context()
        self.c.record['time'] = int(NOW.timestamp()*1000)
        self.gift = GiftObservation(self.c.record['_id'])
        self.c.session = SimpleNamespace(activity_windows=windows(), connection=SimpleNamespace(gift_observation=self.gift))

    def play(self, identity, now=NOW):
        j = job(identity,'action',ctx=self.c)
        j.prepare()
        self.assertEqual(len(j.steps),1)
        with patch('activity_calendar.datetime') as cal, patch('daily_runtime.datetime',wraps=datetime) as dt:
            cal.now.return_value=dt.now.return_value=now
            return j.execute(0,str(uuid.uuid4()))

    def test_sign_today_only_including_unpadded_january(self):
        for offset in (0,1,8,27):
            now = NOW + timedelta(days=offset-1)
            key = f'{now.year}/{now.month}/{now.day}'
            self.c.record['time'] = int(now.timestamp()*1000)
            self.c.reply = lambda *_:dict(code=200,yxSign=dict(signDay={key:1},days=2),
                                         give=[dict(id=145300001,count=1)])
            self.c.calls.clear()
            result=self.play(SIGN,now)
            self.assertEqual(result['status'],'confirmed',result)
            self.assertEqual(result['rewards'][0]['quantity'],1)
            self.assertEqual(self.play(SIGN,now)['outcome'],'AlreadyCompleted')
            self.assertEqual(self.c.calls,[('scene.holidayHandler.yunXiaoSign',dict(id=offset+1,signed=0))])

    def test_no_makeup_without_today_or_valid_schedule(self):
        for now in [NOW-timedelta(days=2),NOW+timedelta(days=27),NOW.replace(hour=23,minute=59,second=59)]:
            self.c.record['time']=int(now.timestamp()*1000)
            self.assertEqual(self.play(SIGN,now)['status'],'rejected')
        self.c.record['time']=int(NOW.timestamp()*1000)
        self.c.session.activity_windows=windows(bad_day=True)
        self.assertEqual(self.play(SIGN)['outcome'],'StateUnverified')
        self.assertEqual(self.c.calls,[])

    def test_unconfirmed_sign_stops_after_one_request(self):
        self.c.reply=lambda *_:dict(code=200,yxSign=dict(signDay={'2026/12/24':1}))
        self.assertEqual(self.play(SIGN)['status'],'uncertain')
        self.assertEqual(len(self.c.calls),1)

    def test_gift_push_and_nested_receipt(self):
        rid=self.c.record['_id']
        self.gift.accept(dict(type='onSendRecord',message=dict(rid=rid,activeList={})))
        grant=dict(activeId=rid+'_1468',items=[dict(id=i,count=1) for i in [105000002,107100002,150100001,176300007]])
        self.c.reply=lambda *_:dict(code=200,error=json.dumps(grant),gem=1000)
        result=self.play(GIFT)
        self.assertEqual((result['status'],result['pointsSpent'],len(result['rewards'])),('confirmed',0,4))
        self.assertEqual(self.play(GIFT)['outcome'],'AlreadyCompleted')
        self.assertEqual(self.c.calls,[('scene.playerHandler.rewardGiftByFree',{'activeId':1468})])

    def test_wrong_record_used_or_expired_gift_never_sent(self):
        self.gift.accept(dict(rid='wrong',activeList={}))
        self.assertFalse(self.gift.ready.is_set())
        self.gift.accept(dict(rid=self.c.record['_id'],activeList={'1468':1}))
        self.assertEqual(self.play(GIFT)['outcome'],'AlreadyCompleted')
        self.assertEqual(self.play(GIFT,NOW+timedelta(days=7))['outcome'],'NotOpen')
        self.assertEqual(self.c.calls,[])

    def test_server_login_clock_fallback_and_stale_clock_guard(self):
        self.c.record.pop('time')
        self.c.session.login_clock=(int(NOW.timestamp()*1000)-5000,10)
        self.c.reply=lambda *_:dict(code=200,yxSign=dict(signDay={'2026/12/25':1}))
        with patch('daily_runtime.time.monotonic',return_value=15):
            self.assertEqual(self.play(SIGN)['status'],'confirmed')
        with patch('daily_runtime.time.monotonic',return_value=95):
            self.assertEqual(self.play(SIGN)['outcome'],'StateUnverified')
        self.assertEqual(len(self.c.calls),1)

    def test_wrong_gift_receipt_not_confirmed(self):
        self.gift.accept(dict(rid=self.c.record['_id'],activeList={}))
        self.c.reply=lambda *_:dict(code=200,error='{"activeId":30047}')
        self.assertEqual(self.play(GIFT)['status'],'uncertain')
        self.assertEqual(len(self.c.calls),1)

    def test_release_guards(self):
        for identity in (SIGN,GIFT):
            for opts in (options(day=1),options(count=2),options(allowItems=True),options(signed=1)):
                with self.assertRaises(ValueError):
                    d.validate_request(request(identity,'action',options=opts))
            with self.assertRaises(ValueError):
                d.validate_request(request(identity,'action',settings=settings(allowPointCurrency=True,pointBudget=1)))
        self.assertNotIn('scene.holidayHandler.getYXSignReward',d.ROUTES)


class EventClearTests(unittest.TestCase):
    def test_no_ordinary_drops_clear_and_treasure(self):
        for control,mid in [(371299709,1014),(372263364,2173)]:
            trial=m.MaterialTrial()
            calls=[]
            def send(route,body):
                calls.append((route,body))
                if route==m.CREATE:return dict(code=200,drops=dict(id=mid,copyId=2,newDrops=[]))
                if route=='scene.copyHandler.getDungeonTreasure':return dict(code=200,items=[dict(id=103000015,count=3)])
                return dict(code=200)
            req=dungeon_request(control,mid,False)
            self.assertEqual(trial.begin(req,send,resources())['status'],'entered')
            result=trial.settle(req['runId'],send)
            self.assertEqual(result['status'],'confirmed')
            self.assertEqual([b['completed'] for r,b in calls if r==m.SETTLE],[16777217])
            if mid==2173:
                self.assertEqual(calls[-1],('scene.copyHandler.getDungeonTreasure',{'id':2173}))
                self.assertEqual(result['drops'][0]['quantity'],3)
            else:self.assertEqual(calls[-1][0],m.SETTLE)

    def test_all_theme_rotations_clear(self):
        for row in d.config('dungeonthemelist'):
            mid=int(row['dungeon'].split(';')[3])
            c=SceneContext([mid])
            c.query=lambda *_:dict(code=200,id=int(row['id']))
            j=job('RCP-014',ctx=c,settings=settings(doNotClear=False))
            j.values.update(target=3,count=3)
            j.prepare()
            with patch('daily_runtime.time.sleep'):
                for i in range(3):
                    result=j.execute(i,str(uuid.uuid4()))
                    self.assertEqual(result['status'],'confirmed',result)
            self.assertEqual([b['mid'] for r,b in c.calls if r==m.CREATE],[mid]*3)
            self.assertEqual([b['completed'] for r,b in c.calls if r==m.SETTLE],[16777217]*3)
