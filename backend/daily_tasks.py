"""Fixed, source-audited free claims. No caller-supplied route or payload.

Both liveness bindings check the same 17 tasks and seven chests. Replies and grants never reach disk.
"""
from collections import OrderedDict
import copy
import json
import uuid
from pathlib import Path
from reward_decoding import decode_rewards, review_grant

FLOWS={r['key']:r for r in json.loads(Path(__file__).with_name('daily-workflows.json').read_text(encoding='utf-8'))}

def rewards(reply,projection):
    return decode_rewards(reply, projection)[0]


MAX_JOBS = 500
MAX_RESULTS = 10000
# Retain compact identities after evicting the relatively large receipt bodies.
# A new session must be established before this ledger could forget a request.
MAX_IDENTITIES = 100000


class SessionHistoryFull(ValueError):
    """No operation was submitted. Do not classify this as a lost reply."""



def weekend_check(session):
    from activity_calendar import CHINA
    from daily_runtime import Context, read_game_time, Condition
    from daily_status import weekend, weekend_observed_at
    from datetime import datetime
    if session is None:
        # Standalone transport fixtures have no live account or scene.
        return datetime.now(CHINA), None
    try:
        ctx = Context(session)
        ctx.validate()
        if ctx.bound_record != session.identities.get(ctx.bound_rid):
            raise Condition('StateUnverified')
    except (Condition, AttributeError, TypeError):
        return None, ('StateUnverified', '周末双倍未提交，无法核实当前存档。请重新进档。')
    try:
        now = read_game_time(ctx)
    except Exception:
        # Only a read could have failed here, never the subsequent claim.
        return None, ('StateUnverified', '周末双倍未提交，未核实服务器时间或临近跨日。请稍后重新同步。')
    try:
        ctx.validate()
        if ctx.bound_record != session.identities.get(ctx.bound_rid):
            raise Condition('StateUnverified')
    except (Condition, AttributeError, TypeError):
        return None, ('StateUnverified', '核对周末双倍期间存档已变化，未提交。请重新进档。')
    # The event card and the actual claim must agree on all three effects.
    state = weekend(ctx.record, now, getattr(session, 'activity_windows', None), weekend_observed_at(ctx))
    if state['state'] == 'active':
        return now, ('AlreadyCompleted', '已核实周末双倍的掉宝率、灵魂和经验均生效，未重复领取。')
    if state['state'] == 'closed':
        return now, ('NotOpen', state['detail'])
    if state.get('claimBlocked'):
        return now, ('StateUnverified', '周末双倍未提交。'+state['detail'])
    return now, None


class DailyTasks:
    def __init__(self,trace=None):
        self.trace=trace or (lambda *args,**kwargs:None)
        self.finished = {}
        self.cache=OrderedDict();self.expired=set();self.active=None;self.next_step=0;self.uncertain=False;self.jobs={}

    def prepare(self,request,session):
        from daily_runtime import validate_request,Job,Context,Condition
        definition,values,options,settings,execution=validate_request(request)
        if self.uncertain or execution in self.finished or 'prepared:' + execution in self.jobs:
            raise ValueError('daily preparation state')
        if len(self.jobs) >= MAX_JOBS or len(self.expired)+len(self.cache) >= MAX_IDENTITIES:
            raise SessionHistoryFull('daily session capacity')
        job=Job(definition,values,options,settings,Context(session),execution)
        try:job.prepare()
        except Condition as error:
            job.steps=[];job.add('核对当前任务条件',lambda outcome=error.outcome,code=error.code,detail=error.detail:(_ for _ in ()).throw(Condition(outcome,code,detail)))
        if not job.steps:
            outcome='NoAvailableAttempts' if definition['operation'] in ('arena','pet-arena') else 'AlreadyCompleted'
            job.add('剩余免费挑战次数已用完' if outcome=='NoAvailableAttempts' else '当前无可执行任务',lambda:(_ for _ in ()).throw(Condition(outcome)))
        self.jobs['prepared:'+execution]=job
        return job.public_workflow()

    def retire(self, execution):
        if self.jobs.pop('prepared:' + execution, None) is not None:
            self.finished[execution] = None

    def execute(self,request,send,session=None):
        if set(request)-{'id','command','runId','executionId','workflow','step'}:raise ValueError('daily arguments')
        for k in ('runId','executionId'):
            value=request.get(k)
            if not isinstance(value,str) or str(uuid.UUID(value))!=value:raise ValueError('daily identity')
        key=request.get('workflow');index=request.get('step')
        if type(index) is not int or not isinstance(key, str):
            raise ValueError('daily selection')
        ident=request['runId'];binding=(request['executionId'],key,index)
        if ident in self.cache:
            old,result=self.cache[ident]
            if old!=binding:raise ValueError('daily identity reused')
            return copy.deepcopy(result)
        if ident in self.expired:raise ValueError('daily receipt expired, replay blocked')
        count=len(FLOWS[key]['steps']) if key in FLOWS else len(self.jobs[key].steps) if key in self.jobs else 0
        if not 0<=index<count:raise ValueError('daily selection')
        if key in self.jobs and key!='prepared:'+request['executionId']:raise ValueError('daily invocation binding')
        if self.uncertain:raise ValueError('daily result unconfirmed')
        if len(self.expired)+len(self.cache) >= MAX_IDENTITIES:
            raise SessionHistoryFull('daily session capacity')
        active=(request['executionId'],key)
        if active!=self.active:
            if index!=0:raise ValueError('daily first step')
            # An execution ID is never restarted under a new step request ID.
            execution=request['executionId']
            if execution in self.finished or ('prepared:'+execution in self.jobs and key!='prepared:'+execution):
                raise ValueError('daily replay')
            self.finished[execution]=None
            # Once another execution starts, an interrupted multi-step job
            # can no longer pass the ordering check and must release its context.
            if self.active is not None:
                self.retire(self.active[0])
            self.active=active;self.next_step=0
        if index!=self.next_step:raise ValueError('daily step order')
        result={'runId':ident,'workflow':key,'step':index,'status':'uncertain','code':None,'rewards':None}
        if len(self.cache) >= MAX_RESULTS:
            oldest = next(iter(self.cache))
            self.expired.add(oldest)
            del self.cache[oldest]
        self.cache[ident]=(binding,result);self.uncertain=True
        if key in self.jobs:
            try:
                result = self.jobs[key].execute(index, ident)
                self.cache[ident] = (binding, result)
                self.uncertain = result['status'] == 'uncertain'
            finally:
                if self.uncertain or index + 1 == count:
                    self.retire(request['executionId'])
            if not self.uncertain:self.next_step+=1
            return copy.deepcopy(result)
        spec=FLOWS[key]['steps'][index]
        # Mark uncertain before a mutating RPC; a lost reply is never retried.
        try:
            if key=='weekend-buff':
                weekend_now,condition=weekend_check(session)
                if condition:
                    result.update(status='rejected',code=0,outcome=condition[0],detail=condition[1])
                    self.next_step+=1;self.uncertain=False
                    return copy.deepcopy(result)
                # Also returned on a timeout or malformed response, without any replay.
                result.update(outcome='StateUnverified',detail='周末双倍领取回执未核实，请在游戏内查看三项加成，勿重复提交。')
            if session is not None and key.startswith('liveness-'):
                from daily_conditions import (active_save, refresh_activity, activity_receipt,
                                              liveness_condition, has_liveness_data)
                from resource_projection import free_item_slots
                if index == 0:
                    self.activity_save = active_save(session)
                    refresh_activity(session, self.activity_save)
                self.uncertain=True
                if active_save(session) != self.activity_save:
                    raise ValueError('activity save changed')
                record=session.daily_scene.get('curRecord',{})
                state=copy.deepcopy(record.get('liveness'))
                condition=liveness_condition(spec,state)
                if not condition and free_item_slots(record) == 0:
                    condition=('InsufficientResources','道具背包已满，请腾出空间后再领取活跃奖励。')
                if condition:
                    outcome,detail=condition
                    # Only skip a preflight with no request. Transport failures,
                    # uncertain receipts and a wholly unreadable ledger still stop.
                    if outcome=='ConditionNotMet':
                        detail=spec['name']+'：'+detail+'已跳过此项。'
                        outcome='LivenessSkipped'
                    elif outcome=='StateUnverified' and has_liveness_data(state):
                        # Keep the missing condition visible in the journal. Only
                        # independent remaining rows can proceed without a claim.
                        result['continueLiveness']=True
                        detail=spec['name']+'：'+detail
                    result.update(status='rejected',code=0,outcome=outcome,detail=detail)
                    self.next_step+=1;self.uncertain=False
                    return copy.deepcopy(result)
            if session is not None and key=='grid-dice':
                from daily_conditions import dice_claim_condition, dice_grant
                condition=dice_claim_condition(send)
                if condition:
                    outcome='NoAvailableAttempts' if condition[0]=='ConditionNotMet' else condition[0]
                    result.update(status='rejected',code=0,outcome=outcome,detail=condition[1])
                    self.next_step+=1;self.uncertain=False
                    return copy.deepcopy(result)
            reply=send(spec['route'],copy.deepcopy(spec['body']))
            if session is not None and key=='grid-dice' and isinstance(reply,dict) and reply.get('code')==200:
                if not dice_grant(reply):
                    result.update(outcome='StateUnverified',detail='免费骰子回执未核实，请核对背包，未重复领取。')
                    return copy.deepcopy(result)
                result['detail']=f"已领取免费骰子 {reply['itemNum']} 枚。未投掷。"
            if (session is not None and key.startswith('liveness-') and isinstance(reply,dict)
                    and type(reply.get('code')) is int and reply['code']==200):
                result.update(outcome='StateUnverified',detail='活跃奖励已提交，未能核实最新积分或存档。已停止领取，请刷新核对，勿重复提交。')
                detail=activity_receipt(session,self.activity_save,state,spec,copy.deepcopy(reply))
                self.uncertain=True
                if detail is None:
                    return copy.deepcopy(result)
                result.pop('outcome')
                result['detail']=detail
        except Exception:
            self.uncertain=True
            return copy.deepcopy(result)
        if not isinstance(reply,dict) or type(reply.get('code')) is not int or not 0<=reply['code']<=2147483647:return copy.deepcopy(result)
        if key=='weekend-buff' and reply['code']==200:
            # ActivityChildMediator.backFunction (34484) reads the buffs
            # collection. A transport success on its own is not a grant.
            from daily_status import inspect_weekend
            received_at = int(weekend_now.timestamp()*1000)
            effects = inspect_weekend(reply, weekend_now, received_at)
            if reply.get('consume') or reply.get('removeItems'):
                result['detail']='周末双倍领取回执包含意外消耗信息，请核对存档，勿重复提交。'
                return copy.deepcopy(result)
            if not effects.complete:
                result['detail']='周末双倍领取回执未能确认全部加成。'+effects.summary()+'请在游戏内核对，勿重复提交。'
                return copy.deepcopy(result)
            if session is not None:
                session.daily_scene['curRecord']['buffs'] = copy.deepcopy(reply['buffs'])
                session.daily_scene['_weekendBuffObservedAt'] = received_at
            result.pop('outcome')
            result['detail'] = '周末双倍领取已核实。'+effects.summary()
        result['code']=reply['code'];result['status']='confirmed' if reply['code']==200 else 'rejected'
        if result['status']=='rejected':
            from daily_conditions import rejected_condition
            outcome,detail=rejected_condition(reply)
            if key=='weekend-buff':
                # An acknowledgement of a previous claim does not tell us
                # whether the three time-limited effects are still active.
                if outcome=='AlreadyCompleted':
                    outcome='StateUnverified'
                    detail='服务器提示已领取或已完成，三项加成是否仍生效请在游戏内核对。'
                elif detail=='服务器未提供可识别的拒绝原因':
                    detail='服务器未说明拒绝原因，请在游戏内核对领取资格和剩余时间。'
                elif detail=='服务器返回了未能识别的提示，原文已隐藏。':
                    detail+='请核对领取资格和剩余时间。'
                detail=f"周末双倍领取被拒（代码 {reply['code']}）。{detail}本次未重试。"
            result.update(outcome=outcome,detail=detail)
            self.trace('DailyRejected',route=spec['route'],code=reply['code'],reason=detail)
        if spec['projection']=='reward':
            for field in ('items','equips','add','reward','item'):
                value=reply.get(field)
                if value is not None:self.trace('DailyRewardShape',stage=field,format=type(value).__name__,count=len(value) if isinstance(value,(list,dict)) else 0)
        if result['status']=='confirmed':
            projection = spec['projection']
            issues = set()
            result['rewards'], partial = decode_rewards(
                reply, 'client' if projection == 'reward' else projection, issues=issues)
            if partial:
                detail = review_grant(issues, self.trace, key)
                # A missing subtotal already travels as null. Keep its minimal
                # wire shape and let the runner count it once, as before.
                if result['rewards']:
                    result.update(unknownRewardParts=1, partialDropDetails=True, detail=detail)
        self.next_step+=1;self.uncertain=False
        return copy.deepcopy(result)
