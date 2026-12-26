"""Save-bound weekly treasure observations and the explicit City West purchase."""
from dataclasses import dataclass
from pathlib import Path
import json
import time
from threading import Event, Lock
from datetime import datetime, timedelta, timezone
from uuid import uuid4

from resource_projection import number, wire_uint, weekly_used
from inventory_projection import project_bag

BUY = "scene.copyHandler.buyDungeonTreasureCount"
RULE = next(r for r in json.loads(Path(__file__).with_name("daily-config-dungeontreasure.json").read_text(
    encoding="utf8")) if r["id"] == "2127")
PRICE = int(RULE["challengeAgainPointTicket"])
VALID_RULE = (PRICE == 400 and RULE["dungeonId"] == "2126" and RULE["activityId"] == "1081" and
              RULE["resetType"] == "2" and RULE["resetNum"] == "1" and RULE["roleLevel"] == "80"
              and RULE["openDungeonId"] == "46" and RULE["emptyBagNum"] == "3")


def beijing_week():
    return datetime.now(timezone(timedelta(hours=8))).isocalendar()[:2]


def free_reward_exhausted(record):
    # An absent counter is common on first entry. It is not proof of use
    # (and must never be treated as authorization to purchase a reset).
    used = weekly_used(record, 2127)
    return used is not None and used >= 1


def record_message(payload):
    if isinstance(payload, dict) and payload.get("type") == "onSendRecord":
        payload = payload.get("message")
    return payload if isinstance(payload, dict) else {}


def matches_save(data, identity, *, weekly=False):
    if not isinstance(identity, str) or not identity:
        return False
    owners = [data.get(k) for k in ("rid", "_id") if data.get(k) is not None]
    if owners:
        return all(owner == identity for owner in owners)
    # Only these counters carry their own save binding. Never authorize
    # unscoped fields (task, liveness or activeList) from a ledger key.
    ledger = data.get("everyWeekSetting")
    return weekly and isinstance(ledger, dict) and any(
        f"{identity}_DungeonTreasure_{mid}" in ledger for mid in (2127, 2173))


class WeeklyObservation:
    """Only explicit values in this scene and Beijing ISO week are evidence."""
    def __init__(self, identity, scene_generation=0):
        self.identity = identity
        self.scene_generation = scene_generation
        self.week = beijing_week()
        self.lock = Lock()
        self.received = Event()
        self.west_received = Event()
        self.counters = {}

    def accept(self, payload):
        data = record_message(payload)
        ledger = data.get("everyWeekSetting")
        if not isinstance(ledger, dict) or not matches_save(data, self.identity, weekly=True):
            return
        with self.lock:
            if self.week != beijing_week():
                return
            for mid in (2127, 2173):
                key = f"{self.identity}_DungeonTreasure_{mid}"
                value = weekly_used({"_id": self.identity, "everyWeekSetting": ledger}, mid)
                if value is None:
                    continue
                if mid == 2173:
                    value = max(value, self.counters.get(key, 0))
                    self.received.set()
                else:
                    self.west_received.set()
                self.counters[key] = value

    def merge(self, record, wait, *, target=2173):
        if record.get("_id") != self.identity or self.week != beijing_week():
            return record
        current = record.get("everyWeekSetting")
        if current is not None and not isinstance(current, dict):
            return record
        if weekly_used(record, target) is None:
            (self.west_received if target == 2127 else self.received).wait(wait)
        with self.lock:
            if not self.counters or self.week != beijing_week():
                return record
            ledger = dict(current or {})
            for key, value in self.counters.items():
                if key.endswith("_2173"):
                    ledger[key] = max(value, wire_uint(ledger.get(key)) or 0)
                elif key not in ledger:
                    ledger[key] = value
        return dict(record, everyWeekSetting=ledger)


def inspect(record, user, protected):
    level = record.get("p1")
    level = number(level.get("level")) if isinstance(level, dict) else None
    history = record.get("copyHistory")
    passed = None
    if isinstance(history, list) and all(isinstance(r,dict) and type(r.get("id")) is int for r in history):
        rows = [r for r in history if r["id"] == 46]
        if not rows:
            passed = False
        elif len(rows) == 1 and number(rows[0].get("num")) is not None:
            passed = rows[0]["num"] > 0
    items = project_bag(record.get("itemsBag"), False)
    empty = items["capacity"] - items["used"] if items and items["capacity"] is not None else None
    used = weekly_used(record)
    points = number(user.get("gem"))
    remaining = None if used is None else max(0, 1-used)
    return dict(price=PRICE, remaining=remaining, used=used, points=points, level=level,
                passed=passed, empty=empty, protected=protected, valid=VALID_RULE)


def allowed(info):
    return (info["valid"] and not info["protected"] and info["used"] == 1 and info["passed"] is True
            and (info["level"] or 0) >= 80 and (info["empty"] or 0) >= 3 and (info["points"] or 0) >= PRICE)


@dataclass(frozen=True)
class Purchase:
    info: dict
    expires: float
    week: tuple

    def available(self, record, user, protected):
        return (self.week == beijing_week() and time.monotonic() <= self.expires
                and self.info == inspect(record, user, protected) and allowed(self.info))

    def request(self):
        return BUY, {"id": 2127}

    def confirmed(self, reply, record, user):
        expected = self.info["points"] - PRICE
        return (self.week == beijing_week() and number(reply.get("gem")) == expected and number(user.get("gem")) == expected and
                weekly_used(record) == 0 and ("everyWeekSetting" not in reply or
                weekly_used({"_id": record.get("_id"),"everyWeekSetting": reply["everyWeekSetting"]}) == 0))


def issue(record, user, protected, targets):
    info = inspect(record, user, protected)
    if not allowed(info):
        return info
    token = uuid4().hex
    targets[token] = Purchase(info, time.monotonic()+60, beijing_week())
    return dict(info, key=token)
