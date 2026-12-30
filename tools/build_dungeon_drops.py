"""Regenerate the offline route previews: py -3.13 tools/build_dungeon_drops.py cg1_*.swf"""
import hashlib
import json
from pathlib import Path
import re
import sys
from xml.etree import ElementTree

ROOT = Path(__file__).resolve().parents[1]
BACKEND = ROOT / 'backend'
sys.path.insert(0, str(BACKEND))
from official_client_version import config_entries


def read(name):
    return json.loads((BACKEND / f'{name}.json').read_text(encoding='utf-8'))


def build(source):
    wanted = {'Dungeon', 'Monster', 'DungeonThemeList', 'Reward', 'MagicweaponItemDrop',
              'PetEquipDrop', 'DungeonTreasure', 'Sweep'}
    tables = {}
    for filename, xml in config_entries(source):
        name = filename.decode().removesuffix('.xml')
        if name in wanted:
            tables[name] = {int(r.findtext('id')): r for r in ElementTree.fromstring(xml)}
    rooms = tables['Dungeon']
    items = read('drop-item-names')['items']
    maps, controls = {}, {}

    def names(ids):
        return [items[key].strip() for key in ids.split(';')]

    def shown(mid):
        return names(rooms[mid].findtext('showItemId'))

    def reward(rid):
        return names(tables['Reward'][int(rid)].findtext('itemId'))

    def boss(mid):
        # Some boss IDs point to a controller, a loot dummy or an unrelated mirror.
        monsters = rooms[mid].findtext('monsterID').split(';')
        if mid in (310, 502, 508, 514, 9011, 90008):
            ids = monsters[:2]
        elif mid in (430, 9003, 2008, 2009, 2010, 2011, 2012, 2023, 2025, 2049,
                     2036, 2037, 2038, 2043):
            ids = monsters[:1]
        else:
            ids = [rooms[mid].findtext('bossId')]
        return '、'.join(tables['Monster'][int(i)].findtext('name').strip()
                         for i in ids if i != '-1').replace('善、湿婆·恶', '善/恶').replace('善、镜湿婆·恶', '善/恶')

    def preview(drops, enemy='', note=''):
        if not drops or not all(drops):
            raise ValueError(f'Empty preview: {drops}')
        return dict(items=list(dict.fromkeys(drops)), bossName=enemy, note=note)

    def clean_boss_room(stage_name, room_name):
        stem = re.sub(r'[-_]BOSS$', '', room_name.strip(), flags=re.IGNORECASE)
        if '二阶段' in stem:
            return f'自动续打「{stem}」'
        if stem == stage_name.strip():
            return '自动续打 Boss 房'
        return f'自动续打「{stem}」Boss 房'

    continuations = {r['previousMap']: r['mapId'] for r in read('mainline-continuations')}
    mainline = {row['mapId'] for row in read('mainline-execution-maps')}
    for mid in sorted(mainline):
        room = rooms[mid]
        drops = [s.strip() for s in re.split('[、,，]', room.findtext('dropName'))]
        note = ''
        if mid in continuations:
            end = continuations[mid]
            note = clean_boss_room(room.findtext('name'), rooms[end].findtext('name'))
        maps[mid] = preview(drops, room.findtext('bossName').strip(), note)

    for route in read('nightmare-execution-maps'):
        if route['continuation']:
            continue
        mid, end = route['mapId'], route['phases'][-1]
        drops = shown(mid)
        # V59.6 lists seven armour recipes or fourteen weapons (both arts).
        books = [s for s in drops if s.endswith('制作书')]
        if len(books) > 1:
            kind = {7: '防具', 14: '武器'}[len(books)]
            prefix, = {s[:2] for s in books}
            drops = [f'各职业{prefix}{kind}制作书'] + [s for s in drops if s not in books]
        note = ''
        if end >= 10000:
            stem = re.sub(r'[-_]BOSS$', '', rooms[end].findtext('name').strip(), flags=re.IGNORECASE)
            note = f'当前路线自动续打「{stem}」Boss 房'
        maps[mid] = preview(drops, boss(end), note)

    for route in read('mythic-execution-evidence')['entries']:
        mid, end = route['mapId'], route['phases'][-1]
        drops = shown(mid)
        if mid == 9014:
            # 9016 repeats 9015's display list. Filter the entrance pool by the
            # actual selector, just as 9009 uses its own pool rather than 9011's.
            target = {9015: ('莲刺', '魂锥'), 9016: ('莲蕊', '魂环')}[end]
            drops = [s for s in drops if s.endswith(('玄晶', *target))]
            controls[route['controlId']] = preview(drops, boss(end))
        else:
            enemy = boss(end)
            if mid in (9002, 9007):
                enemy = boss(mid) + '、' + enemy
            maps[mid] = preview(drops, enemy)

    for mid in (2008, 2009, 2010, 2011, 2012, 2023):
        maps[mid] = preview(shown(mid), boss(mid))
    for row in tables['DungeonThemeList'].values():
        for mid, rid in zip(row.findtext('dungeon').split(';'), row.findtext('rewardId').split(';'), strict=True):
            maps[int(mid)] = preview(reward(rid))
    for row in tables['MagicweaponItemDrop'].values():
        maps[int(row.findtext('dungeonId'))] = preview(names(row.findtext('itemId')), row.findtext('name'))
    for row in tables['PetEquipDrop'].values():
        mid = int(row.findtext('dungeonId'))
        maps[mid] = preview(names(row.findtext('itemId')) + ['宠装材料'], boss(mid))
    maps[7001] = preview(['宠物训练值', '训练奖励'])

    # Where no item list is published, label reward categories, not quantities or odds.
    for row in read('companion-execution-entrances'):
        if row['kind'] == 'mount':
            mid = row['phases'][0]
            region = ('悲鸣冰川' if mid <= 2044 else '枯焰流沙' if mid <= 2100 else
                      '迷雾沼泽' if mid <= 2108 else '丰花原野')
            maps[mid] = preview([region + '坐骑装备', '骑装强化材料', '骑装洗炼材料'], boss(row['phases'][-1]))
    for row in read('guardian-ancient-forest-entrances'):
        mid, end = row['phases'][0], row['phases'][-1]
        if row['kind'] == 'ancient':
            altar = rooms[mid].findtext('name')[:2]
            maps[mid] = preview([altar + '精血', altar + '真血', '坐骑与装备材料'], boss(mid))
        elif mid == 2024:
            controls[row['controlId']] = preview(['神兽灵鱼', '进化材料'], boss(end))
    for mid in (2025, 2049):
        maps[mid] = preview(['水之石碎片' if mid == 2025 else '火之石碎片'], boss(mid))
    # The game's three sweep cards name different guardian bosses and items.
    # These are display lists, not quantities, eligibility or evidence of a grant.
    for mid in (2034, 2054, 2067):
        entry = tables['Sweep'][mid]
        if entry.findtext('type') != '3' or entry.findtext('isHide') != '0':
            raise ValueError(f'Guardian sweep card changed: {mid}')
        maps[mid] = preview(names(entry.findtext('showItem')), entry.findtext('name'),
                            '参考游戏展示的主要掉落，实际数量以结算为准。')
    for end in (2127, 2173):
        treasure = tables['DungeonTreasure'][end]
        mid = int(treasure.findtext('dungeonId'))
        maps[mid] = preview(reward(treasure.findtext('rewardId')),
                            rooms[end].findtext('name') if end == 2127 else boss(mid),
                            '展示的是两仪祖巫每周奖励。当前路线只结算城西主关，不自动领取周宝箱。' if end == 2127 else '')

    # Each arhat has one seal per playable tier, in grade order.
    for row in read('rohan-execution-maps'):
        mid = row['mapId']
        arhat = rooms[mid].findtext('name')[:2]
        seals = [arhat + grade + '印' for grade in '法佛圣梵禅净' if arhat + grade + '印' in items.values()]
        tier = (mid - 6000) // 100
        maps[mid] = preview([seals[tier]], f'{arhat}罗汉 · {tier + 1}阶')

    for route in read('special-farming-entrances'):
        base = next(mid for mid in route['phases'] if mid in mainline)
        materials = [s for s in maps[base]['items'] if not s.endswith('制作书')]
        series = maps[base]['items'][-1][:2]
        weapon = route['kind'] == 'secondArt'
        target = series + ('第二心法武器制作书' if weapon else '材料')
        enemy = boss(route['phases'][-1]) if weapon and base >= 48 else ''
        controls[route['controlId']] = preview([target, *materials], enemy)

    # Retired activities can still appear in saved plans. Their pools rotate.
    for row in read('activity-execution-maps'):
        mid = row['mapId']
        if mid not in maps:
            maps[mid] = preview([row['name'] + '活动奖励'], note='奖励随活动档期调整。')
    maps[-1] = preview(['蟠桃盛会活动奖励'], note='奖励随当期事件关卡调整。')
    maps[1014] = preview(['圣诞活动道具', '礼盒材料'])
    maps[0] = preview(['净化魔气进度奖励'], note='挑战期已结束。')

    # Keep room and sweep pools distinct, including repetitions and empty
    # waves. Do not turn the pool count into a guaranteed amount of loot.
    def mount_pools(table, ids):
        return {mid: tables[table][mid].findtext('dropId') for mid in ids if mid in tables[table]}

    data = dict(sourceSha256=hashlib.sha256(source).hexdigest(),
                mountRooms=mount_pools('Dungeon', [2044,2045,2047,2048,2134,*range(2095,2110,2),*range(2128,2132)]),
                mountSweeps=mount_pools('Sweep', [2044,*range(2094,2109,2)]),
                maps=dict(sorted(maps.items())), controls=dict(sorted(controls.items())))
    path = ROOT / 'src/DreamAssistant.Core/Data/dungeon-drops.json'
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2) + '\n', encoding='utf-8', newline='\n')
    print(len(maps), 'maps,', len(controls), 'route overrides')


if __name__ == '__main__':
    build(Path(sys.argv[1]).read_bytes())
