"""Real task state and original wanted/start/battle/handover workflows."""
from contextlib import contextmanager
from daily_runtime import Condition,Uncertain,wire_integer,config,merge,RULES,SPECIAL_ENTRANCES
from daily_operations import field
from resource_projection import wire_uint,MAX_EXACT,daily_quest_limit
from eligibility import check_feature_eligibility, prerequisite_ids

TASKS={int(r['id']):r for r in config('tasktype')}

def ids(rows):
    if rows is None:return []
    if not isinstance(rows,list) or len(rows)>5000:raise Condition('StateUnverified')
    result=[]
    for r in rows:
        value=r.get('taskId') if isinstance(r,dict) else r
        result.append(wire_integer(value,4294967295))
    return result

def task_state(ctx):
    # TaskListVo.buildFromObject is fed the current record's taskInfo array;
    # completed branch and daily IDs have separate source arrays.
    record=ctx.record;data=record.get('task')
    if not isinstance(data,dict):
        trace = getattr(getattr(getattr(ctx, 'session', None), 'daily_tasks', None), 'trace', None)
        if callable(trace):
            trace('TaskStateRejected', hasTask='task' in record, taskType=type(data).__name__)
        raise Condition('StateUnverified')
    active=data.get('curTasks')
    if active is None:active=[]
    if not isinstance(active,list) or len(active)>5000:raise Condition('StateUnverified')
    return active,ids(data.get('oldTasks',[])),ids(data.get('dailyTasks',[]))

# Only quest classes which describe a challenge may use a dungeon route.
# For crafting, joining an alliance and skill progression dungeonId is a UI destination.
def manual_goal(row):
    return row['taskClass'] in ('1','2') and row['taskType'] not in ('0','1','3','9','10')

def active_by_id(active):
    result={}
    for row in active:
        if not isinstance(row,dict):raise Condition('StateUnverified')
        identity=wire_integer(row.get('taskId'),4294967295)
        if not identity or identity in result:raise Condition('StateUnverified')
        result[identity]=row
    return result

def is_ready(actual):
    return actual is not None and wire_integer(actual.get('taskState'),1)==1

def progress(row,actual):
    # Only scalar targets have a single unambiguous counter.
    required=int(row['targetNum'])
    key={'0':'dungeonCnt','1':'mobKilled'}.get(row['taskType'])
    if key is None or required<2 or row['taskClass'] not in ('1','2'):return None,None
    if actual is None:return required,0
    if is_ready(actual):return required,required
    values=actual.get('taskData')
    if not isinstance(values,dict):return required,None
    try:return required,wire_integer(values.get(key),required)
    except Condition:return required,None

def after_quest_round(j,task_id,row,previous):
    # Job.battle already refreshed this save. Allow one late task push
    # before stopping on missing or stagnant progress, never another fight.
    for wait in (0,0.6):
        _capture_tasks(j.ctx,wait)
        if not wait and j.ctx.record.get('task') is None:continue
        active,old,day=task_state(j.ctx)
        actual=active_by_id(active).get(task_id)
        if task_id in (day if row['taskClass']=='2' else old):
            j.details.append('任务已在完成记录中，不再重复交付')
            return True,None
        if is_ready(actual):
            handover(j,task_id)
            return True,None
        required,current=progress(row,actual)
        if current is not None and previous<current<required:return False,current
    if actual is None or required is None or current is None or current>=required:
        j.details.append('未确认任务可交付或剩余进度，已停止本项')
        raise Condition('StateUnverified')
    j.details.append(f'任务进度未增加（{previous} → {current}），已停止本项')
    raise Condition('ConditionNotMet')

def daily_quota(ctx):
    try:
        level=wire_integer(field(ctx.scene,'vipLevel'),8)
        player=ctx.record.get('p1')
        if not isinstance(player,dict):return None
        maximum=daily_quest_limit(wire_integer(player.get('level'),10000), level)
        data=ctx.record.get('task')
        if not isinstance(data,dict):return None
        completed=ids(data.get('dailyTasks'))
        used=wire_integer(data.get('dailyTasksNum',ctx.record.get('dailyTasksNum')),10000)
        if (len(completed)!=len(set(completed)) or len(completed)>used or
            any(TASKS.get(i,{}).get('taskClass')!='2' for i in completed)):
            return None
        return dict(used=used,maximum=maximum)
    except (Condition,TypeError,ValueError):
        return None

def _start_task(j,task_id):
    if TASKS[task_id]['taskClass']=='2':
        quota=daily_quota(j.ctx)
        if quota is not None and quota['used'] >= quota['maximum']:
            raise Condition('NoAvailableAttempts',detail='今日新接日常任务的次数已用完，已跳过接取。')
    def check(reply):
        # taskData is repeated. A side quest may activate other tasks too.
        # Keep old receipts with no ID, but require a unique match whenever
        # the response identifies the assignment.
        data=reply.get('taskData')
        if 'taskId' in reply and wire_uint(reply['taskId'])!=task_id:
            j.details.append('接取回执的任务编号不符，未进入关卡')
            raise Uncertain()
        if data is None or data==[]:return
        if (not isinstance(data,list) or len(data)>5000 or
                any(not isinstance(r,dict) or not wire_uint(r.get('taskId')) for r in data)
                or sum(wire_uint(r['taskId'])==task_id for r in data)!=1
                or TASKS[task_id]['taskClass'] in ('3','4') and wire_uint(data[0]['taskId'])!=task_id):
            j.details.append('接取回执的任务编号不符或不唯一，未进入关卡')
            raise Uncertain()
    j.act('scene.taskHandler.startTask',{'taskId':task_id},check_receipt=check)

def handover(j,task_id):
    previous=len(j.reward_parts)
    row=TASKS.get(task_id)
    def check(reply):
        # TaskRewardCmd and TaskWantedMediator.backFunGetReward identify
        # the handed-in task at the top level, before crediting any grants.
        if 'taskId' in reply and wire_uint(reply['taskId'])!=task_id:
            j.details.append('交付回执的任务编号不符，未计入该笔奖励')
            raise Uncertain()
    j.act('scene.taskHandler.handoverTask',{'taskId':task_id},'task',check_receipt=check)
    # Report only this handover, excluding any earlier battle drops.
    if len(j.reward_parts)==previous:
        text='交付奖励明细未读取'
    else:
        rewards=j.reward_parts[-1]
        text='交付回执未列出物品' if not rewards else '交付奖励 '+ '、'.join(
            f"{r['name']} × {r['quantity']}" for r in rewards)
    if row and row['taskClass'] in ('1','2'):
        ids={row['rewardId'+str(i)] for i in range(1,8)}
        if len(ids)==1 and int(row['rewardId1'])>0:
            j.quest_receipt=dict(taskId=task_id,rewardId=int(row['rewardId1']),
                items=merge([rewards]) if len(j.reward_parts)>previous else None)
    prefix='；'.join(j.details)
    available=245-len(prefix)
    if available>20 and len(j.details)<8:
        j.details.append(text if len(text)<=available else text[:available-1]+'…')

@contextmanager
def _wanted_stage(j, stage):
    """Keep the stage when a server rejection supplies no safe explanation."""
    start=len(j.details)
    try:
        yield
    except Condition as exc:
        if exc.code:
            message=f'{stage}被拒绝（代码 {exc.code}），请先刷新悬赏列表'
        else:
            message=stage+'未完成，请核对任务状态'
        j.details.insert(start,message)
        raise
    except Exception as exc:
        why='超时' if isinstance(exc,TimeoutError) else '结果未确认'
        j.details.insert(start,stage+why+'，请先核对游戏记录，勿重复提交')
        raise

def _capture_tasks(ctx, wait=0):
    # A late onSendRecord can arrive while reading the list or immediately
    # after the post-battle refresh. Only drain this save's current scene.
    capture=getattr(getattr(ctx,'session',None),'capture_record',None)
    if capture is not None:
        ctx.validate()
        if wait:
            capture(wait,fields=('task',),wait_for_task_update=True)
        else:
            capture(0,fields=('task',))
        ctx.validate()

def _wanted_current(ctx, wait=0):
    _capture_tasks(ctx,wait)
    return active_by_id(task_state(ctx)[0])

def _complete_wanted(j, task_id, row, accepted, done):
    action=j.options['taskAction'] if j.definition['kind']=='quest' else 'complete'
    if action=='accept' and accepted:
        raise Condition('AlreadyCompleted',detail='已接取本条悬赏，未重复接取。')
    if action=='claim' and not done:
        raise Condition('ConditionNotMet',detail='本条悬赏尚不可交付，请先完成任务。')
    mid=int(row['dungeonId'])
    target=int(row['targetId'])
    phases=[mid]
    if action=='complete' and not done:
        if mid not in RULES or RULES[mid].get('continuation') or row['targetNum']!='1':
            raise Condition('SelectionUnavailable',detail='当前悬赏缺少已核实的挑战路线，未开始挑战。')
        # TaskType 13002 starts at the north shore. Only its linked hidden
        # boss is the task target. Keep both clears in one MaterialTrial.
        if task_id==13002:
            room=RULES.get(target,{})
            if ((mid,target)!=(100013,100014) or room.get('continuation') is not True
                    or room.get('previousMap')!=mid):
                raise Condition('SelectionUnavailable',detail='狂暴深崖的首领路线未核实，请在游戏内完成。')
            phases.append(target)
        elif mid!=target:
            raise Condition('SelectionUnavailable',detail='悬赏目标与入口不一致，未开始挑战。')
    if not accepted and not done:
        with _wanted_stage(j,'接取'):
            _start_task(j,task_id)
    if action=='accept':
        j.details.append('已接取，本次不挑战或交付')
        return
    if not done:
        old=j.settings['doNotClear']
        try:
            j.settings['doNotClear']=False
            with _wanted_stage(j,'副本挑战'):
                j.battle(phases)
        finally:
            j.settings['doNotClear']=old
        # A successful dungeon settlement alone doesn't mark the assignment
        # ready. TaskListVo.complete sets taskState=1 for that exact taskId.
        with _wanted_stage(j,'战后核对'):
            actual=_wanted_current(j.ctx).get(task_id) if isinstance(j.ctx.record.get('task'),dict) else None
            if not is_ready(actual):
                actual=_wanted_current(j.ctx,0.6).get(task_id)
            if actual is None:
                raise Condition('StateUnverified',detail='战后未找到原悬赏，未交付。请刷新悬赏列表。')
            if not is_ready(actual):
                if task_id==13002:
                    raise Condition('ConditionNotMet',detail='狂暴深崖首领战结算后，悬赏仍未显示可交付。请在游戏内核对进度。')
                raise Condition('ConditionNotMet',detail='原悬赏尚未显示可交付，未重复挑战。请刷新后核对进度。')
    with _wanted_stage(j,'交付'):
        handover(j,task_id)

def complete(j,task_id,accepted=False,done=False):
    row=TASKS.get(task_id)
    if row is None:raise Condition('StateUnverified')
    if row['taskClass'] in ('3','4'):
        return _complete_wanted(j,task_id,row,accepted,done)
    if j.definition['kind']=='quest' and j.options['taskAction']=='accept':
        if accepted:raise Condition('AlreadyCompleted')
        _start_task(j,task_id);return
    if j.definition['kind']=='quest' and j.options['taskAction']=='claim':
        if not done:raise Condition('ConditionNotMet')
        handover(j,task_id);return
    if done:
        handover(j,task_id);return
    if manual_goal(row):
        j.details.append('请在游戏内完成'+row['targetDescribe']+'，然后重新读取任务列表并交付')
        raise Condition('ConditionNotMet')
    mid=int(row['dungeonId'])
    if mid<=0:raise Condition('ConditionNotMet')
    if mid not in RULES:raise Condition('SelectionUnavailable')
    # Task targets may need several complete clears. Never substitute a
    # non-clearing material run for the task's completion requirement.
    routes=[e for e in SPECIAL_ENTRANCES.values() if (e['phases'][0]==mid or e['phases'][-1]==mid) and e.get('kind') not in ('materials','second-art')]
    target=int(row['targetId']);route=next((e for e in routes if target in e['phases']),routes[0] if routes else None)
    phases=route['phases'] if route else [mid];entrance=route['controlId'] if route else 0
    # 魔音幽谷 counts clears of the boss room, never entry alone.
    if task_id == 110071:
        room = RULES.get(target, {})
        if route or not room.get('mainlineRoom') or room.get('previousMap') != mid:
            raise Condition('SelectionUnavailable')
        phases = [mid, target]
    # Reuse the full audited nightmare entry for daily and side tasks.
    if not route and row['taskClass'] in ('1','2') and RULES[mid].get('phases'):
        phases=RULES[mid]['phases']
        if phases[0]!=mid or any(phase not in RULES for phase in phases):
            raise Condition('SelectionUnavailable')
    actual=active_by_id(task_state(j.ctx)[0]).get(task_id) if accepted else None
    required,current=progress(row,actual)
    if accepted and required is not None and (actual is None or current is None or current>=required):
        j.details.append('无法核实已接任务的剩余进度，请刷新任务列表')
        raise Condition('StateUnverified')
    if not accepted:_start_task(j,task_id)
    old=j.settings['doNotClear'];j.settings['doNotClear']=False
    try:
        start=current or 0
        if required is not None:j.details.append(f'开始进度 {start}/{required}')
        for _ in range((required or 1)-start):
            j.battle(phases,entrance)
            finished,current=after_quest_round(j,task_id,row,current or 0)
            if finished:return
        raise Condition('StateUnverified')
    finally:j.settings['doNotClear']=old

def require_wanted(ctx, shenyu):
    ok, _, detail = check_feature_eligibility(ctx.record, 'wanted-shenyu' if shenyu else 'wanted')
    if not ok:
        raise Condition('ConditionNotMet', detail=detail if shenyu else '悬赏任务需角色达到 26 级开放。')


def wanted_data(ctx,shenyu=False):
    require_wanted(ctx, shenyu)
    if shenyu:
        reply=ctx.query('scene.taskHandler.lookupShenYuWantedTask',{'force':0})
    else:
        reply=ctx.query('scene.taskHandler.lookupWantedTask',{'isRefresh':1})
    data=reply.get('taskList')
    if shenyu and data is None and isinstance(reply.get('shenyu'),dict):
        data=reply
    if not isinstance(data,dict):raise Condition('StateUnverified')
    return data,reply

def shenyu_available(ctx,data):
    return check_feature_eligibility(ctx.record, 'wanted-shenyu')[0]

def wanted_group(ctx,data,shenyu,current):
    completed=set(ids(data.get('completeList')))
    branch=data.get('shenyu') if shenyu else data
    if not isinstance(branch,dict):raise Condition('StateUnverified')
    vip=wire_integer(field(ctx.scene,'vipLevel'),8)
    maximum=6 if vip>=(7 if shenyu else 1) else 5
    used=wire_integer(branch.get('freeCnt') if shenyu else data.get('wantedDayNum'),10000)
    source=branch.get('tasks') if shenyu else data.get('taskIdList')
    if shenyu and isinstance(source,dict):
        if len(source)>1000:raise Condition('StateUnverified')
        source=list(source)
    choices=ids(source)
    # TaskWantedView reads the shared taskList.doubleReward. Only a normal
    # acceptance debits an extra slot; Shenyu debits once on handover.
    doubles=ids(data.get('doubleReward'))
    for values in (choices,doubles):
        if len(set(values))!=len(values) or 0 in values or any(i>2147483647 for i in values):
            raise Condition('StateUnverified')
    # checkTaskId restores assignments that disappeared on a list refresh.
    for identity in current:
        if wanted_definition(identity,shenyu) and identity not in completed and identity not in choices:
            choices.append(identity)
    if len(choices)>1000:raise Condition('StateUnverified')
    return maximum,used,choices,completed,doubles

def countdown(reply):
    now=wire_uint(reply.get('now'),MAX_EXACT)
    if now and now>=1000000000000:
        return 86400000-(now+8*3600000)%86400000
    duration=wire_uint(reply.get('remainTime'),MAX_EXACT)
    return duration if duration is not None and duration>10000 else None

def wanted_definition(identity,shenyu):
    task=TASKS.get(identity)
    return task if task and task["taskClass"]==("4" if shenyu else "3") else None

def overview_group(ctx,data,reply,shenyu,current):
    maximum,used,choices,completed,doubles=wanted_group(ctx,data,shenyu,current)
    rows=[]
    for identity in choices:
        task=wanted_definition(identity,shenyu)
        status=('claimed' if identity in completed else 'ready' if is_ready(current.get(identity))
                else 'accepted' if identity in current else 'open')
        rows.append(dict(id=identity,name=task['name'] if task else '未收录任务',
                         target=task['targetDescribe'] if task else '',known=task is not None,status=status))
    group=dict(group='shenyu' if shenyu else 'normal',maximum=maximum,used=used,rows=rows)
    if doubles:group['doubleRewardIds']=doubles
    remaining=countdown(reply)
    if remaining is not None:group['remainTimeMs']=remaining
    return group

def wanted_overview(ctx):
    normal,normal_reply=wanted_data(ctx)
    # Optional tab failures do not invalidate a verified normal group. Actions
    # always make a separate lookup and require the complete selected group.
    divine=None
    try:
        if shenyu_available(ctx,normal):
            divine=wanted_data(ctx,True)
    except (Condition,Uncertain,TimeoutError):
        pass
    # A task push can arrive during either lookup. Use the same current-save
    # observation for both tabs, just as execution does after its fresh lookup.
    current=_wanted_current(ctx)
    result=[overview_group(ctx,normal,normal_reply,False,current)]
    if divine is not None:
        try:
            result.append(overview_group(ctx,*divine,True,current))
        except Condition:
            pass
    return result

_WANTED_FILTERS=((),('挑战化蛇',),('捉拿大盗',),('挑战化蛇','捉拿大盗'))

def _wanted_filter(j,shenyu):
    selector=j.values.get('target',0)
    if type(selector) is not int or not 0<=selector<len(_WANTED_FILTERS) or shenyu and selector!=0:
        raise Condition('SelectionUnavailable',detail='悬赏类型无效，请重新选择。')
    return _WANTED_FILTERS[selector]

def _wanted_names(identities):
    # Names only come from the local TaskType table, never a server message.
    names=list(dict.fromkeys(TASKS[i]['name'] for i in identities))
    return '、'.join(names[:6])+('等' if len(names)>6 else '')

def wanted(j,shenyu=False,selected=None,handled=None):
    # Only a completed batch step records the pre-handover quota. This ledger
    # lives on the current job and cannot be shared across saves or boards.
    if handled is None:
        handled={}
    require_wanted(j.ctx, shenyu)
    group='神域悬赏' if shenyu else '普通悬赏'
    targets=_wanted_filter(j,shenyu)
    with _wanted_stage(j,group+' · 查询列表'):
        data,_=wanted_data(j.ctx,shenyu)
        current=_wanted_current(j.ctx)
        maximum,used,choices,completed,doubles=wanted_group(j.ctx,data,shenyu,current)
        if shenyu and handled and (handled.keys() & current.keys()) - completed:
            # curTasks can still describe the fight just settled. Let late
            # observations arrive before doing one bounded same-save readback.
            current=_wanted_current(j.ctx,0.6)
            if (handled.keys() & current.keys()) - completed:
                j.ctx.refresh()
                data,_=wanted_data(j.ctx,True)
                current=_wanted_current(j.ctx)
            maximum,used,choices,completed,doubles=wanted_group(j.ctx,data,True,current)
            stale=(handled.keys() & current.keys()) - completed
            if stale:
                # A successful handover AND the matching weekly debit are
                # required. Never erase a newly accepted or ambiguous task.
                before,cap=next(reversed(handled.values()))
                if (maximum==cap and used==before+1 and 'tasks' in data['shenyu']
                        and all(is_ready(current[i]) for i in stale)):
                    current={i:r for i,r in current.items() if i not in stale}
    period='本周' if shenyu else '今日'
    remaining=max(0,maximum-used)
    selection=f'指定 #{selected}' if selected is not None else '或'.join(targets) or '全部类型'
    summary=f'{group} · {selection} · {period}剩余 {remaining}/{maximum} 次。'
    if selected in completed:
        raise Condition('AlreadyCompleted',detail=summary+'该任务已交付，未重复操作。')
    pending=[i for i in current if i not in completed and wanted_definition(i,shenyu)]
    if not remaining and not pending:
        raise Condition('NoAvailableAttempts',detail=summary+'免费次数已用完，未购买次数。')
    if not pending and ('tasks' not in data['shenyu'] if shenyu else 'taskIdList' not in data):
        raise Condition('StateUnverified',detail=summary+'未读取到任务名单，请重新查询。')
    if selected is not None and selected not in choices:
        raise Condition('NoMatchingWanted',detail=summary+'指定编号已不在当前榜单，未改做其他任务。请重新选择。')
    open_ids=[i for i in choices if i not in completed]
    known=[i for i in open_ids if wanted_definition(i,shenyu)]
    chosen=[i for i in known if (selected is None or selected==i) and (not targets or TASKS[i]['name'] in targets)]
    # An unchanged assignment after a confirmed handover is not permission
    # to submit the same operation again, even after a list refresh.
    if handled.keys() & set(pending):
        raise Condition('StateUnverified',detail=summary+'仍显示本批已交付的任务。请重新查询，未重复提交。')
    if chosen and all(i in handled for i in chosen):
        raise Condition('StateUnverified',detail=summary+'仅匹配本批已交付的任务。请重新查询，未重新接取。')
    chosen=[i for i in chosen if i not in handled]
    # Both views allow an existing assignment to proceed at the cap.
    if pending:
        chosen=[i for i in chosen if i in pending]
        if not chosen:
            raise Condition('NoMatchingWanted',detail=summary+f'请先处理已接取的「{_wanted_names(pending)}」，未接取新任务。')
    elif not chosen:
        if len(known)!=len(open_ids):
            raise Condition('StateUnverified',detail=summary+'榜单含未收录或类别不符的任务，无法核实匹配情况，请在游戏内查看。')
        if not choices:
            reason='当前榜单为空，请等待榜单自动刷新。'
        elif not open_ids:
            reason='本轮榜单上的任务均已交付，请等待榜单自动刷新。'
        else:
            reason=f'当前未交付的任务有{_wanted_names(known)}，没有匹配项。可改选「全部类型」或等待榜单自动刷新。'
        raise Condition('NoMatchingWanted',detail=summary+reason)
    elif not shenyu and remaining==1:
        chosen=[i for i in chosen if i not in doubles]
        if not chosen:
            raise Condition('NoMatchingWanted',detail=summary+'匹配的均为双倍悬赏，接取需 2 次。未购买次数或改做其他类型。')
    identity=chosen[0]
    j.details.append(f'{group} #{identity} {TASKS[identity]["name"]}')
    actual=current.get(identity)
    with _wanted_stage(j,'核对任务状态'):
        ready=is_ready(actual)
    complete(j,identity,actual is not None,ready)
    if selected is None:
        handled[identity]=(used,maximum)
    return identity

def _requirements(row,accepted,old,level,passed,*,executing=False):
    if row['isClose']=='1' and not accepted:
        return 'ConditionNotMet','此任务已关闭，当前存档未接取，未开始执行。'
    if level is None:
        return 'StateUnverified','未核实当前角色等级，请重新读取任务。'
    if int(row['level'])>level:
        return 'ConditionNotMet',f"未解锁，需角色达到 {row['level']} 级，当前 {level} 级。"
    required=[int(mid) for mid in row['perDungeonId'].split(';') if int(mid)>0]
    if passed is None and required and not accepted and executing:
        return 'StateUnverified','未核实前置关卡通关记录，请重新读取当前存档。'
    if passed is not None:
        for mid in required:
            if mid not in passed:
                name=RULES.get(mid,{}).get('name',f'关卡 #{mid}')
                return 'ConditionNotMet',f'未解锁，需先通关「{name}」（#{mid}）。'
    pre=int(row['preTaskId'])
    if pre>1 and pre not in old and not accepted:
        return 'ConditionNotMet',f'未解锁，需先完成前置任务 #{pre}。'
    return None

def overview(ctx):
    active,old,day=task_state(ctx);by_id=active_by_id(active)
    out=[]
    level=wire_integer(ctx.record.get('p1',{}).get('level'),10000)
    passed = prerequisite_ids(ctx.record)
    for identity,row in TASKS.items():
        group={'1':'side','2':'daily'}.get(row['taskClass'])
        if group is None:continue
        if identity in (old if group=='side' else day):continue
        if _requirements(row,identity in by_id,old,level,passed):continue
        actual=by_id.get(identity)
        done=is_ready(actual)
        required,current=progress(row,actual)
        rewards={row['rewardId'+str(n)] for n in range(1,8)}
        reward=int(next(iter(rewards))) if len(rewards)==1 else None
        out.append(dict(id=identity,name=row['name'],group=group,accepted=actual is not None,completed=done,
                        description=row['describe'],target=row['targetDescribe'],manual=manual_goal(row),
                        rewardId=reward if reward and reward>0 else None,required=required,progress=current))
    return out

def build(j,op):
    if op in ('quest-wanted','quest-shenyu'):
        selected=j.values['taskId']
        shenyu=op=='quest-shenyu'
        task=wanted_definition(selected,shenyu)
        if task is None:raise Condition('SelectionUnavailable')
        action={'accept':'仅接取','complete':'完成并交付','claim':'仅交付'}[j.options['taskAction']]
        j.add(f"{task['name']} · #{selected} · {action}",lambda:wanted(j,shenyu,selected))
        return
    if op in ('wanted','wanted-shenyu'):
        vip=wire_integer(field(j.ctx.scene,'vipLevel'),8);count=6 if vip>=(7 if op=='wanted-shenyu' else 1) else 5
        handled={}
        stopped=False
        def next_wanted():
            nonlocal stopped
            if stopped:
                raise Condition('StateUnverified',detail='本批悬赏已停止，请刷新任务列表后再执行。')
            stopped=True
            wanted(j,op=='wanted-shenyu',handled=handled)
            stopped=False
        label='或'.join(_wanted_filter(j,op=='wanted-shenyu')) or '全部类型'
        for n in range(count):j.add(f'核对并完成下一项悬赏 · {label} · 第{n+1}项',next_wanted)
        return
    selected=j.values['taskId']
    group='daily' if op=='quest-daily' else 'side'
    def run(identity):
        # A plan is shared across saves. Recheck the exact task in the
        # current save; absence from the visible list is not a completion.
        _capture_tasks(j.ctx)
        try:
            active,old,day=task_state(j.ctx)
            current=active_by_id(active).get(identity)
        except Condition:
            raise Condition('StateUnverified',detail='未核实当前存档的任务记录，请刷新任务列表。') from None
        if identity in (day if group=='daily' else old):
            raise Condition('AlreadyCompleted',detail=f'当前存档已有任务 #{identity} 的交付记录。')
        player=j.ctx.record.get('p1')
        level=wire_uint(player.get('level'),10000) if isinstance(player,dict) else None
        gate=_requirements(TASKS[identity],current is not None,old,level,prerequisite_ids(j.ctx.record),executing=True)
        if gate:raise Condition(gate[0],detail=gate[1])
        complete(j,identity,current is not None,is_ready(current))
    if selected:
        row=TASKS.get(selected)
        if row is None or row['taskClass']!=('2' if group=='daily' else '1'):
            raise Condition('SelectionUnavailable',detail='指定任务编号不适用于所选任务类别，请重新选择。')
        j.add(row['name'],lambda:run(selected))
        return
    rows=[r for r in overview(j.ctx) if r['group']==group]
    if not rows:
        raise Condition('ConditionNotMet',detail='当前存档没有可执行的对应任务，请核对解锁条件和完成记录。')
    for row in rows:j.add(row['name'],lambda identity=row['id']:run(identity))
