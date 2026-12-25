"""Real task state and original wanted/start/battle/handover workflows."""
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
    # Job.battle refreshes the selected record after the final phase.
    active,old,day=task_state(j.ctx)
    actual=active_by_id(active).get(task_id)
    if task_id in (day if row['taskClass']=='2' else old):
        j.details.append('任务已在完成记录中，不再重复交付')
        return True,None
    if is_ready(actual):
        handover(j,task_id)
        return True,None
    required,current=progress(row,actual)
    if actual is None or required is None or current is None or current>=required:
        j.details.append('未确认任务可交付或剩余进度，已停止本项')
        raise Condition('StateUnverified')
    if current<=previous:
        j.details.append(f'任务进度未增加（{previous} → {current}），已停止本项')
        raise Condition('ConditionNotMet')
    return False,current

def daily_quota(ctx):
    try:
        level=wire_integer(field(ctx.scene,'vipLevel'),8)
        player=ctx.record.get('p1')
        if not isinstance(player,dict):return None
        maximum=daily_quest_limit(wire_integer(player.get('level'),10000), level)
        data=ctx.record.get('task')
        if not isinstance(data,dict):return None
        completed=ids(data.get('dailyTasks'))
        used=wire_integer(data.get('dailyTasksNum'),10000)
        if (len(completed)!=len(set(completed)) or len(completed)>used or
            any(TASKS.get(i,{}).get('taskClass')!='2' for i in completed)):
            return None
        return dict(used=used,maximum=maximum)
    except (Condition,TypeError,ValueError):
        return None

def handover(j,task_id):
    previous=len(j.reward_parts)
    j.act('scene.taskHandler.handoverTask',{'taskId':task_id},'reward')
    # Report only this handover, excluding any earlier battle drops.
    if len(j.reward_parts)==previous:
        text='交付奖励明细未读取'
    else:
        rewards=j.reward_parts[-1]
        text='交付回执未列出物品' if not rewards else '交付奖励 '+ '、'.join(
            f"{r['name']} × {r['quantity']}" for r in rewards)
    row=TASKS.get(task_id)
    if row and row['taskClass'] in ('1','2'):
        ids={row['rewardId'+str(i)] for i in range(1,8)}
        if len(ids)==1 and int(row['rewardId1'])>0:
            j.quest_receipt=dict(taskId=task_id,rewardId=int(row['rewardId1']),
                items=merge([rewards]) if len(j.reward_parts)>previous else None)
    prefix='；'.join(j.details)
    available=245-len(prefix)
    if available>20 and len(j.details)<8:
        j.details.append(text if len(text)<=available else text[:available-1]+'…')

def complete(j,task_id,accepted=False,done=False):
    row=TASKS.get(task_id)
    if row is None:raise Condition('StateUnverified')
    if j.definition['kind']=='quest' and j.options['taskAction']=='accept':
        if accepted:raise Condition('AlreadyCompleted')
        j.act('scene.taskHandler.startTask',{'taskId':task_id});return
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
    tracked=row['taskClass'] in ('1','2')
    actual=active_by_id(task_state(j.ctx)[0]).get(task_id) if tracked and accepted else None
    required,current=progress(row,actual)
    if tracked and accepted and required is not None and (actual is None or current is None or current>=required):
        j.details.append('无法核实已接任务的剩余进度，请刷新任务列表')
        raise Condition('StateUnverified')
    if not accepted:j.act('scene.taskHandler.startTask',{'taskId':task_id})
    old=j.settings['doNotClear'];j.settings['doNotClear']=False
    try:
        if not tracked:
            for _ in range(max(1,min(10000,int(row['targetNum'])))):j.battle(phases,entrance)
            handover(j,task_id)
            return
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
    doubles=ids(branch.get('doubleReward'))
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
    current=active_by_id(task_state(ctx)[0])
    normal,reply=wanted_data(ctx)
    result=[overview_group(ctx,normal,reply,False,current)]
    # Optional tab failures do not invalidate a verified normal group. Actions
    # always make a separate lookup and require the complete selected group.
    try:
        if shenyu_available(ctx,normal):
            data,reply=wanted_data(ctx,True)
            result.append(overview_group(ctx,data,reply,True,current))
    except (Condition,Uncertain,TimeoutError):
        pass
    return result

def wanted(j,shenyu=False,selected=None):
    require_wanted(j.ctx, shenyu)
    current=active_by_id(task_state(j.ctx)[0])
    data,_=wanted_data(j.ctx,shenyu)
    maximum,used,choices,completed,doubles=wanted_group(j.ctx,data,shenyu,current)
    pending=[i for i in current if i not in completed and wanted_definition(i,shenyu)]
    if used>=maximum and not pending:raise Condition('AlreadyCompleted')
    selector=j.values.get('target',0)
    filters={1:{'挑战化蛇'},2:{'捉拿大盗'},3:{'挑战化蛇','捉拿大盗'}}
    chosen=[i for i in choices if i not in completed and wanted_definition(i,shenyu) and (selector==0 or TASKS[i]['name'] in filters.get(selector,set()))]
    if selected is not None:
        if selected in completed:raise Condition('AlreadyCompleted')
        if selected not in chosen:
            j.details.append('指定悬赏已不在当前列表，未改做其他任务')
            raise Condition('ConditionNotMet')
        chosen=[selected]
    # A double-reward acceptance consumes two slots. Already accepted tasks
    # have already been counted, even if the new list no longer shows them.
    if pending:
        chosen=[i for i in chosen if i in pending]
        if not chosen:
            j.details.append("请先完成已经接取的同类悬赏，未接取新任务")
            raise Condition("ConditionNotMet")
    else:
        affordable=[i for i in chosen if used+1+(i in doubles)<=maximum]
        if chosen and not affordable:raise Condition('NoAvailableAttempts')
        chosen=affordable
    if not chosen:raise Condition('ConditionNotMet')
    actual=current.get(chosen[0])
    complete(j,chosen[0],actual is not None,is_ready(actual))

def overview(ctx):
    active,old,day=task_state(ctx);by_id=active_by_id(active)
    out=[]
    level=wire_integer(ctx.record.get('p1',{}).get('level'),10000)
    passed = prerequisite_ids(ctx.record)
    for identity,row in TASKS.items():
        group={'1':'side','2':'daily'}.get(row['taskClass'])
        if group is None:continue
        if int(row['level'])>level or identity in (old if group=='side' else day):continue
        if passed is not None and any(int(mid) > 0 and int(mid) not in passed
                                      for mid in row['perDungeonId'].split(';')):
            continue
        pre=int(row['preTaskId'])
        if pre>1 and pre not in old and identity not in by_id:continue
        actual=by_id.get(identity)
        done=is_ready(actual)
        required,current=progress(row,actual)
        if row['isClose']=='1' and actual is None:continue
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
        for n in range(count):j.add(f'核对并完成下一项悬赏 · 第{n+1}项',lambda:wanted(j,op=='wanted-shenyu'))
        return
    selected=j.values['taskId']
    group='daily' if op=='quest-daily' else 'side'
    rows=[r for r in overview(j.ctx) if r['group']==group and (selected==0 or r['id']==selected)]
    def run(identity):
        active,old,day=task_state(j.ctx)
        if identity in (day if group=='daily' else old):raise Condition('AlreadyCompleted')
        current=active_by_id(active).get(identity)
        complete(j,identity,current is not None,is_ready(current))
    for row in rows:j.add(row['name'],lambda identity=row['id']:run(identity))
