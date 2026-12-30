"""Windows from the official web client's Activity.xml and ToolTopIcon.xml."""
import json
import time
from resource_projection import wire_uint
from datetime import date, datetime, timedelta, timezone
from xml.etree import ElementTree as ET

CHINA = timezone(timedelta(hours=8))
# Match the entry title before following an activity id. Seasonal ids can change.
ICONS = {
    'sailing': ('btn_hhxb', '航海寻宝'),
    'maze': ('btn_mg', '迷宫寻宝'),
    'fishing': ('fishingPlay', '钓鱼'),
    'fish-notes': ('fishing', '垂钓小记'),
    'yuanxiao': ('yuanXiao', '元宵猜灯谜'),
    'eliminate': ('threeHit', '神马大作战'),
    'dragon-boat': ('btn_slz', '赛龙舟'),
}

SEASONAL = frozenset({'alchemy','compose-seed','spring-ladder','summer-ladder','summer-points','red-packet','moon-cake'})


def seasonal_targets(entries, buttons, common):
    # Cloud ladder has one icon but two different campaigns. Only the named
    # campaign pointed to by the current icon may become selectable.
    targets = {}
    def icon(name, label):
        matches = [r.findtext('activityId') for r in buttons if r.findtext('name')==name
                   and r.findtext('content')==label and r.findtext('isClose')=='0']
        return matches[0] if len(matches)==1 else None
    def bind(op, key, title, year_prefix=False):
        rows = [r for r in entries if r.findtext('id')==key] if key else []
        if len(rows)!=1:return
        actual=rows[0].findtext('name') or ''
        if actual==title or (year_prefix and actual.endswith(title) and actual[:-len(title)].isdigit()):
            targets[op]=(key,title)
    bind('alchemy','1450','九转炼丹')
    bind('compose-seed',icon('treeDay','灵壶育种'),'植树节--宝鼎育种')
    ladder=icon('cloudLadder','清明踏青/漫步夏沙')
    bind('spring-ladder',ladder,'清明踏青')
    bind('summer-ladder',ladder,'漫步夏沙')
    try:
        row,=ET.fromstring(common).findall('RECORD')
    except (TypeError,ValueError,ET.ParseError):
        return targets
    bind('summer-points',row.findtext('summerHoliday'),'疯玩暑假')
    if row.findtext('boBing')==icon('midAutumnMc','中秋博饼'):
        bind('moon-cake',row.findtext('boBing'),'中秋博饼',True)
    if row.findtext('redPacketActivityId')==icon('redPacketTwo','财神赐福'):
        bind('red-packet',row.findtext('redPacketActivityId'),'财神赐福')
    return targets


FREE_EVENTS = {
    'yunxiao-sign': ('1465', '云霄预热签到'),
    'christmas-gift': ('1468', '圣诞奇遇'),
}
YX_START = date(2026, 12, 24)
YX_DAYS = 28

def matches_event(op, row, yx_sign, common):
    """Pin these claims to the audited rotation, including every day/id pair."""
    try:
        config = ET.fromstring(common).findall('RECORD')
        if len(config) != 1:
            return False
        required = {'name': FREE_EVENTS[op][1], 'type':'12', 'ticket':'-1',
                    'isNeedCode':'-1', 'receiveNum':'1', 'propId':'-1'}
        if op == 'christmas-gift':
            if config[0].findtext('huaHaoYueYuanID') != '1468':
                return False
            required.update(childId='30047', rewardId='51251', onlyRecord='1',
                            underTime='2026/12/31-23:59:59')
        else:
            help_vo = json.loads(config[0].findtext('yxSign'))
            if not isinstance(help_vo, dict) or help_vo.get('activityId') != 1465:
                return False
            required.update(childId='-1', rewardId='-1', underTime='2027/1/20-23:59:59')
            rows = list(ET.fromstring(yx_sign))
            if len(rows) != YX_DAYS:
                return False
            for offset, item in enumerate(rows):
                day = YX_START + timedelta(days=offset)
                if item.findtext('id') != str(offset+1) or item.findtext('signTime') != f'{day.year}/{day.month}/{day.day}':
                    return False
        return all(row.findtext(key) == value for key, value in required.items())
    except (ValueError, TypeError, ET.ParseError):
        return False

ZHU_XIE_END = datetime(2026, 12, 23, 23, 59, 59, tzinfo=CHINA)


def challenge_window(xml, entries):
    try:
        row, = ET.fromstring(xml).findall('RECORD')
        if row.findtext('activityId') != '1466':
            return None
        end = datetime.strptime(row.findtext('showTime'), '%Y/%m/%d-%H:%M:%S').replace(tzinfo=CHINA)
        activity, = (r for r in entries if r.findtext('id') == '1466')
        start, removal = (datetime.strptime(activity.findtext(k), '%Y/%m/%d-%H:%M:%S').replace(tzinfo=CHINA)
                          for k in ('shelfTime', 'underTime'))
        if start <= end <= removal:
            return '魔渊诛邪', start, end, frozenset(range(7))
    except (ET.ParseError, TypeError, ValueError):
        pass
    return None


def challenge_time(record, login_clock):
    """Advance the login clock without a new query. A newer scene wins."""
    max_stamp = 253402271999999  # datetime.max in Beijing, epoch milliseconds
    stamp = wire_uint((record or {}).get('time'), max_stamp) or 0
    if login_clock:
        login = wire_uint(login_clock[0], max_stamp)
        if login:
            stamp = max(stamp, login + max(0, time.monotonic()-login_clock[1])*1000)
    return datetime.fromtimestamp(min(stamp, max_stamp)/1000, CHINA) if stamp else None


def challenge_blocked(windows, now):
    window = (windows or {}).get('zhu-xie')
    cutoff = window[2] if window else ZHU_XIE_END
    local = now.astimezone(CHINA).replace(microsecond=0)
    if local > cutoff:
        replay = (windows or {}).get('zhuxie-replay')
        end = replay[2] if replay else REPLAY_END if window is None else None
        if end is not None and local > end:
            return 'EventClosed', '本期挑战和回放均已结束。'
        detail = f'本期挑战已于 {cutoff.month} 月 {cutoff.day} 日截止'
        if end is not None and (not replay or local >= replay[1]):
            detail += f'，可在游戏内查看回放至 {end.month} 月 {end.day} 日'
        return 'EventClosed', detail + '。'
    if window and local < window[1]:
        return 'NotOpen', '魔渊诛邪挑战尚未开放。'
    return None


# V59.6 lists some seasonal rooms only under their parent event or a sibling
# dungeon. Prefer explicit dungeon rows if a later rotation provides them.
EVENT_ROOMS = {'浪里个浪': (2136,), '仙境危机': (2138, 2139), '蟠桃盛会': (2174, 2175)}
SIBLING_ROOMS = {2152: 2151, 2090: 2063}


def dungeon_windows(entries):
    direct, parents = {}, {}
    for row in entries:
        label = row.findtext('name') or '活动副本'
        try:
            mid = int(row.findtext('dungeonId') or -1)
            if mid <= 0 and label not in EVENT_ROOMS:
                continue
            start, end = (datetime.strptime(row.findtext(k), '%Y/%m/%d-%H:%M:%S').replace(tzinfo=CHINA)
                          for k in ('shelfTime', 'underTime'))
        except (ValueError, TypeError):
            continue
        if start > end:
            continue
        if mid > 0:
            direct.setdefault(mid, []).append((label, start, end))
        for room in EVENT_ROOMS.get(label, ()):
            parents.setdefault(room, []).append((label, start, end))
    for room, sibling in SIBLING_ROOMS.items():
        if sibling in direct:
            parents[room] = direct[sibling]
    return {**parents, **direct}


def activity_dungeon_blocked(windows, map_id, now):
    periods = (windows or {}).get('activity-dungeons', {}).get(map_id)
    if not periods:
        return None
    local = now.astimezone(CHINA).replace(microsecond=0)
    if any(start <= local <= end for _, start, end in periods):
        return None
    label, earliest, _ = min(periods, key=lambda period: period[1])
    if local < earliest:
        return 'NotOpen', f'{label}尚未开放，配置开始时间为 {earliest:%Y-%m-%d %H:%M}（北京时间）。'
    label, _, latest = max(periods, key=lambda period: period[2])
    return 'EventClosed', f'{label}当前未开放，最近配置的截止时间为 {latest:%Y-%m-%d %H:%M}（北京时间）。'


# These entries are calendar evidence only. They grant no operations. The
# underlying rows have been reused since 2014–2025, so each rotation has a
# lower bound from the corresponding PC announcement plus its exact cutoff.
READ_ONLY = ('beast-invasion', 'horse-collect', 'christmas-giving', 'recharge-return',
             'box-sign', 'zhuxie-replay', 'yunxiao-rewards', 'weather-v596')
ALL_DAYS = frozenset(range(7))
WEEKDAYS = ('monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday', 'sunday')
WEATHER_596 = (
    '1111111', '1111111', '1111111', '1111111', '1111111', '1111111',
    '1111111', '1111111', '1111111', '1111113', '1111531', '1131111',
    '1111115', '1111313', '1511111', '1111111', '1331151', '1153111',
    '3511113', '1313131', '1115311', '1111111', '1111111', '1111111',
)
YX_REWARDS = (
    (150100001, 1), (145300001, 1), (172300001, 10), (131100001, 10),
    (145300001, 1), (157100001, 1), (106000001, 1), (172300001, 10),
    (105300016, 1), (165100001, 1), (166200001, 1), (106000001, 1),
    (166200001, 1), (172300001, 10), (150100001, 1), (106000001, 1),
    (172300001, 10), (150100001, 1), (165100001, 1), (166200001, 1),
    (131100001, 10), (105300016, 1), (165100001, 1), (106000001, 1),
    (165100001, 1), (172300001, 10), (106000001, 1), (145300001, 1),
)
V595_START = datetime(2026, 12, 17, tzinfo=CHINA)
V596_START = datetime(2026, 12, 24, tzinfo=CHINA)
REPLAY_END = datetime(2027, 1, 6, 23, 59, 59, tzinfo=CHINA)


def _matches(row, **fields):
    return all(len(row.findall(name)) == 1 and row.findtext(name) == str(value)
               for name, value in fields.items())


def _table_matches(xml, expected):
    try:
        rows = list(ET.fromstring(xml))
        return len(rows) == len(expected) and all(
            _matches(row, id=index, **fields) for index, (row, fields) in enumerate(zip(rows, expected), 1))
    except (ET.ParseError, TypeError, ValueError):
        return False


def _info_windows(windows, entries, buttons, common, zhu_xie, yx_sign, wanted_weather):
    def window(key, name, kind, start, end, **links):
        try:
            row, = (r for r in entries if r.findtext('id') == key)
            if not _matches(row, id=key, name=name, type=kind, week='0;1;2;3;4;5;6', **links):
                return None
            shelf, close = (datetime.strptime(row.findtext(k), '%Y/%m/%d-%H:%M:%S').replace(tzinfo=CHINA)
                            for k in ('shelfTime', 'underTime') if len(row.findall(k)) == 1)
            if close == end and max(start, shelf) <= close:
                return name, max(start, shelf), close, ALL_DAYS
        except (TypeError, ValueError):
            pass
        return None

    def icon(key, name, title):
        rows = [r for r in buttons if r.findtext('name') == name]
        return len(rows) == 1 and _matches(rows[0], name=name, content=title, activityId=key, isClose=0)

    beast = window('560', '凶兽入侵', 7, V596_START, datetime(2027, 1, 20, 23, 59, 59, tzinfo=CHINA),
                   itemId=197300007)
    if beast and icon('560', 'btn_xsrq', '凶兽入侵'):
        windows['beast-invasion'] = beast
    horse = window('1464', '坐骑采集--骑装养成', 12, V596_START,
                   datetime(2027, 1, 3, 23, 59, 59, tzinfo=CHINA))
    if horse and icon('1464', 'horseCollect', '骑装加速养成'):
        windows['horse-collect'] = horse

    holiday_end = datetime(2027, 1, 1, 23, 59, 59, tzinfo=CHINA)
    parent = window('67', '圣诞节副本', 13, V595_START, holiday_end, dungeonId=1014, childId=68)
    giving = window('68', '圣诞节送礼', 13, V595_START, holiday_end, childId='1;2;3;4;5')
    if parent and giving and parent[1:] == giving[1:] and icon('68', 'btn_rnsdj', '热闹圣诞节'):
        windows['christmas-giving'] = giving

    recharge = window('1462', '26年12月第1次累计充值', 12, V595_START, REPLAY_END)
    if recharge and _table_matches(common, [dict(rechargeClient=1462, rechargeEnd=1799251199000)]):
        windows['recharge-return'] = recharge

    box = [window(str(1458+i), f'12月游戏盒签到{days}天', 10 if i == 0 else -1,
                  datetime(2026, 12, 1, tzinfo=CHINA), datetime(2026, 12, 31, 23, 59, 59, tzinfo=CHINA),
                  isNeedCode=1, propId=item, childId='1459;1460;1461' if i == 0 else '-1')
           for i, (days, item) in enumerate(((1, 199000430), (7, 199000431), (20, 199000579), (29, 199000433)))]
    if all(box) and all(w[1:] == box[0][1:] for w in box[1:]):
        windows['box-sign'] = box[0]

    challenge = windows.get('zhu-xie')
    if challenge and V595_START <= challenge[2] < REPLAY_END:
        replay = window('1466', '诛邪挑战第5版', 12, challenge[2] + timedelta(seconds=1), REPLAY_END)
        if (replay and icon('1466', 'zhuXie', '诛邪')
                and _table_matches(zhu_xie, [dict(name='魔渊诛邪', activityId=1466)])):
            windows['zhuxie-replay'] = ('魔渊诛邪回放', *replay[1:])

    if 'yunxiao-sign' in windows:
        # A changed reward must suppress the preview only, never the daily claim.
        rewards = []
        for offset, (item, count) in enumerate(YX_REWARDS):
            day = YX_START + timedelta(days=offset)
            rewards.append(dict(signTime=f'{day.year}/{day.month}/{day.day}', propId=item, num=count))
        if _table_matches(yx_sign, rewards):
            windows['yunxiao-rewards'] = windows['yunxiao-sign']
    if _table_matches(wanted_weather, [dict(zip(WEEKDAYS, row)) for row in WEATHER_596]):
        windows['weather-v596'] = ('须弥山天气', V596_START,
                                   datetime(2099, 12, 31, 23, 59, 59, tzinfo=CHINA), ALL_DAYS)


# V59.7 PC notice. Reused shelf dates are not sufficient to authorize a
# claim. Bind the free SKU, the three daily IDs and each Beijing window.
NEW_YEAR = ('newyear-gift', 'newyear-double')
NY_START = datetime(2026, 12, 30, 14, tzinfo=CHINA)
NY_BUFFS = {day: (32000 + day, 42000 + day, 72000 + day) for day in range(1, 4)}


def new_year_windows(windows, entries, common):
    def matches(identity, **fields):
        rows = [r for r in entries if r.findtext('id') == str(identity)]
        if len(rows) != 1:
            return False
        item = rows[0]
        return (len(item) == len({v.tag for v in item}) and
                all(item.findtext(k) == str(v) for k,v in fields.items()))
    free = dict(ticket=-1, isNeedCode=-1, childId=-1, rewardId=-1, onlyRecord=0,
                week='0;1;2;3;4;5;6', roleType='1;2;3;4;5;6;7')
    if matches(1471, name='2027元旦礼包', type=6, itemType='item', propId=199000337,
               receiveNum=1, shelfTime='2017/8/29-00:00:00', underTime='2027/1/1-23:59:59', **free):
        windows['newyear-gift'] = ('元旦免费礼包', NY_START, datetime(2027,1,1,23,59,59,tzinfo=CHINA), ALL_DAYS)
    if _table_matches(common, [dict(moreBuffActivityId='1472;1473;1474')]):
        slots = []
        for day, effects in NY_BUFFS.items():
            end = f'2027/1/{day}-17:00:00'
            # Day one's published shelf says 2026. The notice and buff end
            # time both refer to 2027. Never expose the year-long interval.
            starts = [f'2027/1/{day}-13:00:00']
            if day == 1:
                starts.append('2026/1/1-13:00:00')
            if any(matches(1471+day, name=f'元旦1月{day}号buff', type=1, itemType='buff',
                           propId=-1, receiveNum=-1, shelfTime=start, underTime=end,
                           buffSceneId=';'.join(map(str,effects)), **free) for start in starts):
                slots.append((datetime(2027,1,day,13,tzinfo=CHINA),datetime(2027,1,day,17,tzinfo=CHINA)))
        if slots:
            windows['newyear-double'] = tuple(slots)
    if matches(1470, name='27福利-冰川掉落', type=15, underTime='2027/2/17-23:59:59'):
        windows['glacier-boost'] = ('悲鸣冰川掉落福利', NY_START, datetime(2027,2,17,23,59,59,tzinfo=CHINA), ALL_DAYS)
    if all(matches(1475+i,name=f'1月游戏盒签到{days}天',type=10 if i==0 else -1,
                   underTime='2027/1/31-23:59:59') for i,days in enumerate((1,7,20,29))):
        windows['box-jan'] = ('1 月游戏盒签到',datetime(2027,1,1,tzinfo=CHINA),
                              datetime(2027,1,31,23,59,59,tzinfo=CHINA),ALL_DAYS)


def parse(activity, icons, yx_sign=None, common=None, zhu_xie=None, wanted_weather=None):
    entries = list(ET.fromstring(activity))
    buttons = list(ET.fromstring(icons))
    windows = {'activity-dungeons': dungeon_windows(entries)}
    window = challenge_window(zhu_xie, entries)
    if window:
        windows['zhu-xie'] = window
    targets = {**FREE_EVENTS, 'weekend-buff': ('451', '周末双倍')}
    targets.update(seasonal_targets(entries,buttons,common))
    for op, (name, label) in ICONS.items():
        matches = [r for r in buttons if r.findtext('name') == name and r.findtext('content') == label]
        if len(matches)==1 and matches[0].findtext('isClose')=='0':
            targets[op]=(matches[0].findtext('activityId'), label)
    for op,(key,label) in targets.items():
        items = [r for r in entries if r.findtext('id')==key]
        if not key or len(items)!=1:continue
        r=items[0]
        if op in FREE_EVENTS and not matches_event(op, r, yx_sign, common):continue
        if op in ('weekend-buff', 'maze') and r.findtext('name')!=label:continue
        if op == 'maze' and (key!='1192' or not _table_matches(common,[dict(cancelMazeCD=10000)])):
            continue
        try:
            start,end=(datetime.strptime(r.findtext(k),'%Y/%m/%d-%H:%M:%S').replace(tzinfo=CHINA)
                       for k in ('shelfTime','underTime'))
            days=frozenset(int(i) for i in (r.findtext('week') or '').split(';'))
            if start<=end and days and days.issubset(range(7)):
                windows[op]=(label,start,end,days)
        except (ValueError,TypeError):
            continue
    _info_windows(windows, entries, buttons, common, zhu_xie, yx_sign, wanted_weather)
    new_year_windows(windows, entries, common)
    return windows

def public_calendar(windows, activity_maps):
    """Project only verified schedule values, never session or account data."""
    periods=[]
    def add(key, start, end, days):
        if start <= end and days:
            periods.append(dict(key=key, start=start.isoformat(), end=end.isoformat(), days=sorted(days)))
    for start,end in windows.get('newyear-double', ()):
        add('newyear-double', start, end - timedelta(seconds=1), ALL_DAYS)
    for op in (*ICONS,*FREE_EVENTS,*sorted(SEASONAL),'weekend-buff','zhu-xie',*READ_ONLY,
               'newyear-gift','box-jan','glacier-boost'):
        if op not in windows:continue
        _,start,end,days=windows[op]
        if op=='sailing':days=days.intersection({0,6})
        if op=='weekend-buff':days=days.intersection({0,5,6})
        if op in ('yunxiao-sign','yunxiao-rewards'):start=max(start,datetime.combine(YX_START,datetime.min.time(),CHINA))
        if op=='christmas-gift' and end==datetime(2026,12,31,23,59,59,tzinfo=CHINA):
            start=max(start,V595_START)
        if op=='zhu-xie' and end==ZHU_XIE_END and 'zhuxie-replay' in windows:
            start=max(start,V595_START)
        add(op,start,end,days)
    for mid,rows in windows.get('activity-dungeons',{}).items():
        if mid not in activity_maps or mid<=0:continue
        for name,start,end in rows:
            if (mid==1014 and name=='圣诞节副本' and 'christmas-giving' in windows
                    and end==windows['christmas-giving'][2]):
                start=max(start,V595_START)
            add(f'map:{mid}',start,end,range(7))
    return periods


def blocked(windows, operation, now=None):
    if operation == 'zhu-xie':
        return challenge_blocked(windows, now or datetime.now(CHINA))
    if operation not in NEW_YEAR and operation not in ICONS and operation not in FREE_EVENTS and operation not in SEASONAL and operation!='weekend-buff':return None
    if not windows or operation not in windows:
        return 'StateUnverified','未读取到当前官方活动档期，未提交操作。请重新进档后核对活动入口。'
    if operation == 'newyear-double':
        local=(now or datetime.now(CHINA)).astimezone(CHINA)
        if not any(start <= local < end for start,end in windows[operation]):
            return 'NotOpen','元旦双倍仅在 2027 年 1 月 1 至 3 日每天 13:00–17:00 开放（北京时间）。'
        return None
    label,start,end,days=windows[operation]
    local=(now or datetime.now(CHINA)).astimezone(CHINA).replace(microsecond=0)
    if local<start:return 'NotOpen',f'{label}尚未开放，配置开始时间为 {start:%Y-%m-%d %H:%M}（北京时间）。'
    if local>end:return 'NotOpen',f'{label}本期已于 {end:%Y-%m-%d %H:%M} 结束，未提交操作。'
    if local.isoweekday()%7 not in days:
        names='、'.join('周'+'日一二三四五六'[i] for i in (1,2,3,4,5,6,0) if i in days)
        return 'NotOpen',f'{label}今日未开放，配置开放日为{names}（北京时间）。'
    # User's weekend-only restriction is narrower than the generic all-days row.
    if operation=='sailing' and local.isoweekday()<6:
        return 'NotOpen','航海按周末限制仅在周六、周日尝试（北京时间），本次未进入关卡。'
    return None
