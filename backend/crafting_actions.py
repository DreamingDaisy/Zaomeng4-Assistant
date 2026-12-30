"""Bind a single crafting attempt and its ingredients to one inventory snapshot."""
from collections import Counter, defaultdict
from copy import deepcopy
from dataclasses import dataclass
from pathlib import Path
from uuid import uuid4
import json

from inventory_projection import bag_rows, project_bag, uint
from resource_projection import number, wire_uint

MAKE = "scene.equipHandler.makingItem"
COMPOSE = "scene.equipHandler.composite2"
DISMANTLE = "scene.equipHandler.dismantleEquip"
path = Path(__file__).with_name("crafting-recipes.json")
if not path.is_file():
    path = path.parent.parent / "src/DreamAssistant.Core/Data/crafting-recipes.json"
RECIPES = json.loads(path.read_text(encoding="utf8"))["recipes"]


def items(record):
    bag = project_bag(record.get("itemsBag"), False)
    if bag is None:
        return None
    counts = Counter()
    for row in bag["rows"]:
        counts[row["itemId"]] += row["quantity"]
    return counts


def equipment(record):
    rows = bag_rows(record.get("equipsBag"))
    if rows is None:
        return None
    index = {}
    for row in rows:
        key = row.get("entityId") if isinstance(row, dict) else None
        if (not isinstance(key, str) or not key.strip() or not key.isprintable()
                or key in index or not uint(row.get("id")) or not uint(row.get("count", 1))):
            return None
        index[key] = row
    return index


def gear_members(record):
    """Private, order-independent evidence shared by sale and dismantle tickets."""
    rows = equipment(record)
    if rows is None:
        return None
    return frozenset((key, uint(raw["id"]), uint(raw.get("count", 1))) for key, raw in rows.items())


def removed_one(record, before, entity, item_id):
    # Ignore row order and unrelated stat changes. Neither losing an ID nor
    # replacing another instance of the same item counts as a single removal.
    expected = (entity, item_id, 1)
    return before is not None and expected in before and gear_members(record) == before - {expected}


@dataclass(frozen=True)
class Craft:
    recipe: dict
    variant: dict
    selected: tuple
    gear: dict
    stock: Counter
    souls: int

    def request(self):
        if self.recipe["kind"] == "equipment":
            return MAKE, {"makeId": self.recipe["id"]}
        return COMPOSE, {"itemId": self.recipe["resultItemId"], "material": list(self.selected),
                         "pNum": 1, "useProbabilityItem": 0}

    def available(self, record):
        gear = equipment(record)
        if (gear is None or gear != self.gear or number(record.get("spirit")) != self.souls
                or items(record) != self.stock):
            return False
        cap = uint(record["equipsBag"].get("itemCount"))
        return cap is not None and cap >= len(gear) + (0 if self.selected else 1)

    def result(self, record):
        gear = equipment(record)
        if gear is None or number(record.get("spirit")) != self.souls - self.variant["soulCost"]:
            return None
        fresh = gear.keys() - self.gear.keys()
        if len(fresh) != 1 or self.gear.keys() - gear.keys() != set(self.selected):
            return None
        product, = fresh
        if (uint(gear[product].get("id")) != self.recipe["resultItemId"]
                or uint(gear[product].get("count", 1)) != 1):
            return None
        for key in self.gear.keys() & gear.keys():
            old, new = self.gear[key], gear[key]
            if (uint(old["id"]) != uint(new["id"]) or
                    uint(old.get("count", 1)) != uint(new.get("count", 1))):
                return None
        expected = self.stock.copy()
        for row in self.variant["requirements"]:
            if row["bag"] == "items":
                expected[row["itemId"]] -= row["quantity"]
        if items(record) != expected:
            return None
        return product

    def receipt_matches(self, reply, record):
        # V59.6 MakeMediator 34062 and CompoundMediator 36726. Missing
        # optional fields leave the full ingredient/product proof in charge.
        if self.selected:
            if "isSuccess" in reply and wire_uint(reply["isSuccess"]) != 1:
                return False
        elif "makeId" in reply and wire_uint(reply["makeId"]) != self.recipe["id"]:
            return False
        if "totalSpirit" in reply and wire_uint(reply["totalSpirit"], 2**53-1) != self.souls-self.variant["soulCost"]:
            return False
        if "item" not in reply:
            return True
        item = reply["item"]
        if not isinstance(item, dict) or ("id" in item and wire_uint(item["id"]) != self.recipe["resultItemId"]):
            return False
        if "entityId" in item:
            product = self.result(record)
            return product is not None and item["entityId"] == product
        return True


@dataclass(frozen=True)
class Dismantle:
    entity: str
    original: dict
    members: frozenset

    def request(self):
        return DISMANTLE, {"entityId": self.entity, "type": 0}

    def available(self, record):
        return (gear_members(record) == self.members
                and (equipment(record) or {}).get(self.entity) == self.original)

    def confirmed(self, record):
        return removed_one(record, self.members, self.entity, uint(self.original["id"]))


def issue_crafts(record, view, targets):
    souls = number(record.get("spirit"))
    gear = equipment(record)
    stock = items(record)
    if gear is None or stock is None or souls is None or view["equipment"] is None:
        return
    cap = view["equipment"]["capacity"]
    if cap is None:
        return
    gear = deepcopy(gear)
    pool = defaultdict(list)
    for (key, raw), row in zip(gear.items(), view["equipment"]["rows"], strict=True):
        if row.get("instanceToken") and row["locked"] is False and row["quantity"] == 1 and row["level"] == 0:
            pool[row["itemId"]].append((key, row["instanceToken"]))
    tickets = {}
    for recipe in RECIPES:
        treasure = recipe["kind"] == "treasure"
        if not treasure and (len(gear) >= cap or not stock[recipe["id"]]):
            continue
        for index, variant in enumerate(recipe["variants"]):
            if variant["soulCost"] > souls or variant.get("probability", 1) != 1:
                continue
            needed = Counter()
            for req in variant["requirements"]:
                needed[req["itemId"]] += req["quantity"]
            if any(q > (len(pool[i]) if treasure else stock[i]) for i, q in needed.items()):
                continue
            chosen = [pair for i, q in needed.items() for pair in pool[i][:q]] if treasure else []
            action = uuid4().hex
            targets[action] = Craft(recipe, variant, tuple(e for e, _ in chosen), gear, stock, souls)
            tickets[f"{recipe['id']}-{index}"] = {"key": action, "tokens": [t for _, t in chosen]}
    view["craftKeys"] = tickets


def mark_product(target, record, view, targets):
    key = target.result(record)
    if key is None or view["equipment"] is None:
        return False
    for raw, row in zip(bag_rows(record["equipsBag"]), view["equipment"]["rows"], strict=True):
        if raw["entityId"] == key:
            row["crafted"] = True
            # A material identity is not authorization to dismantle its product.
            if (target.selected and view.get("saleProtected") is False and
                    row.get("instanceToken") and row["locked"] is False):
                action = uuid4().hex
                targets[action] = Dismantle(key, deepcopy(raw), gear_members(record))
                row["dismantleKey"] = action
            return True
    return False
