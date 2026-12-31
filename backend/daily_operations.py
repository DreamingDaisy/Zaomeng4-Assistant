"""Source-audited daily actions. Each scheduled closure is one journaled operation.

Server state, not static button captions, decides availability. All purchase
prices come from the bundled public client configuration or a current quote.
"""
import json
from datetime import datetime,timezone,timedelta
from daily_runtime import Condition,Uncertain,integer,wire_integer,config,RULES,CASES,fresh_game_time,DICE_KEYS,system_settings
from eligibility import check_feature_eligibility, check_map_eligibility
from reward_decoding import has_rewards, decode_rewards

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
    info=person.get('userInfo')
    user=j.ctx.scene.get('user')
    if not isinstance(info,dict) or not isinstance(user,dict):
        raise Condition('StateUnverified')
    # V59.6 UnionMediator 19934 permits an omitted first-use counter. Never
    # let a sparse or older reply undo known use from this save (25055).
    used=max((wire_integer(source['unionBuffDayNum']) for source in (person,info,user,j.ctx.record)
              if 'unionBuffDayNum' in source),default=0)
    expected=common('consumDevote') if used>=common('unionBuffDayNum') else 0
    before=wire_integer(info['totalContribution'],9007199254740991) if 'totalContribution' in info else None
    if expected and before is None:
        raise Condition('StateUnverified', detail='未读取到联盟贡献余额，未提交额外领取。')
    if expected and before<expected:
        raise Condition('InsufficientResources', detail='联盟贡献不足，未提交额外领取。')
    reply=j.act('scene.leagueHandler.getLeagueWelfare',{'buffId':buffs[index]},
                costs={'contribution':expected} if expected else None)
    user['unionBuffDayNum']=used+1
    if not expected and 'contribution' not in reply:
        return
    # contribution is the remaining balance, including zero. Record the
    # observed debit rather than assuming that the configured fee was paid.
    try:
        after=wire_integer(reply.get('contribution'),9007199254740991)
    except Condition:
        after=None
    if before is None or after is None:
        j.details.append('联盟增益已受理，贡献余额未核实。请在游戏内核对，勿重复领取。')
        raise Uncertain()
    debit=before-after
    if debit>0:
        j.observed_costs['contribution']+=debit
    if debit!=expected:
        j.details.append(f'联盟增益预计消耗 {expected} 贡献，实际余额差 {debit}。请核对，勿重复领取。')
        raise Uncertain()

def check_shop_row(j, name, goods_id):
    windows=getattr(getattr(j.ctx,'session',None),'activity_windows',None)
    if windows is not None and goods_id not in windows.get(name,()):
        raise Condition('StateUnverified',detail='商品配置未能与本地报价核对，未提交购买。请检查游戏版本。')


def _secret_liveness(ctx):
    # V59.6 EveryDayListView 39936/39944 reads tasks[7].progress.
    # Capture only this scene's push, including a just-completed purchase.
    from resource_projection import wire_uint
    capture = getattr(getattr(ctx, 'session', None), 'capture_record', None)
    if capture:
        capture(0.4, fields=('liveness',))
    state = ctx.record.get('liveness')
    tasks = state.get('tasks') if isinstance(state, dict) else None
    if isinstance(tasks, dict):
        row = tasks.get('7', tasks.get(7))
    elif isinstance(tasks, list):
        rows = [t for t in tasks if isinstance(t, dict) and wire_uint(t.get('id')) == 7]
        row = rows[0] if len(rows) == 1 else None
    else:
        return None
    if not isinstance(row, dict) or wire_uint(row.get('id', 7)) != 7:
        return None
    if wire_uint(row.get('isCompleted')) == 1:
        return 3
    return wire_uint(row.get('progress'))


def _secret_progress(j, data, live, daily):
    # ShopChildView 40042 / ShopItemStall 40080. secretStallNum is
    # remaining standard purchases, whereas vipInfo holds extra uses spent.
    from resource_projection import wire_uint
    base = common('shenmiShopBuyNum')
    left = wire_uint(data.get('secretStallNum'), base)
    if 'secretStallNum' in data and left is None:
        raise Condition('StateUnverified', detail='神秘商店今日剩余次数异常，未提交购买。')
    vip = j.ctx.record.get('vipInfo')
    used = wire_uint(data.get('vipSecretStallNum', vip.get('secretStallNum', 0)
                             if isinstance(vip, dict) else None), 5)
    level = wire_uint((j.ctx.scene.get('user') or {}).get('vipLevel'), 8)
    if level == 0:
        used = 0
    bought = base - left + (used or 0) if left is not None else None
    progress = max((n for n in (live, bought) if n is not None), default=None)
    if daily and progress is not None and progress >= 3:
        raise Condition('AlreadyCompleted', detail='今日神秘商店已购满 3 次，未追加购买。')
    if left == 0:
        if level is None or used is None:
            raise Condition('StateUnverified', detail='普通次数已用完，未核实额外次数，未提交购买。')
        # VIP.xml stallNum is 0 at level 0 and 5 at levels 1–8.
        if level == 0 or used == 5:
            raise Condition('NoAvailableAttempts', detail='神秘商店今日购买次数已用完，未购买额外次数。')
    if daily and progress is None:
        raise Condition('StateUnverified', detail='未读取到今日神秘商店次数或活跃进度，未自动补买。')
    if hasattr(j, '_secret_previous'):
        old_live, old_bought = j._secret_previous
        advanced = any(a is not None and b is not None and a > b
                       for a, b in ((live, old_live), (bought, old_bought)))
        if daily:
            # A slow counter catching up to the other counter is not
            # evidence of a further purchase.
            advanced = progress > max(n for n in (old_live, old_bought) if n is not None)
        if not advanced:
            raise Condition('StateUnverified', detail='上次购买后余次和活跃进度均未确认变化，已停止，勿重复购买。')
    return live, bought


def _secret_quote(j, stalls):
    # ShopChildView 40053 maps stallId to a display slot but goodsId
    # directly to ShopItem.id (1991). A closed stall is not a price quote.
    from resource_projection import wire_uint
    if not isinstance(stalls, (list, dict)) or len(stalls) > 32:
        raise Condition('StateUnverified', detail='神秘商店未返回可核对的摊位列表，未提交购买。')
    slots, skipped = {}, []
    for row in (stalls.values() if isinstance(stalls, dict) else stalls):
        stall = wire_uint(row.get('stallId')) if isinstance(row, dict) else None
        if not stall or stall > 6:
            if row:
                skipped.append('摊位编号无效')
            continue
        if stall in slots:
            skipped.append(f'{stall}号摊位重复')
            slots[stall] = None
            continue
        goods = wire_uint(row.get('goodsId'))
        if goods is None and row.get('goodsId') not in (None, ''):
            skipped.append(f'{stall}号商品编号无效')
        slots[stall] = goods
    session = getattr(j.ctx, 'session', None)
    windows = getattr(session, 'activity_windows', None)
    verified = windows.get('secret-offers') if isinstance(windows, dict) else None
    quotes = {int(r['id']): r for r in config('shopitem')}
    limit = j.options.get('secretPriceLimit', 0)
    wallet = integer(j.ctx.resources.get('values', {}).get('souls'))
    choices, over, points, empty = [], [], [], []
    for stall, goods in sorted(slots.items()):
        if not goods:
            empty.append(str(stall))
            continue
        label = f'{stall}号商品#{goods}'
        quote = quotes.get(goods)
        if not quote:
            skipped.append(label + '未收录')
            continue
        if session is not None and (not verified or goods not in verified):
            reason = '缺少本次报价表' if verified is None else '本次无可核价商品' if not verified else '本次报价未匹配'
            skipped.append(label + reason)
            continue
        # Stall.xml maps 1001..1048 to slot 1, 2001..2048 to slot 2,
        # etc. Only slots 1–5 have spirit offers. Slot 6 uses tickets.
        if goods // 1000 != stall:
            skipped.append(label + '与摊位不符')
            continue
        price, tickets = int(quote['consumeSpirit']), int(quote['consumePointTicket'])
        if tickets > 0:
            points.append(str(stall))
            continue
        if stall == 6 or price <= 0 or tickets != -1:
            skipped.append(label + '币种或报价异常')
            continue
        if (limit and price > limit) or price > wallet:
            over.append(price)
            continue
        choices.append((stall, price, quote))
    if skipped:
        j.details.append('已跳过' + '、'.join(skipped[:3]))
    if empty:
        j.details.append('空摊位 ' + '、'.join(empty))
    if choices:
        if j.options.get('secretHighStall', False):
            return max(choices, key=lambda c: c[0])
        return min(choices, key=lambda c: (c[1], c[0]))
    if over:
        cheapest = min(over)
        if limit and cheapest > limit:
            raise Condition('NoAvailableAttempts', detail=f'最低可核价为 {cheapest} 灵魂，超过单笔上限 {limit}，未购买。')
        raise Condition('InsufficientResources', detail=f'最低可核价为 {cheapest} 灵魂，余额不足，未购买。')
    if skipped:
        raise Condition('StateUnverified', detail='无可核实的灵魂报价，未提交购买。')
    if points:
        raise Condition('NoAvailableAttempts', detail='当前仅有点券摊位，未购买、未刷新。')
    raise Condition('NoAvailableAttempts', detail='当前无已开放商品，未购买、未刷新。')


def secret(j):
    if j.secret_pending:
        raise Condition('StateUnverified',detail='上次购买的商品仍待核实，未重复购买。')
    daily = j.options['count'] == 3 and not j.options.get('secretShopFixed', False)
    if daily and getattr(j, '_secret_reached', False):
        raise Condition('AlreadyCompleted', detail='本轮已补足今日神秘商店 3 次。')
    require_feature(j.ctx, 'secret-shop')
    # A previous task (notably league donation) may have spent spirit
    # without returning its new balance. Refresh before opening the stall.
    # A grant-only receipt may leave the in-memory bag at its pre-purchase
    # version. Refresh it before using it as a new baseline.
    if not j.souls or j.secret_stale_bag:
        try:
            j.ctx.reenter_phase()
        except Exception:
            j.details.append('神秘商店购买前无法核实同一存档的余额，未提交购买。')
            raise Uncertain() from None
        require_feature(j.ctx, 'secret-shop')
    live = _secret_liveness(j.ctx)
    if daily and live is not None and live >= 3:
        raise Condition('AlreadyCompleted', detail='今日神秘商店活跃进度已达 3 次，未追加购买。')
    data = j.ctx.query('scene.itemHandler.enterSecretShop', {})
    progress = _secret_progress(j, data, live, daily)
    stall, price, quote = _secret_quote(j, data.get('stallData'))
    if daily:
        j.details.append(f'今日已购 {max(n for n in progress if n is not None)}/3 次，本次补购 1 次。')
    from inventory_actions import matching_quantity
    item=wire_integer(quote['itemId'])
    count=wire_integer(quote['num'])
    if not item or not 1<=count<=10000:raise Condition('StateUnverified')
    before_record=j.ctx.record
    before_id=before_record.get('_id')
    before=matching_quantity(before_record,item) if before_id else None
    j.details.append(f"{stall}号摊位 #{quote['id']} · {quote['name']} × {count}，报价 {price} 灵魂")
    j.secret_pending = True
    try:
        reply=j.act('scene.itemHandler.secretShop',{'type':1,'stallId':stall},costs={'souls':price},verify_souls=True)
    except Condition:
        raise
    except Exception:
        j.details.append('神秘商店未取得完整扣款回执，已停止，请核对背包，勿重复购买。')
        raise
    j._secret_previous = progress
    if daily:
        j._secret_reached = max(n for n in progress if n is not None) + 1 >= 3
    j.secret_stale_bag=j.ctx.record is before_record
    # A quoted stack is not proof of delivery. Never grant a second copy
    # when the reply and the new bag both contain the same item.
    # ShopChildMediator.backBuySecret (34395) replaces the stall board.
    # It is state, not an unidentified second grant alongside addItem.
    receipt = {k:v for k,v in reply.items() if k not in ('stallData','blackMarket')}
    issues = set()
    if has_rewards(receipt):
        granted,partial=decode_rewards(receipt,'client',issues=issues)
    elif 'itemId' in reply and 'itemNum' in reply:
        granted,partial=decode_rewards(receipt,'dice',issues=issues)
    else:
        granted,partial=None,False
    label=f"{quote['name']} × {count}"
    if granted and len(granted)==1 and granted[0]['itemId']==item and granted[0]['quantity']==count:
        j.secret_pending=False
        j.reward_parts.append(granted)
        if partial:
            j.unknown_rewards+=1
            j.review_rewards(issues, 'shop')
        j.details.append(f'商品回执已确认 {label}，未另计背包变化。')
        return
    # Reuse a same-save wallet readback if act already performed one.
    # Never repeat the purchase to obtain a missing receipt.
    if before is not None and not granted:
        try:
            if j.secret_stale_bag:j.ctx.reenter_phase()
            after=matching_quantity(j.ctx.record,item) if j.ctx.record.get('_id')==before_id else None
        except Exception:
            after=None
        if after is not None and after-before==count:
            j.secret_pending=False
            j.secret_stale_bag=False
            j.read_rewards({'items':[{'id':item,'count':after-before}]})
            j.details.append(f'同一存档背包已核实 {label}（{before} → {after}）。')
            return
    j.unknown_rewards+=1
    j.secret_pending=True
    j.details.append(f'已接受购买。摊位报价 {label}，到账待核，未计入收益。请查背包，勿重复购买。')

# V59.6 TreasureOnline.xml uses eight numbered boxes and one prize on
# every weekday. The existing shortcut is limited to positions 1, 2 and 3.
_MAZE_PRIZE = 197100003


def _maze_opened(info):
    values = info.get('openNum', [])
    if not isinstance(values, list) or len(values) > 8:
        raise Condition('StateUnverified', detail='迷宫已开格号无法核实，已停止寻宝。')
    positions = {wire_integer(v, 8) for v in values}
    if 0 in positions or len(positions) != len(values):
        raise Condition('StateUnverified', detail='迷宫格号重复或无效，已停止寻宝。')
    return positions


def _maze_board(j):
    from activity_calendar import blocked
    # Re-read the selected slot. A prior task or a manual visit can change
    # the board, the wallet and the cooldown independently of this job.
    now = fresh_game_time(j.ctx)
    reason = blocked(getattr(getattr(j.ctx, 'session', None), 'activity_windows', None), 'maze', now)
    if reason:
        raise Condition(reason[0], detail=reason[1])
    identity = j.ctx.record.get('_id')
    scope = (identity, now.date())
    if not identity or getattr(j, '_maze_scope', scope) != scope:
        raise Condition('StateUnverified', detail='迷宫日期或存档已变化，请重新核对。')
    j._maze_scope = scope
    info = j.ctx.record.get('treasureInfo', {})
    if not isinstance(info, dict):
        raise Condition('StateUnverified', detail='未核实当日迷宫状态。')
    if wire_integer(info.get('itemId', 0)):
        raise Condition('NoAvailableAttempts', detail='当日迷宫已出奖，跳过剩余格。')
    opened = _maze_opened(info)
    if getattr(j, '_maze_opened', opened) != opened:
        raise Condition('StateUnverified', detail='迷宫已开格与上次回执不同，未继续。')
    # MazeModelManager.setData 23496 prioritizes a nonnegative relative
    # cooldown. An unrecognized timestamp is not permission to spend.
    cd = info.get('cdTime', -1)
    if type(cd) is not bool and cd in (-1, '-1'):
        until = wire_integer(info.get('nextTime', 0), 9007199254740991)
        remaining = max(0, until - int(now.timestamp() * 1000))
        if remaining > 86400000:
            raise Condition('StateUnverified', detail='迷宫冷却时间无法核实。')
    else:
        remaining = wire_integer(cd, 86400000)
    return opened, remaining > 0


def _maze_cancel(j):
    price = common('cancelMazeCD')
    if price != 10000:
        raise Condition('StateUnverified', detail='迷宫解除冷却价格已变化，未提交。')
    before = integer(j.ctx.resources['values'].get('souls'))
    try:
        reply = j.act('scene.playerSecondHandler.cancelTreasuresCd', {}, costs={'souls':price})
    except Condition:
        raise
    except Exception:
        j.details.append('解除迷宫冷却的回执或扣费未确认，已停止。请核对灵魂，勿重复操作。')
        raise Uncertain() from None
    # EndShow 36563 can receive a plain success acknowledgement. Confirm
    # the debit and the end of this cooldown before opening another box.
    try:
        _, cooling = _maze_board(j)
        after = integer(j.ctx.resources['values'].get('souls'))
        direct = [reply[k] for k in ('spirit', 'totalSpirit') if k in reply]
        if isinstance(reply.get('add'), dict) and 'totalSpirit' in reply['add']:
            direct.append(reply['add']['totalSpirit'])
        if before-after != price or any(integer(v)!=after for v in direct):
            raise Uncertain()
        j.observed_costs['souls'] = price
        if cooling:
            raise Uncertain()
    except Exception:
        j.details.append('解除迷宫冷却后未能核实扣费、格号或冷却状态，已停止。请核对灵魂，勿重复操作。')
        raise Uncertain() from None


def maze(j,n):
    if getattr(j, '_maze_next', 1) != n or n not in (1, 2, 3):
        raise Condition('NoAvailableAttempts', detail='前一步已停止，未重复开格或解除冷却。')
    j._maze_next = None
    opened, cooling = _maze_board(j)
    j._maze_opened = opened
    if n in opened:
        j._maze_next = n + 1
        raise Condition('AlreadyCompleted', detail=f'第 {n} 格已开，未消耗灵魂。')
    if cooling:
        if n == 1:
            raise Condition('ConditionNotMet', detail='当前仍在冷却，首格不购买解除。请等冷却结束后再试。')
        _maze_cancel(j)
    try:
        reply = j.act('scene.playerSecondHandler.getTreasures', {'openNum':n})
    except Condition:
        if not cooling:
            raise
        j.details.append('冷却已解除，开格未成功。请核对当前迷宫，勿重复解除。')
        raise Uncertain() from None
    try:
        # MazeMediator.backOpen 30374 grants one item for a positive itemId.
        # A miss is a board update, not a second or third missing reward.
        expected = opened | {n}
        if 'openNum' in reply and _maze_opened(reply) != expected:
            raise Uncertain()
        item = wire_integer(reply.get('itemId', 0))
        if 'item' in reply:
            grant = reply['item']
            legacy = wire_integer(grant.get('id', grant.get('itemId')))
            if wire_integer(grant.get('count', 1))!=1 or ('itemId' in reply and legacy!=item):
                raise Uncertain()
            item = legacy
        if item == _MAZE_PRIZE:
            j.read_rewards({'items':[{'id':item,'count':1}]})
            j.details.append(f'第 {n} 格已获得迷宫宝箱，停止寻宝。')
            return
        if item or 'openNum' not in reply or has_rewards(reply):
            raise Uncertain()
    except Exception:
        j.details.append('迷宫开格结果未确认，已停止。请核对已开格号与宝箱，勿重复操作。')
        raise Uncertain() from None
    j.details.append(f'第 {n} 格已开，未出奖。')
    j._maze_opened = expected
    j._maze_next = n + 1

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

def _check_fire_purchase(j, reply, identity, before, owned, item, price):
    from inventory_actions import matching_quantity
    from resource_projection import number, wire_uint
    from reward_decoding import CATEGORIES

    def stop(reason):
        j.details.append('至臻之火购买未核实。'+reason+'已停止，请核对背包和灵魂，勿重复购买。')
        raise Uncertain()

    if j.ctx.record.get('_id')!=identity:
        stop('存档已变化。')
    goods=wire_uint(reply.get('goodsId'))
    count=wire_uint(reply.get('goodsNum'))
    if 'goodsId' in reply and goods!=45:
        stop('商品编号与所选商品不符。')
    if 'goodsNum' in reply and count is None:
        stop('购买记录格式异常。')
    if ('itemId' in reply and wire_uint(reply['itemId'])!=item or
            'itemNum' in reply and wire_uint(reply['itemNum'])!=1):
        stop('到账物品或数量不符。')
    # Check actual grants even when the order acknowledgement looks right.
    # Snapshot fields (e.g. the wallet in add) are not additional rewards.
    grants={k:reply[k] for k in CATEGORIES if k in reply}
    rows=None
    if grants:
        rows,partial=decode_rewards(grants)
        if partial or rows and (len(rows)!=1 or rows[0]['itemId']!=item or rows[0]['quantity']!=1):
            stop('到账明细与至臻之火 1 件不符。')
    if 'itemsBag' in reply:
        after=matching_quantity(reply,item)
        if owned is None or after!=owned+1:
            stop('回执中的背包增量不符。')
    amounts=[reply[k] for k in ('spirit','totalSpirit') if k in reply]
    if isinstance(reply.get('add'),dict) and 'totalSpirit' in reply['add']:
        amounts.append(reply['add']['totalSpirit'])
    expected=before-price
    if any(number(value)!=expected for value in amounts):
        stop(f'灵魂余额与预计支出 {price:,} 不符。')
    if 'gem' in reply and (number(reply['gem']) is None or
            reply['gem']!=j.ctx.resources['values'].get('points')):
        j.point_status='unknown'
        stop('点券余额变化未核实。')

    # Shop.xml 45 is an unlimited, one-item offer. backBuyGeneral can
    # provide a cumulative goodsNum, so never multiply the grant by it.
    # Preserve the verified legacy triplet; otherwise obtain one fresh
    # observation of the same save. Never send another order as a probe.
    if goods!=45 or count!=1 or not amounts or (grants and not rows):
        try:
            j.ctx.refresh()
            refreshed=j.ctx.record
            balance=number(j.ctx.resources['values'].get('souls'))
            after=matching_quantity(refreshed,item)
        except Exception:
            stop('同档回读失败。')
        if (refreshed.get('_id')!=identity or balance!=expected or owned is None or after!=owned+1
                or 'spirit' in refreshed and number(refreshed['spirit'])!=expected):
            stop('未能同时确认同一存档的扣款和到账。')
        j.details.append('已按同一存档的余额和背包变化核实。')


def spend(j):
    from inventory_actions import matching_quantity
    check_shop_row(j,'shop-offers',45)
    rows=[r for r in config('shop') if r.get('id')=='45']
    if (len(rows)!=1 or rows[0].get('itemId')!='105700004' or rows[0].get('type')!='0'
            or rows[0].get('num')!='1' or rows[0].get('consumeSpirit')!='5000000'):
        raise Condition('StateUnverified',detail='至臻之火的商品配置未核实，未提交购买。')
    item,price=int(rows[0]['itemId']),int(rows[0]['consumeSpirit'])
    if not hasattr(j,'_fire_owned'):
        try:j.ctx.refresh()
        except Exception:
            raise Condition('StateUnverified',detail='未核实购买前的存档余额，未提交购买。') from None
        j._fire_owned=matching_quantity(j.ctx.record,item)
    identity=j.ctx.record.get('_id')
    if not identity:raise Condition('StateUnverified',detail='未核实购买存档，未提交购买。')
    before=integer(j.ctx.resources['values'].get('souls'))
    if 'spirit' in j.ctx.record and integer(j.ctx.record['spirit'])!=before:
        raise Condition('StateUnverified',detail='存档与资源余额不一致，未提交购买。')
    j.act('scene.itemHandler.generalShop',{'num':1,'type':0,'goodsId':45},costs={'souls':price},
          check_receipt=lambda reply:_check_fire_purchase(j,reply,identity,before,j._fire_owned,item,price))
    if j._fire_owned is not None:j._fire_owned+=1
    j.observed_costs['souls']=price
    j.read_rewards({'items':[{'id':item,'count':1}]})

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

def new_year_claim(j, op, now):
    from daily_status import new_year_id, new_year_status, new_year_effects
    from resource_projection import free_item_slots, wire_uint
    ctx = j.ctx
    state = new_year_status(ctx, op, now, ctx.session.activity_windows)
    if state['state'] == 'completed':
        raise Condition('AlreadyCompleted', detail=state['detail'])
    if state['state'] != 'available':
        raise Condition('StateUnverified', detail=state['detail'])
    gift = op == 'newyear-gift'
    active = new_year_id(op, now)
    if gift:
        free = free_item_slots(ctx.record)
        if free is None or free < 1:
            raise Condition('ConditionNotMet',detail='元旦礼包需要至少 1 个已核实的道具空格，未领取。')
    # V59.7 ActivityChildView and MoreBuffView use the free activity
    # path. Neither the store SKU nor a client-supplied ID is accepted.
    rid = ctx.record['_id']
    def remember():
        if not hasattr(ctx.session,'confirmed_holiday_gifts'):
            ctx.session.confirmed_holiday_gifts=set()
        ctx.session.confirmed_holiday_gifts.add((rid,active))
    try:
        reply = j.act('scene.playerHandler.rewardGiftByFree',dict(activeId=active,pNum=1))
    except Condition as error:
        # A verified already-claimed response also closes the card. Never
        # count this as a new reward, or infer a claim from the code alone.
        if (gift and error.outcome=='AlreadyCompleted' and error.code and
                ctx.record.get('_id')==rid):
            remember()
        raise
    valid = (ctx.record.get('_id') == rid and
             ('activeId' not in reply or wire_uint(reply['activeId']) == active) and
             not any(reply.get(k) for k in ('consume','removeItems','costGem','pointTicket','error')))
    if gift:
        valid = valid and wire_uint(reply.get('propId')) == 199000337 and not reply.get('buffs')
    else:
        valid = valid and not reply.get('propId') and new_year_effects(reply,now) == 3
    if not valid:
        j.details.append('元旦福利回执未能核实，请在游戏内核对，未重复提交。')
        raise Uncertain()
    remember()
    if gift:
        j.read_rewards({'items':[dict(id=199000337,count=1)]})
    else:
        j.details.append('已核实元旦三项加成，普通周末加成单独记录。')


def free_event(j, op):
    from activity_calendar import blocked, YX_START, YX_DAYS
    from daily_status import claim_mark, sign_observation, gift_observation
    now = fresh_game_time(j.ctx)
    condition = blocked(j.ctx.session.activity_windows, op, now)
    if condition:
        raise Condition(condition[0], detail=condition[1])
    if op in ('newyear-gift','newyear-double'):
        return new_year_claim(j,op,now)
    record = j.ctx.record
    if op == 'yunxiao-sign':
        # ItemNode.updateView: signed 0 today, 1 makeup, 2 disabled.
        offset = (now.date() - YX_START).days
        if not 0 <= offset < YX_DAYS:
            raise Condition('NotOpen', detail='今日没有云霄免费签到。')
        key = f'{now.year}/{now.month}/{now.day}'
        signed, _ = sign_observation(record, j.ctx.scene.get('user'), key)
        if signed is None:
            raise Condition('StateUnverified', detail='云霄签到记录异常或不一致，未提交。')
        if signed:
            raise Condition('AlreadyCompleted', detail='今日云霄已签到。')
        reply = j.act('scene.holidayHandler.yunXiaoSign', {'id':offset+1, 'signed':0})
        state = reply.get('yxSign')
        if (not isinstance(state, dict) or not isinstance(state.get('signDay'), dict)
                or sign_observation({}, reply, key)[0] != 1):
            j.details.append('未确认当日签到标记，请在游戏内核对，未重试。')
            raise Uncertain()
        grant = reply
    else:
        # ShengDanGift.setConfigVo uses only activeId. Its separate buyMall
        # button uses childId and must never be invoked for the login gift.
        marker, flags, keys = gift_observation(j.ctx)
        if marker is None:
            raise Condition('StateUnverified', detail='礼包领取记录缺失、异常或不一致，未提交。')
        if marker:
            raise Condition('AlreadyCompleted', detail='圣诞奇遇礼包已领取。')
        reply = j.act('scene.playerHandler.rewardGiftByFree', {'activeId':1468})
        # ActivityAloneProxy.getRewardBack parses a JSON string in error.
        try:
            grant = json.loads(reply['error'])
            if not isinstance(grant, dict) or str(grant.get('activeId')) not in keys:
                raise ValueError()
            if grant.get('code', 200) != 200:
                raise ValueError()
            confirmed = False
            for data in (reply, grant):
                if 'activeList' not in data:
                    continue
                active = data['activeList']
                if not isinstance(active, dict):
                    raise ValueError()
                marks = [active[k] for k in keys if k in active]
                if marks:
                    if claim_mark(marks) != 1:
                        raise ValueError()
                    confirmed = True
            if not decode_rewards(grant)[0]:
                if not confirmed:
                    # Check the matching push that may have arrived during
                    # the request. No new RPC or repeat claim.
                    current, flags, current_keys = gift_observation(j.ctx)
                    if current != 1 or current_keys != keys:
                        raise ValueError()
                j.details.append('已按领取标记核实成功，奖励明细待核。')
        except (KeyError, TypeError, ValueError) as exc:
            j.details.append('圣诞奇遇礼包编号、领取标记或奖励明细未核实，请在游戏内核对，未重试。')
            raise Uncertain() from exc
    if any(data.get('consume') or data.get('removeItems') for data in (reply, grant)):
        j.details.append('免费活动回执出现消耗信息，请在游戏内核对，未重试。')
        raise Uncertain()
    j.read_rewards(grant)
    # Only confirmed claims may replace the in-memory markers. Update existing
    # aliases together so that a previous explicit zero cannot trigger a retry.
    if op == 'yunxiao-sign':
        j.ctx.scene['user']['yxSign'] = state
        if 'yxSign' in record:
            record['yxSign'] = state
    else:
        for data in flags:
            for k in keys:
                if k in data or k == str(grant['activeId']):
                    data[k] = 1


def upgrade_difficulty(j, mid):
    ok, _, detail = check_map_eligibility(j.ctx.record, mid, strict=getattr(getattr(j.ctx, 'session', None), 'strict_eligibility', False))
    if not ok:
        raise Condition('ConditionNotMet', detail=detail)
    j.act('scene.copyHandler.upCopyLevel', {'copyId':mid})


def _dice_stock(j):
    from daily_conditions import DIE_ID
    from resource_projection import free_item_slots
    from crafting_actions import items
    j.ctx.refresh()
    record=j.ctx.record
    stock=items(record)
    free=free_item_slots(record)
    if stock is None or free is None:
        raise Condition('StateUnverified',detail='未读到可靠的道具背包和骰子库存，未投掷。')
    if stock[DIE_ID]==0:
        raise Condition('NoAvailableAttempts',detail='背包中没有骰子，未投掷。')
    if free<1:
        raise Condition('InsufficientResources',detail='请至少留出 1 格道具背包。')
    j.adventure_slots=free
    return stock[DIE_ID]


def _claim_before_roll(j):
    from daily_conditions import dice_claim_condition, dice_grant
    reason=dice_claim_condition(j.ctx.send,DICE_KEYS[j.definition['operation']])
    if reason:
        if reason[0] in ('AlreadyCompleted','ConditionNotMet'):
            raise Condition('AlreadyCompleted',detail=reason[1]+' 接下来只使用已有骰子。')
        raise Condition(reason[0],detail=reason[1])
    def verify(reply):
        if not dice_grant(reply):
            j.details.append('免费骰子回执未核实，未继续投掷。')
            raise Uncertain()
    result=j.act('scene.holidayHandler.getGridActiveItemNew',{'isAll':0},'dice',check_receipt=verify)
    j.details.append(f"已领取免费骰子 {result['itemNum']} 枚。")


def _build_adventure(j):
    mode=j.options['adventureMode']
    j.permission('items',1)
    limit=j.options['itemLimit']
    op=j.definition['operation']
    board=DICE_KEYS[op]
    if mode in ('claim-roll','claim-stock'):
        j.add(f'领取 {board} 冒险免费骰子',lambda:_claim_before_roll(j))
    if mode=='claim-stock':
        # The desktop journals this claim first. A separate stock preparation
        # reads the same save after the receipt, before scheduling any rolls.
        return
    j.adventure_remaining=_dice_stock(j) if mode=='stock' else None
    count=min(j.adventure_remaining if mode=='stock' else j.options['count'],limit)
    for n in range(count):
        j.add(f'投掷 {board} 骰子 · 第{n+1}次',lambda first=n==0:roll_dice(j,op,first))


def roll_dice(j, op, first):
    # WalkNumberModule and EveryDayCopyView share this persistent switch.
    # WalkNumberMediator.startGo sends only gridKey on a normal roll.
    adventure = op in DICE_KEYS and 'adventureMode' in j.options
    if adventure:
        j.permission('items',1)
        if j.adventure_remaining is None:
            j.adventure_remaining=_dice_stock(j)
        elif j.adventure_remaining and j.adventure_slots<=0:
            # A new reward may have filled the last slot. Recheck the bag but
            # never increase the original stock allowance on a later refresh.
            j.adventure_remaining=min(j.adventure_remaining,_dice_stock(j))
        if j.adventure_remaining < 1:
            raise Condition('NoAvailableAttempts',detail='已用完本批可用骰子，未购买或追加。')
    receive = j.options.get('receiveAlchemyMaterials')
    if first and receive is not None:
        j.permission('items', 1)
        def read():
            j.ctx.refresh()
            session = getattr(j.ctx, 'session', None)
            if hasattr(session, 'capture_record'):
                session.capture_record(fields=('clientStore',))
            return system_settings(j.ctx.record)
        settings = read()
        if settings is None:
            raise Condition('StateUnverified', detail='未核实存档的丹药材料设置，未修改或投掷。')
        flag = 0 if receive else 1
        if settings['luoXuanNodrop'] != flag:
            settings['luoXuanNodrop'] = flag
            value = json.dumps(settings, ensure_ascii=False, separators=(',', ':'), allow_nan=False)
            j.act('scene.playerHandler.saveClientStore', {'key':'SYS_SET', 'value':value})
            if read() != settings:
                j.details.append('丹药材料设置保存后回读不一致，未投掷，请在游戏内核对。')
                raise Uncertain()
            j.details.append('已更新骰子与螺旋地狱共用的丹药材料设置。')
        j.dice_settings_verified = True
    if receive is not None and not j.dice_settings_verified:
        raise Condition('StateUnverified', detail='未确认丹药材料设置，未投掷。')
    def check_roll(reply):
        from daily_conditions import DIE_ID, number
        if (number(reply.get('costItem'))!=DIE_ID or
                ('gridKey' in reply and number(reply['gridKey'])!=DICE_KEYS[op]) or
                any(reply.get(k) for k in ('costGem','consumeYB','pointTicket'))):
            j.details.append('骰子消耗或棋盘回执不符，已停止。')
            raise Uncertain()
    receipt=j.act('scene.holidayHandler.goGrid', {'gridKey':DICE_KEYS[op]}, 'dice', costs={'items':1},
          check_receipt=check_roll if adventure else None)
    if adventure:
        j.adventure_remaining-=1
        if receipt.get('itemId'):
            j.adventure_slots-=1

def build(j,op):
    count=j.options['count']
    if op in DICE_KEYS and 'adventureMode' in j.options:
        return _build_adventure(j)
    if op in ('yunxiao-sign', 'christmas-gift', 'newyear-gift', 'newyear-double'):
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
        for n in (1,2,3):j.add(f'迷宫寻宝 · 第{n}格',lambda n=n:maze(j,n))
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
        elif op in DICE_KEYS:j.add(name, lambda first=n==0:roll_dice(j,op,first))
        elif op=='compose-seed':
            def seed():
                j.act('scene.playerFourthHandler.beginComposeSeed',{'gem':0})
                reply=activity(j,'scene.playerFourthHandler.endComposeSeed',{'index':9})
                if isinstance(reply.get('composeSeed'),dict) and 'points' in reply['composeSeed']:j.note('当前灵液',reply['composeSeed']['points'])
            j.add(name,seed)
        else:raise ValueError('daily operation is not implemented')
