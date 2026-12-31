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


class EventInventoryTests(unittest.TestCase):
    def setUp(self):
        self.c = Context()
        self.rid = self.c.record['_id']
        self.c.session = SimpleNamespace(selected=3, identities={3:self.rid})
        self.c.bound_rid, self.c.bound_record = 3, self.rid
        self.now = datetime(2026, 12, 27, 0, 2, tzinfo=CHINA)  # Sunday
        self.stamp = int(self.now.timestamp() * 1000)
        self.c.record.update(time=self.stamp)
        self.c.resources.update(rid=3, observedAt=self.stamp)

    def read(self):
        from daily_status import event_inventory
        from datetime import timezone
        projected = event_inventory(self.c, self.now.astimezone(timezone.utc))
        self.assertFalse(self.c.calls)
        self.assertNotIn(self.rid, json.dumps(projected))
        self.assertEqual(set(projected), {'mountLevel', 'horseRemaining', 'gifts', 'stars',
                                        'beastBoxes', 'mazeOpened', 'mazeCooldownUntil', 'mazePrize',
                                        'flowerSeals', 'flowerWeekly', 'rainbowStars'})
        return projected

    def test_inventory_counts_all_stacks_in_the_configured_order(self):
        ids = (165200005,143200003,143200004,143200005,143300006,143200008,
               144000002,144100006,144200008,144300012,144400008,197300007,144500002)
        items = [dict(id=str(item),count=str(n)) for n,item in enumerate(ids,1)]
        items += [dict(id=165200005,count=7)]
        self.c.record.update(itemsBag=dict(items=dict(enumerate(items)),itemCount=60),
                             horseList=dict(horses=[dict(level=38),dict(level='140')],itemCount=8))
        self.assertEqual(self.read(), dict(mountLevel=140,horseRemaining=None,
            gifts=[8,2,3,4,5,6],stars=[7,8,9,10,11],beastBoxes=12,mazeOpened=None,mazeCooldownUntil=None,
            rainbowStars=13,mazePrize=None,flowerSeals=0,flowerWeekly=None))
        self.c.record['itemsBag']=dict(items=[],itemCount=60)
        result=self.read()
        self.assertEqual((result['gifts'],result['stars'],result['beastBoxes']),([0]*6,[0]*5,0))

    def test_missing_or_incomplete_bag_never_becomes_zero(self):
        self.assertTrue(all(v is None for v in self.read().values()))
        row=dict(id=197300007,count=2)
        for bag in (None, {}, dict(items=[]), dict(itemCount=12), dict(itemCount=0,items=[]),
                    dict(itemCount=1,items=[row,row]), dict(itemCount=9,items=[row,{}]),
                    dict(itemCount=9,items=[dict(row,count=True)]),
                    dict(itemCount=9,items=[dict(row,count=2147483647), row])):
            with self.subTest(bag=bag):
                self.c.record['itemsBag']=bag
                view=self.read()
                self.assertIsNone(view['gifts'])
                self.assertIsNone(view['stars'])
                self.assertIsNone(view['beastBoxes'])
        for horses in ([],[dict(level=140),{}],[dict(level=True)],[dict(level=0)],[dict(level=141)]):
            self.c.record['horseList']=dict(horses=horses,itemCount=5)
            self.assertIsNone(self.read()['mountLevel'])

    def test_horse_ledger_matches_day_and_save_only(self):
        ledger={'other_0_horseCollect':0, self.rid+'_6_horseCollect':2}
        self.c.record['everyWeekSetting']=ledger
        self.assertIsNone(self.read()['horseRemaining'])
        for used,remaining in [(0,3),('2',1),(3,0),(4,None),(True,None),(-1,None),(1.5,None)]:
            ledger[self.rid+'_0_horseCollect']=used
            self.assertEqual(self.read()['horseRemaining'],remaining)
        self.c.record.pop('time')
        ledger[self.rid+'_0_horseCollect']=1
        self.assertEqual(self.read()['horseRemaining'],2)
        self.c.resources.pop('observedAt')
        self.assertIsNone(self.read()['horseRemaining'])

    def test_flower_item_and_weekly_view_requires_current_slot_and_valid_quantities(self):
        self.c.record.update(weekBuyGoodsNum=[],itemsBag=dict(items=[dict(id=143200019,count=59)],itemCount=8))
        self.assertEqual(self.read()['flowerSeals'],59)
        self.assertEqual(self.read()['flowerWeekly'],[0,0,0,0])
        self.c.record.update(weekBuyGoodsNum=[dict(itemId=172300001,num=35),dict(itemId=127100004,num=1)])
        self.assertEqual(self.read()['flowerWeekly'],[1,0,35,0])
        self.c.record['time']=self.stamp-86400000
        self.assertIsNone(self.read()['flowerWeekly'])
        self.c.record['time']=self.stamp
        row=dict(itemId=127100004,num=1)
        for bad in ([row,row],None,[dict(row,num=3)],[dict(row,num=True)]):
            self.c.record['weekBuyGoodsNum']=bad
            self.assertIsNone(self.read()['flowerWeekly'])
        for prize,expected in ((197100003,True),('0',False),(None,None),(True,None)):
            self.c.record['treasureInfo']={'itemId':prize}
            self.assertIs(self.read()['mazePrize'],expected)

    def test_maze_only_reports_verified_absolute_cooldown(self):
        info={'openNum':['8',3,1],'nextTime':self.stamp+61000}
        self.c.record['treasureInfo']=info
        self.assertEqual(self.read()['mazeOpened'],[8,3,1])
        self.assertEqual(self.read()['mazeCooldownUntil'],self.stamp+61000)
        for changes in (dict(cdTime=30000),dict(itemId=197100003),dict(nextTime=3),dict(nextTime=True),
                        dict(nextTime=self.stamp-1),dict(nextTime=self.stamp+86400001)):
            self.c.record['treasureInfo']=info|changes
            self.assertIsNone(self.read()['mazeCooldownUntil'])
        for opened in (None,[0],[9],[1,'1'],[True],'1,2',{}):
            self.c.record['treasureInfo']=dict(openNum=opened)
            self.assertIsNone(self.read()['mazeOpened'])
        self.c.record['treasureInfo']=dict(openNum=[])
        self.assertEqual(self.read()['mazeOpened'],[])

    def test_previous_date_and_wrong_slot_do_not_reuse_status(self):
        self.c.record.update(itemsBag=dict(items=[],itemCount=60),
            everyWeekSetting={self.rid+'_0_horseCollect':2},
            treasureInfo=dict(openNum=[2],nextTime=self.stamp+1000))
        for stamp in (self.stamp-86400000,self.stamp+86400000,None):
            self.c.record['time']=stamp
            view=self.read()
            self.assertEqual(view['beastBoxes'],0)
            self.assertIsNone(view['horseRemaining'])
            self.assertIsNone(view['mazeOpened'])
            self.assertIsNone(view['mazeCooldownUntil'])
        self.c.record['time']=self.stamp
        self.c.session.selected=4
        self.assertTrue(all(v is None for v in self.read().values()))
        self.c.session.selected=3
        self.c.session.identities={3:'other'}
        self.assertTrue(all(v is None for v in self.read().values()))
        self.c.session.identities={3:self.rid}
        self.c.resources['rid']=4
        self.assertTrue(all(v is None for v in self.read().values()))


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

    def holiday(self,day=1,hour=14,price=-1,prop=199000337):
        from xml.etree import ElementTree as ET
        from activity_calendar import new_year_windows,NY_BUFFS
        entries=[]
        def add(**fields):
            entry=ET.Element('RECORD')
            for key,value in dict(ticket=price,isNeedCode=-1,childId=-1,rewardId=-1,onlyRecord=0,
                    week='0;1;2;3;4;5;6',roleType='1;2;3;4;5;6;7',**fields).items():
                ET.SubElement(entry,key).text=str(value)
            entries.append(entry)
        add(id=1471,name='2027元旦礼包',type=6,itemType='item',propId=prop,receiveNum=1,
            shelfTime='2017/8/29-00:00:00',underTime='2027/1/1-23:59:59')
        for d in range(1,4):
            add(id=1471+d,name=f'元旦1月{d}号buff',type=1,itemType='buff',propId=-1,receiveNum=-1,
                buffSceneId=';'.join(map(str,NY_BUFFS[d])),shelfTime=f'{2026 if d==1 else 2027}/1/{d}-13:00:00',
                underTime=f'2027/1/{d}-17:00:00')
        actual=windows()
        new_year_windows(actual,entries,b'<root><r><id>1</id><moreBuffActivityId>1472;1473;1474</moreBuffActivityId></r></root>')
        self.c.session.activity_windows=actual
        now=datetime(2027,1,day,hour,tzinfo=CHINA)
        self.c.record.update(giftList=[],itemsBag=dict(itemCount=2,items=[]),time=int(now.timestamp()*1000))
        return now

    def test_new_year_claim_uses_account_and_save_markers_including_late_push(self):
        from daily_status import new_year_status
        now=self.holiday()
        rid=self.c.record['_id']
        def state():
            return new_year_status(self.c,'newyear-gift',now,self.c.session.activity_windows)['state']
        self.gift.accept(dict(rid=rid,activeList={}))
        self.assertEqual(state(),'available')
        self.c.record['activeList']={rid+'_1471':'1','1471':0}
        self.assertEqual(state(),'completed')
        self.c.record['activeList']={'other_1471':1,'1468':1}
        self.assertEqual(state(),'available')
        self.gift.accept(dict(rid='other',activeList={'1471':1}))
        self.assertEqual(state(),'available')
        self.gift.accept(dict(rid=rid,activeList={'1471':True}))
        self.assertEqual(state(),'unknown')
        self.gift.accept(dict(rid=rid,activeList={'1471':1}))
        self.gift.accept(dict(rid=rid,activeList={'1468':0}))
        self.c.record.pop('giftList')
        self.assertEqual(state(),'completed')
        self.assertEqual(self.play('EVENT-1471',now)['outcome'],'AlreadyCompleted')
        self.assertEqual(self.c.calls,[])
        self.c.session.scene_generation=2
        self.assertEqual(state(),'unknown')

    def test_confirmed_new_year_claim_survives_missing_secondary_ledger(self):
        from daily_status import new_year_status
        now=self.holiday()
        rid=self.c.record['_id']
        self.gift.accept(dict(rid=rid,activeList={}))
        self.c.reply=lambda *_:dict(code=200,activeId=1471,propId=199000337)
        self.assertEqual(self.play('EVENT-1471',now)['status'],'confirmed')
        self.c.record.pop('giftList')
        self.assertEqual(new_year_status(self.c,'newyear-gift',now,self.c.session.activity_windows)['state'],'completed')
        self.assertEqual(len(self.c.calls),1)

    def test_new_year_duplicate_response_closes_this_card_without_another_claim(self):
        from daily_status import new_year_status
        now=self.holiday()
        rid=self.c.record['_id']
        self.gift.accept(dict(rid=rid,activeList={}))
        self.c.reply=lambda *_:dict(code=500)
        self.assertEqual(self.play('EVENT-1471',now)['status'],'rejected')
        self.assertEqual(new_year_status(self.c,'newyear-gift',now,self.c.session.activity_windows)['state'],'available')
        self.c.reply=lambda *_:dict(code=500,message='您已经领取过该礼包')
        reply=self.play('EVENT-1471',now)
        self.assertEqual(reply['outcome'],'AlreadyCompleted')
        self.assertFalse(reply['rewards'])
        self.assertEqual(new_year_status(self.c,'newyear-gift',now,self.c.session.activity_windows)['state'],'completed')
        self.assertEqual(self.play('EVENT-1471',now)['outcome'],'AlreadyCompleted')
        self.assertEqual(len(self.c.calls),2)
        self.assertNotIn(('another',1471),self.c.session.confirmed_holiday_gifts)

    def test_v597_free_gift_never_uses_the_paid_store_offer(self):
        now=self.holiday()
        self.c.reply=lambda *_:dict(code=200,activeId=1471,propId=199000337)
        self.assertEqual(self.play('EVENT-1471',now)['status'],'confirmed')
        self.assertEqual(self.play('EVENT-1471',now)['outcome'],'AlreadyCompleted')
        self.assertEqual(self.c.calls,[('scene.playerHandler.rewardGiftByFree',dict(activeId=1471,pNum=1))])

    def test_v597_fails_closed_when_item_price_or_ledger_changes(self):
        for kw in (dict(prop=199400020),dict(price=2027),dict(day=2)):
            self.play('EVENT-1471',self.holiday(**kw))
        now=self.holiday()
        for ledger in (None,[1471],[False],{}):
            self.c.record['giftList']=ledger
            self.play('EVENT-1471',now)
        self.c.record.update(giftList=[],itemsBag=dict(itemCount=1,items=[dict(id=149000001,count=1)]))
        self.play('EVENT-1471',now)
        self.assertFalse(self.c.calls)

    def test_v597_extra_status_rows_are_distinct_and_shared_quota_is_respected(self):
        import daily_status
        now=self.holiday()
        windows=self.c.session.activity_windows
        windows["activity-dungeons"]={2081:[("挑战刑天",now-timedelta(days=1),now+timedelta(days=1))]}
        self.c.record.update(copyHistory=[],giftList=[1471])
        data=daily_status.current_events(self.c,now)
        by_id={s["id"]:s["state"] for s in data}
        self.assertEqual((len(data),len(by_id)),(10,10))
        self.assertEqual([by_id[i] for i in ("EVENT-1471","EVENT-1472","369575154")],
                         ["completed","available","available"])
        for stage in (2050,2051,2081):
            self.c.record["copyHistory"]=[dict(id=stage,num=1)]
            self.assertEqual(daily_status.current_events(self.c,now)[-1]["state"],"completed")
        self.assertEqual(daily_status.current_events(self.c,now+timedelta(days=2))[-1]["state"],"closed")

    def test_v597_new_year_and_weekend_are_separate(self):
        for day in range(1,4):
            for hour in (12,17):
                self.play('EVENT-1472',self.holiday(day,hour))
            now=self.holiday(day,13)
            buffs=[dict(buffId=base+day,endTime=60000) for base in (32000,42000,72000)]
            self.c.record.update(giftList=[451],buffs=buffs[:1])
            self.play('EVENT-1472',now)
            self.assertEqual(len(self.c.calls),day-1)
            self.c.record['buffs']=[]
            self.c.reply=lambda *_:dict(code=200,buffs=buffs)
            self.assertEqual(self.play('EVENT-1472',now)['status'],'confirmed')
            self.assertEqual(self.play('EVENT-1472',now)['outcome'],'AlreadyCompleted')
        self.assertEqual([body for route,body in self.c.calls],[dict(activeId=i,pNum=1) for i in (1472,1473,1474)])

    def test_v597_wrong_free_gift_receipt_does_not_count(self):
        now=self.holiday()
        self.c.reply=lambda *_:dict(code=200,propId=199400020)
        self.assertEqual(self.play('EVENT-1471',now)['status'],'uncertain')
        self.assertEqual(len(self.c.calls),1)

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

    def test_integer_and_text_sign_flags_match_display_and_submit(self):
        from daily_status import sign
        key = '2026/12/25'
        for zero, one in ((0, 1), ('0', '1'), ('0', 1), (0, '1')):
            with self.subTest(zero=zero, one=one):
                self.c.calls.clear()
                self.c.scene['user']['yxSign'] = dict(days='0', signDay={key:zero})
                self.c.record['yxSign'] = dict(days=0, signDay={key:0})
                self.c.reply = lambda *_: dict(code=200, yxSign=dict(days=1, signDay={key:one}))
                def status():
                    return sign(self.c.record, self.c.scene['user'], NOW, self.c.session.activity_windows)['state']
                self.assertEqual(status(), 'available')
                self.assertEqual(self.play(SIGN)['status'], 'confirmed')
                self.assertEqual(status(), 'completed')
                self.assertEqual(self.play(SIGN)['outcome'], 'AlreadyCompleted')
                self.assertEqual(len(self.c.calls), 1)

    def test_invalid_and_conflicting_sign_markers_never_submit(self):
        from daily_status import sign
        today = '2026/12/25'
        for value in (False, True, 0.0, 1.0, None, -1, '-1', 2, '2', '01', 'bad', [], {}):
            with self.subTest(value=value):
                self.c.scene['user']['yxSign'] = dict(days=1, signDay={today:value})
                self.assertEqual(sign(self.c.record, self.c.scene['user'], NOW, windows())['state'], 'unknown')
                self.assertEqual(self.play(SIGN)['outcome'], 'StateUnverified')
        self.c.record['yxSign'] = dict(days=1, signDay={today:1})
        self.c.scene['user']['yxSign'] = dict(days=1, signDay={today:'0'})
        self.assertEqual(sign(self.c.record, self.c.scene['user'], NOW, windows())['state'], 'unknown')
        self.assertEqual(self.play(SIGN)['outcome'], 'StateUnverified')
        self.assertFalse(self.c.calls)

    def test_sign_unconfirmed_receipt_does_not_mutate_confirmed_state(self):
        today = '2026/12/25'
        state = dict(days=0, signDay={today:'0'})
        self.c.scene['user']['yxSign'] = state
        for marker in ('0', 0, False, True, 1.0, 'bad', -1, 2, '2', None):
            with self.subTest(marker=marker):
                self.c.calls.clear()
                self.c.reply = lambda *_:dict(code=200, yxSign=dict(signDay={today:marker}))
                self.assertEqual(self.play(SIGN)['status'], 'uncertain')
                self.assertEqual(len(self.c.calls), 1)
                self.assertIs(self.c.scene['user']['yxSign'], state)

    def test_gift_readback_aliases_and_display_agree(self):
        from daily_status import gift
        rid = self.c.record['_id']
        for zero, one in (('0','1'), (0,1)):
            with self.subTest(zero=zero):
                self.c.calls.clear()
                self.c.record['activeList'] = {'1468':zero}
                self.gift.accept(dict(rid=rid, activeList={rid+'_1468':zero}))
                self.assertEqual(gift(self.c, NOW, windows())['state'], 'available')
                self.c.reply = lambda *_:dict(code=200, error=json.dumps(dict(activeId=1468,
                    activeList={rid+'_1468':one}, items=[dict(id=105000002,count=1)])))
                self.assertEqual(self.play(GIFT)['status'], 'confirmed')
                self.assertEqual(gift(self.c, NOW, windows())['state'], 'completed')
                self.assertEqual(self.play(GIFT)['outcome'], 'AlreadyCompleted')
                self.assertEqual(len(self.c.calls), 1)

    def test_invalid_or_conflicting_gift_flags_never_submit(self):
        from daily_status import gift
        rid = self.c.record['_id']
        bad = [{'1468':v} for v in (True, False, 1.0, None, -1, 'bad', 2, '2', [], {})]
        bad.append({'1468':1, rid+'_1468': '0'})
        for flags in bad:
            with self.subTest(flags=flags):
                self.gift.accept(dict(rid=rid,activeList=flags))
                self.assertEqual(gift(self.c, NOW, windows())['state'], 'unknown')
                self.assertEqual(self.play(GIFT)['outcome'], 'StateUnverified')
        self.gift.accept(dict(rid=rid,activeList={'1468':0}))
        self.c.record['activeList']={rid+'_1468':1}
        self.assertEqual(gift(self.c, NOW, windows())['state'], 'unknown')
        self.assertEqual(self.play(GIFT)['outcome'], 'StateUnverified')
        self.assertFalse(self.c.calls)

    def test_gift_missing_items_requires_same_save_receipt_or_observation(self):
        from daily_status import gift
        rid = self.c.record['_id']
        for mode in ('same', 'other', 'missing', 'in-reply'):
            with self.subTest(mode=mode):
                self.c.calls.clear()
                self.gift.accept(dict(rid=rid, activeList={'1468':'0'}))
                def receive(*_):
                    if mode in ('same','other'):
                        self.gift.accept(dict(rid=rid if mode=='same' else 'wrong',activeList={'1468':'1'}))
                    grant = dict(activeId=1468)
                    if mode == 'in-reply':
                        grant['activeList'] = {'1468':1}
                    return dict(code=200,error=json.dumps(grant))
                self.c.reply = receive
                result = self.play(GIFT)
                if mode in ('same','in-reply'):
                    self.assertEqual(result['status'], 'confirmed')
                    self.assertIn('奖励明细待核', result['detail'])
                    self.assertEqual(gift(self.c, NOW, windows())['state'], 'completed')
                    self.assertEqual(self.play(GIFT)['outcome'], 'AlreadyCompleted')
                else:
                    self.assertEqual(result['status'], 'uncertain')
                    self.assertEqual(gift(self.c, NOW, windows())['state'], 'available')
                self.assertEqual(len(self.c.calls), 1)

    def test_free_claim_costs_and_conflicting_receipts_stop_before_marking(self):
        rid = self.c.record['_id']
        self.gift.accept(dict(rid=rid, activeList={'1468':'0'}))
        for field in [dict(activeList={'1468':'0'}),dict(activeList={'1468':True}),
                      dict(removeItems=[1]),dict(consume=[1]),dict(code=400)]:
            with self.subTest(field=field):
                self.c.calls.clear()
                self.c.reply=lambda *_: dict(code=200,error=json.dumps(
                    dict(activeId=1468,items=[dict(id=105000002,count=1)],**field)))
                self.assertEqual(self.play(GIFT)['status'], 'uncertain')
                self.assertEqual(self.gift.read(rid), {'1468':'0'})
                self.assertEqual(len(self.c.calls), 1)
        self.c.reply=lambda *_:dict(code=200,removeItems=[1],error=json.dumps(
            dict(activeId=1468,items=[dict(id=105000002,count=1)])))
        self.assertEqual(self.play(GIFT)['status'], 'uncertain')
        self.assertEqual(self.gift.read(rid), {'1468':'0'})
        self.c.reply=lambda *_:dict(code=200,consume=[1],yxSign=dict(signDay={'2026/12/25':1}))
        self.assertEqual(self.play(SIGN)['status'], 'uncertain')
        self.assertNotIn('yxSign', self.c.scene['user'])

    def test_closed_schedules_override_stale_claim_records(self):
        from daily_status import gift, sign
        self.gift.accept(dict(rid=self.c.record['_id'], activeList={'1468':'1'}))
        self.c.scene['user']['yxSign'] = dict(days=1,signDay={'2026/12/25':1})
        self.assertEqual(gift(self.c, NOW+timedelta(days=7), windows())['state'], 'closed')
        self.assertEqual(sign(self.c.record,self.c.scene['user'],NOW+timedelta(days=27),windows())['state'], 'closed')
        self.assertEqual(gift(self.c, NOW, {})['state'], 'unknown')
        self.assertEqual(sign(self.c.record,self.c.scene['user'],NOW,{})['state'], 'unknown')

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
