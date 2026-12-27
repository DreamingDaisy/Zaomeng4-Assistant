namespace DreamAssistant.Core;

public sealed record PropSale(GameInventoryItem Item,GameInventoryReadback Before)
{
    // The worker supplies raw Prop.price. V59.6 applies the 20% sale rate to the entire stack.
    public decimal Expected=>decimal.Ceiling((decimal)(Item.SalePrice??0)*Item.Quantity/5m);
    public bool Available=>!Before.DisposalBlocked && Before.Souls is >=0 && Item.SaleKey!=null &&
        Item.ValidPropSale("items") && Item.Quantity>0 && Before.Souls+Expected<=9007199254740991m && Before.Items is {} bag &&
        bag.Rows.Count(r=>r.ItemId==Item.ItemId)==1 && bag.Rows.Any(r=>ReferenceEquals(Item,r)) &&
        bag.Rows.Count(r=>r.SaleKey==Item.SaleKey || r.ActionKey==Item.SaleKey || r.SecondActionKey==Item.SaleKey)==1;
    public bool Confirmed(GameInventoryActionResult result)=>Available && result.Status=="completed" &&
        result.Inventory is {Items:{} bag,Souls:long balance} after && after.Save==Before.Save &&
        after.ObservedAt>Before.ObservedAt &&
        (after.BalanceObservedAt??after.ObservedAt)>(Before.BalanceObservedAt??Before.ObservedAt) &&
        bag.Rows.All(r=>r.ItemId!=Item.ItemId) &&
        balance-Before.Souls==Expected;
}
