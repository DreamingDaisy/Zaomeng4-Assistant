using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private sealed record TourStep(string Page, Func<MainWindow, FrameworkElement> Target, Dock Side,
        string Title, string Body);

    private static readonly TourStep[] TourSteps =
    [
        new("daily", w => w.AccountButton, Dock.Bottom, "先连接账号并选定存档",
            "点击这里前往「账号存档」，登录 4399 官方账号并选择目标角色存档。所有日常、刷图与背包操作都会严格绑定当前存档，避免误操作其他角色。"),
        new("daily", w => Descendants<Button>(w.PageHost).FirstOrDefault(b => b.Content is "导入日常方案") ?? w.DailyNav,
            Dock.Bottom, "一键生成日常收菜方案",
            "初次使用无需从零配置。点这里可一键新建包含 9 项非战斗任务的收菜方案，或选「导入全部活动」再按需勾选编排，不会覆盖已有配置。"),
        new("farming", w => w.FarmingNav, Dock.Right, "副本刷取与快捷通关",
            "在这里可按章节刷取普通主线（已自动补齐分房 Boss 关）或各类活动副本；页面右侧还提供「刷灵魂」「一键通关」与 3 个常用快捷副本槽位。"),
        new("inventory", w => w.InventoryNav, Dock.Right, "背包清点与打造预算",
            "进入存档后可随时回读道具、装备与羽毛背包，支持装备属性横向对比、310 件装备与法宝打造材料推算，以及商城周限购核对。"),
        new("daily", w => w.FooterActions, Dock.Top, "保存配置与运行监视",
            "编辑完方案后点「保存配置」或按 Ctrl+S 保存；点击「开始方案」后右侧「运行监视」会自动展开，中途停止也会安全结算完当前轮次。"),
        new("daily", w => w.ThemeToggle, Dock.Bottom, "随时切换主题与重看引导",
            "点这里试试一键在「玄墨深色」与「宣纸浅色」间切换！之后随时可在「设置」里检查 GitHub 正式版更新，或重新打开本新手引导。")
    ];

    private bool firstRunOnboardingPending;
    private int onboardingStep;
    private FrameworkElement? onboardingTarget;
    private (Rect Cutout, Size Layer, Size Card) lastTourLayout;
    private string OnboardingPath => Path.Combine(store.DirectoryPath, "onboarding-v1.txt");
    private bool HasCompletedOnboarding() => File.Exists(OnboardingPath);
    private bool ShouldAutoStartOnboarding() => firstRunOnboardingPending && IsVisible &&
        !materialTrialActive && !HasCompletedOnboarding();

    private void QueueFirstRunOnboarding() =>
        Dispatcher.InvokeAsync(() => StartOnboardingTour(autoTriggered: true), DispatcherPriority.Background);

    private void StartOnboardingTour(bool autoTriggered)
    {
        if (OnboardingLayer.IsVisible || (autoTriggered && !ShouldAutoStartOnboarding())) return;
        if (materialTrialActive)
        {
            FooterStatus.Text = "方案正在运行，请在结束后再打开新手引导。";
            return;
        }
        if (!EditsValid()) return;
        OnboardingLayer.Visibility = Visibility.Visible;
        PreviewKeyDown += OnboardingKeyDown;
        SizeChanged += PositionOnboarding;
        StateChanged += PositionOnboarding;
        // A real click can replace the page or change the width of a footer button.
        OnboardingLayer.LayoutUpdated += PositionOnboarding;
        ShowOnboardingStep(0);
    }

    private void OnboardingKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || OnboardingLayer.Visibility != Visibility.Visible) return;
        e.Handled = true;
        FinishOnboarding();
    }

    private void FinishOnboarding()
    {
        PreviewKeyDown -= OnboardingKeyDown;
        SizeChanged -= PositionOnboarding;
        StateChanged -= PositionOnboarding;
        OnboardingLayer.LayoutUpdated -= PositionOnboarding;
        OnboardingLayer.Visibility = Visibility.Collapsed;
        OnboardingCard.Child = null;
        onboardingTarget = null;
        firstRunOnboardingPending = false;
        try { File.WriteAllText(OnboardingPath, "v1"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (promptOnReturn) Dispatcher.InvokeAsync(OfferDownloadedUpdate, DispatcherPriority.Background);
    }

    private void ShowOnboardingStep(int index)
    {
        var step = TourSteps[index];
        if (page != step.Page)
        {
            Go(step.Page);
            if (page != step.Page) return;
        }
        onboardingStep = index;
        onboardingTarget = null;
        lastTourLayout = default;
        var stack = new StackPanel();
        var header = new DockPanel();
        var skip = Button("跳过引导", FinishOnboarding);
        skip.Style = Resource<Style>("GhostButton");
        skip.Margin = new(0);
        skip.Padding = new(8, 3, 8, 3);
        skip.FontSize = 12;
        DockPanel.SetDock(skip, Dock.Right);
        header.Children.Add(skip);
        var progress = Pill(MonoText($"新手引导 · {index + 1} / {TourSteps.Length}", 11, false, "AccentBrush"));
        progress.BorderThickness = new(1);
        progress.SetResourceReference(Border.BorderBrushProperty, "TintBorderBrush");
        header.Children.Add(progress);
        stack.Children.Add(header);

        var title = Text(step.Title, 15, true, "TextBrush");
        title.Margin = new(0, 12, 0, 6);
        stack.Children.Add(title);
        var body = Text(step.Body, 13, false, "MutedBrush");
        body.LineHeight = 21;
        stack.Children.Add(body);
        bool last = index == TourSteps.Length - 1;
        var hint = Text(last
            ? "点高亮图标可切换主题试试，确认后点「开始使用」完成引导（按 Esc 随时退出）"
            : "可直接点击高亮区域体验，或点「下一步」继续（按 Esc 随时退出）", 11.5, false, "DimBrush");
        hint.Margin = new(0, 10, 0, 0);
        hint.LineHeight = 18;
        stack.Children.Add(hint);

        var footer = new DockPanel { Margin = new(0, 14, 0, 0) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(actions, Dock.Right);
        if (index > 0)
        {
            var back = Button("上一步", () => ShowOnboardingStep(index - 1));
            back.Height = 30;
            back.Padding = new(11, 0, 11, 0);
            back.FontSize = 12;
            actions.Children.Add(back);
        }
        var next = last ? Button("开始使用", FinishOnboarding) : Button("下一步", () => ShowOnboardingStep(index + 1));
        next.Style = Resource<Style>("PrimaryButton");
        next.Margin = new(0);
        next.Height = 30;
        next.Padding = new(13, 0, 13, 0);
        next.FontSize = 12;
        actions.Children.Add(next);
        footer.Children.Add(actions);
        var dots = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < TourSteps.Length; i++)
        {
            var dot = new Border { Width = i == index ? 18 : 5, Height = 5, CornerRadius = new(2.5), Margin = new(0, 0, 5, 0) };
            dot.SetResourceReference(Border.BackgroundProperty, i == index ? "AccentBrush" : "StrongLineBrush");
            dots.Children.Add(dot);
        }
        footer.Children.Add(dots);
        stack.Children.Add(footer);
        OnboardingCard.Child = stack;
        next.Focus();
    }

    private void PositionOnboarding(object? sender, EventArgs e)
    {
        var layer = OnboardingLayer.RenderSize;
        var card = OnboardingCard.RenderSize;
        if (!OnboardingLayer.IsVisible || !OnboardingCard.IsArrangeValid || card.Height <= 0 ||
            layer.Width < card.Width + 32 || layer.Height < card.Height + 32) return;

        var step = TourSteps[onboardingStep];
        if (onboardingTarget is null || !IsAncestorOf(onboardingTarget)) onboardingTarget = step.Target(this);
        var target = onboardingTarget;
        var cutout = Rect.Empty;
        if (target.IsVisible && target.ActualWidth > 0 && target.ActualHeight > 0 && IsAncestorOf(target))
        {
            // The target and overlay are in sibling branches of the shell grid.
            cutout = target.TransformToVisual(OnboardingLayer).TransformBounds(new Rect(target.RenderSize));
            cutout.Inflate(5, 5);
            cutout.Intersect(new Rect(4, 4, layer.Width - 8, layer.Height - 8));
        }
        if (lastTourLayout == (cutout, layer, card)) return;
        lastTourLayout = (cutout, layer, card);
        var position = FindTourPosition(layer, card, cutout, target == DailyNav ? Dock.Right : step.Side);
        OnboardingCard.RenderTransform = new TranslateTransform(position.X, position.Y);
        OnboardingSpotlight.Visibility = cutout.IsEmpty ? Visibility.Hidden : Visibility.Visible;
        var full = new RectangleGeometry(new Rect(layer));
        if (cutout.IsEmpty)
        {
            OnboardingScrim.Data = full;
            return;
        }
        OnboardingScrim.Data = new CombinedGeometry(GeometryCombineMode.Exclude, full, new RectangleGeometry(cutout, 8, 8));
        OnboardingSpotlight.Width = cutout.Width;
        OnboardingSpotlight.Height = cutout.Height;
        OnboardingSpotlight.RenderTransform = new TranslateTransform(cutout.X, cutout.Y);
    }

    private static Point FindTourPosition(Size layer, Size card, Rect hole, Dock preferred)
    {
        const double gap = 14, inset = 16;
        if (!hole.IsEmpty)
        {
            double maxX = layer.Width - card.Width - inset, maxY = layer.Height - card.Height - inset;
            double x = Math.Clamp(hole.X + (hole.Width - card.Width) / 2, inset, maxX);
            double y = Math.Clamp(hole.Y + (hole.Height - card.Height) / 2, inset, maxY);
            foreach (var side in new[] { preferred, Dock.Bottom, Dock.Top, Dock.Right, Dock.Left })
            {
                switch (side)
                {
                    case Dock.Bottom when hole.Bottom + gap <= maxY: return new(x, hole.Bottom + gap);
                    case Dock.Top when hole.Top - gap - card.Height >= inset: return new(x, hole.Top - gap - card.Height);
                    case Dock.Right when hole.Right + gap <= maxX: return new(hole.Right + gap, y);
                    case Dock.Left when hole.Left - gap - card.Width >= inset: return new(hole.Left - gap - card.Width, y);
                }
            }
        }
        return new((layer.Width - card.Width) / 2, (layer.Height - card.Height) / 2);
    }
}
