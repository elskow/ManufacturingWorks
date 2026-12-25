namespace ManufacturingWorks.Accounting;

internal sealed record PostingEventDefinition(
    string EventType,
    string Module,
    string Label,
    string Description,
    string ExampleDocument);

internal static class PostingEventCatalog
{
    internal static readonly IReadOnlyList<PostingEventDefinition> All =
    [
        new(
            "inventory.goods_receipt",
            "Inventory",
            "Goods receipt",
            "Recognises received stock and the goods received not invoiced liability.",
            "Goods receipt GR-2026-000001"),
        new(
            "inventory.goods_receipt_reversal",
            "Inventory",
            "Goods receipt reversal",
            "Reverses a goods receipt, removing received stock and the goods received not invoiced liability.",
            "Goods receipt reversal"),
        new(
            "inventory.goods_issue",
            "Inventory",
            "Goods issue",
            "Relieves inventory and recognises cost of goods sold for a delivery.",
            "Goods issue GI-2026-000001"),
        new(
            "inventory.production_output",
            "Inventory",
            "Production output",
            "Places finished production output into stock and relieves work in progress.",
            "Production output posting"),
        new(
            "inventory.production_issue",
            "Inventory",
            "Production material issue",
            "Issues materials from stock into work in progress for a production order.",
            "Production issue posting"),
        new(
            "inventory.sales_return_receipt",
            "Inventory",
            "Sales return receipt",
            "Returns customer stock to inventory and reverses cost of goods sold.",
            "Sales return receipt"),
        new(
            "inventory.adjustment_gain",
            "Inventory",
            "Stock adjustment gain",
            "Increases inventory value after a positive count or value adjustment.",
            "Stock adjustment gain"),
        new(
            "inventory.adjustment_loss",
            "Inventory",
            "Stock adjustment loss",
            "Reduces inventory value after a negative count or value adjustment.",
            "Stock adjustment loss"),
        new(
            "inventory.scrap",
            "Inventory",
            "Stock scrap",
            "Writes down scrapped inventory to scrap expense.",
            "Scrap posting"),
        new(
            "inventory.purchase_price_variance_loss",
            "Inventory",
            "Purchase price variance loss",
            "Records the unfavourable difference between actual procurement receipt cost and standard cost.",
            "Goods receipt"),
        new(
            "inventory.purchase_price_variance_gain",
            "Inventory",
            "Purchase price variance gain",
            "Records the favourable difference between actual procurement receipt cost and standard cost.",
            "Goods receipt"),
        new(
            "inventory.standard_cost_revaluation_loss",
            "Inventory",
            "Standard cost revaluation loss",
            "Writes down inventory when the standard cost decreases.",
            "Standard cost change"),
        new(
            "inventory.standard_cost_revaluation_gain",
            "Inventory",
            "Standard cost revaluation gain",
            "Writes up inventory when the standard cost increases.",
            "Standard cost change"),
        new(
            "manufacturing.wip_absorption",
            "Manufacturing",
            "WIP overhead absorption",
            "Absorbs labor, machine, and overhead conversion cost into work in progress when production is reported.",
            "Production report"),
        new(
            "manufacturing.wip_variance_gain",
            "Manufacturing",
            "Production variance gain",
            "Records a favourable work-in-progress variance at production order close.",
            "Production order close"),
        new(
            "manufacturing.wip_variance_loss",
            "Manufacturing",
            "Production variance loss",
            "Records an unfavourable work-in-progress variance at production order close.",
            "Production order close")
    ];

    internal static bool Contains(string eventType) =>
        All.Any(entry => string.Equals(entry.EventType, eventType, StringComparison.Ordinal));
}
