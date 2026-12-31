"""Read-only views of the seven V59.6 events on the selected save."""
from collections import Counter
from dataclasses import dataclass
from datetime import datetime
from activity_calendar import blocked, CHINA, YX_START, YX_DAYS
from inventory_projection import MAX_ROWS, project_bag, project_weekly_shop_purchases, uint
from daily_runtime import Condition, Uncertain, config
from resource_projection import MAX_EXACT, history_counts, wire_uint, free_weekly_used, JILE_LIMIT

THEMES = {int(row['id']): row for row in config('dungeonthemelist')}
THEME_MAPS = tuple(map(int, THEMES[1]['dungeonAll'].split(';')))


def status(key, state, badge, detail, remaining=None, limit=None, **extra):
    return dict(id=key, state=state, badge=badge, detail=detail, remaining=remaining, limit=limit,
                completed=state in ('completed', 'active'), **extra)


def unknown(key, detail='未读取到可核实的存档记录。', limit=None):
    return status(key, 'unknown', '状态未核实', detail, limit=limit)


def quota(key, used, limit, period, detail):
    if used is None:
        return unknown(key, limit=limit)
    left = max(0, limit-used)
    return status(key, 'available' if left else 'completed', f'{period}剩余 {left}/{limit}', detail, left, limit)


# Activity.xml 451 -> BuffScene.xml config ID -> Buff.xml runtime ID.
# BuffSceneManager.pushBuff (5088) retains both; compare components only once.
WEEKEND_COMPONENTS = {32014:'掉宝率', 42014:'灵魂', 72014:'经验'}
WEEKEND_RUNTIME = {9900131:32014, 9900141:42014, 9900151:72014}


def weekend_observed_at(ctx):
    # Current scene, not an account login stamp. A successful claim replaces
    # the scene buffs without replacing the rest of the save.
    stamp = ctx.scene.get('_weekendBuffObservedAt', ctx.record.get('time'))
    if not stamp:
        resources = getattr(ctx.session, 'resources', None)
        if isinstance(resources, dict) and resources.get('rid') == getattr(ctx.session, 'selected', None):
            stamp = resources.get('observedAt')
    return wire_uint(stamp, MAX_EXACT)


@dataclass(frozen=True)
class WeekendEffects:
    active: tuple[str, ...]
    expired: tuple[str, ...]
    ambiguous: bool
    refresh_after_ms: int | None = None

    @property
    def complete(self):
        return not self.ambiguous and len(self.active) == len(WEEKEND_COMPONENTS)

    def summary(self):
        missing = [name for name in WEEKEND_COMPONENTS.values()
                   if name not in self.active and name not in self.expired]
        parts = []
        if self.active:
            parts.append('、'.join(self.active)+'生效中')
        if self.expired:
            parts.append('、'.join(self.expired)+'已过期')
        if missing:
            parts.append('、'.join(missing)+'未核实')
        if self.ambiguous:
            parts.append('加成编号或剩余时间有疑问')
        return '，'.join(parts)+'。'


def inspect_weekend(data, now, observed_at=None):
    """Audit the three independent effects. Duplicate IDs never fill a missing component."""
    buffs = data.get('buffs', [])
    if not isinstance(buffs, list):
        return WeekendEffects((), (), True)
    current = int(now.timestamp()*1000)
    origin = wire_uint(observed_at if observed_at is not None else data.get('time'), MAX_EXACT)
    active, expired = set(), set()
    ambiguous = False
    refresh_after_ms = None
    for buff in buffs:
        if not isinstance(buff, dict):
            ambiguous = True
            continue
        raw = wire_uint(buff.get('buffId'))
        identity = WEEKEND_RUNTIME.get(raw, raw)
        config = wire_uint(buff.get('configId'))
        if identity not in WEEKEND_COMPONENTS and config not in WEEKEND_COMPONENTS:
            if not identity and not config:
                ambiguous = True
            continue
        if ('configId' in buff and config not in WEEKEND_COMPONENTS or
                'buffId' in buff and 'configId' in buff and identity != config):
            ambiguous = True
            continue
        if config is not None:
            identity = config
        value = buff.get('endTime')
        if value in (-1, '-1'):  # Dedicated permanent marker in pushBuff.
            active.add(identity)
            continue
        end = wire_uint(value, 253402271999999)
        if end is None:
            ambiguous = True
            continue
        if end == 0:
            expired.add(identity)
            continue
        # MainMediator.onTimer (11577) advances the remaining milliseconds
        # (5089, 18785). Older scene snapshots can also carry epoch millis.
        if end < 946684800000:
            if end > 86400000 or not origin or origin < 946684800000 or origin > current+60000:
                ambiguous = True
                continue
            end += origin
        if end > current:
            active.add(identity)
            # The first change can turn three active effects into a partial
            # set. Never restart the two-hour window on a later page read.
            remaining = min(end - current, 7_200_000)
            if refresh_after_ms is None or remaining < refresh_after_ms:
                refresh_after_ms = remaining
        else:
            expired.add(identity)
    def names(keys):
        return tuple(name for key, name in WEEKEND_COMPONENTS.items() if key in keys)
    return WeekendEffects(names(active), names(expired-active), ambiguous, refresh_after_ms)


def weekend_effects(data, now, observed_at=None):
    effects = inspect_weekend(data, now, observed_at)
    return effects.active, effects.ambiguous


def weekend(record, now, windows, observed_at=None):
    key = 'BTN-370062323'
    effects = inspect_weekend(record, now, observed_at)
    timer = {} if effects.refresh_after_ms is None else {'refreshAfterMs': effects.refresh_after_ms}
    if effects.complete:
        return status(key, 'active', '双倍加成生效中', effects.summary()+'无需重复领取。', **timer)
    condition = blocked(windows, 'weekend-buff', now)
    if now.astimezone(CHINA).isoweekday() < 5 or (condition and condition[0] == 'NotOpen'):
        return status(key, 'closed', '今日未开放', '周末双倍仅在周五至周日的活动期内开放。')
    if effects.active or effects.ambiguous:
        badge = '加成待核对' if effects.ambiguous else '部分加成生效'
        return status(key, 'unknown', badge, effects.summary()+'已暂停领取，请同步存档后核对。',
                      claimBlocked=True, **timer)
    if condition:
        return status(key, 'unknown', '档期待核对', condition[1], claimBlocked=True)
    if effects.expired:
        return status(key, 'unknown', '加成已过期', effects.summary()+'当前能否再次领取以游戏内为准。')
    return unknown(key, '未发现有效加成，无法确认今天是否已领取。')


def closed(windows, op, now):
    reason = blocked(windows, op, now)
    return reason is not None and reason[0] == 'NotOpen'


def claim_mark(values):
    """Only exact 0/1 flags are authoritative. Python booleans compare equal to integers."""
    seen = set()
    for value in values:
        if not (type(value) is int and value in (0, 1) or type(value) is str and value in ('0', '1')):
            return None
        seen.add(int(value))
    return None if len(seen) > 1 else next(iter(seen), 0)


def sign_observation(record, user, today):
    marks, totals = [], set()
    for source in (record, user):
        if not isinstance(source, dict):
            return None, None
        if 'yxSign' not in source:
            continue
        state = source['yxSign']
        if not isinstance(state, dict) or not isinstance(state.get('signDay', {}), dict):
            return None, None
        if today in state.get('signDay', {}):
            marks.append(state['signDay'][today])
        if 'days' in state:
            days = wire_uint(state['days'], YX_DAYS)
            if days is None or 'signDay' not in state and days:
                return None, None
            totals.add(days)
    if len(totals) > 1:
        return None, None
    return claim_mark(marks), next(iter(totals), None)


def gift_observation(ctx):
    """Consider both names used for this save's gift, including any newer push."""
    record = ctx.record
    rid = record.get('_id')
    if not isinstance(rid, str) or not rid:
        return None, (), ()
    keys = ('1468', f'{rid}_1468')
    observer = getattr(getattr(ctx.session, 'connection', None), 'gift_observation', None)
    flags = []
    if observer is not None:
        if getattr(observer, 'identity', rid) != rid:
            return None, (), ()
        pushed = observer.read(rid)
        if pushed is not None:
            flags.append(pushed)
    if 'activeList' in record:
        flags.append(record['activeList'])
    if not flags or any(not isinstance(data, dict) for data in flags):
        return None, (), ()
    return claim_mark(data[k] for data in flags for k in keys if k in data), flags, keys


def sign(record, user, now, windows):
    key = 'EVENT-1465'
    reason = blocked(windows, 'yunxiao-sign', now)
    if not 0 <= (now.date()-YX_START).days < YX_DAYS or reason and reason[0] in ('NotOpen', 'EventClosed'):
        return status(key, 'closed', '签到未开放', '本期签到时间为 12 月 24 日至 1 月 20 日。')
    if reason:
        return unknown(key, limit=10)
    signed, days = sign_observation(record, user, f'{now.year}/{now.month}/{now.day}')
    if days is None or signed is None:
        return unknown(key, limit=10)
    done = signed == 1
    return status(key, 'completed' if done else 'available', '今日已签到' if done else '今日未签到',
                  f'累计签到 {days} 天，目标 10 天。', max(0, 10-days), 10, signedDays=days)


def gift(ctx, now, windows):
    key = 'EVENT-1468'
    reason = blocked(windows, 'christmas-gift', now)
    if reason:
        if reason[0] in ('NotOpen', 'EventClosed'):
            return status(key, 'closed', '礼包未开放', '当前不在圣诞奇遇活动时间内。')
        return unknown(key, limit=1)
    marker, _, _ = gift_observation(ctx)
    if marker == 1:
        return status(key, 'completed', '已领取', '已读取到圣诞奇遇礼包领取记录。', 0, 1)
    if marker == 0:
        return status(key, 'available', '未见领取记录', '当前存档未标记领取，跨存档状态以服务器为准。', 1, 1)
    return unknown(key, limit=1)


# Prop.xml. These quantities describe the selected save's inventory, not today's gains.
_GIFT_IDS = (165200005, 143200003, 143200004, 143200005, 143300006, 143200008)
_STAR_IDS = (144000002, 144100006, 144200008, 144300012, 144400008)
_BEAST_BOX = 197300007
_FLOWER_GOODS = (127100004, 197100006, 172300001, 131100001)


def _event_items(bag, result):
    # An absent repeated field cannot prove an empty bag, even with a capacity.
    if not isinstance(bag, dict) or not isinstance(bag.get('items'), (list, dict)):
        return
    inventory = project_bag(bag, equipment=False)
    if not inventory or not inventory['capacity'] or inventory['used'] > inventory['capacity']:
        return
    totals = Counter()
    for row in inventory['rows']:
        totals[row['itemId']] += row['quantity']
    if any(n > 2147483647 for n in totals.values()):
        return
    result.update(gifts=[totals[i] for i in _GIFT_IDS], stars=[totals[i] for i in _STAR_IDS],
                  beastBoxes=totals[_BEAST_BOX], rainbowStars=totals[144500002], flowerSeals=totals[143200019])


def _mount_level(bag):
    if not isinstance(bag, dict):
        return None
    horses = bag.get('horses')
    capacity = uint(bag.get('itemCount'), MAX_ROWS)
    if not isinstance(horses, (dict, list)) or not capacity or not 0 < len(horses) <= capacity:
        return None
    levels = []
    for row in horses.values() if isinstance(horses, dict) else horses:
        level = uint(row.get('level'), 140) if isinstance(row, dict) else None
        if not level:
            return None
        levels.append(level)
    return max(levels)


def event_inventory(ctx, now):
    """No server calls. Only a verified scene and same-day counters can contribute."""
    result = dict(mountLevel=None, horseRemaining=None, gifts=None, stars=None,
                  beastBoxes=None, mazeOpened=None, mazeCooldownUntil=None,
                  rainbowStars=None, flowerSeals=None, flowerWeekly=None, mazePrize=None)
    scene = getattr(ctx, 'scene', None)
    record = scene.get('curRecord') if isinstance(scene, dict) else None
    if not isinstance(record, dict) or getattr(ctx, 'record', None) is not record:
        return result
    identity = record.get('_id')
    session = getattr(ctx, 'session', None)
    selected = getattr(session, 'selected', None)
    identities = getattr(session, 'identities', None)
    if (not isinstance(identity, str) or not identity.strip() or
            getattr(ctx, 'bound_record', identity) != identity or
            getattr(ctx, 'bound_rid', selected) != selected or
            identities is not None and (not isinstance(identities, dict) or type(selected) is not int or
                                        identities.get(selected) != identity)):
        return result
    resources = getattr(ctx, 'resources', None)
    if isinstance(resources, dict) and 'rid' in resources and resources['rid'] != selected:
        return result
    _event_items(record.get('itemsBag'), result)
    result['mountLevel'] = _mount_level(record.get('horseList'))

    # A newer login clock alone cannot date a cached scene. Fall back only to
    # the selected slot's readback timestamp, never to another slot or login.
    if not isinstance(now, datetime) or now.utcoffset() is None:
        return result
    now = now.astimezone(CHINA)
    stamp = wire_uint(record.get('time'), MAX_EXACT)
    if 'time' not in record and type(selected) is int and isinstance(resources, dict) and resources.get('rid') == selected:
        stamp = wire_uint(resources.get('observedAt'), MAX_EXACT)
    midnight = int(now.replace(hour=0, minute=0, second=0, microsecond=0).timestamp() * 1000)
    current = int(now.timestamp() * 1000)
    if stamp is None or not midnight <= stamp < midnight + 86400000 or stamp > current + 60000:
        return result

    # Week counters are by item, not by offer. A missing list is not proof of zero purchases.
    weekly = project_weekly_shop_purchases(record.get('weekBuyGoodsNum'))
    if weekly is not None:
        counts = [weekly.get(item, 0) for item in _FLOWER_GOODS]
        if all(used <= maximum for used, maximum in zip(counts, (2, 1, 36, 10))):
            result['flowerWeekly'] = counts

    # EveryWeekManager.getEveryDayKey uses getServeDate().getDay() (Sunday 0).
    ledger = record.get('everyWeekSetting')
    if isinstance(ledger, dict):
        count = uint(ledger.get(f'{identity}_{now.isoweekday() % 7}_horseCollect'), 3)
        if count is not None:
            result['horseRemaining'] = 3 - count

    info = record.get('treasureInfo')
    if isinstance(info, dict):
        prize = uint(info.get('itemId'))
        if prize is not None:
            result['mazePrize'] = prize > 0
        opened = info.get('openNum')
        if isinstance(opened, list) and len(opened) <= 8:
            numbers = [uint(n, 8) for n in opened]
            if all(numbers) and len(set(numbers)) == len(numbers):
                result['mazeOpened'] = numbers
        # MazeModelManager gives relative cdTime precedence over nextTime,
        # and stops the clock when a prize appears. Never infer a reset time.
        until = wire_uint(info.get('nextTime'), MAX_EXACT)
        if ('cdTime' not in info and uint(info.get('itemId', 0)) == 0 and
                until is not None and current < until <= stamp + 86400000):
            result['mazeCooldownUntil'] = until
    return result


def new_year_id(op, now):
    return 1471 if op == 'newyear-gift' else 1471 + now.astimezone(CHINA).day


def new_year_effects(data, now):
    from activity_calendar import NY_BUFFS
    day = now.astimezone(CHINA).day
    expected = NY_BUFFS.get(day)
    buffs = data.get('buffs', [])
    if not expected or not isinstance(buffs, list) or len(buffs) > 2048:
        return None
    runtime = dict(zip((9900103, 9900203, 9900303), expected))
    seen = set()
    for line in buffs:
        if not isinstance(line, dict):
            return None
        raw = wire_uint(line.get('buffId'))
        key = runtime.get(raw, raw)
        config_id = wire_uint(line.get('configId'))
        if key not in expected and config_id not in expected:
            continue
        if 'configId' in line:
            if config_id not in expected or ('buffId' in line and key != config_id):
                return None
            key = config_id
        end = wire_uint(line.get('endTime'), MAX_EXACT)
        if not end or (end > 86400000 and end <= int(now.timestamp()*1000)):
            return None
        seen.add(key)
    return len(seen)


def new_year_gift_mark(ctx, rid):
    # V59.7 ActivityModelManager.activityIsCloseById uses Unify.rid
    # (the current record _id), not the visible slot number. giftList
    # is also used by MoreBuffView, and is not an exhaustive gift ledger.
    observer=getattr(getattr(ctx.session,'connection',None),'gift_observation',None)
    sources=[]
    if observer is not None:
        if (observer.identity!=rid or
                observer.scene_generation!=getattr(ctx.session,'scene_generation',observer.scene_generation)):
            return None
        flags=observer.read(rid)
        if flags is not None:sources.append(flags)
    if 'activeList' in ctx.record:sources.append(ctx.record['activeList'])
    unknown=False
    for data in sources:
        if not isinstance(data,dict):
            unknown=True
            continue
        for k in ('1471',f'{rid}_1471'):
            if k not in data:continue
            flag=claim_mark([data[k]])
            if flag==1:return 1
            if flag is None:unknown=True
    if unknown:return None
    return 0 if sources else -1


def new_year_status(ctx, op, now, windows):
    gift = op == 'newyear-gift'
    key = 'EVENT-1471' if gift else 'EVENT-1472'
    reason = blocked(windows, op, now)
    if reason:
        if reason[0] == 'NotOpen':
            return status(key, 'closed', '未开放', reason[1])
        return unknown(key, reason[1], limit=1)
    active = new_year_id(op, now)
    record = ctx.record
    rid = record.get('_id')
    if not isinstance(rid,str) or not rid:
        return unknown(key,'未能确认当前存档，请同步后核对。',1)
    confirmed = getattr(ctx.session,'confirmed_holiday_gifts',set())
    ledger = record.get('giftList')
    valid=isinstance(ledger,list) and len(ledger)<=10000
    marks=[wire_uint(value) for value in ledger] if valid else []
    if (rid,active) in confirmed or active in marks:
        return status(key,'completed','已领取','已确认领取当期奖励。',0,1)
    marker=new_year_gift_mark(ctx,rid) if gift else -1
    if marker==1:
        return status(key,'completed','已领取','活动记录显示已领取本期元旦免费礼包。',0,1)
    if marker is None or (ledger is not None and (not valid or not all(marks))):
        return unknown(key,'活动领取记录异常，请同步后核对。',1)
    if not valid and marker!=0:
        return unknown(key,'未读到本存档的活动领取记录，请同步后核对。',1)
    if gift:
        return status(key,'available','未领取' if marker==0 else '可核对领取',
                      '仅领取当期免费礼包。领取后请在道具背包查看，开箱不影响领取记录。',1,1)
    if not gift:
        seen = new_year_effects(record,now)
        if seen == 3:
            return status(key,'completed','已生效','已核实当日三项元旦加成。',0,1)
        if seen != 0:
            return unknown(key,'只读到部分元旦加成，未重复领取。',1)
    return status(key,'available','未见领取记录','仅处理本期免费奖励，不购买商城商品。',1,1)


def current_events(ctx, now):
    record, user = ctx.record, ctx.scene.get('user')
    windows = ctx.session.activity_windows
    ledger = history_counts(record.get('copyHistory'))
    challenge = record.get('zhuXie')
    cleared = wire_uint(challenge.get('cur', 0)) if isinstance(challenge, dict) else None
    reason = blocked(windows, 'zhu-xie', now)
    theme = None
    try:
        theme = wire_uint(ctx.query('scene.copyHandler.getDungeonThemeList', {}).get('id'))
    except (Condition, Uncertain, TimeoutError):
        pass  # Rotation and shared daily usage are independent observations.
    result = [
        quota('371299709', ledger.get(1014, 0) if ledger is not None else None, 3, '今日', '圣诞跑酷免费次数。'),
        status('372070188', 'closed', '挑战期已结束' if reason[0] == 'EventClosed' else '挑战尚未开放',
               reason[1]) if reason else quota('372070188', cleared, 8, '目标', '已完成前 8 关。' if cleared is not None and cleared >= 8
              else f'下一关为第 {cleared+1} 关。' if cleared is not None else ''),
        unknown('372263364', '周账本与本周已确认领奖次数冲突，请重新同步。', JILE_LIMIT)
        if record.get('weeklyConflict') else quota('372263364', free_weekly_used(record, 2173), JILE_LIMIT, '本周', '极乐试炼每周可获得 5 次免费奖励。'),
        quota('RCP-014', sum(ledger.get(mid, 0) for mid in THEME_MAPS) if ledger is not None else None,
              3, '今日', f'本期主题 {theme}，所有主题共享次数。' if theme in THEMES else '轮换主题未核实，所有主题共享次数。'),
        weekend(record, now, windows, weekend_observed_at(ctx)),
        sign(record, user, now, windows),
        gift(ctx, now, windows),
    ]
    for op in ('newyear-gift','newyear-double'):
        if op in (windows or {}):
            result.append(new_year_status(ctx,op,now,windows))
    if (windows or {}).get('activity-dungeons',{}).get(2081):
        from activity_calendar import activity_dungeon_blocked
        reason = activity_dungeon_blocked(windows,2081,now)
        used = sum(ledger.get(i,0) for i in (2050,2051,2081)) if ledger is not None else None
        result.append(status('369575154','closed','未开放',reason[1]) if reason else
                      quota('369575154',used,1,'今日','刑天各入口共享免费次数，不购买次数。'))
    return result
