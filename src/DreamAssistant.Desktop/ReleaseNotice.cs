using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Documents;
using System.Windows.Media;
using System.Text.RegularExpressions;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private AppDialog? releaseNotice;

    private sealed record PastReleaseNotice(string Version, string Date, string Title, string Body);

    private const string LocalNews = """
        - 修复了近期 Issues 中反馈的多个问题。
        - 优化了部分功能的执行逻辑与界面体验。
        - 精简了部分功能，修复了其他已知 Bug。

        感谢大家的使用与反馈！如遇问题或有改进建议，欢迎通过 GitHub Issues 反馈。❤️
        """;

    private const string NewYearNews = """
        元旦快乐！本次更新已适配游戏官方 V59.7 版本。

        - 新增噩梦魔音幽谷及相关日常、支线任务。
        - 同步元旦系列活动、商城商品及最新物品资料。
        - 完善双人角色宝箱领取、悬赏任务及掉落统计。
        - 修复 Issue 中反馈的装备打造二级密码误判问题。
        - 优化部分界面及运行提示，修复其他已知 Bug。

        本次更新涉及的内容较多，部分功能可能仍存在测试不充分的情况。如在使用过程中遇到问题，欢迎随时前往 GitHub Issues 反馈。

        感谢大家的支持与反馈，祝各位新年快乐！
        """;

    private const string IssueFixNews = """
        本次更新修复了大家在 Issue #2 和 #3 中反馈的几个问题。
        软件测试可能未覆盖所有使用场景，如遇异常，欢迎随时在 GitHub Issues 反馈！✨
        """;

    private const string WinterNews = """
        🎲 重新导入日常方案，就能勾选投骰子和守卫须弥山啦！
        🎁 打开「当期活动」，查云霄签到奖励、凶兽地图和限时礼包。
        ✨ 修复了签到、背包整理和日常任务中的一些 Bug。
        """;

    private const string ChristmasNews = """
        祝各位造梦玩家圣诞快乐！🎄 愿大家省下刷日常的时间，玩得开心、欧气满满。

        本次 v0.77.0 更新：
        · 新增「当期活动」专区与「生存大冒险」一键自动答题，并精简隐藏过期活动。
        · 同步新主线「魔音幽谷」，新增全副本主要掉落预览与全界面实时次数显示。
        · 全面加固防封安全校验，打磨全新磨砂玻璃质感与快捷交互体验。
        """;

    private const string MainlineNews = """
        感谢社区玩家在 Issue #1 反馈的问题！本次 v0.76.4 主要更新：

        · 普通主线补齐 Boss 房：西牛贺洲、幽冥血海、六欲魔天共 21 个分房关卡现会自动续刷普通 Boss 房，血河池补齐二阶段，已有方案无需重建。
        · 新增首次打开新手引导：6 步交互式引导带你快速上手，随时可在「设置」重看。
        · 优化在线更新与界面：默认采用「玄墨深色」主题，更新支持先询问/跳过当前版本，失败时提供手动下载链接，并修正顶栏徽章对齐等细节。

        注：具体制作书掉落仍以游戏实际掉率为准，实机刷图如遇异常欢迎在 Issue 反馈。
        """;

    private const string TemplateNews = """
        本次更新重点优化了「执行方案」的模板导入体验，并升级为可回看历史版本的累计式公告：

        · 新增「导入日常方案」：一键新建包含 9 项非战斗任务的轻量方案（自动学艺、群组签到、周末双倍、联盟贡献、神秘商店、4399 冒险领骰子、造梦寻宝、每日点赞、活跃宝箱），适合只想快速收菜、不刷战斗副本的玩家。
        · 保留「导入全部活动」：完整导入 35 项日常与副本活动模板，方便按需自由编排。
        · 两种导入方式都会自动新建独立方案并顺延编号，不会覆盖原有配置，也不会自动开始执行；涉及消耗的选项仍需手动勾选确认。
        · 累计式版本公告：往下滚动即可随时回看以往版本的更新记录与开源防骗说明。
        """;

    private static readonly PastReleaseNotice[] PreviousNotices =
    [
        new(
            "0.77.3",
            "2026-12-30",
            "元旦活动与 V59.7 适配",
            NewYearNews),
        new(
            "0.77.2",
            "2026-12-28",
            "悬赏与周末双倍修复",
            IssueFixNews),
        new(
            "0.77.1",
            "2026-12-27",
            "日常方案与活动指南",
            WinterNews),
        new(
            "0.77.0",
            "2026-12-25",
            "当期活动与魔音幽谷",
            ChristmasNews),
        new(
            "0.76.4",
            "2026-12-22",
            "主线分房与新手引导",
            MainlineNews),
        new(
            "0.76.3",
            "2026-12-16",
            "执行方案模板与历史公告",
            TemplateNews),
        new(
            "0.76.2",
            "2026-12-16",
            "首个公开发布版本",
            """
            我们开发并开源「造梦行囊」的初心很简单：希望能帮热爱《造梦西游4》的玩家们省下每天机械重复的日常时间，把精力留给真正有趣的游戏体验。

            本软件永久免费、代码公开透明（GPL-3.0 协议），没有任何收费项目、卡密或会员门槛。请务必仅通过官方 GitHub 仓库免费下载，切勿轻信任何收费群、倒卖包或来路不明的闭源工具，谨防上当受骗或造成账号损失。

            核心能力概览：
            · 日常与副本：一键日常、执行方案编排（支持按当前筛选全选/取消全选）、快捷副本 3 槽位、悬赏检索与官方档期核对
            · 物资与推算：道具/装备/羽毛整理、属性对比、打造与法宝合成预算、商城兑换核对
            · 辅助与工具：宠物坐骑资质筛选、九转炼丹练习与辅助、独立运行输出与 GitHub 正式版安全更新

            安全提醒：出售、分解、放生、兑换等不可逆操作请在确认弹窗中仔细核对账号、存档与数量；实验性「前台自动放生」默认关闭，建议保持关闭并使用背包回读手动核对。
            """)
    ];

    private const string AnnouncementIconPattern = @"(🎄|✨|🎁|🎉|🔥|🎲|❤)\uFE0F?";

    private static TextBlock BuildRichAnnouncementText(string text)
    {
        var block = AppDialog.Label("");
        AutomationProperties.SetName(block, text);
        int start = 0;
        foreach (Match match in Regex.Matches(text, AnnouncementIconPattern))
        {
            if (start < match.Index) block.Inlines.Add(new Run(text[start..match.Index]));
            var icon = AnnouncementIcon(match.Groups[1].Value);
            AutomationProperties.SetName(icon, match.Value);
            block.Inlines.Add(new InlineUIContainer(icon) { BaselineAlignment = BaselineAlignment.Center });
            start = match.Index + match.Length;
        }
        if (start < text.Length) block.Inlines.Add(new Run(text[start..]));
        return block;
    }

    private static Viewbox AnnouncementIcon(string symbol)
    {
        var art = new Canvas { Width = 24, Height = 24 };
        void Shape(string color, string path)
        {
            var fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            fill.Freeze();
            art.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse(path), Fill = fill });
        }
        void Dot(Brush fill, double x, double y)
        {
            var ornament = new System.Windows.Shapes.Ellipse { Fill = fill, Width = 3.6, Height = 3.6 };
            Canvas.SetLeft(ornament, x - 1.8);
            Canvas.SetTop(ornament, y - 1.8);
            art.Children.Add(ornament);
        }

        const string gold = "#FFB514", red = "#F04346";
        switch (symbol)
        {
            case "🎲":
                Shape("#C12D41", "M6 3 H18 Q22 3 22 7 V19 Q22 23 18 23 H6 Q2 23 2 19 V7 Q2 3 6 3 Z");
                Shape("#F45657", "M6 1 H18 Q22 1 22 5 V17 Q22 21 18 21 H6 Q2 21 2 17 V5 Q2 1 6 1 Z");
                Shape("#FF8680", "M4 6 Q4 3 7 3 H17 Q19 3 20 5 H7 Q5 5 4 6 Z");
                foreach (var (x,y) in new[] {(7,6),(17,6),(12,11),(7,16),(17,16)})
                    Dot(Brushes.White,x,y);
                break;
            case "🎄":
                Shape("#AA5A2B", "M10 17 H14 V24 H10 Z");
                Shape("#08734C", "M12 6 L23 20 Q12 23 1 20 Z");
                Shape("#0EAB63", "M12 4 L21 14 Q12 18 3 14 Z");
                Shape("#40CF77", "M12 2 L18.5 10 Q12 13 5.5 10 Z");
                Shape(gold, "M12 0 L13.4 2.5 16.4 3 14.2 5 14.7 8 12 6.5 9.3 8 9.8 5 7.6 3 10.6 2.5 Z");
                Dot(Brushes.Crimson, 10, 11);
                Dot(Brushes.Gold, 15, 14);
                Dot(Brushes.Gold, 7, 18);
                Dot(Brushes.OrangeRed, 17, 19);
                break;
            case "✨":
                Shape(gold, "M10 3 Q11 12 19 13 Q11 14 10 24 Q9 14 1 13 Q9 12 10 3 Z");
                Shape("#FFF4B0", "M10 9 L12 13 10 17 8 13 Z");
                Shape("#FFE258", "M19 0 L20.5 4 24 5.5 20.5 7 19 11 17.5 7 14 5.5 17.5 4 Z M20 15 L21 18 24 19 21 20 20 23 19 20 16 19 19 18 Z");
                break;
            case "🎁":
                Shape("#BC2144", "M3 9 H21 V23 H3 Z");
                Shape(red, "M1 6 H23 V12 H1 Z M3 13 H16 V23 H3 Z");
                Shape(gold, "M10 6 H14 V23 H10 Z M12 7 C-5 7 9 -7 12 5 C15 -7 29 7 12 7 Z");
                Shape("#FFE376", "M10 6 H14 V12 H10 Z");
                break;
            case "❤":
                Shape(red, "M12 22 C10 20 1 14 1 8 A6 6 0 0 1 12 5 A6 6 0 0 1 23 8 C23 14 14 20 12 22 Z");
                Shape("#FF9797", "M4 9 C3 6 6 3 9 5 C6 5 5 7 4 9 Z");
                break;
            case "🎉":
                Shape(gold, "M1 23 L6 6 18 18 Z");
                Shape("#ED3968", "M3 16 L4 12 12 20 8 21 Z M6 6 Q14 6 18 18 Q10 16 6 6 Z");
                Shape("#16B9A0", "M11 9 Q15 3 10 2 L13 0 Q18 4 11 9 Z M15 13 Q23 8 24 15 L21 15 Q21 12 15 13 Z");
                Dot(Brushes.OrangeRed, 20, 4);
                Dot(Brushes.MediumPurple, 18, 9);
                break;
            case "🔥":
                Shape("#F34120", "M12 24 C2 24 0 14 6 7 Q6 11 9 11 Q15 6 11 0 Q19 3 17 11 L20 7 C25 17 19 24 12 24 Z");
                Shape("#FF9821", "M12 24 Q3 21 9 13 L11 16 Q15 13 14 9 Q23 20 12 24 Z");
                Shape("#FFEA65", "M12 24 Q8 22 13 17 Q18 23 12 24 Z");
                break;
        }
        return new Viewbox { Child = art, Width = 16, Height = 16, Margin = new(1, 0, 2, -2) };
    }

    private void ShowUnreadNotice(object? sender,EventArgs args)
    {
        ContentRendered-=ShowUnreadNotice;
        if(!IsVisible)return;
        ShowReleaseNotice(true);
        if (firstRunOnboardingPending)
        {
            if (releaseNotice is { } notice)
            {
                notice.Closed += AfterNotice;
                void AfterNotice(object? sender, EventArgs e)
                {
                    notice.Closed -= AfterNotice;
                    QueueFirstRunOnboarding();
                }
            }
            else QueueFirstRunOnboarding();
        }
        _=CheckReleaseAsync(false);
    }

    // The updater may cache the complete Markdown release, including the
    // heading already displayed by the native dialog.
    private static string NoticeBody(string text, Version version)
    {
        var newline = text.IndexOf('\n');
        if (newline < 0 || text[..newline].Trim() != $"# 🎉 造梦行囊 v{version} 更新公告") return text;
        var body = text[(newline+1)..].Trim();
        return body.Length == 0 ? text : body;
    }

    private void ShowReleaseNotice(bool onlyUnread,string? text=null,Version? version=null)
    {
        if(text==null)
        {
            text=LocalNews;
            var notes=new FileInfo(Path.Combine(store.DirectoryPath,$"notice-{ReleaseUpdate.Current}.txt"));
            try
            {
                if(notes.Exists && notes.Length is >0 and <32768)text=File.ReadAllText(notes.FullName);
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        }
        if(readOnlyUseBuild || string.IsNullOrWhiteSpace(text))return;
        if(releaseNotice is {} existing){existing.Activate();return;}
        var path=Path.Combine(store.DirectoryPath,"hidden-notice-version.txt");
        string noticeVersion=(version??ReleaseUpdate.Current).ToString();
        bool hidden=false;
        try
        {
            if(File.Exists(path) && new FileInfo(path).Length<40 && File.ReadAllText(path)==noticeVersion)hidden=true;
            if(onlyUnread && hidden)return;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { }
        var window=new AppDialog(this,"版本公告",728){ShowActivated=captureDirectory==null};
        releaseNotice=window;
        var header = VersionHeader("造梦行囊", noticeVersion, 18);
        var celebration = AnnouncementIcon("🎉");
        AutomationProperties.SetName(celebration, "🎉");
        celebration.VerticalAlignment = VerticalAlignment.Center;
        celebration.Margin = new(0,0,8,0);
        header.Children.Insert(0, celebration);
        var heading = Text("更新公告", 16, true);
        heading.VerticalAlignment = VerticalAlignment.Center;
        heading.Margin = new(10,0,0,0);
        header.Children.Add(heading);
        header.Margin = new(0, 0, 0, 12);
        var latestTag = Pill(Text("最新版本", 11, true, "AccentBrush"), "TintBrush");
        latestTag.BorderThickness = new(1);
        latestTag.SetResourceReference(Border.BorderBrushProperty, "TintBorderBrush");
        latestTag.Margin = new(8, 0, 0, 0);
        header.Children.Add(latestTag);
        var openSource = Pill(Text("免费开源", 11, true, "SuccessBrush"), "SuccessTintBrush");
        openSource.Margin = new(6, 0, 0, 0);
        header.Children.Add(openSource);
        window.Body.Children.Add(header);

        var timeline = new StackPanel();
        var timelineScroll = Scroll(timeline);
        var announcement = BuildRichAnnouncementText(NoticeBody(text, version ?? ReleaseUpdate.Current));
        announcement.LineHeight = 27;
        var currentCard = Callout(announcement, "HeroSurfaceBrush", "TintBorderBrush");
        currentCard.CornerRadius = new(10);
        currentCard.Padding = new(16, 14, 16, 14);
        timeline.Children.Add(currentCard);

        var pastEntries = PreviousNotices.Where(p => !string.Equals(p.Version, noticeVersion, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (pastEntries.Length > 0)
        {
            Border PastCard(PastReleaseNotice past)
            {
                var pastStack = new StackPanel();
                var pastHeader = new DockPanel { Margin = new(0, 0, 0, 6) };
                var pastDate = MonoText(past.Date, 11, false, "DimBrush");
                pastDate.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(pastDate, Dock.Right);
                pastHeader.Children.Add(pastDate);

                var pastLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var pastVer = Pill(MonoText("v" + past.Version, 11, true, "MutedBrush"), "ElevatedBrush");
                pastVer.BorderThickness = new(1);
                pastVer.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
                pastVer.Margin = new(0, 0, 8, 0);
                pastLeft.Children.Add(pastVer);
                var pastTitle = Text(past.Title, 13, true, "TextBrush");
                pastTitle.VerticalAlignment = VerticalAlignment.Center;
                pastLeft.Children.Add(pastTitle);
                pastHeader.Children.Add(pastLeft);
                pastStack.Children.Add(pastHeader);

                var pastBody = BuildRichAnnouncementText(past.Body.ReplaceLineEndings("\n").Replace("\n\n", "\n"));
                pastBody.FontSize = 12.5;
                pastBody.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                pastBody.LineHeight = 20;
                pastStack.Children.Add(pastBody);

                var pastCard = new Border { Child = pastStack, CornerRadius = new(8), BorderThickness = new(1), Padding = new(14, 12, 14, 12), Margin = new(0, 0, 0, 10) };
                pastCard.SetResourceReference(Border.BackgroundProperty, "CardBrush");
                pastCard.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
                return pastCard;
            }

            var history = new StackPanel();
            foreach (var past in pastEntries) history.Children.Add(PastCard(past));
            var expander = new Expander
            {
                Header = $"查看历史公告（{pastEntries.Length} 个版本）",
                IsExpanded = false, Content = history, Padding = new(0, 8, 0, 0),
                Margin = new(0, 12, 0, 0), FontSize = 12.5
            };
            expander.SetResourceReference(Control.ForegroundProperty, "MutedBrush");
            expander.Expanded += (_, _) => expander.Dispatcher.InvokeAsync(() =>
            {
                if (expander.IsExpanded)
                    timelineScroll.ScrollToVerticalOffset(expander.TranslatePoint(new Point(), timeline).Y);
            }, System.Windows.Threading.DispatcherPriority.Loaded);
            expander.Collapsed += (_, _) => timelineScroll.ScrollToTop();
            timeline.Children.Add(expander);
        }

        timelineScroll.MaxHeight = Math.Max(240, Math.Min(790, WindowSizing.Area(this).Height - 320));
        timelineScroll.Padding = new(0, 0, 4, 0);
        window.Body.Children.Add(timelineScroll);

        var mute=new CheckBox{Content="下次更新前不再显示",IsChecked=hidden,Margin=new(0,12,0,0)};
        window.Body.Children.Add(mute);
        window.AddAction("我知道了",DialogChoice.Primary,true,true);
        window.Closed+=(_,_)=>{
            releaseNotice=null;
            if(promptOnReturn)Dispatcher.BeginInvoke(new Action(OfferDownloadedUpdate));
            if((mute.IsChecked==true)==hidden)return;
            try{File.WriteAllText(path,mute.IsChecked==true?noticeVersion:"");}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
            {AppendOutput("无法保存消息已读状态，下次启动可能再次显示。",true);}
        };
        window.Show();
    }
}
