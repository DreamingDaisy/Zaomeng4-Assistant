"""Synthetic inventory transactions. Never use an account or a live connection."""
import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import test_crafting_actions as crafting
import test_inventory_actions as inventory
from crafting_actions import MAKE, COMPOSE, DISMANTLE
from inventory_actions import SELL_EQUIPMENT, USE_ITEM


class InventoryReceiptTests(unittest.TestCase):
    def fixture(self, *, craft=False):
        f = crafting.CraftChecks() if craft else inventory.InventoryActionTests()
        f.setUp()
        self.addCleanup(f.doCleanups)
        self.addCleanup(f.tearDown)
        return f

    def intercept(self, f, route, fields, change=None):
        old = f.session.connection.request
        calls = []

        def receive(name, body):
            if name != route:
                return old(name, body)
            calls.append(1)
            reply = old(name, body)
            if change:
                change()
            return dict(reply, **fields)

        f.session.connection.request = receive
        return calls

    def outcome(self, f, key, calls, ok):
        result = f.apply(key)
        self.assertEqual(result["status"], "completed" if ok else "accepted")
        if not ok:
            self.assertIsNone(result["inventory"])
            self.assertFalse(f.session.inventory_actions.targets)
        self.assertEqual(f.apply(key)["status"], "stale")
        self.assertEqual(len(calls), 1)
        return result["inventory"]

    def test_sale_proves_the_exact_survivors_even_for_similar_items(self):
        for case in ("missing-id", "both-gone", "replacement", "target-replaced",
                     "duplicate", "number-changed", "quantity-changed", "valid-reordered"):
            with self.subTest(case=case):
                f = self.fixture()
                f.equipment.append(dict(id=200001002, entityId="gear-C", atk=17, lock=1))
                original = f.equipment[0].copy()
                rows = f.read()["equipment"]["rows"]
                def change():
                    if case == "missing-id":
                        original.pop("entityId")
                        f.equipment.append(original)
                    elif case == "both-gone":
                        f.equipment.pop()
                    elif case == "replacement":
                        f.equipment[1]["entityId"] = "another"
                    elif case == "target-replaced":
                        f.equipment.append(dict(original, entityId="different"))
                    elif case == "duplicate":
                        f.equipment[1]["entityId"] = "gear-B"
                    elif case == "number-changed":
                        f.equipment[0]["id"] += 1
                    elif case == "quantity-changed":
                        f.equipment[1]["count"] = 2
                    else:
                        f.equipment.reverse()
                        f.equipment[0]["time"] = 22
                calls = self.intercept(f, SELL_EQUIPMENT, {}, change)
                after = self.outcome(f, rows[0]["actionKey"], calls, case == "valid-reordered")
                if after:
                    self.assertEqual(after["equipment"]["rows"][1]["instanceToken"], rows[1]["instanceToken"])
                    self.assertNotIn("actionKey", after["equipment"]["rows"][0])

    def test_incomplete_or_changed_gear_cannot_be_sold_with_an_old_ticket(self):
        for field, value in (("entityId", None), ("entityId", "gear-A"), ("entityId", ""),
                             ("entityId", "other"), ("count", 2), ("count", 0), ("count", True)):
            with self.subTest(field=field, value=value):
                f = self.fixture()
                key = f.read()["equipment"]["rows"][0]["actionKey"]
                f.equipment[1][field] = value
                self.assertEqual(f.apply(key)["status"], "stale")
                self.assertFalse(f.sent)

    def test_cross_save_reread_before_or_after_sale_never_confirms(self):
        for change_at in (1, 2):
            with self.subTest(change_at=change_at):
                f = self.fixture()
                key = f.read()["equipment"]["rows"][0]["actionKey"]
                reenter = f.session.reenter_daily_phase
                reads = []
                def changed():
                    result = reenter()
                    reads.append(1)
                    if len(reads) == change_at:
                        f.session.daily_scene["curRecord"]["_id"] = "other"
                    return result
                f.session.reenter_daily_phase = changed
                result = f.apply(key)
                self.assertEqual(result["status"], "stale" if change_at == 1 else "accepted")
                self.assertIsNone(result["inventory"])
                self.assertEqual(len(f.sent), change_at - 1)

    def test_sale_optional_fields_checked_individually(self):
        for gear in (False, True):
            item = 200001002 if gear else 149000001
            expected = dict(bagType=0 if gear else 1, itemId=item,
                            entityId="gear-A" if gear else "", totalSpirit=10000000 if gear else 10000002)
            for fields, ok in (({}, True), (expected, True), ({"itemId":str(item)}, True),
                               ({"bagType":int(gear)}, False), ({"itemId":999}, False),
                               ({"entityId":"gear-B"}, False), ({"totalSpirit":4}, False),
                               ({"totalSpirit":None}, False), ({"bagType":False}, False)):
                with self.subTest(gear=gear, fields=fields):
                    f = self.fixture()
                    view = f.read()
                    key = (view["equipment"]["rows"][0]["actionKey"] if gear
                           else view["items"]["rows"][0]["saleKey"])
                    calls = self.intercept(f, SELL_EQUIPMENT, fields)
                    self.outcome(f, key, calls, ok)

    def test_prop_sale_discount_rounds_once_and_proves_actual_credit(self):
        cases = [(item, 1, 50, 10, True) for item in (143300006, 143200004, 143200005)]
        cases += [(100000001, count, 1, amount, True) for count, amount in ((1, 1), (2, 1), (5, 1), (6, 2))]
        cases += [(143300006, 1, 50, 50, False), (100000001, 6, 1, 6, False)]
        for item, count, price, amount, ok in cases:
            with self.subTest(item=item, count=count, amount=amount):
                f = self.fixture()
                f.items = [{"id":item, "count":count}]
                f.sale_income = amount
                row = f.read()["items"]["rows"][0]
                self.assertEqual(row["salePrice"], price)
                fields = dict(itemId=item, bagType=1, entityId="", totalSpirit=f.souls+amount)
                calls = self.intercept(f, SELL_EQUIPMENT, fields)
                self.outcome(f, row["saleKey"], calls, ok)
                self.assertEqual(f.sent, [(SELL_EQUIPMENT, {"bagType":1, "itemId":item})])

    def test_prop_sale_exact_balance_range_uses_discounted_credit(self):
        f = self.fixture()
        f.items = [{"id":143300006, "count":1}]
        f.souls = 9007199254740991-9
        self.assertNotIn("saleKey", f.read()["items"]["rows"][0])
        f.souls -= 1
        self.assertIn("saleKey", f.read()["items"]["rows"][0])

    def test_single_use_item_id_role_and_count(self):
        for fields, ok in (({}, True), ({"itemId":149000001,"pNum":2,"useNum":1}, True),
                           ({"useNum":0}, True), ({"itemId":42}, False),
                           ({"pNum":1}, False), ({"useNum":2}, False), ({"useNum":False}, False)):
            with self.subTest(fields=fields):
                f = self.fixture()
                f.players = dict(p1=dict(kindName="悟空",level=35), p2=dict(kindName="唐僧",level=42))
                key = f.read()["items"]["rows"][0]["secondActionKey"]
                calls = self.intercept(f, USE_ITEM, fields)
                self.outcome(f, key, calls, ok)

    def test_pet_and_mount_receipts_release_or_deploy(self):
        for mount in (False, True):
            for role in (0, 1, 2):
                cases = [({}, True), ({"entityId":"unit-B"}, True), ({"entityId":"unit-B;同名"}, True),
                         ({"entityId":"unit-A"}, False), ({"entityId":None}, False)]
                if role:
                    cases += [({"status":role}, True), ({"status":3-role}, False),
                              ({"status":True}, False), ({"pNum":3-role}, False)]
                for fields, ok in cases:
                    with self.subTest(mount=mount, role=role, fields=fields):
                        f = self.fixture()
                        members = [dict(id=1000100 if mount else 2000100, entityId="unit-"+s+";同名",
                                        status=0, lock=0) for s in "AB"]
                        f.players = dict(p1=dict(kindName="悟空",level=35), p2=dict(kindName="唐僧",level=42))
                        f.players["horseList" if mount else "petList"] = {
                            "itemCount":12, "horses" if mount else "pets":members}
                        bag = f.read()["mounts" if mount else "pets"]
                        key = bag["actions"][bag["rows"][1]["comparisonTag"]][("release","first","second")[role]]
                        calls = []
                        previous = f.session.connection.request
                        def receive(route, body):
                            if not route.startswith("scene.animalHandler."):
                                return previous(route, body)
                            calls.append(1)
                            self.assertEqual(body["entityId"],"unit-B")
                            if role:
                                members[1]["status"] = role
                            else:
                                members.pop()
                            return dict(code=200, **fields)
                        f.session.connection.request = receive
                        self.outcome(f, key, calls, ok)

    def compose(self):
        f = self.fixture(craft=True)
        f.gear += [dict(id=i, entityId=f"part{j}", level=0)
                   for j,i in enumerate((210001001,211001001,215000001))]
        return f, f.read()["craftKeys"]["419000001-0"]["key"]

    def test_crafting_receipt_conflict_never_issues_a_product_action(self):
        for treasure in (False, True):
            expected = 419000001 if treasure else 231001002
            good = dict(id=expected, entityId="new-magic" if treasure else "new-1")
            fields = dict(isSuccess=1, totalSpirit=9900) if treasure else dict(makeId=119310001, totalSpirit=8000)
            for reply, ok in (({}, True), (dict(fields, item=good), True),
                              ({"isSuccess":0} if treasure else {"makeId":3}, False),
                              ({"totalSpirit":0}, False), ({"item":{"id":77}}, False),
                              ({"item":dict(good, entityId="old")}, False)):
                with self.subTest(treasure=treasure, reply=reply):
                    if treasure:
                        f, key = self.compose()
                    else:
                        f = self.fixture(craft=True)
                        key = f.read()["craftKeys"]["119310001-0"]["key"]
                    calls = self.intercept(f, COMPOSE if treasure else MAKE, reply)
                    self.outcome(f, key, calls, ok)

    def test_dismantle_only_the_new_treasure_and_retain_existing_gear(self):
        for case in ("ok", "missing-id", "collateral", "replacement", "wrong-id", "wrong-count"):
            with self.subTest(case=case):
                f, key = self.compose()
                made = f.apply(key)["inventory"]
                product, = [r for r in made["equipment"]["rows"] if r.get("crafted")]
                def change():
                    if case == "missing-id":
                        f.gear[0].pop("entityId")
                    elif case == "collateral":
                        f.gear.clear()
                    elif case == "replacement":
                        f.gear[0]["entityId"] = "other"
                    elif case == "wrong-count":
                        f.gear[0]["count"] = 2
                reply = {"entityId":"old" if case == "wrong-id" else "new-magic"}
                calls = self.intercept(f, DISMANTLE, reply, change)
                self.outcome(f, product["dismantleKey"], calls, case == "ok")
