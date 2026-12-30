using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private sealed record JumpCommand(string Category, string Label, Action Execute, string? Shortcut = null)
    {
        public string Keywords => Label switch
        {
            "生存大冒险" => "答题 冒险 生存",
            "九转炼丹" => "炼丹练习 沙盘 离线",
            "当期活动" => "元旦 刑天 冰川 圣诞 活动 云霄 极乐 主题 周末",
            "次数重置" => "时光之舟 重置",
            "悬赏任务" => "悬赏 神域 化蛇 大盗",
            "运行记录" => "掉落 日志 对账 历史",
            "切换深浅主题" => "深色 浅色 夜间 白天 主题",
            "物资管理" => "背包 装备 羽毛 打造 商城",
            "账号存档" => "登录 切换 存档",
            _ => ""
        };
    }
    private TextBox? previousFocus;
    private JumpCommand[] jumpCommands = [];

    private Button[] JumpPages => [DailyNav, RoutineNav, EventsNav, FarmingNav, InventoryNav, HistoryNav,
        CompanionsNav, CatalogNav, SettingsNav];

    private IEnumerable<JumpCommand> BuildJumpCommands()
    {
        int number = 0;
        foreach (var nav in JumpPages)
        {
            number++;
            yield return new("页面", (string)nav.Content, () => Go((string)nav.Tag), number <= 6 ? $"Ctrl+{number}" : null);
        }
        foreach (string group in new[] { "生存大冒险", "次数重置", "悬赏任务", "九转炼丹" })
        {
            if (group=="九转炼丹" && !AlchemyOpen) continue;
            yield return new("页面", group, () =>
            {
                if (group=="九转炼丹" && !AlchemyOpen || !EditsValid()) return;
                routineQuery = "";
                routineGroup = group;
                Go("routine");
            });
        }
        foreach (var spec in CurrentEvents)
            yield return new("当期活动", spec.Name, () => JumpToEvent(spec));

        yield return new("活动指南","须弥山天气",()=>JumpToGuide());
        foreach(var guide in EventGuide.At(RoutineNow))
            yield return new("活动指南",guide.Name,()=>JumpToGuide(guide.Id));
        if(EventGuide.ShowCalendar(RoutineNow))
            yield return new("活动指南","签到日历",ShowSignRewards);
        yield return new("快捷操作", "一键日常", ShowQuickDaily);
        yield return new("快捷操作", "导入日常方案", () => ImportTemplate(false));
        yield return new("快捷操作", "保存配置", () => TrySave(), "Ctrl+S");
        yield return new("快捷操作", "切换深浅主题", SwitchTheme);
        yield return new("快捷操作", "查看资源详情", ShowResourceDetails);
        yield return new("快捷操作", monitorDrawerOpen || materialTrialActive ? "收起运行监视" : "打开运行监视",
            () => ToggleMonitor(MonitorToggle, new()));
        if (!readOnlyUseBuild)
            yield return new("快捷操作", "重看新手引导", () => StartOnboardingTour(false));
    }

    private void JumpToEvent(CurrentEventSpec spec)
    {
        // Keep any edited event counts when jumping within this page.
        if (page != "events") Go("events");
        if (page != "events") return;
        if(showEventGuide)switchEventSection?.Invoke(false);
        PageHost.UpdateLayout();
        var target = Descendants<Border>(PageHost).FirstOrDefault(card => Equals(card.Tag, spec));
        target?.BringIntoView();
        target?.Focus();
    }

    private void HandleWindowKeys(object sender, KeyEventArgs e)
    {
        if (OnboardingLayer.IsVisible) return;
        e.Handled = HandleShortcut(e.Key, Keyboard.Modifiers, e.IsRepeat);
    }

    private bool HandleShortcut(Key key, ModifierKeys modifiers, bool repeat = false)
    {
        if (CommandLayer.IsVisible)
        {
            if (key == Key.Escape || key == Key.Enter && DismissJump.IsKeyboardFocused) CloseCommandPalette();
            else if (key == Key.Enter)
            {
                if (!repeat && CommandResults.SelectedItem is JumpCommand command) RunCommand(command);
            }
            else if (key is Key.Up or Key.Down)
            {
                int count = CommandResults.Items.Count;
                if (count == 0) return true;
                int next = CommandResults.SelectedIndex + (key == Key.Up ? -1 : 1);
                CommandResults.SelectedIndex = (next + count) % count;
                CommandResults.ScrollIntoView(CommandResults.SelectedItem);
            }
            else return modifiers == ModifierKeys.Control && key is Key.S or Key.K;
            return true;
        }

        if (modifiers == ModifierKeys.Control && key == Key.K)
        {
            if (!repeat) OpenCommandPalette(QuickJump, new());
            return true;
        }
        if (modifiers == ModifierKeys.Control && key is >= Key.D1 and <= Key.D6)
        {
            if (!repeat) Go((string)JumpPages[key - Key.D1].Tag);
            return true;
        }
        if (modifiers == ModifierKeys.None && key == Key.F5 || modifiers == ModifierKeys.Control && key == Key.R)
        {
            if (!repeat && CanSyncResources)
            {
                if (OnTimeBoatPage || page == "events") _ = ReadPageStatusAsync(force: true);
                else _ = ReadGameResourcesAsync(refresh: true);
            }
            return true;
        }
        return false;
    }

    private void OpenCommandPalette(object sender, RoutedEventArgs e)
    {
        if (OnboardingLayer.IsVisible || CommandLayer.IsVisible) return;
        previousFocus = Keyboard.FocusedElement as TextBox;
        jumpCommands = BuildJumpCommands().ToArray();
        CommandLayer.Visibility = Visibility.Visible;
        FilterCommands();
        CommandSearch.Focus();
    }

    private void FilterCommands(object? sender = null, TextChangedEventArgs? e = null)
    {
        if (jumpCommands.Length == 0) return;
        var query = CommandSearch.Text.Trim();
        bool Match(string? text) => text?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
        bool Direct(JumpCommand command) => Match(command.Label) || Match(command.Shortcut);
        var matches = jumpCommands
            .Where(c => Direct(c) || Match(c.Category) || Match(c.Keywords))
            .OrderByDescending(Direct)
            .ToArray();
        CommandResults.ItemsSource = matches;
        NoCommands.Visibility = matches.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (matches.Length == 0) return;
        CommandResults.SelectedIndex = 0;
        CommandResults.ScrollIntoView(matches[0]);
    }

    private void PickCommand(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || sender is not ListBoxItem { Content: JumpCommand command }) return;
        e.Handled = true;
        RunCommand(command);
    }

    private void RunCommand(JumpCommand command)
    {
        CloseCommandPalette();
        command.Execute();
    }

    private void DismissCommandPalette(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        CloseCommandPalette();
    }

    private void CloseCommandPalette()
    {
        CommandLayer.Visibility = Visibility.Collapsed;
        jumpCommands = [];
        CommandResults.ItemsSource = null;
        CommandSearch.Clear();
        if (previousFocus is not { IsVisible: true, IsEnabled: true } prior || !prior.Focus())
        {
            FocusManager.SetFocusedElement(this, null);
            Keyboard.ClearFocus();
        }
        previousFocus = null;
    }
}
