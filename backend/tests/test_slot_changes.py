import copy,unittest
import official_game_backend as b
from test_official_game_backend import FakeConnection,fixture_entry_version,records

class SaveChanges(unittest.TestCase):
    def setUp(self):
        self.data=records()
        self.data["user"]["isPassword"]=0
        self.rows=self.data["user"]["records"]
        self.commands=[]
        self.result="success"
        test=self
        class Local(FakeConnection):
            def request(self,route,body=None,timeout=20):
                if route==b.ROUTE_AUTH:return copy.deepcopy(test.data)
                if route in (b.CREATE_SLOT,b.DELETE_SLOT):
                    test.commands.append((route,body))
                    if test.result=="timeout":raise b.RequestTimeout("TimedOut")
                    if test.result=="rejected":return {"code":400}
                    if test.result=="unchanged":return {"code":200}
                    if route==b.CREATE_SLOT:
                        data={"_id":"new"}
                        for n in (1,2):
                            key=body.get(f"roleId{n}")
                            if key:data[f"p{n}"]={"kindName":b.SLOT_ROLES[key],"level":1}
                        test.rows[body["rid"]]={"active":1,"data":data}
                    else:test.rows[body["rid"]]={"active":0}
                    return {"code":200}
                return super().request(route,body,timeout)
        self.session=b.OfficialGameSession(Local,version_resolver=fixture_entry_version)
        self.view=self.session.connect(dict(uid="123",userName="test",displayName="离线测试",token="TEST-ONLY",userAgent="test"))
    def tearDown(self):
        self.session.disconnect()
    def change(self,slot,roles,confirmation=None):
        return self.session.command(dict(id=8,command="change-slot",slot=slot,key=self.view["slotActions"][str(slot)],
            roles=roles,confirmation=confirmation or ("确认创建" if roles else "确认删除")))
    def test_create_single(self):
        result=self.change(1,[20001])
        self.assertEqual(result["status"],"completed")
        self.assertEqual(self.commands,[(b.CREATE_SLOT,{"rid":0,"roleId1":20001,"isNewPlayer":True})])
        self.assertEqual(self.change(1,[20001])["status"],"stale")
        self.assertEqual(len(self.commands),1)
    def test_create_double_preserves_player_order(self):
        result=self.change(1,[20002,2004])
        self.assertEqual(result["status"],"completed")
        self.assertEqual(result["session"]["saves"][0]["characterName"],"哪吒 Lv.1 / 沙悟净 Lv.1")
        self.assertNotIn("3",result["session"]["slotActions"])
    def test_delete_confirmed_once(self):
        self.assertEqual(self.change(2,[])["status"],"completed")
        self.assertEqual(self.commands,[(b.DELETE_SLOT,{"rid":1})])
        self.assertEqual(self.change(2,[])["status"],"stale")
        self.assertEqual(len(self.commands),1)
    def test_invalid_and_wrong_slot(self):
        for args in [(2,[],"删除"),(1,[0]),(1,[True]),(1,[2001]*3)]:
            with self.assertRaises(b.BackendError):self.change(*args)
        self.assertEqual(self.change(2,[2001])["status"],"stale")
        self.assertEqual(self.change(1,[])["status"],"stale")
        self.assertFalse(self.commands)
    def test_revalidate_occupied_slot(self):
        self.rows[0]=copy.deepcopy(self.rows[1])
        self.assertEqual(self.change(1,[2002])["status"],"stale")
        self.assertFalse(self.commands)
    def test_replaced_save_not_deleted(self):
        self.rows[1]["data"]["_id"]="replacement"
        self.assertEqual(self.change(2,[])["status"],"stale")
        self.assertFalse(self.commands)
    def test_protected_and_unknown_status_not_deleted(self):
        self.data["user"]["isPassword"]=2
        self.assertEqual(self.change(2,[])["status"],"stale")
        del self.data["user"]["isPassword"]
        self.assertNotIn("2",self.session.refresh()["slotActions"])
        self.assertFalse(self.commands)
    def test_default_on_verified_list_deletes_only_intended_synthetic_save(self):
        del self.data["user"]["isPassword"]
        self.rows[1]["data"]["p2"]={"kindName":"八戒","level":9}
        self.view=self.session.refresh()
        self.assertEqual(self.view["slotProtection"],"default")
        self.assertEqual(set(self.view["slotActions"]),{"1","2","4"})
        with self.assertRaises(b.BackendError):
            self.change(2,[],"确认删除 ")
        self.assertFalse(self.commands)
        self.assertEqual(self.change(2,[])["status"],"completed")
        self.assertEqual(self.change(2,[])["status"],"stale")
        self.assertEqual(self.commands,[(b.DELETE_SLOT,{"rid":1})])
        self.assertEqual(self.rows[3]["active"],1)

    def test_delete_revalidation_cancels_changed_password_or_character(self):
        for mode in ("protected","protected-text","invalid","status","other-player","duplicate"):
            with self.subTest(mode=mode):
                self.data=records()
                self.rows=self.data["user"]["records"]
                self.session.refresh()
                del self.data["user"]["isPassword"]
                self.view=self.session.refresh()
                self.assertIn("2",self.view["slotActions"])
                if mode=="protected":self.data["user"]["isPassword"]=2
                if mode=="protected-text":self.data["user"]["isPassword"]="2"
                if mode=="invalid":self.data["user"]["isPassword"]=None
                if mode=="status":self.rows[1]["active"]=3
                if mode=="other-player":self.rows[1]["data"]["p2"]={"kindName":"八戒","level":9}
                if mode=="duplicate":self.rows[3]["data"]["_id"]=self.rows[1]["data"]["_id"]
                self.assertEqual(self.change(2,[])["status"],"stale")
                self.assertFalse(self.commands)

    def test_absent_or_invalid_record_identity_never_authorizes_deletion(self):
        for field,value in (("_id",None),("p1",None),("p2",{"level":2}),
                            ("p1",{"kindName":"测试角色"})):
            with self.subTest(field=field):
                self.data=records()
                del self.data["user"]["isPassword"]
                self.data["user"]["records"][1]["data"][field]=value
                self.assertNotIn("2",self.session.refresh()["slotActions"])
        self.data["user"]["records"][1]["data"]["_id"]=""
        with self.assertRaises(b.BackendError):self.session.refresh()
        self.assertFalse(self.session.snapshot()["slotActions"])
        self.assertFalse(self.commands)

    def test_leave_save_revokes_pre_entry_delete_ticket_and_preserves_creation(self):
        del self.data["user"]["isPassword"]
        self.view=self.session.refresh()
        old=self.view["slotActions"]["2"]
        self.session.select(1)
        fresh=self.session.leave_save(1)
        self.assertNotEqual(fresh["slotActions"]["2"],old)
        self.assertEqual(self.change(2,[])["status"],"stale")
        self.view=fresh
        self.session.select(1)
        self.session.daily_scene["user"]={"isPassword":2}
        fresh=self.session.leave_save(1)
        self.assertEqual(fresh["slotProtection"],"protected")
        self.assertEqual(set(fresh["slotActions"]),{"1"})
        self.session.select(1)
        self.assertEqual(self.session.inventory_status(),"protected")
        self.assertEqual(self.session.leave_save(1)["slotProtection"],"protected")
        self.assertEqual(self.change(2,[])["status"],"stale")
        self.assertNotIn("2",self.session.refresh()["slotActions"])
        self.data["user"]["isPassword"]=1
        self.assertIn("2",self.session.refresh()["slotActions"])
        self.assertFalse(self.commands)

    def test_in_save_no_changes(self):
        self.session.select(1)
        self.assertFalse(self.session.snapshot()["slotActions"])
        with self.assertRaises(b.BackendError):self.change(2,[])
        self.assertFalse(self.commands)
    def test_missing_receipt_no_retry(self):
        for mode in ("timeout","unchanged","rejected"):
            self.view=self.session.refresh()
            self.result=mode
            self.assertEqual(self.change(2,[])["status"],"rejected" if mode=="rejected" else "uncertain")
        self.assertEqual(len(self.commands),3)
