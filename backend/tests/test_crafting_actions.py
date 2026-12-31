from collections import Counter
import unittest

import official_game_backend as backend
from crafting_actions import MAKE, COMPOSE, DISMANTLE, RECIPES
from inventory_actions import InventoryActions
from test_official_game_backend import FakeConnection, fixture_entry_version


class CraftChecks(unittest.TestCase):
    def setUp(self):
        FakeConnection.created = []
        FakeConnection.scene_id = "object-for-slot-2"
        FakeConnection.reject = None
        self.session = backend.OfficialGameSession(FakeConnection, version_resolver=fixture_entry_version)
        self.session.connect({"uid": "123", "userName": "synthetic", "displayName": "测试",
                              "token": "TEST-ONLY", "userAgent": "test-agent"})
        self.session.select(1)
        self.gear = [{"id": 231001002, "entityId": "old", "atk": 999}]
        self.items = [{"id": i, "count": n} for i, n in [(119310001, 2), (102000001, 80), (104000001, 80)]]
        self.souls = 10000
        self.calls = []
        self.mode = ""
        self.scene_user = {"isPassword":0,"gem":11}
        self.addCleanup(self.session.disconnect)
        original = self.session.connection.request

        def receive(route, body):
            if route == backend.ROUTE_SCENE:
                return {"code": 200, "user": dict(self.scene_user),
                        "curRecord": {"_id": FakeConnection.scene_id, "spirit": self.souls,
                                      "itemsBag": {"itemCount": 40, "items": self.items},
                                      "equipsBag": {"itemCount": 30, "items": self.gear}}}
            if route not in (MAKE, COMPOSE, DISMANTLE):
                return original(route, body)
            self.calls.append((route, body))
            if self.mode == "lock-after":
                self.scene_user["isPassword"]=2
            if self.mode == "timeout":
                raise backend.RequestTimeout("timeout")
            if route == MAKE:
                self.souls -= 2000 if self.mode != "wrong-cost" else 2001
                for row, count in zip(self.items, (1, 40, 40)):
                    row["count"] -= count
                self.items = [r for r in self.items if r["count"]]
                self.gear.insert(0, {"id": 231001002, "entityId": f"new-{len(self.calls)}", "atk": 19})
                if self.mode == "ambiguous":
                    self.gear.append({"id": 231001002, "entityId": "extra"})
            elif route == COMPOSE:
                self.souls -= 100
                self.gear = [r for r in self.gear if r["entityId"] not in body["material"]]
                self.gear.append({"id": 419000001, "entityId": "new-magic", "growthRate": 1.3, "fiveElements": "1,3"})
            else:
                self.gear = [r for r in self.gear if r["entityId"] != body["entityId"]]
            return {"code": 200}
        self.session.connection.request = receive

    def read(self):
        return self.session.command({"id": 4, "command": "inventory"})["inventory"]

    def apply(self, key):
        return self.session.command({"id": 5, "command": "inventory-action", "actionKey": key})

    def _omit_optional_flag(self):
        from inventory_actions import AUTH_OMITTED
        self.session.login_protection=AUTH_OMITTED
        self.scene_user.pop("isPassword",None)
        self.session.scene_protection=None

    def test_catalog_issues_all_541_variants_with_exact_materials(self):
        count = 0
        self._omit_optional_flag()
        coverage=Counter()
        for recipe in RECIPES:
            for index, variant in enumerate(recipe["variants"]):
                props, gear = Counter(), []
                for r in variant["requirements"]:
                    if r["bag"] == "items":
                        props[r["itemId"]] += r["quantity"]
                    else:
                        gear.extend({"id": r["itemId"], "entityId": f"g{len(gear)}", "level": 0} for _ in range(r["quantity"]))
                record = {"spirit": variant["soulCost"], "itemsBag": {"items": [{"id": k, "count": v} for k,v in props.items()]},
                          "equipsBag": {"itemCount": 20, "items": gear}}
                actions = InventoryActions()
                name=f"{recipe['id']}-{index}"
                sparse=actions.snapshot(1,record,{},account_status=self.session.inventory_status())
                self.assertIn(name,sparse["craftKeys"])
                coverage[recipe["kind"]]+=1
                scoped=actions.snapshot(1, record, {"isPassword":2},account_status="protected",standard_operations=True)
                self.assertIn(name,scoped["craftKeys"])
                self.assertTrue(scoped["saleProtected"])
                self.assertFalse(any("actionKey" in row or "dismantleKey" in row for row in scoped["equipment"]["rows"]))
                self.assertNotIn("craftKeys",actions.snapshot(1,record,{"isPassword":2},account_status="default"))
                bag = actions.snapshot(1, record, {"isPassword": 0})
                key = bag["craftKeys"][f"{recipe['id']}-{index}"]["key"]
                target = actions.take(key, 1, record)
                self.assertTrue(target.available(record))
                self.assertEqual(target.selected, tuple(r["entityId"] for r in gear))
                count += 1
        self.assertEqual(count, 541)
        self.assertEqual(coverage,{"equipment":317,"treasure":224})

    def test_tanwang_jade_uses_the_same_mold_cost_and_exact_product(self):
        actions = InventoryActions()
        key = "119400037-0"
        ingredients = [{"id": item, "count": count} for item, count in
                       [(119400037, 1), (179600027, 15), (179600029, 20)]]
        record = {"spirit": 2000, "itemsBag": {"items": ingredients},
                  "equipsBag": {"itemCount": 2, "items": []}}
        def snapshot():
            return actions.snapshot(1, record, {"isPassword": 0})
        for row in ingredients:
            row["count"] -= 1
            self.assertNotIn(key, snapshot().get("craftKeys", {}))
            row["count"] += 1
        record["spirit"] = 1999
        self.assertNotIn(key, snapshot().get("craftKeys", {}))
        record["spirit"] = 2000
        target = actions.take(snapshot()["craftKeys"][key]["key"], 1, record)
        self.assertTrue(target.available(record))
        self.assertEqual(target.request(), (MAKE, {"makeId": 119400037}))
        product = {"id": 213024001, "entityId": "new-jade"}
        after = {"spirit": 0, "itemsBag": {"items": []},
                 "equipsBag": {"itemCount": 2, "items": [product]}}
        self.assertEqual(target.result(after), "new-jade")
        product["id"] = 212013041
        self.assertIsNone(target.result(after))
        self.gear = [{"id": k, "entityId": str(k)} for k in (213024001, 212013041, 212023041)]
        rows = self.read()["equipment"]["rows"]
        self.assertEqual([r["category"] for r in rows], ["灵钰", "饰品", "饰品"])
        self.assertEqual([r["equipmentPart"] for r in rows], ["ornamentMo"] * 3)
        self.assertFalse(self.calls)

    def test_huanxiang_only_open_armor_recipes_use_their_own_scroll_and_both_materials(self):
        names = ["幻响玄甲", "幻响梵裟", "幻响镇铠", "幻响风衫", "幻响云袍", "幻响音裳", "幻响灵衣"]
        actions = InventoryActions()
        for index in range(8):
            scroll = 119480037 + index * 10000
            key = f"{scroll}-0"
            stock = [{"id": scroll, "count": 1}, {"id": 102000017, "count": 195},
                     {"id": 104000017, "count": 195}]
            record = {"spirit": 2000, "itemsBag": {"items": stock},
                      "equipsBag": {"itemCount": 1, "items": []}}
            view = actions.snapshot(1, record, {"isPassword": 0})
            if index == 7:
                self.assertNotIn(key, view.get("craftKeys", {}))
                self.assertNotIn("saleKey", view["items"]["rows"][0])
                continue
            token = view["craftKeys"][key]["key"]
            target = actions.take(token, 1, record)
            self.assertEqual(target.request(), (MAKE, {"makeId": scroll}))
            self.assertEqual(target.recipe["name"], names[index])
            product = {"id": 212011051 + index, "entityId": "new-armor"}
            after = {"spirit": 0, "itemsBag": {"items": []}, "equipsBag": {"items": [product]}}
            self.assertEqual(target.result(after), "new-armor")
            product["id"] = 212011058
            self.assertIsNone(target.result(after))
            self.assertNotIn("craftKeys", actions.snapshot(1, record, {"isPassword": 2}))
            for item in stock:
                item["count"] -= 1
                self.assertNotIn(key, actions.snapshot(1, record, {"isPassword": 0}).get("craftKeys", {}))
                item["count"] += 1
            record["spirit"] -= 1
            self.assertNotIn(key, actions.snapshot(1, record, {"isPassword": 0}).get("craftKeys", {}))

    def test_issue5_equipment_with_protected_account_keeps_every_product(self):
        self.session.login_protection=2
        self.scene_user["isPassword"]="2"
        first=self.read()
        self.assertTrue(first["saleProtected"])
        self.assertTrue(first["craftAndExchangeAvailable"])
        for _ in range(2):
            key=first["craftKeys"]["119310001-0"]["key"]
            result=self.apply(key)
            self.assertEqual(result["status"],"completed")
            first=result["inventory"]
            product,=[x for x in first["equipment"]["rows"] if x.get("crafted")]
            self.assertNotIn("actionKey",product)
            self.assertNotIn("dismantleKey",product)
            self.assertEqual(self.apply(key)["status"],"stale")
        self.assertEqual([r for r,_ in self.calls],[MAKE,MAKE])
        self.assertEqual(self.souls,6000)

    def test_issue5_protected_treasure_materials_are_not_sale_tickets(self):
        self.session.login_protection="2"
        self.scene_user.pop("isPassword")
        self.gear+=[dict(id=i,entityId="part"+str(j),level=0,lock=0)
                    for j,i in enumerate((210001001,211001001,215000001))]
        view=self.read()
        self.assertFalse(any("actionKey" in x for x in view["equipment"]["rows"]))
        ticket=view["craftKeys"]["419000001-0"]
        self.assertEqual(len(set(ticket["tokens"])),3)
        self.gear[-1]["lock"]=1
        self.assertEqual(self.apply(ticket["key"])["status"],"stale")
        self.assertNotIn("419000001-0",self.read()["craftKeys"])
        self.gear[-1].update(lock=0,level=1)
        self.assertNotIn("419000001-0",self.read()["craftKeys"])
        self.gear[-1]["level"]=0
        made=self.apply(self.read()["craftKeys"]["419000001-0"]["key"])
        self.assertEqual(made["status"],"completed")
        product,=[x for x in made["inventory"]["equipment"]["rows"] if x.get("crafted")]
        self.assertNotIn("actionKey",product)
        self.assertNotIn("dismantleKey",product)
        self.assertEqual([r for r,_ in self.calls],[COMPOSE])

    def test_issue5_conflicting_or_invalid_protection_and_stale_save_fail_closed(self):
        self.session.login_protection=2
        self.scene_user["isPassword"]=2
        key=self.read()["craftKeys"]["119310001-0"]["key"]
        self.scene_user["isPassword"]=0
        self.assertEqual(self.apply(key)["status"],"stale")
        for flag in (0,1,3,False,"invalid"):
            self.scene_user["isPassword"]=flag
            view=self.read()
            self.assertNotIn("craftAndExchangeAvailable",view)
            self.assertNotIn("craftKeys",view)
            self.assertNotIn("shopKeys",view)
        self.scene_user["isPassword"]=2
        self.read()
        self.session.daily_scene["curRecord"]["_id"]="other"
        self.assertFalse(self.session._standard_inventory_operations())
        self.assertFalse(self.calls)

    def test_issue5_server_refusal_stops_without_reusing_ticket(self):
        self.session.login_protection=2
        self.scene_user["isPassword"]=2
        key=self.read()["craftKeys"]["119310001-0"]["key"]
        received=[]
        original=self.session.connection.request
        def reject(route,body):
            if route==MAKE:
                received.append(route)
                return {"code":500}
            return original(route,body)
        self.session.connection.request=reject
        self.assertEqual(self.apply(key)["status"],"rejected")
        self.assertEqual(self.apply(key)["status"],"stale")
        self.assertEqual(received,[MAKE])

    def test_default_craft_rechecks_account_materials_and_uniqueness(self):
        self._omit_optional_flag()
        view=self.read()
        self.assertEqual(view["saleProtection"],"default")
        key=view["craftKeys"]["119310001-0"]["key"]
        self.scene_user["isPassword"]=2
        self.assertEqual(self.apply(key)["status"],"stale")
        self.assertNotIn("craftKeys",self.read())
        self.assertFalse(self.calls)
        self.scene_user["isPassword"]=1
        key=self.read()["craftKeys"]["119310001-0"]["key"]
        self.items[1]["count"]=39
        self.assertEqual(self.apply(key)["status"],"stale")
        self.assertNotIn("119310001-0",self.read()["craftKeys"])
        self.assertFalse(self.calls)

    def test_protection_after_make_keeps_product_without_disposal_key(self):
        self._omit_optional_flag()
        self.mode="lock-after"
        key=self.read()["craftKeys"]["119310001-0"]["key"]
        answer=self.apply(key)
        self.assertEqual(answer["status"],"completed")
        result=answer["inventory"]
        self.assertEqual(result["saleProtection"],"protected")
        self.assertNotIn("craftKeys",result)
        product,=[row for row in result["equipment"]["rows"] if row.get("crafted")]
        self.assertNotIn("actionKey",product)
        self.assertNotIn("dismantleKey",product)
        self.assertEqual(self.apply(key)["status"],"stale")
        self.assertEqual(len(self.calls),1)

    def test_default_treasure_rechecks_status_before_dismantling(self):
        self._omit_optional_flag()
        self.gear+=[{"id":i, "entityId": "part"+str(j), "level":0}
                    for j,i in enumerate((210001001,211001001,215000001))]
        key=self.read()["craftKeys"]["419000001-0"]["key"]
        result=self.apply(key)
        self.assertEqual(result["status"],"completed")
        product,=[row for row in result["inventory"]["equipment"]["rows"] if row.get("crafted")]
        self.scene_user["isPassword"]=2
        self.assertEqual(self.apply(product["dismantleKey"])["status"],"stale")
        self.assertEqual(len(self.calls),1)
        self.assertEqual({r["entityId"] for r in self.gear},{"old","new-magic"})

    def _inject_receipt(self, expected_route, values):
        original = self.session.connection.request
        def receive(route, body):
            response = original(route, body)
            if route == expected_route:
                response.update(values)
            return response
        self.session.connection.request = receive

    def test_make_conflicting_points_cannot_mark_sell_or_repeat(self):
        self._omit_optional_flag()
        self._inject_receipt(MAKE, {"gem":10})  # both scene reads report 11
        key = self.read()["craftKeys"]["119310001-0"]["key"]
        result = self.apply(key)
        self.assertEqual(result["status"], "accepted")
        self.assertIsNone(result["inventory"])
        self.assertFalse(self.session.inventory_actions.targets)
        self.assertEqual(self.apply(key)["status"], "stale")
        self.assertEqual(len(self.calls), 1)

    def test_compose_invalid_wallet_never_issues_product_or_dismantle_ticket(self):
        self._omit_optional_flag()
        self.gear += [dict(id=i, entityId=f"part{j}", level=0)
                      for j,i in enumerate((210001001,211001001,215000001))]
        self._inject_receipt(COMPOSE, {"gem":-1})
        key = self.read()["craftKeys"]["419000001-0"]["key"]
        result = self.apply(key)
        self.assertEqual(result["status"], "accepted")
        self.assertIsNone(result["inventory"])
        self.assertFalse(self.session.inventory_actions.targets)
        self.assertEqual(self.apply(key)["status"], "stale")
        self.assertEqual([r for r,_ in self.calls], [COMPOSE])

    def test_dismantle_wallet_conflict_stops_batch_even_if_equipment_disappears(self):
        self._omit_optional_flag()
        self.gear += [dict(id=i, entityId=f"part{j}", level=0)
                      for j,i in enumerate((210001001,211001001,215000001))]
        self._inject_receipt(DISMANTLE, {"gem":10})
        result = self.apply(self.read()["craftKeys"]["419000001-0"]["key"])
        product, = [r for r in result["inventory"]["equipment"]["rows"] if r.get("crafted")]
        key = product["dismantleKey"]
        result = self.apply(key)
        self.assertEqual(result["status"], "accepted")
        self.assertIsNone(result["inventory"])
        self.assertEqual(self.apply(key)["status"], "stale")
        self.assertEqual([r for r,_ in self.calls], [COMPOSE, DISMANTLE])

    def test_make_preserves_free_route_when_wallet_not_reported(self):
        self._omit_optional_flag()
        self.scene_user.pop("gem")
        result = self.apply(self.read()["craftKeys"]["119310001-0"]["key"])
        self.assertEqual(result["status"], "completed")
        self.assertEqual(len(self.calls), 1)

    def test_scroll_craft_identifies_only_the_new_item_and_rotates_key(self):
        key = self.read()["craftKeys"]["119310001-0"]["key"]
        first = self.apply(key)
        self.assertEqual(first["status"], "completed")
        self.assertEqual(self.calls, [(MAKE, {"makeId": 119310001})])
        self.assertEqual([r["attributes"]["atk"] for r in first["inventory"]["equipment"]["rows"] if r.get("crafted")], [19])
        self.assertEqual(self.apply(key)["status"], "stale")
        second = self.apply(first["inventory"]["craftKeys"]["119310001-0"]["key"])
        self.assertEqual(second["status"], "completed")
        self.assertNotIn("119310001-0", second["inventory"]["craftKeys"])

    def test_compose_exact_unlocked_instances_then_dismantle_only_new_product(self):
        self.gear += [{"id": 210001001, "entityId": "locked", "lock": 1}, {"id": 210001001, "entityId": "leveled", "level": 4}]
        self.gear += [{"id": i, "entityId": "part"+str(j), "level": 0} for j,i in enumerate((210001001,211001001,215000001))]
        view = self.read()
        self.assertNotIn("part0", repr(view))
        result = self.apply(view["craftKeys"]["419000001-0"]["key"])
        self.assertEqual(result["status"], "completed")
        self.assertEqual(self.calls, [(COMPOSE, {"itemId": 419000001, "material": ["part0","part1","part2"],
                                                 "pNum": 1, "useProbabilityItem": 0})])
        product, = [r for r in result["inventory"]["equipment"]["rows"] if "dismantleKey" in r]
        self.assertEqual(product["fiveElements"], [1,3])
        self.assertEqual(self.apply(product["dismantleKey"])["status"], "completed")
        self.assertEqual(self.calls[-1], (DISMANTLE, {"entityId": "new-magic", "type": 0}))
        self.assertEqual([r["entityId"] for r in self.gear], ["old","locked","leveled"])

    def test_changed_inventory_and_timeout_stop_without_replay(self):
        key = self.read()["craftKeys"]["119310001-0"]["key"]
        self.items[1]["count"] -= 1
        self.assertEqual(self.apply(key)["status"], "stale")
        self.assertFalse(self.calls)
        self.mode = "timeout"
        key = self.read()["craftKeys"]["119310001-0"]["key"]
        self.assertEqual(self.apply(key)["status"], "uncertain")
        self.assertEqual(self.apply(key)["status"], "stale")
        self.assertEqual(len(self.calls), 1)

    def test_multiple_new_outputs_or_wrong_cost_never_marked(self):
        for mode in ("ambiguous", "wrong-cost"):
            self.mode = mode
            reply = self.apply(self.read()["craftKeys"]["119310001-0"]["key"])
            self.assertEqual(reply["status"], "accepted")
            self.assertFalse(any(r.get("crafted") for r in reply["inventory"]["equipment"]["rows"]))
