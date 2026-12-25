"""Read-only views of the seven V59.6 events on the selected save."""
from activity_calendar import blocked, YX_START, YX_DAYS
from daily_runtime import Condition, Uncertain, config
from resource_projection import MAX_EXACT, history_counts, wire_uint, weekly_used, JILE_LIMIT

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


def weekend(record, now, windows):
    key = 'BTN-370062323'
    buffs = record.get('buffs')
    if isinstance(buffs, list):
        for buff in buffs:
            if isinstance(buff, dict) and wire_uint(buff.get('buffId')) in (32014, 42014, 72014):
                end = wire_uint(buff.get('endTime'), MAX_EXACT)
                if end is not None and end > now.timestamp()*1000:
                    return status(key, 'active', '双倍加成生效中', '存档中有尚未到期的周末加成。')
    if now.isoweekday() < 5 or closed(windows, 'weekend-buff', now):
        return status(key, 'closed', '今日未开放', '周五至周日开放。')
    return unknown(key, '未发现有效加成，无法确认今天是否已领取。')


def closed(windows, op, now):
    reason = blocked(windows, op, now)
    return reason is not None and reason[0] == 'NotOpen'


def sign(record, user, now, windows):
    key = 'EVENT-1465'
    if not 0 <= (now.date()-YX_START).days < YX_DAYS or closed(windows, 'yunxiao-sign', now):
        return status(key, 'closed', '签到未开放', '本期签到时间为 12 月 24 日至 1 月 20 日。')
    today = f'{now.year}/{now.month}/{now.day}'
    data = user.get('yxSign', record.get('yxSign'))
    if not isinstance(data, dict) or not isinstance(data.get('signDay'), dict):
        return unknown(key, limit=10)
    days = wire_uint(data.get('days'), YX_DAYS)
    signed = data['signDay'].get(today, 0)
    if days is None or signed not in (0, '0', 1, '1'):
        return unknown(key, limit=10)
    done = signed in (1, '1')
    return status(key, 'completed' if done else 'available', '今日已签到' if done else '今日未签到',
                  f'累计签到 {days} 天，目标 10 天。', max(0, 10-days), 10, signedDays=days)


def gift(ctx, now, windows):
    key = 'EVENT-1468'
    record = ctx.record
    observer = getattr(ctx.session.connection, 'gift_observation', None)
    flags = observer.read(record['_id']) if observer else None
    if flags is None:
        flags = record.get('activeList')
    if isinstance(flags, dict):
        marks = [flags.get(k, 0) for k in ('1468', f"{record['_id']}_1468")]
        if any(v in (1, '1') for v in marks):
            return status(key, 'completed', '已领取', '已读取到圣诞奇遇礼包领取记录。', 0, 1)
        if all(v in (0, '0') for v in marks) and windows and 'christmas-gift' in windows:
            if not closed(windows, 'christmas-gift', now):
                return status(key, 'available', '未见领取记录', '当前存档未标记领取，跨存档状态以服务器为准。', 1, 1)
    if closed(windows, 'christmas-gift', now):
        return status(key, 'closed', '礼包未开放', '当前不在圣诞奇遇活动时间内。')
    return unknown(key, limit=1)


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
    return [
        quota('371299709', ledger.get(1014, 0) if ledger is not None else None, 3, '今日', '圣诞跑酷免费次数。'),
        status('372070188', 'closed', '挑战期已结束' if reason[0] == 'EventClosed' else '挑战尚未开放',
               reason[1]) if reason else quota('372070188', cleared, 8, '目标', '已完成前 8 关。' if cleared is not None and cleared >= 8
              else f'下一关为第 {cleared+1} 关。' if cleared is not None else ''),
        quota('372263364', weekly_used(record, 2173), JILE_LIMIT, '本周', '极乐试炼每周可获得 5 次免费奖励。'),
        quota('RCP-014', sum(ledger.get(mid, 0) for mid in THEME_MAPS) if ledger is not None else None,
              3, '今日', f'本期主题 {theme}，所有主题共享次数。' if theme in THEMES else '轮换主题未核实，所有主题共享次数。'),
        weekend(record, now, windows),
        sign(record, user if isinstance(user, dict) else {}, now, windows),
        gift(ctx, now, windows),
    ]
