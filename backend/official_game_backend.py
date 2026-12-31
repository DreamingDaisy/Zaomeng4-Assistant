"""Normal game login transport, controlled by the desktop app over private stdio.

Only the four normal login/list/entry routes are exposed. This worker never reads
browser profiles or credentials. A short-lived game grant arrives through stdin,
is held in process memory, and is erased from references on disconnect. Output
contains UI summaries and fixed diagnostic codes, never protocol response text.
"""
from __future__ import annotations

import hashlib
from uuid import uuid4
import hmac
import ipaddress
import json
import lzma
import os
import math
import queue
import re
import socket
import ssl
import struct
import sys
import threading
import time
from pathlib import Path
from xml.etree.ElementTree import ParseError

from official_client_version import resolve_entry_version
from pomelo_codec import DecodeError, PackageStream, PomeloProtobuf, decode_message
from resource_projection import project_resources, merge_balances, jile_quota, feature_quotas
from inventory_actions import (AUTH_OMITTED, InventoryActions, SELL_EQUIPMENT, change_observed,
                               account_protection, protection_flag, receipt_matches, still_available)
from shop_exchange import Exchange
from crafting_actions import Craft, Dismantle, MAKE, COMPOSE, DISMANTLE, mark_product
import alchemy
import west_reward
from material_trial import MaterialTrial, CREATE as ROUTE_CREATE, SETTLE as ROUTE_SETTLE, FINISH as ROUTE_FINISH, BOSS as ROUTE_BOSS, SPECIAL_REWARD as ROUTE_SPECIAL_REWARD
from daily_tasks import DailyTasks, SessionHistoryFull, FLOWS as DAILY_FLOWS
from material_trial import EXTRA_ROUTES
from daily_runtime import ROUTES as DAILY_ROUTES, system_settings

PIN = "6830A0B72ABBA68C9802DB0774AD90E93899074A61E85308D82765EA2DAC24F1"
ENTRY_VERSION_TTL = 300
MAX_BODY = 4_000_000
GATE_HOSTS = tuple("g%d-zm4.4399zmxy.com" % i for i in range(1, 7))
GATE_PORTS = (3010, 3011, 3012)
ROUTE_GATE = "gate.gateHandler.queryEntry"
ROUTE_AUTH = "connector.entryHandler.auth"
ROUTE_ENTRY = "connector.entryHandler.entry"
ROUTE_SCENE = "scene.playerHandler.enterScene"
ROUTE_LEAVE = "connector.entryHandler.recordLeave"
CREATE_SLOT = "connector.roleHandler.createRecord"
DELETE_SLOT = "connector.roleHandler.deleteRecord"
SLOT_ROLES = {2001:"孙悟空",2002:"唐三藏",2003:"猪八戒",2004:"沙悟净",2005:"小白龙",20001:"玉兔儿",20002:"哪吒"}
ALLOWED_ROUTES = frozenset((CREATE_SLOT, DELETE_SLOT, ROUTE_GATE, ROUTE_AUTH, ROUTE_ENTRY, ROUTE_SCENE, ROUTE_LEAVE, ROUTE_CREATE, ROUTE_FINISH, ROUTE_SETTLE, ROUTE_BOSS, ROUTE_SPECIAL_REWARD, SELL_EQUIPMENT)) | EXTRA_ROUTES | DAILY_ROUTES | frozenset(s['route'] for f in DAILY_FLOWS.values() for s in f['steps'])


ALLOWED_ROUTES |= frozenset(('scene.animalHandler.rideHorse', 'scene.animalHandler.freeHorse',
                             'scene.animalHandler.fightPet', 'scene.animalHandler.freePet'))
ALLOWED_ROUTES = ALLOWED_ROUTES | frozenset((MAKE, COMPOSE, DISMANTLE, alchemy.START, alchemy.STEP, alchemy.SYNC, west_reward.BUY))

class BackendError(Exception):
    """Errors deliberately contain stable codes, without raw server data."""

class RequestTimeout(BackendError, TimeoutError):
    """One response timed out; this does not by itself close the connector."""


# Installed only by main(), never by codec/unit-test imports. Every caller
# supplies fixed event names and bounded counts; no payload or identity is used.
trace = lambda event, **details: None


# Only interpret explicit denials. Never infer downtime from silence, status
# numbers, an announcement in a successful response, or a future schedule.
_MAINTENANCE = re.compile(
    r'(?:^|[：:\s]|(?:游戏|服务器|系统|本服|全服|区服|服务端|官方)(?:目前|当前|现|暂时)?(?:正处于|处于|正在进行|正在|正)?)(?:正在进行|正在)?'
    r'(?:(?:例行|临时)?(?:停机|停服|版本|系统)?(?:更新|升级)?维护(?:中|期间)?|(?:停服|停机)更新中?)'
    r'(?=$|[！!。\s：:，,（(]|请|暂时|无法)'
    r'|(?:服务器|本服|全服)(?:正在进行|正在)(?:版本更新|更新版本|更新)(?=$|[。！!\s])'
    r'|\b(?:under(?:going)?\s+(?:scheduled\s+)?maintenance|maintenance\s+in\s+progress)\b')
_NOT_ACTIVE = re.compile(
    r'结束|维护完[成毕]|已完成|已恢复|已开服|维护后|维护前|取消|解除|已于|已在.*完成'
    r'|计划|预告|公告|即将|将|明天|明日|预计|定于|可能|或|如果|假如|是否|疑似|检查|建议'
    r'|无需|并非|并未|没有|非维护|未在|不在|不是|未处于|不处于|[?？]'
    r'|\b(?:not|no|after|before|completed|ended|may|might|will|if|or|scheduled for)\b')
_VERSION_ERROR = re.compile(
    r'版本(?:号)?(?:过低|过旧|太低|太旧|错误|不符|不一致|不匹配|不兼容|已过期|验证失败|校验失败|有更新|已更新)'
    r'|(?:请|需要|必须)(?:先|重新)?(?:更新|升级)(?:游戏|客户端)'
    r'|\b(?:version mismatch|wrong version|version (?:is )?(?:too old|outdated|incompatible)|outdated client)\b')
_NETWORK_ERROR = re.compile(r'网络(?:连接)?(?:异常|错误|失败|不可用|中断|超时)|连接超时|\bnetwork (?:error|unavailable)\b')


def login_rejection_reason(reply):
    if not isinstance(reply, dict):
        return "InvalidReply"
    code = reply.get("code")
    if type(code) is not int or code == 200:
        return "InvalidReply"
    # Do not forward arbitrary error strings, even to local diagnostics.
    fields = [value[:512].casefold().strip() for key in ("error", "message", "msg", "reason")
              if isinstance(value := reply.get(key), str) and value.strip() and '<' not in value and '>' not in value]
    clauses = [piece.strip() for field in fields for piece in re.split(r'[，,。!！;；\r\n]+', field) if piece.strip()]
    if any(_MAINTENANCE.search(c) and not _NOT_ACTIVE.search(c) and c != '维护' for c in clauses):
        return "Maintenance"
    for label, markers in (
        ("ConcurrentSession", ("重复登录", "异地登录", "已在其他地方", "已经登录", "存档正在使用", "already logged in")),
        ("SessionExpired", ("登录已过期", "授权已过期", "会话已过期", "session expired", "login expired")),
        ("SaveUnavailable", ("存档不存在", "存档已封禁", "存档被封", "存档被冻结", "存档已锁定", "record not found")),
    ):
        if any(marker in field for field in fields for marker in markers):
            return label
    if any(_VERSION_ERROR.search(c) and not re.search(r'无需|并非|并未|不是|不需要|可能|是否|如果|将于|即将|\bnot\b', c)
           for c in clauses):
        return "ClientVersion"
    if any(_NETWORK_ERROR.search(c) and not re.search(r'检查|可能|是否|如果|或者|\bnot\b', c) for c in clauses):
        return "Network"
    return "UnclassifiedMessage" if fields else "NoMessage"


def trace_save_entry_rejection(reply):
    reason = login_rejection_reason(reply)
    if isinstance(reply, dict):
        trace("SaveEntryRejected", stage="save-entry", code=reply.get("code"), reason=reason)
    else:
        trace("SaveEntryRejected", stage="save-entry", reason=reason)
    return reason


def reject_login(reply, stage, fallback):
    reason = login_rejection_reason(reply)
    code = reply.get("code") if isinstance(reply, dict) else None
    trace("LoginRejected", stage=stage, code=code if type(code) is int else None, reason=reason)
    if reason == "Maintenance":
        raise BackendError("ServerMaintenance")
    if reason == "Network":
        raise BackendError("LoginNetworkError")
    if reason == "ClientVersion" and stage != "handshake":
        raise BackendError("EntryClientVersionRejected")
    raise BackendError(fallback)


def install_diagnostics():
    events = []
    lock = threading.Lock()
    started = time.monotonic()
    configured = Path(os.environ.get("DREAM_ASSISTANT_DATA_DIR", ""))
    root = configured if configured.is_absolute() else Path(__file__).resolve().parent.parent / "UserData"
    path = root / "Diagnostics" / "protocol-wire.json"
    def record(event, **details):
        item = {"event": event, "elapsedMs": int((time.monotonic()-started)*1000)}
        for name, value in details.items():
            if event in ("OnSendRecordObserved", "WeeklyProjection"):
                if (name in ("hasWeekly", "has2173", "has2127", "hasTask", "hasLiveness", "hasGift", "matched",
                             "hasRid", "hasRecordId", "hasBody", "scopedWeekly", "sparse2173", "sparse2127", "weeklyConflict")
                        and type(value) is bool or name == "sceneGen" and type(value) is int and 0 <= value <= 2147483647):
                    item[name] = value
            elif event == "SurvivalState":
                if name in ("hasDay", "day", "isAttk", "aresult", "currDay", "curQ", "hasAttr") and (
                        value is None or type(value) is bool or type(value) is int and -1 <= value <= 10
                        or value in ("missing", "int", "float", "str", "list", "dict")):
                    item[name] = value
            elif name in ("route", "reason", "format", "stage", "errorType") and isinstance(value, str):
                item[name] = value[:96]
            elif name in ("bytes", "code", "count", "mapId") and type(value) is int and 0 <= value <= 10000000:
                item[name] = value
            elif name == "clientVersion" and type(value) is int and 0 < value <= 2147483647:
                item[name] = value
        with lock:
            events.append(item)
            del events[:-600]
            try:
                path.parent.mkdir(parents=True, exist_ok=True)
                temporary = path.with_suffix(".tmp")
                temporary.write_text(json.dumps({"revision": "0.21.10-session-flow", "events": events}, indent=2), encoding="utf-8")
                temporary.replace(path)
            except OSError:
                pass
    return record


def compact(value):
    return json.dumps(value, ensure_ascii=False, separators=(",", ":"), allow_nan=False).encode("utf-8")


def varint(value):
    if type(value) is not int or not 0 <= value <= 0xffffffff:
        raise BackendError("ProtocolInvalid")
    result = bytearray()
    while value > 127:
        result.append((value & 127) | 128)
        value >>= 7
    result.append(value)
    return bytes(result)


def package(kind, body=b""):
    if len(body) > MAX_BODY or kind not in (1, 2, 3, 4, 5):
        raise BackendError("ProtocolInvalid")
    return bytes((kind,)) + len(body).to_bytes(3, "big") + body


class RequestCodec(PomeloProtobuf):
    """Encoder for negotiated Pomelo protoJSON, including its repeated dialect."""
    def encode_body(self, route, value):
        if route not in self.schemas:
            return compact(value)
        result = self._encode(self.schemas[route], value, 0)
        if len(result) > MAX_BODY:
            raise BackendError("ProtocolInvalid")
        return result

    def _encode(self, schema, value, depth):
        if depth > 32 or not isinstance(value, dict):
            raise BackendError("ProtocolInvalid")
        result = bytearray()
        for name, spec in schema.items():
            if name.startswith("__"):
                continue
            if name not in value:
                if spec.get("option") == "required":
                    raise BackendError("ProtocolInvalid")
                continue
            typ, tag = spec["type"], spec["tag"]
            wire = {"uInt32": 0, "int32": 0, "sInt32": 0, "float": 5, "double": 1}.get(typ, 2)
            head = varint((tag << 3) | wire)
            values = value[name] if spec["option"] == "repeated" else [value[name]]
            if not isinstance(values, list) or len(values) > 10000:
                raise BackendError("ProtocolInvalid")
            if spec["option"] == "repeated" and typ in ("uInt32", "int32", "sInt32", "float", "double"):
                if values:
                    result.extend(head + varint(len(values)))
                for item in values:
                    result.extend(self._scalar(schema, typ, item, depth))
            else:
                for item in values:
                    result.extend(head + self._scalar(schema, typ, item, depth))
        return bytes(result)

    def _scalar(self, schema, typ, value, depth):
        if typ == "uInt32":
            return varint(value)
        if typ in ("int32", "sInt32"):
            if type(value) is not int or not -2147483648 <= value <= 2147483647:
                raise BackendError("ProtocolInvalid")
            return varint((value << 1) ^ (value >> 31))
        if typ in ("float", "double"):
            if type(value) not in (int, float) or not math.isfinite(value):
                raise BackendError("ProtocolInvalid")
            return struct.pack("<f" if typ == "float" else "<d", value)
        if typ == "string":
            if not isinstance(value, str):
                raise BackendError("ProtocolInvalid")
            data = value.encode("utf-8")
        else:
            nested = schema.get("__messages", {}).get(typ) or self.schemas.get("message " + typ)
            if nested is None:
                raise BackendError("ProtocolInvalid")
            data = self._encode(nested, value, depth + 1)
        return varint(len(data)) + data


def load_schemas():
    root = Path(__file__).resolve().parent
    return (json.loads((root / "clientProtos.json").read_text(encoding="utf-8-sig")),
            json.loads((root / "serverProtos.json").read_text(encoding="utf-8-sig")))


def checked_endpoint(host, port, gate=False):
    if not isinstance(host, str) or len(host) > 253 or type(port) is not int or not 1 <= port <= 65535:
        raise BackendError("EndpointRejected")
    if gate:
        if host not in GATE_HOSTS or port not in GATE_PORTS:
            raise BackendError("EndpointRejected")
    else:
        try:
            if not ipaddress.ip_address(host).is_global:
                raise BackendError("EndpointRejected")
        except ValueError:
            if not re.fullmatch(r"[A-Za-z0-9](?:[A-Za-z0-9.-]*[A-Za-z0-9])?", host) or not host.lower().endswith(".4399zmxy.com"):
                raise BackendError("EndpointRejected")
    try:
        addresses = socket.getaddrinfo(host, port, type=socket.SOCK_STREAM)
    except OSError:
        raise BackendError("GatewayUnreachable") from None
    # Some TUN DNS resolvers (including FlClash) return a synthetic IPv4
    # address for a hostname. Only the pinned game transport uses this path.
    # Numeric referrals must still be globally routable, never synthetic.
    resolved = [ipaddress.ip_address(a[4][0]) for a in addresses]
    fake_pool = ipaddress.ip_network("198.18.0.0/16")
    trusted_name = gate or host.lower().endswith(".4399zmxy.com")
    if (trusted_name and resolved and all(ip in fake_pool for ip in resolved)
            and all(a[0] == socket.AF_INET and a[4][1] == port for a in addresses)):
        return addresses
    if not resolved or any(not ip.is_global or ip.is_multicast for ip in resolved):
        raise BackendError("EndpointRejected")
    return addresses


def open_pinned_socket(host, port, gate=False, timeout=5):
    addresses = checked_endpoint(host, port, gate)
    raw = None
    for family, kind, proto, _, address in addresses:
        try:
            candidate = socket.socket(family, kind, proto)
            candidate.settimeout(timeout)
            candidate.connect(address)
            raw = candidate
            break
        except OSError:
            candidate.close()
    if raw is None:
        raise BackendError("GatewayUnreachable")
    # This context is used ONLY by the approved game socket, never HTTPS or the
    # official web login. The pin is checked before ANY application bytes or UID.
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
    context.check_hostname = False
    context.verify_mode = ssl.CERT_NONE
    context.set_ciphers("DEFAULT:@SECLEVEL=1")
    try:
        tls = context.wrap_socket(raw, server_hostname=host)
        digest = hashlib.sha256(tls.getpeercert(binary_form=True)).hexdigest().upper()
        if not hmac.compare_digest(digest, PIN):
            tls.close()
            raise BackendError("CertificatePinMismatch")
        tls.settimeout(1)
        return tls
    except BackendError:
        raise
    except (OSError, ssl.SSLError):
        raw.close()
        raise BackendError("TlsUnavailable") from None


class GiftObservation:
    """Only retain the public holiday reward flags for this save and scene."""
    def __init__(self, identity, scene_generation=0):
        self.scene_generation = scene_generation
        self.identity = identity
        self.ready = threading.Event()
        self.flags = None

    def accept(self, data):
        data = west_reward.record_message(data)
        if not west_reward.matches_save(data, self.identity):
            return
        flags = data.get('activeList')
        if not isinstance(flags, dict):
            return
        # ActivityModelManager checks both the activity and record-specific keys.
        # A later partial push for another event must not erase a positive flag.
        keys=('1468',f'{self.identity}_1468','1471',f'{self.identity}_1471')
        filtered={k:flags[k] for k in keys if k in flags}
        for key in keys[2:]:
            old=(self.flags or {}).get(key)
            if old in ('1',1) and type(old) in (int,str):
                filtered[key]=old
        self.flags=filtered
        self.ready.set()

    def read(self, identity):
        if self.identity == identity and self.ready.wait(1.2):
            return self.flags
        return None


class RecordObservation:
    """Retain save-bound task and liveness pushes delivered via onSendRecord."""
    def __init__(self, identity, scene_generation=0):
        self.scene_generation = scene_generation
        self.identity = identity
        self.ready = threading.Event()
        self.task_ready = threading.Event()
        self.liveness_ready = threading.Event()
        self.store_ready = threading.Event()
        self.shop_ready = threading.Event()
        self.shopBuyNum = None
        self.clientStore = None
        self.lock = threading.Lock()
        self.task = None
        self.liveness = None

    def accept(self, data):
        data = west_reward.record_message(data)
        if not west_reward.matches_save(data, self.identity):
            return
        with self.lock:
            if 'shopBuyNum' in data:
                from shop_exchange import purchase_counts
                self.shopBuyNum = purchase_counts(data["shopBuyNum"])
                self.shop_ready.set()
            if 'clientStore' in data:
                store = data['clientStore']
                # Keep only the two settings used by the assistant. These can
                # arrive in separate pushes during the same scene generation.
                if isinstance(store,dict):
                    patch={k:store[k] for k in ('SYS_SET','petArena') if k in store}
                    if 'petArena' in patch:
                        team=patch['petArena']
                        patch['petArena']=(list(team) if isinstance(team,list) and len(team)<=3 and
                            all(isinstance(i,str) and len(i)<=96 for i in team) else None)
                    self.clientStore=(self.clientStore or {}) | patch if self.store_ready.is_set() else patch
                else:
                    self.clientStore=None
                self.store_ready.set()
            if isinstance(data.get('task'), dict):
                self.task = data['task']
                self.task_ready.set()
                self.ready.set()
            if 'liveness' in data:
                self.liveness = data['liveness'] if isinstance(data['liveness'], dict) else None
                self.liveness_ready.set()
                self.ready.set()

    def merge(self, record, wait=0.6, fields=('task', 'liveness')):
        if not isinstance(record, dict) or record.get('_id') != self.identity:
            return record
        deadline = time.monotonic() + wait
        observed = (('task', self.task_ready), ('liveness', self.liveness_ready), ('clientStore', self.store_ready),
                    ('shopBuyNum', self.shop_ready))
        for key, ready in observed:
            if key in fields and not isinstance(record.get(key), dict):
                ready.wait(max(0, deadline - time.monotonic()))
        with self.lock:
            # Consume each push once so it cannot undo a later confirmed RPC.
            updates = {}
            for key, ready in observed:
                if ready.is_set():
                    value = getattr(self,key)
                    if key=='clientStore' and isinstance(value,dict) and isinstance(record.get(key),dict):
                        value={k:record[key][k] for k in ('SYS_SET','petArena') if k in record[key]} | value
                    updates[key]=value
                    ready.clear()
            return dict(record, **updates) if updates else record


def observe_record(observers, payload):
    weekly = observers[0]
    data = west_reward.record_message(payload)
    ledger = data.get('everyWeekSetting')
    for observer in observers:
        observer.accept(data)
    trace("OnSendRecordObserved", sceneGen=weekly.scene_generation,
          matched=west_reward.matches_save(data, weekly.identity, weekly=True),
          scopedWeekly=west_reward.scoped_weekly(data, weekly.identity),
          hasRid=data.get("rid") is not None, hasRecordId=data.get("_id") is not None,
          hasBody="body" in data, hasWeekly=isinstance(ledger, dict),
          has2127=isinstance(ledger, dict) and f"{weekly.identity}_DungeonTreasure_2127" in ledger,
          has2173=isinstance(ledger, dict) and f"{weekly.identity}_DungeonTreasure_2173" in ledger,
          hasTask='task' in data, hasLiveness='liveness' in data, hasGift='activeList' in data)


class PomeloConnection:
    # The reader captures one immutable group per receive batch, even when
    # the command thread starts a new entry while a push is being decoded.
    west_observation = property(lambda self: self.observers[0])
    gift_observation = property(lambda self: self.observers[1])
    record_observation = property(lambda self: self.observers[2])

    def __init__(self, host, port, client, server, gate=False, socket_factory=open_pinned_socket):
        self.socket = socket_factory(host, port, gate=gate)
        # This connection advertises protoVersion 0 and has no negotiated
        # cache. Bundled clientProtos describe an older protocol, not an
        # agreement with this peer. The route dictionary is independent.
        self.client = RequestCodec({}, max_body=MAX_BODY)
        self.server = PomeloProtobuf({}, max_body=MAX_BODY)
        self.routes = {}
        self.reverse = {}
        self.observers = (None, None, None)
        self.pending = {}
        self.retired = {}
        self.pending_lock = threading.Lock()
        self.write_lock = threading.Lock()
        self.closed = threading.Event()
        self.handshake = queue.Queue(maxsize=1)
        self.next_id = 0
        self.heartbeat = 0
        self.heartbeat_due = None
        self.last_receive = time.monotonic()
        self.error = "Disconnected"
        self.thread = threading.Thread(target=self._read, daemon=True)
        self.thread.start()
        try:
            self._send(package(1, compact({"sys": {"version": "0.1.6b", "type": "pomelo-flash-tcp", "pomelo_version": "0.7.x", "protoVersion": 0}, "user": {}})))
            result = self.handshake.get(timeout=12)
            if isinstance(result, BackendError):
                raise result
            if not isinstance(result, dict) or result.get("code") != 200:
                reject_login(result, "handshake", "HandshakeRejected")
            system = result.get("sys")
            if not isinstance(system, dict):
                raise BackendError("ProtocolInvalid")
            routes = system.get("dict") or {}
            if not isinstance(routes, dict) or len(routes) > 10000 or any(not isinstance(k, str) or type(v) is not int or not 0 <= v <= 65535 for k, v in routes.items()) or len(set(routes.values())) != len(routes):
                raise BackendError("ProtocolInvalid")
            self.routes, self.reverse = routes, {v: k for k, v in routes.items()}
            negotiated = system.get("protos")
            if negotiated:
                if not isinstance(negotiated, dict) or not isinstance(negotiated.get("client"), dict) or not isinstance(negotiated.get("server"), dict):
                    raise BackendError("ProtocolInvalid")
                self.client = RequestCodec(negotiated["client"], max_body=MAX_BODY)
                self.server = PomeloProtobuf(negotiated["server"], max_body=MAX_BODY)
            trace("RequestSchema", stage="gate" if gate else "scene",
                  format="negotiated" if negotiated else "json", count=len(self.client.schemas))
            beat = system.get("heartbeat", 0)
            if type(beat) not in (int, float) or not math.isfinite(beat) or not 0 <= beat <= 3600:
                raise BackendError("ProtocolInvalid")
            self.heartbeat = float(beat)
            self._send(package(2))
        except queue.Empty:
            self.close("TimedOut")
            raise BackendError("TimedOut") from None
        except Exception:
            self.close("ProtocolInvalid")
            raise

    @property
    def connected(self):
        return not self.closed.is_set()

    def _send(self, data):
        if self.closed.is_set():
            raise BackendError(self.error)
        try:
            with self.write_lock:
                self.socket.sendall(data)
        except OSError:
            self.close("Disconnected")
            raise BackendError("Disconnected") from None

    def request(self, route, body=None, timeout=20):
        if route not in ALLOWED_ROUTES:
            raise BackendError("RouteRejected")
        body = body or {}
        with self.pending_lock:
            self.next_id += 1
            ident = self.next_id
            target = queue.Queue(maxsize=1)
            self.pending[ident] = (route, target)
        try:
            compressed = route in self.routes
            encoded_route = self.routes[route].to_bytes(2, "big") if compressed else bytes((len(route.encode("utf-8")),)) + route.encode("utf-8")
            # The current live gate advertises a legacy uid/double schema but
            # accepts JSON requests. A protobuf request elicits JSON code 500.
            # Use the verified normal routing format; never retry an account
            # authorization or scene-entry request under a different encoding.
            encoded_body = compact(body) if route == ROUTE_GATE else self.client.encode_body(route, body)
            trace("RequestSent", route=route, format="json" if encoded_body.startswith(b"{") else "protobuf", bytes=len(encoded_body))
            self._send(package(4, bytes((int(compressed),)) + varint(ident) + encoded_route + encoded_body))
            try:
                result = target.get(timeout=timeout)
            except queue.Empty:
                with self.pending_lock:
                    self.pending.pop(ident,None)
                    self.retired[ident]=route
                    if len(self.retired)>1024:self.retired.pop(next(iter(self.retired)))
                trace('RequestTimedOut',route=route)
                raise RequestTimeout("TimedOut") from None
            if isinstance(result, BackendError):
                raise result
            return result
        finally:
            with self.pending_lock:
                self.pending.pop(ident, None)

    def notice(self,route,body):
        # Native generic worker: bossDead500ms, finishDungeon200ms.
        if route not in (ROUTE_BOSS,ROUTE_FINISH):raise BackendError('RouteRejected')
        return self.request(route,body,timeout=0.5 if route==ROUTE_BOSS else 0.2)

    def _read(self):
        stream = PackageStream(MAX_BODY)
        partial_group = None
        try:
            while not self.closed.is_set():
                now = time.monotonic()
                if self.heartbeat_due is not None and now >= self.heartbeat_due:
                    self.heartbeat_due = None
                    self._send(package(3))
                if self.heartbeat and now - self.last_receive > max(30, self.heartbeat * 3):
                    raise BackendError("HeartbeatTimeout")
                try:
                    data = self.socket.recv(65536)
                except socket.timeout:
                    continue
                if not data:
                    raise BackendError("Disconnected")
                self.last_receive = time.monotonic()
                group = self.observers
                frames = stream.feed(data)
                # A frame split across reads belongs to its first byte. Do
                # not retag the old tail when the next scene has already begun.
                first_group = partial_group or group
                partial_group = (group if frames else first_group) if stream.has_partial_frame else None
                for index, frame in enumerate(frames):
                    observers = first_group if index == 0 else group
                    if frame.type == 1:
                        self.handshake.put_nowait(json.loads(frame.body.decode("utf-8")))
                    elif frame.type == 3:
                        if self.heartbeat:
                            self.heartbeat_due = time.monotonic() + self.heartbeat
                    elif frame.type == 5:
                        raise BackendError("SessionKicked")
                    elif frame.type == 4:
                        message = decode_message(frame.body, self.reverse)
                        if message.compress_gzip:
                            raise BackendError("ProtocolInvalid")
                        if message.type == 2:
                            with self.pending_lock:
                                item = self.pending.get(message.id)
                                retired=self.retired.pop(message.id,None)
                            if item is None:
                                if not 0<message.id<=self.next_id:raise BackendError("ProtocolInvalid")
                                trace('LateResponseIgnored' if retired else 'DuplicateResponseIgnored',route=retired or 'retired-request')
                                continue
                            try:
                                decoded = self.server.decode_body(item[0], message.body)
                            except DecodeError as error:
                                # DecodeError messages in this codec are fixed
                                # descriptions, never a server payload excerpt.
                                trace("BodyDecodeFailed", route=item[0], reason=str(error), bytes=len(message.body))
                                raise
                            trace("ResponseDecoded", route=item[0], format="json" if message.body.lstrip().startswith(b"{") else "protobuf", bytes=len(message.body), code=decoded.get("code", 0) if isinstance(decoded, dict) else 0)
                            try:item[1].put_nowait(decoded)
                            except queue.Full:trace('DuplicateResponseIgnored',route=item[0])
                        elif message.type == 3:
                            if observers[0] is not None and message.route == "onSendRecord":
                                try:
                                    observe_record(observers, self.server.decode_body(message.route, message.body))
                                except (DecodeError, ValueError, TypeError):
                                    pass
                        else:
                            raise BackendError("ProtocolInvalid")
        except BackendError as error:
            trace("ConnectionClosed", reason=str(error))
            self.close(str(error))
        except (OSError, ValueError, TypeError, KeyError, queue.Full, DecodeError) as error:
            trace("TransportFailed", errorType=type(error).__name__)
            self.close("ProtocolInvalid")

    def close(self, error="Disconnected"):
        if self.closed.is_set():
            return
        self.error = error
        self.closed.set()
        try:
            self.socket.shutdown(socket.SHUT_RDWR)
        except OSError:
            pass
        self.socket.close()
        try:
            self.handshake.put_nowait(BackendError(error))
        except queue.Full:
            pass
        with self.pending_lock:
            targets = [item[1] for item in self.pending.values()]
        for target in targets:
            try:
                target.put_nowait(BackendError(error))
            except queue.Full:
                pass


def plain(value, maximum, required=True):
    if not isinstance(value, str) or len(value) > maximum or any(ord(c) < 32 for c in value) or (required and not value):
        raise BackendError("InvalidRequest")
    return value


def record_summaries(response):
    if not isinstance(response, dict) or response.get("code") != 200:
        reject_login(response, "game-auth", "GameAuthorizationRejected")
    user = response.get("user")
    if not isinstance(user, dict) or not isinstance(user.get("records"), list) or len(user["records"]) > 100:
        raise BackendError("RecordsUnavailable")
    public, identities = [], {}
    for rid, record in enumerate(user["records"]):
        if not isinstance(record, dict) or type(record.get("active")) is not int:
            raise BackendError("ProtocolInvalid")
        if record["active"] == 0:
            continue
        data = record.get("data")
        if not isinstance(data, dict):
            raise BackendError("RecordsUnavailable")
        names, levels = [], []
        for key in ("p1", "p2"):
            player = data.get(key)
            if player is None:
                continue
            if not isinstance(player, dict):
                raise BackendError("ProtocolInvalid")
            name = plain(player.get("kindName", ""), 128, False)
            level = player.get("level")
            if name:
                names.append(name + (" Lv." + str(level) if type(level) is int and 0 <= level <= 100000 else ""))
            if type(level) is int and 0 <= level <= 100000:
                levels.append(level)
        object_id = data.get("_id")
        if object_id is not None:
            plain(object_id, 128)
        identities[rid] = object_id
        # Only the record-level timestamp belongs to this slot.
        exited = data.get("logoutTime")
        if type(exited) is not int or not 946684800000 <= exited <= int(time.time()*1000)+5000:
            exited = None
        public.append({"rid": rid, "slot": rid + 1, "characterName": " / ".join(names) or "存档 " + str(rid + 1),
                       "lastLogoutMs": exited, "level": max(levels) if levels else None, "canEnter": record["active"] != 3,
                       "status": "blocked" if record["active"] == 3 else "available"})
    return public, identities


_WALLET_OMITTED = object()


def _point_free_wallet_agrees(before, reply, user):
    """Allow sparse free-operation responses, never contradictory balances."""
    from resource_projection import number

    if not isinstance(user, dict):
        return False
    received = reply.get("gem", _WALLET_OMITTED)
    after = user.get("gem", _WALLET_OMITTED)
    if before is received is after is _WALLET_OMITTED:
        # No wallet assertion. Stock, price and product checks still apply.
        return True
    expected = number(before)
    return (expected is not None and number(after) == expected
            and (received is _WALLET_OMITTED or number(received) == expected))


class OfficialGameSession:
    strict_eligibility = True

    def __init__(self, connection_factory=PomeloConnection, *, version_resolver=resolve_entry_version):
        self.factory = connection_factory
        self.version_resolver = version_resolver
        self.activity_windows = {} if version_resolver is resolve_entry_version else None
        self.entry_version = None
        self.entry_version_expires = 0
        self.client_schemas, self.server_schemas = load_schemas()
        self.connection = None
        self.account = None
        self.saves = []
        self.empty_slots = []
        self.slot_actions = {}
        self.identities = {}
        self.selected = None
        self._token = None
        self._agent = None
        self.stage = "idle"
        self.resources = None
        self.material_trial = MaterialTrial(trace)
        self.daily_tasks = DailyTasks(trace)
        self.scene_generation = 0
        self.confirmed_weekly_used = {}
        self.scene_week = west_reward.beijing_week()
        self.daily_scene = {}
        self.login_clock = None
        self.alchemy = alchemy.AlchemySession()
        self.inventory_actions = InventoryActions()
        self.delete_slots = ()
        self.login_protection = None
        self.scene_protection = None
        self.entry_scene_protection = None

    def snapshot(self):
        connected = self.connection is not None and self.connection.connected and self.account is not None
        if not connected:
            self.confirmed_weekly_used.clear()
        elif self.selected is not None and self.scene_week != west_reward.beijing_week() and self.daily_scene:
            self.capture_weekly(0)
        recovery = ("entered" if self.material_trial.status == "entered" else
                    "trial-uncertain" if self.material_trial.status == "uncertain" else
                    "daily-uncertain" if self.daily_tasks.uncertain else "idle")
        return {"recoveryState": recovery, "connected": connected, "account": self.account if connected else None,
                "slotActions": self.slot_actions.copy() if connected and self.selected is None else {},
                "slotProtection": self._slot_protection() if connected and self.selected is None else "unknown",
                "emptySlots": self.empty_slots if connected else [],
                "saves": self.saves if connected else [], "selectedRid": self.selected if connected else None,
                "protocolVersion": self.entry_version,
                "resources": self.resources if connected and self.selected is not None else None}

    def disconnect(self):
        self.confirmed_weekly_used.clear()
        self.alchemy = alchemy.AlchemySession()
        self.daily_tasks = DailyTasks(trace)
        self.daily_scene = {}
        self.login_clock = None
        self.inventory_actions = InventoryActions()
        self.delete_slots = ()
        self.login_protection = None
        self.scene_protection = None
        self.entry_scene_protection = None
        if self.connection is not None:
            self.connection.close()
        self.connection, self.account = None, None
        self.empty_slots = []
        self.slot_actions = {}
        self.saves, self.identities, self.selected = [], {}, None
        self._token, self._agent = None, None
        self.entry_version, self.entry_version_expires = None, 0
        self.resources = None
        self.material_trial = MaterialTrial(trace)
        return self.snapshot()

    def connect(self, request):
        self.disconnect()
        uid = plain(request.get("uid"), 16)
        # The original gate schema uses a double, not a 32-bit integer. Retain
        # exact numeric identity within the official page's JavaScript range.
        if not uid.isascii() or not uid.isdigit() or not 0 < int(uid) <= 9007199254740991:
            raise BackendError("InvalidRequest")
        plain(request.get("userName"), 256)
        display = plain(request.get("displayName"), 256, False)
        token = plain(request.get("token"), 16384)
        if token.lstrip().startswith(("<", "Error:")):
            raise BackendError("InvalidRequest")
        agent = plain(request.get("userAgent"), 1024)
        self._token, self._agent = token, agent
        self.account = {"uid": uid, "displayName": display}
        try:
            self._authenticate()
            return self.snapshot()
        except Exception:
            self.disconnect()
            raise

    def _authenticate(self):
        self.confirmed_weekly_used.clear()
        if self.account is None or self._token is None:
            raise BackendError("NotConnected")
        if self.connection:
            self.connection.close()
        self.empty_slots = []
        self.slot_actions = {}
        self.connection, self.saves, self.identities, self.selected = None, [], {}, None
        self.resources = None
        self.material_trial = MaterialTrial(trace)
        gate = None
        last_error = "GatewayUnreachable"
        # Ports are all public original-client choices. Bounded fallback does
        # not proceed past a certificate mismatch or protocol rejection.
        for index in range(6):
            host, port = GATE_HOSTS[index], GATE_PORTS[index % len(GATE_PORTS)]
            try:
                self.stage = "gate-handshake"
                trace("Stage", stage=self.stage)
                gate = self.factory(host, port, self.client_schemas, self.server_schemas, gate=True)
                break
            except BackendError as error:
                last_error = str(error)
                if last_error not in ("GatewayUnreachable", "TlsUnavailable", "TimedOut", "Disconnected"):
                    raise
        if gate is None:
            raise BackendError(last_error)
        try:
            self.stage = "gate-query"
            trace("Stage", stage=self.stage)
            endpoint = gate.request(ROUTE_GATE, {"uid": int(self.account["uid"])})
            if not isinstance(endpoint, dict) or endpoint.get("code") != 200:
                reject_login(endpoint, "gate-query", "GatewayRejected")
            host, port = endpoint.get("host"), endpoint.get("port")
            # Connectors are trusted only as referrals from the pinned gate.
            # The connector performs the same pin check before sending token.
            self.stage = "connector-handshake"
            trace("Stage", stage=self.stage)
            self.connection = self.factory(host, port, self.client_schemas, self.server_schemas)
        finally:
            gate.close()
        self.stage = "game-auth"
        trace("Stage", stage=self.stage)
        response = self.connection.request(ROUTE_AUTH, {"token": self._token, "userAgent": self._agent})
        self.stage = "record-list"
        trace("Stage", stage=self.stage)
        self.saves, self.identities = record_summaries(response)
        # LoginSocketProxy -> LoginInCmd seeds GameData.time from user.time.
        self.login_clock = (response["user"].get("time"), time.monotonic())
        self.empty_slots = [i+1 for i,record in enumerate(response["user"]["records"]) if record["active"]==0]
        # Only record_summaries accepted above can establish an account default.
        # A partial refresh on the same session cannot undo a known restriction.
        previous = self._slot_protection()
        flag = protection_flag(response["user"])
        if flag is None:
            if previous == "protected":
                flag = 2
            elif self.login_protection is not None and previous == "unknown":
                flag = -1
            else:
                flag = AUTH_OMITTED
        self.login_protection = flag
        self.scene_protection = None
        self.entry_scene_protection = None
        rows = response["user"]["records"]
        self.delete_slots = tuple(s["slot"] for s in self.saves
                                  if self._deletable_record(s, rows[s["rid"]]))
        self._renew_slot_actions()
        trace("RecordsAccepted", count=len(self.saves))

    def _slot_protection(self):
        return account_protection(self.login_protection, self.scene_protection)

    def _deletable_record(self, summary, record):
        # Identify every character shown in the destructive confirmation.
        identity = self.identities.get(summary["rid"])
        if (not identity or list(self.identities.values()).count(identity) != 1 or
                not summary["canEnter"] or record["active"] != 1):
            return False
        data = record["data"]
        players = [data.get("p1")]
        if data.get("p2") is not None:
            players.append(data["p2"])
        return all(isinstance(p, dict) and isinstance(p.get("kindName"), str)
                   and p["kindName"].strip() and type(p.get("level")) is int
                   and 0 <= p["level"] <= 100000 for p in players)

    def _renew_slot_actions(self):
        # Empty-slot creation has its own rules. All actions are single-use
        # and a previously displayed deletion ticket must not survive entry.
        self.slot_actions = {str(slot): uuid4().hex for slot in self.empty_slots}
        if self._slot_protection() in ("clear", "default"):
            self.slot_actions.update({str(slot): uuid4().hex for slot in self.delete_slots})

    def change_slot(self, request):
        # Explicit slot and single-use consent tied to this signed-in list. Never retry a write.
        if set(request)!={"id","command","slot","key","roles","confirmation"}:
            raise BackendError("InvalidRequest")
        slot,roles,token=request["slot"],request["roles"],request["key"]
        if (type(slot) is not int or not 1<=slot<=100 or not isinstance(token,str) or
                not isinstance(roles,list) or len(roles)>2 or any(type(k) is not int or k not in SLOT_ROLES for k in roles) or
                request["confirmation"]!=("确认创建" if roles else "确认删除")):
            raise BackendError("InvalidRequest")
        if (self.selected is not None or not self.snapshot()["connected"] or self.material_trial.status in ("entered","uncertain")):
            raise BackendError("OperationInProgress")
        def outcome(status):
            return {"status":status,"session":self.snapshot()}
        if self.slot_actions.get(str(slot))!=token or bool(roles)!=(slot in self.empty_slots):
            return outcome("stale")
        rid=slot-1
        previous=self.identities.get(rid)
        def summary():
            return next((s for s in self.saves if s["rid"]==rid),None)
        original=summary()
        if not roles and (not previous or not original or not original["canEnter"] or
                          self._slot_protection() not in ("clear", "default")):
            return outcome("stale")
        self.slot_actions.clear()
        self.refresh()
        if (str(slot) not in self.slot_actions or self.identities.get(rid)!=previous or summary()!=original or
                bool(roles)!=(slot in self.empty_slots) or
                (not roles and self._slot_protection() not in ("clear", "default"))):
            return outcome("stale")
        body={"rid":rid}
        if roles:
            body.update(isNewPlayer=True,roleId1=roles[0])
            if len(roles)==2:body["roleId2"]=roles[1]
        self.slot_actions.clear()
        try:
            reply=self.connection.request(CREATE_SLOT if roles else DELETE_SLOT,body)
        except (BackendError,OSError,ValueError):
            reply=None
        self.refresh()
        if not isinstance(reply,dict) or type(reply.get("code")) is not int:
            return outcome("uncertain")
        if reply["code"]!=200:
            return outcome("rejected")
        if roles:
            row=summary()
            names=[name.split(" Lv.")[0] for name in row["characterName"].split(" / ")] if row else []
            verified=(row and row["canEnter"] and self.identities.get(rid) and names==[SLOT_ROLES[k] for k in roles])
        else:
            verified=slot in self.empty_slots and previous not in self.identities.values()
        return outcome("completed" if verified else "uncertain")

    def refresh(self):
        try:
            self._authenticate()
            return self.snapshot()
        except Exception:
            self.disconnect()
            raise

    def _resolve_entry_version(self, *, fresh=False):
        if not fresh and self.entry_version is not None and time.monotonic() < self.entry_version_expires:
            return self.entry_version
        self.stage = "entry-version"
        self.entry_version, self.entry_version_expires = None, 0
        try:
            version = self.version_resolver(self.activity_windows) if self.activity_windows is not None else self.version_resolver()
            if type(version) is not int or not 0 < version <= 2147483647:
                raise ValueError("Invalid entry version")
        except (OSError, ValueError, ParseError, lzma.LZMAError, struct.error) as error:
            trace("EntryVersionUnavailable", stage=self.stage, errorType=type(error).__name__)
            raise BackendError("EntryVersionUnavailable") from None
        self.entry_version = version
        self.entry_version_expires = time.monotonic() + ENTRY_VERSION_TTL
        trace("EntryVersionResolved", stage=self.stage, clientVersion=version)
        return version

    def _request_entry(self, connection, rid, version, *, refresh_rejected=False):
        self.stage = "save-entry"
        self.scene_generation += 1
        identity = self.identities.get(rid)
        self.scene_week = west_reward.beijing_week()
        self.confirmed_weekly_used = {k: v for k, v in self.confirmed_weekly_used.items()
                                      if k[:2] == (identity, self.scene_week)}
        group = tuple(cls(identity, self.scene_generation) for cls in
                      (west_reward.WeeklyObservation, GiftObservation, RecordObservation))
        connection.observers = group
        if not isinstance(connection, PomeloConnection):
            connection.west_observation, connection.gift_observation, connection.record_observation = group
        trace("Stage", stage=self.stage, clientVersion=version)
        result = connection.request(ROUTE_ENTRY, {"rid": rid, "ver": version, "userAgent": self._agent})
        if isinstance(result, dict) and result.get("code") == 200:
            return
        reason = trace_save_entry_rejection(result)
        if reason == "Maintenance":
            raise BackendError("ServerMaintenance")
        if reason == "Network":
            raise BackendError("LoginNetworkError")
        if reason != "ClientVersion":
            raise BackendError("EntryRejected")
        self.entry_version, self.entry_version_expires = None, 0
        if refresh_rejected:
            updated = self._resolve_entry_version(fresh=True)
            if updated != version:
                self._request_entry(connection, rid, updated)
                return
        raise BackendError("EntryClientVersionRejected")

    def select(self, rid):
        self.inventory_actions = InventoryActions()
        if not self.snapshot()["connected"]:
            raise BackendError("NotConnected")
        if type(rid) is not int or not any(s["rid"] == rid and s["canEnter"] for s in self.saves):
            raise BackendError("SaveUnavailable")
        if self.selected == rid:
            return self.snapshot()
        version = self._resolve_entry_version(fresh=True)
        if self.selected is not None:
            # A clean, normally authorized connector avoids inheriting the
            # previous role's scene and always reloads the current records.
            self.refresh()
            if not any(s["rid"] == rid and s["canEnter"] for s in self.saves):
                raise BackendError("SaveUnavailable")
        try:
            self._request_entry(self.connection, rid, version)
            self.stage = "scene-entry"
            trace("Stage", stage=self.stage)
            scene = self.connection.request(ROUTE_SCENE, {})
            if not isinstance(scene, dict) or scene.get("code") != 200:
                reject_login(scene, "scene-entry", "SceneRejected")
            current = scene.get("curRecord")
            expected = self.identities.get(rid)
            if not expected or not isinstance(current, dict) or current.get("_id") != expected:
                raise BackendError("SceneIdentityUnverified")
            self.selected = rid
            self.slot_actions.clear()
            # Private, memory-only gameplay state for bounded daily workflows.
            # It is never placed in a snapshot, diagnostic, export or journal.
            self.daily_scene = {'curRecord':current,'user':scene.get('user',{})}
            # A new save cannot inherit a previous save's affirmative evidence.
            # Keep a restriction from this account if the new scene is sparse.
            flag = protection_flag(self.daily_scene['user'])
            self.entry_scene_protection = flag
            if flag is not None or self._slot_protection() in ("clear", "default"):
                self.scene_protection = flag
            self.resources = project_resources(scene, rid, int(time.time()*1000))
            self.capture_weekly()
            self.capture_record(0.4)
            self.daily_tasks.uncertain=False
            self.material_trial = self.material_trial.recovered()
            return self.snapshot()
        except Exception:
            # Once entry has been requested, an uncertain scene must not be
            # reused as a verified role, even if the next operation is a retry.
            self.disconnect()
            raise

    def leave_save(self, rid):
        if (type(rid) is not int or self.selected != rid or not self.snapshot()["connected"]
                or not self.identities.get(rid) or self.daily_scene.get("curRecord", {}).get("_id") != self.identities[rid]):
            raise BackendError("SaveUnavailable")
        if self.material_trial.status in ("entered","uncertain") or self.daily_tasks.uncertain:
            raise BackendError("OperationInProgress")
        try:
            reply = self.connection.request(ROUTE_LEAVE, {})
            if not isinstance(reply,dict) or reply.get("code") != 200:
                raise BackendError("LeaveUnconfirmed")
        except (BackendError, OSError, ValueError):
            self.disconnect()
            raise
        last_flag = protection_flag(self.daily_scene.get("user", {}))
        if last_flag in (2, "2", -1):
            self.scene_protection = last_flag
        self.selected = self.resources = None
        self.daily_scene = {}
        self._renew_slot_actions()
        self.inventory_actions = InventoryActions()
        self.alchemy = alchemy.AlchemySession()
        self.daily_tasks = DailyTasks(trace)
        self.material_trial = MaterialTrial(trace)
        self.confirmed_weekly_used.clear()
        if isinstance(self.connection, PomeloConnection):
            self.connection.observers = (None, None, None)
        return self.snapshot()

    def reenter_daily_phase(self):
        """Explicit record recovery on the existing connector.

        Native callers use this only on an offline branch. Healthy linked
        dungeon phases must not leave/re-enter the record between copies.
        No authentication fallback or uncertain-operation replay is allowed.
        """
        if not self.snapshot()['connected'] or self.selected is None:raise BackendError('SaveUnavailable')
        rid=self.selected;expected=self.identities.get(rid);connection=self.connection
        if not expected or self.daily_scene.get('curRecord',{}).get('_id')!=expected:raise BackendError('SceneIdentityUnverified')
        version = self._resolve_entry_version()
        rejected = False
        try:
            trace('Stage',stage='daily-record-leave')
            reply=connection.request(ROUTE_LEAVE,{})
            if not isinstance(reply, dict) or type(reply.get('code')) is not int:
                raise BackendError('LeaveUnconfirmed')
            if reply['code'] != 200:
                rejected = True
                reject_login(reply, 'daily-record-leave', 'EntryRejected')
            self.selected=None;self.daily_scene={};self.resources=None
            self._request_entry(connection, rid, version, refresh_rejected=True)
            scene=connection.request(ROUTE_SCENE,{})
            if not isinstance(scene, dict) or scene.get('code') != 200:
                reject_login(scene, "scene-reentry", "SceneRejected")
            current=scene.get('curRecord')
            if not isinstance(current,dict) or current.get('_id')!=expected:
                self.disconnect()
                raise BackendError('SceneIdentityUnverified')
            self.selected=rid;self.daily_scene={'curRecord':current,'user':scene.get('user',{})}
            flag = protection_flag(self.daily_scene['user'])
            # Some same-save refreshes omit the account field. Never forget
            # a previously reported restriction on an incomplete refresh.
            if flag is not None:
                self.scene_protection = flag
            self.resources=project_resources(scene,rid,int(time.time()*1000))
            if self.connection is not connection or self.identities.get(rid)!=expected or self.daily_scene.get('curRecord',{}).get('_id')!=expected:raise BackendError('SceneIdentityUnverified')
            self.capture_weekly()
            self.capture_record(0.4)
            trace('Stage',stage='daily-record-reentered')
            return self.resources
        except Exception:
            # Only an explicit refusal proves the old scene is still usable.
            if not rejected:
                self.selected = self.resources = None
                self.daily_scene = {}
            raise

    def read_resources(self, refresh=False):
        if not self.snapshot()["connected"] or self.selected is None:
            raise BackendError("SaveUnavailable")
        if refresh:
            if self.material_trial.status == 'entered':raise BackendError('OperationInProgress')
            # Native recovery0x431dc8 uses recordLeave/entry/enterScene on
            # the existing connector. Resource reads must not tear down a
            # healthy login and repeat gate/connector authentication.
            trace("Stage", stage="resource-same-connector")
            self.reenter_daily_phase()
            self.daily_tasks.uncertain = False
            if self.material_trial.status == 'uncertain':
                self.material_trial = self.material_trial.recovered()
            trace("Stage", stage="resource-readback")
        # Drain save-bound task and weekly counters. Wait briefly on non-refresh
        # reads only if everyWeekSetting has not yet arrived after scene entry.
        if self.resources is not None and self.daily_scene.get("curRecord"):
            wait = 0 if refresh else 0.6
            self.capture_weekly(wait)
            self.capture_record(0 if refresh else 0.2)
        return self.snapshot()

    def capture_record(self, wait=0.6, fields=('task',), *, wait_for_task_update=False):
        record = self.daily_scene.get("curRecord")
        observation = getattr(self.connection, "record_observation", None)
        if (observation is not None and observation.scene_generation == self.scene_generation
                and isinstance(record, dict)):
            if not getattr(self.connection, "supports_record_push", True):
                wait = 0
            # Ordinary reads need only a first snapshot. A bounty may still
            # show taskState=0 for a moment after the battle has finished.
            if (wait_for_task_update and wait > 0 and 'task' in fields and
                    observation.identity == record.get('_id')):
                observation.task_ready.wait(wait)
                wait = 0
            merged = observation.merge(record, wait, fields)
            self.daily_scene["curRecord"] = merged
            if self.resources is not None and merged is not record:
                self.resources["featureQuotas"] = feature_quotas(merged, self.daily_scene.get("user") or {})
        if self.resources is not None and isinstance(record, dict):
            settings = system_settings(self.daily_scene["curRecord"])
            self.resources.pop("receiveAlchemyMaterials", None)
            if settings is not None:
                self.resources["receiveAlchemyMaterials"] = settings['luoXuanNodrop'] == 0

    def capture_weekly(self, wait=1.2, *, target=2173):
        record = self.daily_scene["curRecord"]
        observation = getattr(self.connection, "west_observation", None)
        identity = record.get("_id")
        week = west_reward.beijing_week()
        if self.scene_week != week:
            self.confirmed_weekly_used.clear()
            record = dict(record, everyWeekSetting={}, weeklyConflict=False, _weeklyDefaults=frozenset())
        elif (observation is not None and observation.scene_generation == self.scene_generation
              and observation.identity == identity and observation.week == week):
            record = observation.merge(record, wait if getattr(self.connection, "supports_record_push", True) else 0,
                                       target=target)
        elif "_weeklyDefaults" in record:
            record = dict(record, _weeklyDefaults=frozenset())
        quota = jile_quota(record)
        floor = self.confirmed_weekly_used.get((identity, week, 2173), 0)
        if quota and quota["used"] < floor:
            ledger = dict(record["everyWeekSetting"])
            ledger.pop(f"{identity}_DungeonTreasure_2173", None)
            record = dict(record, everyWeekSetting=ledger, weeklyConflict=True)
            quota = None
        elif quota:
            record.pop("weeklyConflict", None)
            # A fresh scene must not turn an observed or confirmed use back
            # into five free claims, even if the next table omits the key.
            if quota["used"] > floor:
                self.confirmed_weekly_used[identity, week, 2173] = quota["used"]
        defaults = record.get("_weeklyDefaults")
        if defaults or record.get("weeklyConflict"):
            trace("WeeklyProjection", sceneGen=self.scene_generation,
                  sparse2173=isinstance(defaults, frozenset) and f"{identity}_DungeonTreasure_2173" in defaults,
                  sparse2127=isinstance(defaults, frozenset) and f"{identity}_DungeonTreasure_2127" in defaults,
                  weeklyConflict=bool(record.get("weeklyConflict")))
        self.daily_scene["curRecord"] = record
        if self.resources is not None:
            self.resources["featureQuotas"] = feature_quotas(record, self.daily_scene.get("user") or {})
            rows = self.resources.setdefault("quotas", [])
            rows[:] = [q for q in rows if q["id"] != 2173]
            if quota is not None:
                rows.append(quota)
        return quota

    def scene_request(self, route, body):
        """Project confirmed replies only while still on the same connection and save."""
        connection, rid, generation = self.connection, self.selected, self.scene_generation
        record = self.daily_scene.get("curRecord", {})
        identity = self.identities.get(rid)
        if not identity or record.get("_id") != identity:
            raise BackendError("SceneIdentityUnverified")
        treasure = route == "scene.copyHandler.getDungeonTreasure" and body.get("id") == 2173
        if treasure:
            quota = self.capture_weekly(0)
            if not quota or not quota["remaining"]:
                raise BackendError("ResourceUnverified")
        reply = connection.request(route, body)
        if (connection is not self.connection or rid != self.selected or generation != self.scene_generation or
                self.daily_scene.get("curRecord", {}).get("_id") != identity):
            raise BackendError("SceneIdentityUnverified")
        merge_balances(self.daily_scene, self.resources, reply)
        if isinstance(reply, dict) and type(reply.get("code")) is int and reply["code"] == 200:
            record = self.daily_scene["curRecord"]
            if treasure:
                key = f"{identity}_DungeonTreasure_2173"
                reported = west_reward.weekly_used(dict(_id=identity, everyWeekSetting=reply.get("everyWeekSetting")), 2173)
                used = max(quota["used"] + 1, reported or 0)
                self.confirmed_weekly_used[identity, self.scene_week, 2173] = used
                record["everyWeekSetting"][key] = used
                self.capture_weekly(0)
            # DailyTasks verifies all three weekend effects before updating this cache.
            if (route == "scene.playerHandler.rewardGiftByFree" and body.get("activeId") != 451
                    and isinstance(reply.get("buffs"), list)):
                record["buffs"] = reply["buffs"]
        return reply

    def verified_shop(self):
        return None if self.activity_windows is None else self.activity_windows.get("shop-offers",frozenset())

    def inventory_view(self):
        return self.inventory_actions.snapshot(self.selected, self.daily_scene["curRecord"],
                                               self.inventory_user(), self.verified_shop(),
                                               account_status=self.inventory_status(),
                                               standard_operations=self._standard_inventory_operations())

    def _inventory_flags(self):
        record = self.daily_scene.get("curRecord")
        if (self.selected is None or not isinstance(record, dict) or not record.get("_id") or
                record["_id"] != self.identities.get(self.selected)):
            return None
        flag = protection_flag(self.daily_scene.get("user", {}))
        return self.login_protection, self.scene_protection if flag is None else flag

    def inventory_status(self):
        flags = self._inventory_flags()
        if not flags or self.account is None or self.connection is None or not self.connection.connected:
            return "unknown"
        status = account_protection(*flags)
        if status == "unknown":
            # Static diagnostic labels only. Never log account fields, values or identifiers.
            trace("InventoryProjection", reason="UnavailableAccountField"
                  if flags[0] in (-1, None) else "InvalidSceneField")
        return status

    def _standard_inventory_operations(self):
        # V59.6: making, material synthesis and the regular shop have their
        # own checks. A protected account is not a challenge on those actions.
        # Never infer that scope from an anonymous bag or a new lock mid-run.
        flags = self._inventory_flags()
        if not flags or self.inventory_status() != "protected":
            return False
        login, scene = flags
        entry = self.entry_scene_protection
        if login in (2, "2"):
            return entry in (None, 2, "2") and scene in (None, 2, "2")
        return login is AUTH_OMITTED and entry in (2, "2") and scene in (2, "2")

    def inventory_user(self):
        # Keep point balances and other scene values separate from the account
        # decision. Never write a synthetic password value into the game state.
        flags = self._inventory_flags()
        if not flags:
            return {}
        values = [v for v in flags if v is not None and v is not AUTH_OMITTED]
        user = self.daily_scene.get("user", {})
        result = dict(user) if isinstance(user, dict) else {}
        if 2 in values:
            result["isPassword"] = 2
        elif values and all(type(v) is int and v in (0, 1) for v in values):
            result["isPassword"] = values[0]
        else:
            result.pop("isPassword", None)
        return result

    def execute_inventory_action(self, key, *, west=False):
        def result(status, inventory=None):
            return {"session": self.snapshot(), "status": status, "inventory": inventory}

        if self.material_trial.status == "uncertain":
            raise BackendError("OperationInProgress")
        if not self.snapshot()["connected"] or self.selected is None:
            raise BackendError("SaveUnavailable")
        record = self.daily_scene["curRecord"]
        scope = (self.selected, record.get("_id"))
        target = self.inventory_actions.take(key, self.selected, record)
        if target is None or isinstance(target, west_reward.Purchase) != west:
            return result("stale")
        try:
            self.reenter_daily_phase()
        except (BackendError, OSError, ValueError):
            return result("not-sent")
        if (self.selected, self.daily_scene["curRecord"].get("_id")) != scope:
            return result("stale")
        if west:
            self.capture_weekly()
        if isinstance(target, Exchange):
            self.capture_record(0.25, fields=("shopBuyNum",))
            verified = self.verified_shop()
            if (verified is None and target.goods == 2121) or (verified is not None and target.goods not in verified):
                return result("stale", self.inventory_view())
        status = self.inventory_status()
        if isinstance(target, (Craft, Exchange)) and (status == "protected") != self.inventory_actions.protected:
            return result("stale", self.inventory_view())
        if not still_available(target, self.daily_scene["curRecord"], self.inventory_user(),
                               account_status=status, standard_operations=self._standard_inventory_operations()):
            return result("stale", self.inventory_view())

        route, body = target.request()
        check_points = isinstance(target, (Exchange, Craft, Dismantle))
        # scene_request merges reported balances into the current scene.
        # Retain the scalar observed immediately before this one operation.
        if check_points:
            points_before = self.daily_scene["user"].get("gem", _WALLET_OMITTED)
        try:
            reply = self.scene_request(route, body)
        except (BackendError, OSError, ValueError):
            return result("uncertain")
        if not isinstance(reply, dict) or type(reply.get("code")) is not int:
            return result("uncertain")
        if reply["code"] != 200:
            return result("rejected")

        try:
            self.reenter_daily_phase()
            current = self.daily_scene["curRecord"]
            if (self.selected, current.get("_id")) != scope or not receipt_matches(target, reply, current):
                # A success code cannot resolve conflicting identities or balances.
                # Do not expose replacement action keys until a separate read.
                return result("accepted")
            if isinstance(target, west_reward.Purchase):
                self.capture_weekly()
                confirmed = target.confirmed(reply, self.daily_scene["curRecord"], self.daily_scene["user"])
                return result("completed" if confirmed else "accepted", self.inventory_view())
            if check_points and not _point_free_wallet_agrees(points_before, reply, self.daily_scene["user"]):
                # Accepted but unverified. Issue no fresh tickets or product
                # markers until a separate readback, and never repeat the action.
                return result("accepted")
            if isinstance(target, Craft):
                view = self.inventory_view()
                ok = mark_product(target, self.daily_scene["curRecord"], view, self.inventory_actions.targets)
                return result("completed" if ok else "accepted", view)
            if isinstance(target, Exchange):
                self.capture_record(0.25, fields=("shopBuyNum",))
                if not target.receipt_matches(reply):
                    return result("accepted")
            confirmed = change_observed(target, self.daily_scene["curRecord"])
            if not confirmed and not isinstance(target, Exchange):
                return result("accepted")
            return result("completed" if confirmed else "accepted", self.inventory_view())
        except (BackendError, OSError, ValueError):
            return result("accepted")

    def command(self, request):
        name = request.get("command")
        if self.daily_tasks.uncertain and name not in ('state','list','resources','daily-step','disconnect') and not(name=='select' and self.selected is None):
            raise BackendError('OperationInProgress')
        if self.material_trial.status in ('entered', 'uncertain'):
            # A repeat of the exact request can read its cached result only.
            replay = (name in ('material-begin', 'material-settle') and
                      (request.get('runId') == self.material_trial.run_id or
                       request.get('runId') in self.material_trial.completed))
            reselect = name == 'select' and self.selected is None and self.material_trial.status == 'uncertain'
            if not replay and not reselect and name not in ('state', 'list', 'resources', 'disconnect'):
                raise BackendError('OperationInProgress')
        if name == "connect":
            return self.connect(request)
        if name in ("list", "state"):
            return self.snapshot()
        if name == "refresh":
            return self.refresh()
        if name == "change-slot":
            return self.change_slot(request)
        if name == "select":
            return self.select(request.get("rid"))
        if name == "leave-save":
            if set(request) != {"id", "command", "rid"}:
                raise BackendError("InvalidRequest")
            return self.leave_save(request["rid"])
        if name == "resources":
            if type(request.get("refresh",False)) is not bool: raise BackendError("InvalidRequest")
            result=self.read_resources(request.get("refresh",False))
            if self.activity_windows is not None:
                from activity_calendar import public_calendar
                from material_trial import ACTIVITY_MAPS
                result=dict(result,routineCalendar=public_calendar(self.activity_windows,ACTIVITY_MAPS))
            return result
        if name == "alchemy":
            kind = request.get("operation")
            if kind not in ("practice", "free", "resume", "move", "finish") or set(request) - {"id", "command", "operation", "position"}:
                raise BackendError("InvalidRequest")
            if not self.snapshot()["connected"] or self.selected is None or self.material_trial.status == "uncertain":
                raise BackendError("SaveUnavailable")
            if kind in ("practice","free","resume"):
                from activity_calendar import blocked
                if self.activity_windows is not None and blocked(self.activity_windows,"alchemy"):
                    return alchemy.stopped("closed")
                self.reenter_daily_phase()
                if self.activity_windows is not None and blocked(self.activity_windows,"alchemy"):
                    return alchemy.stopped("closed")
                self.alchemy = alchemy.AlchemySession()
                self.inventory_actions = InventoryActions()
            record = self.daily_scene.get("curRecord", {})
            if record.get("_id") != self.identities.get(self.selected):
                raise BackendError("SceneIdentityUnverified")
            return self.alchemy.play(record, kind, request.get("position"), self.scene_request)
        if name == "inventory":
            if set(request) - {"id", "command"}:
                raise BackendError("InvalidRequest")
            self.stage = "inventory"
            self.reenter_daily_phase()
            self.capture_weekly()
            self.capture_record(0.25, fields=("shopBuyNum",))
            return {"session": self.snapshot(),
                    "inventory": self.inventory_view()}
        if name == "west-reward":
            key = request.get("actionKey")
            if (set(request) != {"id","command","actionKey","confirmedPoints"} or
                    type(request["confirmedPoints"]) is not int or request["confirmedPoints"] != 400 or
                    not isinstance(key,str) or not re.fullmatch(r"[0-9a-f]{32}", key)):
                raise BackendError("InvalidRequest")
            self.stage = name
            return self.execute_inventory_action(key, west=True)
        if name == "inventory-action":
            key = request.get("actionKey")
            if set(request) - {"id", "command", "actionKey"} or not isinstance(key, str) or not re.fullmatch(r"[0-9a-f]{32}", key):
                raise BackendError("InvalidRequest")
            self.stage = name
            return self.execute_inventory_action(key)
        if name == 'daily-step':
            if not self.snapshot()['connected'] or self.selected is None:raise BackendError('SaveUnavailable')
            self.stage = 'daily-step'
            fields = ('liveness',) if str(request.get('workflow')).startswith('liveness-') else ('task',)
            self.capture_record(fields=fields)
            result=self.daily_tasks.execute(request,self.scene_request,self)
            return {'session':self.snapshot(),'daily':result}
        if name == 'daily-prepare':
            if not self.snapshot()['connected'] or self.selected is None:raise BackendError('SaveUnavailable')
            self.stage='daily-prepare'
            self.capture_record()
            workflow=self.daily_tasks.prepare(request,self)
            return {'session':self.snapshot(),'workflow':workflow}
        if name in ('time-boat', 'events-status'):
            if set(request)-{'id','command'}:raise BackendError('InvalidRequest')
            if not self.snapshot()['connected'] or self.selected is None:raise BackendError('SaveUnavailable')
            from daily_runtime import Context, Condition, Uncertain, read_game_time
            from daily_operations import time_boat_status
            from daily_status import current_events, event_inventory
            ctx=Context(self)
            if not ctx.bound_record or ctx.bound_record!=self.identities.get(self.selected):
                raise BackendError('SceneIdentityUnverified')
            try:
                now=read_game_time(ctx)
                if name=='time-boat':
                    result=time_boat_status(ctx,now)
                else:
                    self.capture_weekly()
                    result={'events':current_events(ctx,now),'eventInventory':event_inventory(ctx,now)}
                ctx.validate()
            except (Condition,Uncertain,TimeoutError):
                raise BackendError('ResourceUnverified') from None
            return dict(result,session=self.snapshot())
        if name == 'wanted-overview':
            if set(request)-{'id','command'}:raise BackendError('InvalidRequest')
            if not self.snapshot()['connected'] or self.selected is None:raise BackendError('SaveUnavailable')
            self.read_resources(True)
            self.capture_record()
            from daily_quests import wanted_overview
            from daily_runtime import Context,Condition,Uncertain
            try:groups=wanted_overview(Context(self))
            except (Condition,Uncertain):raise BackendError('ResourceUnverified')
            return {'session':self.snapshot(),'wanted':groups}
        if name == 'daily-overview':
            if set(request)-{'id','command'}:raise BackendError('InvalidRequest')
            if not self.snapshot()['connected'] or self.selected is None:raise BackendError('SaveUnavailable')
            self.read_resources(True)
            self.capture_record()
            from daily_quests import overview,daily_quota
            from daily_runtime import Context,Condition
            try:rows=overview(Context(self))
            except Condition:raise BackendError('ResourceUnverified')
            return {'session':self.snapshot(),'quests':rows,'questQuota':daily_quota(Context(self))}
        if name == 'daily-pets':
            if set(request)-{'id','command'}:raise BackendError('InvalidRequest')
            if not self.snapshot()['connected'] or self.selected is None:raise BackendError('SaveUnavailable')
            self.read_resources(True)
            from daily_competition import pets,automatic_team
            from daily_runtime import Context,Condition
            self.capture_record(fields=('clientStore',))
            ctx=Context(self)
            try:rows=pets(ctx)
            except Condition:raise BackendError('ResourceUnverified')
            source,team=automatic_team(ctx.record,rows)
            return {'session':self.snapshot(),'pets':rows,'teamSource':source,'team':team}
        if name in ("material-begin","material-settle"):
            if not self.snapshot()["connected"] or self.selected is None:
                raise BackendError("SaveUnavailable")
            self.stage = name
            trace("Stage",stage=name)
            if name == "material-begin":
                if request.get("mapId") == 2173:
                    self.capture_weekly()
                elif request.get("mapId") == 2126:
                    self.capture_weekly(target=2127)
                record = self.daily_scene.get("curRecord", {})
                trial = self.material_trial.begin(request, self.scene_request, self.resources,
                    record=record, strict=True, activity_windows=self.activity_windows, login_clock=self.login_clock,
                    notice_send=getattr(self.connection, "notice", self.scene_request))
            else:
                trial = self.material_trial.settle(request.get("runId"), self.scene_request)
            trace("TrialResult",stage=trial['status'],reason=trial['error'] or 'None')
            # Include the same public session identity for the C# boundary check.
            return {"session":self.snapshot(),"trial":trial}
        if name == 'activity-resolve':
            if not self.snapshot()['connected'] or self.selected is None:raise BackendError('SaveUnavailable')
            mid=self.material_trial.resolve_activity(request,self.scene_request)
            return {'session':self.snapshot(),'mapId':mid}
        if name == "disconnect":
            return self.disconnect()
        raise BackendError("InvalidRequest")


def main():
    global trace
    if hasattr(sys.stdin, "reconfigure"):
        sys.stdin.reconfigure(encoding="utf-8")
        sys.stdout.reconfigure(encoding="utf-8", newline="\n")
    if len(sys.argv) == 2 and sys.argv[1] == "--probe":
        print(json.dumps(public_probe(), separators=(",", ":")))
        return
    trace = install_diagnostics()
    trace("WorkerStarted")
    session = OfficialGameSession()
    try:
        while True:
            line = sys.stdin.readline(65537)
            if not line:
                break
            ident = None
            request = None
            try:
                if len(line) > 65536 or not line.endswith("\n"):
                    break
                request = json.loads(line)
                if not isinstance(request, dict):
                    raise BackendError("InvalidRequest")
                ident = request.get("id")
                if type(ident) is not int or not 0 < ident <= 2147483647:
                    raise BackendError("InvalidRequest")
                result = session.command(request)
                reply = {"id": ident, "ok": True, "result": result, "error": None}
            except SessionHistoryFull:
                reply = {"id": ident, "ok": False, "result": None, "error": "SessionHistoryFull"}
            except BackendError as error:
                trace("CommandFailed", reason=str(error), stage=session.stage)
                reply = {"id": ident, "ok": False, "result": None, "error": str(error)}
            except (ValueError, TypeError, KeyError, OverflowError, OSError) as error:
                trace("CommandFailed", errorType=type(error).__name__, stage=session.stage)
                reply = {"id": ident, "ok": False, "result": None, "error": "ProtocolInvalid"}
            except Exception:
                reply = {"id": ident, "ok": False, "result": None, "error": "InternalError"}
            finally:
                if isinstance(request, dict):
                    request.clear()
            # Avoid retaining the request line containing the grant between commands.
            line = None
            output = compact(reply)
            if len(output) > 1_000_000:
                output = compact({"id": ident, "ok": False, "result": None, "error": "ResponseTooLarge"})
            sys.stdout.write(output.decode("utf-8") + "\n")
            sys.stdout.flush()
    finally:
        session.disconnect()


def public_probe():
    """Credential-free connectivity check. No UID, token, or RPC is sent."""
    connection = None
    try:
        client, server = load_schemas()
        connection = PomeloConnection(GATE_HOSTS[0], GATE_PORTS[0], client, server, gate=True)
        return {"pinMatched": True, "handshakeAccepted": True,
                "routeCount": len(connection.routes), "clientSchemaCount": len(connection.client.schemas),
                "serverSchemaCount": len(connection.server.schemas), "error": None}
    except BackendError as error:
        return {"pinMatched": False, "handshakeAccepted": False, "error": str(error)}
    except Exception:
        return {"pinMatched": False, "handshakeAccepted": False, "error": "ProtocolInvalid"}
    finally:
        if connection is not None:
            connection.close()


if __name__ == "__main__":
    main()


