"""Source-audited daily actions. Each scheduled closure is one journaled operation.

Server state, not static button captions, decides availability. All purchase
prices come from the bundled public client configuration or a current quote.
"""
import json
from datetime import datetime,timezone,timedelta
from daily_runtime import Condition,Uncertain,integer,wire_integer,config,RULES,CASES,fresh_game_time
from eligibility import check_feature_eligibility, check_map_eligibility
from reward_decoding import has_rewards
from material_trial import legacy_uint

def common(key):
    rows=config('common')
    # Common.xml is a single record with named fields.
    row=next((r for r in rows if key in r),None)
    if row is None:raise Condition('StateUnverified')
    return integer(int(row[key]))

def field(obj,key):
    """Read one unambiguous, fixed public-client field from memory-only state."""
    if not isinstance(obj,dict):raise Condition('StateUnverified')
    if key in obj:return obj[key]
    found=[]
    def walk(o,depth):
        if depth>4:return
        if isinstance(o,dict):
            for k,v in o.items():
                if k==key:found.append(v)
                elif isinstance(v,dict):walk(v,depth+1)
    walk(obj,0)
    if len(found)!=1:raise Condition('StateUnverified')
    return found[0]

def add_action(j,name,route,body,projection=None,**kwargs):
    j.add(name,lambda:j.act(route,body,projection,**kwargs))

def select_battles(j,definition,target=0,mode=0,count=1):
    routes=CASES.get((definition,target,mode))
    if not routes:raise Condition('SelectionUnavailable')
    for route in routes:
        for n in range(count):
            p=route['phases'];j.add(' → '.join(RULES[m]['name'] for m in p)+f' · 第{n+1}次',lambda p=p,e=route['entranceId']:j.battle(p,e))

def learn(j):
    now=fresh_game_time(j.ctx)
    info=j.ctx.query('scene.socialHandler.getSocialInfo',{})['info']
    friends=info.get('friends')
    if not isinstance(friends,dict):raise Condition('StateUnverified')
    teacher=next((f for f in friends.values() if isinstance(f,dict) and f.get('type')==1),None)
    if teacher is None:raise Condition('ConditionNotMet')
    stamp=teacher.get('createTime')
    if isinstance(stamp,str) and not stamp.isdecimal():
        try:created=datetime.fromisoformat(stamp.replace('Z','+00:00'))
        except ValueError:raise Condition('StateUnverified')
        if created.tzinfo is None:created=created.replace(tzinfo=timezone(timedelta(hours=8)))
        stamp=int(created.timestamp()*1000)
    elapsed=int(now.timestamp()*1000)-wire_integer(stamp,9007199254740991)
    if elapsed<0:raise Condition('StateUnverified')
    days=elapsed//86400000
    vip=wire_integer(field(j.ctx.scene,'vipLevel'),8)
    rows=[r for r in config('learnskill') if int(r['type'])==1 and int(r['vip'])==vip and int(r['day'])>=days]
    if not rows:raise Condition('StateUnverified')
    selected=min(rows,key=lambda r:int(r['day']));price=int(selected['num'])
    # The original always uses the spirit branch, gem=0.
    j.act('scene.socialHandler.learnSkill',{'learnSkillId':int(selected['id']),'gem':0},costs={'souls':price})

def require_league(j):
    user = j.ctx.scene.get('user')
    if isinstance(user, dict) and 'leagueId' in user:
        identity = user['leagueId']
        if not identity or str(identity).strip() in ('', '0'):
            raise Condition('ConditionNotMet', detail='当前角色尚未加入联盟，未提交联盟操作。')


def donate(j):
    require_league(j)
    j.act('scene.leagueHandler.playerDevoteLeague', {'type':1}, costs={'souls':1000})


def require_feature(ctx, key):
    ok, _, detail = check_feature_eligibility(ctx.record, key)
    if not ok:
        raise Condition('ConditionNotMet', detail=detail)


def league_buff(j,index):
    require_league(j)
    data=j.ctx.query('league.leagueHandler.getLeagueInfo1',{})
    maximum=integer(data['leagueInfo']['numMax'])
    row=next((r for r in config('union') if int(r['numMax'])==maximum),None)
    if row is None:raise Condition('StateUnverified')
    buffs=[int(v) for v in row['buffSceneId'].split(';')]
    person=j.ctx.query('league.leagueHandler.getUserLeagueInfo',{})
    if not isinstance(person.get('userInfo'),dict):raise Condition('StateUnverified')
    used=integer(person.get('unionBuffDayNum',0))
    costs={'contribution':common('consumDevote')} if used>=common('unionBuffDayNum') else None
    reply=j.act('scene.leagueHandler.getLeagueWelfare',{'buffId':buffs[index]},costs=costs)
    if costs and 'totalContribution' in person['userInfo'] and 'contribution' in reply:
        before=integer(person['userInfo']['totalContribution']);after=integer(reply['contribution'])
        if before-after!=costs['contribution']:raise Uncertain()
        j.observed_costs['contribution']+=before-after
    j.ctx.scene['user']['unionBuffDayNum']=used+1

def secret(j):
    require_feature(j.ctx, 'secret-shop')
    # A previous task (notably league donation) may have spent spirit
    # without returning its new balance. Refresh before opening the stall.
    # Further soul purchases use the preceding verified closing balance.
    if not j.souls:
        try:
            j.ctx.reenter_phase()
        except Exception:
            j.details.append('神秘商店购买前无法核实同一存档的余额，未提交购买。')
            raise Uncertain() from None
        require_feature(j.ctx, 'secret-shop')
    data=j.ctx.query('scene.itemHandler.enterSecretShop',{})
    stalls=data.get('stallData')
    if not isinstance(stalls,(list,dict)):
        j.details.append('神秘商店未返回可核对的摊位列表。');raise Condition('StateUnverified')
    rows=stalls.values() if isinstance(stalls,dict) else stalls
    # Public client39783 converts both IDs to integers before looking up its
    # catalog. The gateway can return decimal strings for these identifiers.
    def wire_id(value):
        try:return legacy_uint(value)
        except ValueError:raise Condition('StateUnverified')
    row=next((r for r in rows if isinstance(r,dict) and wire_id(r.get('stallId'))==1),None)
    if row is None:raise Condition('ConditionNotMet')
    # Current slot data is a quote. Unknown currency is never assumed free.
    goods_id=wire_id(row.get('goodsId'))
    quote=next((r for r in config('shopitem') if int(r['id'])==goods_id),None)
    if quote is None:
        j.details.append('当前摊位商品编号未能匹配公开商店配置。');raise Condition('StateUnverified')
    price=max(0,int(quote['consumeSpirit']));points=max(0,int(quote['consumePointTicket']))
    j.act('scene.itemHandler.secretShop',{'type':1,'stallId':1},costs={'souls':price} if price else None,points=points,verify_souls=True)
    j.read_rewards({'items':[{'id':int(quote['itemId']),'count':int(quote['num'])}]})

def maze(j,n):
    if n>1:
        # EndShow's success callback subtracts Common.cancelMazeCD spirit.
        j.act('scene.playerSecondHandler.cancelTreasuresCd',{},costs={'souls':common('cancelMazeCD')})
    reply=j.act('scene.playerSecondHandler.getTreasures',{'openNum':n})
    if 'item' in reply:j.read_rewards({'items':[reply['item']]})
    else:j.read_rewards(reply)

def sailing(j):
    j.battle([5110])
    j.act('scene.playerSecondHandler.updateSailingInfo',{'p2':{},'p1':{},'completed':1,'sailingLayer':3,'pickItems':{}})
    j.ctx.query('scene.playerSecondHandler.getSailingInfo',{})
    j.act('scene.playerSecondHandler.getSailingReward',{},'reward')

def likes(j):
    data=j.ctx.query('scene.roleRankHandler.getAllTop1',{}).get('data')
    if not isinstance(data,dict):raise Condition('StateUnverified')
    # The original hard-codes an author's UID. Use an actual current top rank,
    # from the official rank response, rather than retaining that hidden target.
    from resource_projection import wire_uint
    for _,row in sorted(data.items()):
        uid=wire_uint(row.get('uid')) if isinstance(row,dict) else None
        if uid:
            j.act('scene.roleRankHandler.criticiseTop1Like',{'uid':uid})
            return
    raise Condition('ConditionNotMet')

def spend(j):
    row=config('shop')[0];price=int(row['consumeSpirit'])
    reply=j.act('scene.itemHandler.generalShop',{'num':1,'type':0,'goodsId':45},costs={'souls':price})
    # Purchase acknowledgement is not a bag replacement. Report the fixed
    # purchased item only when the server confirms the exact goods and count.
    if reply.get('goodsId')==45 and reply.get('goodsNum')==1:
        j.read_rewards({'items':[{'id':int(row['itemId']),'count':1}]})
    else:j.read_rewards(reply)

def activity(j,route,body,projection=None):
    reply=j.act(route,body,projection)
    if 'yuanxiaoCoin' in reply:j.note('当前元宵积分',reply['yuanxiaoCoin'])
    if 'score' in reply:j.note('本次积分',reply['score'])
    if projection is None and has_rewards(reply):j.read_rewards(reply)
    return reply

def theme(j):
    require_feature(j.ctx, 'theme')
    reply=j.ctx.query('scene.copyHandler.getDungeonThemeList',{})
    identity=wire_integer(reply.get('id'))
    row=next((r for r in config('dungeonthemelist') if int(r['id'])==identity),None)
    if row is None:raise Condition('NotOpen')
    target=j.values['target'];maps=[int(m) for m in row['dungeon'].split(';')]
    if target>=len(maps) or maps[target] not in RULES:raise Condition('StateUnverified')
    j.battle([maps[target]])

RESET_LEVELS={int(r['id']):int(r['level']) for r in config('timerepeat')}
RESET_DAYS=frozenset(map(int,next(r['timeWeekReset'] for r in config('common') if 'timeWeekReset' in r).split(';')))
RESET_TOTAL=common('timeRepeatNum')

def reset_ids(raw,*,initial=False):
    if initial and isinstance(raw,str) and len(raw)<=64:
        raw=raw.split(',') if raw else []
    if not isinstance(raw,list) or len(raw)>RESET_TOTAL:raise Condition('StateUnverified')
    ids=[wire_integer(i) for i in raw]
    if len(set(ids))!=len(ids) or not set(ids)<=RESET_LEVELS.keys():raise Condition('StateUnverified')
    return ids

def time_boat_status(ctx,now):
    player=ctx.record.get('p1')
    if not isinstance(player,dict):raise Condition('StateUnverified')
    level=wire_integer(player.get('level'),10000)
    gift=ctx.query('scene.playerThirdHandler.getTimeGiftInfo',{}).get('timeGift')
    if not isinstance(gift,dict):raise Condition('StateUnverified')
    ids=reset_ids(gift.get('returnTimeList'),initial=True)
    weekday=now.isoweekday()%7
    return dict(open=weekday in RESET_DAYS,weekday=weekday,total=RESET_TOTAL,used=len(ids),
                remaining=RESET_TOTAL-len(ids),resetIds=ids,playerLevel=level,observedAt=int(now.timestamp()*1000))

def time_reset(j):
    from pathlib import Path
    import json
    resets=json.loads(Path(__file__).with_name('daily-resets.json').read_text(encoding='utf-8'))
    identity=resets[j.definition['definitionId']]
    # V59.6 TimeRepeatView.isCan matches getServeDate().day against timeWeekReset.
    now=fresh_game_time(j.ctx)
    if now.isoweekday()%7 not in RESET_DAYS:
        raise Condition('NotOpen', detail='时光之舟仅在每周五、周六、周日开放重置（北京时间），今天未开放。')
    status=time_boat_status(j.ctx,now)
    if identity in status['resetIds']:raise Condition('AlreadyCompleted')
    if not status['remaining']:raise Condition('NoAvailableAttempts')
    if status['playerLevel']<RESET_LEVELS[identity]:raise Condition('ConditionNotMet')
    reply=j.act('scene.playerThirdHandler.returnTime',{'id':identity})
    try:
        updated=reset_ids(reply.get('returnTimeList'))
        if wire_integer(reply.get('id'))!=identity or set(updated)!=set(status['resetIds'])|{identity}:
            raise Condition('StateUnverified')
    except Condition as exc:
        j.details.append('重置回执与请求不符，请在游戏内核对，未重试。')
        raise Uncertain() from exc

def free_event(j, op):
    from activity_calendar import blocked, YX_START, YX_DAYS
    now = fresh_game_time(j.ctx)
    condition = blocked(j.ctx.session.activity_windows, op, now)
    if condition:
        raise Condition(condition[0], detail=condition[1])
    record = j.ctx.record
    if op == 'yunxiao-sign':
        # ItemNode.updateView: signed 0 today, 1 makeup, 2 disabled.
        # StartGameCmd initializes the record first, then user account data.
        offset = (now.date() - YX_START).days
        if not 0 <= offset < YX_DAYS:
            raise Condition('NotOpen', detail='今日没有云霄免费签到。')
        key = f'{now.year}/{now.month}/{now.day}'
        for source in (record, j.ctx.scene.get('user')):
            if not isinstance(source, dict):
                raise Condition('StateUnverified')
            state = source.get('yxSign', {})
            if not isinstance(state, dict) or not isinstance(state.get('signDay', {}), dict):
                raise Condition('StateUnverified')
            if state.get('signDay', {}).get(key):
                raise Condition('AlreadyCompleted', detail='今日云霄已签到。')
        reply = j.act('scene.holidayHandler.yunXiaoSign', {'id':offset+1, 'signed':0})
        state = reply.get('yxSign')
        if (not isinstance(state, dict) or not isinstance(state.get('signDay'), dict)
                or not state['signDay'].get(key)):
            j.details.append('未确认当日签到标记，请在游戏内核对，未重试。')
            raise Uncertain()
        j.ctx.scene['user']['yxSign'] = state
        grant = reply
    else:
        # ShengDanGift.setConfigVo uses only activeId. Its separate buyMall
        # button uses childId and must never be invoked for the login gift.
        observation = getattr(getattr(j.ctx.session, 'connection', None), 'gift_observation', None)
        active = observation.read(record['_id']) if observation else record.get('activeList')
        if not isinstance(active, dict):
            raise Condition('StateUnverified', detail='未读到礼包领取记录，未提交。')
        keys = ('1468', f"{record['_id']}_1468")
        if any(active.get(k) in (1, '1') for k in keys):
            raise Condition('AlreadyCompleted', detail='圣诞奇遇礼包已领取。')
        if any(active.get(k, 0) != 0 for k in keys):
            raise Condition('StateUnverified')
        reply = j.act('scene.playerHandler.rewardGiftByFree', {'activeId':1468})
        # ActivityAloneProxy.getRewardBack parses a JSON string in error.
        try:
            grant = json.loads(reply['error'])
            if not isinstance(grant, dict) or str(grant.get('activeId')) not in keys:
                raise ValueError()
        except (KeyError, TypeError, ValueError) as exc:
            j.details.append('未确认圣诞奇遇礼包编号，请在游戏内核对，未重试。')
            raise Uncertain() from exc
        active[str(grant['activeId'])] = 1
    if grant.get('consume') or grant.get('removeItems'):
        raise Uncertain()
    j.read_rewards(grant)


def upgrade_difficulty(j, mid):
    ok, _, detail = check_map_eligibility(j.ctx.record, mid)
    if not ok:
        raise Condition('ConditionNotMet', detail=detail)
    j.act('scene.copyHandler.upCopyLevel', {'copyId':mid})


def build(j,op):
    count=j.options['count']
    if op in ('yunxiao-sign', 'christmas-gift'):
        j.add(j.definition['name'], lambda: free_event(j, op))
        return
    if op=='survival':
        from daily_survival import build as survival
        return survival(j)
    if op in ('arena','pet-arena'):
        from daily_competition import build as arena
        return arena(j,op)
    if op.startswith('wanted') or op.startswith('quest-'):
        from daily_quests import build as quests
        return quests(j,op)
    if op=='eliminate':
        from daily_eliminate import play
        for n in range(count):j.add(f'神马大作战 · 第{n+1}次',lambda:play(j))
        return
    if op=='forum':
        # Executed by a dedicated official-origin WebView2 step in the desktop.
        j.add('论坛签到（官方网页会话）',lambda:(_ for _ in ()).throw(Condition('PermissionRequired')))
        return
    if op=='three-stars':
        for mid in (2003,2020,2046):
            if j.options['upgradeDifficulty']:j.add('提升'+RULES[mid]['name']+'难度',lambda m=mid:upgrade_difficulty(j,m))
            j.add(RULES[mid]['name'],lambda m=mid:j.battle([m]))
        return
    if op=='spiral-five':
        # The shortcut selects 2008,2009,2010,2011,2012 after the 2007
        # entrance. It is five different targets once, not target 0 five times.
        for target in range(5):select_battles(j,'RCP-016',target=target,count=1)
        return
    if op=='rescue-npc':
        for mid in (2002,2014,2022):j.add(RULES[mid]['name'],lambda m=mid:j.battle([m]))
        return
    if op=='maze':
        for n in (1,2,3):j.add(f'迷宫礼包 · 第{n}份',lambda n=n:maze(j,n))
        return
    if op=='sailing':
        for n in range(min(count,common('sailingRewardMax'))):j.add(f'航海礼包 · 第{n+1}次',lambda:sailing(j))
        return
    if op=='theme':
        for n in range(j.values.get('count',count)):j.add(f'本期主题第{j.values["target"]+1}项 · 第{n+1}次',lambda:theme(j))
        return
    if op=='fish-notes':
        for qid in range(9001,9007):add_action(j,f'领取垂钓任务 {qid}','scene.taskHandler.commitActivityTask',{'qId':qid},'reward')
        for p in ('2','4','5'):add_action(j,f'领取垂钓进度 {p}','scene.playerFourthHandler.getFishProgressReward',{'progress':p},'reward')
        return
    if op=='fishing':
        for n in (6,1,2):add_action(j,f'深海垂钓 · 类型{n}','scene.playerFourthHandler.fishing',{'index':n},'reward',costs={'items':1})
        return
    if op=='summer-points':
        for n in range(101,106):add_action(j,f'领取暑期积分 {n}','scene.playerThirdHandler.integralGet',{'id':n})
        return
    for n in range(count):
        name=j.definition['name']+(f' · 第{n+1}次' if count>1 else '')
        if op=='league-donate':j.add(name,lambda:donate(j))
        elif op.startswith('league-'):j.add(name,lambda i={'league-health':0,'league-magic':1,'league-drop':2,'league-attack':3}[op]:league_buff(j,i))
        elif op=='learn':j.add(name,lambda:learn(j))
        elif op=='secret-shop':j.add(name,lambda:secret(j))
        elif op=='likes':j.add(name,lambda:likes(j))
        elif op=='bread':add_action(j,name,'scene.playerSecondHandler.addCollectPower',{'itemId':165100001},costs={'items':1})
        elif op=='spend-souls':j.add(name,lambda:spend(j))
        elif op=='time-reset':j.add(name,lambda:time_reset(j))
        elif op=='yuanxiao':j.add(name,lambda:activity(j,'scene.holidayHandler.answerYuanxiao',{'answer':0,'qId':1}))
        elif op=='cloud-ladder':add_action(j,name,'scene.holidayHandler.cloudLadder',{},'reward')
        elif op=='dragon-boat':j.add(name,lambda:activity(j,'scene.holidayHandler.DragonBoatGame',{}))
        elif op=='moon-cake':j.add(name,lambda:activity(j,'scene.holidayHandler.midAutumnActivity',{}))
        elif op=='red-packet':add_action(j,name,'scene.holidayHandler.getHolidayRedPacketReward',{'id':'','type':0},'reward')
        elif op.startswith('dice-'):add_action(j,name,'scene.holidayHandler.goGrid',{'gridKey':int(op.split('-')[1])},'dice',costs={'items':1})
        elif op=='compose-seed':
            def seed():
                j.act('scene.playerFourthHandler.beginComposeSeed',{'gem':0})
                reply=activity(j,'scene.playerFourthHandler.endComposeSeed',{'index':9})
                if isinstance(reply.get('composeSeed'),dict) and 'points' in reply['composeSeed']:j.note('当前灵液',reply['composeSeed']['points'])
            j.add(name,seed)
        else:raise ValueError('daily operation is not implemented')
