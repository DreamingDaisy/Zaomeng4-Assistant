using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private GameInventoryReadback? inventoryReadback
    {
        get;
        set
        {
            field = value;
            if (!accountUiClosed && value != null && inventoryContext is { } context)
                accountSession.TryUpdateInventoryBalances(context, value);
        }
    }
    private GameResourceContext? inventoryContext;
    private GameResourceContext? inventoryPageContext;
    private Button? inventoryRefreshButton;
    private bool inventoryRefreshNeeded;
    private bool inventoryOperationPending;
    private string? inventoryError;
    private string? inventoryMessage;
    private string? itemIconFolder;
    private string inventorySearch = "";
    private string inventoryCategory = "全部类型";
    private bool CanReadInventory => !accountUiClosed && !readingResources && !materialTrialActive
        && !AccountState.Busy && AccountState.ResourceContext is not null;
    private bool CanActInventory => !readOnlyUseBuild && CanReadInventory && !inventoryRefreshNeeded && !RecoveryBlockingActions
        && inventoryReadback is not null && inventoryContext == AccountState.ResourceContext;
    private bool IsInventoryReadbackPage => page == "inventory" ||
        page == "companions" && companionGroup is ("宠物背包" or "坐骑背包");
    private GameInventoryReadback? CurrentInventoryView => !readingResources && !inventoryRefreshNeeded && inventoryError is null &&
        AccountState.ResourceContext is { } context && inventoryContext == context &&
        inventoryReadback is { } snapshot && snapshot.Save == context.Save ? snapshot : null;

    // Display the latest same-save observation, never a grant or a substitute for the execution check.
    private long? KnownDiceStock
    {
        get
        {
            if (readingResources || inventoryOperationPending || RecoveryBlockingActions) return null;
            var resources=Badges.Data;
            var inventory=CurrentInventoryView;
            var cutoff=DateTimeOffset.UtcNow.AddMinutes(-2);
            if (inventory?.Items is { } bag && inventory.ObservedAt>=cutoff &&
                (resources==null || inventory.ObservedAt>=resources.ObservedAt))
                return bag.Rows.Where(r=>r.ItemId==143200006).Sum(r=>(long)r.Quantity);
            return resources!=null && resources.ObservedAt>=cutoff ? resources.DiceStock : null;
        }
    }
    private void RefreshInventoryAccess()
    {
        if (inventoryContext != AccountState.ResourceContext)
        {
            inventoryReadback = null;
            equipmentOrganizer.Selected.Clear();
            equipmentOrganizer.Bag = null;
            featherOrganizer.Selected.Clear();
            featherOrganizer.Bag = null;
            inventoryError = null;
            inventoryMessage = null;
            inventoryRefreshNeeded = false;
        }
        var bag = CurrentInventoryView?.Items;
        UiProps.SetBadgeText(InventoryNav, bag?.Capacity is int capacity ? $"{bag.Used}/{capacity}" : null);
        if (inventoryRefreshButton is not null)
            inventoryRefreshButton.IsEnabled = CanReadInventory;
    }

    private async Task ReadInventoryAsync()
    {
        if (!CanReadInventory || AccountState.ResourceContext is not { } context ||
            AccountState.Account is not { } account) return;
        inventoryContext = context;
        inventoryError = null;
        inventoryMessage = null;
        readingResources = true;
        try
        {
            RefreshMaterialIndicators();
            if (IsInventoryReadbackPage) RenderPage();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            var result = await accountAdapter.ReadInventoryAsync(account, context.Save, timeout.Token);
            if (accountUiClosed || AccountState.ResourceContext != context) return;
            inventoryReadback = result;
            inventoryRefreshNeeded = false;
        }
        catch (GameAccountSessionExpiredException)
        {
            if (!accountUiClosed && AccountState.ResourceContext == context)
                await accountSession.LogoutAsync();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or OperationCanceledException or TimeoutException)
        {
            if (!accountUiClosed && AccountState.ResourceContext == context)
                inventoryError = "背包读取未完成，请稍后刷新。";
        }
        finally
        {
            readingResources = false;
            if (!accountUiClosed)
            {
                RefreshAccountIndicators();
                WriteConnectionDiagnostic();
                if (IsInventoryReadbackPage) RenderPage();
            }
        }
    }

    private bool sellingBatch, stopBatch, usingItems;
    private string batchProgress = "";

    private async Task SellSelectedAsync(GameInventoryBag bag, GameInventoryItem[] items)
    {
        if (!CanActInventory || items.Length == 0 || AccountState.Account is not { } account ||
            AccountState.ResourceContext is not { } context || CurrentInventoryView is not { DisposalBlocked: false } snapshot ||
            !ReferenceEquals(snapshot.Equipment, bag) || !SaleableItems(bag).IsSupersetOf(items) ||
            items.Distinct(ReferenceEqualityComparer.Instance).Count() != items.Length) return;
        var dialog = new AppDialog(this, $"出售 {items.Length} 件装备");
        dialog.Body.Children.Add(AppDialog.Label(SaveCaption(context.Save.SaveId)));
        dialog.Body.Children.Add(Text(items.Length==1 ? "仅出售以下一件装备，无法撤销。请核对背包序号和属性。" :
            "包含筛选后隐藏的勾选项。出售后无法撤销，请逐件核对。", 13, true));
        var review = Scroll(Text(string.Join("\n", items.Select(i =>
            $"{bag.Rows.ToList().FindIndex(entry=>ReferenceEquals(entry,i)) + 1}. {i.Name} · {EquipmentOrganization.QualityName(i.QualityCode)} · Lv.{i.Level}\n" +
            string.Join(" · ", i.Attributes.Select(a => $"{GameInventoryItem.AttributeNames.GetValueOrDefault(a.Key, a.Key)} {a.Value}")))), 12));
        review.MaxHeight = 260;
        dialog.Body.Children.Add(review);
        dialog.AddAction("取消", DialogChoice.Cancel, isDefault: true);
        dialog.AddAction("确认出售", DialogChoice.Primary, primary: true);
        dialog.ShowDialog();
        if (dialog.Choice != DialogChoice.Primary || !CanActInventory || AccountState.ResourceContext != context ||
            !ReferenceEquals(CurrentInventoryView, snapshot)) return;
        sellingBatch = inventoryOperationPending = readingResources = true;
        stopBatch = false;
        inventoryError = inventoryMessage = null;
        int done = 0;
        string reason = "已停止";
        try
        {
            RefreshMaterialIndicators();
            foreach (var item in items)
            {
                if (stopBatch || accountUiClosed || AccountState.ResourceContext != context) break;
                var matches = inventoryReadback?.Equipment?.Rows.Where(r => r.InstanceToken == item.InstanceToken).ToArray();
                if (matches is not [{ ActionKey: { } key, Locked: false, Quantity: 1 }] ||
                    matches[0].ItemId != item.ItemId || inventoryReadback?.DisposalBlocked != false ||
                    inventoryReadback.Save != context.Save || inventoryReadback.Equipment is not { } currentBag ||
                    !SaleableItems(currentBag).Contains(matches[0]))
                { reason = "装备状态已变更，停止出售"; break; }
                batchProgress = $"已售 {done}/{items.Length} · 正在核对 {item.Name}";
                if (IsInventoryReadbackPage) RenderPage();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
                var result = await accountAdapter.ApplyInventoryActionAsync(account, context.Save, key, timeout.Token);
                if (accountUiClosed || AccountState.ResourceContext != context) return;
                inventoryReadback = result.Inventory;
                if (result.Status != "completed" || result.Inventory?.Equipment == null ||
                    result.Inventory.Save != context.Save || result.Inventory.Equipment.Rows.Any(r => r.InstanceToken == item.InstanceToken))
                {
                    reason = result.Status switch { "rejected" => "游戏拒绝出售", "stale" => result.Inventory?.SaleHint ?? "装备状态已变更",
                        _ => "当前件结果未确认，请刷新背包" };
                    inventoryRefreshNeeded = true;
                    break;
                }
                done++;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException
            or GameAccountSessionExpiredException or OperationCanceledException or TimeoutException)
        {
            if (AccountState.ResourceContext == context) inventoryRefreshNeeded = true;
            reason = "当前件结果未确认，请刷新背包";
        }
        finally
        {
            sellingBatch = inventoryOperationPending = readingResources = false;
            if (!accountUiClosed && AccountState.ResourceContext == context)
            {
                equipmentOrganizer.Selected.Clear();
                inventoryMessage = $"确认售出 {done}/{items.Length} 件" + (done == items.Length ? "。" : $"，{reason}。");
                RefreshAccountIndicators();
                if (IsInventoryReadbackPage) RenderPage();
            }
        }
    }

    private sealed record UsePlayer(string Label,string Key)
    {
        public override string ToString()=>Label;
    }

    private ComboBox UsePlayerSelector(GameInventoryItem item,int? preferredRole=null)
    {
        var roles=new List<UsePlayer>();
        if (item.ActionKey is string first && item.ValidUseRoles("items"))
        {
            roles.Add(new($"1P · {item.PrimaryRole??"主角色"}",first));
            if (item.SecondActionKey is string second) roles.Add(new($"2P · {item.SecondRole}",second));
        }
        var selector=new ComboBox {ItemsSource=roles,SelectedIndex=roles.Count==1 ? 0 : -1,IsEnabled=roles.Count>1};
        if(preferredRole!=null)
            selector.SelectedIndex=preferredRole is 1 or 2 && roles.Count>=preferredRole.Value ? preferredRole.Value-1 : -1;
        AutomationProperties.SetName(selector,"道具使用人物");
        return selector;
    }

    private AppDialog UseItemsDialog(GameInventoryItem item,long stock,int? preferredRole,Action<int,int> update)
    {
        bool chest=item.PrimaryBookId.HasValue;
        var dialog=new AppDialog(this,chest ? "打开宝箱" : "使用道具");
        if (AccountState.ResourceContext is { } context)
            dialog.Body.Children.Add(AppDialog.Label(SaveCaption(context.Save.SaveId)));
        dialog.Body.Children.Add(AppDialog.Label($"{item.Name} · #{item.ItemId} · 持有 {stock:N0} 个",15));
        var players=UsePlayerSelector(item,preferredRole);
        dialog.Body.Children.Add(Field(chest ? "领取角色" : "道具使用人物",players));
        if(chest)
        {
            dialog.Body.Children.Add(AppDialog.Label(item.Description));
            AutomationProperties.SetName(players,"宝箱领取角色");
        }
        var count=new TextBox {Text="1",MaxLength=6};
        AutomationProperties.SetName(count,"使用次数");
        dialog.Body.Children.Add(Field($"使用次数（最多 {Math.Min(stock,10000):N0}）",count));
        var note=AppDialog.Label("");
        dialog.Body.Children.Add(note);
        dialog.AddAction("取消",DialogChoice.Cancel,isDefault:true);
        var submit=dialog.AddAction(chest ? "确认领取" : "确认使用",DialogChoice.Primary,primary:true);
        void Refresh()
        {
            int n=ItemUseBatch.ParseCount(count.Text,stock);
            int role=players.SelectedIndex+1;
            update(role,n);
            submit.IsEnabled=n>0 && role>0;
            if (chest)
            {
                var book=role switch { 1=>item.PrimaryBookId, 2=>item.SecondBookId, _=>null };
                var recipe=CraftingRecipeCatalog.Recipes.FirstOrDefault(r=>r.Id==book);
                submit.IsEnabled=n>0 && recipe!=null;
                note.Text=role==0?"请选择由 1P 或 2P 领取。":recipe==null?"无法核对制作书，请刷新背包。":
                    n==0?"请输入不超过库存和上限的正整数。":
                    $"{players.SelectedItem} 领取 · 预计获得 {recipe.Name}制作书 × {n}。逐个开箱并核对到账，操作无法撤销。";
                return;
            }
            note.Text=role==0?"请先选择使用人物。":n==0?"请输入不超过库存和上限的正整数。":
                $"将给 {players.SelectedItem} 使用 {n} 个，预计剩余 {stock-n:N0} 个。每次使用后重新核对，已使用的道具无法撤销。";
        }
        players.SelectionChanged+=(_,_)=>Refresh();
        count.TextChanged+=(_,_)=>Refresh();
        Refresh();
        return dialog;
    }

    private async Task UseItemsAsync(GameInventoryItem item,GameInventoryReadback preview,GameAccountIdentity account,
        GameResourceContext context,int? preferredRole)
    {
        if(preview.Items==null || captureDirectory!=null || !CurrentBagItem(item))return;
        int player=0,count=0,done=0;
        var dialog=UseItemsDialog(item,ItemUseBatch.Stock(preview.Items,item.ItemId),preferredRole,(p,n)=>{player=p;count=n;});
        dialog.ShowDialog();
        if(dialog.Choice!=DialogChoice.Primary || !CurrentBagItem(item) || AccountState.ResourceContext!=context ||
            !ReferenceEquals(preview,CurrentInventoryView))return;
        var batch=new ItemUseBatch(preview,item,player,count);
        usingItems=inventoryOperationPending=readingResources=true;
        stopBatch=false;
        inventoryMessage=inventoryError=null;
        string reason="结果未确认，请刷新核对，勿重复提交。";
        bool Changed()=>accountUiClosed || AccountState.ResourceContext!=context;
        try
        {
            RefreshMaterialIndicators();
            reason=await batch.ExecuteAsync(async key=>{
                batchProgress=$"{player}P · {item.Name} · 正在使用第 {done+1}/{count} 个";
                if(IsInventoryReadbackPage)RenderPage();
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(120));
                return await accountAdapter.ApplyInventoryActionAsync(account,context.Save,key,timeout.Token);
            },()=>stopBatch || Changed(),(n,view)=>{
                if(Changed())return;
                done=n;
                var gains=ItemUseBatch.Gains(inventoryReadback!.Items!,view.Items!).ToArray();
                inventoryReadback=view;
                AppendOutput($"{player}P · {item.Name} · 已使用 {n}/{count} 个"+
                    (gains.Length>0?" · 背包净增 "+string.Join("、",gains):""),OutputTone.Success);
            });
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException or InvalidOperationException or
            GameAccountSessionExpiredException or OperationCanceledException or TimeoutException){}
        finally
        {
            usingItems=inventoryOperationPending=readingResources=false;
            if(!Changed())
            {
                inventoryRefreshNeeded=done!=count && reason!="已停止。";
                inventoryMessage=$"{player}P · {item.Name} · 已核对 {done}/{count} 个。{reason}";
                LogLocal(inventoryMessage,inventoryRefreshNeeded ? OutputTone.Error : done==count ? OutputTone.Success : OutputTone.Info);
                RefreshAccountIndicators();WriteConnectionDiagnostic();
                if(IsInventoryReadbackPage)RenderPage();
            }
        }
    }

    private async Task ApplyFeatherDisassemblyAsync(FeatherDisassembly disassembly, GameInventoryReadback preview, bool skipConfirm = false)
    {
        if (!CanActInventory || AccountState.Account is not { } account ||
            AccountState.ResourceContext is not { } context || !ReferenceEquals(inventoryReadback, preview)) return;
        if (preview.Save!=context.Save || !disassembly.Matches(preview) || captureDirectory!=null) return;
        string qualityNames = string.Join("、", disassembly.Qualities.Select(q => EquipmentOrganization.FeatherQualityName(q)));
        bool hasGold = disassembly.Rows.Any(r=>r.QualityCode==4);
        if (!skipConfirm || hasGold)
        {
            var dialog = new AppDialog(this, "一键分解羽毛", 560);
            dialog.Body.Children.Add(AppDialog.Label($"{SaveCaption(context.Save.SaveId)} · 按所选品质整组处理，包含筛选隐藏的同品质羽毛。"));
            dialog.Body.Children.Add(Text($"将分解 {qualityNames}，共 {disassembly.Rows.Count} 格 / {disassembly.Rows.Sum(i => (long)i.Quantity):N0} 件。分解后无法撤销" +
                (hasGold ? "，包含传说品质「金鹏之羽」，请核对属性！" : "。"), 13, true));
            var list = Scroll(Text(FormatFeatherDisassemblyLines(disassembly.Rows), 12));
            list.MaxHeight = 240;
            dialog.Body.Children.Add(list);
            dialog.AddAction("取消", DialogChoice.Cancel, isDefault: true);
            dialog.AddAction(hasGold ? "确认含金鹏的整组分解" : "确认分解", DialogChoice.Primary, primary: true);
            dialog.ShowDialog();
            if (dialog.Choice != DialogChoice.Primary || !CanActInventory ||
                AccountState.ResourceContext != context || !ReferenceEquals(inventoryReadback, preview)) return;
        }
        readingResources = true;
        inventoryOperationPending = true;
        try
        {
            inventoryError = null;
            inventoryMessage = null;
            RefreshMaterialIndicators();
            if (IsInventoryReadbackPage) RenderPage();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            var result = await accountAdapter.ApplyInventoryActionAsync(account, context.Save, disassembly.ActionKey, timeout.Token);
            if (accountUiClosed || AccountState.ResourceContext != context) return;
            inventoryReadback = result.Inventory;
            bool confirmed=disassembly.Confirmed(preview,result);
            inventoryRefreshNeeded = !confirmed && result.Status != "stale";
            if (confirmed)
                inventoryMessage = $"已分解 {disassembly.Rows.Count} 格羽毛（{qualityNames}），背包已更新。";
            else
                inventoryError = result.Status switch
                {
                    "stale" => result.Inventory?.FeatherProtectionHint ?? "羽毛背包或存档已变更，请核对背包后重新选择。",
                    "not-sent" => "请重新进入存档后再试。",
                    "rejected" => "游戏拒绝了这次分解操作，请刷新背包或在游戏内查看。",
                    "accepted" => "游戏已接受分解操作，请刷新背包核对结果。",
                    _ => "分解结果未确认。请先刷新背包查看变化。"
                };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException
            or GameAccountSessionExpiredException or OperationCanceledException or TimeoutException)
        {
            if (!accountUiClosed && AccountState.ResourceContext == context)
            {
                inventoryReadback = null;
                inventoryRefreshNeeded = true;
                inventoryError = "分解结果未确认。请先刷新背包查看变化。";
            }
        }
        finally
        {
            inventoryOperationPending = false;
            readingResources = false;
            if (!accountUiClosed)
            {
                RefreshAccountIndicators();
                WriteConnectionDiagnostic();
                if (IsInventoryReadbackPage) RenderPage();
            }
        }
    }

    private async Task ApplyInventoryActionAsync(GameInventoryItem item, bool equipment, int? preferredRole=null)
    {
        if (captureDirectory!=null || !CanActInventory || item.ActionKey==null || item.Locked==true ||
            AccountState.Account is not { } account || AccountState.ResourceContext is not { } context ||
            CurrentInventoryView is not { } preview || preview.Save!=context.Save) return;
        if(equipment)
        {
            if (preview.Equipment is { } bag) await SellSelectedAsync(bag,[item]);
            return;
        }
        if(!CanUseBagItem(item) || preferredRole==2 && item.SecondActionKey==null)return;
        await UseItemsAsync(item,preview,account,context,preferredRole);
    }

    private UIElement BuildInventoryPane(bool equipment, bool feathers = false)
    {
        inventoryPageContext = AccountState.ResourceContext;
        RefreshInventoryAccess();
        var snapshot = inventoryReadback;
        var bag = feathers ? snapshot?.Feathers : equipment ? snapshot?.Equipment : snapshot?.Items;
        string status = inventoryPageContext is null ? "进入存档后即可读取背包。" :
            sellingBatch || usingItems ? batchProgress : inventoryOperationPending ? "正在提交并核对背包…" :
            readingResources ? "正在读取当前存档…" :
            inventoryError ?? inventoryMessage ?? (snapshot is null ? "点击「刷新背包」读取当前存档。" :
                bag is null ? "背包数据未读取，请刷新后再试。" :
                inventoryRefreshNeeded ? "任务已运行，刷新后可核对新入库的物品。" : "已读取当前存档");
        if (snapshot is not null && bag is not null)
            status += $" · 读取于 {snapshot.ObservedAt.ToLocalTime():HH:mm:ss}";
        var statusLine = MonoText(status, brush: inventoryError is null ? "MutedBrush" : "ErrorBrush");
        if (bag is null) return EmptyBag(statusLine);
        var header = BagHeader(bag.Used, bag.Capacity, statusLine, out var updateFreed);
        if ((feathers ? snapshot?.FeatherProtectionHint : snapshot?.SaleHint) is { } protectionHint)
            header.Children.Add(Text(protectionHint, 12, false, "WarningBrush"));
        var currentBag = feathers ? CurrentInventoryView?.Feathers : CurrentInventoryView?.Equipment;
        return InventorySurface(header, equipment || feathers
            ? BuildEquipmentOrganizer(bag, ReferenceEquals(currentBag, bag), feathers, updateFreed)
            : BuildInventoryList(bag));
    }

    private WrapPanel BuildInventoryRefreshActions()
    {
        var actions = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        if (crafting)
        {
            var stop = Button("停止制作", () => { stopCraft = true; });
            stop.IsEnabled = !stopCraft;
            stop.Click += (_, _) => { stop.Content = "正在停止"; stop.IsEnabled = false; };
            actions.Children.Add(stop);
        }
        if (exchanging)
        {
            var stop = Button("本份完成后停止", () => { stopExchange = true; });
            stop.IsEnabled = !stopExchange;
            stop.Click += (_, _) => { stop.Content = "正在停止"; stop.IsEnabled = false; };
            actions.Children.Add(stop);
        }
        if (sellingBatch || usingItems)
        {
            var stop = Button("本件完成后停止", () => { stopBatch = true; });
            stop.Click += (_, _) => { stop.Content = "正在停止"; stop.IsEnabled = false; };
            actions.Children.Add(stop);
        }
        inventoryRefreshButton = new Button { Content = "刷新背包", Style = Resource<Style>("AccentTintButton"), Margin = new Thickness(0, 0, 7, 0) };
        UiProps.SetIconData(inventoryRefreshButton, "M16 7 A7 7 0 1 0 16 12 M16 2 V7 H11");
        inventoryRefreshButton.Click += async (_, _) => await ReadInventoryAsync();
        inventoryRefreshButton.IsEnabled = CanReadInventory;
        actions.Children.Add(inventoryRefreshButton);
        if (inventoryPageContext is null)
            actions.Children.Add(Button("前往账号存档", () => Go("account")));
        return actions;
    }

    private UIElement BuildInventoryList(GameInventoryBag bag)
    {
        var panel = new DockPanel();
        var search = new TextBox { Text = inventorySearch, Tag = "搜索名称、编号、类型或说明" };
        UiProps.SetIconData(search, UiProps.Search);
        AutomationProperties.SetName(search, "搜索名称或编号");
        var categories = new[] { "全部类型" }.Concat(bag.Rows.Select(item => item.Category)
            .Distinct().OrderBy(category => category)).ToArray();
        var filter = new ComboBox
        {
            ItemsSource = categories,
            SelectedItem = categories.Contains(inventoryCategory) ? inventoryCategory : categories[0]
        };
        AutomationProperties.SetName(filter, "背包类型");
        var tools = FormGrid([search, filter]);
        DockPanel.SetDock(tools, Dock.Top);
        panel.Children.Add(tools);

        var profile=state.ActiveProfile;
        var icons=PicturesFor(itemIconFolder??Path.Combine(store.DirectoryPath,"ItemIcons"));
        var show=new CheckBox { Content="加载道具图片",IsChecked=profile.LoadItemIcons,Margin=new(0,0,12,0),
            ToolTip=$"本地图片目录 {icons.Folder}，先读物品编号.png，再按资源编号查找 resource、prop、assets/icon/prop 或所选目录中的 PNG。缺图时显示分类图标。" };
        var bar=new WrapPanel { Margin=new(0,0,0,6) };
        bar.Children.Add(show);
        var pick=Button("选择图片目录",()=>{});
        pick.IsEnabled=show.IsChecked==true;
        bar.Children.Add(pick);
        DockPanel.SetDock(bar,Dock.Top);panel.Children.Add(bar);
        var summary = Text("", 12, false, "MutedBrush");
        summary.Margin = new Thickness(0, 4, 0, 8);
        DockPanel.SetDock(summary, Dock.Top);
        panel.Children.Add(summary);
        var list = new ListBox { ItemTemplate = Resource<DataTemplate>("InventoryRow") };
        var menu=new ContextMenu();
        AttachRowMenu(list,menu,selected=>FillItemMenu(menu,(InventoryListRow)selected));
        var details = new StackPanel();
        panel.Children.Add(list);

        void ShowSelection()
        {
            details.Children.Clear();
            if (list.SelectedItem is InventoryListRow selected)
            {
                if (selected.Picture is {} picture)
                {
                    var line=new WrapPanel { Margin=new(0,0,0,10) };
                    line.Children.Add(new Image {Source=picture,Width=54,Height=54,Margin=new(0,0,12,0)});
                    line.Children.Add(Text(selected.HasLocalImage ? "本地道具图片" : onlineIcons==null ? "分类图标" : "在线补图 · 缺图显示分类图标",12,false,"MutedBrush"));
                    details.Children.Add(line);
                }
                ShowInventoryItemDetails(details, selected.Item, equipment: false);
            }
        }

        void Populate()
        {
            inventorySearch = search.Text;
            inventoryCategory = (string?)filter.SelectedItem ?? "全部类型";
            string query = inventorySearch.Trim();
            var prior=(list.SelectedItem as InventoryListRow)?.Item;
            var rows = bag.Rows.Where(item =>
                (inventoryCategory == "全部类型" || item.Category == inventoryCategory) &&
                (item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    item.Category.Contains(query,StringComparison.OrdinalIgnoreCase) ||
                    (!query.All(char.IsDigit) && item.Description.Contains(query,StringComparison.OrdinalIgnoreCase)) ||
                    item.ItemId.ToString(System.Globalization.CultureInfo.InvariantCulture).Contains(query, StringComparison.Ordinal)))
                .Select(item => new InventoryListRow(item,show.IsChecked==true ? icons : null)).ToArray();
            list.ItemsSource = rows;
            list.SelectedIndex = rows.Length > 0 ? Math.Max(0,Array.FindIndex(rows,r=>ReferenceEquals(r.Item,prior))) : -1;
            summary.Text = bag.Used == 0 ? "背包为空。" : rows.Length == 0 ? "没有匹配的物品。" : $"显示 {rows.Length:N0} 项 · 右键查看说明或选择使用人物";
        }
        show.Click+=(_,_)=>{
            profile.LoadItemIcons=show.IsChecked==true;
            pick.IsEnabled=profile.LoadItemIcons;
            icons.Clear();
            MarkDirty(); Populate();
        };
        pick.Click+=(_,_)=>{
            if (captureDirectory!=null) return;
            var folder=new Microsoft.Win32.OpenFolderDialog {Title="选择道具图片目录（道具编号.png，本次运行有效）"};
            if (folder.ShowDialog(this)!=true) return;
            if (!ItemPictures.Local(folder.FolderName)) { Notice("请选择本机磁盘上的图片目录。");return; }
            itemIconFolder=folder.FolderName;
            icons=PicturesFor(folder.FolderName);
            show.ToolTip=icons.Folder;
            Populate();
        };
        search.TextChanged += (_, _) => Populate();
        filter.SelectionChanged += (_, _) => Populate();
        list.SelectionChanged += (_, _) => ShowSelection();
        Populate();
        return WorkbenchSplit(panel, details);
    }

    private static void AttachRowMenu(ListBox list,ContextMenu menu,Action<object>? prepare=null)
    {
        list.ContextMenu=menu;
        list.PreviewMouseRightButtonDown+=(_,e)=>{
            if(e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(list,source) is ListBoxItem row)
            { row.IsSelected=true;row.Focus(); }
            else e.Handled=true;
        };
        list.ContextMenuOpening+=(_,e)=>{
            if(list.SelectedItem is not {} selected || e.CursorLeft>=0 &&
                (e.OriginalSource is not DependencyObject source || ItemsControl.ContainerFromElement(list,source) is not ListBoxItem))
            { e.Handled=true;return; }
            prepare?.Invoke(selected);
        };
    }

    private bool CanUseBagItem(GameInventoryItem item) => CurrentBagItem(item) && item.Locked!=true &&
        item.ActionKey!=null && item.ValidUseRoles("items");

    private bool CurrentBagItem(GameInventoryItem item)=>CanActInventory &&
        CurrentInventoryView?.Items?.Rows.Any(r=>ReferenceEquals(r,item))==true;

    private AppDialog PropSaleDialog(PropSale sale)
    {
        var item=sale.Item;
        var dialog=new AppDialog(this,"出售整组道具");
        dialog.Body.Children.Add(AppDialog.Label($"{SaveCaption(sale.Before.Save.SaveId)} · {item.Name} · #{item.ItemId}",15));
        dialog.Body.Children.Add(AppDialog.Label($"将出售本组全部 {item.Quantity:N0} 个，无法撤销。按整组原价的 20% 向上取整，预计合计 {sale.Expected:N0} 灵魂。"));
        string phrase="出售"+item.Quantity.ToString(System.Globalization.CultureInfo.InvariantCulture)+"个";
        dialog.Body.Children.Add(AppDialog.Label($"此操作只支持整组出售，不能指定数量。请核对库存后输入「{phrase}」确认。"));
        var input=new TextBox {MaxLength=phrase.Length};
        dialog.Body.Children.Add(input);
        dialog.AddAction("取消",DialogChoice.Cancel,isDefault:true);
        var confirm=dialog.AddAction("确认出售整组",DialogChoice.Primary);
        confirm.IsEnabled=false;
        input.TextChanged+=(_,_)=>confirm.IsEnabled=input.Text==phrase && sale.Available;
        return dialog;
    }

    private async Task SellPropAsync(GameInventoryItem item)
    {
        if(captureDirectory!=null || !CurrentBagItem(item) || CurrentInventoryView is not {} snapshot ||
            AccountState.ResourceContext is not {} context || AccountState.Account is not {} account)return;
        var sale=new PropSale(item,snapshot);
        if(!sale.Available)return;
        var dialog=PropSaleDialog(sale);
        dialog.ShowDialog();
        if(dialog.Choice!=DialogChoice.Primary || !CurrentBagItem(item) || !ReferenceEquals(CurrentInventoryView,snapshot) ||
            AccountState.ResourceContext!=context || !sale.Available)return;
        readingResources=inventoryOperationPending=true;
        try
        {
            inventoryError=inventoryMessage=null;
            RefreshMaterialIndicators();
            if(IsInventoryReadbackPage)RenderPage();
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(120));
            var reply=await accountAdapter.ApplyInventoryActionAsync(account,context.Save,item.SaleKey!,timeout.Token);
            if(accountUiClosed || AccountState.ResourceContext!=context)return;
            inventoryReadback=reply.Inventory;
            inventoryRefreshNeeded=!sale.Confirmed(reply);
            if(!inventoryRefreshNeeded)
                inventoryMessage=$"已核对出售 {item.Name} × {item.Quantity:N0}，灵魂增加 {sale.Expected:N0}。";
            else inventoryError=reply.Status switch {
                "stale" or "not-sent"=>reply.Inventory?.SaleHint ?? "库存、余额或存档已变化，未提交，请刷新背包。",
                "rejected"=>"出售被拒绝，请刷新背包。",
                _=>"出售数量或灵魂到账未确认，请刷新核对，勿重复提交。"};
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException or InvalidOperationException or
            GameAccountSessionExpiredException or OperationCanceledException or TimeoutException)
        {
            if(!accountUiClosed && AccountState.ResourceContext==context)
            {inventoryReadback=null;inventoryRefreshNeeded=true;inventoryError="出售结果未确认，请刷新核对，勿重复提交。";}
        }
        finally
        {
            readingResources=inventoryOperationPending=false;
            if(!accountUiClosed){RefreshAccountIndicators();WriteConnectionDiagnostic();if(IsInventoryReadbackPage)RenderPage();}
        }
    }

    private void FillItemMenu(ContextMenu menu,InventoryListRow row)
    {
        menu.Items.Clear();
        var item=row.Item;
        var info=new MenuItem { Header="查看道具说明" };
        info.Click+=(_,_)=>{
            var dialog=new AppDialog(this,"道具说明 · "+item.Name);
            if(row.Picture is {} image)
                dialog.Body.Children.Add(new Image {Source=image,Width=60,Height=60,HorizontalAlignment=HorizontalAlignment.Left,Margin=new(0,0,0,10)});
            var icon=ItemIconCatalog.Find(item.ItemId);
            dialog.Body.Children.Add(AppDialog.Label($"{item.Category} · 数量 {item.Quantity:N0} · 物品 #{item.ItemId}"+
                (icon.HasValue?$" · 图片资源 #{icon}":"")+"\n\n"+
                (string.IsNullOrWhiteSpace(item.Description)?"暂无说明":item.Description)));
            dialog.AddAction("关闭",DialogChoice.Cancel,isDefault:true);
            dialog.ShowDialog();
        };
        menu.Items.Add(info);
        if(!readOnlyUseBuild && item.SaleKey!=null && item.ValidPropSale("items"))
        {
            var sale=new MenuItem {Header=$"出售整组（{item.Quantity:N0} 个）…",
                IsEnabled=captureDirectory==null && CurrentBagItem(item) && CurrentInventoryView is {} bag &&
                    new PropSale(item,bag).Available};
            sale.Click+=async (_,_)=>await SellPropAsync(item);
            menu.Items.Add(sale);
        }
        var options=UsePlayerSelector(item);
        if(options.Items.Count==0)
        {
            menu.Items.Add(new MenuItem {Header="此道具当前不可直接使用",IsEnabled=false});
            return;
        }
        int number=0;
        foreach(UsePlayer player in options.Items)
        {
            int role=++number;
            var use=new MenuItem {Header=item.PrimaryBookId.HasValue ? $"{player.Label} 领取…" : $"给 {player.Label} 使用…",IsEnabled=CanUseBagItem(item)};
            use.Click+=async (_,_)=>await ApplyInventoryActionAsync(item,false,preferredRole:role);
            menu.Items.Add(use);
        }
    }

    private void ShowInventoryItemDetails(StackPanel details, GameInventoryItem item, bool equipment, bool feathers = false)
    {
        var title = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
        var hero = new WrapPanel();
        var name = Text(item.Name, 17, true);
        name.Margin = new Thickness(0, 0, 8, 0);
        if(equipment)AddGearPicture(hero,item.ItemId,feathers);
        hero.Children.Add(name);
        string metadata = item.Category;
        if (equipment)
        {
            string quality = feathers ? FeatherQualityName(item.QualityCode) : EquipmentOrganization.QualityName(item.QualityCode);
            var colors = ItemColors(quality);
            var badge = Pill(Text(quality, 12));
            badge.Background = colors.Background;
            ((TextBlock)badge.Child).Foreground = colors.Foreground;
            hero.Children.Add(badge);
            if (item.Level is int level) metadata += $" · 等级 {level}";
            if((feathers ? ItemIconCatalog.Find(item.ItemId) : ItemIconCatalog.Gear(item.ItemId)) is uint resource)
                metadata+=$" · 图片资源 #{resource}";
            if (!feathers) metadata += $" · {EquipmentOrganization.DisplayPart(item)}";
            metadata += item.Locked switch { true => " · 已锁定", false => " · 未锁定", _ => " · 锁定状态未读取" };
        }
        if (!equipment || feathers) metadata += $" · 数量 {item.Quantity:N0}";
        Add(title, hero, 0);
        var id = MonoText($"#{item.ItemId}");
        id.VerticalAlignment = VerticalAlignment.Center;
        Add(title, id, 1);
        details.Children.Add(title);
        var info = Text(metadata, 12, false, "MutedBrush");
        info.Margin = new Thickness(0, 6, 0, 10);
        details.Children.Add(info);
        if (!string.IsNullOrWhiteSpace(item.Description))
            details.Children.Add(Text(item.Description, 12));
        if (!equipment && !feathers && item.SaleKey!=null && item.ValidPropSale("items") && CurrentBagItem(item))
            details.Children.Add(Text($"右键可出售本组全部 {item.Quantity:N0} 个，不支持部分出售。",12,false,"MutedBrush"));
        if (item.ActionKey is not null && !feathers)
        {
            var action = Button(equipment ? "出售这件装备…" : item.PrimaryBookId.HasValue ? "打开宝箱…" : "使用…", () => { });
            action.IsEnabled = equipment
                ? CanActInventory && CurrentInventoryView is { DisposalBlocked:false, Equipment: { } gear } &&
                    SaleableItems(gear).Contains(item)
                : CanUseBagItem(item);
            if (!action.IsEnabled)
            {
                action.ToolTip = "请刷新背包，核对当前存档、物品锁定状态和可用操作。";
                ToolTipService.SetShowOnDisabled(action,true);
            }
            action.Margin = new Thickness(0, 10, 0, 0);
            action.HorizontalAlignment = HorizontalAlignment.Left;
            action.Click += async (_, _) => await ApplyInventoryActionAsync(item, equipment);
            details.Children.Add(action);
        }
        if (!equipment) return;
        var heading = Text(feathers ? "羽毛属性" : "装备属性", 13, true);
        heading.Margin = new Thickness(0, 12, 0, 5);
        details.Children.Add(heading);
        if (item.Attributes.Count == 0)
            details.Children.Add(Text("暂无属性详情。", 12, false, "MutedBrush"));
        var tiles = GameInventoryItem.AttributeNames.Where(field => item.Attributes.ContainsKey(field.Key))
            .Select(field => AttributeTile(field.Value, $"{item.Attributes[field.Key]:G}"));
        details.Children.Add(FormGrid(tiles));
    }

    private Border AttributeTile(string label, string value)
    {
        // Keep one readable text range for accessibility while aligning its numeric run to the far edge.
        var text = Text($"{label}  {value}", 12, false, "MutedBrush");
        var line = (Run)text.Inlines.FirstInline!;
        var number = new TextRange(line.ContentStart.GetPositionAtOffset(label.Length + 2), line.ContentEnd);
        number.ApplyPropertyValue(TextElement.FontFamilyProperty, Resource<FontFamily>("MonoFont"));
        number.ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.Bold);
        var run = (Run)text.Inlines.LastInline!;
        run.SetResourceReference(TextElement.ForegroundProperty, "TextBrush");
        var offset = new TranslateTransform();
        run.TextEffects = [new TextEffect(offset, null, null, 0, int.MaxValue)];
        text.SizeChanged += (_, _) => offset.X = Math.Max(0, text.ActualWidth - text.DesiredSize.Width);
        return Tile(text);
    }

    private sealed class InventoryListRow(GameInventoryItem item,ItemPictures? icons)
    {
        public GameInventoryItem Item=>item;
        public ImageSource? Picture=>icons?.Get(item);
        public bool HasLocalImage=>Picture is System.Windows.Media.Imaging.BitmapSource;
        public string Label => $"{Item.Name}   × {Item.Quantity:N0}";
    }
}
