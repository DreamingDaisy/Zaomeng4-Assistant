"""One free survival run for the current Beijing date, with local optimal answers."""
import re
from datetime import datetime, timezone, timedelta
from functools import lru_cache
from resource_projection import wire_uint
from reward_decoding import has_rewards
from daily_runtime import Condition, Uncertain, config, integer, fresh_game_time

INFO = 'scene.holidayHandler.getSurvivalInfo'
BEGIN = 'scene.holidayHandler.beginSurvival'
ANSWER = 'scene.holidayHandler.answerSurvival'
_SIGNED_DIGITS = re.compile(r'^[+-]?[0-9]+$')
_UNSIGNED_DIGITS = re.compile(r'^[0-9]+$')


def game_date():
    local = datetime.now(timezone(timedelta(hours=8)))
    if (local + timedelta(seconds=10)).date() != local.date():
        raise Condition('StateUnverified', detail='临近北京时间跨日，未提交冒险操作。')
    return local.date()

STATS=('health','power','wisdom','charm','luck','smart')
QUESTIONS={int(r['id']):r for r in config('question')}

def _choice(row,option):
    attrs=row['attributeT'+str(option)].split(';')
    thresholds=row['attributV'+str(option)].split(';')
    if len(attrs)!=len(thresholds) or any(k!='-1' and k not in STATS for k in attrs):
        raise Condition('StateUnverified', detail='题库中的属性与判定门槛不符，已停止答题。')
    minimums=tuple((STATS.index(k),int(v)) for k,v in zip(attrs,thresholds) if k!='-1')
    def outcome(prefix,score):
        types=row[prefix+'RewardT'].split(';')[option-1].split(',')
        values=row[prefix+'RewardV'].split(';')[option-1].split(',')
        if len(types)!=len(values) or any(k!='-1' and k not in STATS for k in types):
            raise Condition('StateUnverified', detail='题库中的奖励类型与数值不符，已停止答题。')
        changes=tuple((STATS.index(k),int(v)) for k,v in zip(types,values) if k!='-1')
        return int(row[score]),changes
    return minimums,outcome('success','integralSuc'),outcome('fail','integralFail')


def _apply(choice,stats):
    minimums,passed,failed=choice
    margin=min((stats[k]-v for k,v in minimums),default=0)
    score,changes=passed if margin>=0 else failed
    new=list(stats)
    for k,v in changes:
        new[k]=max(0,new[k]+v)
    return score,tuple(new),margin


def transition(row,stats,option):
    score,after,_=_apply(_choice(row,option),stats)
    return score,after


def best_answers(questions,stats):
    if len(questions)>10 or any(q not in QUESTIONS for q in questions) or len(stats)!=6:
        raise Condition('StateUnverified', detail='题单或角色属性不完整，无法计算答题路线。')
    # Parse once per question instead of splitting the XML fields at each node.
    rules=[tuple(_choice(QUESTIONS[q],a) for a in range(1,5)) for q in questions]
    @lru_cache(maxsize=200000)
    def search(i,state):
        if i==len(rules) or state[0]<=0:
            return (0,0,state[0],0,0),()
        best=None
        for answer,choice in enumerate(rules[i],1):
            score,after,margin=_apply(choice,state)
            future,path=search(i+1,after)
            # Never trade points for a secondary preference. On equal scores
            # prefer more questions, health, successes and checks with slack.
            rank=(score+future[0],1+future[1],future[2],int(margin>=0)+future[3],int(margin>0)+future[4])
            if best is None or rank>best[0]:
                best=rank,(answer,)+path
        return best
    try:
        rank,path=search(0,tuple(stats))
        return rank[0],path
    finally:
        search.cache_clear()


def _check_day(value, day):
    value = wire_uint(value, 7)
    if value is None or value % 7 != day:
        raise Condition('StateUnverified', detail='冒险日期与北京时间不一致，未跨日答题。')


def _trace_state(ctx, reply):
    trace = getattr(getattr(getattr(ctx, 'session', None), 'daily_tasks', None), 'trace', None)
    if not callable(trace):
        return
    info = reply.get('survivalInfo')
    if not isinstance(info, dict):
        info = {}

    def field(data, key, maximum):
        if key not in data:
            return 'missing'
        value = data[key]
        if value is None or type(value) is bool or (type(value) is int and -1 <= value <= maximum):
            return value
        return type(value).__name__

    trace('SurvivalState', hasDay='day' in reply, day=field(reply, 'day', 7),
          isAttk=field(info, 'isAttk', 1), aresult=field(info, 'aresult', 3),
          currDay=field(info, 'currDay', 7), curQ=field(info, 'curQ', 10),
          hasAttr=isinstance(reply.get('survivalAttr'), dict))


def _trace_shape(ctx, event, **fields):
    trace = getattr(getattr(getattr(ctx, 'session', None), 'daily_tasks', None), 'trace', None)
    if callable(trace):
        trace(event, **fields)


def _parse_nonneg(value, maximum=9007199254740991, *, allow_str=False):
    if allow_str and isinstance(value, str) and len(value) <= 16 and _UNSIGNED_DIGITS.fullmatch(value):
        value = int(value)
    return integer(value, maximum)


def _parse_signed(value, maximum=100000):
    if isinstance(value, str) and len(value) <= 17 and _SIGNED_DIGITS.fullmatch(value):
        parsed = int(value)
    elif type(value) is int:
        parsed = value
    elif type(value) is float and value.is_integer():
        parsed = int(value)
    else:
        raise ValueError('signed integer')
    if abs(parsed) > maximum:
        raise ValueError('range')
    return parsed


def _parse_questions(raw, ctx=None):
    # V59.6 VoBasic.buildFromObject splits Array fields on ',' and
    # ItemVoManager.getQuestionId(id:int) coerces digit strings to int.
    if isinstance(raw, str):
        items = raw.split(',') if raw else []
    elif isinstance(raw, list):
        items = raw
    else:
        items = None
    parsed = []
    if items is not None and len(items) == 10:
        for q in items:
            qid = wire_uint(q)
            if qid not in QUESTIONS:
                parsed = None
                break
            parsed.append(qid)
    else:
        parsed = None
    if parsed is None:
        item_type = type(items[0]).__name__ if isinstance(items, list) and items else 'none'
        _trace_shape(ctx, 'SurvivalQuestionRejected', qType=type(raw).__name__,
                     qLen=len(items) if isinstance(items, list) else -1, qItemType=item_type)
        raise Condition('StateUnverified', detail='题单不完整或题库已更新，已停止答题。')
    return tuple(parsed)


def _state(reply, *, initial=False):
    info, attr = reply.get('survivalInfo'), reply.get('survivalAttr')
    if not isinstance(info, dict):
        raise Condition('StateUnverified', detail='未读到冒险进度，未开始冒险。')
    if not isinstance(attr, dict) and not (initial and attr is None):
        raise Condition('StateUnverified', detail='冒险角色属性格式异常，已停止操作。')
    return info, attr


def _in_progress(result):
    # The initial result flag has a stricter contract than numeric question IDs.
    return type(result) in (int, str) and wire_uint(result, 10) == 1


def _day_value(value):
    if value is None or type(value) in (int, str) and value in (-1, '-1'):
        return -1
    return wire_uint(value, 7)


def _position(info, attr, day, ctx=None):
    _check_day(info.get('currDay'), day)
    if not isinstance(attr, dict):
        raise Condition('StateUnverified', detail='未读到本局角色属性，未继续答题。')
    try:
        index = _parse_nonneg(info.get('curQ'), 10, allow_str=True)
    except Condition as exc:
        raise Condition('StateUnverified', detail='本局题号异常，未继续答题。') from exc
    questions = _parse_questions(info.get('question'), ctx)
    try:
        stats = tuple(_parse_nonneg(attr.get(k), 100000, allow_str=True) for k in STATS)
    except Condition as exc:
        _trace_shape(ctx, 'SurvivalAttrRejected',
                     attrKeys=sorted(str(k) for k in attr.keys())[:16],
                     attrTypes={k: type(attr.get(k)).__name__ for k in STATS})
        raise Condition('StateUnverified', detail='本局角色属性缺失或数值异常，未继续答题。') from exc
    if not stats[0] or index >= 10 or not _in_progress(info.get('aresult')):
        raise Condition('StateUnverified', detail='本局已结束或状态有变，未继续答题。')
    return index, questions, stats


def build(j):
    date = game_date()
    day = date.isoweekday() % 7
    weekday = '星期' + '日一二三四五六'[day]
    first = j.ctx.query(INFO, {})
    _trace_state(j.ctx, first)
    info, attr = _state(first, initial=True)
    # V59.6 DayItem.update selects resume by currDay + aresult only.
    # A previous role, score or question list is not a ticket-use flag.
    quota = info.get('isAttk')
    if type(quota) not in (bool, int) or quota not in (0, 1):
        raise Condition('StateUnverified', detail='冒险次数状态格式异常，未开始冒险。')
    used = int(quota)
    raw_result = info.get('aresult')
    active = False
    if _in_progress(raw_result):
        raw_curr = _day_value(info.get('currDay'))
        if raw_curr is not None:
            active = raw_curr >= 0 and raw_curr % 7 == day
        else:
            raise Condition('StateUnverified', detail='本局冒险日期格式异常，未开始或继续冒险。')
    if active:
        start, _, _ = _position(info, attr, day, j.ctx)
    elif used:
        def done():
            raise Condition('AlreadyCompleted', detail='今日免费冒险已用完，未花点券重开。')
        j.add('今日冒险已结束', done)
        return
    else:
        start = 0
    # initData reads top-level day, not survivalInfo.day. Never copy a
    # stale day into a request. If absent or stale, corroborate today with
    # the same save's server clock before submitting anything.
    reported = _day_value(first.get('day'))
    if reported is None:
        raise Condition('StateUnverified', detail='服务器返回的冒险日期格式异常，未提交操作。')
    if reported == -1 or reported % 7 != day:
        try:
            server_date = fresh_game_time(j.ctx).date()
        except Condition as exc:
            if exc.outcome != 'StateUnverified' or exc.detail:
                raise
            raise Condition('StateUnverified', detail='无法读取服务器时间，未提交冒险操作。') from exc
        if server_date != date:
            raise Condition('StateUnverified', detail='无法核实今日冒险日期，未提交。')
    progress = {}

    def check_date():
        if game_date() != date:
            raise Condition('StateUnverified', detail='北京时间已跨日，请重新读取进度。')

    def plan(current, attributes):
        index, ids, stats = _position(current, attributes, day, j.ctx)
        score, route = best_answers(ids[index:], stats)
        if not route:
            raise Condition('StateUnverified', detail='无法计算剩余题目的答题路线，已停止答题。')
        progress.update(index=index, ids=ids, stats=stats, info=current, attr=attributes, route=route)
        return score, route

    def begin():
        check_date()
        current, attributes = info, attr
        if not active:
            # DayItem.sendMessage maps the seventh tile to zero. Type 2
            # and the replay dialog's type-less payload are both excluded.
            reply = j.act(BEGIN, {'day':day, 'type':1})
            try:
                current, attributes = _state(reply)
                if 'day' in reply:
                    _check_day(reply['day'], day)
                if _position(current, attributes, day, j.ctx)[0] != 0:
                    raise Condition('StateUnverified', detail='开局回执未从第一题开始，未继续答题。')
            except Condition as exc:
                j.details.append('开局后状态未确认，请核对今日进度，未重复开局。')
                raise Uncertain() from exc
        score, route = plan(current, attributes)
        j.details.append(f'{weekday} · 从第 {start+1} 题开始 · 预计再得 {score} 分 · 最优路线 ' +
                         ' → '.join(map(str, route)))
        # Keep just the inputs needed to reproduce this plan offline.
        j.details.append('剩余题单 '+','.join(map(str,progress['ids'][start:]))+
                         ' · 起始属性（生命、力量、智慧、魅力、幸运、机敏）'+','.join(map(str,progress['stats'])))

    def answer(index):
        check_date()
        if progress.get('ended'):
            raise Condition('AlreadyCompleted')
        if progress.get('index') != index:
            raise Condition('StateUnverified', detail='待答题号与当前冒险进度不符，未提交答案。')
        current = progress['info']
        option = progress['route'][0]
        expected = progress['route'][1:]
        expected_gain,expected_stats=transition(QUESTIONS[progress['ids'][index]],progress['stats'],option)
        check_date()
        reply = j.act(ANSWER, {'day':wire_uint(current['currDay'], 7), 'answer':option})
        progress.pop('index')
        tip = reply.get('rewardTip')
        try:
            # QuesModelManager.updateData applies rewardTip as int deltas and
            # advances curQ locally. Validate echoes when present.
            if ('curQuestionId' in reply and _parse_nonneg(reply['curQuestionId'], allow_str=True) != progress['ids'][index]
                    or 'answer' in reply and _parse_nonneg(reply['answer'], 4, allow_str=True) != option):
                raise ValueError('answer echo')
            if 'survivalInfo' in reply or 'survivalAttr' in reply:
                if 'survivalInfo' in reply and 'survivalAttr' in reply:
                    nxt, next_attr = _state(reply)
                elif 'survivalInfo' in reply:
                    nxt = reply['survivalInfo']
                    if not isinstance(nxt, dict) or not isinstance(tip, dict):
                        raise ValueError('partial state')
                    next_attr = dict(zip(STATS, progress['stats']))
                    for key in STATS:
                        if key in tip and tip[key] is not None:
                            next_attr[key] = max(0, next_attr[key] + _parse_signed(tip[key]))
                else:
                    raise ValueError('missing survivalInfo')
                _check_day(nxt.get('currDay'), day)
                if _parse_nonneg(nxt.get('curQ'), 10, allow_str=True) != index + 1:
                    raise ValueError('progress')
                if nxt.get('question') is not None and _parse_questions(nxt['question'], j.ctx) != progress['ids']:
                    raise ValueError('questions')
                aresult = _parse_nonneg(nxt.get('aresult'), 10, allow_str=True)
                nxt = dict(nxt, aresult=aresult)
            else:
                if not isinstance(tip, dict) or 'aresult' not in reply:
                    raise ValueError('missing result')
                if 'curQ' in reply and _parse_nonneg(reply['curQ'], 10, allow_str=True) != index + 1:
                    raise ValueError('progress')
                if 'currDay' in reply:
                    _check_day(reply['currDay'], day)
                aresult = _parse_nonneg(reply['aresult'], 10, allow_str=True)
                base_point = 0 if current.get('curPoint') is None else _parse_nonneg(current['curPoint'], allow_str=True)
                gain = 0 if 'integral' not in tip or tip['integral'] is None else _parse_signed(tip['integral'])
                nxt = dict(current, curQ=index + 1, aresult=aresult, curPoint=max(0, base_point + gain))
                next_attr = dict(zip(STATS, progress['stats']))
                for key in STATS:
                    if key in tip and tip[key] is not None:
                        delta = _parse_signed(tip[key])
                        next_attr[key] = max(0, next_attr[key] + delta)
            continuing = _in_progress(nxt['aresult'])
            if continuing and index == 9:
                raise ValueError('terminal')
            j.details.append(f'第 {index+1} 题选 {option}')
            if isinstance(tip, dict) and 'integral' in tip and tip['integral'] is not None:
                j.note('本题积分', _parse_signed(tip['integral']))
            if 'curPoint' in nxt and nxt['curPoint'] is not None:
                j.note('累计积分', _parse_nonneg(nxt['curPoint'], allow_str=True))
            if has_rewards(reply):
                j.read_rewards(reply)
            if continuing:
                score, route = plan(nxt, next_attr)
                if route != expected or progress['stats']!=expected_stats or (
                        isinstance(tip,dict) and tip.get('integral') is not None and _parse_signed(tip['integral'])!=expected_gain):
                    j.details.append(f'根据实际属性调整剩余路线，预计再得 {score} 分')
            else:
                progress['ended'] = True
                j.details.append('本局已结束，未重开。')
        except (Condition, TypeError, ValueError, KeyError) as exc:
            _trace_shape(
                j.ctx, 'SurvivalAnswerRejected', step=index, reason=type(exc).__name__,
                keys=sorted(str(k) for k in reply.keys())[:16],
                tipType=type(tip).__name__,
                tipKeys=sorted(str(k) for k in tip.keys())[:16] if isinstance(tip, dict) else [],
            )
            j.details.append('答题回执与进度不符，已停止，未重试。')
            raise Uncertain() from exc

    j.add('读取并继续生存大冒险 · '+weekday,begin)
    for i in range(start,10):
        j.add(f'生存大冒险 · 第 {i+1} 题',lambda i=i:answer(i))
