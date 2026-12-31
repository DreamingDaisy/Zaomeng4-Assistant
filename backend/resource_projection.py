"""Allowlisted resource projection. Never retains an entire scene or identity."""
import json
import math
from pathlib import Path

RULES = json.loads((Path(__file__).parent / 'resource-rules.json').read_text(encoding='utf-8'))
MAX_EXACT = 9007199254740991

def number(value):
    if type(value) not in (int,float) or not 0 <= value <= MAX_EXACT:
        return None
    if type(value) is float and not value.is_integer(): return None
    return int(value)

def wire_uint(value, maximum=4294967295):
    """Bounded unsigned VoBasic field. Keep balances and request validation strict."""
    if isinstance(value, str) and 0 < len(value) <= len(str(maximum)) and value.isascii() and value.isdecimal():
        value = int(value)
    parsed = number(value)
    return parsed if parsed is not None and parsed <= maximum else None


def player_level(record):
    player = record.get('p1')
    return wire_uint(player.get('level'), 10000) if isinstance(player, dict) else None


def passed_map_ids(record):
    history = record.get('copyHistory')
    if not isinstance(history, list):
        return None
    # The Shenyu bounty tab tests level 9001.passNum. LevelModelManager
    # assigns it from copyHistory.num, including an explicit zero. Keep
    # passNum-only snapshots and other maps' existing compatibility rule.
    return {mid for row in history if isinstance(row, dict)
            and (mid := wire_uint(row.get('id'), 2147483647)) is not None
            and (wire_uint(row.get('num')) or
                 ((mid != 9001 or 'num' not in row) and wire_uint(row.get('passNum'))))}


def free_item_slots(record):
    # BagVO counts occupied rows, never units in stacks. Also accept the
    # singular itemBag/bagNum representation of the same capacity.
    bag = record.get('itemsBag', record.get('itemBag'))
    capacity = record.get('bagNum')
    if isinstance(bag, dict):
        capacity = bag.get('itemCount', bag.get('bagNum', capacity))
        rows = bag.get('items', [] if 'itemCount' in bag else None)
    else:
        rows = bag
    capacity = wire_uint(capacity, 2048)
    if capacity is None or not isinstance(rows, (dict, list)) or len(rows) > 2048:
        return None
    return max(0, capacity - len(rows))


def dice_stock(record):
    """Estimate only. The worker still re-reads the bag before spending."""
    from inventory_projection import bag_rows, uint
    from daily_conditions import DIE_ID
    rows = bag_rows(record.get('itemsBag'))
    if rows is None:
        return None
    total = 0
    for row in rows:
        if not isinstance(row, dict) or not (item := uint(row.get('id'))) or not (count := uint(row.get('count'))):
            return None
        if item == DIE_ID:
            total += count
    return total if total <= 2147483647 else None


def history_counts(history):
    if not isinstance(history, list) or len(history) > 10000:
        return None
    ledger = {}
    for row in history:
        if not isinstance(row, dict):
            return None
        mid, count = wire_uint(row.get('id')), wire_uint(row.get('num'))
        if mid is None or count is None or mid in ledger:
            return None
        ledger[mid] = count
    return ledger


def merge_balances(scene, resources, reply):
    """Only absolute totals from the bound save. Keep the full snapshot's age."""
    if not isinstance(reply, dict) or type(reply.get('code')) is not int or reply['code'] != 200:
        return
    record, user = scene.get('curRecord'), scene.get('user')
    values = (resources or {}).get('values')
    if not isinstance(record, dict):
        return
    add = reply.get('add')
    spirit = add.get('totalSpirit') if isinstance(add, dict) else None
    if spirit is None:
        spirit = reply.get('totalSpirit', reply.get('spirit'))
    for target, field, key, raw in ((record, 'spirit', 'souls', spirit),
                                    (record, 'collectPower', 'stamina', reply.get('collectPower')),
                                    (user, 'gem', 'points', reply.get('gem'))):
        if field == 'collectPower' and type(raw) is float and 0 <= raw <= MAX_EXACT:
            raw = int(raw)
        value = number(raw)
        if value is not None and isinstance(target, dict):
            target[field] = value
            if isinstance(values, dict):
                values[key] = value


JILE_LIMIT = 5


def weekly_used(record, mid=2127):
    identity = record.get("_id")
    if not isinstance(identity, str) or not identity:
        return None
    key = f"{identity}_DungeonTreasure_{mid}"
    ledger = record.get("everyWeekSetting")
    if not isinstance(ledger, dict):
        return None
    return wire_uint(ledger.get(key)) if mid == 2173 else number(ledger.get(key))


def free_weekly_used(record, mid):
    """Read a free allowance, never a paid purchase/credit confirmation."""
    identity = record.get("_id")
    ledger = record.get("everyWeekSetting")
    if not isinstance(ledger, dict) or not isinstance(identity, str) or not identity or mid not in (2127, 2173):
        return None
    key = f"{identity}_DungeonTreasure_{mid}"
    if key in ledger:
        return wire_uint(ledger[key])
    # EveryWeekManager.getDtNum reads a missing member of the weekly
    # snapshot as zero. Only WeeklyObservation can supply this in-memory
    # evidence. A missing table or a bare scene placeholder proves nothing.
    defaults = record.get("_weeklyDefaults")
    if isinstance(defaults, frozenset) and key in defaults and not (mid == 2173 and record.get("weeklyConflict")):
        return 0
    return None


def jile_quota(record):
    used = free_weekly_used(record, 2173)
    if used is None:
        return None
    return dict(id=2173, name="极乐试炼", family="当期活动", period="weekly", poolId="quota:2173",
                limit=JILE_LIMIT, used=used, remaining=max(0, JILE_LIMIT-used), usageRecorded=True)


def daily_quest_limit(level, vip):
    if level is None or vip is None:
        return None
    return (5 if level >= 80 else 4) + (0, 0, 0, 0, 1, 1, 1, 2, 2)[vip]


def feature_quotas(record, user):
    result = {}

    def add(key, raw, limit, period='daily'):
        used = wire_uint(raw, 10000)
        if used is not None and limit is not None:
            result[key] = dict(used=used, limit=limit, remaining=max(0, limit-used), period=period)

    # These two fields count DOWN. A value above the free cap cannot
    # distinguish purchased attempts from unused free challenges.
    for key, field in (('arena', 'arenaChallengeNum'), ('pet-arena', 'petArenaChallengeNum')):
        remaining = wire_uint(record.get(field, user.get(field)), 10)
        if remaining is not None:
            add(key, 10-remaining, 10)
    add('union-buff', user.get('unionBuffDayNum', record.get('unionBuffDayNum')), 1)
    task = record.get('task', record)
    vip = wire_uint(user.get('vipLevel', record.get('vipLevel')), 8)
    if isinstance(task, dict):
        add('daily-quest', task.get('dailyTasksNum', record.get('dailyTasksNum')),
            daily_quest_limit(player_level(record), vip))
    add('west-reward', free_weekly_used(record, 2127), 1, 'weekly')
    challenge = record.get('zhuXie')
    if isinstance(challenge, dict):
        add('zhu-xie', challenge.get('cur'), 8, 'progress')
    return result


def project_resources(scene, rid, observed_at):
    record = scene.get('curRecord') if isinstance(scene,dict) else None
    user = scene.get('user') if isinstance(scene,dict) else None
    record = record if isinstance(record,dict) else {}
    user = user if isinstance(user,dict) else {}
    values={}
    # Public StartGameCmd25042 -> ZhuXProxy6680: curRecord.zhuXie.
    challenge=record.get('zhuXie')
    progress=wire_uint(challenge.get('cur')) if isinstance(challenge,dict) else None
    if progress is not None:values['zhu-xie-current']=progress
    for key,raw in [('souls',record.get('spirit')),('stamina',record.get('collectPower')),('points',user.get('gem'))]:
        # The original hard-copy UI displays collectPower with convert_i.
        if key=='stamina' and type(raw) is float and math.isfinite(raw) and 0 <= raw <= MAX_EXACT: raw=int(raw)
        value=number(raw)
        if value is not None: values[key]=value
    # Sweep energy is a separate VIP-dependent allowance, not collectPower.
    used=number(record.get('sweepEnergy'))
    vip=number(user.get('vipLevel'))
    maximum=RULES['vipSweepMaximum'].get(str(vip)) if vip is not None else None
    if used is not None and maximum is not None:
        values['sweep-stamina']=max(0,maximum-used)
    quotas=[]
    ledger=history_counts(record.get('copyHistory'))
    if ledger is not None:
        rules_by_id={r['id']:r for r in RULES['quotas']}
        for rule in RULES['quotas']:
            # Internal continuation maps and unverified high-limit configuration
            # are not independent daily allowances. Never call 999 "unlimited".
            if rule.get('displayQuota',True) is False or rule['limit']==999: continue
            members=rule['sharedIds'] or [rule['id']]
            if any(mid not in rules_by_id for mid in members): continue
            used=sum(ledger.get(mid,0) for mid in members)
            quotas.append({'id':rule['id'],'name':rule['name'],'family':rule['family'],
                'remaining':max(0,rule['limit']-used),'used':used,'limit':rule['limit'],
                'period':rule['period'],'poolId':'quota:'+','.join(str(i) for i in sorted(set(members))),
                'usageRecorded':any(mid in ledger for mid in members)})
    treasure = jile_quota(record)
    if treasure is not None:
        quotas.append(treasure)
    result = dict(rid=rid, observedAt=observed_at, values=values, quotas=quotas,
                  featureQuotas=feature_quotas(record, user))
    passed = passed_map_ids(record)
    if passed is not None:
        result['passedMapIds'] = sorted(passed)
    for key, value in (('playerLevel', player_level(record)), ('freeItemSlots', free_item_slots(record)),
                       ('diceStock', dice_stock(record))):
        if value is not None:
            result[key] = value
    return result
