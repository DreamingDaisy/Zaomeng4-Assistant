"""Bounded projections of dedicated GetRewardCmd receipts, never inventory deltas."""
from collections import Counter
import json
from pathlib import Path

from resource_projection import wire_uint

ITEM_NAMES = json.loads(Path(__file__).with_name('drop-item-names.json').read_text(encoding='utf-8'))['items']
CATEGORIES = ('items', 'give', 'resultItem', 'equips', 'fashions', 'feathers', 'addItems', 'addItem')
ENTITIES = ('equips', 'fashions', 'feathers')
# Known state objects are not grant categories. Flag unfamiliar structured
# secondary fields so new categories cannot silently turn into complete totals.
STATE_FIELDS = frozenset(('zhuXie', 'everyWeekSetting', 'yxSign', 'activeList', 'task', 'taskList',
                          'liveness', 'survivalInfo', 'curEliminate', 'composeSeed', 'user',
                          'curRecord', 'buffs', 'itemBag', 'itemsBag', 'equipsBag'))
UNPROJECTED = ('horse', 'shows', 'souls', 'add', 'reward', 'treasure', 'newItem',
               'newItems', 'newEquips', 'newFeatherInfo', 'newSouls', 'newPetCrystal')


def has_rewards(reply):
    return any(key in reply for key in CATEGORIES)


def _covered_details(rows, granted, *, stack=False):
    """GetRewardCmd.shows formats a message. newItem holds replacement stacks.
    Validate against this grant only, never add either to the confirmed counts.
    """
    if not isinstance(rows, list) or len(rows) > 10000:
        return False
    reported = Counter()
    for row in rows:
        if not isinstance(row, dict):
            return False
        identity = wire_uint(row.get('id'))
        quantity = wire_uint(row.get('count'))
        if not identity or not quantity or identity not in granted:
            return False
        reported[identity] += quantity
    return all((granted[key] <= amount if stack else granted[key] == amount)
               for key, amount in reported.items())


# GetRewardCmd 25812 builds progress text from shows. TaskRewardCmd 34237
# consumes items/equips separately from task state and currency deltas.
def review_grant(issues, trace, stage):
    """Only fixed classifications reach diagnostics. Never log keys or values."""
    if callable(trace):
        for reason in sorted(issues):
            trace('DailyGrantReview', stage=stage, reason=reason)
    if not issues:
        return None
    if 'missing-grant' in issues:
        return '回执未列出物品明细，无法确认物品数量。'
    if issues.intersection(('display-mismatch', 'stack-mismatch', 'alias-mismatch',
                            'singleton-mismatch', 'dice-mismatch', 'entity-conflict')):
        return '奖励记录与附带明细不一致，仅计入可核实的数量。'
    if 'task-state' in issues:
        return '附带的任务进度与本次交付未能对应，请核对奖励。'
    if issues.intersection(('other-category', 'unknown-structure')):
        return '回执含未识别的附加数据，仅统计已核实的奖励。'
    return '部分奖励条目无法识别或超过统计上限，请核对背包。'


def _task_state(value, task_id):
    rows = value if isinstance(value, list) else [value]
    return (len(rows) == 1 and isinstance(rows[0], dict) and task_id
            and wire_uint(rows[0].get('taskId')) == task_id)


def _review_extras(reply, projection, granted, task_id, issues):
    for key, value in reply.items():
        if key in CATEGORIES or key in STATE_FIELDS or value is None:
            continue
        if key == 'shows':
            if not _covered_details(value, granted):
                issues.add('display-mismatch')
        elif key == 'newItem' or (key == 'add' and projection in ('training', 'activity', 'task', 'client', 'dice', 'special')
                                  and isinstance(value, dict) and set(value) == {'newItem'}):
            stacks = value if key == 'newItem' else value['newItem']
            if stacks is not None and not _covered_details(stacks, granted, stack=True):
                issues.add('stack-mismatch')
        elif key == 'taskData' and projection == 'task' and value:
            if not _task_state(value, task_id):
                issues.add('task-state')
        elif key in UNPROJECTED and value:
            issues.add('other-category')
        elif isinstance(value, (list, dict)) and value:
            issues.add('unknown-structure')


def _category(reply, key, issues):
    rows = reply.get(key)
    if rows is None:
        return []
    if key in ('addItem', 'give', 'resultItem') and isinstance(rows, dict):
        rows = [rows]
    if not isinstance(rows, list) or len(rows) > 10000:
        issues.add('invalid-row')
        return []
    result = []
    for row in rows:
        item = row.get('item', row) if key in ('addItems', 'addItem') and isinstance(row, dict) else row
        if not isinstance(item, dict):
            issues.add('invalid-row')
            continue
        identity = wire_uint(item.get('id', item.get('itemId')))
        entity = item.get('entityId')
        count = item.get('count', item.get('itemNum', row.get('count', row.get('itemNum'))))
        if key in ENTITIES and (entity is not None or 'count' not in row):
            count = 1
        quantity = wire_uint(count, 10000)
        if (not identity or not quantity or
                entity is not None and (type(entity) not in (int, str) or not 0 < len(str(entity)) <= 128)):
            issues.add('invalid-row')
            continue
        result.append((identity, quantity, str(entity) if entity is not None else None))
    return result


def decode_rewards(reply, projection='reward', *, base=(), issues=None, task_id=None):
    """Project one receipt only. A missing list is unknown, an explicit [] is known."""
    if projection in ('liveness', 'buff'):
        return [], False
    if issues is None:
        issues = set()
    if not isinstance(reply, dict) or reply.get('code', 200) != 200:
        issues.add('invalid-envelope')
        return None, True
    if base is None:
        issues.add('base')
    totals = Counter({row['itemId']: row['quantity'] for row in base or ()})
    units = sum(totals.values())
    if projection == 'dice':
        # The dedicated item is authoritative. Other fields can describe
        # that same roll. Never add a second copy from a generic grant list.
        die = (wire_uint(reply.get('itemId')), wire_uint(reply.get('itemNum'), 10000))
        if not all(die):
            issues.add('invalid-row')
        else:
            totals[die[0]] += die[1]
            units += die[1]
    elif not any(reply.get(k) is not None for k in CATEGORIES):
        issues.add('missing-grant')
    granted = Counter()
    if projection == 'dice' and all(die):
        granted[die[0]] = die[1]
    seen_entities = {}
    previous = {}
    plural = []
    for key in CATEGORIES:
        rows = _category(reply, key, issues)
        if not rows:
            continue
        if key == 'addItems':
            plural = rows
        if key == 'addItem' and plural:
            # The singleton is an older fallback in GetRewardCmd. The generic
            # reader also supports independent, disjoint legacy reward fields.
            if len(rows) == 1 and rows[0] in plural:
                continue
            if projection != 'reward' or {i for i, _, _ in rows}.intersection(i for i, _, _ in plural):
                issues.add('singleton-mismatch')
                continue
        current = Counter()
        anonymous = set()
        for identity, quantity, entity in rows:
            if entity is not None:
                if entity in seen_entities:
                    if seen_entities[entity] != (identity, quantity):
                        issues.add('entity-conflict')
                    continue
                seen_entities[entity] = (identity, quantity)
            else:
                anonymous.add(identity)
            current[identity] += quantity
        for identity, quantity in current.items():
            if projection == 'dice':
                if (identity, quantity) != die:
                    issues.add('dice-mismatch')
                continue
            # Compare normalized per-item counts across aliases only. Repeated
            # rows *within* one list, independent entities and earlier phases
            # remain additive. A conflicting mirror cannot prove an extra grant.
            if key not in ENTITIES:
                earlier, unnamed = previous.get(identity, (0, False))
                if earlier and (unnamed or identity in anonymous):
                    if earlier != quantity:
                        issues.add('alias-mismatch')
                    continue
                previous[identity] = earlier + quantity, identity in anonymous
            if units + quantity > 10000 or (identity not in totals and len(totals) >= 128):
                issues.add('limit')
                continue
            totals[identity] += quantity
            granted[identity] += quantity
            units += quantity
    _review_extras(reply, projection, granted, task_id, issues)
    if not totals and issues:
        return None, True
    return [dict(itemId=i, name=ITEM_NAMES.get(str(i), f'未识别物品（{i}）'), quantity=n)
            for i, n in totals.items()], bool(issues)
