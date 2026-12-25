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
        return 'EventClosed', f'本期挑战已于 {cutoff.month} 月 {cutoff.day} 日截止，仅保留游戏内领奖。'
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


def parse(activity, icons, yx_sign=None, common=None, zhu_xie=None):
    entries = list(ET.fromstring(activity))
    buttons = list(ET.fromstring(icons))
    windows = {'activity-dungeons': dungeon_windows(entries)}
    window = challenge_window(zhu_xie, entries)
    if window:
        windows['zhu-xie'] = window
    targets = {**FREE_EVENTS, 'weekend-buff': ('451', '周末双倍')}
    for op, (name, label) in ICONS.items():
        matches = [r for r in buttons if r.findtext('name') == name and r.findtext('content') == label]
        if len(matches)==1 and matches[0].findtext('isClose')=='0':
            targets[op]=(matches[0].findtext('activityId'), label)
    for op,(key,label) in targets.items():
        items = [r for r in entries if r.findtext('id')==key]
        if not key or len(items)!=1:continue
        r=items[0]
        if op in FREE_EVENTS and not matches_event(op, r, yx_sign, common):continue
        if op=='weekend-buff' and r.findtext('name')!=label:continue
        try:
            start,end=(datetime.strptime(r.findtext(k),'%Y/%m/%d-%H:%M:%S').replace(tzinfo=CHINA)
                       for k in ('shelfTime','underTime'))
            days=frozenset(int(i) for i in (r.findtext('week') or '').split(';'))
            if start<=end and days and days.issubset(range(7)):
                windows[op]=(label,start,end,days)
        except (ValueError,TypeError):
            continue
    return windows

def blocked(windows, operation, now=None):
    if operation == 'zhu-xie':
        return challenge_blocked(windows, now or datetime.now(CHINA))
    if operation not in ICONS and operation not in FREE_EVENTS and operation!='weekend-buff':return None
    if not windows or operation not in windows:
        return 'StateUnverified','未读取到当前官方活动档期，未提交操作。请重新进档后核对活动入口。'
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
