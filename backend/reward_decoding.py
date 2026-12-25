"""Bounded projections of dedicated GetRewardCmd receipts, never inventory deltas."""
from collections import Counter
import json
from pathlib import Path

from resource_projection import wire_uint

ITEM_NAMES = json.loads(Path(__file__).with_name('drop-item-names.json').read_text(encoding='utf-8'))['items']
CATEGORIES = ('items', 'give', 'resultItem', 'equips', 'fashions', 'feathers', 'addItems', 'addItem')
# updateSaveData and ZhuXie alias the same grant to items.
ALIASES = ('items', 'give', 'resultItem')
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


def decode_rewards(reply, projection='reward', *, base=()):
    """Return (confirmed subtotal or None, incomplete). An explicit [] is known."""
    if projection in ('liveness', 'buff'):
        return [], False
    if not isinstance(reply, dict) or reply.get('code', 200) != 200:
        return None, True
    if projection == 'dice':
        reply = dict(reply, items=[dict(id=reply.get('itemId'), count=reply.get('itemNum'))])
    totals = Counter({row['itemId']: row['quantity'] for row in base or ()})
    units = sum(totals.values())
    incomplete = base is None or not has_rewards(reply) or any(reply.get(k) for k in UNPROJECTED)
    incomplete |= any(key not in CATEGORIES and key not in STATE_FIELDS and
                      isinstance(value, (list, dict)) and bool(value) for key, value in reply.items())
    seen = {}
    aliases = []
    for category in CATEGORIES:
        if category not in reply:
            continue
        rows = reply[category]
        if category in ('addItem', 'give', 'resultItem') and isinstance(rows, dict):
            rows = [rows]
        if not isinstance(rows, list) or len(rows) > 10000:
            incomplete = True
            continue
        if category in ALIASES:
            if rows in aliases:
                continue
            aliases.append(rows)
        for row in rows:
            if not isinstance(row, dict):
                incomplete = True
                continue
            item = row.get('item', row) if category in ('addItems', 'addItem') else row
            if not isinstance(item, dict):
                incomplete = True
                continue
            identity = wire_uint(item.get('id', item.get('itemId')))
            entity = item.get('entityId')
            count = row.get('count', row.get('itemNum', item.get('count', item.get('itemNum'))))
            if category in ENTITIES and (entity is not None or 'count' not in row):
                count = 1
            quantity = wire_uint(count, 10000)
            if not identity or not quantity:
                incomplete = True
                continue
            if entity is not None:
                if type(entity) not in (int, str) or not 0 < len(str(entity)) <= 128:
                    incomplete = True
                    continue
                key = str(entity)
                if key in seen:
                    incomplete |= seen[key] != (identity, quantity)
                    continue
                seen[key] = (identity, quantity)
            if units + quantity > 10000 or (identity not in totals and len(totals) >= 128):
                incomplete = True
                continue
            totals[identity] += quantity
            units += quantity
    if not totals and incomplete:
        return None, True
    return [dict(itemId=i, name=ITEM_NAMES.get(str(i), f'未识别物品（{i}）'), quantity=n)
            for i, n in totals.items()], incomplete
