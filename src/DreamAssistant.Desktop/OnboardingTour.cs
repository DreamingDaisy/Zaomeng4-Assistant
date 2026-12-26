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
        new("routine", w => w.AccountButton, Dock.Bottom, "先连接账号并选定存档",
            "点击这里前往「账号存档」，登录 4399 官方账号并选择目标角色存档。所有日常、活动与背包操作都会严格绑定当前存档，避免误操作其他角色。"),
        new("routine", w => Descendants<Button>(w.PageHost).FirstOrDefault(b => Equals(b.Content, "一键日常")) ?? w.RoutineNav,
            Dock.Bottom, "核心功能一：点开「一键日常」看看",
            "软件最常用的入口就在这里！现在就可以直接点一下高亮的「一键日常」打开看看：里面把福禄寿、竞技场、斗宠、守卫须弥山、螺旋地狱等全套日常都整理好了，勾选想做的就能一键跑完，且按存档单独保存配置。"),
        new("events", w => w.EventsNav, Dock.Right, "核心功能二：当期活动一键直达",
            "另一大核心就是「当期活动」！这里只展示《造梦西游4》正在开放的当期活动与福利，已自动隐藏过期项，点一下即可开刷或一键加入方案。"),
        new("farming", w => w.FarmingNav, Dock.Right, "副本刷取与掉落预览",
            "单刷主线、噩梦、弥天神域或其他副本时点这里，选中关卡就能直接看掉落物；右上角还提供「刷灵魂」「一键通关」等常用快捷入口。"),
        new("inventory", w => w.InventoryNav, Dock.Right, "背包整理、羽毛分解与商城兑换",
            "进入存档后可随时回读道具、装备与羽毛背包，支持一键分解低品质羽毛、装备属性对比、打造材料推算，以及在售商城商品兑换。"),
        new("routine", w => w.ThemeToggle, Dock.Bottom, "随时切换主题与重看引导",
            "点这里试试一键在「玄墨深色」与「宣纸浅色」间切换！之后随时可在「设置」里检查更新，或重新打开本新手引导。")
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
            : index == 1
                ? "直接点一下高亮的「一键日常」即可打开查看全部内置日常；看完关掉弹窗再点「下一步」（按 Esc 随时退出）"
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
        var position = FindTourPosition(layer, card, cutout, target == DailyNav || target == RoutineNav ? Dock.Right : step.Side);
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
