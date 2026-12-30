"""Regenerate Phase A catalogs from a local official cg1_*.swf archive."""
import hashlib
import json
from pathlib import Path
import sys
from xml.etree import ElementTree

BACKEND = Path(__file__).resolve().parents[1] / 'backend'
sys.path.insert(0, str(BACKEND))
from official_client_version import config_entries


def compact(data):
    return json.dumps(data, ensure_ascii=False, separators=(',', ':')) + '\n'


def build(source):
    digest = hashlib.sha256(source).hexdigest()
    tables = {}
    for name, xml in config_entries(source):
        if name in (b'Prop.xml', b'Equipment.xml', b'Dungeon.xml', b'DungeonTreasure.xml', b'ToolTopIcon.xml', b'TimeRepeat.xml'):
            rows = ElementTree.fromstring(xml)
            tables[name] = {int(row.findtext('id')): row for row in rows}
            if len(rows) != len(tables[name]):
                raise ValueError(f'Duplicate id in {name}')

    path = BACKEND / 'drop-item-names.json'
    catalog = json.loads(path.read_text(encoding='utf-8'))
    items = catalog['items']
    for table in (b'Prop.xml', b'Equipment.xml'):
        before = len(items)
        for key, row in tables[table].items():
            if table == b'Equipment.xml' and items.get(str(key),'').startswith('声·幻响') and (
                    row.findtext('name') or '').startswith('欲·幻响'):
                items[str(key)] = row.findtext('name')
            if str(key) not in items:
                name = row.findtext('name')
                if not name:
                    raise ValueError(f'Missing item name {key}')
                items[str(key)] = name
        print(table.decode(), len(items)-before, 'added')
    catalog['items'] = dict(sorted(items.items(), key=lambda pair: int(pair[0])))
    catalog['syncSha256'] = digest

    def gate(row):
        previous = int(row.findtext('openDungeonId'))
        return dict(name=row.findtext('content') or row.findtext('name'),
                    needLevel=max(0, int(row.findtext('roleLevel'))),
                    prevIds=[previous] if previous > 0 else [],
                    itemBagLimit=int(row.findtext('emptyBagNum', '0')), consumePower=0)

    icons = {'secret-shop':108, 'spiral':204, 'arena':205, 'xukong':209,
             'rohan':222, 'pet-arena':224, 'theme':237, 'wanted':271}
    features = {key: gate(tables[b'ToolTopIcon.xml'][icon]) for key, icon in icons.items()}
    features['wanted-shenyu'] = dict(name='神域悬赏', needLevel=0, prevIds=[9001], itemBagLimit=0, consumePower=0)
    gates = {1006: features['arena'], 6001: features['rohan'], 6026: features['xukong']}
    for key in ('spiral', 'rohan', 'theme'):
        for row in json.loads((BACKEND / f'{key}-execution-maps.json').read_text(encoding='utf-8')):
            gates[row['mapId']] = features[key]
    gates.update({mid: gate(row) for mid, row in tables[b'DungeonTreasure.xml'].items()})
    # ToolTopIcon unlocks cover all rooms of each entrance, including daily variants.
    icon_maps = {
        203: (2001, 2004, 2005, 2006, 2026, 2028, 2031, 2032, 2044, 2045, 2047, 2048, 2132, 2133, 2134),
        208: (6021, 6022, 6023, 6024, 6025),
        210: (2024, 2025, 2036, 2037, 2038, 2043, 2049),
        267: (2146, 2147, 2150, 2155, 2158, 2160, 2162, 2163, 2167, 2168),
    }
    for icon, ids in icon_maps.items():
        rule = gate(tables[b'ToolTopIcon.xml'][icon])
        if not rule['prevIds'] or gates.keys() & set(ids):
            raise ValueError(f'Missing or overlapping icon gate {icon}')
        gates.update(dict.fromkeys(ids, rule))
    repeat_levels = {}
    for row in tables[b'TimeRepeat.xml'].values():
        if row.findtext('type') == '1':
            level = int(row.findtext('level'))
            for mid in map(int, row.findtext('dungeonId').split(';')):
                repeat_levels[mid] = max(level, repeat_levels.get(mid, 0))
    # Mediator-specific minimums (V59.6 ABC 36458 and 38430).
    slots = {1014: 5, 2052: 4}
    maps = {}
    for mid, row in sorted(tables[b'Dungeon.xml'].items()):
        extra = gates.get(mid, {})
        previous = {int(v) for v in row.findtext('prevId').split(';') if int(v) > 0}
        maps[mid] = dict(name=row.findtext('name'),
                         needLevel=max(int(row.findtext('needLevel')), extra.get('needLevel', 0),
                                       repeat_levels.get(mid, 0)),
                         prevIds=sorted(previous.union(extra.get('prevIds', []))),
                         itemBagLimit=max(int(row.findtext('itemBagLimit')), slots.get(mid, 0),
                                          extra.get('itemBagLimit', 0)),
                         consumePower=max(0, int(row.findtext('consumePower'))),
                         completeTimeMs=max(0, int(row.findtext('completeTime') or 0)),
                         hasCheatScore=row.findtext('cheatScore') == '1')
    if (gates.keys() | repeat_levels.keys()) - maps.keys() or not all(rule['name'] for rule in maps.values()):
        raise ValueError('Incomplete dungeon catalog')
    data = dict(sourceSha256=digest, maps=maps, features=features)
    (BACKEND / 'dungeon-eligibility.json').write_text(compact(data), encoding='utf-8', newline='\n')
    path.write_text(compact(catalog), encoding='utf-8', newline='\n')
    print(len(maps), 'maps,', len(items), 'item names')


if __name__ == '__main__':
    build(Path(sys.argv[1]).read_bytes())
