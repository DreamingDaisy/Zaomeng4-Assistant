import unittest, uuid
from datetime import datetime, timezone
from types import SimpleNamespace
from test_daily_operations import job, Context, options
from activity_calendar import parse, blocked, CHINA
import daily_runtime as d

def windows():
    row = '<shelfTime>2026/12/04-00:00:00</shelfTime><underTime>2026/12/13-23:59:59</underTime>'
    return parse(f'<a><r><id>8</id>{row}<week>0;1;2;3;4;5;6</week></r><r><id>451</id><name>周末双倍</name>{row}<week>0;6;5</week></r></a>',
                 '<i><r><name>btn_hhxb</name><content>航海寻宝</content><isClose>0</isClose><activityId>8</activityId></r></i>')

class CalendarTests(unittest.TestCase):
    def test_alchemy_requires_the_known_activity_and_valid_window(self):
        data='<a><r><id>1450</id><name>九转炼丹</name><week>0;1;2;3;4;5;6</week><shelfTime>2026/9/1-00:00:00</shelfTime><underTime>2026/11/11-23:59:59</underTime></r></a>'
        w=parse(data,'<i/>')
        self.assertIsNone(blocked(w,'alchemy',datetime(2026,11,11,23,59,59,tzinfo=CHINA)))
        self.assertIsNotNone(blocked(w,'alchemy',datetime(2026,11,12,tzinfo=CHINA)))
        self.assertNotIn('alchemy',parse(data.replace('九转炼丹','另一期'),'<i/>'))
    def test_ladder_rotation_uses_active_icon_name_not_the_other_season(self):
        dates='<shelfTime>2027/01/01-00:00:00</shelfTime><underTime>2027/12/31-23:59:59</underTime><week>0;1;2;3;4;5;6</week>'
        rows=f'<a><r><id>7</id><name>漫步夏沙</name>{dates}</r><r><id>8</id><name>清明踏青</name>{dates}</r></a>'
        for key,active,inactive in [(7,'summer-ladder','spring-ladder'),(8,'spring-ladder','summer-ladder')]:
            current=parse(rows,f'<i><r><name>cloudLadder</name><content>清明踏青/漫步夏沙</content><isClose>0</isClose><activityId>{key}</activityId></r></i>')
            self.assertIn(active,current)
            self.assertNotIn(inactive,current)
            self.assertEqual(blocked(current,inactive)[0],'StateUnverified')
    def test_public_calendar_is_scoped_and_retains_multiple_windows(self):
        from activity_calendar import public_calendar
        w=windows()
        self.assertEqual(public_calendar({}, {1014}),[])
        _,start,end,_=w['sailing']
        w['activity-dungeons']={1014:[('first',start,end),('return',start,end)],99:[('ignored',start,end)]}
        w['other']=('not shared',start,end,[0])
        public=public_calendar(w,{1014})
        self.assertEqual([x['key'] for x in public].count('map:1014'),2)
        self.assertEqual({x['key'] for x in public},{'sailing','weekend-buff','map:1014'})
        self.assertEqual(next(x for x in public if x['key']=='sailing')['days'],[0,6])
        self.assertEqual(next(x for x in public if x['key']=='weekend-buff')['days'],[0,5,6])
        self.assertTrue(all(set(x)=={'key','start','end','days'} for x in public))

    def test_days(self):
        w=windows()
        for day in (4,5,6,7,12,13,19):
            now=datetime(2026,12,day,tzinfo=CHINA)
            self.assertEqual(blocked(w,'sailing',now) is None,day in (5,6,12,13))
            self.assertEqual(blocked(w,'weekend-buff',now) is None,day in (4,5,6,12,13))
        self.assertIsNone(blocked(w,'sailing',datetime(2026,12,4,16,tzinfo=timezone.utc)))
        self.assertIsNone(blocked(w,'sailing',datetime(2026,12,13,23,59,59,tzinfo=CHINA)))
    def test_missing(self):
        self.assertEqual(blocked({},'maze')[0],'StateUnverified')
        self.assertIsNone(blocked({},'arena'))
    def test_closed_no_submit(self):
        c=Context()
        c.session=SimpleNamespace(activity_windows=windows())
        j=job('BTN-370062319','action',ctx=c,options=options(count=3))
        j.prepare()
        from unittest.mock import patch
        with patch('activity_calendar.datetime') as dt:
            dt.now.return_value=datetime(2026,12,19,tzinfo=CHINA)
            result=j.execute(0,str(uuid.uuid4()))
        self.assertEqual((result['status'],result['outcome'],c.calls),('rejected','NotOpen',[]))
        self.assertIn('结束',result['detail'])
    def test_reason(self):
        events=[]
        s=SimpleNamespace(selected=1,daily_scene={'curRecord':{'_id':'x'}},
            connection=SimpleNamespace(request=lambda *_:{'code':500,'msg':'当前未开放'}),
            daily_tasks=SimpleNamespace(trace=lambda _,**kw:events.append(kw)))
        with self.assertRaises(d.Condition) as err:d.Context(s).query('test',{})
        self.assertEqual(err.exception.outcome,'NotOpen')
        self.assertIn('未开放',events[0]['reason'])
        self.assertEqual(err.exception.detail,events[0]['reason'])


class InformationWindowsTests(unittest.TestCase):
    @staticmethod
    def sample():
        from datetime import timedelta
        from activity_calendar import WEATHER_596, WEEKDAYS, YX_REWARDS, YX_START

        def rows(records):
            return '<records>'+''.join('<RECORD>'+''.join(f'<{k}>{v}</{k}>' for k,v in r.items())+
                                         '</RECORD>' for r in records)+'</records>'

        def event(key,name,end,kind=12,**links):
            return dict(id=key,name=name,type=kind,shelfTime='2017/1/1-00:00:00',
                        underTime=end+'-23:59:59',week='0;1;2;3;4;5;6',**links)

        events = [
            event(560,'凶兽入侵','2027/1/20',7,itemId=197300007),
            event(1464,'坐骑采集--骑装养成','2027/1/3'),
            event(67,'圣诞节副本','2027/1/1',13,childId=68,dungeonId=1014),
            event(68,'圣诞节送礼','2027/1/1',13,childId='1;2;3;4;5'),
            event(1462,'26年12月第1次累计充值','2027/1/6'),
            event(1466,'诛邪挑战第5版','2027/1/6'),
            event(1192,'迷宫寻宝','2027/1/6'),
            event(1465,'云霄预热签到','2027/1/20',ticket=-1,isNeedCode=-1,receiveNum=1,propId=-1,childId=-1,rewardId=-1),
            event(1468,'圣诞奇遇','2026/12/31',ticket=-1,isNeedCode=-1,receiveNum=1,propId=-1,childId=30047,rewardId=51251,onlyRecord=1),
        ]
        for index,(count,item) in enumerate([(1,199000430),(7,199000431),(20,199000579),(29,199000433)]):
            events.append(event(1458+index,f'12月游戏盒签到{count}天','2026/12/31',10 if not index else -1,
                                isNeedCode=1,propId=item,childId='1459;1460;1461' if not index else '-1'))
        buttons = [('btn_xsrq','凶兽入侵',560),('horseCollect','骑装加速养成',1464),
                   ('btn_rnsdj','热闹圣诞节',68),('zhuXie','诛邪',1466),('btn_mg','迷宫寻宝',1192)]
        sign=[]
        for offset,(prop,count) in enumerate(YX_REWARDS):
            day=YX_START+timedelta(days=offset)
            sign.append(dict(id=offset+1,signTime=f'{day.year}/{day.month}/{day.day}',propId=prop,num=count))
        return dict(activity=rows(events),
                    icons=rows(dict(name=n,content=c,activityId=i,isClose=0) for n,c,i in buttons),
                    common=rows([dict(id=1,cancelMazeCD=10000,rechargeClient=1462,rechargeEnd=1799251199000,
                                      huaHaoYueYuanID=1468,yxSign='{"activityId":1465}')]),
                    yx_sign=rows(sign),
                    zhu_xie=rows([dict(id=1,name='魔渊诛邪',activityId=1466,showTime='2026/12/23-23:59:59')]),
                    wanted_weather=rows(dict(id=i,**dict(zip(WEEKDAYS,weather))) for i,weather in enumerate(WEATHER_596,1)))

    def periods(self, tables):
        from activity_calendar import public_calendar
        return {p['key']:p for p in public_calendar(parse(**tables),{1014})}

    def test_maze_requires_same_campaign_and_known_cooldown_fee(self):
        tables=self.sample()
        self.assertIn('maze',self.periods(tables))
        for bad in ('10001','0','', '1.0'):
            changed=dict(tables,common=tables['common'].replace('>10000<',f'>{bad}<'))
            self.assertNotIn('maze',self.periods(changed))
            self.assertIn('recharge-return',self.periods(changed))
        wrong={k:v.replace('>1192<','>1193<') for k,v in tables.items()}
        self.assertNotIn('maze',self.periods(wrong))

    def test_exact_public_info_keys_dates_and_default_days(self):
        periods=self.periods(self.sample())
        for key,start,end in [
                ('beast-invasion','2026-12-24','2027-01-20'), ('horse-collect','2026-12-24','2027-01-03'),
                ('christmas-giving','2026-12-17','2027-01-01'),('recharge-return','2026-12-17','2027-01-06'),
                ('box-sign','2026-12-01','2026-12-31'),('zhuxie-replay','2026-12-24','2027-01-06'),
                ('weather-v596','2026-12-24','2099-12-31'),('yunxiao-rewards','2026-12-24','2027-01-20'),
                ('map:1014','2026-12-17','2027-01-01'),('christmas-gift','2026-12-17','2026-12-31'),
                ('zhu-xie','2026-12-17','2026-12-23')]:
            self.assertEqual(periods[key],dict(key=key,start=start+'T00:00:00+08:00',end=end+'T23:59:59+08:00',days=list(range(7))))
        self.assertEqual(periods['yunxiao-rewards'],dict(periods['yunxiao-sign'], key='yunxiao-rewards'))
        self.assertIn('maze',periods)

    def test_no_link_or_ambiguous_rows_remove_only_affected_card(self):
        for field,source,replacement,missing in (
            ('activity','197300007','197300008','beast-invasion'),
            ('icons','btn_xsrq','other','beast-invasion'),
            ('icons','horseCollect','other','horse-collect'),
            ('activity','坐骑采集--骑装养成','过期活动','horse-collect'),
            ('activity','<childId>68','<childId>69','christmas-giving'),
            ('activity','1;2;3;4;5</childId>','1;2</childId>','christmas-giving'),
            ('common','<rechargeClient>1462','<rechargeClient>1467','recharge-return'),
            ('activity','12月游戏盒签到29天','其他签到','box-sign'),
            ('activity','199000579','199000580','box-sign'),
            ('activity','1459;1460;1461','1459;1461','box-sign'),
            ('activity','诛邪挑战第5版','另一活动','zhuxie-replay'),
            ('icons','<content>诛邪','<content>别期','zhuxie-replay'),
            ('activity','迷宫寻宝','其他活动','maze'),
        ):
            with self.subTest(field=field,source=source):
                tables=self.sample()
                self.assertIn(source,tables[field])
                tables[field]=tables[field].replace(source,replacement,1)
                periods=self.periods(tables)
                self.assertNotIn(missing,periods)
                self.assertIn('yunxiao-sign',periods)
        tables=self.sample()
        tables['activity']=tables['activity'].replace('</records>','<RECORD><id>1464</id></RECORD></records>')
        self.assertNotIn('horse-collect',self.periods(tables))

    def test_yunxiao_preview_is_independent_of_execution(self):
        for before,after in (('150100001','150100002'),('<num>10','<num>9'),('</num>','</num><num>1</num>')):
            tables=self.sample()
            tables['yx_sign']=tables['yx_sign'].replace(before,after,1)
            periods=self.periods(tables)
            self.assertNotIn('yunxiao-rewards',periods)
            self.assertIn('yunxiao-sign',periods)
        tables=self.sample()
        tables['yx_sign']=tables['yx_sign'].replace('2027/1/20','2027/1/21')
        self.assertNotIn('yunxiao-rewards',self.periods(tables))
        self.assertNotIn('yunxiao-sign',self.periods(tables))

    def test_weather_requires_all_cells_and_distinct_hours(self):
        tables=self.sample()
        source=tables['wanted_weather']
        for xml in (None, '<broken>', source.replace('<id>24','<id>23'),
                    source.replace('<saturday>3','<saturday>5',1),source.replace('<sunday>3</sunday>','',1),
                    source.replace('</sunday>','</sunday><sunday>1</sunday>',1)):
            periods=self.periods(dict(tables,wanted_weather=xml))
            self.assertNotIn('weather-v596',periods)
            self.assertIn('horse-collect',periods)

    def test_existing_config_stream_supplies_only_verified_weather(self):
        from unittest.mock import patch
        from official_client_version import _notice_xml
        sample=self.sample()
        entries=[(b'Activity.xml',sample['activity']),(b'ToolTopIcon.xml',sample['icons']),
                 (b'Notice.xml',b'<n/>'),(b'WantedWeather.xml',sample['wanted_weather'])]
        windows={}
        with patch('official_client_version.config_entries',return_value=entries):
            self.assertEqual(_notice_xml(b'fixture',windows),b'<n/>')
            self.assertIn('weather-v596',windows)
        with patch('official_client_version.config_entries',return_value=entries+[entries[-1]]):
            self.assertEqual(_notice_xml(b'fixture',windows),b'<n/>')
            self.assertNotIn('weather-v596',windows)
            self.assertIn('horse-collect',windows)

    def test_replay_starts_after_challenge_and_ends_with_interface(self):
        tables=self.sample()
        tables['zhu_xie']=tables['zhu_xie'].replace('2026/12/23-23:59:59','2026/12/26-17:59:59')
        current=parse(**tables)
        self.assertEqual(self.periods(tables)['zhuxie-replay']['start'],'2026-12-26T18:00:00+08:00')
        self.assertIsNone(blocked(current,'zhu-xie',datetime(2026,12,26,17,59,59,tzinfo=CHINA)))
        at=blocked(current,'zhu-xie',datetime(2026,12,26,18,tzinfo=CHINA))
        self.assertEqual(at[0],'EventClosed')
        self.assertIn('查看回放',at[1])
        self.assertIn('均已结束',blocked(current,'zhu-xie',datetime(2027,1,7,tzinfo=CHINA))[1])
        self.assertIn('均已结束',blocked({},'zhu-xie',datetime(2027,1,7,tzinfo=CHINA))[1])
        tables['zhu_xie']=tables['zhu_xie'].replace('2026/12/26-17:59:59','2027/1/6-23:59:59')
        self.assertNotIn('zhuxie-replay',self.periods(tables))

    def test_calendar_never_moves_a_later_real_start_backwards(self):
        tables=self.sample()
        tables['activity']=tables['activity'].replace('2017/1/1-00:00:00','2026/12/25-12:00:00')
        periods=self.periods(tables)
        self.assertEqual(periods['beast-invasion']['start'],'2026-12-25T12:00:00+08:00')
        self.assertEqual(periods['map:1014']['start'],'2026-12-25T12:00:00+08:00')
        from activity_calendar import public_calendar
        start=datetime(2017,1,1,tzinfo=CHINA)
        end=datetime(2025,12,31,tzinfo=CHINA)
        historical={'activity-dungeons':{1014:[('圣诞节副本',start,end)]}}
        self.assertEqual(public_calendar(historical,{1014})[0]['start'],start.isoformat())
