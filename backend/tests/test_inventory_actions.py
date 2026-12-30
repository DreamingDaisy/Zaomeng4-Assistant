import unittest
import sys
from pathlib import Path

sys.path.insert(0,str(Path(__file__).resolve().parent.parent))

import official_game_backend as backend
from inventory_actions import SELL_EQUIPMENT, USE_ITEM, DISASSEMBLE_FEATHERS
from test_official_game_backend import FakeConnection, fixture_entry_version


class InventoryActionTests(unittest.TestCase):
    def setUp(self):
        FakeConnection.created = []
        FakeConnection.scene_id = "object-for-slot-2"
        FakeConnection.reject = None
        self.session = backend.OfficialGameSession(FakeConnection, version_resolver=fixture_entry_version)
        self.session.connect({"uid": "123", "userName": "synthetic", "displayName": "测试",
                              "token": "TEST-ONLY", "userAgent": "test-agent"})
        self.session.select(1)
        self._bind_inventory()

    def _bind_inventory(self):
        self.players = {}
        self.items = [{"id": 149000001, "count": 2}, {"id": 119310001, "count": 3}]
        self.equipment = [{"id": 200001002, "entityId": "gear-A", "atk": 17},
                          {"id": 200001002, "entityId": "gear-B", "atk": 23}]
        self.protection = 0
        self.feathers = [{"itemId": 691000001}, {"itemId": 692000001}, {"itemId": 693000001}]
        self.sent = []
        self.timeout = False
        self.souls = 10000000
        self.shop_history = [{"id":1,"num":1},{"id":1025,"num":1}]
        self.shop_purchases = {}
        self.weekly = []
        self.deliver = True
        original = self.session.connection.request

        def receive(route, body):
            if route == backend.ROUTE_LEAVE:
                return {"code": 200}
            if route == "scene.itemHandler.generalShop":
                self.sent.append((route, body))
                if self.timeout:
                    raise backend.RequestTimeout("TimedOut")
                if body["goodsId"] == 45:
                    self.souls -= 5000000
                    product = 105700004
                elif body["goodsId"] == 2121:
                    product = 179600030
                    self.players["arenaCoin"] -= getattr(self,"arena_cost",1000)
                elif body["goodsId"] == 13007:
                    product = 193400001
                    currency = next(r for r in self.items if r["id"] == 143200009)
                    currency["count"] -= 810
                    if getattr(self, "record_purchase", True):
                        self.shop_purchases["13007"] = 1
                elif body["goodsId"] in (13008, 13009):
                    product = 197100012
                    currency = next(r for r in self.items if r["id"] == 143200009)
                    currency["count"] -= 30 if body["goodsId"] == 13008 else 45
                    if body["goodsId"] == 13008:
                        self.weekly.append({"itemId": product, "num": 1})
                else:
                    self.fail("Unexpected goods")
                if self.deliver:
                    self.items.append({"id": product, "count": 1})
                return {"code": 200, "goodsId": body["goodsId"], "goodsNum": getattr(self,"goods_total",1)}
            if route in (USE_ITEM, SELL_EQUIPMENT, DISASSEMBLE_FEATHERS):
                self.sent.append((route, body))
                if self.timeout:
                    raise backend.RequestTimeout("TimedOut")
                if route == DISASSEMBLE_FEATHERS:
                    self.feathers[:] = [r for r in self.feathers if (r["itemId"]-690000001)//1000000 not in body["qualitys"]]
                elif route == USE_ITEM:
                    self.items[0]["count"] -= 1
                else:
                    if body.get("bagType")==1:
                        self.items[:]=[r for r in self.items if r["id"]!=body["itemId"]]
                        self.souls+=getattr(self,"sale_income",2)
                    else:
                        self.equipment[:] = [row for row in self.equipment if row["entityId"] != body["entityId"]]
                return {"code": 200}
            reply = original(route, body)
            if route == backend.ROUTE_SCENE:
                reply["user"] = {"isPassword": self.protection}
                reply["curRecord"].update(self.players)
                if self.shop_history is not None:
                    reply["curRecord"]["copyHistory"] = self.shop_history
                if self.shop_purchases is not None:
                    reply["curRecord"]["shopBuyNum"] = self.shop_purchases
                reply["curRecord"].update(spirit=self.souls, weekBuyGoodsNum=self.weekly,
                                          featherBag={"itemCount": 60, "items": self.feathers},
                                          itemsBag={"itemCount": 10, "items": self.items},
                                          equipsBag={"itemCount": 10, "items": self.equipment})
            return reply

        self.session.connection.request = receive

    def tearDown(self):
        self.session.disconnect()

    def read(self):
        return self.session.command({"id": 4, "command": "inventory"})["inventory"]

    def apply(self, key):
        return self.session.command({"id": 5, "command": "inventory-action", "actionKey": key})

    def test_dual_player_item_choice_is_bound_to_one_refresh(self):
        self.players = dict(p1=dict(kindName="悟空",level=35),p2=dict(kindName="唐僧",level=42))
        a,b = self.read()["items"]["rows"]
        self.assertNotIn("secondActionKey",b)
        self.assertEqual((a["primaryRole"],a["secondRole"]),("悟空 Lv.35","唐僧 Lv.42"))
        self.assertNotEqual(a["actionKey"],a["secondActionKey"])
        result=self.apply(a["secondActionKey"])
        self.assertEqual(result["status"],"completed")
        self.assertEqual(self.apply(a["actionKey"])["status"],"stale")
        self.assertEqual(self.sent,[(USE_ITEM,{"itemId":149000001,"pNum":2})])

    def test_role_scroll_chest_selection_and_exact_reward(self):
        for player,book in ((1,119410031),(2,119420031)):
            for mode in ('ok','wrong-book','no-reward','wrong-player','changed','locked'):
                with self.subTest(player=player, mode=mode):
                    self._bind_inventory_for_box(player, book, mode)

    def test_huanxiang_armor_box_exact_role_and_receipt(self):
        for player,book in ((1,119480037),(2,119490037)):
            for mode in ('ok','wrong-book','no-reward','wrong-player','changed','locked'):
                with self.subTest(player=player,mode=mode):
                    self._bind_inventory_for_box(player,book,mode,199000637,(119480037,119490037))

    def _bind_inventory_for_box(self, player, book, mode, box=199000618, choices=(119410031,119420031)):
        self.players = dict(p1=dict(kindName="孙悟空",level=140),p2=dict(kindName="唐僧",level=140))
        self.items = [dict(id=box,count=51),dict(id=book,count=1)]
        before = self.read()['items']['rows'][0]
        self.assertEqual((before['primaryBookId'],before['secondBookId']),choices)
        self.assertNotEqual(before['actionKey'],before['secondActionKey'])
        key = before['actionKey' if player==1 else 'secondActionKey']
        previous = self.session.connection.request
        self.sent.clear()
        def reply(route,body):
            answer=previous(route,body)
            if route==USE_ITEM:
                if mode=='wrong-book':
                    self.items.append(dict(id=119430031,count=1))
                elif mode!='no-reward':
                    self.items[1]['count'] += 1
                answer['pNum'] = 3-player if mode=='wrong-player' else player
            return answer
        self.session.connection.request=reply
        try:
            if mode=='changed':
                self.players['p2']['kindName']='八戒'
            if mode=='locked':
                self.items[0]['lock']=1
            result=self.apply(key)
            if mode in ('changed','locked'):
                self.assertEqual(result['status'],'stale')
                self.assertEqual(self.sent,[])
            else:
                self.assertEqual(result['status'],'completed' if mode=='ok' else 'accepted')
                self.assertEqual(self.sent,[(USE_ITEM,dict(itemId=box,pNum=player))])
            self.assertEqual(self.apply(key)['status'],'stale')
        finally:
            self.session.connection.request=previous

    def test_scroll_table_matches_recipes_and_does_not_enable_unrelated_gifts(self):
        from crafting_actions import RECIPES
        from inventory_actions import ROLE_BOOKS, InventoryActions
        catalog={r['id']:r for r in RECIPES}
        names=['孙悟空','唐三藏','猪八戒','沙悟净','小白龙','玉兔儿','哪吒']
        self.assertTrue({199000617,199000618,199000619} <= ROLE_BOOKS.keys())
        for box,books in ROLE_BOOKS.items():
            self.assertEqual([catalog[k]['role'] for k in books],names)
            for i,name in enumerate(names):
                record=dict(_id='fixture',p1=dict(kindName=name,level=140),
                            itemsBag=dict(itemCount=75,items=[dict(id=box,count=1)]))
                view=InventoryActions().snapshot(1,record,{})
                row=view['items']['rows'][0]
                self.assertEqual(row['primaryBookId'],books[i])
                self.assertNotIn('secondActionKey',row)
        self.players=dict(p1=dict(kindName='悟空',level=140),p2=dict(kindName='未知',level=140))
        self.items=[dict(id=i,count=1) for i in (199000618,199000616,199000620,119410031)]
        self.assertTrue(all('actionKey' not in row for row in self.read()['items']['rows']))

    def test_huanxiang_stock_metadata_and_item_sale_eligibility(self):
        self.items = [{"id": item, "count": 1} for item in
                      (102000017, 103000017, 104000017, 119480037, 197000100, 199000637, 144400001, 188010001)]
        self.equipment = [{"id": 212011051, "entityId": "new-armor", "lock": 1}]
        view = self.read()
        rows = view["items"]["rows"]
        self.assertEqual([r["category"] for r in rows[:4]], ["材料", "材料", "材料", "制作书"])
        self.assertEqual([r.get("salePrice") for r in rows[:7]], [50, 50, 50, 5000, 5, None, None])
        self.assertNotIn("saleKey", rows[5])
        self.assertNotIn("saleKey", rows[6])
        self.assertIn("1月6日", rows[7]["description"])
        self.assertIn("幻响防具制作书", rows[5]["description"])
        self.assertFalse(any("actionKey" in r for r in rows[:6]))
        gear, = view["equipment"]["rows"]
        self.assertEqual((gear["name"], gear["category"], gear["qualityCode"], gear["equipmentPart"]),
                         ("幻响玄甲", "防具", 1201, "armorMo"))
        self.assertNotIn("actionKey", gear)
        self.assertFalse(self.sent)

    def test_huanxiang_new_ranges_cannot_override_real_stats_or_locks(self):
        self.equipment=[dict(id=i,entityId=str(i),hpMax=15000,lock=1) for i in range(212021051,212021059)]
        rows=self.read()['equipment']['rows']
        self.assertEqual(len(rows),8)
        for row in rows:
            self.assertTrue(row["name"].startswith("欲·幻响"))
            self.assertIn("10343–11963",row["description"])
            self.assertEqual(row["attributes"]["hpMax"],15000)
            self.assertNotIn("actionKey",row)

    def test_current_event_item_descriptions_remain_display_only(self):
        ids = (105200007, 171300117, 171300118, 199000636, 101000101, 101000102)
        self.items = [{"id": item, "count": 1} for item in ids]
        rows = self.read()["items"]["rows"]
        self.assertEqual([r["name"] for r in rows], ["补签卡", "寒渊之翼", "银铃飞雪",
                                                   "转轮王通关礼包", "转轮王通关礼包", "转轮王材料礼包"])
        self.assertIn("联盟商店10贡献", rows[0]["description"])
        self.assertNotIn("四阶材料", rows[3]["description"])
        self.assertIn("四阶材料", rows[4]["description"])
        for row in rows:
            self.assertTrue(row["description"])
            self.assertNotIn("\\n", row["description"])
            self.assertFalse({"actionKey", "secondActionKey", "saleKey", "salePrice"} & row.keys())
        self.assertFalse(self.sent)

    def test_prop_sale_distinct_from_use_and_exact_income(self):
        row=self.read()["items"]["rows"][0]
        self.assertEqual(row["salePrice"],5)
        self.assertNotEqual(row["actionKey"],row["saleKey"])
        self.assertEqual(self.apply(row["saleKey"])["status"],"completed")
        self.assertEqual(self.sent,[(SELL_EQUIPMENT,{"bagType":1,"itemId":149000001})])
        self.assertEqual(self.apply(row["saleKey"])["status"],"stale")
        self.assertEqual(len(self.items),1)

    def test_prop_sale_blocked_or_stale(self):
        for bad in ({"lock":1},{"lock":"?"},{"id":143200009},{"id":123},{"entityId":"unclear"}):
            self.items=[{"id":149000001,"count":2,**bad}]
            self.assertNotIn("saleKey",self.read()["items"]["rows"][0])
        self.items=[{"id":149000001,"count":1}]*2
        self.assertNotIn("saleKey",self.read()["items"]["rows"][0])
        self.items=self.items[:1]
        for action in ("count","lock","balance","protected"):
            self.items=[{"id":149000001,"count":2}]
            key=self.read()["items"]["rows"][0]["saleKey"]
            if action=="protected":self.protection=2
            elif action=="balance":self.souls+=1
            else:self.items[0][action]=1
            self.assertEqual(self.apply(key)["status"],"stale")
        self.assertNotIn("saleKey",self.read()["items"]["rows"][0])
        self.assertFalse(self.sent)

    def test_prop_sale_unexpected_credit_never_retries(self):
        self.sale_income=1
        key=self.read()["items"]["rows"][0]["saleKey"]
        self.assertEqual(self.apply(key)["status"],"accepted")
        self.assertEqual(self.apply(key)["status"],"stale")
        self.assertEqual(len(self.sent),1)

    def test_role_or_quantity_change_invalidates_second_player(self):
        self.players = dict(p1=dict(kindName="悟空",level=35),p2=dict(kindName="唐僧",level=42))
        key=self.read()["items"]["rows"][0]["secondActionKey"]
        self.players["p2"]["kindName"]="八戒"
        self.assertEqual(self.apply(key)["status"],"stale")
        key=self.read()["items"]["rows"][0]["secondActionKey"]
        self.items[0]["count"]=3
        self.assertEqual(self.apply(key)["status"],"stale")
        self.assertFalse(self.sent)

    def test_unverified_second_player_never_gets_an_action(self):
        for player in [None,{},dict(kindName="悟空",level=False),dict(kindName=" ",level=20)]:
            self.players=dict(p1=dict(kindName="唐僧",level=42),p2=player)
            self.assertNotIn("secondActionKey",self.read()["items"]["rows"][0])

    def test_uses_one_supported_item_and_returns_fresh_inventory(self):
        view = self.read()
        rows = view["items"]["rows"]
        self.assertNotIn("actionKey", rows[1])
        result = self.apply(rows[0]["actionKey"])
        self.assertEqual(self.sent, [(USE_ITEM, {"itemId": 149000001, "pNum": 1})])
        self.assertEqual(result["status"], "completed")
        self.assertEqual(result["inventory"]["items"]["rows"][0]["quantity"], 1)

    def test_shop_changed_schedule_price_or_limit_never_issues_a_ticket(self):
        import shop_exchange as shop
        from unittest.mock import patch
        row={"id":"45","itemId":"105700004","consumeSpirit":"5000000","purchaseMaxNum":"-1",
             "weekPurchaseMaxNum":"1","underTime":"2027/1/1-23:59:59","isClose":"0","num":"1"}
        def xml(fields):
            return "<r>"+"".join(f"<{k}>{v}</{k}>" for k,v in fields.items())+"</r>"
        with patch.dict(shop.CATALOG, {"rowChecks":{"45":shop._row_hash(row)}}):
            self.assertEqual(shop.verified_rows("<s>"+xml(row)+"</s>"),{45})
            for field in row:
                self.assertFalse(shop.verified_rows("<s>"+xml(row|{field:"999"})+"</s>"))
            self.assertFalse(shop.verified_rows("<s>"+xml(row)*2+"</s>"))
            self.assertFalse(shop.verified_rows(None))
        self.session.activity_windows={"shop-offers":frozenset({45})}
        original=self.read()
        self.assertNotIn(45,original['shopUnverified'])
        self.session.activity_windows={"shop-offers":frozenset()}
        result=self.apply(original["shopKeys"][45])
        self.assertEqual(result["status"],"stale")
        self.assertIn(45,result["inventory"]["shopUnverified"])
        self.assertFalse(result["inventory"]["shopKeys"])
        self.assertFalse(self.sent)

    def test_exchange_point_conflicts_block_more_bundles_even_if_goods_arrive(self):
        # All optional wallet fields absent remains compatible with a free
        # exchange. Once observed, every reported balance must agree.
        for before, receipt, after, status in [
                ({}, {}, {}, "completed"),
                ({"gem":0}, {}, {"gem":0}, "completed"),
                ({"gem":11}, {"gem":11}, {"gem":11}, "completed"),
                ({"gem":11}, {"gem":10}, {"gem":11}, "accepted"),
                ({"gem":11}, {"gem":11}, {"gem":10}, "accepted"),
                ({"gem":11}, {}, {}, "accepted"),
                ({}, {"gem":11}, {}, "accepted"),
                ({"gem":0}, {"gem":False}, {"gem":0}, "accepted"),
                ({"gem":11}, {"gem":None}, {"gem":11}, "accepted"),
                ({"gem":11}, {"gem":"11"}, {"gem":11}, "accepted"),
                ({"gem":11}, {"gem":11.25}, {"gem":11}, "accepted"),
                ({"gem":True}, {"gem":1}, {"gem":True}, "accepted")]:
            with self.subTest(before=before, receipt=receipt, after=after):
                self.login_with_optional_flag()
                original = self.session.connection.request
                def receive(route, body):
                    response = original(route, body)
                    if route == backend.ROUTE_SCENE:
                        response["user"].update(after if self.sent else before)
                    elif route == "scene.itemHandler.generalShop":
                        response.update(receipt)
                    return response
                self.session.connection.request = receive
                key = self.read()["shopKeys"][45]
                result = self.apply(key)
                self.assertEqual(result["status"], status)
                self.assertEqual(result["inventory"] is None, status == "accepted")
                self.assertEqual(self.apply(key)["status"], "stale")
                self.assertEqual(len(self.sent), 1)
                self.assertEqual(self.souls, 5000000)
                self.assertEqual(self.items[-1]["id"], 105700004)

    def test_uncapped_shop_verifies_delta_instead_of_assuming_goods_total_is_one(self):
        from shop_exchange import Exchange
        offer=Exchange(45,10000000,0,None)
        for n in (0,1,2,9,"9"):
            self.assertTrue(offer.receipt_matches(dict(goodsId=45,goodsNum=n)))
        for n in (-1,False,None,"err"):
            self.assertFalse(offer.receipt_matches(dict(goodsId=45,goodsNum=n)))
        self.assertFalse(offer.receipt_matches(dict(goodsId=99,goodsNum=9)))
        for n in (0,9):
            self.goods_total=n
            key=self.read()["shopKeys"][45]
            self.assertEqual(self.apply(key)["status"],"completed")
        self.assertEqual(self.souls,0)
        self.assertEqual(len(self.sent),2)

    def test_shop_soul_two_bundles_require_fresh_keys_and_exact_debits(self):
        key = self.read()["shopKeys"][45]
        first = self.apply(key)
        self.assertEqual(first["status"], "completed")
        self.assertEqual(self.apply(key)["status"], "stale")
        second = self.apply(first["inventory"]["shopKeys"][45])
        self.assertEqual(second["status"], "completed")
        self.assertNotIn(45, second["inventory"]["shopKeys"])
        self.assertEqual(self.souls, 0)
        self.assertEqual([b for _, b in self.sent], [{"goodsId": 45, "type": 0, "num": 1}] * 2)

    def test_verified_default_exchange_binds_funds_stock_and_account_again(self):
        for mode in ("ok","protected","malformed","funds","row","delayed","timeout"):
            with self.subTest(mode=mode):
                self.session.activity_windows=None
                self.login_with_optional_flag()
                self.session.activity_windows={"shop-offers":frozenset({45})}
                view=self.read()
                key=view["shopKeys"][45]
                self.assertFalse(view["saleProtected"])
                if mode=="protected":self.scene_protection_field(2)
                if mode=="malformed":self.scene_protection_field(False)
                if mode=="funds":self.souls-=1
                if mode=="row":self.session.activity_windows={"shop-offers":frozenset()}
                if mode=="delayed":self.deliver=False
                if mode=="timeout":self.timeout=True
                result=self.apply(key)
                expected={"ok":"completed","delayed":"accepted","timeout":"uncertain"}.get(mode,"stale")
                self.assertEqual(result["status"],expected)
                self.assertEqual(self.apply(key)["status"],"stale")
                self.assertEqual(len(self.sent),int(expected!="stale"))
                if mode=="ok":
                    self.assertEqual(self.souls,5000000)
                    self.assertEqual(self.items[-1]["id"],105700004)
                    self.assertNotEqual(result["inventory"]["shopKeys"][45],key)

    def test_verified_default_exchange_respects_real_weekly_conditions(self):
        self.login_with_optional_flag()
        self.items.append({"id":143200009,"count":80})
        self.weekly=None
        self.assertNotIn(13008,self.read()["shopKeys"])
        self.weekly=[]
        key=self.read()["shopKeys"][13008]
        result=self.apply(key)
        self.assertEqual(result["status"],"completed")
        self.assertNotIn(13008,result["inventory"]["shopKeys"])
        self.assertEqual(self.items[2]["count"],50)
        self.assertEqual(len(self.sent),1)

    def test_crystal_manual_exchange_requires_current_offer_stage_and_arena_balance(self):
        self.players = {"arenaCoin":2000}
        self.shop_history.append({"id":603,"num":1})
        self.session.activity_windows = {"shop-offers":frozenset()}
        self.assertNotIn(2121,self.read()["shopKeys"])
        self.session.activity_windows["shop-offers"] = {2121}
        self.players["arenaCoin"]=999
        self.assertNotIn(2121,self.read()["shopKeys"])
        self.players["arenaCoin"]=2000
        key=self.read()["shopKeys"][2121]
        self.shop_history.pop()
        self.assertEqual(self.apply(key)["status"],"stale")
        self.assertFalse(self.sent)
        self.shop_history.append({"id":603,"num":1})
        key=self.read()["shopKeys"][2121]
        verified=self.session.activity_windows
        self.session.activity_windows=None
        self.assertNotEqual(self.apply(key)["status"],"completed")
        self.assertFalse(self.sent)
        self.session.activity_windows=verified
        result=self.apply(self.read()["shopKeys"][2121])
        self.assertEqual(result["status"],"completed")
        self.assertEqual(result["inventory"]["arenaCoins"],1000)
        self.assertEqual(self.sent,[("scene.itemHandler.generalShop",dict(goodsId=2121,type=2,num=1))])
        self.arena_cost=999
        self.assertNotEqual(self.apply(self.read()["shopKeys"][2121])["status"],"completed")
        self.assertEqual(len(self.sent),2)

    def test_shop_dungeon_requirements_are_offer_specific_and_checked_again(self):
        self.items.append({"id":143200009,"count":1000})
        self.shop_history = None
        view = self.read()
        self.assertEqual(view["shopStageAccess"],{})
        self.assertFalse(view["shopKeys"])
        self.shop_history = [{"id":1,"num":1},{"id":47,"num":1}]
        view = self.read()
        self.assertEqual(view["shopStageAccess"],{"1":True,"603":False,"1025":False})
        self.assertIn(45,view["shopKeys"])
        self.assertIn(13007,view["shopKeys"])
        self.assertTrue({13008,13009}.isdisjoint(view["shopKeys"]))
        self.shop_history += [{"id":"1025","num":"1"}]
        view = self.read()
        self.assertTrue({13008,13009}.issubset(view["shopKeys"]))
        self.shop_history[-1]["num"] = 0
        self.assertEqual(self.apply(view["shopKeys"][13008])["status"],"stale")
        self.assertFalse(self.sent)
        self.shop_history += [{"id":1025,"num":1}]
        ambiguous=self.read()
        self.assertIn(45,ambiguous["shopKeys"])
        self.assertNotIn("1025",ambiguous["shopStageAccess"])
        self.assertNotIn(13009,ambiguous["shopKeys"])

    def test_shop_offer_limit_by_goods_id_distinguishes_missing_and_empty(self):
        self.items.append({"id":143200009,"count":2000})
        for state in (None,[],{"13007":True},{"13007":-1},{"013007":1},{"13007":1,13007:1}):
            with self.subTest(state=state):
                self.shop_purchases=state
                view=self.read()
                self.assertIsNone(view["shopPurchases"])
                self.assertNotIn(13007,view["shopKeys"])
                self.assertIn(13008,view["shopKeys"])
                self.assertIn(13009,view["shopKeys"])
        self.shop_purchases={}
        view=self.read()
        self.assertEqual(view["shopPurchases"],{})
        key=view["shopKeys"][13007]
        self.shop_purchases={"13007":"1","193400001":99,"45":8}
        result=self.apply(key)
        self.assertEqual(result["status"],"stale")
        self.assertFalse(self.sent)
        fresh=result["inventory"]
        self.assertEqual(fresh["shopPurchases"],{"13007":1})
        self.assertNotIn(13007,fresh["shopKeys"])
        self.assertIn(13010,fresh["shopKeys"])
        self.assertIn(45,fresh["shopKeys"])

    def test_shop_capped_exchange_needs_matching_remaining_quota_and_delivery(self):
        for observed in (True,False):
            with self.subTest(observed=observed):
                self.login_with_optional_flag()
                self.items.append({"id":143200009,"count":2000})
                self.shop_purchases={"13007":0}
                self.record_purchase=observed
                key=self.read()["shopKeys"][13007]
                result=self.apply(key)
                self.assertEqual(result["status"],"completed" if observed else "accepted")
                self.assertEqual(self.apply(key)["status"],"stale")
                self.assertEqual(len(self.sent),1)
                if observed:
                    self.assertEqual(result["inventory"]["shopPurchases"],{"13007":1})
                    self.assertNotIn(13007,result["inventory"]["shopKeys"])

    def test_shop_readback_push_is_save_bound_and_sanitized(self):
        observation=backend.RecordObservation("own")
        source={"_id":"own","shopBuyNum":{"13007":0}}
        observation.accept({"rid":"other","shopBuyNum":{"13007":1}})
        self.assertEqual(observation.merge(source,0),source)
        observation.accept({"rid":"own","shopBuyNum":{"13007":1,"45":8}})
        latest=observation.merge(source,0)
        self.assertEqual(latest["shopBuyNum"],{"13007":1})
        observation.accept({"rid":"own","shopBuyNum":{"13007":"bad"}})
        self.assertIsNone(observation.merge(latest,0)["shopBuyNum"])

    def test_shop_cumulative_count_uses_offer_while_weekly_uses_item(self):
        from shop_exchange import Exchange, OFFERS, quote, stock
        from datetime import datetime, timezone
        item=OFFERS[24013]["itemId"]
        record={"spirit":1000000,"shopBuyNum":{"24013":1}}
        view={"items":{"rows":[]},"weeklyShopPurchases":{item:1}}
        when=datetime(2023,1,1,tzinfo=timezone.utc)
        both=dict(OFFERS[24013],weeklyLimit=2)
        action=quote(both,record,view,stock(view),when)
        self.assertIsInstance(action,Exchange)
        self.assertEqual((action.weekly_used,action.purchased),(1,1))
        self.assertTrue(action.receipt_matches({"goodsId":24013,"goodsNum":2}))
        for reply in ({"goodsId":1},{"goodsNum":1},{"goodsNum":False},{"goodsNum":0}):
            self.assertFalse(action.receipt_matches(reply))
        view["weeklyShopPurchases"][item]=2
        self.assertIsNone(quote(both,record,view,stock(view),when))
        view["weeklyShopPurchases"][item]=1
        record["shopBuyNum"]["24013"]=3
        self.assertIsNone(quote(both,record,view,stock(view),when))

    def test_shop_two_prices_one_item_different_limits(self):
        self.items.append({"id": 143200009, "count": 80})
        keys = self.read()["shopKeys"]
        result = self.apply(keys[13008])
        self.assertEqual(result["status"], "completed")
        self.assertNotIn(13008, result["inventory"]["shopKeys"])
        self.assertEqual(self.apply(result["inventory"]["shopKeys"][13009])["status"], "completed")
        self.assertEqual(self.items[2]["count"], 5)
        self.assertEqual([b for _, b in self.sent], [{"goodsId": n, "type": 13, "num": 1} for n in (13008, 13009)])

    def test_shop_missing_weekly_record_changed_funds_and_protection(self):
        self.items.append({"id": 143200009, "count": 80})
        self.weekly = None
        keys = self.read()["shopKeys"]
        self.assertNotIn(13008, keys)
        self.souls -= 1
        self.assertEqual(self.apply(keys[45])["status"], "stale")
        key = self.read()["shopKeys"][45]
        self.protection = 2
        self.assertEqual(self.apply(key)["status"], "stale")
        self.assertNotIn("shopKeys", self.read())
        self.assertFalse(self.sent)

    def test_regular_exchange_under_protection_does_not_authorize_other_actions(self):
        self.session.login_protection=2
        self.protection=2
        view=self.read()
        self.assertTrue(view["saleProtected"])
        self.assertNotIn("featherKeys",view)
        self.assertNotIn("key",view["westReward"])
        self.assertFalse(any("saleKey" in row for row in view["items"]["rows"]))
        self.assertFalse(any("actionKey" in row for row in view["equipment"]["rows"]))
        key=view["shopKeys"][45]
        self.assertEqual(self.apply(key)["status"],"completed")
        self.assertEqual(self.apply(key)["status"],"stale")
        self.assertEqual(len(self.sent),1)
        self.assertEqual(self.souls,5000000)

    def test_shop_missing_delivery_and_timeout_never_replay(self):
        self.deliver = False
        key = self.read()["shopKeys"][45]
        self.assertEqual(self.apply(key)["status"], "accepted")
        self.assertEqual(self.apply(key)["status"], "stale")
        self.timeout = True
        key = self.read()["shopKeys"][45]
        self.assertEqual(self.apply(key)["status"], "uncertain")
        self.assertEqual(self.apply(key)["status"], "stale")
        self.assertEqual(len(self.sent), 2)

    def test_shop_expired_or_early_offer_never_issued(self):
        from shop_exchange import OFFERS, quote, stock
        from datetime import datetime, timezone
        self.items.append({"id": 143200001, "count": 200})
        bag = self.read()
        for year in (2019, 2027):
            self.assertIsNone(quote(OFFERS[4101], {"copyHistory":self.shop_history}, bag, stock(bag), datetime(year, 1, 1, tzinfo=timezone.utc)))
        self.assertEqual(quote(OFFERS[4101], {"copyHistory":self.shop_history}, bag, stock(bag), datetime(2025, 1, 1, tzinfo=timezone.utc)).request()[1],
                         {"goodsId": 4101, "type": 4, "num": 1})

    def login_with_optional_flag(self, value='omitted'):
        # Go through the actual record-list decoder. Omitting the field from
        # this successful response differs from having no verified login.
        from unittest.mock import patch
        from test_official_game_backend import records
        response = records()
        if value == 'omitted':
            del response["user"]["isPassword"]
        else:
            response["user"]["isPassword"] = value
        self.session.disconnect()
        with patch("test_official_game_backend.records", return_value=response):
            session = self.session.connect({"uid": "123", "userName": "synthetic", "displayName": "测试",
                                            "token": "TEST-ONLY", "userAgent": "test-agent"})
        if value == "omitted":
            self.assertNotIn("isPassword", response["user"])
            self.assertIn("2",session["slotActions"])
        self.session.select(1)
        self._bind_inventory()
        self.scene_protection_field("omitted")

    def test_authenticated_player_default_allows_only_verified_operations(self):
        self.login_with_optional_flag()
        self.feathers[:] = ([dict(itemId=691000001, lock=0, hpMax=25) for _ in range(33)] +
                           [dict(itemId=692000001, lock=0) for _ in range(14)])
        old = self.read()
        view = self.read()
        self.assertEqual((view["saleProtection"],view["saleProtected"]),("default",False))
        self.assertEqual(view["feathers"]["used"],47)
        self.assertIn("actionKey",view['equipment']['rows'][0])
        self.assertIn("saleKey",view['items']['rows'][0])
        self.assertFalse(view["craftKeys"])
        self.assertIn(45,view["shopKeys"])
        self.assertNotIn("isPassword",self.session.inventory_user())
        self.assertNotIn("isPassword",repr(view))
        self.assertEqual(self.apply(old["featherKeys"]["1,2"])["status"],"stale")
        self.assertFalse(self.sent)
        key=view["featherKeys"]["1,2"]
        result=self.apply(key)
        self.assertEqual(result["status"],"completed")
        self.assertEqual(result["inventory"]["feathers"]["used"],0)
        self.assertEqual(result["inventory"]["saleProtection"],"default")
        self.assertEqual(self.apply(key)["status"],"stale")
        self.assertEqual(self.sent,[(DISASSEMBLE_FEATHERS,{"qualitys":[1,2]})])

    def test_account_formats_apply_consistently_to_verified_transactions(self):
        for login,scene,expected in [
                ("omitted",2,"protected"), (2,0,"protected"), ("2","omitted","protected"),
                (2,"omitted","protected"), (2,"2","protected"), ("2",2,"protected"), (2,False,"protected"),
                ("omitted","2","protected"), ("1","omitted","clear"), ("omitted","1","clear"),
                (3,"omitted","clear"), (3,2,"protected"), (2,3,"protected"),
                ("omitted",3,"clear"), ("omitted","0","clear"), ("omitted",0,"clear"),
                ("omitted",True,"unknown"), ("omitted",None,"unknown"), (None,1,"unknown"),
                ("omitted",-1,"unknown"), ("omitted","bogus","unknown"), ("01",1,"unknown"),
                (False,"omitted","unknown"), ("omitted",42,"unknown")]:
            with self.subTest(login=login,scene=scene):
                self.login_with_optional_flag(login)
                self.scene_protection_field(scene)
                view=self.read()
                self.assertEqual(view["saleProtection"],expected)
                self.assertEqual("featherKeys" in view,expected=="clear")
                self.assertEqual("actionKey" in view["equipment"]["rows"][0],expected=="clear")
                self.assertEqual("saleKey" in view["items"]["rows"][0],expected=="clear")
                self.assertEqual(view["saleProtected"],expected!="clear")
                stable=login in (2,"2") and scene in ("omitted",2,"2")
                self.assertEqual("craftAndExchangeAvailable" in view,stable)
                self.assertEqual(45 in view.get("shopKeys",{}),expected=="clear" or stable)
                self.assertEqual("craftKeys" in view,expected=="clear" or stable)
                self.assertFalse(self.sent)

    def bind_disposals(self, login="omitted", scene="omitted"):
        self.login_with_optional_flag(login)
        self.scene_protection_field(scene)
        self.players = {"p1":{"kindName":"悟空","level":60}}
        for mount in (False, True):
            name, field = ("horseList","horses") if mount else ("petList","pets")
            members = [{"id":1000100 if mount else 2000100, "entityId":name+suffix+";同名",
                        "status":0, "lock":0} for suffix in ("-a","-b")]
            self.players[name] = {"itemCount":12,field:members}
        original=self.session.connection.request
        def receive(route,body):
            if route.startswith("scene.animalHandler."):
                self.sent.append((route,body))
                if self.timeout:
                    raise backend.RequestTimeout("TimedOut")
                name, field = ("horseList","horses") if route.endswith("freeHorse") else ("petList","pets")
                expected=name+"-b"
                self.assertEqual(body,{"entityId":expected})
                self.players[name][field].pop(1)
                return {"code":200,"entityId":expected}
            return original(route,body)
        self.session.connection.request=receive

    @staticmethod
    def disposal_keys(view):
        def release(name):
            bag=view[name]
            if not bag or not bag.get("actions"):
                return None
            return bag["actions"][bag["rows"][1]["comparisonTag"]].get("release")
        return [view["equipment"]["rows"][1].get("actionKey"),view["items"]["rows"][0].get("saleKey"),
                release("pets"),release("mounts")]

    def test_omitted_authenticated_field_allows_four_verified_actions_once(self):
        for which in range(4):
            with self.subTest(which=which):
                self.bind_disposals()
                self.read()
                view=self.read()
                self.assertTrue(all(self.disposal_keys(view)))
                self.assertFalse(view["saleProtected"])
                self.assertFalse(view["craftKeys"])
                self.assertIn(45,view["shopKeys"])
                self.assertTrue(view["westReward"] is None or not view["westReward"].get("key"))
                key=self.disposal_keys(view)[which]
                result=self.apply(key)
                self.assertEqual(result["status"],"completed")
                self.assertEqual(self.apply(key)["status"],"stale")
                self.assertEqual(len(self.sent),1)
                after=result["inventory"]
                self.assertEqual(after["saleProtection"],"default")
                if which==0:
                    self.assertEqual(self.sent[0][1]["entityId"],"gear-B")
                    self.assertEqual(after["equipment"]["rows"][0]["attributes"]["atk"],17)
                elif which==1:
                    self.assertEqual(after["items"]["used"],1)
                    self.assertEqual(self.souls,10000002)
                else:
                    label="pets" if which==2 else "mounts"
                    self.assertEqual(after[label]["used"],1)
                    self.assertEqual(view[label]["rows"][0],after[label]["rows"][0])
                    self.assertEqual(self.sent[0][0].split(".")[-1],"freePet" if which==2 else "freeHorse")

    def test_disposal_access_requires_matching_account_and_ignores_untrusted_command_fields(self):
        for login,scene,allowed in [
                (1,"omitted",True), (0,1,True), ("omitted","1",True), (3,"omitted",True),
                (2,1,False), ("2","omitted",False), (3,2,False), ("omitted",2,False),
                ("omitted","2",False), (1,False,False), (1,"invalid",False), (None,1,False)]:
            with self.subTest(login=login,scene=scene):
                self.bind_disposals(login,scene)
                view=self.read()
                self.assertEqual([bool(k) for k in self.disposal_keys(view)],[allowed]*4)
                self.assertIn("actionKey",view["items"]["rows"][0])
                self.assertTrue(all("first" in action for action in view["pets"]["actions"].values()))
                self.assertFalse(self.sent)
        self.bind_disposals()
        key=self.disposal_keys(self.read())[0]
        with self.assertRaises(backend.BackendError):
            self.session.command({"id":9,"command":"inventory-action","actionKey":key,"disposalProtection":"clear"})
        self.session.daily_scene["curRecord"]["_id"]="another-save"
        self.assertFalse(any(self.disposal_keys(self.session.inventory_view())))
        self.assertEqual(self.apply(key)["status"],"stale")
        self.assertFalse(self.sent)

    def test_disposal_rechecks_before_use_and_does_not_retry(self):
        for which in range(4):
            for mode in ("protected","invalid","lock","changed","timeout"):
                with self.subTest(which=which,mode=mode):
                    self.bind_disposals()
                    key=self.disposal_keys(self.read())[which]
                    item=[self.equipment[1],self.items[0],self.players["petList"]["pets"][1],
                          self.players["horseList"]["horses"][1]][which]
                    if mode=="protected":
                        self.scene_protection_field(2)
                    elif mode=="invalid":
                        self.scene_protection_field(None)
                    elif mode=="lock":
                        item["lock"]=1
                    elif mode=="changed":
                        item[["atk","count","level","level"][which]]=123
                    else:
                        self.timeout=True
                    self.assertEqual(self.apply(key)["status"],"uncertain" if mode=="timeout" else "stale")
                    self.assertEqual(self.apply(key)["status"],"stale")
                    self.assertEqual(len(self.sent),1 if mode=="timeout" else 0)
                    if mode=="protected":
                        self.scene_protection_field("omitted")
                        self.assertFalse(any(self.disposal_keys(self.read())))

    def test_omitted_flag_does_not_authorize_ambiguous_or_equipped_targets(self):
        for field,value in (("status",1),("lock",1),("lock","?"),("equipments",{"a":1}),("petCrystal",[1])):
            self.bind_disposals()
            self.players["petList"]["pets"][1][field]=value
            self.players["horseList"]["horses"][1][field]=value
            self.assertEqual(self.disposal_keys(self.read())[2:],[None,None])
        self.bind_disposals()
        for items in [self.equipment,self.items,self.players["petList"]["pets"],self.players["horseList"]["horses"]]:
            items[1]=dict(items[0])
        self.assertEqual(self.disposal_keys(self.read()),[None]*4)
        self.assertFalse(self.sent)

    def test_feather_default_rechecks_protection_locks_and_contents(self):
        for change in ("protected","locked","added","invalid","capacity"):
            with self.subTest(change=change):
                self.login_with_optional_flag()
                key=self.read()["featherKeys"]["1,2"]
                if change=="protected":
                    self.scene_protection_field(2)
                elif change=="invalid":
                    self.scene_protection_field("not-a-flag")
                elif change=="locked":
                    self.feathers[0]["lock"]=1
                elif change=="added":
                    self.feathers.append({"itemId":691000001})
                else:
                    self.feathers.extend([{"itemId":691000001} for _ in range(60)])
                self.assertEqual(self.apply(key)["status"],"stale")
                if change=="protected":
                    self.scene_protection_field("omitted")
                    self.assertNotIn("featherKeys",self.read())
                self.assertFalse(self.sent)

    def test_feather_default_is_bound_to_verified_login_and_save(self):
        self.login_with_optional_flag()
        key=self.read()["featherKeys"]["1,2"]
        self.session.daily_scene["curRecord"]["_id"]="other"
        self.assertEqual(self.session.inventory_status(),"unknown")
        self.assertNotIn("featherKeys",self.session.inventory_view())
        self.assertEqual(self.apply(key)["status"],"stale")
        self.session.disconnect()
        self.assertEqual(self.session.inventory_status(),"unknown")
        self.assertFalse(self.sent)

    def test_feather_default_cannot_retry_after_rejection_or_timeout(self):
        for timed_out in (False,True):
            with self.subTest(timeout=timed_out):
                self.login_with_optional_flag()
                key=self.read()["featherKeys"]["1,2"]
                receive=self.session.connection.request
                def reject(route,body):
                    if route==DISASSEMBLE_FEATHERS:
                        self.sent.append((route,body))
                        if timed_out:
                            raise backend.RequestTimeout("TimedOut")
                        return {"code":500}
                    return receive(route,body)
                self.session.connection.request=reject
                self.assertEqual(self.apply(key)["status"],"uncertain" if timed_out else "rejected")
                self.assertEqual(self.apply(key)["status"],"stale")
                self.assertEqual(len(self.sent),1)
                self.assertEqual(len(self.feathers),3)

    def scene_protection_field(self, value):
        receive = self.session.connection.request
        def filtered(route, body):
            reply = receive(route, body)
            if route == backend.ROUTE_SCENE:
                if value == 'omitted':
                    reply['user'].pop('isPassword', None)
                else:
                    reply['user']['isPassword'] = value
            return reply
        self.session.connection.request = filtered

    def test_known_login_flag_survives_omitted_scene_field_and_empty_purple(self):
        self.feathers[:] = ([dict(itemId=691000001) for _ in range(33)] +
                           [dict(itemId=692000001) for _ in range(14)])
        self.scene_protection_field('omitted')
        view = self.read()
        self.assertFalse(view['saleProtected'])
        self.assertEqual(view['saleProtection'], 'clear')
        self.assertNotIn('isPassword', self.session.daily_scene['user'])
        self.assertEqual(view['feathers']['used'], 47)
        key = view['featherKeys']['1,2,3']
        self.assertEqual(self.apply(key)['status'], 'completed')
        self.assertEqual(self.sent, [(DISASSEMBLE_FEATHERS, {'qualitys':[1,2,3]})])
        self.assertEqual(self.feathers, [])
        self.assertEqual(self.apply(key)['status'], 'stale')

    def test_protection_precedence_is_bound_to_the_same_verified_save(self):
        from inventory_actions import protection_status
        for login, scene, expected in [
                (0, {}, 'clear'), (1, {}, 'clear'), (None, {'isPassword':0}, 'clear'),
                (None, {}, 'unknown'), (None, {'isPassword':2}, 'protected'),
                (0, {'isPassword':2}, 'protected'), (2, {'isPassword':0}, 'protected'),
                (2, {}, 'protected'), (-1, {'isPassword':0}, 'unknown'),
                (1, {'isPassword':False}, 'unknown'), (0, {'isPassword':'0'}, 'unknown'),
                (0, {'isPassword':None}, 'unknown'), (0, {'isPassword':-1}, 'unknown')]:
            with self.subTest(login=login,scene=scene):
                self.session.login_protection=login
                self.session.scene_protection=None
                self.session.daily_scene['user']=scene
                self.assertEqual(protection_status(self.session.inventory_user()), expected)
        self.session.login_protection=0
        self.session.daily_scene['user']={}
        self.session.daily_scene['curRecord']['_id']='other'
        self.assertEqual(protection_status(self.session.inventory_user()),'unknown')
        self.session.disconnect()
        self.assertIsNone(self.session.login_protection)
        self.assertIsNone(self.session.scene_protection)

    def test_unknown_is_not_an_assertion_of_a_password_and_issues_no_sensitive_keys(self):
        self.session.login_protection=None
        self.session.scene_protection=None
        self.scene_protection_field('omitted')
        view=self.read()
        self.assertEqual((view["saleProtected"],view["saleProtection"]),(True,'unknown'))
        self.assertNotIn('featherKeys',view)
        self.assertNotIn('actionKey',view['equipment']['rows'][0])
        self.assertNotIn('shopKeys',view)
        self.assertFalse(self.sent)

    def test_new_lock_cancels_old_feather_key_and_survives_missing_refresh(self):
        key=self.read()['featherKeys']['1,2,3']
        self.protection=2
        self.assertEqual(self.apply(key)['status'],'stale')
        self.scene_protection_field('omitted')
        view=self.read()
        self.assertEqual(view['saleProtection'],'protected')
        self.assertNotIn('featherKeys',view)
        self.assertFalse(self.sent)

    def test_feathers_confirmed_as_a_group_and_one_use_only(self):
        keys = {r["actionKey"] for r in self.read()["feathers"]["rows"]}
        key, = keys
        result = self.apply(key)
        self.assertEqual(result["status"], "completed")
        self.assertEqual(result["inventory"]["feathers"]["used"], 0)
        self.assertEqual(self.apply(key)["status"], "stale")
        self.assertEqual(self.sent, [(DISASSEMBLE_FEATHERS, {"qualitys": [1, 2, 3]})])

    def test_feather_group_rejects_changed_locked_and_unknown(self):
        key = self.read()["feathers"]["rows"][0]["actionKey"]
        self.feathers[0]["lock"] = 1
        self.assertEqual(self.apply(key)["status"], "stale")
        self.assertNotIn("actionKey", repr(self.read()["feathers"]))
        self.feathers[0] = {"itemId": 99}
        self.assertNotIn("actionKey", repr(self.read()["feathers"]))
        self.assertFalse(self.sent)

    def test_feather_selectable_groups_only_affect_confirmed_subset(self):
        from inventory_actions import FeatherGroup
        self.feathers.extend([{"itemId":694000001},{"itemId":696000001},{"itemId":697000001}])
        keys = self.read()["featherKeys"]
        self.assertEqual(len(set(keys.values())), 15)
        self.assertEqual(self.apply(keys["2,4"])["status"], "completed")
        self.assertEqual(self.sent, [(DISASSEMBLE_FEATHERS, {"qualitys":[2,4]})])
        self.assertEqual([r["itemId"] for r in self.feathers], [691000001,693000001,696000001,697000001])
        self.assertEqual(self.apply(keys["1"])["status"], "stale")
        for group in ((), (0,), (1,1), (True,), (1.0,), (4,2), (5,), (6,), (7,), (1,2,3,6)):
            with self.assertRaises(ValueError):
                FeatherGroup({},group)

    def test_feather_lock_blocks_every_selection_including_that_tier(self):
        self.feathers[1]["lock"] = 1
        bag = self.read()
        self.assertNotIn("actionKey",repr(bag["feathers"]))
        self.assertTrue(all("2" not in k for k in bag["featherKeys"]))
        self.assertEqual(self.apply(bag["featherKeys"]["1"])["status"],"completed")
        self.assertEqual(self.feathers[0]["lock"],1)
        self.protection = 2
        self.assertNotIn("featherKeys",self.read())

    def test_sells_the_selected_instance_without_exposing_entity_id(self):
        view = self.read()
        rows = view["equipment"]["rows"]
        self.assertNotIn("gear-B", repr(view))
        result = self.apply(rows[1]["actionKey"])
        self.assertEqual(result["status"], "completed")
        self.assertEqual(self.sent, [(SELL_EQUIPMENT, {"itemId": 200001002, "entityId": "gear-B", "bagType": 0})])
        self.assertEqual(result["inventory"]["equipment"]["rows"][0]["attributes"]["atk"], 17)

    def test_direct_use_stops_if_any_matching_stack_has_an_ambiguous_lock(self):
        for flag in (True,1,'1','unknown',None):
            with self.subTest(flag=flag):
                key=self.read()['items']['rows'][0]['actionKey']
                self.items[0]['lock']=flag
                self.assertEqual(self.apply(key)['status'],'stale')
                self.assertNotIn('actionKey',self.read()['items']['rows'][0])
                del self.items[0]['lock']
        self.items.append(dict(self.items[0],lock=1))
        self.assertNotIn('actionKey',self.read()['items']['rows'][0])
        self.assertFalse(self.sent)

    def test_stale_or_protected_items_do_not_send_an_operation(self):
        key = self.read()["equipment"]["rows"][1]["actionKey"]
        self.equipment[1]["atk"] = 28
        self.assertEqual(self.apply(key)["status"], "stale")
        key = self.read()["equipment"]["rows"][0]["actionKey"]
        self.protection = 2
        self.assertEqual(self.apply(key)["status"], "stale")
        self.assertTrue(self.read()["saleProtected"])
        self.assertNotIn("actionKey", self.read()["equipment"]["rows"][0])
        self.assertEqual(self.sent, [])

    def test_timed_out_mutation_is_never_replayed_by_the_old_key(self):
        key = self.read()["items"]["rows"][0]["actionKey"]
        self.timeout = True
        self.assertEqual(self.apply(key)["status"], "uncertain")
        self.assertEqual(self.apply(key)["status"], "stale")
        self.assertEqual(len(self.sent), 1)

    def test_batch_tracks_identical_equipment_after_reordering(self):
        self.equipment[1]["atk"] = 17
        first, second = self.read()["equipment"]["rows"]
        self.assertNotEqual(first["instanceToken"], second["instanceToken"])
        self.equipment.reverse()
        fresh, = self.apply(first["actionKey"])["inventory"]["equipment"]["rows"]
        self.assertEqual(fresh["instanceToken"], second["instanceToken"])
        self.assertNotEqual(fresh["actionKey"], second["actionKey"])
        self.assertEqual(self.apply(second["actionKey"])["status"], "stale")
        self.assertEqual(self.apply(fresh["actionKey"])["status"], "completed")
        self.assertEqual([body["entityId"] for _, body in self.sent], ["gear-A", "gear-B"])

    def test_changed_or_locked_equipment_loses_batch_identity(self):
        first, second = self.read()["equipment"]["rows"]
        self.equipment[0]["atk"] += 1
        self.equipment[1]["lock"] = 1
        changed, locked = self.read()["equipment"]["rows"]
        self.assertNotEqual(first["instanceToken"], changed["instanceToken"])
        self.assertNotIn("instanceToken", locked)
        self.assertEqual(self.apply(second["actionKey"])["status"], "stale")
        self.assertFalse(self.sent)
