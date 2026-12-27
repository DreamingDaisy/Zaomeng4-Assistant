"""Single-entry backpack actions bound to the latest confirmed save view."""
import json
from pathlib import Path
from collections import Counter
from itertools import combinations
from copy import deepcopy
from dataclasses import dataclass, field
from uuid import uuid4
from shop_exchange import Exchange, issue_exchanges
from crafting_actions import Craft, Dismantle, issue_crafts, gear_members, removed_one
from resource_projection import MAX_EXACT, wire_uint
import west_reward
import alchemy

from inventory_projection import CATALOG, bag_rows, project_bag, project_inventory, project_feather_bag, uint


USE_ITEM = "scene.playerHandler.useItem1"
SELL_EQUIPMENT = "scene.playerHandler.sellItem"
DIRECT_USE = frozenset(CATALOG["directUse"])
FEATHER_GROUP = (1, 2, 3)
# V59.6 Common.featherResolveQuality and SellItemMoreCmd.getQualitys.
FEATHER_ALLOWED = (1, 2, 3, 4)
FEATHER_SELECTIONS = tuple(group for size in range(1, 5) for group in combinations(FEATHER_ALLOWED, size))
DISASSEMBLE_FEATHERS = "scene.equipSecondHandler.oneKeyDisassembledFeather"


@dataclass(frozen=True)
class FeatherGroup:
    original: dict
    qualities: tuple = FEATHER_GROUP

    def __post_init__(self):
        if self.qualities not in FEATHER_SELECTIONS or any(type(q) is not int for q in self.qualities):
            raise ValueError("invalid feather qualities")

    def request(self):
        return DISASSEMBLE_FEATHERS, {"qualitys": list(self.qualities)}


def feather_candidates(bag, qualities=FEATHER_GROUP):
    if (qualities not in FEATHER_SELECTIONS or any(type(q) is not int for q in qualities)
            or bag is None or bag.get("capacity") is None or bag.get("used")!=len(bag["rows"])
            or any(r["qualityCode"] not in (1,2,3,4,6,7) for r in bag["rows"])):
        return None
    rows = [r for r in bag["rows"] if r["qualityCode"] in qualities]
    return rows if all(r["locked"] is False for r in rows) else None


@dataclass(frozen=True)
class InventoryTarget:
    equipment: bool
    item_id: int
    quantity: int
    entity: str | None = None
    original: dict | None = None
    player: int = 1
    roles: tuple = (None, None)
    # Every new view rotates the action key. A different piece being sold
    # must not rotate the stable comparison token of this unchanged piece.
    members: frozenset | None = field(default=None, compare=False, repr=False)

    def request(self):
        # Both role and item are fixed when the single-use inventory entry is issued.
        if self.equipment:
            return SELL_EQUIPMENT, {"itemId": self.item_id, "entityId": self.entity, "bagType": 0}
        if self.player not in (1, 2) or (self.player == 2 and not all(self.roles)):
            raise ValueError("Unverified role")
        return USE_ITEM, {"itemId": self.item_id, "pNum": self.player}


def item_roles(record):
    def role(player):
        if not isinstance(player, dict):
            return None
        name = player.get("kindName")
        level = uint(player.get("level"), 100000)
        if not isinstance(name, str) or not name.strip() or not name.isprintable() or len(name) > 64 or not level:
            return None
        return f"{name.strip()} Lv.{level}"
    return role(record.get("p1")), role(record.get("p2"))


# This sentinel can only be recorded after accepting an authenticated account
# and its record list. A bare dict, a missing session and a partial scene
# must never be mistaken for an authenticated default.
AUTH_OMITTED = object()


def protection_flag(user):
    """Keep the wire type. Only a verified account may use the client conversion rules."""
    if not isinstance(user, dict):
        return -1
    if "isPassword" not in user:
        return None
    value = user["isPassword"]
    if type(value) is int and value in (0, 1, 2, 3):
        return value
    if type(value) is str and value in ("0", "1", "2", "3"):
        return value
    return -1


def account_protection(login, scene=None):
    """V59.6 PlayerInfoVO defaults to 1 when the verified account omits
    the optional field. Never infer this from a scene or a bare dictionary.
    Explicit protection takes precedence in every supported workflow.

    A real account must be loaded. 3 is only accepted when observed from
    the game. Never write a default or a verified state into a server reply.
    """
    observations = (login, scene)
    if any(v in (2, "2") for v in observations):
        return "protected"
    if login is None:
        return "unknown"
    for value in observations:
        if value is None or value is AUTH_OMITTED:
            continue
        if not (type(value) is int and value in (0, 1, 3) or
                type(value) is str and value in ("0", "1", "3")):
            return "unknown"
    return "default" if login is AUTH_OMITTED and scene is None else "clear"


def protection_status(user):
    flag = protection_flag(user)
    if flag == 2:
        return "protected"
    return "clear" if flag in (0, 1) else "unknown"


def sale_protected(user):
    # Standalone projections without a verified login remain conservative.
    return protection_status(user) != "clear"


def entity_key(row):
    value = row.get("entityId") if isinstance(row, dict) else None
    return value if isinstance(value, str) and 0 < len(value) <= 128 and value.isprintable() else None


def use_unlocked(record, item_id):
    # The server accepts only the item ID for use. An ambiguous lock on any
    # matching stack must therefore block every use of that ID.
    rows=bag_rows(record.get('itemsBag'))
    matching=[r for r in rows or () if isinstance(r,dict) and uint(r.get('id'))==item_id]
    return bool(matching) and all(r.get('lock',0) is False or uint(r.get('lock',0))==0 for r in matching)


def matching_quantity(record, item_id):
    bag = project_bag(record.get("itemsBag"), equipment=False)
    if bag is None:
        return None
    return sum(row["quantity"] for row in bag["rows"] if row["itemId"] == item_id)


def saleable_equipment(row):
    lock = row.get("lock", 0)
    return ((lock is False or uint(lock)==0)
            and str(uint(row.get("id"))) in CATALOG["equipment"])


def companion_rows(record, mount):
    group = record.get("horseList" if mount else "petList")
    rows = group.get("horses" if mount else "pets") if isinstance(group, dict) else None
    if isinstance(rows, dict):
        rows = list(rows.values())
    return rows if isinstance(rows, list) and all(isinstance(r, dict) for r in rows) else []


def companion_id(row):
    raw = row.get("entityId")
    if not isinstance(raw, str) or raw.count(";") > 1:
        return None
    value = raw.partition(";")[0]
    return value if value and value.strip() == value and value.isprintable() and len(value) <= 96 else None


def releasable(row):
    # An equipped or active individual must be handled in the game first.
    lock = row.get("lock", 0)
    return (uint(row.get("status", 0)) == 0 and (lock is False or uint(lock) == 0)
            and row.get("equipments") in (None, {}, []) and row.get("petCrystal") in (None, {}, []))


@dataclass(frozen=True)
class CompanionTarget:
    mount: bool
    entity: str
    player: int
    original: dict
    roles: tuple
    previous: frozenset

    def request(self):
        if self.player:
            verb = "rideHorse" if self.mount else "fightPet"
            return "scene.animalHandler." + verb, {"entityId": self.entity, "pNum": self.player}
        verb = "freeHorse" if self.mount else "freePet"
        return "scene.animalHandler." + verb, {"entityId": self.entity}

    def available(self, record, *, disposal_allowed):
        rows = companion_rows(record, self.mount)
        matches = [r for r in rows if companion_id(r) == self.entity]
        if len(matches) != 1 or matches[0] != self.original or self.roles != item_roles(record):
            return False
        if len(rows) != len(self.previous) or frozenset(map(companion_id, rows)) != self.previous:
            return False
        if self.player:
            return bool(self.roles[self.player-1]) and uint(matches[0].get("status", 0)) == 0
        return disposal_allowed and releasable(matches[0])

    def confirmed(self, record):
        group = record.get("horseList" if self.mount else "petList")
        name = "horses" if self.mount else "pets"
        if not isinstance(group, dict) or not isinstance(group.get(name), (list, dict)):
            return False
        rows = companion_rows(record, self.mount)
        ids = [companion_id(r) for r in rows]
        if len(rows) != len(group[name]) or None in ids or len(ids) != len(set(ids)):
            return False
        if not self.player:
            return set(ids) == self.previous - {self.entity}
        return (set(ids) == self.previous and
                [companion_id(r) for r in rows if uint(r.get("status")) == self.player] == [self.entity])


def issue_companions(record, view, targets, *, disposal_allowed):
    roles = item_roles(record)
    for mount, name in ((False, "pets"), (True, "mounts")):
        bag = view.get(name)
        if not bag or not bag.get("comparisonScope"):
            continue
        rows = companion_rows(record, mount)
        identities = frozenset(map(companion_id, rows))
        if len(rows) != len(identities) or None in identities or len(rows) != bag["used"]:
            continue
        actions = {}
        for row, raw in zip(bag["rows"], rows, strict=True):
            entity = companion_id(raw)
            status = uint(raw.get("status", 0), 2)
            info = {"player": status}
            if status == 0:
                for player, field in enumerate(("release", "first", "second")):
                    if player and not roles[player-1]:
                        continue
                    if not player and (not disposal_allowed or not releasable(raw)):
                        continue
                    key = uuid4().hex
                    targets[key] = CompanionTarget(mount, entity, player, deepcopy(raw), roles, identities)
                    info[field] = key
            actions[row["comparisonTag"]] = info
        bag["actions"] = actions


SALE_PRICES = json.loads(Path(__file__).with_name("item-sale-prices.json").read_text(encoding="utf8"))


def soul_balance(record):
    value = record.get("spirit")
    if isinstance(value, str) and value.isascii() and value.isdecimal() and len(value) <= 16:
        value = int(value)
    return value if type(value) is int and 0 <= value <= 9007199254740991 else None


def sale_row(raw):
    lock = raw.get("lock", 0)
    return (lock is False or uint(lock) == 0) and not raw.get("entityId")


def prop_sale_income(price, quantity):
    # V59.6 BackpackTips.render → Unify.sellPrice: Common.sellDiscount=0.2.
    # The catalog and salePrice carry the raw Prop.price. Round the stack once.
    return (price * quantity + 4) // 5


@dataclass(frozen=True)
class PropSale:
    item_id: int
    quantity: int
    price: int
    souls: int
    original: dict

    def request(self):
        return SELL_EQUIPMENT, {"bagType": 1, "itemId": self.item_id}

    def available(self, record, *, disposal_allowed):
        rows = bag_rows(record.get("itemsBag"))
        if not disposal_allowed or not rows or soul_balance(record) != self.souls:
            return False
        if matching_quantity(record, self.item_id) != self.quantity:
            return False
        matches = [r for r in rows if uint(r.get("id")) == self.item_id]
        return (len(matches)==1 and matches[0]==self.original and sale_row(matches[0])
                and SALE_PRICES.get(str(self.item_id))==self.price)

    def confirmed(self, record):
        return (matching_quantity(record, self.item_id)==0
                and soul_balance(record)==self.souls+prop_sale_income(self.price, self.quantity))


def issue_prop_sales(record, view, targets):
    souls = soul_balance(record)
    if souls is None:
        return
    rows = view["items"]["rows"]
    counts = Counter(r["itemId"] for r in rows)
    for row, raw in zip(rows, bag_rows(record["itemsBag"]), strict=True):
        item_id = row["itemId"]
        price = SALE_PRICES.get(str(item_id))
        if (not price or counts[item_id]!=1 or not sale_row(raw)
                or souls+prop_sale_income(price, row["quantity"])>MAX_EXACT):
            continue
        token = uuid4().hex
        row.update(saleKey=token, salePrice=price)
        targets[token] = PropSale(item_id, row["quantity"], price, souls, deepcopy(raw))


class InventoryActions:
    def __init__(self):
        self.targets = {}
        self.scope = None
        self.instances = {}

    def snapshot(self, rid, record, user, verified_shop=None, *, account_status=None):
        self.targets.clear()
        scope = (rid, record.get("_id"))
        previous = self.instances if self.scope == scope else {}
        self.scope = scope
        self.instances = {}
        view = project_inventory(record)
        view["alchemyEntry"] = alchemy.entry_status(record)
        view["saleProtection"] = inventory_access(user, account_status)
        allowed = view["saleProtection"] in ("clear", "default")
        view["saleProtected"] = not allowed
        issue_companions(record, view, self.targets, disposal_allowed=allowed)
        view["westReward"] = west_reward.issue(record, user if isinstance(user,dict) else {}, view["saleProtected"], self.targets)
        if allowed:
            issue_exchanges(record, view, self.targets, verified_shop)
        if view["feathers"] and allowed:
            original = deepcopy(record["featherBag"])
            for group in FEATHER_SELECTIONS:
                feathers = feather_candidates(view["feathers"], group)
                if not feathers:
                    continue
                key = uuid4().hex
                self.targets[key] = FeatherGroup(original, group)
                view.setdefault("featherKeys", {})[",".join(map(str, group))] = key
                if group == FEATHER_GROUP:
                    for row in feathers:
                        row["actionKey"] = key
        if view["items"] is not None:
            if allowed:
                issue_prop_sales(record, view, self.targets)
            roles = item_roles(record)
            quantities = Counter()
            for row in view["items"]["rows"]:
                quantities[row["itemId"]] += row["quantity"]
            for row in view["items"]["rows"]:
                if row["itemId"] in DIRECT_USE and use_unlocked(record,row["itemId"]):
                    key = uuid4().hex
                    row["actionKey"] = key
                    self.targets[key] = InventoryTarget(False, row["itemId"], quantities[row["itemId"]], roles=roles)
                    if roles[0]:
                        row["primaryRole"] = roles[0]
                    if all(roles):
                        second = uuid4().hex
                        row.update(secondRole=roles[1], secondActionKey=second)
                        self.targets[second] = InventoryTarget(False, row["itemId"], quantities[row["itemId"]],
                                                               player=2, roles=roles)
        members = gear_members(record) if view["equipment"] is not None and allowed else None
        if members is not None:
            rows = bag_rows(record["equipsBag"])
            for row, raw in zip(view["equipment"]["rows"], rows, strict=True):
                entity = entity_key(raw)
                if entity and row["quantity"] == 1 and saleable_equipment(raw):
                    key = uuid4().hex
                    row["actionKey"] = key
                    target = InventoryTarget(True, row["itemId"], 1, entity, deepcopy(raw), members=members)
                    self.targets[key] = target
                    # Only the one-use action key can authorize a sale. Match unchanged
                    # instances between consecutive views without exporting entity IDs.
                    old, token = previous.get(entity, (None, None))
                    row["instanceToken"] = token if old == target else uuid4().hex
                    self.instances[entity] = (target, row["instanceToken"])
        if allowed:
            issue_crafts(record, view, self.targets)
        return view

    def take(self, key, rid, record):
        target = self.targets.get(key) if self.scope == (rid, record.get("_id")) else None
        if target is not None:
            self.targets.clear()
        return target


def inventory_access(user, status):
    # Only a verified session may supply this decision. The worker command
    # never accepts a protection field from the UI.
    if protection_flag(user) in (2, "2"):
        return "protected"
    if status is None:
        return protection_status(user)
    return status if status in ("clear", "default", "protected") else "unknown"


def still_available(target, record, user, *, account_status=None):
    # This decision is recomputed after rereading the same save, even if
    # the action key was issued while the account had no restriction.
    allowed = inventory_access(user, account_status) in ("clear", "default")
    if isinstance(target, (CompanionTarget, PropSale)):
        return target.available(record, disposal_allowed=allowed)
    if isinstance(target, west_reward.Purchase):
        return target.available(record, user, not allowed)
    if isinstance(target, (Exchange, Craft, Dismantle)):
        return allowed and target.available(record)
    if isinstance(target, FeatherGroup):
        return (allowed
                and record.get("featherBag") == target.original
                and bool(feather_candidates(project_feather_bag(record.get("featherBag")), target.qualities)))
    if not target.equipment:
        return (use_unlocked(record,target.item_id) and item_roles(record) == target.roles and
                matching_quantity(record, target.item_id) == target.quantity)
    rows = bag_rows(record.get("equipsBag"))
    if rows is None or not allowed or target.members is None or gear_members(record) != target.members:
        return False
    matches = [row for row in rows if entity_key(row) == target.entity]
    return len(matches) == 1 and matches[0] == target.original and saleable_equipment(matches[0])


def receipt_matches(target, reply, record):
    """Reject contradictory fields even if a fresh bag happens to show the expected delta."""
    def matches(field, expected):
        return field not in reply or wire_uint(reply[field]) == expected

    if isinstance(target, CompanionTarget):
        # HorseMediator 30389/30390 and PetMediator 32582/32583 echo the
        # individual. A nickname suffix is not part of the instance key.
        if "entityId" in reply and companion_id(reply) != target.entity:
            return False
        return not target.player or (matches("status", target.player) and matches("pNum", target.player))
    if isinstance(target, Craft):
        return target.receipt_matches(reply, record)
    if isinstance(target, Dismantle):
        # DismantleMediator 35644 removes this individual from the bag.
        return "entityId" not in reply or reply["entityId"] == target.entity
    if not isinstance(target, (PropSale, InventoryTarget)):
        return True
    if not matches("itemId", target.item_id):
        return False
    if "totalSpirit" in reply:
        total = wire_uint(reply["totalSpirit"], MAX_EXACT)
        if total is None or total != soul_balance(record):
            return False
    # BackPackMediator 30770 uses the sold instance and final balance.
    if isinstance(target, PropSale):
        return matches("bagType", 1) and reply.get("entityId", "") == ""
    if target.equipment:
        return matches("bagType", 0) and ("entityId" not in reply or reply["entityId"] == target.entity)
    # BackPackMediator 30767 defaults a missing/zero useNum to one.
    return matches("pNum", target.player) and wire_uint(reply.get("useNum", 1)) in (0, 1)


def change_observed(target, record):
    if isinstance(target, (CompanionTarget, PropSale)):
        return target.confirmed(record)
    if isinstance(target, (Exchange, Dismantle)):
        return target.confirmed(record)
    if isinstance(target, FeatherGroup):
        bag = project_feather_bag(record.get("featherBag"))
        if feather_candidates(bag, target.qualities) != []:
            return False
        original = project_feather_bag(target.original)
        return (original is not None and original["capacity"] == bag["capacity"] and
                [r for r in original["rows"] if r["qualityCode"] not in target.qualities] == bag["rows"])
    if not target.equipment:
        return matching_quantity(record, target.item_id) == target.quantity - 1
    return removed_one(record, target.members, target.entity, target.item_id)
