"""Local-only entry checks shared by dungeon and daily workflows."""
import json
from pathlib import Path

from resource_projection import free_item_slots, passed_map_ids, player_level, wire_uint

_DATA = json.loads(Path(__file__).with_name('dungeon-eligibility.json').read_text(encoding='utf-8'))
MAPS = {int(key): value for key, value in _DATA['maps'].items()}
FEATURES = _DATA['features']


def _check(rule, level, passed, free):
    if level is not None and level < rule['needLevel']:
        return False, 'LevelNotMet', f"需 Lv.{rule['needLevel']}，当前 Lv.{level}。"
    if passed is not None:
        for mid in rule['prevIds']:
            if mid not in passed:
                name = MAPS.get(mid, {}).get('name', str(mid))
                return False, 'PrerequisiteNotMet', f'未解锁：需先通关「{name}」'
    if free is not None and free < rule['itemBagLimit']:
        return False, 'BagSpaceInsufficient', f"物品背包需 {rule['itemBagLimit']} 个空位，当前剩余 {free} 个。"
    return True, None, None


def check_map_eligibility(record, map_id, *, bag_free=None, strict=False):
    rule = MAPS.get(map_id)
    if rule is None:
        return False, 'ResourceUnverified', '未找到关卡开放条件。'
    free = free_item_slots(record) if bag_free is None else wire_uint(bag_free, 2048)
    if strict and ((rule['needLevel'] and player_level(record) is None) or
                   (rule['prevIds'] and passed_map_ids(record) is None)):
        return False, 'ResourceUnverified', '未能核实角色等级或前置通关记录。'
    if rule['itemBagLimit'] and free is None and (strict or any(k in record for k in ('itemsBag', 'itemBag', 'bagNum'))):
        return False, 'ResourceUnverified', '未能核实物品背包空位。'
    return _check(rule, player_level(record), prerequisite_ids(record), free)


def prerequisite_ids(record):
    # Missing history is optional. A malformed supplied history proves no clears.
    if 'copyHistory' not in record:
        return None
    return passed_map_ids(record) or set()


def check_projected_map(resources, map_id):
    # Older callers supply quota-only readbacks. Live sessions always pass
    # the bound record directly, including an empty history on a new save.
    level = wire_uint(resources.get('playerLevel'), 10000)
    passed = resources.get('passedMapIds') if level is not None else None
    return _check(MAPS[map_id], level, passed, wire_uint(resources.get('freeItemSlots'), 2048))


def check_feature_eligibility(record, key):
    return _check(FEATURES[key], player_level(record), prerequisite_ids(record), None)
