"""Offline V59.6 save guards, bounded grants and quota projections."""
from datetime import datetime
from pathlib import Path
from types import SimpleNamespace
import json
import sys
import time
import unittest
from unittest.mock import patch
import uuid
import zlib
import struct

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import activity_calendar as calendar
import daily_competition
import daily_quests
import daily_runtime
import daily_status
import eligibility
import material_trial as trial
import official_client_version
import resource_projection
from daily_tasks import DailyTasks
from reward_decoding import decode_rewards
from test_activity_execution import peer, request as event, resources
from test_daily_battle_pipeline import SceneContext
from test_daily_operations import Context, job
from test_daily_tasks import request as fixed
from test_material_trial import request as ordinary


def snapshot(record, user=None):
    return resource_projection.project_resources(dict(curRecord=record, user=user or {}), 1, int(time.time()*1000))


def launch(mid, record, **kwargs):
    control = {0:372070188, 1014:371299709, 2173:372263364, 2035:371179537,
               2001:369432056, 2024:369433331, 2146:371902876}.get(mid)
    req = event(control, mid, False) if control else dict(ordinary(), mapId=mid)
    calls = []
    result = trial.MaterialTrial(rules=daily_runtime.RULES).begin(
        req, peer(calls), snapshot(record), record=record, **kwargs)
    return result, calls


class SaveGuards(unittest.TestCase):
    def test_catalog_and_level_one(self):
        self.assertEqual(len(eligibility.MAPS), 489)
        self.assertFalse(daily_runtime.RULES.keys() - eligibility.MAPS.keys())
        record = dict(p1=dict(level='1'), copyHistory=[])
        for mid in (2, 2003, 2020, 2046, 2173, 300101, 6021, 6026, 6002, 2007, 2068):
            with self.subTest(mid=mid):
                expected = 'PrerequisiteNotMet' if mid == 2 else 'LevelNotMet'
                self.assertEqual(eligibility.check_map_eligibility(record, mid)[1], expected)
                result, calls = launch(0 if mid == 300101 else mid, record)
                self.assertEqual((result['error'], calls), (expected, []))
        self.assertTrue(eligibility.check_map_eligibility({}, 2)[0])
        self.assertFalse(eligibility.check_map_eligibility(dict(copyHistory=[]), 2)[0])

    def test_icon_prerequisites_cover_every_room(self):
        for previous, rooms in {
            2002: (2001, 2004, 2005, 2006, 2026, 2028, 2031, 2032, 2044, 2045, 2047, 2048, 2132, 2133, 2134),
            1028: (6021, 6022, 6023, 6024, 6025),
            2022: (2024, 2025, 2036, 2037, 2038, 2043, 2049),
            7005: (2146, 2147, 2150, 2155, 2158, 2160, 2162, 2163, 2167, 2168),
        }.items():
            record = dict(p1=dict(level=120), copyHistory=[])
            result, calls = launch(rooms[0], record)
            self.assertEqual((result['error'], calls), ('PrerequisiteNotMet', []))
            for mid in rooms:
                with self.subTest(mid=mid):
                    self.assertEqual(eligibility.check_map_eligibility(record, mid)[1], 'PrerequisiteNotMet')
                    passed = dict(record, copyHistory=[dict(id=previous, num=1)])
                    self.assertTrue(eligibility.check_map_eligibility(passed, mid)[0])
                    if previous == 7005:
                        self.assertEqual(eligibility.MAPS[mid]['needLevel'], 80)
        self.assertEqual(eligibility.MAPS[6021]['needLevel'], 100)

    def test_activity_xml_rejects_expired_before_rpc_and_allows_open_dungeons(self):
        # Relevant columns from the V59.6 Activity.xml records.
        activity = """<a>
            <RECORD><id>44</id><name>万圣节</name><dungeonId>2035</dungeonId>
            <shelfTime>2016/10/19-16:43:11</shelfTime><underTime>2026/11/15-23:59:59</underTime></RECORD>
            <RECORD><id>67</id><name>圣诞节副本</name><dungeonId>1014</dungeonId>
            <shelfTime>2017/12/7-13:59:59</shelfTime><underTime>2027/1/1-23:59:59</underTime></RECORD>
            <RECORD><id>1390</id><name>极乐试炼</name><dungeonId>2173</dungeonId>
            <shelfTime>2014/12/29-16:43:11</shelfTime><underTime>2115/12/29-16:43:11</underTime></RECORD>
            <RECORD><id>999</id><name>历史主题挑战</name><dungeonId>2068</dungeonId>
            <shelfTime>2020/1/1-00:00:00</shelfTime><underTime>2021/1/1-23:59:59</underTime></RECORD>
        </a>"""
        windows = calendar.parse(activity, '<i/>')
        now = datetime(2026, 12, 25, 12, tzinfo=calendar.CHINA)
        record = dict(_id='fixture', time=int(now.timestamp()*1000), p1=dict(level=100),
                      copyHistory=[dict(id=1, num=1), dict(id=46, num=1)], everyWeekSetting={'fixture_DungeonTreasure_2173':0}, itemBag=[], bagNum=10)
        result, calls = launch(2035, record, activity_windows=windows)
        self.assertEqual((result['status'], result['error'], calls), ('rejected', 'EventClosed', []))
        self.assertEqual(launch(2035, record, activity_windows=None)[0]['status'], 'entered')
        for mid in (1014, 2173, 2068):
            result, calls = launch(mid, record, activity_windows=windows)
            self.assertEqual(result['status'], 'entered', result)
            self.assertEqual(calls[0][0], trial.CREATE)
        self.assertEqual(calendar.activity_dungeon_blocked(windows, 1014, now.replace(year=2027))[0], 'EventClosed')

    def test_multiple_activity_windows_inclusive_bounds_and_indirect_rooms(self):
        def row(mid, name, year):
            return (f'<r><name>{name}</name><dungeonId>{mid}</dungeonId>'
                    f'<shelfTime>{year}/1/1-00:00:00</shelfTime><underTime>{year}/1/2-00:00:00</underTime></r>')
        xml = row(2053, '新', 2026) + row(2053, '旧', 2025)
        xml += ''.join(row(mid, name, 2025) for mid, name in (
            (-1, '浪里个浪'), (-1, '仙境危机'), (-1, '蟠桃盛会'), (2151, '谷仓鼠患'), (2063, '挑战GM')))
        windows = calendar.parse('<a>' + xml + '</a>', '<i/>')
        def check(year, day):
            return calendar.activity_dungeon_blocked(windows, 2053, datetime(year, 1, day, tzinfo=calendar.CHINA))
        self.assertEqual(check(2024, 1)[0], 'NotOpen')
        self.assertIsNone(check(2025, 1))
        self.assertIsNone(check(2026, 2))
        self.assertEqual(check(2025, 3)[0], 'EventClosed')
        self.assertIn('2026-01-02', check(2026, 3)[1])
        for mid in (2136, 2138, 2139, 2174, 2175, 2152, 2090):
            now = datetime(2026, 1, 1, tzinfo=calendar.CHINA)
            self.assertEqual(calendar.activity_dungeon_blocked(windows, mid, now)[0], 'EventClosed')

    def test_moyin_requires_jinchan_boss_before_entry(self):
        self.assertEqual(eligibility.MAPS[66]['prevIds'], [1051])
        record = dict(p1=dict(level=1), copyHistory=[dict(id=65, num=1)])
        result, calls = launch(66, record)
        self.assertEqual((result['error'], calls), ('PrerequisiteNotMet', []))
        record['copyHistory'].append(dict(id=1051, num=1))
        self.assertTrue(eligibility.check_map_eligibility(record, 66)[0])

    def test_passed_requires_positive_history_and_checks_preparations(self):
        for mid, previous in ((2,1), (2173,46), (2007,2014), (1006,2014), (6002,3), (6026,1051), (2068,1)):
            record = dict(p1=dict(level=120), copyHistory=[dict(id=previous, num=0)])
            self.assertEqual(eligibility.check_map_eligibility(record, mid)[1], 'PrerequisiteNotMet')
            for row in (dict(num='1', passNum=0), dict(passNum='2', num=0)):
                record['copyHistory'] = [dict(row, id=str(previous))]
                self.assertTrue(eligibility.check_map_eligibility(record, mid)[0])
        result, calls = launch(6002, dict(p1=dict(level=120), copyHistory=[]))
        self.assertEqual((result['error'], calls), ('PrerequisiteNotMet', []))

    def test_slots_are_rows_and_are_checked_before_create(self):
        for mid, needed in ((1014,5), (2173,2), (2127,3), (2052,4), (6026,1), (515,2)):
            record = dict(itemsBag=dict(itemCount=needed, items={'a':dict(id=1,count=999)}))
            self.assertEqual(eligibility.check_map_eligibility(record, mid)[1], 'BagSpaceInsufficient')
            self.assertTrue(eligibility.check_map_eligibility(record, mid, bag_free=needed)[0])
        for mid, capacity in ((1014,5), (2173,2)):
            record = dict(itemBag=[dict(id=1,count=999)], bagNum=capacity, p1=dict(level=80),
                          copyHistory=[dict(id=46,num=1)], _id='fixture', everyWeekSetting={})
            result, calls = launch(mid, record)
            self.assertEqual((result['error'],calls), ('BagSpaceInsufficient', []))
            self.assertEqual(snapshot(record)['freeItemSlots'], capacity-1)

    def test_locked_daily_features_do_not_query(self):
        for key in ('RCP-005', 'RCP-014', 'RCP-017', 'RCP-018'):
            j = job(key)
            j.ctx.record.update(p1=dict(level=25), copyHistory=[])
            j.prepare()
            result = j.execute(0, str(uuid.uuid4()))
            self.assertEqual((result['outcome'],j.ctx.calls), ('ConditionNotMet',[]), key)
            if key == 'RCP-017':
                self.assertEqual(result['detail'], '悬赏任务需角色达到 26 级开放。')
            self.assertFalse(daily_quests.shenyu_available(j.ctx, {'shenyu':{'tasks':[1]}}))
        ctx = Context()
        ctx.record['copyHistory'] = []
        self.assertNotIn(20002, [row['id'] for row in daily_quests.overview(ctx)])
        ctx.record['copyHistory'] = [dict(id='2002',passNum=1)]
        self.assertIn(20002, [row['id'] for row in daily_quests.overview(ctx)])

    def test_arena_level_and_selected_pet_levels(self):
        for key, level, pet_level in [('RCP-002', 50, 50), ('RCP-003',39,30), ('RCP-003',40,29)]:
            j = job(key)
            j.ctx.record.update(p1=dict(level=level), copyHistory=[dict(id=1,num=1)])
            j.ctx.record['petList']['pets'][2]['level'] = str(pet_level)
            with self.assertRaises(daily_runtime.Condition) as exc:
                j.prepare()
            self.assertEqual((exc.exception.outcome, j.ctx.calls), ('ConditionNotMet', []))
        ctx = Context()
        ctx.record['petList']['pets'][0].pop('level')
        self.assertEqual(len(daily_competition.select_team(ctx, ['']*3)), 3)

    def test_no_league_blocks_donation_and_welfare(self):
        for key, kind in [('RCP-004','daily'), ('BTN-370777457','action')]:
            for identity in (None, 0, '0', ''):
                j = job(key,kind)
                j.ctx.scene['user']['leagueId'] = identity
                j.prepare()
                result = j.execute(0, str(uuid.uuid4()))
                self.assertEqual((result['outcome'],j.ctx.calls), ('ConditionNotMet',[]))
                self.assertEqual(result['detail'], '当前角色尚未加入联盟，未提交联盟操作。')

    def test_expired_challenge_and_distinct_live_cutoff(self):
        now = datetime(2026,12,25,12,tzinfo=calendar.CHINA)
        ctx = Context()
        ctx.session = SimpleNamespace(activity_windows={}, connection=None)
        ctx.record.update(time=int(now.timestamp()*1000), zhuXie=dict(cur=4))
        result, calls = launch(0, ctx.record)
        self.assertEqual((result['error'],calls), ('EventClosed', []))
        row = daily_status.current_events(ctx, now)[1]
        self.assertEqual((row['state'],row['badge'],row['detail']),
            ('closed','挑战期已结束','本期挑战已于 12 月 23 日截止，可在游戏内查看回放至 1 月 6 日。'))
        entries = []
        for name, xml in {
            'Notice.xml':'<a><RECORD><ver>V59.6</ver></RECORD></a>',
            'Activity.xml':'<a><r><id>1466</id><shelfTime>2026/12/1-00:00:00</shelfTime>'
                           '<underTime>2027/1/6-23:59:59</underTime></r></a>',
            'ToolTopIcon.xml':'<a/>',
            'ZhuXie.xml':'<a><RECORD><activityId>1466</activityId>'
                         '<showTime>2026/12/26-23:59:59</showTime></RECORD></a>'
        }.items():
            raw = struct.pack('>HH',len(name)+2,len(name)) + name.encode() + bytes(2) + xml.encode()
            entries.append(zlib.compress(raw, wbits=-15))
        windows = {}
        archive = b'mo2' + struct.pack('>H4I',4,*map(len,entries)) + b''.join(entries)
        official_client_version._notice_xml(archive, windows)
        self.assertEqual(windows['zhu-xie'][2].day, 26)
        self.assertIsNone(calendar.blocked(windows, 'zhu-xie', now))
        self.assertEqual(launch(0,ctx.record,activity_windows=windows)[0]['status'],'entered')
        self.assertEqual(calendar.blocked(windows,'zhu-xie',now.replace(day=27))[0], 'EventClosed')


class GrantsAndQuotas(unittest.TestCase):
    def test_rescue_npc_independent_daily_quotas(self):
        data = snapshot(dict(copyHistory=[dict(id=2014, num=1)]))
        rows = {q['id']: (q['remaining'], q['limit'], q['usageRecorded'])
                for q in data['quotas'] if q['id'] in (2002, 2014, 2022)}
        self.assertEqual(rows, {2002: (1, 1, False), 2014: (0, 1, True), 2022: (1, 1, False)})
        self.assertFalse(any(q['id'] in rows for q in snapshot({})['quotas']))

    def test_all_categories_and_aliases_without_replacement_stacks(self):
        reply = dict(items=[dict(id=1,count=2)], equips=[dict(id=2,entityId='x',count=999)]*2,
                     fashions=[dict(id=3)], feathers=[dict(id=4,count=3)],
                     addItems=[dict(item=dict(id=5,count=2)),dict(id=6,count=1)],
                     addItem=dict(itemId=7,itemNum=4),give=[dict(id=8,count=1)],
                     resultItem=dict(id='9',count='1'))
        rows, partial = decode_rewards(reply)
        self.assertFalse(partial)
        self.assertEqual({r['itemId']:r['quantity'] for r in rows}, {1:2,2:1,3:1,4:3,5:2,6:1,7:4,8:1,9:1})
        rows, partial = decode_rewards(dict(items=reply['items'],give=reply['items'],
                                           add=dict(newItem=[dict(id=1,count=9000)])))
        self.assertTrue(partial)
        self.assertEqual(rows[0]['quantity'], 2)
        self.assertTrue(decode_rewards(dict(items=reply['items'],futureGrants=[dict(id=9)]))[1])
        self.assertEqual(trial.ITEM_NAMES['199400038'], '云霄创建宝箱')
        self.assertEqual(trial.ITEM_NAMES['105200007'], '补签卡')

    def test_normalized_grant_aliases_preserve_units_entities_and_independent_phases(self):
        first=dict(id=123,count=1)
        second=dict(id=124,count=3)
        base=[dict(itemId=123,quantity=2)]
        reply=dict(items=[first,second,first],give=[dict(id='124',count='3'),dict(itemId='123',itemNum=2)],
                   addItems=[dict(item=second)],addItem=second,
                   equips=[dict(id=77,entityId='a'),dict(id=77,entityId='b')])
        rows,partial=decode_rewards(reply,'client',base=base)
        self.assertFalse(partial)
        self.assertEqual({r['itemId']:r['quantity'] for r in rows},{123:4,124:3,77:2})
        rows,partial=decode_rewards(dict(items=[dict(first,entityId='unique')],
            addItems=[dict(item=first,count=900)]), 'client')
        self.assertEqual((rows[0]['quantity'],partial),(1,False))
        rows,partial=decode_rewards(dict(items=[dict(first,entityId='a')],
            addItems=[dict(item=dict(first,entityId='b'))]), 'client')
        self.assertEqual((rows[0]['quantity'],partial),(2,False))
        for fields in (dict(give=[dict(id=123,count=6)]),
                       dict(newItem=[dict(id=125,count=9)]),
                       dict(add=dict(newItem=[dict(id=123,count=8)],future=[first]))):
            rows,partial=decode_rewards(dict(items=[first],**fields),'client')
            self.assertTrue(partial)
            self.assertEqual(rows[0]['quantity'],1)

    def test_fixed_and_prepared_keep_partial_subtotals(self):
        reply = dict(code=200,items=[dict(id=1,count=3)],horse=dict(id=7))
        result = DailyTasks().execute(fixed('time-gift'), lambda *_:reply)
        j = job()
        j.add('奖励', lambda:j.read_rewards(reply))
        for row in (result, j.execute(0, str(uuid.uuid4()))):
            self.assertEqual(row['unknownRewardParts'],1)
            self.assertTrue(row['partialDropDetails'])
            self.assertEqual(row['rewards'][0]['quantity'],3)

    def test_daily_battle_keeps_partial_warning(self):
        ctx = SceneContext([2068])
        original = ctx.send
        def send(route, body):
            reply = original(route, body)
            if route == trial.SETTLE:
                reply['add'] = dict(newSouls=[dict(id=2,count=999)])
            return reply
        ctx.send = send
        j = job('RCP-014',ctx=ctx)
        j.add('主题挑战',lambda:j.battle([2068]))
        with patch('daily_runtime.time.sleep'):
            result = j.execute(0, str(uuid.uuid4()))
        self.assertEqual(result['unknownRewardParts'],1)
        self.assertTrue(result['partialDropDetails'])
        self.assertEqual(result['rewards'][0]['quantity'],1)

    def test_jile_only_claims_on_clear_with_allowance(self):
        for nonclear, outcome in ((True,1),(False,0),(False,1)):
            calls = []
            normal = peer(calls)
            def send(route, body):
                reply = normal(route, body)
                if route == trial.SETTLE:
                    reply['result'] = outcome
                if route.endswith('getDungeonTreasure'):
                    return dict(code=200,addItems=[dict(item=dict(id=7,count=4))],fashions=[dict(id=8)])
                return reply
            data = resources()
            worker = trial.MaterialTrial()
            req = event(372263364,2173,nonclear)
            self.assertEqual(worker.begin(req,send,data)['status'],'entered')
            result = worker.settle(req['runId'],send)
            expected = not nonclear and outcome == 1
            self.assertEqual(any(r.endswith('getDungeonTreasure') for r,b in calls), expected)
            self.assertEqual(next(q['used'] for q in data['quotas'] if q['id']==2173), int(expected))
            if expected:
                totals = {r['itemId']:r['quantity'] for r in result['drops']}
                self.assertEqual((totals[7],totals[8]),(4,1))
        result, calls = launch(2173,dict(_id='s',everyWeekSetting={'s_DungeonTreasure_2173':5}))
        self.assertEqual((result['error'],calls),('QuotaExhausted',[]))

    def test_shared_glacier_pools(self):
        for source, target in ((2001,2132),(2026,2133),(2044,2134)):
            data = snapshot(dict(copyHistory=[dict(id=source,num=2),dict(id=target,num=1)]))
            rule = daily_runtime.RULES[target]
            quota = next(q for q in data['quotas'] if q['id']==target)
            self.assertEqual((rule['quotaPool'],quota['remaining']),(quota['poolId'],0))
            result, calls = launch(target, dict(copyHistory=[dict(id=source,num=3), dict(id=2002,num=1)]))
            self.assertEqual((result['error'],calls), ('QuotaExhausted',[]))

    def test_feature_counters_no_private_fields_and_unknown_is_absent(self):
        record = dict(_id='private',p1=dict(level='80'),task=dict(dailyTasksNum=4),
                      itemsBag=dict(itemCount=8, items=[dict(id=123,count=99)]),
                      copyHistory=[dict(id=2,num=0,passNum=1),dict(id=3,num=1),dict(id=1,num=0)],
                      everyWeekSetting={'private_DungeonTreasure_2127':1}, zhuXie=dict(cur='5'))
        data = snapshot(record,dict(vipLevel=7,arenaChallengeNum=7,petArenaChallengeNum=4,unionBuffDayNum=0))
        self.assertEqual((data['playerLevel'], data['passedMapIds'],data['freeItemSlots']), (80,[2,3],7))
        self.assertNotIn('private',json.dumps(data))
        self.assertEqual({k:(v['used'],v['remaining']) for k,v in data['featureQuotas'].items()},
                         {'daily-quest':(4,3),'arena':(3,7),'pet-arena':(6,4),'union-buff':(0,1),
                          'zhu-xie':(5,3),'west-reward':(1,0)})
        self.assertEqual(snapshot({})['featureQuotas'], {})
        self.assertNotIn('passedMapIds', snapshot({}))
        self.assertEqual(snapshot(dict(copyHistory=[]))['passedMapIds'], [])
