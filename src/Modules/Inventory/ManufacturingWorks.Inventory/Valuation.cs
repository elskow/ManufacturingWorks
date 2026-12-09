namespace ManufacturingWorks.Inventory;

internal static class Valuation
{
    internal static decimal RoundQuantity(decimal value) =>
        Math.Round(value, 6, MidpointRounding.AwayFromZero);

    internal static decimal RoundMoney(decimal value) =>
        Math.Round(value, 6, MidpointRounding.AwayFromZero);

    internal static decimal UnitCost(decimal quantity, decimal value) =>
        quantity == 0 ? 0 : RoundMoney(value / quantity);

    internal static decimal MovingAverage(
        decimal priorQuantity,
        decimal priorValue,
        decimal receiptQuantity,
        decimal receiptValue)
    {
        var quantity = priorQuantity + receiptQuantity;

        return quantity == 0 ? 0 : RoundMoney((priorValue + receiptValue) / quantity);
    }

    internal static decimal IssueValue(decimal quantity, decimal unitCost) =>
        RoundMoney(quantity * unitCost);

    internal static decimal ReceiptValue(decimal quantity, decimal unitCost) =>
        RoundMoney(quantity * unitCost);

    internal static decimal BasisQuantity(IEnumerable<StockBalance> rows) =>
        rows.Where(x => x.StockStatus != "in_transit").Sum(x => x.Quantity);

    internal static decimal BasisValue(IEnumerable<StockBalance> rows) =>
        rows.Where(x => x.StockStatus != "in_transit").Sum(x => x.Value);

    internal static decimal CurrentUnitCost(IEnumerable<StockBalance> rows)
    {
        var quantity = BasisQuantity(rows);

        return quantity == 0 ? 0 : UnitCost(quantity, BasisValue(rows));
    }
}
