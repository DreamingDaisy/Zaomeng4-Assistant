"""Prepared, bounded daily workflows using fixed original-client operations.

No user-supplied route, Python, expression, item price or battle payload is
accepted. Native selectors were evaluated offline into daily-operations.json.
"""
import copy,json,time,uuid,math
from pathlib import Path
from collections import Counter
from datetime import datetime,timezone,timedelta
from material_trial import MaterialTrial,MAP_RULES,SPECIAL_ENTRANCES,ITEM_NAMES,is_bag_space_rejection
from point_costs import price_for,observe_charge
from reward_decoding import decode_rewards, review_grant
from resource_projection import wire_uint,history_counts,merge_balances
from eligibility import check_map_eligibility
import west_reward

DATA=json.loads(Path(__file__).with_name('daily-operations.json').read_text(encoding='utf-8'))
DEFINITIONS={(d['kind'],d['definitionId']):d for d in DATA['definitions']}
CASES={(r['definitionId'],r['target'],r['mode']):r['battles'] for r in DATA['cases']}
RULES=MAP_RULES|{r['mapId']:r for r in DATA['extraMaps']}
def config(name):return json.loads(Path(__file__).with_name('daily-config-'+name+'.json').read_text(encoding='utf-8'))

def rejection_reason(reply):
    # Only fixed classifications are exposed, never arbitrary server text,
    # identifiers, request bodies, session tokens or inventory contents.
    if is_bag_space_rejection(reply):return '背包空间不足，请腾出格子后再试'
    texts=[str(reply.get(k,'')).lower() for k in ('error','message','msg') if isinstance(reply.get(k),str)]
    for markers,label in [
        (('未通关','未通过前置','前置关'), '前置关通关条件未满足'),
        (('未解锁','not unlocked'), '关卡尚未解锁'),
        (('次数','no attempts'), '可用挑战次数不足'),
        (('体力','stamina'), '体力不足'),
        (('已在副本','already in'), '当前仍处于副本中'),
        (('不在副本','副本状态'), '当前副本状态不匹配'),
        (('结算','怪物信息','monster','校验'), '服务器未接受本次结算数据'),
        (('非法','invalid'), '服务器判定请求参数或状态无效')]:
        if any(m in t for m in markers for t in texts):return label
    return '服务器未提供可识别的拒绝原因'

def _guardian_failure(label, result, failed, settling=False):
    from material_trial import CREATE, SETTLE
    route = SETTLE if settling else CREATE
    failure = next((row for row in reversed(failed) if row[0] == route), None)
    reason = result.get('error')
    capacity = result['guardianCapacity']
    def slots(key, name):
        free = capacity[key+'Free']
        available = f'剩余 {free} 格' if free is not None else '剩余未核实'
        return f'{name}预留 {capacity[key+"Required"]} 格，{available}'
    summary = '入场前'+'。'.join(slots(key, name) for key, name in (('feather','羽毛背包'),('item','道具背包'))
                             if capacity[key+'Required'])+'。'
    if not settling and not failure and result['status']=='rejected':
        if reason == 'BagSpaceInsufficient':
            return 'InsufficientResources', 0, label+'：预留空间不足，未入场。'+summary+'请手动整理后刷新背包。'
        return 'StateUnverified', 0, label+'：容量未核实，未入场。'+summary+'请刷新背包后核对。'
    # Notification failures must never be misreported as settlement failures.
    detail = label + ('：结算未确认' if settling else '：入场未确认')
    if failure:
        why = '服务器提示背包空间不足' if reason == 'BagSpaceInsufficient' else failure[2]
        detail += f'（服务器代码 {failure[1]}，{why}）'
    outcome = 'InsufficientResources' if reason == 'BagSpaceInsufficient' else 'ConditionNotMet'
    return outcome, failure[1] if failure else 0, detail+'。'+summary+'已停止，未重试。请先核对背包和次数。'

# Fixed additional transport routes; this is also consumed by the worker's
# outer socket allowlist. It never accepts a wildcard or a caller route.
ROUTES=frozenset(('scene.holidayHandler.yunXiaoSign','scene.playerHandler.rewardGiftByFree',
 'scene.holidayHandler.getSurvivalInfo','scene.holidayHandler.beginSurvival','scene.holidayHandler.answerSurvival',
 'scene.copyHandler.getDungeonThemeList','scene.copyHandler.upCopyLevel',
 'scene.leagueHandler.playerDevoteLeague','league.leagueHandler.getLeagueInfo1','league.leagueHandler.getUserLeagueInfo','scene.leagueHandler.getLeagueWelfare',
 'scene.itemHandler.enterSecretShop','scene.itemHandler.secretShop','scene.itemHandler.generalShop',
 'scene.socialHandler.getSocialInfo','scene.socialHandler.learnSkill',
 'scene.rankDoubleHandler.getCurRecordRankInfo','rank.rankDoubleHandler.getRivalInfo','scene.rankDoubleHandler.beginBattle','scene.rankDoubleHandler.endBattle','scene.rankDoubleHandler.findCurArenaNum',
 'scene.rankHandler.getCurRecordRankInfo','rank.rankHandler.getRivalInfo',
 'scene.rankHandler.beginBattle','scene.rankHandler.endBattle','scene.playerSecondHandler.getNpcChangeInfo',
 'scene.rankPetHandler.getCurRecordRankInfo','rank.rankPetHandler.getRivalInfo','scene.rankPetHandler.beginBattle','scene.rankPetHandler.endBattle',
 'scene.playerSecondHandler.getTreasures','scene.playerSecondHandler.cancelTreasuresCd','scene.playerSecondHandler.updateSailingInfo','scene.playerSecondHandler.getSailingInfo','scene.playerSecondHandler.getSailingReward',
 'scene.roleRankHandler.getAllTop1','scene.roleRankHandler.criticiseTop1Like','scene.playerSecondHandler.addCollectPower','scene.equipSecondHandler.oneKeyDisassembledFeather',
 'scene.taskHandler.lookupWantedTask','scene.taskHandler.lookupShenYuWantedTask','scene.taskHandler.startTask','scene.taskHandler.handoverTask','scene.taskHandler.commitActivityTask',
 'scene.playerFourthHandler.getFishProgressReward','scene.playerFourthHandler.fishing','scene.playerFourthHandler.beginComposeSeed','scene.playerFourthHandler.endComposeSeed',
 'scene.holidayHandler.getGridActiveInfoNew','scene.holidayHandler.goGrid','scene.holidayHandler.answerYuanxiao','scene.holidayHandler.cloudLadder','scene.holidayHandler.DragonBoatGame','scene.playerThirdHandler.integralGet','scene.holidayHandler.midAutumnActivity','scene.holidayHandler.getHolidayRedPacketReward',
 'scene.holidayHandler.getEliminateActInfo','scene.holidayHandler.startEliminate','scene.holidayHandler.useBallEliminate',
 'scene.playerThirdHandler.getTimeGiftInfo','scene.playerSecondHandler.getCurDateTime','scene.playerThirdHandler.returnTime',
 'scene.playerHandler.saveClientStore'))

DICE_KEYS = {'dice-4399':4399, 'dice-9981':9981, 'dice-2026':2026}

def system_settings(record):
    """Private V59.6 RecordNewManager data. Never export the settings blob."""
    store = record.get('clientStore')
    raw = store.get('SYS_SET') if isinstance(store, dict) else None
    if not isinstance(raw, str) or not 0 < len(raw) <= 32768:
        return None
    def unique(pairs):
        result = dict(pairs)
        if len(result) != len(pairs):
            raise ValueError('ambiguous settings')
        return result
    try:
        obj = json.loads(raw, object_pairs_hook=unique)
        if not isinstance(obj, dict):
            return None
        flag = obj.get('luoXuanNodrop')
        if type(flag) is not int or flag not in (0, 1):
            return None
        json.dumps(obj, allow_nan=False)
        return obj
    except (ValueError, RecursionError):
        return None

class Condition(Exception):
    def __init__(self,outcome='ConditionNotMet',code=0,detail=None):self.outcome=outcome;self.code=code;self.detail=detail
class Uncertain(Exception):pass
def integer(v,maximum=9007199254740991):
    if type(v) not in (int,float) or not math.isfinite(v) or v<0 or v>maximum or int(v)!=v:raise Condition('StateUnverified')
    return int(v)
def wire_integer(value,maximum=4294967295):
    parsed=wire_uint(value,maximum)
    if parsed is None:raise Condition('StateUnverified')
    return parsed

def fresh_game_time(ctx):
    """StartGameCmd uses curRecord.time (epoch ms) for the game clock."""
    ctx.reenter_phase()
    stamp = ctx.record.get('time')
    if stamp is None or stamp == 0:
        # StartGameCmd only replaces the login clock when curRecord.time
        # exists. Never infer server time from an unverified local date.
        clock = getattr(getattr(ctx, 'session', None), 'login_clock', None)
        if clock is None:
            raise Condition('StateUnverified', detail='未读取到服务器时间，未提交操作。')
        stamp = integer(clock[0]) + (time.monotonic() - clock[1]) * 1000
    else:
        stamp = integer(stamp)
    return verified_clock(stamp)

def verified_clock(stamp):
    from activity_calendar import CHINA
    now = datetime.now(CHINA)
    if abs(now.timestamp() * 1000 - stamp) > 60000:
        raise Condition('StateUnverified', detail='未核实服务器时间，未提交操作。')
    server = datetime.fromtimestamp(stamp / 1000, CHINA)
    if server.date() != now.date() or max(server, now) >= now.replace(hour=23, minute=59, second=50, microsecond=0):
        raise Condition('StateUnverified', detail='临近跨日或日期不一致，未提交操作。')
    return server

def read_game_time(ctx):
    """Status commands never leave a save, including when its clock is stale."""
    try:
        return verified_clock(wire_integer(ctx.record.get('time'),9007199254740991))
    except Condition:
        pass
    clock=getattr(ctx.session,'login_clock',None)
    if clock is not None:
        try:
            stamp=wire_integer(clock[0],9007199254740991)
            return verified_clock(stamp+(time.monotonic()-clock[1])*1000)
        except Condition:
            pass
    reply=ctx.query('scene.playerSecondHandler.getCurDateTime',{})
    return verified_clock(wire_integer(reply.get('time'),9007199254740991))

def today():return datetime.now(timezone(timedelta(hours=8))).isoweekday()
def merge(rows):
    totals=Counter()
    for group in rows:
        for r in group:totals[r['itemId']]+=r['quantity']
    if len(totals)>128 or sum(totals.values())>10000:raise Uncertain()
    return [{'itemId':k,'name':ITEM_NAMES.get(str(k),f'未识别物品（{k}）'),'quantity':n} for k,n in totals.items()]

class Context:
    """Memory-only projection and normal authenticated resource refresh."""
    def __init__(self,session):
        self.session=session;self.bound_rid=session.selected;self.bound_record=session.daily_scene.get('curRecord',{}).get('_id')
    def validate(self):
        if self.bound_rid is None or not self.bound_record or self.session.selected!=self.bound_rid or self.session.daily_scene.get('curRecord',{}).get('_id')!=self.bound_record:raise Condition('StateUnverified')
    @property
    def scene(self):return self.session.daily_scene
    @property
    def record(self):return self.scene.get('curRecord',{})
    @property
    def resources(self):return self.session.resources
    def refresh(self):
        self.validate();self.session.read_resources(True);self.validate();return self.resources
    def reenter_phase(self):
        self.validate();self.session.reenter_daily_phase();self.validate();return self.resources
    def receive(self,route,body):
        """Return a bound reply without projecting an unchecked receipt."""
        self.validate()
        reply=self.session.connection.request(route,body)
        self.validate()
        if not isinstance(reply,dict) or type(reply.get('code')) is not int:raise Uncertain()
        if reply['code']!=200:
            from daily_conditions import rejected_condition
            self.session.daily_tasks.trace('DailyRejected',route=route,code=reply['code'],reason=rejected_condition(reply)[1])
        return reply
    def send(self,route,body):
        reply=self.receive(route,body)
        if reply['code']==200:merge_balances(self.scene,getattr(self.session,'resources',None),reply)
        return reply
    def query(self,route,body):
        reply=self.send(route,body)
        if reply['code']!=200:
            from daily_conditions import rejected_condition
            outcome,detail=rejected_condition(reply)
            raise Condition(outcome,reply['code'],detail)
        return reply
    def notice(self,route,body,timeout=None):
        self.validate()
        if timeout is None:reply=getattr(self.session.connection,'notice',self.session.connection.request)(route,body)
        else:reply=self.session.connection.request(route,body,timeout=timeout)
        self.validate()
        if not isinstance(reply,dict) or type(reply.get('code')) is not int:raise Uncertain()
        if reply['code']==200:merge_balances(self.scene,getattr(self.session,'resources',None),reply)
        return reply
    def current_points(self):return integer((self.resources or {}).get('values',{}).get('points'))

class Job:
    def __init__(self,definition,values,options,settings,context,execution_id):
        self.definition=definition;self.values=values;self.options=options;self.settings=settings;self.ctx=context;self.execution_id=execution_id
        self.steps=[];self.points=0;self.souls=0;self.items=0;self.contribution=0
        self.guardian_cleared = False
        self.guardian_halted = False
        self.dice_settings_verified = False
        self.secret_pending = self.secret_stale_bag = False
        self.repeat_blocked = False
        self.result=None;self.confirmed_parts=0;self.reward_parts=[];self.unknown_rewards=0;self.observed_costs=Counter();self.step_points=0;self.point_status='free';self.details=[];self.gains=Counter()
    def note(self,label,value):
        self.details.append(f'{label}：{integer(value)}')
    def add(self,name,fn):
        if len(self.steps)>=10000:raise Condition('ConditionNotMet')
        self.steps.append((name,fn))
    def grant(self,resource,amount):
        self.gains[resource]+=integer(amount)
    def permission(self,resource,amount):
        # Daily soul expenses are enabled by the user's application policy,
        # including saved plans with the former opt-in fields set to false.
        # act() still checks the real balance before sending the operation.
        if resource=='souls':return
        fields={'items':('allowItems','itemLimit',self.items),'souls':('allowSouls','soulBudget',self.souls),'contribution':('allowContribution','contributionBudget',self.contribution)}
        flag,limit,used=fields[resource]
        if not self.options.get(flag) or integer(self.options.get(limit,0))<used+amount:raise Condition('PermissionRequired')
    def point_permission(self,amount):
        if amount<=0:return
        if not self.settings.get('allowPointCurrency') or integer(self.settings.get('pointBudget',0))<self.points+amount:raise Condition('PermissionRequired')
        if self.ctx.current_points()<amount:raise Condition('InsufficientResources')
    def review_rewards(self, issues, stage):
        trace = getattr(getattr(getattr(self.ctx, 'session', None), 'daily_tasks', None), 'trace', None)
        text = review_grant(issues, trace, stage)
        if text and text not in self.details:
            self.details.append(text)

    def read_rewards(self, reply, projection='reward', *, task_id=None):
        issues = set()
        rows, _ = decode_rewards(reply, 'client' if projection == 'reward' else projection,
                                 issues=issues, task_id=task_id)
        if issues:
            self.unknown_rewards += 1
            self.review_rewards(issues, 'task' if projection == 'task' else 'prepared')
        if rows is not None:
            self.reward_parts.append(rows)
    def act(self,route,body,projection=None,points=0,costs=None,*,verify_souls=False,check_receipt=None):
        self.point_permission(points)
        for resource,n in (costs or {}).items():self.permission(resource,n)
        before_souls=integer(self.ctx.resources.get('values',{}).get('souls')) if costs and costs.get('souls') else None
        if before_souls is not None and before_souls<costs['souls']:raise Condition('InsufficientResources')
        before=(self.ctx.resources or {}).get('values',{}).get('points')
        if points:self.point_status='unknown'
        if check_receipt is None:
            reply=self.ctx.send(route,body)
        else:
            # Validate the task/product before applying a wallet or reward
            # from the reply. A failed check follows a submitted operation.
            reply=getattr(self.ctx,'receive',self.ctx.send)(route,body)
            if reply['code']==200:
                try:check_receipt(reply)
                except Condition as exc:raise Uncertain() from exc
                merge_balances(self.ctx.scene,self.ctx.resources,reply)
        # Some daily purchase replies omit the wallet. Re-entering the same
        # save is a normal readback here (arena battle entry defers its wallet
        # readback until after endBattle in daily_competition).
        if points and reply['code']==200 and 'gem' not in reply:
            self.ctx.refresh();reply=dict(reply,gem=self.ctx.current_points())
        if points or 'gem' in reply:
            actual,status,after=observe_charge(reply,before,points)
            if actual is not None:self.points+=actual;self.step_points+=actual
            if status!='free':self.point_status=status
            if after is not None and reply['code']==200:self.ctx.resources['values']['points']=after
        if reply['code']!=200:
            from daily_conditions import rejected_condition
            outcome,detail=rejected_condition(reply);self.details.append(detail)
            raise Condition(outcome,reply['code'])
        self.confirmed_parts+=1
        for resource,n in (costs or {}).items():
            # Reserve configured costs against the cap even if the server omits
            # a balance; only an observed before/after delta is shown as spent.
            setattr(self,resource,getattr(self,resource)+n)
            if resource=='souls' and (verify_souls or type(reply.get('spirit')) in (int,float)):
                from resource_projection import number
                after=number(reply.get('spirit'))
                if verify_souls and after!=before_souls-n:
                    # A successful response alone does not establish the debit.
                    # Read the same record once. Never repeat the purchase.
                    try:
                        self.ctx.reenter_phase()
                        after=number(self.ctx.resources['values'].get('souls'))
                    except Exception:
                        after=None
                    if after is None:
                        self.details.append('神秘商店已返回成功，但余额回读失败，请核对背包，勿重复购买。')
                        raise Uncertain()
                    if after!=before_souls-n:
                        self.details.append(f'神秘商店预计扣除 {n} 灵魂，实际余额差 {before_souls-after}，已停止，请勿重复购买。')
                        raise Uncertain()
                    self.details.append('神秘商店已通过同一存档余额回读确认扣款。')
                if after is None or before_souls-after!=n:raise Uncertain()
                self.observed_costs[resource]+=n;self.ctx.resources['values']['souls']=after
        if projection == 'task':
            self.read_rewards(reply, projection, task_id=body['taskId'])
        elif projection:
            self.read_rewards(reply, projection)
        if self.point_status in ('unknown','mismatch'):raise Uncertain()
        return reply
    def guardian_feathers(self):
        from inventory_actions import FeatherGroup, change_observed, feather_candidates, protection_status
        from inventory_projection import project_feather_bag
        if not self.guardian_cleared:
            raise Condition('AlreadyCompleted', detail='本城门未通关，跳过附带分解。')
        self.guardian_cleared = False
        # battle() refreshed the same save after settlement. A quality-based
        # request cannot exclude individual locked items.
        rows = feather_candidates(project_feather_bag(self.ctx.record.get('featherBag')))
        session = getattr(self.ctx, 'session', None)
        status = (session.inventory_status() if hasattr(session, 'inventory_status')
                  else protection_status(self.ctx.scene.get('user')))
        if status == 'protected':
            raise Condition('AlreadyCompleted', detail='游戏要求二级密码验证，已跳过附带分解。')
        if not rows or status not in ('clear', 'default'):
            raise Condition('AlreadyCompleted', detail='未核实可安全分解的羽毛，已跳过分解。')
        before_id = self.ctx.record.get('_id')
        if not before_id:
            raise Condition('StateUnverified', detail='未核实存档，已跳过附带分解。')
        target = FeatherGroup(copy.deepcopy(self.ctx.record['featherBag']))
        self.act(*target.request())
        try:
            self.ctx.reenter_phase()
            if self.ctx.record.get('_id') != before_id or not change_observed(target, self.ctx.record):
                raise Uncertain()
        except Exception:
            self.details.append('分解已受理，未核实同一存档的剩余羽毛，请检查背包，勿重复分解。')
            raise Uncertain() from None
        self.details.append(f'已核对分解的 {len(rows)} 件羽毛及剩余名单。')

    def battle(self,phases,entrance=0):
        guardian = self.definition['definitionId'] == 'RCP-019'
        self.guardian_cleared = False
        if guardian and self.guardian_halted:
            raise Condition('StateUnverified', detail='本轮守卫须弥山已停止，请先核对背包和次数。')
        if guardian:self.guardian_halted = True
        resources=copy.deepcopy(self.ctx.refresh())
        if not isinstance(resources,dict):raise Condition('StateUnverified')
        from material_trial import FEATHER_IDS, feather_totals
        feather_before = feather_totals(self.ctx.record) if guardian else None
        record_id = self.ctx.record.get('_id') if guardian else None
        feather_gains = Counter()
        feather_checks = []
        free_guardian = guardian and not self.settings.get('allowPointCurrency')
        if guardian:
            if not record_id:
                raise Condition('StateUnverified', detail='无法核对当前存档的背包，未入场。')
            self.guardian_halted = False
            root = phases[0]
            label = SPECIAL_ENTRANCES[entrance]['name']
            session = getattr(self.ctx, 'session', None)
            if root == 2126 and free_guardian:
                if hasattr(session, 'capture_weekly'):
                    session.capture_weekly(target=2127)
                if west_reward.free_reward_exhausted(self.ctx.record):
                    raise Condition('NoAvailableAttempts', detail=label+'本周免费奖励已领，已跳过。')
            ok, error, detail = check_map_eligibility(self.ctx.record, root,
                                                       strict=getattr(session, 'strict_eligibility', False))
            if not ok and error in ('LevelNotMet','PrerequisiteNotMet'):
                outcome = 'NoAvailableAttempts' if self.values.get('target') == 4 else 'ConditionNotMet'
                raise Condition(outcome, detail=label+'尚未解锁，已跳过。'+detail)
        for mid in phases:
            if RULES[mid].get('ownQuotaLimit',0)>0:
                own=next((q for q in resources.get('quotas',[]) if q['id']==mid),None)
                if own is None:raise Condition('StateUnverified')
                if own['remaining']<=0:raise Condition('InsufficientResources')
        trial=MaterialTrial(getattr(getattr(getattr(self.ctx,'session',None),'daily_tasks',None),'trace',lambda *a,**k:None),rules=RULES)
        for phase,mid in enumerate(phases):
            # Native0x426d1b bypasses record re-entry while connected.
            # Successful linked phases stay in the same record scene;
            # wrappers re-enter only for the specific offline error path.
            rule=RULES[mid];quota_id=rule.get('quotaId',mid);quote=0
            quota=next((q for q in resources.get('quotas',[]) if q['id']==quota_id),None)
            if rule.get('quotaLimit',0)>0 and quota is None:
                history=history_counts(self.ctx.record.get('copyHistory'))
                if history is None:raise Condition('StateUnverified')
                pool=rule.get('quotaPool',f'quota:{quota_id}')
                used=sum(history.get(int(i),0) for i in pool.removeprefix('quota:').split(','))
                quota={'id':quota_id,'name':rule['name'],'family':'daily','used':used,'remaining':max(0,rule['quotaLimit']-used),'limit':rule['quotaLimit'],'poolId':pool,'period':rule.get('quotaPeriod','daily'),'usageRecorded':True}
                resources.setdefault('quotas',[]).append(quota)
            if rule.get('settlementProfile')=='three-stars' and quota and quota.get('limit')==1 and quota.get('poolId')==rule['quotaPool'] and quota.get('period')=='daily' and type(quota.get('used')) is int and quota['used']>=1 and quota.get('remaining')==0:
                # A previous partial run may have spent only福星's attempt.
                # Continue to禄星/寿星 instead of ending the whole shortcut.
                self.details.append(rule['name']+'今日次数已用完，继续检查其余目标。')
                raise Condition('NoAvailableAttempts')
            # Shared pool preparations (spiral) pay only at their root.
            covered=rule.get('requiresPrevious')==trial.map_id and trial.status=='confirmed'
            if quota and quota['remaining']<=0 and not covered:
                if free_guardian and mid in (2034,2054,2067):
                    raise Condition('NoAvailableAttempts', detail=label+'今日免费次数已用完，已跳过。')
                quote=price_for(rule,mid) or 0
                if not quote:raise Condition('InsufficientResources')
                self.point_permission(quote)
            # Daily福禄寿 must complete the mini-games rather than inherit
            # the farming draft's default non-clearing mode. Wanted/quest
            # completion already supplies its own clearing mode upstream.
            # Spiral uses the clear-and-claim flow, including for plans saved
            # with the former generic non-clearing default.
            requires_clear=guardian or phases[0]==2007 or rule.get('settlementProfile')=='three-stars'
            non_clear=False if requires_clear else self.settings.get('doNotClear',True)
            run=str(uuid.uuid4());request=dict(runId=run,mapId=mid,doNotClear=non_clear,allowPointCurrency=bool(quote),reserveStamina=self.settings.get('reserveStamina',0))
            if entrance:request['entranceId']=entrance
            if quote:request.update(pointBudget=max(0,self.settings['pointBudget']-self.points),expectedPointCost=quote)
            failed=[]
            def send_phase(route,body):
                reply=self.ctx.send(route,body)
                if reply['code']!=200:failed.append((route,reply['code'],rejection_reason(reply)))
                return reply
            # Native worker waits1s after the record entry before createCopy.
            time.sleep(1)
            session = getattr(self.ctx, 'session', None)
            # A skipped free/locked gate above is harmless. Once attempting
            # entry, require the entire gate and its same-save refresh to finish
            # before another gate or an opted-in disassembly may run.
            if guardian:
                self.guardian_halted = True
                gate = label + ('·三才祖巫' if mid == 2080 else '')
            entered=trial.begin(request,send_phase,resources,notice_send=getattr(self.ctx,'notice',send_phase),
                                record=self.ctx.record, strict=getattr(session, 'strict_eligibility', False),
                                activity_windows=getattr(session,'activity_windows',None),
                                login_clock=getattr(session,'login_clock',None))
            actual=entered.get('pointsSpent');status=entered.get('pointStatus','free')
            if actual is not None:self.step_points+=actual;self.points+=actual
            if status!='free':self.point_status=status
            if entered['status']!='entered':
                if guardian and entered.get('guardianCapacity'):
                    outcome, code, detail = _guardian_failure(gate, entered, failed)
                    if entered['status']=='uncertain':
                        self.details.append(detail)
                        raise Uncertain()
                    raise Condition(outcome, code, detail)
                self.details.append(rule['name']+'：进入未确认'+(f'（服务器代码 {failed[-1][1]}，{failed[-1][2]}）' if failed else '（'+entered.get('error','StateUnverified')+'）'))
                if entered['status']=='uncertain':raise Uncertain()
                raise Condition('InsufficientResources' if entered.get('error') in ('QuotaExhausted','InsufficientStamina','InsufficientPoints','PointBudgetExceeded','BagSpaceInsufficient') else 'ConditionNotMet',failed[-1][1] if failed else 0)
            time.sleep(max(self.settings.get('settlementDelayMs',1000),rule.get('minimumDelayMs',0))/1000)
            settled=trial.settle(run,send_phase)
            if settled['status']!='confirmed':
                if guardian and settled.get('guardianCapacity'):
                    self.details.append(_guardian_failure(gate, settled, failed, settling=True)[2])
                    raise Uncertain()
                self.details.append(rule['name']+'：结算未确认'+(f'（服务器代码 {failed[-1][1]}）' if failed else ''))
                raise Uncertain()
            self.confirmed_parts+=1
            if guardian:
                for drop in settled['drops'] or ():
                    if drop['itemId'] in FEATHER_IDS:
                        feather_gains[drop['itemId']] += drop['quantity']
            if settled['drops'] is None or settled.get('partialDropDetails'):
                self.unknown_rewards += 1
                if guardian and settled['drops'] and trial.drop_issues == {'feather-readback'}:
                    feather_checks.append(rule['name'])
                elif guardian:
                    why='羽毛明细与拾取记录不一致' if 'feather-mismatch' in trial.drop_issues else '部分结算明细未能核对'
                    self.details.append(rule['name']+'：'+why+'，请核对背包。')
            if settled['drops'] is not None:self.reward_parts.append(settled['drops'])
            if self.point_status in ('unknown','mismatch'):raise Uncertain()
        refreshed=self.ctx.refresh()
        if feather_checks:
            # Reuse the normal post-battle refresh. Don't re-enter or replay a
            # fight just to fill in the display, and never infer a new reward.
            after = feather_totals(self.ctx.record)
            if (record_id and self.ctx.record.get('_id') == record_id and
                    feather_before is not None and after is not None and
                    after == feather_before + feather_gains):
                self.unknown_rewards -= len(feather_checks)
                self.details.append('已用同一存档的羽毛背包变化核对拾取明细。')
            else:
                self.details.append('、'.join(feather_checks)+'：羽毛明细待核，请查看背包。')
        if guardian:
            if not isinstance(refreshed,dict) or self.ctx.record.get('_id') != record_id:
                self.details.append('未能核对同一存档的背包，已停止后续城门和分解。')
                return
            self.guardian_halted = False
            self.guardian_cleared = True
    def prepare(self):
        op=self.definition['operation'];key=self.definition['definitionId']
        if op=='dungeon-recipe':
            target=self.values.get('target',0);mode=self.values.get('mode',0);routes=CASES.get((key,target,mode))
            # Legacy tier aliases are kept for historical display, never for an implicit downgrade.
            if key=='RCP-020' and routes and any(
                    prior and prior[0]['phases']==routes[0]['phases']
                    for prior in (CASES.get((key,target,level)) for level in range(mode))):
                routes=None
            if not routes:
                self.add('此目标没有独立的对应阶数，请重新选择',lambda:(_ for _ in ()).throw(Condition('SelectionUnavailable')));return
            # In fixed combinations each component runs once. A map ID is never a repeat count.
            steps_per_run=2 if key=='RCP-019' and self.options.get('disassembleFeathers') else 1
            counts=[]
            for route in routes:
                if route.get('countFromField') is True:
                    count=integer(self.values.get('count'),10000)
                elif route.get('countFromField') is False and route.get('count')==1:
                    count=1
                else:
                    raise Condition('StateUnverified')
                if count<1:raise Condition('StateUnverified')
                counts.append(count)
            if sum(counts)*steps_per_run>10000:raise Condition('ConditionNotMet')
            for route,count in zip(routes,counts):
                for n in range(count):
                    phases=route['phases'];name=' → '.join(RULES[i]['name'] for i in phases)
                    if key == 'RCP-019':
                        name = ' → '.join(SPECIAL_ENTRANCES[route['entranceId']]['phaseNames'])
                    self.add(f'{name} · 第{n+1}次',lambda p=phases,e=route['entranceId']:self.battle(p,e))
                    if key=='RCP-019' and self.options.get('disassembleFeathers'):
                        self.add('分解雪鸟、蓝凫、紫燕之羽',self.guardian_feathers)
            return
        from daily_operations import build
        build(self,op)
    def public_workflow(self):
        return dict(key='prepared:'+self.execution_id,name=self.definition['name'],bindings=[dict(kind=self.definition['kind'],definitionId=self.definition['definitionId'])],steps=[dict(name=n,route='',body={},projection='runtime',delayAfterMs=0) for n,_ in self.steps])
    def execute(self,index,run_id):
        self.confirmed_parts=0;self.reward_parts=[];self.unknown_rewards=0;self.observed_costs=Counter();self.step_points=0;self.point_status='free';self.details=[];self.gains=Counter()
        self.quest_receipt=None
        status='confirmed';code=200;outcome=None
        try:
            if isinstance(self.ctx,Context):self.ctx.validate()
            if self.repeat_blocked:
                raise Condition('StateUnverified',detail='上一次操作未通过核对，本批已停止，未重复提交。')
            windows=getattr(getattr(self.ctx,'session',None),'activity_windows',None)
            if windows is not None:
                from activity_calendar import blocked
                operation=self.definition.get('operation')
                if operation=='cloud-ladder':
                    operation={'BTN-369941437':'spring-ladder','BTN-371026622':'summer-ladder'}[self.definition['definitionId']]
                condition=blocked(windows,operation)
                if condition:
                    self.details.append(condition[1])
                    raise Condition(condition[0])
            self.steps[index][1]()
        except Condition as error:
            status='rejected';code=error.code;outcome=error.outcome
            if error.detail:self.details.append(error.detail)
        except Exception as exc:
            status='uncertain';code=None;outcome='StateUnverified'
            if not self.details:
                why='等待服务器回复超时' if isinstance(exc,TimeoutError) or str(exc)=='TimedOut' else '连接中断或回执无法核实'
                self.details.append(why+'，请先核对游戏记录，勿重复提交。')
        if status!='confirmed' and self.confirmed_parts:outcome='Partial'
        # These workflows repeat one operation. Each unrelated target in a
        # multi-map workflow (e.g. 福禄寿 and 守卫须弥山) keeps its own check.
        if (self.definition.get('operation') in ('spend-souls','arena','pet-arena','likes',*DICE_KEYS)
                and (status=='uncertain' or status=='rejected' and code)):
            self.repeat_blocked=True
            if status=='rejected':
                reason='。'.join(part.rstrip('。') for part in self.details if part)
                message=f'游戏未接受本次操作（代码 {code}），已停止本批同类操作。'
                self.details=[message+(reason+'。' if reason else '')]
        try:rows=merge(self.reward_parts) if self.reward_parts else [] if self.unknown_rewards==0 and status=='confirmed' else None
        except Uncertain:rows=None;self.unknown_rewards+=1
        if status!='confirmed' and rows:outcome='Partial'
        # The desktop journal accepts 256 UTF-16 units, without control characters.
        # Keep a long explanation from invalidating a successful step receipt.
        detail = '；'.join(self.details[:8])
        detail = ''.join(c if c.isprintable() else ' ' for c in detail).strip()
        raw_detail = detail.encode('utf-16-le', errors='replace')
        if len(raw_detail) > 512:
            detail = raw_detail[:510].decode('utf-16-le', errors='ignore') + '…'
        result = dict(questReceipt=self.quest_receipt if status=='confirmed' and rows is not None else None,runId=run_id,workflow='prepared:'+self.execution_id,step=index,status=status,code=code,rewards=rows,outcome=outcome,
            pointsSpent=self.step_points,pointStatus=self.point_status,unknownRewardParts=self.unknown_rewards,partialDropDetails=bool(rows and self.unknown_rewards),
            costs=[dict(resource=k,amount=n) for k,n in self.observed_costs.items()],detail=detail or None,
            gains=[dict(resource=k,amount=n) for k,n in self.gains.items() if n>0])
        if self.repeat_blocked and status=='rejected':
            result['stopSameOperation']=True
        return result

def validate_request(request):
    if set(request)-{'id','command','executionId','kind','definitionId','values','options','settings'}:raise ValueError('daily preparation fields')
    execution=request.get('executionId')
    if not isinstance(execution,str) or str(uuid.UUID(execution))!=execution:raise ValueError('daily preparation identity')
    definition=DEFINITIONS.get((request.get('kind'),request.get('definitionId')))
    if definition is None and (request.get('kind'),request.get('definitionId')) in (
            ('daily','RCP-008'), ('action','BTN-370062314')):
        definition=dict(kind=request['kind'], definitionId=request['definitionId'],
                        name='4399 冒险', operation='dice-4399', fields=[])
    if definition is None:raise ValueError('daily definition')
    values=request.get('values');options=request.get('options');settings=request.get('settings')
    if not isinstance(values,dict) or not isinstance(options,dict) or not isinstance(settings,dict):raise ValueError('daily options')
    fields={f['key']:f for f in definition['fields'] if f['key']!='enabled'}
    if definition['kind']=='quest':fields={'taskId':dict(type='integer',minimum=0)}
    if set(values)!=set(fields):raise ValueError('daily fields')
    for key,f in fields.items():
        value=values[key]
        if type(value) is not int or (f['type']=='integer' and not f.get('minimum',1)<=value<=(4294967295 if key=='taskId' else 10000)):raise ValueError('daily integer')
        if f['type']=='choice' and not any(o['index']==value and not o['isSeparator'] for o in f['options']):raise ValueError('daily selection')
    # The native boundary is a strict allowlist, independent of the WPF validator.
    allowed={'count','challengeCountMode','day','answerMode','answers','allowItems','itemLimit','allowSouls','soulBudget','allowContribution','contributionBudget','allowCooldownPurchase','disassembleFeathers','upgradeDifficulty','petTeam','taskAction'}
    if definition['operation']=='dice-4399':
        mode=options.get('adventureMode')
        if 'adventureMode' in options:
            if (mode not in ('claim-roll','roll','stock','claim-stock') or definition['definitionId']=='BTN-371303363'
                    or ('receiveAlchemyMaterials' in options and 'adventureBoard' not in options)):
                raise ValueError('adventure mode')
            board=options.get('adventureBoard',4399)
            if type(board) is not int or board not in DICE_KEYS.values():
                raise ValueError('adventure board')
            if 'adventureBoard' in options:allowed.add('adventureBoard')
            definition=dict(definition,operation=f'dice-{board}',name=f'{board} 冒险')
            allowed.add('adventureMode')
        elif definition['definitionId']!='BTN-371303363':
            raise ValueError('explicit dice mode required')
    if definition['operation'] in DICE_KEYS and 'receiveAlchemyMaterials' in options:
        allowed.add('receiveAlchemyMaterials')
    if definition['operation']=='secret-shop':
        for flag in ('secretShopFixed', 'secretHighStall'):
            if flag in options:
                allowed.add(flag)
        if 'secretPriceLimit' in options:
            if type(options['secretPriceLimit']) is not int or not 0 <= options['secretPriceLimit'] <= 2147483647:
                raise ValueError('secret shop price cap')
            allowed.add('secretPriceLimit')
    if set(options)!=allowed:raise ValueError('daily option keys')
    if type(options['count']) is not int or not 1<=options['count']<=10000 or type(options['day']) is not int or not 0<=options['day']<=7 or options['answerMode'] not in ('optimal','fixed','manual'):raise ValueError('daily count or mode')
    if not isinstance(options['answers'],list) or len(options['answers'])!=10 or any(type(a) is not int or a not in range(1,5) for a in options['answers']):raise ValueError('daily answers')
    if not isinstance(options['petTeam'],list) or len(options['petTeam'])!=3 or any(not isinstance(p,str) or len(p)>96 or any(ord(c)<32 for c in p) for p in options['petTeam']):raise ValueError('daily pet team')
    if options['taskAction'] not in ('complete','accept','claim'):raise ValueError('daily task action')
    if options['challengeCountMode'] not in ('fixed','available'):raise ValueError('daily challenge count mode')
    for key in allowed-{'adventureBoard','adventureMode','secretPriceLimit','count','challengeCountMode','day','answerMode','answers','itemLimit','soulBudget','contributionBudget','petTeam','taskAction'}:
        if type(options[key]) is not bool:raise ValueError('daily permission')
    for key in ('itemLimit','soulBudget','contributionBudget'):
        if type(options[key]) is not int or not 0<=options[key]<=9007199254740991:raise ValueError('daily budget')
    if type(settings.get('allowPointCurrency')) is not bool or type(settings.get('doNotClear')) is not bool or type(settings.get('pointBudget')) is not int or not 0<=settings['pointBudget']<=2147483647:raise ValueError('daily settings')
    if set(settings)-{'repeatMode','repeatCount','settlementDelayMs','betweenRoundsMs','doNotClear','allowActivityItems','allowPointCurrency','pointBudget','reserveStamina','onInsufficient'}:raise ValueError('daily setting fields')
    for key,low,high in [('settlementDelayMs',1,60000),('betweenRoundsMs',0,60000),('reserveStamina',0,2147483647)]:
        if type(settings.get(key)) is not int or not low<=settings[key]<=high:raise ValueError('daily timing or reserve')
    if settings.get('onInsufficient','skip') not in ('skip','stop'):raise ValueError('daily shortage policy')
    if 'adventureMode' in options and (settings['allowPointCurrency'] or settings['pointBudget'] or
            options['itemLimit']>10000 or
            (options['adventureMode']=='claim-stock' and options['itemLimit']>9999) or
            (options['adventureMode']=='claim-roll' and options['count']>9999)):
        raise ValueError('adventure budget')
    if definition['operation'] in ('yunxiao-sign', 'christmas-gift', 'newyear-gift', 'newyear-double') and (
        options['count'] != 1 or options['day'] or options['allowItems'] or options['itemLimit']
        or settings.get('allowActivityItems') or settings['allowPointCurrency'] or settings['pointBudget']
        or settings.get('repeatCount', 1) != 1 or settings.get('repeatMode', 'fixed') != 'fixed'):
        raise ValueError('event requires a single free claim')
    if definition['operation']=='survival' and (
        options['count']!=1 or options['day']!=0 or options['answerMode']!='optimal'
        or options['answers'] != [1]*10 or options['allowItems'] or options['itemLimit']!=0 or settings.get('allowActivityItems')
        or settings['allowPointCurrency'] or settings['pointBudget'] or settings.get('repeatCount',1)!=1
        or settings.get('repeatMode','fixed')!='fixed'):
        raise ValueError('survival requires one free run today')
    return definition,values,options,settings,execution
