"""Track 1. Real session state transitions with a local scripted connector."""
import json
from datetime import datetime, timezone, timedelta
from pathlib import Path
from tempfile import TemporaryDirectory
from threading import Event, Timer
from types import SimpleNamespace
import unittest
from unittest.mock import patch

import activity_calendar
import daily_runtime
import material_trial as trial
import official_game_backend as backend
import west_reward as west
from daily_conditions import liveness_condition
from daily_tasks import DailyTasks, FLOWS
from inventory_actions import sale_protected
from test_activity_execution import request as event, peer
from test_daily_operations import request as prepare
from test_daily_tasks import request as daily
from test_material_trial import request as ordinary

IDENTITY = "synthetic-private"
JILE = IDENTITY + "_DungeonTreasure_2173"
WEST = IDENTITY + "_DungeonTreasure_2127"
CLAIM = "scene.copyHandler.getDungeonTreasure"


def jile():
    return event(372263364, 2173, False)


def record():
    return dict(_id=IDENTITY, p1=dict(level=80), task={}, itemsBag=dict(itemCount=6, items=[]),
                copyHistory=[dict(id=46, num=1), dict(id=1043, num=1)])


class SessionRegression(unittest.TestCase):
    def setUp(self):
        self.calls = []
        self.game = peer(self.calls)
        self.ledger = {JILE: 0}
        self.before_scene = lambda: None
        self.s = s = backend.OfficialGameSession(version_resolver=lambda: 596)
        s.account = dict(uid="test")
        s.connection = SimpleNamespace(connected=True, request=self.request, close=lambda: None)
        s.identities = {1: IDENTITY}
        s.saves = [dict(rid=1, canEnter=True)]
        s.select(1)

    def request(self, route, body):
        if route == backend.ROUTE_SCENE:
            self.before_scene()
            current = record()
            if self.ledger is not None:
                current["everyWeekSetting"] = dict(self.ledger)
            return dict(code=200, curRecord=current, user={})
        if route in (backend.ROUTE_ENTRY, backend.ROUTE_LEAVE):
            return dict(code=200)
        return self.game(route, body)

    def push(self, used):
        backend.observe_record(self.s.connection.observers, dict(
            rid=None, _id=IDENTITY, everyWeekSetting={JILE: used}))

    def later(self, delay):
        timer = Timer(delay, self.push, args=(2,))
        self.addCleanup(timer.join)
        timer.start()

    def remaining(self):
        return next((q["remaining"] for q in self.s.resources["quotas"] if q["id"] == 2173), None)

    def reward(self):
        req = jile()
        self.assertEqual(self.s.command(req)["trial"]["status"], "entered")
        result = self.s.command(dict(command="material-settle", runId=req["runId"]))
        self.assertEqual(result["trial"]["status"], "confirmed")
        self.assertEqual(result["session"]["recoveryState"], "idle")
        return self.remaining()

    def test_W01_early_push_and_generation_swap(self):
        old = self.s.connection.observers
        self.ledger = None
        self.before_scene = lambda: self.push(1)
        self.s.reenter_daily_phase()
        self.assertEqual({x.scene_generation for x in self.s.connection.observers}, {2})
        backend.observe_record(old, dict(rid=IDENTITY, everyWeekSetting={JILE: 5},
                                        task={"old": True}, liveness={}, activeList={"1468": 1}))
        self.s.read_resources()
        self.assertEqual(self.remaining(), 4)
        self.assertFalse(self.s.connection.record_observation.ready.is_set())
        self.assertFalse(self.s.connection.gift_observation.ready.is_set())

    def test_W02_partial_empty_scene_waits_for_target(self):
        self.ledger = {}
        self.before_scene = lambda: self.later(0.05)
        self.s.reenter_daily_phase()
        self.assertEqual(self.remaining(), 3)

    def test_W03_late_push_drained_by_passive_read(self):
        self.ledger = None
        self.before_scene = lambda: self.later(1.35)
        self.s.reenter_daily_phase()
        self.assertIsNone(self.remaining())
        self.s.read_resources()
        self.assertEqual(self.remaining(), 3)

    def test_W04_L01_unverified_then_other_map(self):
        self.s.daily_scene["curRecord"].pop("everyWeekSetting")
        rejected = self.s.command(jile())
        self.assertEqual(rejected["trial"]["error"], "ResourceUnverified")
        self.assertEqual(rejected["session"]["recoveryState"], "idle")
        self.assertEqual(self.calls, [])
        self.assertEqual(self.s.command(ordinary())["trial"]["status"], "entered")

    def test_W05_empty_is_unknown_explicit_zero_is_known(self):
        self.assertIsNone(west.weekly_used(dict(record(), everyWeekSetting={}), 2173))
        self.assertEqual(self.remaining(), 5)

    def test_W06_only_2127_then_out_of_order(self):
        obs = self.s.connection.west_observation
        obs.accept(dict(rid=IDENTITY, everyWeekSetting={WEST: 1}))
        merged = obs.merge(record(), 0)
        self.assertEqual(west.weekly_used(merged), 1)
        self.assertIsNone(west.weekly_used(merged, 2173))
        self.push(4)
        self.push(1)
        self.assertEqual(west.weekly_used(obs.merge(record(), 0), 2173), 4)

    def test_W07_five_reentries_and_five_claims(self):
        self.ledger = {}
        for used in range(5):
            self.before_scene = lambda: self.push(used)
            self.s.read_resources(refresh=True)
            self.assertEqual(self.reward(), 4-used)
        self.assertEqual(self.s.command(jile())["trial"]["error"], "QuotaExhausted")
        self.assertEqual(sum(route == CLAIM for route, _ in self.calls), 5)

    def test_W08_missing_after_claim(self):
        self.assertEqual(self.reward(), 4)
        self.ledger = None
        self.s.read_resources(refresh=True)
        self.assertIsNone(self.remaining())
        self.assertEqual(self.s.confirmed_weekly_used[IDENTITY, west.beijing_week(), 2173], 1)
        self.assertEqual(self.s.command(jile())["trial"]["error"], "ResourceUnverified")
        self.assertEqual(sum(r == trial.CREATE for r, _ in self.calls), 1)

    def test_W09_regression_conflicts(self):
        self.reward()
        self.ledger = {}
        self.before_scene = lambda: self.push(0)
        self.s.reenter_daily_phase()
        self.assertTrue(self.s.daily_scene["curRecord"]["weeklyConflict"])
        self.assertIsNone(self.remaining())
        self.assertEqual(self.s.command(jile())["trial"]["error"], "ResourceUnverified")
        self.assertEqual(sum(r == trial.CREATE for r, _ in self.calls), 1)

    def test_W10_beijing_day_and_week_rollover(self):
        zone = timezone(timedelta(hours=8))
        with patch.object(west, "datetime", wraps=datetime) as clock:
            clock.now.return_value = datetime(2026, 12, 26, 23, 59, tzinfo=zone)
            self.s.reenter_daily_phase()
            self.reward()
            clock.now.return_value += timedelta(minutes=2)
            self.assertEqual(self.s.capture_weekly(0)["remaining"], 4)
            clock.now.return_value += timedelta(days=1)
            self.s.snapshot()
            self.assertIsNone(self.remaining())
            self.assertFalse(self.s.confirmed_weekly_used)
            self.s.reenter_daily_phase()
            self.assertEqual(self.remaining(), 5)
        self.s.disconnect()
        self.assertFalse(self.s.confirmed_weekly_used)

    def test_monday_sparse_owned_weekly_table_opens_both_free_quotas_then_rechecks_claims(self):
        zone = timezone(timedelta(hours=8))
        with patch.object(west, "datetime", wraps=datetime) as clock:
            clock.now.return_value = datetime(2026, 12, 27, 23, 59, tzinfo=zone)
            self.ledger = {JILE: 5, WEST: 1}
            self.s.read_resources(True)
            self.assertEqual(self.remaining(), 0)
            clock.now.return_value += timedelta(minutes=2)
            self.assertIsNone(self.s.capture_weekly(0))
            self.ledger = None
            self.before_scene = lambda: backend.observe_record(self.s.connection.observers, dict(
                type="onSendRecord", message=dict(rid=IDENTITY, everyWeekSetting={}, task={}, liveness={}, activeList={})))
            self.s.read_resources(True)
            self.assertEqual(self.remaining(), 5)
            self.assertEqual(self.s.resources["featureQuotas"]["west-reward"]["remaining"], 1)
            self.assertNotIn(IDENTITY, json.dumps(self.s.resources))
            self.assertEqual(self.reward(), 4)
            self.s.read_resources(True)
            self.assertIsNone(self.remaining())
            self.assertTrue(self.s.daily_scene["curRecord"]["weeklyConflict"])
            self.assertEqual(self.s.command(jile())["trial"]["error"], "ResourceUnverified")
            self.push(1)
            self.assertEqual(self.s.capture_weekly(0)["remaining"], 4)
            self.assertFalse(self.s.daily_scene["curRecord"].get("weeklyConflict"))
            self.assertEqual(sum(r == CLAIM for r, _ in self.calls), 1)
            self.assertFalse(any(r == west.BUY or body.get("costGem") for r, body in self.calls))

    def test_sparse_ledger_cannot_override_observed_use_or_enable_paid_west(self):
        self.ledger = None
        self.before_scene = lambda: self.push(3)
        self.s.read_resources(True)
        self.assertEqual(self.remaining(), 2)
        self.before_scene = lambda: backend.observe_record(self.s.connection.observers, dict(
            _id=IDENTITY, body={}, everyWeekSetting={IDENTITY + "_horseCollect": 2}))
        self.s.read_resources(True)
        self.assertIsNone(self.remaining())
        self.assertTrue(self.s.daily_scene["curRecord"]["weeklyConflict"])
        observed = self.s.daily_scene["curRecord"]
        self.assertIsNone(west.weekly_used(observed))
        targets = {}
        info = west.issue(observed, {"gem": 900}, False, targets)
        self.assertNotIn("key", info)
        self.assertFalse(targets)
        purchase = west.Purchase({"points": 900}, 0, west.beijing_week())
        self.assertFalse(purchase.confirmed({"gem": 500}, observed, {"gem": 500}))

    def test_sparse_defaults_require_current_generation_and_unambiguous_owner(self):
        self.ledger = None
        self.s.connection.supports_record_push = False
        for payload in ({}, {"everyWeekSetting": {}}, {"everyWeekSetting": {WEST: 1}},
                        {"rid": IDENTITY, "everyWeekSetting": {WEST: 1}},
                        {"body": {}, "everyWeekSetting": {WEST: 1}},
                        {"_id": IDENTITY, "rid": "other", "body": {}, "everyWeekSetting": {}},
                        {"rid": IDENTITY, "body": {}, "everyWeekSetting": []},
                        {"rid": IDENTITY, "body": {}, "everyWeekSetting": {"other_DungeonTreasure_2173": 3}},
                        *({"rid": IDENTITY, "body": {}, "everyWeekSetting": {JILE: bad}}
                          for bad in (None, -1, False, 1.5, "", "n/a"))):
            self.before_scene = lambda: backend.observe_record(self.s.connection.observers, payload)
            self.s.read_resources(True)
            self.assertIsNone(self.remaining(), payload)
        old = self.s.connection.observers
        self.before_scene = lambda: backend.observe_record(old, {"_id": IDENTITY, "body": {}, "everyWeekSetting": {}})
        self.s.read_resources(True)
        self.assertIsNone(self.remaining())
        self.assertEqual(self.s.command(jile())["trial"]["error"], "ResourceUnverified")
        self.assertFalse(self.calls)

    def test_own_sparse_push_distinguishes_free_west_from_explicit_payment_receipt(self):
        obs = west.WeeklyObservation(IDENTITY)
        obs.accept(dict(_id=IDENTITY, body={}, everyWeekSetting={JILE: "2"}))
        fresh = obs.merge(record(), 0)
        self.assertEqual(west.free_weekly_used(fresh, 2127), 0)
        self.assertIsNone(west.weekly_used(fresh, 2127))
        obs.accept(dict(_id=IDENTITY, everyWeekSetting={WEST: "1"}))
        spent = obs.merge(fresh, 0)
        self.assertTrue(west.free_reward_exhausted(spent))
        self.assertIsNone(west.weekly_used(spent, 2127))
        self.assertFalse(west.allowed(west.inspect(spent, {"gem": 900}, False)))

    def test_L02_refused_entry_and_idempotent_result(self):
        self.game = peer(self.calls, reject=trial.CREATE)
        req = ordinary()
        old = self.s.command(req)["trial"]
        self.assertEqual(old["error"], "EntryRejected")
        self.game = peer(self.calls)
        self.assertEqual(self.s.command(ordinary())["trial"]["status"], "entered")
        self.assertEqual(self.s.command(req)["trial"], old)
        self.assertEqual(sum(r == trial.CREATE for r, _ in self.calls), 2)

    def test_L03_closed_event_then_ordinary(self):
        self.s.activity_windows = activity_calendar.parse(
            "<a><r><name>万圣节</name><dungeonId>2035</dungeonId>"
            "<shelfTime>2016/10/19-16:43:11</shelfTime><underTime>2020/11/15-23:59:59</underTime></r></a>", "<i/>")
        self.assertEqual(self.s.command(event(371179537, 2035))["trial"]["error"], "EventClosed")
        self.assertEqual(self.s.command(ordinary())["trial"]["status"], "entered")

    def test_L04_bag_and_strict_fields(self):
        for field in ("p1", "copyHistory", "itemsBag"):
            row = self.s.daily_scene["curRecord"]
            value = row.pop(field)
            self.assertEqual(self.s.command(jile())["trial"]["error"], "ResourceUnverified")
            row[field] = value
        bag = self.s.daily_scene["curRecord"]["itemsBag"]
        bag["itemCount"] = 1
        self.assertEqual(self.s.command(jile())["trial"]["error"], "BagSpaceInsufficient")
        self.assertFalse(self.calls)
        bag["itemCount"] = 2
        self.assertEqual(self.reward(), 4)

    def test_L05_entered_then_uncertain_readback_keeps_run_ids(self):
        self.game = peer(self.calls, reject=trial.CREATE)
        first = ordinary()
        rejected = self.s.command(first)["trial"]
        self.game = peer(self.calls, reject=trial.SETTLE)
        req = ordinary()
        self.assertEqual(self.s.command(req)["session"]["recoveryState"], "entered")
        with self.assertRaisesRegex(backend.BackendError, "OperationInProgress"):
            self.s.read_resources(True)
        with self.assertRaisesRegex(backend.BackendError, "OperationInProgress"):
            self.s.command(ordinary())
        settle = dict(command="material-settle", runId=req["runId"])
        lost = self.s.command(settle)
        self.assertEqual(lost["session"]["recoveryState"], "trial-uncertain")
        self.assertEqual(self.s.read_resources(True)["recoveryState"], "idle")
        self.assertEqual(self.s.command(req)["trial"], lost["trial"])
        self.assertEqual(self.s.command(settle)["trial"], lost["trial"])
        self.assertEqual(self.s.command(first)["trial"], rejected)
        self.assertEqual(sum(r == trial.CREATE for r, _ in self.calls), 2)

    def test_partial_entry_cannot_start_new_round(self):
        req = dict(ordinary(), mapId=6002)
        resources = dict(observedAt=self.s.resources["observedAt"], quotas=[
            dict(id=6001, remaining=3, used=0, limit=3, period="daily", poolId="quota:6001")])
        worker = trial.MaterialTrial()
        def enter(route, body):
            return {"code": 200} if body["mid"] == 6001 else {"code": 500, "error": "背包空间不足"}
        self.assertEqual(worker.begin(req, enter, resources)["status"], "uncertain")
        with self.assertRaises(ValueError):
            worker.begin(ordinary(), self.fail)

    def test_L06_leave_not_proven(self):
        for response in (TimeoutError(), OSError(), {}, None, {"code": False}):
            self.s.connection.request = self.request
            self.s.select(1)
            def leave(route, body):
                self.assertEqual(route, backend.ROUTE_LEAVE)
                if isinstance(response, Exception):
                    raise response
                return response
            self.s.connection.request = leave
            with self.assertRaises((backend.BackendError, OSError)):
                self.s.reenter_daily_phase()
            self.assertEqual((self.s.selected, self.s.resources, self.s.daily_scene), (None, None, {}))
            with self.assertRaisesRegex(backend.BackendError, "SaveUnavailable"):
                self.s.command(ordinary())

    def test_daily_pet_preview_uses_saved_layout_without_exposing_other_settings(self):
        def response(route,body):
            if route==backend.ROUTE_SCENE:
                current=record()
                current['petList']={'pets':[dict(entityId=f'entity{i};宠物{i}',level=30+i) for i in (1,2,3)]}
                current['clientStore']={'petTrain':['training'], 'other':'private'}
                self.s.connection.record_observation.accept({'rid':IDENTITY,
                    'clientStore':{'petArena':['entity3','entity1','entity2'],'other':'private'}})
                return dict(code=200,curRecord=current,user={})
            return self.request(route,body)
        self.s.connection.request=response
        data=self.s.command({'command':'daily-pets'})
        self.assertEqual((data['teamSource'],data['team']),('game',['entity3','entity1','entity2']))
        self.assertEqual([row['name'] for row in data['pets']],['宠物1','宠物2','宠物3'])
        self.assertNotIn('clientStore',data['session'])
        self.assertNotIn('training',repr(data))

    def test_L07_unavailable_dice_read_never_submits_or_locks(self):
        def response(route,body):
            self.calls.append(route)
            return None
        self.game=response
        result=self.s.command(daily())
        self.assertEqual(self.calls,['scene.holidayHandler.getGridActiveInfoNew'])
        self.assertEqual(result["session"]["recoveryState"], "idle")
        self.assertEqual(result["daily"]["outcome"], "StateUnverified")

    def test_L07_sync_preserves_unknown_daily_receipt(self):
        # Lose the receipt of the mutating claim, after the read-only preflight.
        def response(route,body):
            self.calls.append(route)
            if route.endswith('getGridActiveInfoNew'):
                return dict(code=200,gridInfo=dict(time=180,gridIds={}))
            return None
        self.game=response
        req = daily()
        result = self.s.command(req)
        self.assertEqual(self.calls,['scene.holidayHandler.getGridActiveInfoNew',
                                     'scene.holidayHandler.getGridActiveItemNew'])
        self.assertEqual(result["session"]["recoveryState"], "daily-uncertain")
        self.assertEqual(self.s.read_resources(True)["recoveryState"], "idle")
        self.game = lambda *_: self.fail("replayed")
        self.assertEqual(self.s.command(req)["daily"]["status"], "uncertain")

    def test_L12_retire_jobs_keep_results(self):
        worker = DailyTasks()
        with patch.object(daily_runtime.Job, "prepare", lambda job: job.add("check", lambda: None)):
            for i in range(505):
                req = prepare()
                flow = worker.prepare(req, self.s)
                step = daily(flow["key"], execution=req["executionId"])
                result = worker.execute(step, self.fail)
                self.assertEqual(result["status"], "confirmed")
                self.assertFalse(worker.jobs)
                if i == 0:
                    original = req, step, result
        req, step, result = original
        self.assertEqual(worker.execute(step, self.fail), result)
        with self.assertRaises(ValueError):
            worker.prepare(req, self.s)


class ObservationRegression(unittest.TestCase):
    def test_fragmented_push_keeps_first_frame_generation(self):
        def group(generation):
            return tuple(cls(IDENTITY, generation) for cls in
                         (west.WeeklyObservation, backend.GiftObservation, backend.RecordObservation))

        def frame(used):
            route = b"onSendRecord"
            body = backend.compact(dict(_id=IDENTITY, everyWeekSetting={JILE: used}))
            return backend.package(4, bytes([6, len(route)]) + route + body)

        old, new = group(1), group(2)
        def chunks():
            yield frame(5)[:3]
            connection.observers = new
            yield frame(5)[3:] + frame(1)
            yield b""

        stream = chunks()
        connection = SimpleNamespace(observers=old, closed=Event(), heartbeat_due=None, heartbeat=0,
            socket=SimpleNamespace(recv=lambda _: next(stream)), reverse={},
            server=SimpleNamespace(decode_body=lambda _, body: json.loads(body)), close=lambda _: None)
        backend.PomeloConnection._read(connection)
        self.assertEqual(old[0].counters[JILE], 5)
        self.assertEqual(new[0].counters[JILE], 1)

    def test_binding_and_diagnostics_on_disk(self):
        group = tuple(cls(IDENTITY, 9) for cls in
                      (west.WeeklyObservation, backend.GiftObservation, backend.RecordObservation))
        body = dict(_id=IDENTITY, rid="other", everyWeekSetting={JILE: 3}, task={}, liveness={}, activeList={})
        with TemporaryDirectory() as folder, patch.object(backend, "__file__", str(Path(folder)/"backend"/"worker.py")):
            with patch.object(backend, "trace", backend.install_diagnostics()):
                backend.observe_record(group, body)
                self.assertFalse(any((group[0].received.is_set(), group[1].ready.is_set(), group[2].ready.is_set())))
                backend.observe_record(group, dict(body, rid=None))
                self.assertTrue(all((group[0].received.is_set(), group[1].ready.is_set(), group[2].ready.is_set())))
                backend.trace("OnSendRecordObserved", route=IDENTITY, message=body, hasTask=1)
            raw = (Path(folder)/"UserData"/"Diagnostics"/"protocol-wire.json").read_text()
            self.assertNotIn(IDENTITY, raw)
            first, second, last = json.loads(raw)["events"]
            self.assertFalse(first["matched"])
            self.assertFalse(first["scopedWeekly"])
            self.assertTrue(second["scopedWeekly"] and second["hasRecordId"])
            self.assertFalse(second["hasRid"] or second["has2127"])
            self.assertTrue(all(second[k] for k in ("matched", "hasWeekly", "has2173", "hasTask", "hasGift", "hasLiveness")))
            self.assertEqual(second["sceneGen"], 9)
            self.assertEqual(set(last), {"event", "elapsedMs"})

    def test_task_does_not_short_circuit_liveness(self):
        obs = backend.RecordObservation(IDENTITY)
        obs.accept(dict(rid=IDENTITY, task={}))
        timer = Timer(0.05, obs.accept, (dict(_id=IDENTITY, liveness={"activePoint": 1}),))
        timer.start()
        self.addCleanup(timer.join)
        self.assertEqual(obs.merge(record(), 0.6, ("liveness",))["liveness"]["activePoint"], 1)
        for state in (None, [], {}, {"tasks": []}):
            self.assertEqual(liveness_condition(FLOWS["liveness-recipe"]["steps"][0], state)[0], "StateUnverified")

    def test_purchase_push_bound_to_matching_save_and_consumed_once(self):
        from official_game_backend import RecordObservation
        obs=RecordObservation("sample")
        record={"_id":"sample"}
        obs.accept({"rid":"elsewhere","shopBuyNum":{"13007":1}})
        self.assertNotIn("shopBuyNum",obs.merge(record,0))
        obs.accept({"rid":"sample","shopBuyNum":{"13007":1}})
        self.assertNotIn("shopBuyNum",obs.merge({"_id":"another"},0))
        first=obs.merge(record,0)
        self.assertEqual(first["shopBuyNum"],{"13007":1})
        self.assertNotIn("shopBuyNum",obs.merge(record,0))
        obs.accept({"rid":"sample","shopBuyNum":False})
        self.assertIsNone(obs.merge(first,0)["shopBuyNum"])
        obs.accept({"rid":"sample","shopBuyNum":{}})
        self.assertEqual(obs.merge(first,0)["shopBuyNum"],{})

    def test_sale_missing_or_invalid_protection(self):
        for user in (None, {}, {"isPassword": True}, {"isPassword": "0"}, {"isPassword": 2}):
            self.assertTrue(sale_protected(user))
        for flag in (0, 1):
            self.assertFalse(sale_protected({"isPassword": flag}))
