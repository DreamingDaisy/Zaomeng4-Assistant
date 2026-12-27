"""Synthetic, offline checks of board rotation, quota and exact bounty selection."""
import unittest

from test_wanted_execution import Board, Context, execute, job, wanted_overview, LOOKUP, DIVINE, ACCEPT, CLAIM


# Wanted.xml 11140 / 21140 are the regular pools. The special task IDs
# belong to separate configurations and must not be invented at runtime.
NORMAL_140 = [10176, 10177, 10178, 10180, 10186]
VIP_140 = [10176, 10177, 10178, 10180, 10187, 10188]
SNAKE, THIEF = 10185, 10179


def batch(board, target):
    item = job('RCP-017', ctx=Context(board.session), values=dict(target=target))
    item.prepare()
    return item


class WantedSelectionTests(unittest.TestCase):
    def assert_skipped(self, board, result, *parts, outcome='NoMatchingWanted'):
        self.assertEqual((result['status'], result['code'], result['outcome']), ('rejected', 0, outcome), result)
        for part in parts:
            self.assertIn(part, result['detail'])
        self.assertEqual(board.calls, [board.lookup])
        self.assertFalse(board.maps)
        self.assertFalse(result['rewards'])
        self.assertEqual((result['unknownRewardParts'], result['pointsSpent']), (0, 0))

    def test_wanted_140_default_uses_first_available_without_special_targets(self):
        for vip, pool in enumerate((NORMAL_140, VIP_140)):
            b = Board(10177)
            b.record['p1']['level'] = 140
            b.session.daily_scene['user']['vipLevel'] = vip
            b.pool, b.claimed, b.used = pool, [10176], 1
            item = b.prepare()
            self.assertEqual(item.values['target'], 0)
            self.assertIn('全部类型', item.steps[0][0])
            result = execute(item)
            self.assertEqual(result['status'], 'confirmed', result)
            self.assertIn('#10177', result['detail'])
            self.assertEqual(b.maps, [3006])
            self.assertEqual((b.calls.count(ACCEPT), b.calls.count(CLAIM)), (1, 1))

    def test_wanted_140_filtered_board_does_not_substitute_or_pay(self):
        for vip, pool in enumerate((NORMAL_140, VIP_140)):
            for target, text in ((1, '挑战化蛇'), (2, '捉拿大盗'), (3, '挑战化蛇或捉拿大盗')):
                with self.subTest(vip=vip, target=target):
                    b = Board(10177)
                    b.record['p1']['level'] = 140
                    b.session.daily_scene['user']['vipLevel'] = vip
                    b.pool, b.claimed, b.used = pool, [10176], 1
                    item = batch(b, target)
                    self.assertIn(text, item.steps[0][0])
                    result = execute(item)
                    self.assert_skipped(b, result, text, f'今日剩余 {4+vip}/{5+vip}', '守卫太宗', '全部类型')
                    self.assertNotIn('护送公主', result['detail'])
                    # Even if the caller erroneously requests another step,
                    # one skipped board cannot poll or submit again.
                    self.assertEqual(execute(item, 1)['outcome'], 'StateUnverified')
                    self.assertEqual(b.calls, [LOOKUP])

    def test_wanted_single_or_either_special_follows_actual_list_order(self):
        for target, pool, task in ((1, [10177, THIEF, SNAKE], SNAKE),
                                   (2, [10177, SNAKE, THIEF], THIEF),
                                   (3, [10177, THIEF, SNAKE], THIEF),
                                   (3, [10177, SNAKE], SNAKE)):
            b = Board(task)
            b.pool = pool
            result = execute(batch(b, target))
            self.assertEqual(result['status'], 'confirmed', result)
            self.assertIn(f'#{task}', result['detail'])

    def test_wanted_empty_missing_unknown_claimed_expired_and_quota_are_distinct(self):
        for task, other, period in ((10177, 10178, '今日'), (11001, 11002, '本周')):
            with self.subTest(task=task):
                b = Board(task)
                b.pool = []
                self.assert_skipped(b, b.run(), '榜单为空', period+'剩余 5/5')
                b = Board(task)
                b.overrides[b.lookup] = dict(code=200, taskList=dict(wantedDayNum=0, shenyu=dict(freeCnt=0)))
                self.assert_skipped(b, b.run(), '未读取到任务名单', outcome='StateUnverified')
                b = Board(task)
                b.pool = [999999]
                self.assert_skipped(b, b.run(), '未收录', outcome='StateUnverified')
                b = Board(task)
                b.claimed, b.used = [task], 1
                self.assert_skipped(b, b.run(), '均已交付', period+'剩余 4/5')
                b = Board(task)
                b.claimed, b.used = [task], 1
                self.assert_skipped(b, b.run('claim'), '该任务已交付', outcome='AlreadyCompleted')
                b = Board(task)
                b.pool = [other]
                self.assert_skipped(b, b.run('complete'), f'指定 #{task}', '已不在当前榜单', '未改做其他任务')
                b = Board(task)
                b.used = 5
                self.assert_skipped(b, b.run(), period+'剩余 0/5', '已用完', outcome='NoAvailableAttempts')

    def test_wanted_one_attempt_can_only_choose_another_authorized_target(self):
        for target in (1, 3, 0, None):
            b = Board(SNAKE if target in (1, None) else THIEF)
            b.pool, b.doubles, b.used = [SNAKE, THIEF], [SNAKE], 4
            result = b.run('complete') if target is None else execute(batch(b, target))
            if target in (1, None):
                self.assert_skipped(b, result, '今日剩余 1/5', '接取需 2 次')
                self.assertNotIn('已用完', result['detail'])
            else:
                self.assertEqual(result['status'], 'confirmed', result)
                self.assertEqual(b.maps, [3011])
        b = Board(11001)
        b.doubles, b.used = [b.task], 4
        self.assertEqual(b.run()['status'], 'confirmed')

    def test_wanted_pending_other_type_at_cap_is_not_replaced_or_auto_claimed(self):
        b = Board(SNAKE)
        b.record['task']['curTasks'] = [dict(taskId=10177, taskState=1)]
        b.used = 5
        self.assert_skipped(b, execute(batch(b, 1)), '今日剩余 0/5', '守卫太宗', '未接取新任务')

    def test_wanted_overview_applies_late_same_save_tasks_after_both_queries(self):
        b = Board(10177)
        b.overrides[DIVINE] = dict(code=200, taskList=dict(shenyu=dict(tasks=[11001], freeCnt=0)))
        def observe(wait, fields):
            self.assertEqual(b.calls, [LOOKUP, DIVINE])
            self.assertEqual(fields, ('task',))
            b.record['task']['curTasks'] = [dict(taskId=10177, taskState=1), dict(taskId=11001, taskState=0)]
        b.session.capture_record = observe
        a, d = wanted_overview(Context(b.session))
        self.assertEqual([g['rows'][0]['status'] for g in (a, d)], ['ready', 'accepted'])
