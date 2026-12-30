"""Single-bundle exchanges bound to the last inventory view."""
from collections import Counter
from dataclasses import dataclass
from datetime import datetime, timezone
import json
import hashlib
from xml.etree import ElementTree as ET
from pathlib import Path
from uuid import uuid4

from inventory_projection import project_inventory, uint

CATALOG = json.loads(Path(__file__).with_name("shop-exchange.json").read_text(encoding="utf8"))
OFFERS = {o["id"]: o for o in CATALOG["offers"]}
SHOPS = {"arena": (None, (2,)), "souls": (None, (0, 6, 8, 24)), "theme": (143200009, (13,)), "mid-autumn": (143200001, (4,))}


# V59.7 Shop.xml, filtered to the 97 catalog offers. The full row hashes are
# checked at login. No configured hideAfterDungeonId in this set.
_STAGE_GATES = {**dict.fromkeys(OFFERS, 1), 2121: 603, 13008: 1025, 13009: 1025,
                24013: None, 24022: None, 24112: None}
_LIMITED = frozenset(o["id"] for o in OFFERS.values() if o["purchaseLimit"] is not None)


def purchase_counts(raw):
    """RecordNewManager.shopBuyNum is a goods-id ledger, not an item-id ledger."""
    if not isinstance(raw, dict) or len(raw) > 4096:
        return None
    counts = {}
    for key, value in raw.items():
        goods = uint(key)
        if not goods or str(goods) != str(key):
            return None
        if goods not in _LIMITED:
            continue
        count = uint(value)
        if count is None or str(goods) in counts:
            return None
        counts[str(goods)] = count
    # Empty is verified and distinct from an unobserved ledger.
    return counts


def _stage_access(record):
    """Expose only the gates required by the supported stores."""
    rows = record.get("copyHistory")
    if not isinstance(rows, list) or len(rows) > 10000:
        return {}
    checked = {}
    for row in rows:
        if not isinstance(row, dict):
            return {}
        mid = uint(row.get("id"))
        if mid not in (1, 603, 1025):
            continue
        # LevelModelManager uses num for passNum. A parent map (47)
        # does not imply that its special room (1025) was cleared.
        count = uint(row.get("num"))
        if mid in checked or count is None:
            checked[mid] = None
        else:
            checked[mid] = count > 0
    return {str(mid): checked.get(mid, False) for mid in (1, 603, 1025) if checked.get(mid, False) is not None}


def _conditions(record):
    return _stage_access(record), purchase_counts(record.get("shopBuyNum"))


def _row_hash(row):
    return hashlib.sha256(json.dumps(row, sort_keys=True, separators=(",", ":")).encode("utf8")).hexdigest()


def verified_rows(xml, *, secret=False):
    """Only known, unambiguous, unchanged rows may issue a payment ticket."""
    # Only these nine exact V59.6 rows differed on v5961 and v5962.
    # Both versions use the same price, currency, quantity and product.
    earlier = {}
    expected = CATALOG["rowChecks"]
    if secret:
        rows = json.loads(Path(__file__).with_name("daily-config-shopitem.json").read_text(encoding="utf8"))
        expected = {r['id']: _row_hash(r) for r in rows}
        earlier = {r['id']: _row_hash(dict(r, hideAfterDungeonId='-1')) for r in rows
                   if r.get('hideAfterDungeonId') == '1053' and r['id'] in {
                       '1043','1044','1045','2043','2044','2045','3065','3066','3067'}}
    try:
        seen, verified = set(), set()
        for record in ET.fromstring(xml):
            row = {f.tag: f.text for f in record}
            key = row.get("id")
            if key not in expected:
                continue
            if key in seen or len(row)!=len(record) or _row_hash(row) not in (expected[key], earlier.get(key)):
                verified.discard(int(key))
            else:
                verified.add(int(key))
            seen.add(key)
        return frozenset(verified)
    except (TypeError, ValueError, ET.ParseError):
        return frozenset()


def stock(view):
    if view["items"] is None:
        return None
    result = Counter()
    for item in view["items"]["rows"]:
        result[item["itemId"]] += item["quantity"]
    return result


def _balance(offer,record,counts):
    if offer["shop"] == "arena":
        return uint(record.get("arenaCoin"))
    currency = offer["currency"]
    return counts[currency] if currency else uint(record.get("spirit"), 2**53 - 1)


def quote(offer, record, view, counts, now, *, conditions=None):
    if offer["shop"] == "arena" and (offer["id"],offer["itemId"],offer["price"],offer["quantity"]) != (2121,179600030,1000,1):
        return None
    currency, types = SHOPS[offer["shop"]]
    if (counts is None or offer["configuredClosed"] or offer["currency"] != currency
            or offer["type"] not in types or offer["price"] <= 0 or offer["quantity"] <= 0
            or offer["startsAt"] and now < datetime.fromisoformat(offer["startsAt"])
            or offer["endsAt"] and now > datetime.fromisoformat(offer["endsAt"])):
        return None
    stage_access, purchases = conditions if conditions is not None else _conditions(record)
    gate = _STAGE_GATES.get(offer["id"])
    if offer["id"] not in _STAGE_GATES or gate is not None and not stage_access.get(str(gate)):
        return None
    bought = None
    if offer["purchaseLimit"] is not None:
        if purchases is None:
            return None
        bought = purchases.get(str(offer["id"]), 0)
        if bought >= offer["purchaseLimit"]:
            return None
    balance = _balance(offer,record,counts)
    item = offer["itemId"]
    if balance is None or balance < offer["price"] or item == currency:
        return None
    used = None
    if offer["weeklyLimit"] is not None:
        weekly = view["weeklyShopPurchases"]
        if weekly is None or weekly.get(item, 0) >= offer["weeklyLimit"]:
            return None
        used = weekly.get(item, 0)
    return Exchange(offer["id"], balance, counts[item], used, bought)


@dataclass(frozen=True)
class Exchange:
    goods: int
    balance: int
    owned: int
    weekly_used: int | None
    purchased: int | None = None

    def request(self):
        return "scene.itemHandler.generalShop", {"goodsId": self.goods, "type": OFFERS[self.goods]["type"], "num": 1}

    def available(self, record):
        view = project_inventory(record)
        return self == quote(OFFERS[self.goods], record, view, stock(view), datetime.now(timezone.utc))

    def receipt_matches(self, reply):
        # Client backBuyGeneral assigns goodsNum as an absolute total per offer.
        # Missing fields need an independently verified ledger and bag readback.
        if self.goods == 2121 and any(key in reply and uint(reply[key]) != 0 for key in
                                      ("costGem","consumeYB","costYB","consumeSpirit","costPointTicket")):
            return False
        if "goodsId" in reply and uint(reply["goodsId"]) != self.goods:
            return False
        if "goodsNum" not in reply:
            return True
        total = uint(reply["goodsNum"])
        # Only lifetime-capped goods have a known per-offer baseline. For all
        # others confirmed() verifies the exact delta and any weekly limit.
        return total is not None and (self.purchased is None or total == self.purchased + 1)

    def confirmed(self, record):
        offer = OFFERS[self.goods]
        view = project_inventory(record)
        counts = stock(view)
        if counts is None or counts[offer["itemId"]] != self.owned + offer["quantity"]:
            return False
        if self.purchased is not None:
            purchases = purchase_counts(record.get("shopBuyNum"))
            if purchases is None or purchases.get(str(self.goods)) != self.purchased + 1:
                return False
        remaining = _balance(offer,record,counts)
        weekly = view["weeklyShopPurchases"]
        return remaining == self.balance - offer["price"] and (self.weekly_used is None or
            weekly is not None and weekly.get(offer["itemId"]) == self.weekly_used + 1)


def issue_exchanges(record, view, targets, verified=None):
    counts = stock(view)
    now = datetime.now(timezone.utc)
    conditions = _conditions(record)
    view["arenaCoins"] = uint(record.get("arenaCoin"))
    view["shopStageAccess"], view["shopPurchases"] = conditions
    keys = {}
    if verified is not None:
        view["shopUnverified"] = sorted(OFFERS.keys()-verified)
    for offer in OFFERS.values():
        if offer["shop"] == "arena" and verified is None:
            continue
        if verified is not None and offer["id"] not in verified:
            continue
        target = quote(offer, record, view, counts, now, conditions=conditions)
        if target is not None:
            key = uuid4().hex
            targets[key] = target
            keys[offer["id"]] = key
    view["shopKeys"] = keys
    view["shopHash"] = CATALOG["shopSha256"]
