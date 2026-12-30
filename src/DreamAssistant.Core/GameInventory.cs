using System.Globalization;
using System.Text.Json;

namespace DreamAssistant.Core;

public sealed record GameInventoryItem(uint ItemId, string Name, string Category, uint Quantity,
    string Description, int? Level, IReadOnlyDictionary<string, double> Attributes, string? ActionKey = null,
    uint? QualityCode = null, string? EquipmentPart = null, bool? Locked = null, IReadOnlyList<uint>? FiveElements = null,
    string? InstanceToken = null, bool Crafted = false, string? DismantleKey = null,
    string? PrimaryRole = null, string? SecondRole = null, string? SecondActionKey = null,
    string? SaleKey = null,uint? SalePrice = null,
    uint? PrimaryBookId = null, uint? SecondBookId = null)
{
    public bool ValidPropSale(string bag)
    {
        if(SaleKey==null && SalePrice==null)return true;
        return bag=="items" && ItemId is >=100000000 and <200000000 && SalePrice>0 && Locked!=true &&
            Guid.TryParseExact(SaleKey,"N",out var key) && key!=Guid.Empty &&
            !string.Equals(SaleKey,ActionKey,StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(SaleKey,SecondActionKey,StringComparison.OrdinalIgnoreCase);
    }
    public bool ValidUseRoles(string bag)
    {
        static bool Valid(string? label)=>!string.IsNullOrWhiteSpace(label) &&
            label.Length<=140 && !label.Any(char.IsControl);
        if (PrimaryBookId != null || SecondBookId != null)
        {
            if (PrimaryRole == null || PrimaryBookId == null || (SecondBookId == null) != (SecondRole == null))
                return false;
            foreach (var book in new[] { PrimaryBookId, SecondBookId })
                if (book.HasValue && !CraftingRecipeCatalog.Recipes.Any(r => r.Id == book && r.Kind == "equipment"))
                    return false;
        }
        if (PrimaryRole==null && SecondRole==null && SecondActionKey==null) return true;
        if (bag!="items" || !Valid(PrimaryRole) || !Guid.TryParseExact(ActionKey,"N",out var first) || first==Guid.Empty) return false;
        if (SecondRole==null && SecondActionKey==null) return true;
        return Valid(SecondRole) && Guid.TryParseExact(SecondActionKey,"N",out var second) &&
            second!=Guid.Empty && second!=first;
    }

    public static IReadOnlyDictionary<string, string> AttributeNames { get; } =
        new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(new Dictionary<string, string>
        {
            ["hpMax"] = "生命", ["mpMax"] = "魔法", ["atk"] = "攻击", ["phyDef"] = "防御",
            ["magRes"] = "魔抗", ["reduceMagDef"] = "破魔", ["hit"] = "命中", ["dodge"] = "闪避",
            ["critical"] = "暴击", ["toughness"] = "韧性", ["lucky"] = "幸运", ["guardian"] = "守护",
            ["reHP"] = "回血", ["reMP"] = "回魔", ["suckBlood"] = "吸血", ["backLash"] = "反伤",
            ["soulCritical"] = "魂击率", ["soulToughness"] = "魂御率", ["soulAtk"] = "灵魂攻击",
            ["soulPhydef"] = "灵魂防御", ["growthRate"] = "成长率", ["xMove"] = "移速",
            ["fatigueMax"] = "疲劳上限", ["reFatigue"] = "疲劳恢复"
        });
}

public sealed record GameInventoryBag(int? Capacity, int Used, IReadOnlyList<GameInventoryItem> Rows)
{
    public int? Remaining => Capacity - Used;
}

public sealed record FeatherDisassembly(string ActionKey, IReadOnlyList<uint> Qualities,
    IReadOnlyList<GameInventoryItem> Rows)
{
    public bool Matches(GameInventoryReadback before) =>
        EquipmentOrganization.PreviewFeatherDisassembly(before, Qualities) is { } preview &&
        ActionKey==preview.ActionKey && Rows.Count==preview.Rows.Count &&
        Rows.Zip(preview.Rows).All(pair=>ReferenceEquals(pair.First,pair.Second));

    public bool Confirmed(GameInventoryReadback before,GameInventoryActionResult result)
    {
        if (!Matches(before) || result.Status!="completed" ||
            result.Inventory is not {Feathers: { } bag} after || after.Save!=before.Save ||
            after.FeatherBlocked || after.ObservedAt<=before.ObservedAt || bag.Rows.Count!=bag.Used ||
            bag.Capacity!=before.Feathers!.Capacity) return false;
        var expected=before.Feathers.Rows.Where(r=>!Qualities.Contains(r.QualityCode!.Value)).ToArray();
        // New action keys are expected after a reread. Compare the retained items themselves.
        return bag.Used==expected.Length && expected.Zip(bag.Rows).All(p=>
            p.First.ItemId==p.Second.ItemId && p.First.Quantity==p.Second.Quantity &&
            p.First.QualityCode==p.Second.QualityCode && p.First.Locked==p.Second.Locked &&
            p.First.Attributes.Count==p.Second.Attributes.Count &&
            p.First.Attributes.All(k=>p.Second.Attributes.TryGetValue(k.Key,out var v) && v==k.Value));
    }
}

public sealed record GameInventoryReadback(GameSaveKey Save, DateTimeOffset ObservedAt,
    GameInventoryBag? Items, GameInventoryBag? Equipment, bool SaleProtected = false, long? Souls = null,
    GameCompanionBag? Pets = null, GameCompanionBag? Mounts = null, GameInventoryBag? Feathers = null,
    IReadOnlyDictionary<uint, uint>? WeeklyShopPurchases = null,
    IReadOnlyDictionary<uint, string>? ShopKeys = null,
    IReadOnlyDictionary<string, CraftTicket>? CraftKeys = null, WestReward? WestReward = null,string? AlchemyEntry=null,
    IReadOnlyDictionary<string, string>? FeatherKeys = null, IReadOnlySet<uint>? UnverifiedShopIds = null,
    bool PasswordRequired = false, string? FeatherProtection = null, string? DisposalProtection = null,
    IReadOnlyDictionary<uint, uint>? ShopPurchases = null, IReadOnlyDictionary<uint, bool>? ShopStageAccess = null)
{
    // Live resource observations are scoped to this read, never to a persisted plan or run.
    [System.Text.Json.Serialization.JsonIgnore] public long? ArenaCoins { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public DateTimeOffset? BalanceObservedAt { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public long? Stamina { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public long? Points { get; init; }

    // Current workers bind all inventory actions to the same verified account.
    // Older workers can report narrower exceptions for disposal or feathers.
    // Those legacy fields must never grant purchases or crafting.
    private bool Blocked(string? decision) => PasswordRequired || (decision switch
    {
        null => SaleProtected,
        "clear" or "default" => false,
        _ => true
    });

    [System.Text.Json.Serialization.JsonIgnore]
    public bool DisposalBlocked => Blocked(DisposalProtection);

    [System.Text.Json.Serialization.JsonIgnore]
    public bool FeatherBlocked => Blocked(DisposalProtection ?? FeatherProtection);

    private string? ActionHint(string? decision, string action) =>
        !Blocked(decision) ? null :
        PasswordRequired || decision == "protected"
        ? "游戏要求二级密码验证，请在官方游戏内核对。"
        : decision == null && ProtectionHint != null ? ProtectionHint
        : $"当前账号或存档状态异常，已暂停{action}。请保留提示和时间，勿重复提交。";

    [System.Text.Json.Serialization.JsonIgnore]
    public string? FeatherProtectionHint => ActionHint(DisposalProtection ?? FeatherProtection, "分解");

    [System.Text.Json.Serialization.JsonIgnore]
    public string? SaleHint => ActionHint(DisposalProtection, "出售");

    [System.Text.Json.Serialization.JsonIgnore]
    public string? ReleaseHint => ActionHint(DisposalProtection, "放生");

    // V59.6 separates production and regular exchange from disposal. This
    // capability is read only from a live, account-bound inventory response.
    [System.Text.Json.Serialization.JsonIgnore] public bool CraftAndExchangeAvailable { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string? CraftAndExchangeHint => PasswordRequired && SaleProtected && CraftAndExchangeAvailable
        ? null : ProtectionHint;

    [System.Text.Json.Serialization.JsonIgnore]
    public string? ProtectionHint => PasswordRequired
        ? "游戏返回了二级密码保护状态，请在官方游戏内核对。"
        : SaleProtected ? "暂未核实账号与存档的保护状态，已暂停操作。请重新核对存档。" : null;
}

public sealed record WestReward(int Price, long? Remaining, long? Used, long? Points, int? Level,
    bool? Passed, int? Empty, bool Protected, bool Valid, string? Key = null)
{
    public const int Cost = 400;
    public string? Blocker()
    {
        if (!Valid || Price != Cost) return "价格或活动配置不匹配。";
        if (Protected) return "存档受保护，请在游戏内处理。";
        if (Level is null || Passed is null) return "角色等级或通关记录未读全。";
        if (Level < 80 || Passed != true) return "需要主角色达到 80 级并通过不周山。";
        if (Remaining is null || Used is null) return "本周奖励次数未读取，暂不能购买。";
        if (Remaining > 0) return "仍有奖励次数，请先使用。";
        if (Used != 1 || Remaining != 0) return "次数记录异常，请在游戏中核对。";
        if (Empty == null || Empty < 3) return "请确保道具背包至少有 3 个空格并刷新。";
        if (Points == null) return "点券余额未读取。";
        if (Points < Cost) return "点券余额不足。";
        return Guid.TryParseExact(Key,"N",out _) ? null : "请重新读取购买条件。";
    }

    public bool ConfirmedBy(WestReward? after) => Blocker() == null && after is
        { Valid:true, Price:Cost, Remaining:1, Used:0 } && after.Points == Points - Cost;
}

public sealed record GameCompanion(uint SpeciesId, string Name, string SpeciesName, uint? Level,
    uint? HealthAptitude, uint? AttackAptitude, uint? DefenseAptitude,
    uint? Potential = null, uint? Bone = null, uint? Spirit = null, bool? IsBaby = null, string? ComparisonTag = null);

public sealed record CompanionActions(int? Player,string? First=null,string? Second=null,string? Release=null)
{
    public string? Key(int role)=>role switch {1=>First,2=>Second,0=>Release,_=>null};
}

public sealed record GameCompanionBag(int? Capacity, int Used, IReadOnlyList<GameCompanion> Rows, string? ComparisonScope=null,
    IReadOnlyDictionary<string,CompanionActions>? Actions=null)
{
    public int? Remaining => Capacity - Used;
}

public sealed record GameInventoryActionResult(string Status, GameInventoryReadback? Inventory);

public sealed partial class OfficialGameAccountAdapter
{
    public async Task<GameInventoryReadback> ReadInventoryAsync(GameAccountIdentity account, GameSaveKey save,
        CancellationToken cancellationToken)
    {
        await operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = RequireWorker(account);
            if (ReadState().Selected?.Key != save) throw new InvalidOperationException("请先进入目标存档。");
            var result = await RequestAsync(current, "inventory", null, cancellationToken).ConfigureAwait(false);
            if (!result.TryGetProperty("session", out var session) ||
                !result.TryGetProperty("inventory", out var inventory) || inventory.ValueKind != JsonValueKind.Object)
                throw InvalidResponse();
            var observed = ParseState(session, account.AccountId);
            if (observed.Selected?.Key != save) throw InvalidResponse();
            var data = ParseInventory(save, inventory, session);
            SetState(current, observed, OfficialGameConnectionCode.SaveEntered);
            return data;
        }
        catch (JsonException) { throw InvalidResponse(); }
        catch (OperationCanceledException) { StopWorker(); throw; }
        finally { operations.Release(); }
    }

    public Task<GameInventoryActionResult> ApplyInventoryActionAsync(GameAccountIdentity account,
        GameSaveKey save, string actionKey, CancellationToken cancellationToken) =>
        SubmitInventoryAsync(account,save,actionKey,false,cancellationToken);

    public Task<GameInventoryActionResult> PurchaseWestRewardAsync(GameAccountIdentity account,
        GameSaveKey save, WestReward offer, CancellationToken cancellationToken) =>
        offer.Blocker() is string reason ? throw new InvalidOperationException(reason) :
            SubmitInventoryAsync(account,save,offer.Key!,true,cancellationToken);

    private async Task<GameInventoryActionResult> SubmitInventoryAsync(GameAccountIdentity account,
        GameSaveKey save, string actionKey, bool west, CancellationToken cancellationToken)
    {
        if (!Guid.TryParseExact(actionKey, "N", out _)) throw new InvalidOperationException("请刷新背包。");
        await operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = RequireWorker(account);
            if (ReadState().Selected?.Key != save) throw new InvalidOperationException("请先进入目标存档。");
            var fields = new Dictionary<string, object?> { ["actionKey"] = actionKey };
            if (west) fields["confirmedPoints"] = WestReward.Cost;
            var result = await RequestAsync(current, west ? "west-reward" : "inventory-action", fields, cancellationToken).ConfigureAwait(false);
            if (!Text(result, "status", 20, out var status) ||
                status is not ("stale" or "not-sent" or "rejected" or "uncertain" or "accepted" or "completed") ||
                !result.TryGetProperty("inventory", out var inventory) || !result.TryGetProperty("session", out var session))
                throw InvalidResponse();
            GameInventoryReadback? data = null;
            if (session.TryGetProperty("connected", out var connected) && connected.ValueKind == JsonValueKind.True)
            {
                var observed = ParseState(session, account.AccountId);
                if (observed.Selected is { } selected && selected.Key != save) throw InvalidResponse();
                if (inventory.ValueKind != JsonValueKind.Null)
                {
                    if (observed.Selected?.Key != save || inventory.ValueKind != JsonValueKind.Object)
                        throw InvalidResponse();
                    data = ParseInventory(save, inventory, session);
                }
                SetState(current, observed, observed.Selected is null
                    ? OfficialGameConnectionCode.Connected : OfficialGameConnectionCode.SaveEntered);
            }
            else
            {
                if (inventory.ValueKind != JsonValueKind.Null) throw InvalidResponse();
                StopWorker(current);
            }
            if (status == "completed" && data is null) throw InvalidResponse();
            return new(status, data);
        }
        catch (JsonException) { throw InvalidResponse(); }
        catch (OperationCanceledException) { StopWorker(); throw; }
        finally { operations.Release(); }
    }

    private GameInventoryReadback ParseInventory(GameSaveKey save, JsonElement inventory, JsonElement session)
    {
        bool protectedSale = true;
        bool passwordRequired = false;
        if (inventory.TryGetProperty("saleProtected", out var flag))
        {
            if (flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw InvalidResponse();
            protectedSale = flag.GetBoolean();
        }
        if (inventory.TryGetProperty("saleProtection", out var protection))
        {
            if (protection.ValueKind != JsonValueKind.String ||
                protection.GetString() is not ("clear" or "default" or "protected" or "unknown") ||
                protectedSale != (protection.GetString() is not ("clear" or "default"))) throw InvalidResponse();
            passwordRequired = protection.GetString() == "protected";
        }
        string? ReadDecision(string name)
        {
            if (!inventory.TryGetProperty(name, out var field)) return null;
            if (field.ValueKind != JsonValueKind.String ||
                field.GetString() is not ("clear" or "default" or "protected" or "unknown") ||
                protection.ValueKind != JsonValueKind.String || flag.ValueKind == JsonValueKind.Undefined ||
                (passwordRequired && field.GetString() != "protected") ||
                (!protectedSale && field.GetString() != "clear")) throw InvalidResponse();
            return field.GetString();
        }
        bool standard = false;
        if (inventory.TryGetProperty("craftAndExchangeAvailable", out var access))
        {
            if (access.ValueKind != JsonValueKind.True || !passwordRequired ||
                flag.ValueKind != JsonValueKind.True) throw InvalidResponse();
            standard = true;
        }
        var featherProtection = ReadDecision("featherProtection");
        var disposalProtection = ReadDecision("disposalProtection");
        if (featherProtection != null && disposalProtection != null &&
            featherProtection != disposalProtection) throw InvalidResponse();
        var receivedAt = DateTimeOffset.UtcNow;
        var (observedAt, souls, stamina, points) = InventoryBalances(session, save, receivedAt);
        return new(save, receivedAt, ParseInventoryBag(inventory, "items"),
            ParseInventoryBag(inventory, "equipment"), protectedSale, souls,
            ParseCompanionBag(inventory, "pets"), ParseCompanionBag(inventory, "mounts"),
            inventory.TryGetProperty("feathers", out _) ? ParseInventoryBag(inventory, "feathers") : null,
            ParseShopCounts(inventory, "weeklyShopPurchases"), ParseShopKeys(inventory),
            inventory.TryGetProperty("craftKeys", out var crafts)
                ? crafts.Deserialize<Dictionary<string, CraftTicket>>(JsonFormat.Options) : null,
            inventory.TryGetProperty("westReward", out var west) ? west.Deserialize<WestReward>(JsonFormat.Options) : null,
            inventory.TryGetProperty("alchemyEntry",out var entry) && entry.ValueKind==JsonValueKind.String &&
                entry.GetString() is "free" or "used" or "resume" ? entry.GetString() : "unknown",
            ParseFeatherKeys(inventory), ParseUnverifiedShopIds(inventory), passwordRequired, featherProtection, disposalProtection,
            ParseShopCounts(inventory, "shopPurchases"), ParseShopStageAccess(inventory))
            { ArenaCoins = inventory.TryGetProperty("arenaCoins", out var coins) && coins.ValueKind == JsonValueKind.Number &&
                coins.TryGetUInt32(out var amount) ? amount : null,
              BalanceObservedAt = observedAt, Stamina = stamina, Points = points, CraftAndExchangeAvailable = standard };
    }

    private static (DateTimeOffset? ObservedAt, long? Souls, long? Stamina, long? Points)
        InventoryBalances(JsonElement session, GameSaveKey save, DateTimeOffset receivedAt)
    {
        if (!session.TryGetProperty("resources", out var resources) || resources.ValueKind != JsonValueKind.Object ||
            !resources.TryGetProperty("rid", out var rid) || rid.ValueKind != JsonValueKind.Number ||
            !rid.TryGetInt32(out var resourceRid) || resourceRid.ToString(CultureInfo.InvariantCulture) != save.SaveId ||
            !resources.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Object)
            return default;
        // Older workers did not timestamp their inventory projection. An explicitly
        // invalid timestamp must never turn into a fresh observation.
        var observedAt = receivedAt;
        if (resources.TryGetProperty("observedAt", out var time))
        {
            if (time.ValueKind != JsonValueKind.Number || !time.TryGetInt64(out var millis) ||
                millis <= 0 || millis > receivedAt.AddSeconds(5).ToUnixTimeMilliseconds()) return default;
            observedAt = DateTimeOffset.FromUnixTimeMilliseconds(millis);
        }
        long? Read(string key) => values.TryGetProperty(key, out var field) &&
            field.ValueKind == JsonValueKind.Number && field.TryGetInt64(out var amount) &&
            amount is >= 0 and <= 9007199254740991L ? amount : null;
        return (observedAt, Read("souls"), Read("stamina"), Read("points"));
    }

    private IReadOnlyDictionary<string,string>? ParseFeatherKeys(JsonElement inventory)
    {
        if (!inventory.TryGetProperty("featherKeys", out var data)) return null;
        if (data.ValueKind != JsonValueKind.Object) throw InvalidResponse();
        var keys = new Dictionary<string,string>();
        var unique = new HashSet<Guid>();
        foreach (var row in data.EnumerateObject())
        {
            var parts = row.Name.Split(',');
            if (parts.Length is < 1 or > 4 || parts.Any(q => q is not ("1" or "2" or "3" or "4")) ||
                !parts.SequenceEqual(parts.Distinct().Order()) || row.Value.ValueKind != JsonValueKind.String ||
                !Guid.TryParseExact(row.Value.GetString(), "N", out var id) || id == Guid.Empty || !unique.Add(id) ||
                !keys.TryAdd(row.Name, row.Value.GetString()!)) throw InvalidResponse();
        }
        return new System.Collections.ObjectModel.ReadOnlyDictionary<string,string>(keys);
    }

    private IReadOnlySet<uint>? ParseUnverifiedShopIds(JsonElement inventory)
    {
        if (!inventory.TryGetProperty("shopUnverified",out var values)) return null;
        if (values.ValueKind!=JsonValueKind.Array || values.GetArrayLength()>ShopPreviewCatalog.Offers.Count)
            throw InvalidResponse();
        var ids=new HashSet<uint>();
        foreach (var value in values.EnumerateArray())
            if (value.ValueKind!=JsonValueKind.Number || !value.TryGetUInt32(out var id) ||
                !ShopPreviewCatalog.Offers.Any(o=>o.Id==id) || !ids.Add(id)) throw InvalidResponse();
        return ids;
    }

    private static IReadOnlyDictionary<uint, string>? ParseShopKeys(JsonElement inventory)
    {
        if (!inventory.TryGetProperty("shopHash", out var hash) || hash.ValueKind != JsonValueKind.String ||
            hash.GetString() != ShopPreviewCatalog.SourceHash ||
            !inventory.TryGetProperty("shopKeys", out var data) || data.ValueKind != JsonValueKind.Object) return null;
        var keys = new Dictionary<uint, string>();
        var unique = new HashSet<Guid>();
        foreach (var row in data.EnumerateObject())
        {
            if (!uint.TryParse(row.Name, NumberStyles.None, CultureInfo.InvariantCulture, out uint id) ||
                !ShopPreviewCatalog.Offers.Any(o => o.Id == id) || row.Value.ValueKind != JsonValueKind.String ||
                !Guid.TryParseExact(row.Value.GetString(), "N", out var key) || !unique.Add(key) ||
                !keys.TryAdd(id, key.ToString("N"))) return null;
        }
        return keys;
    }

    private static IReadOnlyDictionary<uint,bool>? ParseShopStageAccess(JsonElement inventory)
    {
        if (!inventory.TryGetProperty("shopStageAccess",out var data) || data.ValueKind!=JsonValueKind.Object)
            return null;
        var stages = new Dictionary<uint,bool>();
        foreach (var row in data.EnumerateObject())
        {
            if (row.Name is not ("1" or "603" or "1025") || row.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                !stages.TryAdd(uint.Parse(row.Name, CultureInfo.InvariantCulture),row.Value.GetBoolean()))
                return null;
        }
        return new System.Collections.ObjectModel.ReadOnlyDictionary<uint,bool>(stages);
    }

    private static IReadOnlyDictionary<uint, uint>? ParseShopCounts(JsonElement inventory, string field)
    {
        if (!inventory.TryGetProperty(field, out var data) || data.ValueKind != JsonValueKind.Object)
            return null;

        var purchases = new Dictionary<uint, uint>();
        foreach (var row in data.EnumerateObject())
        {
            if (purchases.Count >= 2048 || !uint.TryParse(row.Name, NumberStyles.None, CultureInfo.InvariantCulture, out uint key) ||
                key == 0 || row.Name != key.ToString(CultureInfo.InvariantCulture) ||
                row.Value.ValueKind != JsonValueKind.Number || !row.Value.TryGetUInt32(out uint quantity) ||
                !purchases.TryAdd(key, quantity))
                return null;
        }
        return new System.Collections.ObjectModel.ReadOnlyDictionary<uint, uint>(purchases);
    }

    private GameCompanionBag? ParseCompanionBag(JsonElement inventory, string key)
    {
        if (!inventory.TryGetProperty(key, out var data) || data.ValueKind == JsonValueKind.Null)
            return null;
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("rows", out var rows) ||
            rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > 2048)
            throw InvalidResponse();
        var bag = JsonSerializer.Deserialize<GameCompanionBag>(data, JsonFormat.Options);
        if (bag?.Rows is null || bag.Used != bag.Rows.Count || bag.Capacity is > 2048 ||
            bag.Capacity is int capacity && capacity < bag.Used ||
            bag.ComparisonScope!=null && !ValidTag(bag.ComparisonScope) ||
            bag.Rows.Any(row => row is null || row.SpeciesId == 0 || row.Level is > 10000 ||
                (bag.ComparisonScope==null ? row.ComparisonTag!=null : !ValidTag(row.ComparisonTag)) ||
                !ValidCompanionName(row.Name) || !ValidCompanionName(row.SpeciesName)))
            throw InvalidResponse();
        if(bag.Actions is {} actions)
        {
            var seen=new HashSet<Guid>();
            var tags=bag.Rows.Select(r=>r.ComparisonTag).ToHashSet();
            if(bag.ComparisonScope==null || tags.Count!=bag.Used || actions.Count!=bag.Used ||
                actions.Any(p=>!tags.Contains(p.Key) || p.Value==null || p.Value.Player is <0 or >2 ||
                    new[]{p.Value.First,p.Value.Second,p.Value.Release}.Any(k=>k!=null &&
                        (p.Value.Player!=0 || !Guid.TryParseExact(k,"N",out var id) || id==Guid.Empty || !seen.Add(id)))))
                throw InvalidResponse();
        }
        return bag;

        static bool ValidTag(string? value)=>value is {Length:64} && value.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f');
        static bool ValidCompanionName(string name) =>
            !string.IsNullOrWhiteSpace(name) && name.Length <= 96 && !name.Any(char.IsControl);
    }

    private GameInventoryBag? ParseInventoryBag(JsonElement inventory, string key)
    {
        if (!inventory.TryGetProperty(key, out var data)) throw InvalidResponse();
        if (data.ValueKind == JsonValueKind.Null) return null;
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("rows", out var rows) ||
            rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > 2048)
            throw InvalidResponse();
        var bag = JsonSerializer.Deserialize<GameInventoryBag>(data, JsonFormat.Options);
        if (bag?.Rows is null || bag.Used != bag.Rows.Count || bag.Capacity is > 2048 ||
            bag.Capacity is int capacity && capacity < bag.Used)
            throw InvalidResponse();
        foreach (var item in bag.Rows)
        {
            if (item is null || item.ItemId == 0 || item.Quantity == 0 ||
                string.IsNullOrWhiteSpace(item.Name) || item.Name.Length > 96 || item.Name.Any(char.IsControl) ||
                string.IsNullOrWhiteSpace(item.Category) || item.Category.Length > 24 || item.Category.Any(char.IsControl) ||
                item.Description is null || item.Description.Length > 220 || item.Description.Any(char.IsControl) ||
                item.Level is < 0 or > 100000 || item.Attributes is null ||
                (item.EquipmentPart is { } part && (part.Length is < 1 or > 32 || part.Any(char.IsControl))) ||
                (item.FiveElements is { } elements && (elements.Count is < 1 or > 5 || elements.Any(element => element is < 1 or > 5) ||
                    elements.Distinct().Count() != elements.Count)) ||
                (item.ActionKey is not null && !Guid.TryParseExact(item.ActionKey, "N", out _)) ||
                !item.ValidUseRoles(key) || !item.ValidPropSale(key) ||
                (item.InstanceToken is not null && !Guid.TryParseExact(item.InstanceToken, "N", out _)) ||
                (item.DismantleKey is not null && (!item.Crafted || !Guid.TryParseExact(item.DismantleKey, "N", out _))) ||
                item.Attributes.Any(field => !GameInventoryItem.AttributeNames.ContainsKey(field.Key) ||
                    !double.IsFinite(field.Value) || Math.Abs(field.Value) > 1e15))
                throw InvalidResponse();
        }
        return bag;
    }
}
