using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private sealed class OrganizerSelection
    {
        public string Search { get; set; } = "";
        public string Quality { get; set; } = "全部品质";
        public string Part { get; set; } = "全部部位";
        public GameInventoryBag? Bag { get; set; }
        public HashSet<int> Selected { get; } = [];
    }

    private ItemPictures? gearPictures;
    private string? gearFolder;
    private WrapPanel GearPictureControls(Action refresh, bool feathers=false)
    {
        var controls=new WrapPanel();
        var show=new CheckBox {Content=feathers ? "显示羽毛图片" : "显示装备图片",IsChecked=gearPictures!=null,VerticalAlignment=VerticalAlignment.Center,
            Margin=new(2,0,10,0),ToolTip="装备、法宝、羽毛共用。先读物品编号.png，再按资源编号查找 resource、equipment、prop 或所选目录。仅本次运行有效。"};
        var pick=Button(feathers ? "图片目录…" : "选择装备图片目录",()=>{});
        pick.Margin=new(0);
        pick.FontSize=12;
        pick.Padding=new(8,5,8,5);
        void Apply()
        {
            var path=gearFolder??itemIconFolder??System.IO.Path.Combine(store.DirectoryPath,"ItemIcons");
            gearPictures=show.IsChecked==true ? PicturesFor(path) : null;
            pick.ToolTip=path;
            refresh();
        }
        show.Click+=(_,_)=>Apply();
        pick.Click+=(_,_)=>{
            if(captureDirectory!=null)return;
            var dialog=new Microsoft.Win32.OpenFolderDialog {Title="选择本机装备图片目录（本次运行有效）"};
            if(dialog.ShowDialog(this)!=true)return;
            if(!ItemPictures.Local(dialog.FolderName)){Notice("请选择本机磁盘上的图片目录。");return;}
            gearFolder=dialog.FolderName;
            show.IsChecked=true;
            Apply();
        };
        controls.Children.Add(show);
        controls.Children.Add(pick);
        return controls;
    }
    private void AddGearPicture(Panel parent,uint id,bool feather=false)
    {
        if(gearPictures?.Gear(id,feather) is {} picture)
            parent.Children.Add(new Image {Source=picture,Width=36,Height=36,Margin=new(0,0,8,0),
                ToolTip=$"图片资源 #{(feather ? ItemIconCatalog.Find(id) : ItemIconCatalog.Gear(id))}"});
    }

    private readonly OrganizerSelection equipmentOrganizer = new();
    private readonly OrganizerSelection featherOrganizer = new();
    private const string LowFeatherQualities = "低品质（绿、蓝、紫）";
    private const string LegacyEquipmentQualities = "白、绿、蓝、紫、橙";

    private static HashSet<GameInventoryItem> SaleableItems(GameInventoryBag bag)
    {
        static HashSet<string> Duplicates(IEnumerable<string?> values) =>
            values.OfType<string>().GroupBy(s => s,StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count()>1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tokens=Duplicates(bag.Rows.Select(i=>i.InstanceToken));
        var keys=Duplicates(bag.Rows.Select(i=>i.ActionKey));
        var result=new HashSet<GameInventoryItem>(ReferenceEqualityComparer.Instance);
        foreach(var item in bag.Rows)
            if(item is {Locked:false,Quantity:1} && Guid.TryParseExact(item.ActionKey,"N",out var key) && key!=Guid.Empty &&
                Guid.TryParseExact(item.InstanceToken,"N",out var token) && token!=Guid.Empty &&
                !tokens.Contains(item.InstanceToken!) && !keys.Contains(item.ActionKey!))
                result.Add(item);
        return result;
    }

    private UIElement BuildEquipmentOrganizer(GameInventoryBag bag, bool current, bool feathers = false, Action<int>? updateFreed = null)
    {
        var selection = feathers ? featherOrganizer : equipmentOrganizer;
        string itemType = feathers ? "羽毛" : "装备";
        if (!current || !ReferenceEquals(bag, selection.Bag)) selection.Selected.Clear();
        selection.Bag = current ? bag : null;
        var saleable = feathers ? null : SaleableItems(bag);
        bool protectedBag = !feathers && CurrentInventoryView is {DisposalBlocked:true} view && ReferenceEquals(view.Equipment,bag);
        var rows = bag.Rows.Select((item,index) => new EquipmentOrganizerRow(index,item,current,feathers,this,
            !feathers && (protectedBag || !saleable!.Contains(item)))).ToArray();
        string legacyQualities = feathers ? LowFeatherQualities : LegacyEquipmentQualities;
        var availableQualities = rows.Select(row => row.Quality).ToHashSet();
        IEnumerable<string> qualityOptions = feathers
            ? EquipmentOrganization.FeatherQualityOrder.Where(availableQualities.Contains)
            : EquipmentOrganization.QualityOrder.Where(availableQualities.Contains);
        if (rows.Any(row => row.MatchesLegacyQuality)) qualityOptions = qualityOptions.Prepend(legacyQualities);
        var search = new TextBox { Text = selection.Search, Tag = "搜索名称或编号" };
        UiProps.SetIconData(search, UiProps.Search);
        AutomationProperties.SetName(search, "搜索" + itemType);
        var quality = MakeFilter("全部品质", qualityOptions, selection.Quality, itemType + "品质");
        var part = MakeFilter("全部部位", rows.Select(row => row.Part).Distinct().Order(StringComparer.CurrentCulture), selection.Part, "装备部位");
        var tools = feathers ? FormGrid([search, quality]) : FormGrid([search, quality, part], columns: 3);
        var visibleCount = MonoText("");
        visibleCount.Margin = new Thickness(0, 9, 0, 10);
        var includeVisible = Button("勾选筛选结果", () => { });
        var excludeVisible = Button("取消筛选结果的勾选", () => { });
        var rebuildLegacy = Button("按品质生成清单", () => { });
        rebuildLegacy.Style = Resource<Style>("AccentTintButton");
        rebuildLegacy.ToolTip = feathers
            ? "用当前背包中未锁定的低品质羽毛（雪鸟绿、蓝凫蓝、紫燕紫）替换待整理清单。"
            : $"用当前背包中符合 {legacyQualities} 且未锁定的条目替换本地清单。";
        rebuildLegacy.IsEnabled = rows.Any(row => row.CanInclude && row.MatchesLegacyQuality);
        var filterActions = new StackPanel { Margin = new Thickness(0, 0, 0, 2) };
        var selectionActions = new WrapPanel();
        var listActions = new WrapPanel();
        AutomationProperties.SetName(selectionActions, itemType+"选择操作");
        AutomationProperties.SetName(listActions, itemType+"整理与显示");
        filterActions.Children.Add(selectionActions);
        filterActions.Children.Add(listActions);
        static void Place(Panel group, FrameworkElement element)
        {
            element.Margin=new Thickness(0,0,10,9);
            element.VerticalAlignment=VerticalAlignment.Center;
            group.Children.Add(element);
        }
        if (feathers && !readOnlyUseBuild)
        {
            var quickDisassemble = Button("一键分解低品质羽毛", async () => await ShowQuickFeatherDisassembleAsync(bag));
            quickDisassemble.Style = Resource<Style>("PrimaryButton");
            quickDisassemble.Padding = new Thickness(12, 5, 12, 5);
            quickDisassemble.FontSize = 12;
            quickDisassemble.IsEnabled = current && rows.Any(r => r.Item.QualityCode is uint q &&
                EquipmentOrganization.DisassemblableFeatherQualities.Contains(q));
            quickDisassemble.ToolTip = "选择需要一键分解的羽毛品质（默认勾选雪鸟绿、蓝凫蓝、紫燕紫；金鹏金须手动勾选；彤鹤红、赤乌橙与已锁定羽毛受保护）。";
            ToolTipService.SetShowOnDisabled(quickDisassemble, true);
            Place(selectionActions, quickDisassemble);
        }
        foreach (var action in new[] { includeVisible, excludeVisible, rebuildLegacy })
        {
            action.Padding = new Thickness(10, 5, 10, 5);
            action.FontSize = 12;
        }
        Place(selectionActions, includeVisible);
        Place(selectionActions, excludeVisible);
        Place(listActions, rebuildLegacy);
        var compare=Button("属性对比",()=>{});
        compare.Padding=new(10,5,10,5);
        compare.FontSize=12;
        Place(listActions, compare);
        EquipmentOrganizerRow[] visible = [];
        var list = new ListBox { Padding = new(0) };
        AutomationProperties.SetName(list, itemType + "列表");
        list.ItemTemplate = Resource<DataTemplate>("OrganizerRow");
        if(!feathers && !readOnlyUseBuild)
        {
            var menu=new ContextMenu();
            var title=new MenuItem {IsEnabled=false};
            var sellOne=new MenuItem {Header="出售此件…",IsEnabled=false};
            menu.Items.Add(title);
            menu.Items.Add(sellOne);
            EquipmentOrganizerRow? target=null;
            bool Eligible(EquipmentOrganizerRow entry)=>current && CanActInventory &&
                CurrentInventoryView is {DisposalBlocked:false} view && ReferenceEquals(bag,view.Equipment) &&
                ReferenceEquals(selection.Bag,bag) && ReferenceEquals(list.SelectedItem,entry) &&
                entry.CanInclude;
            AttachRowMenu(list,menu,selected=>{
                target=selected as EquipmentOrganizerRow;
                title.Header=target==null?"未选择装备":$"序号 {target.Index+1} · {target.Item.Name} · {target.Quality}";
                sellOne.IsEnabled=target!=null && Eligible(target);
            });
            sellOne.Click+=async (_,_)=>{
                if(target is {} entry && Eligible(entry))await SellSelectedAsync(bag,[entry.Item]);
            };
        }
        var tableHeader = Columns(new GridLength(34), new GridLength(1, GridUnitType.Star),
            new GridLength(96), new GridLength(86), new GridLength(90));
        tableHeader.SetResourceReference(Panel.BackgroundProperty, "ElevatedBrush");
        string[] labels = [itemType + "名称", "品质", feathers ? "数量" : "部位", "状态"];
        for (int i = 0; i < labels.Length; i++)
        {
            var label = Text(labels[i], 12, true, "MutedBrush");
            label.Margin = new Thickness(0, 7, 0, 7);
            if (i == 3) label.TextAlignment = TextAlignment.Right;
            Add(tableHeader, label, i + 1);
        }
        // Match the list viewport even when the vertical scrollbar appears.
        var headerRow = new Border { Child = tableHeader, Padding = new(0, 0, 10, 0) };
        headerRow.SetResourceReference(Border.BackgroundProperty, "ElevatedBrush");
        list.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            if (e.OriginalSource is not ScrollViewer viewer ||
                viewer.Template.FindName("PART_ScrollContentPresenter", viewer) is not ScrollContentPresenter viewport) return;
            // OrganizerRow reserves 10 DIPs on the right inside the scrollable viewport.
            double left = viewport.TranslatePoint(new Point(), list).X;
            double right = Math.Max(0, list.ActualWidth - left - viewport.ActualWidth);
            tableHeader.Margin = new Thickness(left, 0, right, 0);
        }));

        var summary = new StackPanel();
        var heading = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
        var caption = Text("整理预览", 15, true);
        caption.VerticalAlignment = VerticalAlignment.Center;
        var clear = Button("清空清单", () => { });
        clear.Style = Resource<Style>("GhostButton");
        clear.Margin = new Thickness(0);
        clear.Padding = new Thickness(8, 4, 8, 4);
        clear.FontSize = 12;
        Add(heading, caption, 0);
        Add(heading, clear, 1);
        summary.Children.Add(heading);
        var total = MonoText("", 17, true, "AccentBrush");
        total.Margin = new Thickness(0, 6, 0, 4);
        summary.Children.Add(total);
        var expectedRemaining = MonoText("");
        summary.Children.Add(expectedRemaining);
        var excluded = Text("", 12, false, "WarningBrush");
        excluded.Margin = new Thickness(0, 4, 0, 0);
        summary.Children.Add(excluded);
        var chosen = new ListBox
        {
            MaxHeight = 116, Margin = new Thickness(0, 8, 0, 0),
            ItemTemplate = Resource<DataTemplate>("ChecklistRow")
        };
        chosen.SetResourceReference(Control.BackgroundProperty, "CardBrush");
        AutomationProperties.SetName(chosen, "待整理" + itemType + "清单");
        summary.Children.Add(chosen);
        var sell = Button(feathers ? "分解所选品质羽毛" : "出售清单中的装备", () => { });
        if (!readOnlyUseBuild)
        {
            sell.Margin = new Thickness(0, 8, 0, 0);
            sell.Click += async (_, _) =>
            {
                var items = rows.Where(r => r.CanInclude && selection.Selected.Contains(r.Index)).Select(r => r.Item).ToArray();
                if (feathers && FeatherPreviewFor(items) is { } preview && CurrentInventoryView is { } snapshot)
                    await ApplyFeatherDisassemblyAsync(preview, snapshot);
                else if (!feathers) await SellSelectedAsync(bag, items);
            };
            summary.Children.Add(sell);
        }
        var side = new StackPanel();
        side.Children.Add(Elevated(summary, 13));
        var details = new StackPanel { Margin = new Thickness(0, 18, 0, 0) };
        side.Children.Add(details);

        var panel = new DockPanel();
        foreach (var row in new FrameworkElement[] { tools, visibleCount, filterActions, headerRow })
        {
            DockPanel.SetDock(row, Dock.Top);
            panel.Children.Add(row);
        }
        panel.Children.Add(list);

        FeatherDisassembly? FeatherPreviewFor(GameInventoryItem[] items)
        {
            if (items.Length == 0 || items.Any(i => i.QualityCode is not uint q ||
                !EquipmentOrganization.DisassemblableFeatherQualities.Contains(q))) return null;
            var qualities = items.Select(i => i.QualityCode!.Value).Distinct().Order().ToArray();
            var preview = EquipmentOrganization.PreviewFeatherDisassembly(CurrentInventoryView, qualities);
            return preview != null && preview.Rows.Count == items.Length &&
                preview.Rows.Zip(items).All(pair => ReferenceEquals(pair.First, pair.Second))
                ? preview : null;
        }

        void UpdatePreview()
        {
            var selected = rows.Where(row => row.CanInclude && selection.Selected.Contains(row.Index)).ToArray();
            updateFreed?.Invoke(selected.Length);
            long units = selected.Sum(row => (long)row.Item.Quantity);
            total.Text = current ? $"已选 {units:N0} 件 · 预计腾出 {selected.Length:N0} 格" : $"刷新背包后可勾选{itemType}。";
            if (selected.Length > 0 && bag.Remaining is int remaining)
            {
                expectedRemaining.Text = $"整理后预计剩余 {remaining + selected.Length:N0} 格";
                expectedRemaining.Visibility = Visibility.Visible;
            }
            else expectedRemaining.Visibility = Visibility.Collapsed;
            int withheld = current && selection.Quality == legacyQualities ? visible.Count(row => !row.CanInclude) : 0;
            excluded.Text = withheld > 0 ? $"当前有 {withheld:N0} 项已锁定或锁定状态未读取。" : "";
            if (current && !feathers)
            {
                int previewOnly=visible.Count(row=>!row.CanInclude && row.Item.Locked==false);
                int locked=visible.Count(row=>row.Item.Locked!=false);
                excluded.Text=string.Join(" ", new[]{locked>0 ? $"已锁定或锁定状态未读取 {locked} 项。" : "",
                    protectedBag ? "当前背包暂不可出售，装备仅可查看。" :
                    previewOnly>0 ? $"有 {previewOnly} 项缺少有效出售凭据或数量异常，仅可查看，未计入腾出格数。" : ""}
                    .Where(s=>s.Length>0));
            }
            excluded.Visibility = excluded.Text.Length>0 ? Visibility.Visible : Visibility.Collapsed;
            chosen.ItemsSource = selected.Select(row => row.PreviewLabel).ToArray();
            chosen.Visibility = selected.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            clear.IsEnabled = selected.Length > 0;
            sell.IsEnabled = CanActInventory && selected.Length > 0 && (feathers ?
                FeatherPreviewFor(selected.Select(r => r.Item).ToArray()) != null :
                CurrentInventoryView is {DisposalBlocked:false} saleView && ReferenceEquals(saleView.Equipment,bag) &&
                selected.All(row=>row.CanInclude));
            sell.ToolTip = feathers ? "官方一键分解按整组品质执行（支持雪鸟绿、蓝凫蓝、紫燕紫及金鹏金，彤鹤红与赤乌橙受保护）；也可直接点上方「一键分解低品质羽毛」。" :
                sell.IsEnabled ? "确认清单后按顺序出售，逐件核对背包。" :
                CurrentInventoryView?.SaleHint ?? "请选择当前存档中未锁定且可出售的装备。";
            ToolTipService.SetShowOnDisabled(sell, true);

            includeVisible.IsEnabled = visible.Any(row => row.CanInclude && !selection.Selected.Contains(row.Index));
            excludeVisible.IsEnabled = visible.Any(row => row.CanInclude && selection.Selected.Contains(row.Index));
        }

        void Populate()
        {
            selection.Search = search.Text;
            selection.Quality = (string?)quality.SelectedItem ?? "全部品质";
            selection.Part = (string?)part.SelectedItem ?? "全部部位";
            string query = selection.Search.Trim();
            var previous = list.SelectedItem as EquipmentOrganizerRow;
            foreach (var row in rows) row.Included = selection.Selected.Contains(row.Index);
            visible = rows.Where(row =>
                (selection.Quality == "全部品质" || row.Quality == selection.Quality ||
                    selection.Quality == legacyQualities && row.MatchesLegacyQuality) &&
                (selection.Part == "全部部位" || row.Part == selection.Part) &&
                (row.Item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    row.Item.ItemId.ToString(CultureInfo.InvariantCulture).Contains(query, StringComparison.Ordinal))).ToArray();
            compare.IsEnabled=visible.Length>0;
            list.ItemsSource = visible;
            list.SelectedItem = previous is not null && visible.Contains(previous) ? previous : visible.FirstOrDefault();
            visibleCount.Text = bag.Used == 0 ? "背包为空。" : visible.Length == 0 ? $"没有匹配的{itemType}。" :
                $"显示 {visible.Length:N0} 项" + (current ? $" · 可勾选 {visible.Count(row => row.CanInclude):N0} 项" : "");
            UpdatePreview();
        }

        void ChangeVisibleSelection(bool include)
        {
            var indices = visible.Where(row => row.CanInclude).Select(row => row.Index);
            if (include) selection.Selected.UnionWith(indices);
            else selection.Selected.ExceptWith(indices);
            Populate();
        }

        list.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, args) =>
        {
            if (args.OriginalSource is not CheckBox { DataContext: EquipmentOrganizerRow entry } box || !entry.CanInclude) return;
            if (box.IsChecked == true) selection.Selected.Add(entry.Index);
            else selection.Selected.Remove(entry.Index);
            entry.Included = box.IsChecked == true;
            list.SelectedItem = entry;
            UpdatePreview();
        }));
        compare.Click+=(_,_)=>{
            var target=CompareGear(itemType,visible,list.SelectedItem as EquipmentOrganizerRow);
            if(target==null || !visible.Contains(target) || current && !ReferenceEquals(selection.Bag,bag))return;
            list.SelectedItem=target;
            list.ScrollIntoView(target);
        };
        includeVisible.Click += (_, _) => ChangeVisibleSelection(include: true);
        excludeVisible.Click += (_, _) => ChangeVisibleSelection(include: false);
        rebuildLegacy.Click += (_, _) =>
        {
            selection.Selected.Clear();
            selection.Selected.UnionWith(rows.Where(row => row.CanInclude && row.MatchesLegacyQuality).Select(row => row.Index));
            search.Clear();
            part.SelectedItem = "全部部位";
            quality.SelectedItem = legacyQualities;
            Populate();
        };
        clear.Click += (_, _) => { selection.Selected.Clear(); Populate(); };
        search.TextChanged += (_, _) => Populate();
        quality.SelectionChanged += (_, _) => Populate();
        part.SelectionChanged += (_, _) => Populate();
        list.SelectionChanged += (_, _) =>
        {
            details.Children.Clear();
            if (list.SelectedItem is EquipmentOrganizerRow row) ShowInventoryItemDetails(details, row.Item, equipment: true, feathers);
        };
        Place(listActions, GearPictureControls(()=>{
            list.Items.Refresh();
            details.Children.Clear();
            if(list.SelectedItem is EquipmentOrganizerRow selectedRow)ShowInventoryItemDetails(details,selectedRow.Item,true,feathers);
        }, feathers));
        Populate();
        return WorkbenchSplit(panel, side);

        static ComboBox MakeFilter(string all, IEnumerable<string> values, string preferred, string label)
        {
            var choices = new[] { all }.Concat(values).ToArray();
            var filter = new ComboBox { ItemsSource = choices, SelectedItem = choices.Contains(preferred) ? preferred : all };
            AutomationProperties.SetName(filter, label);
            return filter;
        }
    }

    private async Task ShowQuickFeatherDisassembleAsync(GameInventoryBag bag)
    {
        var snapshot = CurrentInventoryView;
        var (dialog, selected) = QuickFeatherDialog(bag, snapshot);
        dialog.ShowDialog();
        if (dialog.Choice == DialogChoice.Primary && selected() is { } active && snapshot != null &&
            CanActInventory && ReferenceEquals(CurrentInventoryView, snapshot))
            await ApplyFeatherDisassemblyAsync(active, snapshot, skipConfirm: true);
    }

    private (AppDialog Dialog, Func<FeatherDisassembly?> Selected) QuickFeatherDialog(
        GameInventoryBag bag, GameInventoryReadback? snapshot)
    {
        var rows = bag.Rows;
        var dialog = new AppDialog(this, "一键分解低品质羽毛", Math.Min(610,SystemParameters.WorkArea.Width));
        if(snapshot!=null)
        {
            var save=Text(SaveCaption(snapshot.Save.SaveId),14,true);
            save.Margin=new(0,0,0,6);
            dialog.Body.Children.Add(save);
        }
        dialog.Body.Children.Add(HelpText("按品质整组分解，包含被筛选隐藏的羽毛。操作不可撤销。"));
        dialog.Body.Children.Add(HelpText("彤鹤之羽（神器·红）、赤乌之羽（上古·橙）和已锁定羽毛受保护。"));
        var picks = new List<(uint Code, CheckBox Box)>();
        var boxStack = new StackPanel();
        foreach (uint code in EquipmentOrganization.DisassemblableFeatherQualities)
        {
            var matching = rows.Where(r => r.QualityCode == code).ToArray();
            long units = matching.Sum(r => (long)r.Quantity);
            int locked = matching.Count(r => r.Locked != false);
            var line=Columns(new GridLength(1,GridUnitType.Star),GridLength.Auto);
            line.Margin=new(2,7,2,7);
            var box = new CheckBox
            {
                Content = EquipmentOrganization.FeatherQualityName(code),
                IsEnabled = matching.Length > 0,
                IsChecked = matching.Length > 0 && EquipmentOrganization.LowFeatherQualities.Contains(code),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0,0,10,0)
            };
            AutomationProperties.SetName(box, "分解羽毛品质_" + code);
            picks.Add((code, box));
            Add(line,box,0);
            var counts=new StackPanel {HorizontalAlignment=HorizontalAlignment.Right};
            var caption=matching.Length==0 ? "背包暂无" : $"{matching.Length:N0} 格 / {units:N0} 件";
            var amount=Text(caption,12.5,matching.Length>0,matching.Length==0 ? "MutedBrush" : "TextBrush");
            amount.HorizontalAlignment=HorizontalAlignment.Right;
            counts.Children.Add(amount);
            if(locked>0 || code==4 && matching.Length>0)
            {
                var hint=HelpText(locked>0 ? $"{locked} 格已锁定或状态未读" : "手动勾选，分解前再次确认");
                hint.HorizontalAlignment=HorizontalAlignment.Right;
                counts.Children.Add(hint);
            }
            Add(line,counts,1);
            boxStack.Children.Add(line);
        }
        var choices=Callout(boxStack);
        choices.Margin=new(0,12,0,10);
        dialog.Body.Children.Add(choices);
        var summary = Text("", 12.5, true);
        summary.Margin = new Thickness(0, 2, 0, 8);
        summary.LineHeight = 20;
        dialog.Body.Children.Add(summary);
        var previewText = Text("", 12, false, "MutedBrush");
        previewText.LineHeight=22;
        previewText.Margin=new(0,0,10,0);
        var previewScroll = Scroll(previewText);
        previewScroll.MaxHeight = 160;
        dialog.Body.Children.Add(previewScroll);
        dialog.AddAction("取消", DialogChoice.Cancel, isDefault: true);
        var confirm = dialog.AddAction("确认一键分解", DialogChoice.Primary, primary: true);
        FeatherDisassembly? active = null;
        void Refresh()
        {
            var selected = picks.Where(p => p.Box.IsChecked == true).Select(p => p.Code).ToArray();
            var matched = rows.Where(r => r.QualityCode is uint q && selected.Contains(q)).ToArray();
            active = snapshot != null && ReferenceEquals(snapshot.Feathers, bag)
                ? EquipmentOrganization.PreviewFeatherDisassembly(snapshot, selected) : null;
            if (selected.Length == 0)
            {
                summary.Text = "请至少勾选一种要分解的羽毛品质。";
                previewText.Text = "";
            }
            else if (matched.Length == 0)
            {
                summary.Text = "当前背包中没有符合所选品质的羽毛。";
                previewText.Text = "";
            }
            else if (matched.Any(r => r.Locked != false))
            {
                summary.Text = "所选品质中包含已锁定或锁定状态未读取的羽毛，为防止误操作暂不可整组分解。";
                previewText.Text = string.Join("\n", matched.Select(i =>
                    $"{EquipmentOrganization.FeatherQualityName(i.QualityCode)} · {i.Name} × {i.Quantity}" +
                    (i.Locked == true ? "（已锁定）" : i.Locked == null ? "（锁定状态未读）" : "")));
            }
            else if (rows.Any(r => r.QualityCode is not uint q || !EquipmentOrganization.FeatherQualityCodes.Contains(q)))
            {
                summary.Text = "背包中存在未识别品质的羽毛，暂不允许一键分解。";
                previewText.Text = "";
            }
            else if (snapshot?.FeatherProtectionHint is { } hint)
            {
                summary.Text = hint;
                previewText.Text = "";
            }
            else if (snapshot==null || !ReferenceEquals(snapshot.Feathers,bag) || bag.Remaining is null or <0 || bag.Rows.Count!=bag.Used)
            {
                summary.Text = "请刷新当前存档的羽毛背包，核对容量与完整名单。";
                previewText.Text = "";
            }
            else if (active==null)
            {
                summary.Text = "尚未取得所选品质的分解凭据。请刷新羽毛背包后再试。";
                previewText.Text = "";
            }
            else
            {
                long count = matched.Sum(i => (long)i.Quantity);
                bool hasGold = selected.Contains(4u);
                summary.Text = $"预计分解 {matched.Length} 格，共 {count:N0} 件羽毛（分解后无法撤销）" +
                    (hasGold ? "，包含传说品质「金鹏之羽」，请仔细核对属性！" : "。");
                previewText.Text = FormatFeatherDisassemblyLines(matched);
            }
            previewScroll.Visibility=previewText.Text.Length==0 ? Visibility.Collapsed : Visibility.Visible;
            if(active==null && matched.Length>0)summary.SetResourceReference(TextBlock.ForegroundProperty,"WarningBrush");
            else summary.ClearValue(TextBlock.ForegroundProperty);
            confirm.Content = matched.Any(r=>r.QualityCode==4) ? "继续核对金鹏之羽" : "确认一键分解";
            confirm.IsEnabled = CanActInventory && active != null && captureDirectory == null;
        }
        foreach (var (_, box) in picks)
        {
            box.Checked += (_, _) => Refresh();
            box.Unchecked += (_, _) => Refresh();
        }
        Refresh();
        return (dialog, () => active);
    }

    private static string FormatFeatherDisassemblyLines(IEnumerable<GameInventoryItem> rows) =>
        string.Join("\n", rows.Select((item, index) =>
        {
            string prefix = item.QualityCode == 4 ? "【传说】" : "";
            string header = $"{index + 1}. {prefix}{item.Name}（{FeatherShortQualityName(item.QualityCode)}） × {item.Quantity:N0}";
            if (item.Attributes.Count == 0) return header + "（无属性词条）";
            string attrs = string.Join(" · ", GameInventoryItem.AttributeNames
                .Where(pair => item.Attributes.ContainsKey(pair.Key))
                .Select(pair => $"{pair.Value} {item.Attributes[pair.Key]:G}"));
            return attrs.Length==0 ? header+" · 属性待核" : $"{header}    {attrs}";
        }));

    private static string FeatherQualityName(uint? code) => EquipmentOrganization.FeatherQualityName(code);

    private static string FeatherShortQualityName(uint? code) => code switch
    {
        1 => "优秀·绿",
        2 => "精良·蓝",
        3 => "史诗·紫",
        4 => "传说·金",
        6 => "神器·红",
        7 => "上古·橙",
        _ => EquipmentOrganization.UnknownQuality
    };

    // Share the three brushes per quality so a live theme toggle preserves scroll position and selection.
    private readonly Dictionary<string, (SolidColorBrush Dot, SolidColorBrush Foreground, SolidColorBrush Background)> itemColors = [];

    private (SolidColorBrush Dot, SolidColorBrush Foreground, SolidColorBrush Background) ItemColors(string quality)
    {
        if (!itemColors.TryGetValue(quality, out var colors))
        {
            var palette = ThemePalette.RarityColors(state.Theme, quality);
            colors = ((SolidColorBrush)palette.Dot.Clone(), (SolidColorBrush)palette.Foreground.Clone(), (SolidColorBrush)palette.Background.Clone());
            itemColors.Add(quality, colors);
        }
        return colors;
    }

    private void RefreshItemColors(string theme)
    {
        foreach (var (quality, colors) in itemColors)
        {
            var palette = ThemePalette.RarityColors(theme, quality);
            colors.Dot.Color = ((SolidColorBrush)palette.Dot).Color;
            colors.Foreground.Color = ((SolidColorBrush)palette.Foreground).Color;
            colors.Background.Color = ((SolidColorBrush)palette.Background).Color;
        }
    }

    private sealed class EquipmentOrganizerRow(int index, GameInventoryItem item, bool current, bool feathers, MainWindow owner, bool previewOnly)
    {
        public int Index { get; } = index;
        public GameInventoryItem Item { get; } = item;
        public string Quality { get; } = feathers ? FeatherQualityName(item.QualityCode) : EquipmentOrganization.QualityName(item.QualityCode);
        public string QualityBadge { get; } = feathers ? FeatherShortQualityName(item.QualityCode) : EquipmentOrganization.QualityName(item.QualityCode);
        public string Part { get; } = EquipmentOrganization.PartName(item.EquipmentPart);
        public Brush RarityDotBrush => owner.ItemColors(Quality).Dot;
        public Brush RarityFgBrush => owner.ItemColors(Quality).Foreground;
        public Brush RarityBgBrush => owner.ItemColors(Quality).Background;
        public ImageSource? GearPicture=>owner.gearPictures?.Gear(Item.ItemId,feathers);
        public uint? PictureNumber=>feathers ? ItemIconCatalog.Find(Item.ItemId) : ItemIconCatalog.Gear(Item.ItemId);
        public bool Feathers => feathers;
        public string PartLabel => feathers ? $"× {Item.Quantity:N0}" : Part;
        public string LevelLabel => Item.Level is int level ? $"Lv.{level}" : "";
        public bool ProtectedFeather => feathers && Item.QualityCode is uint q &&
            EquipmentOrganization.FeatherQualityCodes.Contains(q) &&
            !EquipmentOrganization.DisassemblableFeatherQualities.Contains(q);
        public bool CanInclude => current && !previewOnly && Item.Locked == false && (!feathers ||
            Item.QualityCode is uint q && EquipmentOrganization.DisassemblableFeatherQualities.Contains(q));
        public bool MatchesLegacyQuality => feathers ? Item.QualityCode is 1 or 2 or 3 : EquipmentOrganization.IsLegacyBulkQuality(Item.QualityCode);
        public bool Included { get; set; }
        public string SelectLabel => $"选择整理第 {Index + 1} 项 {Item.Name}";
        public string Label => feathers ? $"{Item.Name} · {Quality} · {Item.Quantity:N0} 件" : $"{Item.Name} · {Quality} · {Part}";
        public string LockLabel => Item.Locked switch { true => "已锁定", null => "锁定状态未读取", _ => ProtectedFeather ? "受保护" : previewOnly ? "仅查看" : CanInclude ? "可整理" : "—" };
        public string PreviewLabel => $"{Index + 1}. {Item.Name} × {Item.Quantity:N0}";
    }
}
