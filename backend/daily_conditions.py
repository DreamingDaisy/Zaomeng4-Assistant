"""Public-client daily state checks; never infer success from a500 response."""
from material_trial import legacy_uint

def number(value):
    try:return legacy_uint(value)
    except ValueError:return None

def liveness_condition(spec,state):
    # EveryDayProxy35180/35181: tasks.isCompleted==1 is claimable;
    # daily and weekly rewards use different point totals and histories.
    unknown = ('StateUnverified', '活跃度领取条件未核实，未发送领取请求。')
    if not isinstance(state, dict):
        return unknown
    route=spec['route'];identity=spec['body']['id']
    if route.endswith('getLivenessPoint'):
        tasks=state.get('tasks');row=None
        if isinstance(tasks,dict):row=tasks.get(str(identity),tasks.get(identity))
        elif isinstance(tasks,list):row=next((r for r in tasks if isinstance(r,dict) and number(r.get('id'))==identity),None)
        if not isinstance(row, dict) or number(row.get('isCompleted')) is None:
            return unknown
        if number(row['isCompleted']) != 1:
            return 'ConditionNotMet','此活跃任务当前不可领取，未发送领取请求。'
    elif route.endswith('getReward'):
        weekly=spec['body']['type']==1
        history=state.get('weekRewardHistory' if weekly else 'dayRewardHistory')
        if isinstance(history,dict) and bool(history.get(str(identity),history.get(identity))):
            return 'AlreadyCompleted','此档活跃奖励已领取，已跳过。'
        points=number(state.get('activePoint' if weekly else 'dayActivePoint'))
        if points is None or not isinstance(history, dict):
            return unknown
        if points < identity:
            return 'ConditionNotMet',('周' if weekly else '日')+'活跃度未达到此档要求，未发送领取请求。'
    return None

def rejected_condition(reply):
    texts=[value[:512].strip().casefold() for key in ('error','message','msg','reason')
           if isinstance((value:=reply.get(key)),str) and value.strip()]
    for markers,explanation in [
        (('已经接取','已接取','已领取该任务','还有未完成的悬赏','已有未完成悬赏','已有悬赏任务'),
         '服务器提示已有任务，请先刷新并核对已接取的悬赏。'),
        (('悬赏任务刷新','等待悬赏刷新','任务已刷新','悬赏已刷新'),
         '服务器提示列表已变化或需要等待刷新，请核对当前悬赏编号。'),
        (('任务未完成','尚未完成任务','不可交付','未达到交付条件'),
         '服务器提示尚未达到交付条件，请先核对任务进度。'),
        (('参数错误','参数不正确','参数缺失','缺少参数','参数有误','参数不合法','请求格式错误'),
         '服务器未识别请求参数，请核对游戏和助手版本。')]:
        if any(m in text for m in markers for text in texts):
            return 'ConditionNotMet',explanation
    for markers,outcome,label in [
        (('已领取','已经领取','重复领取','已经完成','已完成'),'AlreadyCompleted','服务器确认已领取或已完成。'),
        (('未开放','未开启','未到开放','不在活动','活动已结束','活动结束'),'NotOpen','服务器确认当前未开放。'),
        (('次数不足','次数用完','体力不足','灵魂不足','点券不足'),'InsufficientResources','服务器确认可用资源或次数不足。')]:
        if any(marker in text for marker in markers for text in texts):return outcome,label
    from daily_runtime import rejection_reason
    reason=rejection_reason(reply)
    if reason=='服务器未提供可识别的拒绝原因' and texts:
        reason='服务器返回了未能识别的提示，原文已隐藏。'
    return 'ConditionNotMet',reason
